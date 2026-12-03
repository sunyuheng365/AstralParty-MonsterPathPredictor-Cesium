using System;
using System.Buffers.Binary;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.ReplayCertifier
{
    internal static partial class ReplayEvaluator
    {
        private readonly struct FrameSlice
        {
            public readonly int CmdId;
            public readonly int Offset;
            public readonly int Length;

            public FrameSlice(int cmdId, int offset, int length)
            {
                CmdId = cmdId;
                Offset = offset;
                Length = length;
            }
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, bool> RealHpSchemaCache = new();

        private static bool HasRealHpSchema(object hpObj)
        {
            if (hpObj == null) return false;
            return RealHpSchemaCache.GetOrAdd(hpObj.GetType(), t =>
                t.GetProperty("RealHp") != null && t.GetProperty("RealChangeHp") != null);
        }

        private static bool IsStateFrame(int cmd)
        {
            return cmd == 1003 || cmd == 1015 || cmd == 1016 || cmd == 1026 || cmd == 1113 || cmd == 1117 ||
                   cmd == 1018 || cmd == 1042 || cmd == 5022 || cmd == 1040 || cmd == 1086 || cmd == 1096 ||
                   cmd == 5214 || cmd == 1007 || cmd == 1115 || cmd == 5028;
        }

        /// <summary>
        /// R8-M4: Shared legacy match identity policy requiring sufficiently identifying metadata
        /// (roomId paired with at least one timestamp, OR both startTime and finishTime) so two distinct
        /// matches on the same map that only reuse a roomId never falsely collide.
        /// </summary>
        internal static string TryBuildLegacyMatchIdentity(int mapId, long roomId, long startTime, long finishTime)
        {
            if (mapId <= 0) return null;
            bool sufficient = (roomId > 0 && (startTime > 0 || finishTime > 0)) ||
                              (startTime > 0 && finishTime > 0);
            if (!sufficient) return null;
            return $"legacy:m{mapId}:r{roomId}:st{startTime}:ft{finishTime}";
        }

        private static (List<FrameSlice> Frames, bool IsTruncated) ReadFrameSlices(byte[] bytes)
        {
            var list = new List<FrameSlice>();
            if (bytes == null || bytes.Length < 6) return (list, true);

            int i = 0;
            bool truncated = false;
            while (i + 6 <= bytes.Length)
            {
                int cmd = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(i, 2));
                int len = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(i + 2, 4));
                if (len < 0 || len > bytes.Length - i - 6)
                {
                    truncated = true;
                    break;
                }
                list.Add(new FrameSlice(cmd, i + 6, len));
                i += 6 + len;
            }
            if (i != bytes.Length) truncated = true;
            return (list, truncated);
        }

        private static string ComputeCanonicalStateStreamSha256(byte[] bytes, List<FrameSlice> frames)
        {
            if (bytes == null || frames == null || frames.Count == 0) return null;
            using var hasher = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            Span<byte> header = stackalloc byte[6];
            var state = StreamLifecycleState.Unstarted;
            for (int i = 0; i < frames.Count; i++)
            {
                var f = frames[i];
                if (f.Length <= 0 || !IsStateFrame(f.CmdId)) continue;
                if (f.CmdId == 1003)
                {
                    state = StreamLifecycleState.Running;
                }
                else if (state == StreamLifecycleState.Unstarted)
                {
                    // Skip pre-match non-lifecycle frames (e.g. setup 1040) from canonical match core hash.
                    continue;
                }
                else if (state == StreamLifecycleState.Finished)
                {
                    // Exclude post-finish trailers from canonical match identity hash!
                    break;
                }

                BinaryPrimitives.WriteInt16BigEndian(header.Slice(0, 2), (short)f.CmdId);
                BinaryPrimitives.WriteInt32BigEndian(header.Slice(2, 4), f.Length);
                hasher.AppendData(header);
                hasher.AppendData(bytes.AsSpan(f.Offset, f.Length));

                if (f.CmdId == 1016)
                {
                    state = StreamLifecycleState.Finished;
                    break;
                }
            }
            return state == StreamLifecycleState.Finished ? Convert.ToHexString(hasher.GetHashAndReset()) : null;
        }

        /// <summary>
        /// Full structural, lifecycle, and state-frame decode integrity check (no arbitrary byte-size cutoff).
        /// Verifies non-truncated framing, valid 1003 -> 1016 lifecycle, non-zero MapId, non-empty state payloads,
        /// decodability of EVERY intermediate state frame (not just 1003/1016), and matching non-empty 1016.ReplayId.
        /// </summary>
        public static bool HasValidFrameStream(byte[] bytes, IProtocolDecoder decoder = null, string expectedReplayId = null)
        {
            return HasValidFrameStream(bytes, decoder, expectedReplayId, out _);
        }

        public static bool HasValidFrameStream(
            byte[] bytes,
            IProtocolDecoder decoder,
            string expectedReplayId,
            out string verifiedReplayId)
        {
            return HasValidFrameStream(bytes, decoder, expectedReplayId, out verifiedReplayId, out _, out _);
        }

        public static bool HasValidFrameStream(
            byte[] bytes,
            IProtocolDecoder decoder,
            string expectedReplayId,
            out string verifiedReplayId,
            out string legacyMatchIdentity,
            out string canonicalStreamSha256)
        {
            var (frames, isTruncated) = ReadFrameSlices(bytes);
            bool ok = HasValidFrameStream(bytes, frames, isTruncated, decoder, expectedReplayId, out verifiedReplayId, out legacyMatchIdentity);
            canonicalStreamSha256 = ok ? ComputeCanonicalStateStreamSha256(bytes, frames) : null;
            return ok;
        }

        private static bool HasValidFrameStream(
            byte[] bytes,
            List<FrameSlice> frames,
            bool isTruncated,
            IProtocolDecoder decoder,
            string expectedReplayId,
            out string verifiedReplayId,
            out string legacyMatchIdentity)
        {
            verifiedReplayId = null;
            legacyMatchIdentity = null;
            if (isTruncated || frames == null || frames.Count == 0) return false;

            var state = StreamLifecycleState.Unstarted;
            int expectedMapId = 0;
            long roomId = 0;
            long startTime = 0;
            for (int i = 0; i < frames.Count; i++)
            {
                var f = frames[i];
                int cmd = f.CmdId;
                bool isState = IsStateFrame(cmd);
                if (f.Length == 0)
                {
                    if (isState) return false;
                    continue;
                }

                if (cmd == 1003)
                {
                    if (state != StreamLifecycleState.Unstarted) return false;
                    if (decoder != null)
                    {
                        dynamic running = decoder.TryDecode("party.protocol.RunningGameS2C", bytes, f.Offset, f.Length);
                        if (running?.Room == null) return false;
                        expectedMapId = (int)running.Room.MapId;
                        // R7-H8: Missing/zero MapId is a malformed/corrupt stream, never a valid non-PVE skip!
                        if (expectedMapId <= 0) return false;
                        try { roomId = (long)running.Room.Id; } catch { }
                        try { startTime = (long)running.Room.StartTime; } catch { }
                    }
                    state = StreamLifecycleState.Running;
                    continue;
                }

                if (state == StreamLifecycleState.Unstarted || state == StreamLifecycleState.Finished)
                {
                    if (cmd == 1040)
                    {
                        if (decoder != null && decoder.TryDecode("party.protocol.UpdateHeroAttrS2C", bytes, f.Offset, f.Length) == null)
                            return false;
                        continue;
                    }
                    if (isState) return false;
                    continue;
                }

                if (cmd == 1016)
                {
                    if (decoder != null)
                    {
                        dynamic fin = decoder.TryDecode("party.protocol.GameFinishS2C", bytes, f.Offset, f.Length);
                        if (fin == null) return false;
                        string finReplayId = null;
                        try { finReplayId = (string)fin.ReplayId; } catch { }
                        finReplayId = finReplayId?.Trim();
                        if (!string.IsNullOrEmpty(finReplayId))
                        {
                            verifiedReplayId = finReplayId;
                            if (!string.IsNullOrWhiteSpace(expectedReplayId) &&
                                !string.Equals(finReplayId, expectedReplayId, StringComparison.Ordinal))
                                return false;
                        }
                        else
                        {
                            long finRoomId = roomId;
                            long finTime = 0;
                            try { long fr = (long)fin.RoomId; if (fr != 0) finRoomId = fr; } catch { }
                            try { finTime = (long)fin.FinishTime; } catch { }
                            legacyMatchIdentity = TryBuildLegacyMatchIdentity(expectedMapId, finRoomId, startTime, finTime);
                        }
                    }
                    state = StreamLifecycleState.Finished;
                    continue;
                }

                // Decode EVERY intermediate state frame during Running so corrupt mid-stream payloads
                // can never pass CDN preflight, block healthy backup CDNs, or hide under SkippedNonPve/MissingMap.
                if (decoder != null && isState)
                {
                    if (!CanDecodeRunningStateFrame(cmd, bytes, f.Offset, f.Length, decoder, expectedMapId)) return false;
                }
            }
            return state == StreamLifecycleState.Finished;
        }

        private static bool CanDecodeRunningStateFrame(int cmd, byte[] bytes, int offset, int length, IProtocolDecoder decoder, int expectedMapId)
        {
            switch (cmd)
            {
                case 1015: return decoder.TryDecode("party.protocol.RoundStartS2C", bytes, offset, length) != null;
                case 1026: return decoder.TryDecode("party.protocol.ActionStartNotifyS2C", bytes, offset, length) != null;
                case 1117: return decoder.TryDecode("party.protocol.GameRoundChangeS2C", bytes, offset, length) != null;
                case 1113:
                {
                    dynamic snap = decoder.TryDecode("party.protocol.ReplaySnapshotS2C", bytes, offset, length);
                    if (snap?.Room == null) return false;
                    int snapMapId = (int)snap.Room.MapId;
                    if (expectedMapId != 0 && snapMapId != 0 && snapMapId != expectedMapId) return false;
                    return true;
                }
                case 1018: return decoder.TryDecode("party.protocol.MonsterRefreshS2C", bytes, offset, length) != null;
                case 1042: return decoder.TryDecode("party.protocol.ChangePlayerSlotS2C", bytes, offset, length) != null;
                case 5022: return decoder.TryDecode("party.protocol.ThrowDiceS2C", bytes, offset, length) != null;
                case 1040: return decoder.TryDecode("party.protocol.UpdateHeroAttrS2C", bytes, offset, length) != null;
                case 1086: return decoder.TryDecode("party.protocol.MapIndexChangeS2C", bytes, offset, length) != null;
                case 1096: return decoder.TryDecode("party.protocol.HeroSkillMoveEffectS2C", bytes, offset, length) != null;
                case 5214: return decoder.TryDecode("party.protocol.MonsterPursuitS2C", bytes, offset, length) != null;
                case 1007: return decoder.TryDecode("party.protocol.BattleS2C", bytes, offset, length) != null;
                case 1115: return decoder.TryDecode("party.protocol.ReplayDieS2C", bytes, offset, length) != null;
                case 5028: return decoder.TryDecode("party.protocol.MoveS2C", bytes, offset, length) != null;
                default: return true;
            }
        }

        private static int[] ToIntArray(IEnumerable items)
        {
            if (items == null) return Array.Empty<int>();
            var list = new List<int>();
            foreach (var x in items) list.Add(Convert.ToInt32(x));
            return list.ToArray();
        }

        private static UnitSim BuildUnit(dynamic unitObj, bool isMonster, int layoutGeneration, int incarnation)
        {
            dynamic h = unitObj.Hero;
            int slot = (int)unitObj.Slot;
            if (!isMonster)
            {
                try { int cs = (int)unitObj.ChangeSlot; if (cs >= 0 && cs < 4) slot = cs; } catch { }
            }
            int initMaxHp = 0;
            try { initMaxHp = (int)h.MaxHp; } catch { }
            int initMonsterIndex = 0;
            int initUniqueNum = 0;
            if (isMonster)
            {
                try { initMonsterIndex = (int)h.MonsterIndex; } catch { }
                try { initUniqueNum = (int)h.UniqueNum; } catch { }
            }
            int initHeroId = (int)h.HeroId;
            int initNodeId = (int)h.NodeId;
            int initBackNodeId = (int)h.BackNodeId;
            int[] initFrontIds = ToIntArray((IEnumerable)h.FrontNodeIds);
            int initHp = (int)h.Hp;
            bool initHasHp = initHp > 0 || initMaxHp > 0;
            var u = new UnitSim
            {
                Id = (long)unitObj.Id,
                Slot = slot,
                HeroId = initHeroId,
                IsMonster = isMonster,
                MonsterType = isMonster ? Convert.ToInt32(h.MonsterType) : 0,
                MonsterIndex = initMonsterIndex,
                UniqueNum = initUniqueNum,
                SpawnPayloadHash = isMonster
                    ? ReplayBoundaryRules.ComputeSpawnPayloadHash(
                        initHeroId, initNodeId, initBackNodeId, initHp, initHasHp, initMaxHp,
                        initMonsterIndex, initUniqueNum, initFrontIds)
                    : 0L,
                SpawnNodeId = initNodeId,
                SpawnBackNodeId = initBackNodeId,
                SpawnHp = initHp,
                SpawnMaxHp = initMaxHp,
                SpawnFrontNodeIds = initFrontIds,
                NodeId = initNodeId,
                BackNodeId = initBackNodeId,
                FrontNodeIds = initFrontIds,
                Hp = initHp,
                MaxHp = initMaxHp,
                Gold = (int)h.Gold,
                CrimeNum = (int)h.CrimeNum,
                NotSelect = (bool)h.NotSelect,
                IsConfirmedAbsent = false,
                LayoutGeneration = layoutGeneration,
                Incarnation = incarnation,
                BossLock = new BossTargetLockState { LastEvaluatedTurnSequence = -1, ClearedTurnSequence = -1 }
            };
            if (isMonster)
            {
                try { u.BossTargetId = (long)h.BossTargetId; } catch { }
                try { u.IsLaunchFight = (bool)h.IsLaunchFight; } catch { }
                try
                {
                    int initAtk = (int)h.Attack;
                    if (initAtk > 0) { u.LiveAttack = initAtk; u.HasLiveAttack = true; }
                }
                catch { }
                if (MonsterDiceModel.HasUpcomingModeledActiveSkill(initHeroId))
                {
                    Dictionary<int, int> cdDict = null;
                    try
                    {
                        if (h.SkillCds != null)
                        {
                            foreach (dynamic kv in (IEnumerable)h.SkillCds)
                            {
                                cdDict ??= new Dictionary<int, int>();
                                cdDict[Convert.ToInt32(kv.Key)] = Convert.ToInt32(kv.Value);
                            }
                        }
                    }
                    catch { }
                    u.SpawnSkillCdPayloadKind = MonsterSkillCooldownTracker.ClassifySnapshotSkillCd(
                        initHeroId, cdDict, out int cdRem, out _);
                    u.SpawnActiveSkillCdRemaining = cdRem;
                }
            }
            else
            {
                u.BornNodeId = -1;
                try { int b = (int)h.BeBornNodeId; if (b >= 0) u.BornNodeId = b; } catch { }
                try
                {
                    if (h.Cards != null)
                    {
                        int cCount = 0;
                        foreach (var _ in (IEnumerable)h.Cards) cCount++;
                        u.HandCardCount = cCount;
                        u.HasHandCardCount = true;
                    }
                }
                catch { }
                try { u.ModityNum = (int)h.ModityNum; } catch { }
            }
            try
            {
                int sumAdd = 0;
                int sumAtkAdd = 0;
                bool hasAa = false;
                if (h.AdditionAttrs != null)
                {
                    foreach (dynamic kv in (IEnumerable)h.AdditionAttrs)
                    {
                        if (kv?.Value != null)
                        {
                            // CurrAddMove is the sum of positive AdditionAttrs.MovePoint entries (negative entries belong to CurrMinusMove).
                            int mp = (int)kv.Value.MovePoint;
                            if (mp > 0) sumAdd += mp;
                            if (isMonster)
                            {
                                try { sumAtkAdd += (int)kv.Value.Attack; } catch { }
                            }
                            hasAa = true;
                        }
                    }
                }
                u.ExtraAddMove = hasAa ? sumAdd : (int)h.AppendMovePoint1;
                if (isMonster && sumAtkAdd != 0 && u.HasLiveAttack)
                {
                    u.LiveAttack = Math.Max(0, u.LiveAttack + sumAtkAdd);
                }
            }
            catch { }
            if (h.Buffs != null)
            {
                var initBuffs = new List<LiveBuffEntry>();
                foreach (dynamic kv in (IEnumerable)h.Buffs)
                {
                    if (kv?.Value == null) continue;
                    dynamic bv = kv.Value;
                    long uid = 0;
                    try { uid = (long)bv.UniqueId; } catch { }
                    if (uid == 0) { try { uid = Convert.ToInt64(kv.Key); } catch { } }
                    int bid = (int)bv.BuffId;
                    int prog = 0;
                    try { prog = (int)bv.Progress; } catch { }
                    int srcSkill = 0;
                    try { if (bv.Source != null) srcSkill = (int)bv.Source.Id; } catch { }
                    initBuffs.Add(new LiveBuffEntry(uid, bid, prog, srcSkill, hasExplicitKey: true));
                }
                u.BuffMap.ApplyFullReplace(initBuffs);
                u.SyncBuffSummary();
            }
            return u;
        }

        private static bool IsDuplicateSpawnPayload(UnitSim prev, UnitSim incoming)
        {
            if (prev == null || incoming == null) return false;
            if (prev.SpawnPayloadHash == 0 || prev.SpawnPayloadHash != incoming.SpawnPayloadHash) return false;
            if (prev.HeroId != incoming.HeroId ||
                prev.SpawnNodeId != incoming.SpawnNodeId ||
                prev.SpawnBackNodeId != incoming.SpawnBackNodeId ||
                prev.SpawnHp != incoming.SpawnHp ||
                prev.SpawnMaxHp != incoming.SpawnMaxHp ||
                prev.MonsterIndex != incoming.MonsterIndex ||
                prev.UniqueNum != incoming.UniqueNum)
            {
                return false;
            }
            int al = prev.SpawnFrontNodeIds != null ? prev.SpawnFrontNodeIds.Length : 0;
            int bl = incoming.SpawnFrontNodeIds != null ? incoming.SpawnFrontNodeIds.Length : 0;
            if (al != bl) return false;
            for (int i = 0; i < al; i++)
            {
                if (prev.SpawnFrontNodeIds[i] != incoming.SpawnFrontNodeIds[i]) return false;
            }
            // R5-M5: Share the live tracker's cooldown-aware default-identity retransmission rule!
            if (prev.UniqueNum == 0 && incoming.UniqueNum == 0 &&
                prev.MonsterIndex == 0 && incoming.MonsterIndex == 0 &&
                !MonsterSkillCooldownTracker.AreRetransmittedSkillCdPayloadsCompatible(
                    prev.SpawnSkillCdPayloadKind, prev.SpawnActiveSkillCdRemaining,
                    incoming.SpawnSkillCdPayloadKind, incoming.SpawnActiveSkillCdRemaining))
            {
                return false;
            }
            return true;
        }

        private static void ValidatePlayerBornNodeIds(
            Dictionary<long, UnitSim> players,
            BoardGraph board,
            IReadOnlyDictionary<int, int> landTypes,
            bool isInitial1003 = false,
            Dictionary<long, int> prevValidatedBornByPlayer = null)
        {
            if (players == null || players.Count == 0) return;
            bool hasLandTypes = landTypes != null && landTypes.Count > 0;
            int totalBoardBornTiles = 0;
            if (hasLandTypes)
            {
                foreach (var kv in landTypes)
                    if (kv.Value == BoardCatalog.LandTypeBorn) totalBoardBornTiles++;
            }
            var claimCounts = new Dictionary<int, int>();
            int zeroClaims = 0;
            foreach (var p in players.Values)
            {
                if (p == null) continue;
                int b = p.BornNodeId;
                if (b < 0 || board == null || !board.Contains(b))
                {
                    p.BornNodeId = -1;
                    continue;
                }
                if (hasLandTypes)
                {
                    if (!landTypes.TryGetValue(b, out int lt) || lt != BoardCatalog.LandTypeBorn)
                    {
                        p.BornNodeId = -1;
                        continue;
                    }
                }
                claimCounts[b] = claimCounts.TryGetValue(b, out int cnt) ? cnt + 1 : 1;
                if (b == 0) zeroClaims++;
            }

            bool allBoardBornsDistinctlyCovered = hasLandTypes && totalBoardBornTiles > 0 && claimCounts.Count == totalBoardBornTiles;
            foreach (var p in players.Values)
            {
                if (p == null || p.BornNodeId < 0) continue;
                int b = p.BornNodeId;
                if (claimCounts.TryGetValue(b, out int cnt) && cnt > 1)
                {
                    // Multiple players claiming the same spawn tile (including unset protobuf default 0) is ambiguous.
                    p.BornNodeId = -1;
                    continue;
                }
                if (b == 0)
                {
                    bool corroboratedByInitialPos = isInitial1003 && p.NodeId == 0;
                    bool corroboratedByPrior = prevValidatedBornByPlayer != null &&
                        prevValidatedBornByPlayer.TryGetValue(p.Id, out int prevBorn) && prevBorn == 0;
                    if (hasLandTypes)
                    {
                        // R2-M9: With multiple Born tiles on the board, proto default 0 requires ownership corroboration
                        // (sole Born tile, initial 1003 position == 0, prior verified ownership, or full distinct Born coverage).
                        if (totalBoardBornTiles > 1 && !corroboratedByInitialPos && !corroboratedByPrior && !allBoardBornsDistinctlyCovered)
                            p.BornNodeId = -1;
                    }
                    else
                    {
                        // Without land_type metadata, BeBornNodeId == 0 requires corroboration (initial pos == 0,
                        // prior verified ownership, or a 4-player room where all other players have distinct positive spawns).
                        bool fourPlayerDistinct = players.Count >= 4 && zeroClaims == 1 && claimCounts.Count == players.Count;
                        if (!corroboratedByInitialPos && !corroboratedByPrior && !fourPlayerDistinct)
                            p.BornNodeId = -1;
                    }
                }
            }
        }

        private static bool TryComputeNextHpFromEffect(
            int currentHp,
            int currentMaxHp,
            object hpObjRaw,
            out int nextHp,
            out int nextMaxHp,
            out bool isDamageReceipt)
        {
            dynamic hpObj = hpObjRaw;
            nextHp = currentHp;
            nextMaxHp = currentMaxHp;
            isDamageReceipt = false;
            if (hpObj == null) return false;

            bool hasRealFields = HasRealHpSchema((object)hpObj);
            int realHp = 0, realChangeHp = 0;
            if (hasRealFields)
            {
                try
                {
                    realHp = (int)hpObj.RealHp;
                    realChangeHp = (int)hpObj.RealChangeHp;
                }
                catch { hasRealFields = false; }
            }
            int maxHp = 0, currHp = 0, oriHp = 0, changeHp = 0;
            try { maxHp = (int)hpObj.MaxHp; } catch { }
            try { currHp = (int)hpObj.CurrHp; } catch { }
            try { oriHp = (int)hpObj.OriHp; } catch { }
            try { changeHp = (int)hpObj.ChangeHp; } catch { }

            if (maxHp > 0) nextMaxHp = maxHp;
            else if (nextMaxHp <= 0 && currentHp > 0) nextMaxHp = Math.Max(currentHp, Math.Max(realHp, currHp));
            int effectiveReportedMax = maxHp > 0 ? maxHp : nextMaxHp;
            if (hasRealFields)
            {
                nextHp = LiveHpFormula.Apply(currentHp, nextMaxHp, realHp, realChangeHp, effectiveReportedMax);
                // Any non-healing eff.Hp payload from a damage cause (including 0-damage shield/Hospital absorption)
                // is an authentic damage receipt (verified on 1789998148868925 R7 F2047).
                isDamageReceipt = changeHp <= 0 && realChangeHp <= 0;
            }
            else if (maxHp > 0 || oriHp > 0 || changeHp != 0 || currHp > 0)
            {
                nextHp = Math.Max(0, currHp);
                isDamageReceipt = changeHp <= 0 && (changeHp < 0 || nextHp < currentHp);
            }
            return true;
        }

        private static bool HasEmptyCausePlaceEffect(dynamic attr)
        {
            if (attr?.EffectDatas == null) return false;
            int causeId = 0;
            try { if (attr.Cause != null) causeId = (int)attr.Cause.Id; } catch { }
            if (causeId != 0) return false;
            foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
            {
                if (eff?.Place?.Place != null && (int)eff.Place.Place.NodeId >= 0) return true;
            }
            return false;
        }

        private static List<TrackedPlayer> BuildTrackedPlayers(Dictionary<long, UnitSim> players, int curLayoutGen)
        {
            var list = new List<TrackedPlayer>(players.Count);
            foreach (var p in players.Values)
            {
                if (p == null) continue;
                bool staleLayout = p.LayoutGeneration != curLayoutGen;
                list.Add(new TrackedPlayer
                {
                    PlayerId = p.Id,
                    Slot = p.Slot,
                    LandId = p.NodeId,
                    IsAlive = p.Hp > 0,
                    IsConfirmedAbsent = p.IsConfirmedAbsent,
                    IsPresenceQuarantined = staleLayout,
                    IsTargetable = !p.NotSelect && !p.IsConfirmedAbsent && !staleLayout,
                    CanBeAttacked = !p.BuffIds.Contains(1270202) && !p.IsConfirmedAbsent && !staleLayout,
                    Gold = p.Gold,
                    CrimeNum = MonsterProjectionRules.ResolveEffectiveCrimeNum(p.CrimeNum, p.CrimeBuffProgress),
                    HasProblemStudentMark = p.BuffIds.Contains(2101001),
                    HasMandarinDuckMark = p.BuffIds.Contains(10470101)
                });
            }
            return list;
        }

        private static void EvaluateTurnStartBossLock(
            UnitSim m,
            BoardGraph board,
            Dictionary<long, UnitSim> players,
            int turnStartLandId,
            int curLayoutGen,
            int turnSeq,
            ref long eventOrderSeq)
        {
            if (m == null || board == null || players == null) return;
            if (m.HeroId != 1018 && m.HeroId != 1047) return;
            if (m.LayoutGeneration != curLayoutGen) return;
            int startLand = turnStartLandId >= 0 ? turnStartLandId : m.NodeId;
            if (!board.Contains(startLand)) return;

            var trackedPlayers = BuildTrackedPlayers(players, curLayoutGen);
            long nearestMarked = MonsterProjectionRules.TrySelectTurnStartBossTarget(board, m.HeroId, startLand, trackedPlayers);
            m.BossLock.EvaluateTurnStart(nearestMarked, turnSeq, ++eventOrderSeq);
            m.BossTargetId = m.BossLock.ActiveBossTargetId;
        }

        private static List<LiveBuffEntry> ExtractBuffEntriesFromEffect(dynamic buffOp, int op, List<long> rawSourceIds = null)
        {
            var entries = new List<LiveBuffEntry>();
            if (buffOp == null) return entries;

            void AppendMap(dynamic buffsMap)
            {
                if (buffsMap == null) return;
                foreach (dynamic kv in (IEnumerable)buffsMap)
                {
                    if (kv?.Value == null) continue;
                    dynamic bv = kv.Value;
                    long uid = 0;
                    try { uid = (long)bv.UniqueId; } catch { }
                    if (uid == 0) { try { uid = Convert.ToInt64(kv.Key); } catch { } }
                    int bid = 0;
                    try { bid = (int)bv.BuffId; } catch { }
                    int prog = 0;
                    try { prog = (int)bv.Progress; } catch { }
                    long rawSrc = 0;
                    try { if (bv.Source != null) rawSrc = Convert.ToInt64(bv.Source.Id); } catch { }
                    int srcSkill = (rawSrc >= int.MinValue && rawSrc <= int.MaxValue) ? (int)rawSrc : -1;
                    entries.Add(new LiveBuffEntry(uid, bid, prog, srcSkill, hasExplicitKey: true));
                    rawSourceIds?.Add(rawSrc);
                }
            }

            if (op == 0)
            {
                // V13-R1-M20 / D3-M4: Shipped BuffLogic.<OnBuffChanged> reads ONLY eff.Buff.Buffs for Full (Op == 0),
                // even when singular eff.Buff.Buff is also populated!
                AppendMap(buffOp.Buffs);
            }
            else if (buffOp.Buff != null)
            {
                dynamic bv = buffOp.Buff;
                long uid = 0;
                try { uid = (long)bv.UniqueId; } catch { }
                int bid = 0;
                try { bid = (int)bv.BuffId; } catch { }
                int prog = 0;
                try { prog = (int)bv.Progress; } catch { }
                long rawSrc = 0;
                try { if (bv.Source != null) rawSrc = Convert.ToInt64(bv.Source.Id); } catch { }
                int srcSkill = (rawSrc >= int.MinValue && rawSrc <= int.MaxValue) ? (int)rawSrc : -1;
                entries.Add(new LiveBuffEntry(uid, bid, prog, srcSkill, hasExplicitKey: true));
                rawSourceIds?.Add(rawSrc);
            }
            else if (buffOp.Buffs != null)
            {
                AppendMap(buffOp.Buffs);
            }
            return entries;
        }

        private static bool ApplyAttr(dynamic attr, BoardGraph board, Dictionary<long, UnitSim> players, Dictionary<long, UnitSim> monsters, bool fromSkillMove, long curTurnActor, int curLayoutGen, CertificationSummary summary, out bool curActorLeftTile, Dictionary<int, int> curLandTypes = null, int curRound = 0, Dictionary<long, List<int>> intermediatePriorAtksByMonster = null)
        {
            bool thiefStole = false;
            curActorLeftTile = false;
            if (attr?.EffectDatas == null) return false;
            long attrOwner = (long)attr.PlayerId;
            int causeSkillId = 0;
            try { if (attr.Cause != null) causeSkillId = (int)attr.Cause.Id; } catch { }
            SkillMoveKind displacementKind = SkillMoveClassifier.IdentifyActiveDisplacementSkill(causeSkillId);

            bool actorIsThief = curTurnActor != 0 && attrOwner == curTurnActor &&
                monsters.TryGetValue(curTurnActor, out var curM) && MonsterClassifier.TryClassifyThief(curM.MonsterType) == true;

            foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
            {
                if (eff == null) continue;
                long pid = (long)eff.PlayerId;
                UnitSim target = null;
                if (!players.TryGetValue(pid, out target)) monsters.TryGetValue(pid, out target);

                if (curLandTypes != null)
                {
                    try
                    {
                        if (eff.LandTypeChange != null)
                        {
                            int ltcNode = (int)eff.LandTypeChange.NodeId;
                            int ltcNewType = (int)eff.LandTypeChange.NewLandType;
                            if (ltcNode >= 0) curLandTypes[ltcNode] = ltcNewType;
                        }
                    }
                    catch { }
                }

                try
                {
                    if (eff.Atk != null)
                    {
                        long atkPid = pid;
                        try { long nested = (long)eff.Atk.PlayerId; if (nested > 0) atkPid = nested; } catch { }
                        if (monsters.TryGetValue(atkPid, out var atkTarget))
                        {
                            int nextAtk = (int)eff.Atk.CurrAtk;
                            if (intermediatePriorAtksByMonster != null && atkTarget.HasLiveAttack && atkTarget.LiveAttack != nextAtk)
                            {
                                if (!intermediatePriorAtksByMonster.TryGetValue(atkPid, out var prevList))
                                {
                                    prevList = new List<int>(2);
                                    intermediatePriorAtksByMonster[atkPid] = prevList;
                                }
                                prevList.Add(atkTarget.LiveAttack);
                            }
                            atkTarget.LiveAttack = nextAtk;
                            atkTarget.HasLiveAttack = true;
                        }
                    }
                }
                catch { }

                try
                {
                    if (eff.ModifyNum != null)
                    {
                        long modPid = pid;
                        try { long nested = (long)eff.ModifyNum.PlayerId; if (nested > 0) modPid = nested; } catch { }
                        if (players.TryGetValue(modPid, out var modTarget))
                        {
                            modTarget.ModityNum = (int)eff.ModifyNum.CurrNum;
                        }
                    }
                }
                catch { }

                try
                {
                    if (eff.Card != null && eff.Card.Cards != null)
                    {
                        // V13-R1-M18: Prefer nested eff.Card.PlayerId (>0) over outer fallbacks!
                        long cardPid = 0;
                        try { long nested = (long)eff.Card.PlayerId; if (nested > 0) cardPid = nested; } catch { }
                        if (cardPid <= 0) cardPid = pid > 0 ? pid : attrOwner;
                        if (players.TryGetValue(cardPid, out var cardTarget))
                        {
                            int cnt = 0;
                            foreach (var _ in (IEnumerable)eff.Card.Cards) cnt++;
                            cardTarget.HandCardCount = cnt;
                            cardTarget.HasHandCardCount = true;
                        }
                    }
                }
                catch { }

                if (eff.Hp != null)
                {
                    // R7-H1 + R8-H6: Honor positive nested Hp.PlayerId and select LiveHpFormula by schema
                    // availability (RealHp/RealChangeHp properties exist) so max-HP-only updates (RealHp=0,
                    // RealChangeHp=0, MaxHp=8, CurrHp=0) never fall through to legacy CurrHp=0 and kill living units!
                    long hpPid = pid;
                    try { long nested = (long)eff.Hp.PlayerId; if (nested > 0) hpPid = nested; } catch { }
                    UnitSim hpTarget = target;
                    if (hpPid != pid)
                    {
                        if (!players.TryGetValue(hpPid, out hpTarget)) monsters.TryGetValue(hpPid, out hpTarget);
                    }
                    if (hpTarget != null)
                    {
                        int preHpForAzusa = hpTarget.Hp;
                        TryComputeNextHpFromEffect(hpTarget.Hp, hpTarget.MaxHp, (object)eff.Hp, out int computedHp, out int computedMaxHp, out _);
                        if (hpTarget.IsMonster && hpTarget.HeroId == MonsterDiceModel.HeroIdDreamAzusa_1026)
                        {
                            int chgVal = 0, rChgVal = 0;
                            try { chgVal = (int)eff.Hp.ChangeHp; } catch { }
                            try { rChgVal = (int)eff.Hp.RealChangeHp; } catch { }
                            int singleHit = Math.Max(Math.Max(-chgVal, -rChgVal), preHpForAzusa - computedHp);
                            if (singleHit > MonsterDiceModel.DreamSingleHitDisableThreshold)
                            {
                                hpTarget.AzusaNextTurnDisabled = true;
                            }
                        }
                        hpTarget.MaxHp = computedMaxHp;
                        hpTarget.Hp = computedHp;
                    }
                }
                if (target != null && eff.Gold != null)
                {
                    int chg = (int)eff.Gold.ChangeGold;
                    target.Gold = (int)eff.Gold.CurrGold;
                    if (actorIsThief && !target.IsMonster && chg < 0) thiefStole = true;
                }
                if (target != null && eff.CrimeNum != null) target.CrimeNum = Math.Max(0, (int)eff.CrimeNum.CurrNum);
                if (target != null && eff.NotSelect != null) target.NotSelect = (bool)eff.NotSelect.NotSelect;
                try
                {
                    if (eff.AddMove != null)
                    {
                        long amPid = pid;
                        try { long nested = (long)eff.AddMove.PlayerId; if (nested > 0) amPid = nested; } catch { }
                        if (players.TryGetValue(amPid, out var amTarget) || monsters.TryGetValue(amPid, out amTarget))
                        {
                            amTarget.ExtraAddMove = (int)eff.AddMove.CurrAddMove;
                        }
                    }
                }
                catch { }
                if (eff.Disappear != null)
                {
                    long disPid = pid;
                    try { long nested = (long)eff.Disappear.PlayerId; if (nested > 0) disPid = nested; } catch { }
                    if (monsters.TryGetValue(disPid, out var disMonster))
                    {
                        disMonster.Hp = 0;
                        disMonster.IsConfirmedAbsent = true;
                    }
                    else if (players.TryGetValue(disPid, out var disPlayer))
                    {
                        disPlayer.Hp = 0;
                        disPlayer.IsConfirmedAbsent = true;
                    }
                }

                if (eff.Buff != null)
                {
                    long buffPid = pid;
                    try { long nested = (long)eff.Buff.PlayerId; if (nested > 0) buffPid = nested; } catch { }
                    if (players.TryGetValue(buffPid, out var buffTarget) || monsters.TryGetValue(buffPid, out buffTarget))
                    {
                        int op = Convert.ToInt32(eff.Buff.Op);
                        var entries = ExtractBuffEntriesFromEffect(eff.Buff, op);
                        // R2-M2: Apply 10150101 stack-loss ATK decrement SEQUENTIALLY per effect so same-packet
                        // eff.Atk followed by eff.Buff(delete 10150101) AND separate buff-only purges both drop ATK,
                        // while any subsequent authoritative eff.Atk cleanly overwrites it!
                        int pre1015 = (buffTarget.IsMonster && buffTarget.HasLiveAttack)
                            ? buffTarget.BuffMap.CountBuffInstances(MonsterDiceModel.BuffIdFirecrackerAtkPlusOne_10150101)
                            : 0;
                        // Handles op 0 (full replace), op 1 (insert), op 2 (delete by UniqueId), op 3 (change).
                        buffTarget.BuffMap.ApplyOperation(op, entries, causeSkillId);
                        buffTarget.SyncBuffSummary();
                        if (buffTarget.IsMonster && buffTarget.HasLiveAttack && pre1015 > 0)
                        {
                            int post1015 = buffTarget.BuffMap.CountBuffInstances(MonsterDiceModel.BuffIdFirecrackerAtkPlusOne_10150101);
                            int lost = pre1015 - post1015;
                            if (lost > 0)
                            {
                                int nextAtk = Math.Max(0, buffTarget.LiveAttack - lost);
                                if (intermediatePriorAtksByMonster != null && nextAtk != buffTarget.LiveAttack)
                                {
                                    if (!intermediatePriorAtksByMonster.TryGetValue(buffTarget.Id, out var prevList))
                                    {
                                        prevList = new List<int>(2);
                                        intermediatePriorAtksByMonster[buffTarget.Id] = prevList;
                                    }
                                    prevList.Add(buffTarget.LiveAttack);
                                }
                                buffTarget.LiveAttack = nextAtk;
                            }
                        }
                    }
                }

                if (target != null && eff.Place != null && eff.Place.Place != null)
                {
                    dynamic pl = eff.Place.Place;
                    int oldNode = target.NodeId;
                    int newNode = (int)pl.NodeId;
                    int newBack = (int)pl.BackNodeId;
                    int[] newFront = ToIntArray((IEnumerable)pl.FrontNodeIds);

                    // Teleports/displacements may cross non-adjacent tiles, but any non-negative destination
                    // on a loaded board layout MUST exist on that layout; otherwise fail GATE 0 integrity.
                    if (newNode >= 0 && board != null && !board.Contains(newNode))
                    {
                        summary?.RecordIllegalMoveEdge($"{summary.RequestedReplayId} ApplyAttr.Place(fromSkillMove={fromSkillMove},cause={causeSkillId}) unit={target.Id}(m={target.IsMonster},h={target.HeroId}) {oldNode}->{newNode}");
                        continue;
                    }

                    bool layoutChangedForTarget = newNode >= 0 && target.LayoutGeneration != curLayoutGen;
                    bool tileChanged = newNode >= 0 && (newNode != oldNode || layoutChangedForTarget);
                    int oldBack = target.BackNodeId;
                    if (newNode >= 0)
                    {
                        target.NodeId = newNode;
                        target.LayoutGeneration = curLayoutGen;
                    }
                    target.BackNodeId = newBack;
                    if (!target.IsMonster)
                    {
                        if (tileChanged && !layoutChangedForTarget && newBack < 0 && oldBack >= 0 && board != null && board.Contains(oldBack))
                        {
                            target.PreTeleportBackNodeId = oldBack;
                            target.PreTeleportLandingNodeId = newNode;
                        }
                        else if (tileChanged || newBack >= 0)
                        {
                            target.PreTeleportBackNodeId = -1;
                            target.PreTeleportLandingNodeId = -1;
                        }
                    }
                    if (tileChanged)
                    {
                        // Always replace FrontNodeIds on tile change (including empty []) so stale old-tile
                        // facing can never leak onto the new tile.
                        target.FrontNodeIds = newFront;
                    }
                    else if (newFront.Length > 0)
                    {
                        target.FrontNodeIds = newFront;
                    }

                    // Record displacement (From -> To) pair for BOTH 1040.Place and 1096.Place so subsequent
                    // MoveS2C echoes (standalone or prefix-merged) are stripped accurately without false illegal edges.
                    // Leaving a tile ALWAYS clears any prior PendingSkillMove* tag immediately so returning to the old
                    // tile via an ordinary Place can NEVER reactivate an expired skill tag.
                    if (tileChanged)
                    {
                        if (!target.IsMonster) target.RemainingRollSteps = -1;
                        if (!layoutChangedForTarget)
                        {
                            target.PendingDisplacementHops.Add((oldNode, newNode));
                        }
                        target.PendingSkillMoveKind = SkillMoveKind.None;
                        target.PendingSkillMoveLandId = -1;
                        target.PendingSkillMovePushDirId = -1;
                        target.PendingSkillMovePushFromId = -1;
                        if (curTurnActor != 0 && target.Id == curTurnActor)
                        {
                            // Leaving the current tile invalidates tile-scoped combat/steal flags IMMEDIATELY
                            // even if a subsequent effect in the same 1040 moves the actor back (F->G->F).
                            curActorLeftTile = true;
                            thiefStole = false;
                        }
                    }

                    if (target.IsMonster && displacementKind != SkillMoveKind.None && newNode >= 0)
                    {
                        bool sameTileDuplicateLingling =
                            !tileChanged &&
                            displacementKind == SkillMoveKind.LinglingPush &&
                            target.PendingSkillMoveKind == SkillMoveKind.LinglingPush &&
                            target.PendingSkillMoveLandId == newNode &&
                            target.PendingSkillMovePushFromId >= 0;

                        target.PendingSkillMoveKind = displacementKind;
                        target.PendingSkillMoveLandId = newNode;
                        if (!sameTileDuplicateLingling)
                        {
                            target.PendingSkillMovePushDirId = -1;
                            target.PendingSkillMovePushFromId = -1;
                            if (displacementKind == SkillMoveKind.LinglingPush)
                            {
                                // Unified predecessor priority matching Runtime MonsterStateTracker:
                                // (1) existing confirmed Lingling direction on duplicate same-tile Place,
                                // (2) previous tile when tileChanged on same layout,
                                // (3) valid in-board protocol BackNodeId != newNode,
                                // (4) fallback to caster position.
                                int pushOrigin = (tileChanged && !layoutChangedForTarget)
                                    ? oldNode
                                    : (newBack >= 0 && newBack != newNode && board != null && board.Contains(newBack) ? newBack : -1);
                                int casterLand = players.TryGetValue(attrOwner, out var casterUnit) && casterUnit.LayoutGeneration == curLayoutGen
                                    ? casterUnit.NodeId
                                    : -1;
                                SkillMoveClassifier.InferLinglingPushDirection(board, pushOrigin, newNode, casterLand, out int pushDir, out int pushFrom);
                                target.PendingSkillMovePushDirId = pushDir;
                                target.PendingSkillMovePushFromId = pushFrom;
                            }
                        }
                    }
                }
            }
            return thiefStole;
        }
    }
}
