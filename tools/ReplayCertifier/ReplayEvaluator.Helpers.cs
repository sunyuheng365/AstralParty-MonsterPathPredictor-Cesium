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
                    if (state == StreamLifecycleState.Unstarted && cmd == 1018)
                    {
                        if (decoder != null && !IsValidSetupMonsterRefresh(decoder, bytes, f.Offset, f.Length))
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

        // Mutators can spawn monsters before 1003. Validate the payload but let the room snapshot
        // initialise the roster. Protobuf also successfully parses messages containing only unknown fields.
        private static bool IsValidSetupMonsterRefresh(IProtocolDecoder decoder, byte[] bytes, int offset, int length)
        {
            dynamic refresh = decoder.TryDecode("party.protocol.MonsterRefreshS2C", bytes, offset, length);
            return refresh?.Monster?.Hero != null && (long)refresh.Monster.Id > 0 && (int)refresh.Monster.Hero.HeroId > 0;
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

        private static bool TryGetMarkChange(dynamic effect, out int markNum)
        {
            markNum = 0;
            try
            {
                if (effect.MarkNum == null) return false;
                markNum = Math.Max(0, (int)effect.MarkNum.CurrNum);
                return true;
            }
            catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return false; }
        }

        private static int TryReadMarkNum(dynamic hero)
        {
            if (hero == null) return 0;
            try
            {
                int m = (int)hero.MarkNum;
                return m > 0 ? m : 0;
            }
            catch
            {
                return 0;
            }
        }

        private static int[] ToIntArray(IEnumerable items)
        {
            if (items == null) return Array.Empty<int>();
            var list = new List<int>();
            foreach (var x in items) list.Add(Convert.ToInt32(x));
            return list.ToArray();
        }

        private static int ReadUniqueNum(dynamic hero)
        {
            try { return (int)hero.UniqueNum; } catch { return 0; }
        }

        private static int ReadMonsterIndex(dynamic hero)
        {
            try { return (int)hero.MonsterIndex; } catch { return 0; }
        }

        private static bool RewindsCompletedUnit(IEnumerable snapshotUnits, Dictionary<long, UnitSim> units)
        {
            if (snapshotUnits == null) return false;
            foreach (dynamic unit in snapshotUnits)
            {
                if (unit?.Hero == null) continue;
                if (!units.TryGetValue((long)unit.Id, out var prior) || !prior.ConfirmedActionEnd)
                    continue;
                // Completion can regress even while another unit is acting. A replacement
                // with the same ID starts unfinished without rewinding the active turn.
                try
                {
                    dynamic hero = unit.Hero;
                    if (!(bool)hero.ActionEnd &&
                        prior.SameIncarnation((int)hero.HeroId, ReadUniqueNum((object)hero),
                            prior.IsMonster ? ReadMonsterIndex((object)hero) : 0))
                        return true;
                }
                catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
            }
            return false;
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
            int initMonsterIndex = isMonster ? ReadMonsterIndex((object)h) : 0;
            int initUniqueNum = ReadUniqueNum((object)h);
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
                MarkNum = TryReadMarkNum(h),
                NotSelect = (bool)h.NotSelect,
                IsConfirmedAbsent = false,
                LayoutGeneration = layoutGeneration,
                Incarnation = incarnation,
                BossLock = new BossTargetLockState { LastEvaluatedTurnSequence = -1, ClearedTurnSequence = -1 }
            };
            try { u.ConfirmedActionEnd = (bool)h.ActionEnd; } catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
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

            if (hasRealFields)
            {
                // BattleProperty.OnLifeChanged stores the reported cap even when it is zero.
                nextMaxHp = Math.Max(0, maxHp);
                nextHp = LiveHpFormula.Apply(currentHp, currentMaxHp, realHp, realChangeHp, maxHp);
                // Any non-healing eff.Hp payload from a damage cause (including 0-damage shield/Hospital absorption)
                // is an authentic damage receipt (verified on 1789998148868925 R7 F2047).
                isDamageReceipt = changeHp <= 0 && realChangeHp <= 0;
            }
            else if (maxHp > 0 || oriHp > 0 || changeHp != 0 || currHp > 0)
            {
                if (maxHp > 0) nextMaxHp = maxHp;
                if (maxHp > 0 && oriHp == 0 && changeHp == 0 && currHp == 0)
                {
                    nextHp = Math.Min(Math.Max(0, currentHp), nextMaxHp);
                    isDamageReceipt = false;
                }
                else
                {
                    nextHp = Math.Max(0, currHp);
                    isDamageReceipt = changeHp <= 0 && (changeHp < 0 || nextHp < currentHp);
                }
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
                    IsConfirmedAbsent = p.IsPermanentlyAbsent,
                    IsPresenceQuarantined = staleLayout || p.AbsorbedByCasterId > 0,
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

        private static bool IsAuthoritativeAbsoluteHpEffect(object hpObjRaw)
        {
            if (hpObjRaw == null) return false;
            dynamic hp = hpObjRaw;
            bool hasReal = HasRealHpSchema(hpObjRaw);
            int currHp = 0, realHp = 0;
            try { currHp = (int)hp.CurrHp; } catch { }
            if (hasReal)
            {
                try { realHp = (int)hp.RealHp; } catch { hasReal = false; }
                if (hasReal) return realHp > 0 && (currHp == 0 || currHp == realHp);
            }
            return !TryExtractCapOnlyMaxHp(hpObjRaw, out _) && currHp > 0;
        }

        internal static bool ApplyAttr(dynamic attr, BoardGraph board,
            Dictionary<long, UnitSim> players, Dictionary<long, UnitSim> monsters, bool fromSkillMove,
            long curTurnActor, int curLayoutGen, CertificationSummary summary, out bool curActorLeftTile,
            Dictionary<int, int> curLandTypes = null, int curRound = 0,
            Dictionary<long, List<int>> intermediatePriorAtksByMonster = null, HashSet<int> skipHpEffIndices = null,
            HashSet<int> skipBuffEffIndices = null, int currentFrameIdx = -1,
            ReplayMechanicAuditor auditor = null, int lastIncarnationAtReceipt = int.MaxValue)
        {
            bool thiefStole = false;
            curActorLeftTile = false;
            if (attr?.EffectDatas == null) return false;
            long attrOwner = (long)attr.PlayerId;
            long rawCauseId = 0;
            try { if (attr.Cause != null) rawCauseId = (long)attr.Cause.Id; } catch { }
            int causeSkillId = (rawCauseId >= int.MinValue && rawCauseId <= int.MaxValue) ? (int)rawCauseId : 0;
            SkillMoveKind displacementKind = SkillMoveClassifier.IdentifyActiveDisplacementSkill(causeSkillId);
            long linglingCaster = 0;
            if (attrOwner > 0 && (causeSkillId == 12801 || causeSkillId == 12802))
            {
                try { if (Convert.ToInt32(attr.Cause.S) == CraneCauseSourceSkill) linglingCaster = attrOwner; } catch { }
            }

            bool actorIsThief = curTurnActor != 0 && attrOwner == curTurnActor &&
                monsters.TryGetValue(curTurnActor, out var curM) && MonsterClassifier.TryClassifyThief(curM.MonsterType) == true;

            int effIdx = -1;
            foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
            {
                effIdx++;
                if (eff == null) continue;
                long pid = (long)eff.PlayerId;
                UnitSim target = null;
                if (!players.TryGetValue(pid, out target)) monsters.TryGetValue(pid, out target);
                // The mover can survive a replacement of a different 1096 recipient.
                if (target != null && target.Incarnation > lastIncarnationAtReceipt) target = null;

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
                            // Deferred 1096 data and another actor's end are not turn boundaries.
                            if (!fromSkillMove && modPid > 0 && (curTurnActor == 0 || curTurnActor == modPid) &&
                                (bool)eff.ModifyNum.IsActionEnd)
                                modTarget.ConfirmedActionEnd = true;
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

                // HP and AddMove dispatch to the outer effect recipient, like Gold and CrimeNum.
                if (target != null && eff.Hp != null && (skipHpEffIndices == null || !skipHpEffIndices.Contains(effIdx)))
                {
                    int preHpForAzusa = target.Hp;
                    TryComputeNextHpFromEffect(target.Hp, target.MaxHp, (object)eff.Hp, out int computedHp, out int computedMaxHp, out _);
                    if (target.IsMonster && target.HeroId == MonsterDiceModel.HeroIdDreamAzusa_1026)
                    {
                        int chgVal = 0, rChgVal = 0;
                        try { chgVal = (int)eff.Hp.ChangeHp; } catch { }
                        try { rChgVal = (int)eff.Hp.RealChangeHp; } catch { }
                        int singleHit = Math.Max(Math.Max(-chgVal, -rChgVal), preHpForAzusa - computedHp);
                        if (singleHit > MonsterDiceModel.DreamSingleHitDisableThreshold)
                        {
                            target.AzusaNextTurnDisabled = true;
                        }
                    }
                    target.MaxHp = computedMaxHp;
                    target.Hp = computedHp;
                    if (target.HasAmbiguousHp &&
                        (computedHp <= 0 ||
                         (currentFrameIdx > target.AmbiguousHpMinClearAfterFrameIdx &&
                          IsAuthoritativeAbsoluteHpEffect((object)eff.Hp))))
                    {
                        target.HasAmbiguousHp = false;
                        target.AmbiguousHpMinClearAfterFrameIdx = -1;
                    }
                }
                if (target != null && eff.Gold != null)
                {
                    int chg = (int)eff.Gold.ChangeGold;
                    target.Gold = (int)eff.Gold.CurrGold;
                    if (actorIsThief && !target.IsMonster && chg < 0) thiefStole = true;
                }
                if (target != null && eff.CrimeNum != null) target.CrimeNum = Math.Max(0, (int)eff.CrimeNum.CurrNum);
                if (target != null && TryGetMarkChange((object)eff, out int markNum))
                    target.MarkNum = markNum;
                if (target != null && target.IsMonster)
                    auditor?.OnMonsterEffectApplied(target, (object)eff, fromSkillMove);
                if (target != null && eff.NotSelect != null) target.NotSelect = (bool)eff.NotSelect.NotSelect;
                try
                {
                    if (target != null && eff.AddMove != null)
                        target.ExtraAddMove = (int)eff.AddMove.CurrAddMove;
                }
                catch { }
                if (eff.Disappear != null)
                {
                    long disPid = pid;
                    try { long nested = (long)eff.Disappear.PlayerId; if (nested > 0) disPid = nested; } catch { }
                    if ((linglingCaster == 0 || pid <= 0 || pid == disPid) &&
                        (monsters.TryGetValue(disPid, out var hidden) || players.TryGetValue(disPid, out hidden)))
                    {
                        // Absorption temporarily hides this incarnation. A real despawn is irreversible.
                        if (!hidden.IsPermanentlyAbsent)
                            hidden.AbsorbedByCasterId = linglingCaster;
                        hidden.IsConfirmedAbsent = true;
                        if (linglingCaster == 0)
                        {
                            hidden.Hp = 0;
                            hidden.HasAmbiguousHp = false;
                            hidden.AmbiguousHpMinClearAfterFrameIdx = -1;
                        }
                        else
                        {
                            hidden.PendingDisplacementHops.Clear();
                            hidden.PendingSkillMoveKind = SkillMoveKind.None;
                        }
                    }
                }

                if (eff.Buff != null && (skipBuffEffIndices == null || !skipBuffEffIndices.Contains(effIdx)))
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
                        buffTarget.BuffMap.ApplyOperation(op, entries, rawCauseId);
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

                if (eff.Place != null && eff.Place.Place != null)
                {
                    long placePid = pid;
                    try { long nested = (long)eff.Place.PlayerId; if (nested > 0) placePid = nested; } catch { }
                    UnitSim placeTarget = target;
                    if (placePid != pid)
                    {
                        if (!players.TryGetValue(placePid, out placeTarget)) monsters.TryGetValue(placePid, out placeTarget);
                    }
                    if (placeTarget == null) continue;

                    dynamic pl = eff.Place.Place;
                    int oldNode = placeTarget.NodeId;
                    int newNode = (int)pl.NodeId;
                    int newBack = (int)pl.BackNodeId;
                    int[] newFront = ToIntArray((IEnumerable)pl.FrontNodeIds);

                    // Teleports/displacements may cross non-adjacent tiles, but any non-negative destination
                    // on a loaded board layout MUST exist on that layout; otherwise fail GATE 0 integrity.
                    if (newNode >= 0 && board != null && !board.Contains(newNode))
                    {
                        summary?.RecordIllegalMoveEdge($"{summary.RequestedReplayId} ApplyAttr.Place(fromSkillMove={fromSkillMove},cause={rawCauseId}) unit={placeTarget.Id}(m={placeTarget.IsMonster},h={placeTarget.HeroId}) {oldNode}->{newNode}");
                        continue;
                    }

                    if (placeTarget.AbsorbedByCasterId > 0)
                    {
                        if (newNode < 0 || eff.Disappear != null || linglingCaster != placeTarget.AbsorbedByCasterId ||
                            (pid > 0 && pid != placePid)) continue;
                        placeTarget.AbsorbedByCasterId = 0;
                        placeTarget.IsConfirmedAbsent = false;
                    }

                    bool layoutChangedForTarget = newNode >= 0 && placeTarget.LayoutGeneration != curLayoutGen;
                    bool tileChanged = newNode >= 0 && (newNode != oldNode || layoutChangedForTarget);
                    int oldBack = placeTarget.BackNodeId;
                    if (newNode >= 0)
                    {
                        placeTarget.NodeId = newNode;
                        placeTarget.LayoutGeneration = curLayoutGen;
                    }
                    placeTarget.BackNodeId = newBack;
                    if (!placeTarget.IsMonster)
                    {
                        if (tileChanged && !layoutChangedForTarget && newBack < 0 && oldBack >= 0 && board != null && board.Contains(oldBack))
                        {
                            placeTarget.PreTeleportBackNodeId = oldBack;
                            placeTarget.PreTeleportLandingNodeId = newNode;
                        }
                        else if (tileChanged || newBack >= 0)
                        {
                            placeTarget.PreTeleportBackNodeId = -1;
                            placeTarget.PreTeleportLandingNodeId = -1;
                        }
                    }
                    if (tileChanged)
                    {
                        // Always replace FrontNodeIds on tile change (including empty []) so stale old-tile
                        // facing can never leak onto the new tile.
                        placeTarget.FrontNodeIds = newFront;
                    }
                    else if (newFront.Length > 0)
                    {
                        placeTarget.FrontNodeIds = newFront;
                    }

                    // Record displacement (From -> To) pair for BOTH 1040.Place and 1096.Place so subsequent
                    // MoveS2C echoes (standalone or prefix-merged) are stripped accurately without false illegal edges.
                    // Leaving a tile ALWAYS clears any prior PendingSkillMove* tag immediately so returning to the old
                    // tile via an ordinary Place can NEVER reactivate an expired skill tag.
                    if (tileChanged)
                    {
                        if (!placeTarget.IsMonster) placeTarget.RemainingRollSteps = -1;
                        if (!layoutChangedForTarget)
                        {
                            placeTarget.PendingDisplacementHops.Add((oldNode, newNode));
                        }
                        placeTarget.PendingSkillMoveKind = SkillMoveKind.None;
                        placeTarget.PendingSkillMoveLandId = -1;
                        placeTarget.PendingSkillMovePushDirId = -1;
                        placeTarget.PendingSkillMovePushFromId = -1;
                        if (curTurnActor != 0 && placeTarget.Id == curTurnActor)
                        {
                            // Leaving the current tile invalidates tile-scoped combat/steal flags IMMEDIATELY
                            // even if a subsequent effect in the same 1040 moves the actor back (F->G->F).
                            curActorLeftTile = true;
                            thiefStole = false;
                        }
                    }

                    if (placeTarget.IsMonster && displacementKind != SkillMoveKind.None && newNode >= 0)
                    {
                        bool validBack = newBack >= 0 && newBack != newNode && board != null && board.Contains(newBack);
                        bool directIncoming = validBack && board.IsValidNeighbor(newBack, newNode);
                        bool sameTileDuplicateLingling =
                            !tileChanged &&
                            displacementKind == SkillMoveKind.LinglingPush &&
                            placeTarget.PendingSkillMoveKind == SkillMoveKind.LinglingPush &&
                            placeTarget.PendingSkillMoveLandId == newNode &&
                            placeTarget.PendingSkillMovePushFromId >= 0 &&
                            (!directIncoming || newBack == placeTarget.PendingSkillMovePushFromId);

                        placeTarget.PendingSkillMoveKind = displacementKind;
                        placeTarget.PendingSkillMoveLandId = newNode;
                        if (!sameTileDuplicateLingling)
                        {
                            placeTarget.PendingSkillMovePushDirId = -1;
                            placeTarget.PendingSkillMovePushFromId = -1;
                            if (displacementKind == SkillMoveKind.LinglingPush)
                            {
                                // Match the runtime's direct incoming edge before inferring from a possibly multi-hop origin.
                                if (directIncoming)
                                {
                                    placeTarget.PendingSkillMovePushFromId = newBack;
                                    var forward = board.GetForwardNeighbors(newNode, newBack);
                                    if (forward.Count == 1) placeTarget.PendingSkillMovePushDirId = forward[0];
                                }
                                else
                                {
                                    int origin = tileChanged && !layoutChangedForTarget && oldNode >= 0 ? oldNode : validBack ? newBack : -1;
                                    int casterLand = players.TryGetValue(attrOwner, out var casterUnit) && casterUnit.LayoutGeneration == curLayoutGen
                                        ? casterUnit.NodeId : -1;
                                    SkillMoveClassifier.InferLinglingPushDirection(board, origin, newNode, casterLand,
                                        out placeTarget.PendingSkillMovePushDirId, out placeTarget.PendingSkillMovePushFromId);
                                }
                            }
                        }
                    }
                }
            }
            return thiefStole;
        }

        private const int CraneCauseSourceUnknown = 0;
        private const int CraneCauseSourceSkill = 1;
        private const int CraneCauseSourceHeroBuff = 7;
        private const int CraneCauseSourceLandBuff = 8;
        private const int BuffIdMandarinDuck_10470101 = 10470101;
        private const int MandarinDuckReunionHealAmount = 2;
        private const int DamageTypeBuff = 8;
        private const int CmdGameProgressChange = 1071;
        private const int CmdRoomHeroCardChange = 1109;

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, bool> DamageTypeSchemaCache = new();

        private static bool HasDamageTypeSchema(object hpObj)
        {
            if (hpObj == null) return false;
            return DamageTypeSchemaCache.GetOrAdd(hpObj.GetType(), t => t.GetProperty("DamageType") != null);
        }

        private static bool ContainsUidWithBuffId(LiveBuffMap map, long uniqueId, int buffId)
        {
            if (map == null || uniqueId <= 0) return false;
            var snap = map.SnapshotEntries();
            for (int i = 0; i < snap.Count; i++)
            {
                var e = snap[i];
                if (e.UniqueId == uniqueId && e.BuffId == buffId) return true;
            }
            return false;
        }

        private readonly struct Crane1045VictimCandidate
        {
            public readonly UnitSim Player;
            public readonly int HpSeqIdx;
            public readonly int CraneOriHp;
            public readonly int CraneMaxHp;

            public Crane1045VictimCandidate(UnitSim player, int hpSeqIdx, int craneOriHp, int craneMaxHp)
            {
                Player = player;
                HpSeqIdx = hpSeqIdx;
                CraneOriHp = craneOriHp;
                CraneMaxHp = craneMaxHp;
            }
        }

        private readonly struct CraneBuffOpRecord
        {
            public readonly int FrameIdx;
            public readonly int LocalEffIdx;
            public readonly int SeqIdx;
            public readonly long TargetPlayerId;
            public readonly int Op;
            public readonly List<LiveBuffEntry> Entries;
            public readonly long CauseId;

            public CraneBuffOpRecord(int frameIdx, int localEffIdx, int seqIdx, long targetPlayerId, int op, List<LiveBuffEntry> entries, long causeId)
            {
                FrameIdx = frameIdx;
                LocalEffIdx = localEffIdx;
                SeqIdx = seqIdx;
                TargetPlayerId = targetPlayerId;
                Op = op;
                Entries = entries;
                CauseId = causeId;
            }
        }

        private sealed class CranePlaceMeetingEvent
        {
            public int PlaceSeqIdx;
            public long MoverId;
            public int DestNode;
            public HashSet<long> LivingOccupantsAtIdx;
        }

        private sealed class PendingCraneSplitCastState
        {
            public long CasterId;
            public int CasterIncarnation;
            public int LayoutGen;
            public int NextSeqIdx;
            public readonly Dictionary<long, int> SimNode = new();
            public readonly Dictionary<long, bool> SimAlive = new();
            public readonly Dictionary<long, int> SimHp = new();
            public readonly Dictionary<long, int> SimMaxHp = new();
            public readonly Dictionary<long, int> InitialHp = new();
            public readonly Dictionary<long, int> InitialMaxHp = new();
            public readonly Dictionary<long, LiveBuffMap> InitialBuffs = new();
            public readonly Dictionary<long, List<CraneBuffOpRecord>> OuterBuffOpsByPlayer = new();
            public readonly List<CranePlaceMeetingEvent> MeetingEvents = new();
            public readonly Dictionary<long, (int FrameIdx, int SeqIdx, int OriHp, int MaxHp, bool IsNonHeal)> FirstHpByPlayer = new();
            public readonly HashSet<long> KilledInCrane = new();
            public readonly HashSet<long> DisprovedCraneDeaths = new();
            public readonly Dictionary<long, (object HpRaw, int PreMax)> ProvisionalDeathHpByPlayer = new();
            public readonly HashSet<(int FrameIdx, int LocalEffIdx)> DeferredOuterBuffKeys = new();
        }

        private sealed class StagedCommitSnapshot
        {
            public readonly int FinalHp;
            public readonly int FinalMaxHp;
            public readonly bool HasUncorroboratedPartner;
            public readonly List<(int FrameIdx, int EffIdx)> SkipHpEffects;

            public StagedCommitSnapshot(int finalHp, int finalMaxHp, bool hasUncorroboratedPartner, List<(int FrameIdx, int EffIdx)> skipHpEffects)
            {
                FinalHp = finalHp;
                FinalMaxHp = finalMaxHp;
                HasUncorroboratedPartner = hasUncorroboratedPartner;
                SkipHpEffects = skipHpEffects;
            }
        }

        private sealed class StagedVictimState
        {
            public Crane1045VictimCandidate Cand;
            public int StagedHp;
            public int StagedMaxHp;
            public bool Blocked;
            public bool BlockedByNonReunionHp;
            public bool HasAnyHealStep;
            public bool MarkAmbiguousHp;
            public int AmbiguousDupFrameIdx = -1;
            public int StagedReunionMaxHp;
            public StagedCommitSnapshot BestMatch;
            public readonly List<(int FrameIdx, int EffIdx)> StagedSkipHpEffects = new(4);
            public readonly List<(int FrameIdx, int EffIdx)> PendingNeutralNoOpSkips = new(2);
            public readonly List<(int FrameIdx, int EffIdx, int CapMaxHp)> PendingCapSteps = new(2);
            public readonly List<MatchedReunionRecord> ParticipatedMeetings = new(2);
            public readonly Dictionary<long, int> UnmatchedHeroBuffHpCauseFrames = new(2);
        }

        private sealed class MatchedReunionRecord
        {
            public int MeetingIdx;
            public int PlaceSeqIdx;
            public int ReunionFrameIdx;
            public long OwnerId;
            public long CauseId;
            public bool HasConfirmedPartner;
            public HashSet<long> LivingOccupants;
            public HashSet<long> EligibleHealParticipants;
            public HashSet<long> ConfirmedMarkedParticipants;
            public HashSet<long> UncertainOthers;
            public HashSet<long> Consumed1047Uids;
            public HashSet<long> AmbiguousRestored1047Uids;
            public HashSet<long> BuffTouchedPlayers;
            public HashSet<long> MarkRemovedPlayers;
            public readonly HashSet<long> HealedParticipants = new();
            public readonly HashSet<long> HealCorroboratedPartners = new();
            public readonly HashSet<long> DuplicateTaintedPartners = new();

            public void RefreshPartnerConfirmation()
            {
                if (ConfirmedMarkedParticipants != null)
                {
                    foreach (long pid in ConfirmedMarkedParticipants)
                    {
                        if (pid != OwnerId)
                        {
                            HasConfirmedPartner = true;
                            return;
                        }
                    }
                }
                foreach (long pid in HealCorroboratedPartners)
                {
                    if (pid != OwnerId && !DuplicateTaintedPartners.Contains(pid))
                    {
                        HasConfirmedPartner = true;
                        return;
                    }
                }
                HasConfirmedPartner = false;
            }
        }

        private static bool TryExtractPlayerBuffOp(object effRaw, long causeId, int frameIdx, int localEffIdx, int seqIdx, out CraneBuffOpRecord rec)
        {
            rec = default;
            dynamic eff = effRaw;
            dynamic buffOp = null;
            try { buffOp = eff.Buff; } catch { }
            if (buffOp == null) return false;

            long buffPid = (long)eff.PlayerId;
            try { long nested = (long)buffOp.PlayerId; if (nested > 0) buffPid = nested; } catch { }
            int op = 0;
            try { op = Convert.ToInt32(buffOp.Op); } catch { return false; }

            if (op == 0)
            {
                object rawMap = null;
                try { rawMap = buffOp.Buffs; } catch { }
                if (rawMap == null) return false;
            }
            List<LiveBuffEntry> entries = ExtractBuffEntriesFromEffect(buffOp, op);
            rec = new CraneBuffOpRecord(frameIdx, localEffIdx, seqIdx, buffPid, op, entries, causeId);
            return true;
        }

        private static bool TryAppendCrane1045OuterPacket(
            object attrRaw,
            int frameIdx,
            Dictionary<long, UnitSim> players,
            Dictionary<long, UnitSim> monsters,
            int curLayoutGen,
            ref PendingCraneSplitCastState state,
            out Dictionary<long, Crane1045VictimCandidate> candidates,
            out Dictionary<long, int> currentFrameHpSeqByPlayer,
            out bool hasPostPlaceOuterBuffOps)
        {
            candidates = null;
            currentFrameHpSeqByPlayer = null;
            hasPostPlaceOuterBuffOps = false;

            dynamic attr = attrRaw;
            if (attr?.EffectDatas == null || attr.Cause == null || players == null || monsters == null)
            {
                state = null;
                return false;
            }

            int causeSource = -1;
            long causeId = 0;
            long casterId = 0;
            try { causeSource = Convert.ToInt32(attr.Cause.S); } catch { }
            try { causeId = (long)attr.Cause.Id; } catch { }
            try { casterId = (long)attr.PlayerId; } catch { }

            if (causeSource != CraneCauseSourceSkill ||
                causeId != (long)MonsterDiceModel.SkillIdCraneTeleport_104501 ||
                casterId <= 0 ||
                !monsters.TryGetValue(casterId, out var caster) ||
                caster.Hp <= 0 ||
                caster.IsConfirmedAbsent ||
                caster.LayoutGeneration != curLayoutGen ||
                caster.HeroId != MonsterDiceModel.HeroIdCrane_1045)
            {
                state = null;
                return false;
            }

            if (state == null ||
                state.CasterId != casterId ||
                state.CasterIncarnation != caster.Incarnation ||
                state.LayoutGen != curLayoutGen)
            {
                state = new PendingCraneSplitCastState
                {
                    CasterId = casterId,
                    CasterIncarnation = caster.Incarnation,
                    LayoutGen = curLayoutGen
                };
                foreach (var p in players.Values)
                {
                    if (p == null || p.LayoutGeneration != curLayoutGen) continue;
                    bool alive = p.Hp > 0 && !p.IsConfirmedAbsent;
                    state.SimNode[p.Id] = p.NodeId;
                    state.SimAlive[p.Id] = alive;
                    state.SimHp[p.Id] = p.Hp;
                    state.SimMaxHp[p.Id] = p.MaxHp;
                    state.InitialHp[p.Id] = p.Hp;
                    state.InitialMaxHp[p.Id] = p.MaxHp;
                    state.InitialBuffs[p.Id] = p.BuffMap.Clone();
                }
            }

            int localIdx = -1;
            foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
            {
                localIdx++;
                if (eff == null) continue;
                int seqIdx = state.NextSeqIdx++;
                long effPid = (long)eff.PlayerId;

                if (TryExtractPlayerBuffOp((object)eff, causeId, frameIdx, localIdx, seqIdx, out var buffRec) &&
                    state.InitialBuffs.ContainsKey(buffRec.TargetPlayerId))
                {
                    if (!state.OuterBuffOpsByPlayer.TryGetValue(buffRec.TargetPlayerId, out var opList))
                    {
                        opList = new List<CraneBuffOpRecord>(2);
                        state.OuterBuffOpsByPlayer[buffRec.TargetPlayerId] = opList;
                    }
                    opList.Add(buffRec);
                }

                try
                {
                    if (eff.Disappear != null)
                    {
                        long disPid = effPid;
                        try { long nested = (long)eff.Disappear.PlayerId; if (nested > 0) disPid = nested; } catch { }
                        if (state.SimAlive.ContainsKey(disPid)) state.SimAlive[disPid] = false;
                    }
                }
                catch { }

                try
                {
                    if (eff.Place?.Place != null)
                    {
                        long placePid = effPid;
                        try { long nested = (long)eff.Place.PlayerId; if (nested > 0) placePid = nested; } catch { }
                        int destNode = (int)eff.Place.Place.NodeId;
                        if (destNode >= 0 && state.SimAlive.TryGetValue(placePid, out bool moverAlive) && moverAlive)
                        {
                            state.SimNode[placePid] = destNode;
                            var livingOcc = new HashSet<long>();
                            foreach (var kv in state.SimNode)
                            {
                                long qid = kv.Key;
                                if (kv.Value == destNode && state.SimAlive.TryGetValue(qid, out bool qa) && qa)
                                    livingOcc.Add(qid);
                            }
                            if (livingOcc.Count >= 2)
                            {
                                state.MeetingEvents.Add(new CranePlaceMeetingEvent
                                {
                                    PlaceSeqIdx = seqIdx,
                                    MoverId = placePid,
                                    DestNode = destNode,
                                    LivingOccupantsAtIdx = livingOcc
                                });
                            }
                        }
                    }
                }
                catch { }

                try
                {
                    object hpRaw = eff.Hp;
                    if (hpRaw != null)
                    {
                        dynamic hp = hpRaw;
                        long hpPid = effPid;
                        int oriHp = 0, currHp = 0, chg = 0, rChg = 0, realHp = 0, maxHp = 0;
                        bool hasReal = HasRealHpSchema(hpRaw);
                        try { oriHp = (int)hp.OriHp; } catch { }
                        try { currHp = (int)hp.CurrHp; } catch { }
                        try { chg = (int)hp.ChangeHp; } catch { }
                        try { maxHp = (int)hp.MaxHp; } catch { }
                        if (hasReal)
                        {
                            try { realHp = (int)hp.RealHp; rChg = (int)hp.RealChangeHp; } catch { hasReal = false; }
                        }
                        bool nonHeal = chg <= 0 && (!hasReal || rChg <= 0);
                        if (!state.FirstHpByPlayer.ContainsKey(hpPid))
                            state.FirstHpByPlayer[hpPid] = (frameIdx, seqIdx, oriHp, maxHp, nonHeal);

                        if (players.TryGetValue(hpPid, out var hpUnit) && hpUnit != null && hpUnit.LayoutGeneration == curLayoutGen)
                        {
                            int priorMeetings = 0;
                            for (int mi = 0; mi < state.MeetingEvents.Count; mi++)
                            {
                                if (state.MeetingEvents[mi].LivingOccupantsAtIdx.Contains(hpPid)) priorMeetings++;
                            }
                            int preMax = maxHp > 0
                                ? maxHp
                                : (state.SimMaxHp.TryGetValue(hpPid, out int sm) ? sm : hpUnit.MaxHp);
                            int baseSh = state.SimHp.TryGetValue(hpPid, out int sh) ? sh : 0;
                            int simPreHit = oriHp > 0
                                ? oriHp
                                : (baseSh > 0
                                    ? (priorMeetings > 0
                                        ? (preMax > 0 ? Math.Min(preMax, baseSh + priorMeetings * MandarinDuckReunionHealAmount) : baseSh + priorMeetings * MandarinDuckReunionHealAmount)
                                        : baseSh)
                                    : 0);
                            if (simPreHit > 0 &&
                                TryComputeNextHpFromEffect(simPreHit, preMax, hpRaw, out int postHitHp, out int postMaxHp, out bool isDmgRec))
                            {
                                state.SimHp[hpPid] = postHitHp;
                                state.SimMaxHp[hpPid] = postMaxHp;
                                if (isDmgRec && (chg < 0 || rChg < 0) && currHp <= 0 && (!hasReal || realHp <= 0))
                                {
                                    if (postHitHp <= 0)
                                    {
                                        state.KilledInCrane.Add(hpPid);
                                        if (state.SimAlive.ContainsKey(hpPid)) state.SimAlive[hpPid] = false;
                                        state.ProvisionalDeathHpByPlayer[hpPid] = (hpRaw, preMax);
                                    }
                                    else if (oriHp <= 0 && baseSh > 0 &&
                                        TryComputeNextHpFromEffect(baseSh, preMax, hpRaw, out int minPostHp, out _, out bool minIsDmg) &&
                                        minIsDmg && minPostHp <= 0)
                                    {
                                        state.KilledInCrane.Add(hpPid);
                                        state.ProvisionalDeathHpByPlayer[hpPid] = (hpRaw, preMax);
                                    }
                                }
                            }
                        }
                    }
                }
                catch { }
            }

            if (state.MeetingEvents.Count == 0)
                return false;

            foreach (var kv in state.FirstHpByPlayer)
            {
                long pid = kv.Key;
                var hpRec = kv.Value;
                if (hpRec.FrameIdx != frameIdx) continue;
                if (!players.TryGetValue(pid, out var p) || p == null ||
                    p.Hp <= 0 || p.IsConfirmedAbsent || p.LayoutGeneration != curLayoutGen)
                    continue;
                currentFrameHpSeqByPlayer ??= new Dictionary<long, int>(2);
                currentFrameHpSeqByPlayer[pid] = hpRec.SeqIdx;

                bool hasPriorMeeting = false;
                for (int mi = 0; mi < state.MeetingEvents.Count; mi++)
                {
                    var ev = state.MeetingEvents[mi];
                    if (ev.PlaceSeqIdx <= hpRec.SeqIdx && ev.LivingOccupantsAtIdx.Contains(pid))
                    {
                        hasPriorMeeting = true;
                        break;
                    }
                }
                if (hasPriorMeeting && hpRec.IsNonHeal)
                {
                    candidates ??= new Dictionary<long, Crane1045VictimCandidate>(2);
                    candidates[pid] = new Crane1045VictimCandidate(p, hpRec.SeqIdx, hpRec.OriHp, hpRec.MaxHp);
                }
            }

            foreach (var kv in state.OuterBuffOpsByPlayer)
            {
                var ops = kv.Value;
                for (int i = 0; i < ops.Count; i++)
                {
                    if (ops[i].FrameIdx != frameIdx) continue;
                    for (int mi = 0; mi < state.MeetingEvents.Count; mi++)
                    {
                        if (ops[i].SeqIdx > state.MeetingEvents[mi].PlaceSeqIdx)
                        {
                            hasPostPlaceOuterBuffOps = true;
                            break;
                        }
                    }
                    if (hasPostPlaceOuterBuffOps) break;
                }
                if (hasPostPlaceOuterBuffOps) break;
            }

            return (candidates != null && candidates.Count > 0) ||
                   (currentFrameHpSeqByPlayer != null && currentFrameHpSeqByPlayer.Count > 0) ||
                   hasPostPlaceOuterBuffOps;
        }

        private static bool TryMatchCranePreDamage1047Heal(
            int currentStagedHp,
            int currentStagedMaxHp,
            int craneMaxHp,
            object hpObjRaw,
            out int nextHp,
            out int nextMaxHp)
        {
            nextHp = 0;
            nextMaxHp = 0;
            if (hpObjRaw == null || currentStagedHp <= 0) return false;

            dynamic hp = hpObjRaw;
            bool hasReal = HasRealHpSchema(hpObjRaw);
            bool hasDamageType = HasDamageTypeSchema(hpObjRaw);
            int oriHp = 0, currHp = 0, chg = 0, maxHp = 0, realHp = 0, rChg = 0, damageType = 0;
            try { oriHp = (int)hp.OriHp; } catch { }
            try { currHp = (int)hp.CurrHp; } catch { }
            try { chg = (int)hp.ChangeHp; } catch { }
            try { maxHp = (int)hp.MaxHp; } catch { }
            if (hasReal)
            {
                try { realHp = (int)hp.RealHp; rChg = (int)hp.RealChangeHp; }
                catch { hasReal = false; }
            }
            if (hasDamageType)
            {
                try { damageType = (int)hp.DamageType; } catch { return false; }
            }

            if (oriHp <= 0 || oriHp != currentStagedHp) return false;
            if (chg != MandarinDuckReunionHealAmount) return false;
            if (hasReal && rChg != MandarinDuckReunionHealAmount) return false;
            if (hasDamageType && damageType != DamageTypeBuff) return false;
            if (maxHp > 0 && currentStagedMaxHp > 0 && maxHp != currentStagedMaxHp) return false;

            int knownMax = maxHp > 0
                ? maxHp
                : (currentStagedMaxHp > 0 ? currentStagedMaxHp : craneMaxHp);
            int expectedEndpoint = knownMax > 0
                ? Math.Min(knownMax, currentStagedHp + MandarinDuckReunionHealAmount)
                : (currentStagedHp + MandarinDuckReunionHealAmount);
            if (currHp <= 0 || currHp != expectedEndpoint) return false;
            if (hasReal && realHp != 0 && realHp != expectedEndpoint) return false;

            int reducerMax = knownMax > 0 ? knownMax : currentStagedMaxHp;
            if (!TryComputeNextHpFromEffect(currentStagedHp, reducerMax, hpObjRaw, out int computedHp, out _, out _))
                return false;
            if (computedHp != expectedEndpoint) return false;

            nextHp = expectedEndpoint;
            nextMaxHp = maxHp > 0 ? maxHp : currentStagedMaxHp;
            return true;
        }

        private static bool IsCorroboratingPartner1047Heal(object hpObjRaw, int trackedHp = 0, int trackedMaxHp = 0)
        {
            if (hpObjRaw == null) return false;
            dynamic hp = hpObjRaw;
            bool hasReal = HasRealHpSchema(hpObjRaw);
            bool hasDamageType = HasDamageTypeSchema(hpObjRaw);
            int oriHp = 0, currHp = 0, chg = 0, maxHp = 0, realHp = 0, rChg = 0, damageType = 0;
            try { oriHp = (int)hp.OriHp; } catch { }
            try { currHp = (int)hp.CurrHp; } catch { }
            try { chg = (int)hp.ChangeHp; } catch { }
            try { maxHp = (int)hp.MaxHp; } catch { }
            if (hasReal)
            {
                try { realHp = (int)hp.RealHp; rChg = (int)hp.RealChangeHp; }
                catch { hasReal = false; }
            }
            if (hasDamageType)
            {
                try { damageType = (int)hp.DamageType; } catch { return false; }
            }
            if (chg != MandarinDuckReunionHealAmount) return false;
            if (hasReal && rChg != MandarinDuckReunionHealAmount) return false;
            if (hasDamageType && damageType != DamageTypeBuff) return false;
            if (oriHp <= 0 || currHp <= 0) return false;
            if (trackedHp > 0 && oriHp != trackedHp) return false;
            if (maxHp > 0 && trackedMaxHp > 0 && maxHp != trackedMaxHp) return false;
            int knownMax = maxHp > 0 ? maxHp : trackedMaxHp;
            int expectedCurr = knownMax > 0
                ? Math.Min(knownMax, oriHp + MandarinDuckReunionHealAmount)
                : (oriHp + MandarinDuckReunionHealAmount);
            if (currHp != expectedCurr) return false;
            if (hasReal && realHp != 0 && realHp != currHp) return false;
            return true;
        }

        private static bool HasBlockingMovementOrLayoutEffect(
            object attrRaw,
            Dictionary<long, UnitSim> players,
            int frameIdx,
            List<FrameSlice> frames,
            int[] nextNon1040StateFrame)
        {
            dynamic attr = attrRaw;
            if (HasEmptyCausePlaceEffect(attr) &&
                nextNon1040StateFrame != null &&
                frameIdx >= 0 && frameIdx < nextNon1040StateFrame.Length)
            {
                int look = nextNon1040StateFrame[frameIdx];
                if (look >= 0 && look < frames.Count && frames[look].CmdId == 1086 && frames[look].Length > 0)
                    return true;
            }
            if (attr?.EffectDatas == null) return false;
            foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
            {
                if (eff == null) continue;
                try { if (eff.Place?.Place != null) return true; } catch { return true; }
                try { if (eff.LandTypeChange != null) return true; } catch { return true; }
                try
                {
                    if (eff.Disappear != null)
                    {
                        long disPid = (long)eff.PlayerId;
                        try { long nested = (long)eff.Disappear.PlayerId; if (nested > 0) disPid = nested; } catch { }
                        if (players != null && players.ContainsKey(disPid)) return true;
                    }
                }
                catch { return true; }
            }
            return false;
        }

        private static bool HasAnyHpEffect(object attrRaw)
        {
            dynamic attr = attrRaw;
            if (attr?.EffectDatas == null) return false;
            foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
            {
                if (eff == null) continue;
                try { if (eff.Hp != null) return true; } catch { return true; }
            }
            return false;
        }

        private static bool TryExtractCapOnlyMaxHp(object hpObjRaw, out int newMaxHp)
        {
            newMaxHp = 0;
            if (hpObjRaw == null) return false;
            dynamic hp = hpObjRaw;
            bool hasReal = HasRealHpSchema(hpObjRaw);
            int oriHp = 0, currHp = 0, chg = 0, maxHp = 0, realHp = 0, rChg = 0;
            try { oriHp = (int)hp.OriHp; } catch { }
            try { currHp = (int)hp.CurrHp; } catch { }
            try { chg = (int)hp.ChangeHp; } catch { }
            try { maxHp = (int)hp.MaxHp; } catch { }
            if (hasReal)
            {
                try { realHp = (int)hp.RealHp; rChg = (int)hp.RealChangeHp; }
                catch { hasReal = false; }
            }
            if (maxHp > 0 && oriHp == 0 && currHp == 0 && chg == 0 && (!hasReal || (realHp == 0 && rChg == 0)))
            {
                newMaxHp = maxHp;
                return true;
            }
            return false;
        }

        private static void FoldPendingCapSteps(
            int baseHp,
            int baseMaxHp,
            List<(int FrameIdx, int EffIdx, int CapMaxHp)> steps,
            out int outHp,
            out int outMaxHp)
        {
            outHp = baseHp;
            outMaxHp = baseMaxHp;
            if (steps == null) return;
            for (int i = 0; i < steps.Count; i++)
            {
                int cap = steps[i].CapMaxHp;
                outMaxHp = cap;
                if (outHp > 0) outHp = Math.Min(outHp, cap);
            }
        }

        private static bool IsNeutralNoOpHpEffect(int curHp, int curMaxHp, object hpObjRaw)
        {
            if (hpObjRaw == null || curHp <= 0 || TryExtractCapOnlyMaxHp(hpObjRaw, out _))
                return false;
            dynamic hp = hpObjRaw;
            bool hasReal = HasRealHpSchema(hpObjRaw);
            int oriHp = 0, currHp = 0, chg = 0, maxHp = 0, realHp = 0, rChg = 0;
            try { oriHp = (int)hp.OriHp; } catch { }
            try { currHp = (int)hp.CurrHp; } catch { }
            try { chg = (int)hp.ChangeHp; } catch { }
            try { maxHp = (int)hp.MaxHp; } catch { }
            if (hasReal)
            {
                try { realHp = (int)hp.RealHp; rChg = (int)hp.RealChangeHp; }
                catch { hasReal = false; }
            }
            if (chg != 0 || (hasReal && rChg != 0)) return false;
            if (oriHp <= 0 && currHp <= 0 && (!hasReal || realHp <= 0)) return false;
            if (oriHp > 0 && oriHp != curHp) return false;
            if (currHp > 0 && currHp != curHp) return false;
            if (hasReal && realHp > 0 && realHp != curHp) return false;
            if (maxHp > 0 && curMaxHp > 0 && maxHp != curMaxHp) return false;
            return TryComputeNextHpFromEffect(curHp, curMaxHp, hpObjRaw, out int nextHp, out int nextMaxHp, out _) &&
                   nextHp == curHp &&
                   (curMaxHp <= 0 ? maxHp <= 0 : nextMaxHp == curMaxHp);
        }

        private static bool IsCraneHpReceiptLethalForPreHp(int preHp, int preMaxHp, object hpObjRaw)
        {
            if (hpObjRaw == null || preHp <= 0) return false;
            dynamic hp = hpObjRaw;
            bool hasReal = HasRealHpSchema(hpObjRaw);
            int oriHp = 0, currHp = 0, chg = 0, maxHp = 0, realHp = 0, rChg = 0;
            try { oriHp = (int)hp.OriHp; } catch { }
            try { currHp = (int)hp.CurrHp; } catch { }
            try { chg = (int)hp.ChangeHp; } catch { }
            try { maxHp = (int)hp.MaxHp; } catch { }
            if (hasReal)
            {
                try { realHp = (int)hp.RealHp; rChg = (int)hp.RealChangeHp; }
                catch { hasReal = false; }
            }

            if (oriHp > 0 && oriHp != preHp) return false;
            if (currHp > 0 || (hasReal && realHp > 0)) return false;
            int effMax = maxHp > 0 ? maxHp : preMaxHp;
            if (effMax > 0 && preHp > effMax) return false;

            if (hasReal)
            {
                if (rChg >= 0 || preHp + rChg > 0) return false;
                return TryComputeNextHpFromEffect(preHp, effMax, hpObjRaw, out int postHp, out _, out bool isDmg) &&
                       isDmg && postHp <= 0;
            }

            if (chg >= 0 || preHp + chg > 0) return false;
            return TryComputeNextHpFromEffect(preHp, effMax, hpObjRaw, out int legPostHp, out _, out bool legIsDmg) &&
                   legIsDmg && legPostHp <= 0;
        }

        private static int CountSubstantiveNonCapHpEntries(
            List<(int FrameIdx, int EffIdx, object HpRaw)> recList,
            int initHp,
            int initMaxHp,
            List<(int FrameIdx, int EffIdx, int CapMaxHp)> pendingCapSteps,
            int craneMaxHp,
            out HashSet<int> neutralIndices)
        {
            neutralIndices = null;
            if (recList == null || recList.Count == 0) return 0;
            int simHp = initHp;
            int simMax = initMaxHp;
            int pendingCapConsumed = 0;
            int substantiveCount = 0;
            for (int ri = 0; ri < recList.Count; ri++)
            {
                var hpRaw = recList[ri].HpRaw;
                if (TryExtractCapOnlyMaxHp(hpRaw, out int cMax))
                {
                    simMax = cMax;
                    if (simHp > 0) simHp = Math.Min(simHp, cMax);
                    pendingCapConsumed = pendingCapSteps != null ? pendingCapSteps.Count : 0;
                    continue;
                }
                if (simHp > 0 && IsNeutralNoOpHpEffect(simHp, simMax, hpRaw))
                {
                    neutralIndices ??= new HashSet<int>();
                    neutralIndices.Add(ri);
                    continue;
                }
                if (simHp > 0 && pendingCapSteps != null && pendingCapConsumed < pendingCapSteps.Count)
                {
                    // R9-F7: Check pending cap prefixes against a neutral receipt before counting it as substantive
                    // (e.g. capA22 + neutral 10->10 MaxHp=22 before 10->12 +2 MaxHp=22).
                    bool matchedNeutralPref = false;
                    int prefHp = simHp, prefMax = simMax;
                    for (int pi = pendingCapConsumed; pi < pendingCapSteps.Count; pi++)
                    {
                        int capVal = pendingCapSteps[pi].CapMaxHp;
                        prefMax = capVal;
                        if (prefHp > 0) prefHp = Math.Min(prefHp, capVal);
                        if (prefHp > 0 && IsNeutralNoOpHpEffect(prefHp, prefMax, hpRaw))
                        {
                            simHp = prefHp;
                            simMax = prefMax;
                            pendingCapConsumed = pi + 1;
                            neutralIndices ??= new HashSet<int>();
                            neutralIndices.Add(ri);
                            matchedNeutralPref = true;
                            break;
                        }
                    }
                    if (matchedNeutralPref) continue;
                }
                substantiveCount++;
                if (simHp > 0)
                {
                    if (TryMatchCranePreDamage1047Heal(simHp, simMax, craneMaxHp, hpRaw, out int nh, out int nm))
                    {
                        simHp = nh;
                        simMax = nm;
                    }
                    else if (pendingCapSteps != null && pendingCapConsumed < pendingCapSteps.Count)
                    {
                        // R8-F6: Try pending cap prefixes step-by-step matching TryMatchCranePreDamage1047Heal
                        // so a trailing unrelated cap (e.g. cap 22 after cap 8) never breaks neutral recognition!
                        bool matchedPref = false;
                        int prefHp = simHp, prefMax = simMax;
                        for (int pi = pendingCapConsumed; pi < pendingCapSteps.Count; pi++)
                        {
                            int capVal = pendingCapSteps[pi].CapMaxHp;
                            prefMax = capVal;
                            if (prefHp > 0) prefHp = Math.Min(prefHp, capVal);
                            if (TryMatchCranePreDamage1047Heal(prefHp, prefMax, craneMaxHp, hpRaw, out nh, out nm))
                            {
                                simHp = nh;
                                simMax = nm;
                                pendingCapConsumed = pi + 1;
                                matchedPref = true;
                                break;
                            }
                        }
                        if (!matchedPref && TryComputeNextHpFromEffect(simHp, simMax, hpRaw, out nh, out nm, out _))
                        {
                            simHp = nh;
                            simMax = nm;
                        }
                    }
                    else if (TryComputeNextHpFromEffect(simHp, simMax, hpRaw, out nh, out nm, out _))
                    {
                        simHp = nh;
                        simMax = nm;
                    }
                }
            }
            return substantiveCount;
        }

        private static void RecordStagedReunionCaps(
            StagedVictimState st,
            List<(int FrameIdx, int EffIdx, object HpRaw)> recList)
        {
            if (st == null || recList == null) return;
            for (int ri = 0; ri < recList.Count; ri++)
            {
                var itemHpRaw = recList[ri].HpRaw;
                if (TryExtractCapOnlyMaxHp(itemHpRaw, out int inReCapMax))
                {
                    st.StagedReunionMaxHp = inReCapMax;
                }
                else if (itemHpRaw != null)
                {
                    int itemMax = 0;
                    try { itemMax = (int)((dynamic)itemHpRaw).MaxHp; } catch { }
                    if (itemMax > 0) st.StagedReunionMaxHp = itemMax;
                }
            }
        }

        private static bool HasCorroboratingPartnerHealWithPendingCaps(
            List<(int FrameIdx, int EffIdx, object HpRaw)> uHpList,
            int uHp,
            int uMax,
            List<(int FrameIdx, int EffIdx, int CapMaxHp)> pendingCaps)
        {
            if (pendingCaps == null || pendingCaps.Count == 0)
                return HasCorroboratingPartnerHealInFrame(uHpList, uHp, uMax, requireExplicitMaxHp: false);

            // R7-F8 + R8-F1: Allow tracked-(uHp, uMax) / prefix corroboration ONLY when the actual corroborating
            // heal entry itself explicitly reports MaxHp > 0 (never because a later neutral receipt repeats a cap!).
            // When the heal omits MaxHp (0), preserve strict full folded-cap checking (Test 172b).
            if (HasCorroboratingPartnerHealInFrame(uHpList, uHp, uMax, requireExplicitMaxHp: true))
                return true;
            int prefHp = uHp, prefMax = uMax;
            for (int pi = 0; pi < pendingCaps.Count; pi++)
            {
                int capVal = pendingCaps[pi].CapMaxHp;
                prefMax = capVal;
                if (prefHp > 0) prefHp = Math.Min(prefHp, capVal);
                if (HasCorroboratingPartnerHealInFrame(uHpList, prefHp, prefMax, requireExplicitMaxHp: true))
                    return true;
            }

            FoldPendingCapSteps(uHp, uMax, pendingCaps, out int foldedHp, out int foldedMax);
            return HasCorroboratingPartnerHealInFrame(uHpList, foldedHp, foldedMax, requireExplicitMaxHp: false);
        }

        private static bool TryExtractPureNeutralBridgeSkips(
            object attrRaw,
            int frameJ,
            PendingCraneSplitCastState state,
            Dictionary<long, StagedVictimState> stagedByVictim,
            Dictionary<long, int> trackedHpByPlayer,
            Dictionary<long, int> trackedMaxHpByPlayer,
            Dictionary<long, List<(int FrameIdx, int EffIdx, int CapMaxHp)>> nonStagedPendingCapSteps,
            HashSet<long> nonStagedBlockedByNonReunionHp,
            HashSet<long> nonStagedAmbiguousHp,
            Dictionary<long, List<(int FrameIdx, int EffIdx, object HpRaw)>> currentGroupHpByVictim,
            out List<(long HpPid, int FrameIdx, int EffIdx)> skips)
        {
            skips = null;
            dynamic attr = attrRaw;
            if (attr?.EffectDatas == null) return false;
            int neIdx = -1;
            foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
            {
                neIdx++;
                if (eff == null) continue;
                if (TryExtractPlayerBuffOp((object)eff, 0, frameJ, neIdx, -1, out var bRec) &&
                    state.InitialBuffs.ContainsKey(bRec.TargetPlayerId))
                {
                    return false;
                }
                object hpRaw = null;
                try { hpRaw = eff.Hp; } catch { }
                if (hpRaw == null) continue;

                long hpPid = (long)eff.PlayerId;
                int baseHp, baseMax;
                int craneMax = 0;
                List<(int FrameIdx, int EffIdx, int CapMaxHp)> pendCaps = null;
                if (stagedByVictim != null && stagedByVictim.TryGetValue(hpPid, out var st))
                {
                    if (st.Blocked) return false;
                    baseHp = st.StagedHp;
                    baseMax = st.StagedMaxHp;
                    craneMax = st.Cand.CraneMaxHp;
                    pendCaps = st.PendingCapSteps;
                }
                else
                {
                    if ((nonStagedBlockedByNonReunionHp != null && nonStagedBlockedByNonReunionHp.Contains(hpPid)) ||
                        (nonStagedAmbiguousHp != null && nonStagedAmbiguousHp.Contains(hpPid)))
                        return false;
                    baseHp = trackedHpByPlayer != null && trackedHpByPlayer.TryGetValue(hpPid, out int th) ? th : 0;
                    baseMax = trackedMaxHpByPlayer != null && trackedMaxHpByPlayer.TryGetValue(hpPid, out int tm) ? tm : 0;
                    if (nonStagedPendingCapSteps != null)
                        nonStagedPendingCapSteps.TryGetValue(hpPid, out pendCaps);
                }
                // R7-F6 + R8-F2 + R9-F7 + R9-F8: Step currentGroupHpByVictim using the same pending-cap prefix neutral
                // and heal matcher as CountSubstantiveNonCapHpEntries, and track whether the group itself explicitly
                // confirmed a MaxHp so an older unconsumed pending cap does not block a later repetition of that cap.
                int checkHp = baseHp;
                int checkMax = baseMax;
                int pendingCapConsumed = 0;
                bool sawExplicitGroupMax = false;
                if (currentGroupHpByVictim != null &&
                    currentGroupHpByVictim.TryGetValue(hpPid, out var grpList) && grpList.Count > 0)
                {
                    for (int gi = 0; gi < grpList.Count; gi++)
                    {
                        var gHp = grpList[gi].HpRaw;
                        if (TryExtractCapOnlyMaxHp(gHp, out int gCap))
                        {
                            checkMax = gCap;
                            if (checkHp > 0) checkHp = Math.Min(checkHp, gCap);
                            pendingCapConsumed = pendCaps != null ? pendCaps.Count : 0;
                            sawExplicitGroupMax = true;
                        }
                        else if (checkHp > 0 && IsNeutralNoOpHpEffect(checkHp, checkMax, gHp))
                        {
                            int gMax = 0;
                            try { gMax = (int)((dynamic)gHp).MaxHp; } catch { }
                            if (gMax > 0) sawExplicitGroupMax = true;
                            continue;
                        }
                        else if (checkHp > 0)
                        {
                            bool handledG = false;
                            if (pendCaps != null && pendingCapConsumed < pendCaps.Count)
                            {
                                int prefHp = checkHp, prefMax = checkMax;
                                for (int pi = pendingCapConsumed; pi < pendCaps.Count; pi++)
                                {
                                    int capVal = pendCaps[pi].CapMaxHp;
                                    prefMax = capVal;
                                    if (prefHp > 0) prefHp = Math.Min(prefHp, capVal);
                                    if (prefHp > 0 && IsNeutralNoOpHpEffect(prefHp, prefMax, gHp))
                                    {
                                        checkHp = prefHp;
                                        checkMax = prefMax;
                                        pendingCapConsumed = pi + 1;
                                        int gMax = 0;
                                        try { gMax = (int)((dynamic)gHp).MaxHp; } catch { }
                                        if (gMax > 0) sawExplicitGroupMax = true;
                                        handledG = true;
                                        break;
                                    }
                                }
                            }
                            if (handledG) continue;
                            if (TryMatchCranePreDamage1047Heal(checkHp, checkMax, craneMax, gHp, out int nh, out int nm))
                            {
                                checkHp = nh;
                                checkMax = nm;
                                int gMax = 0;
                                try { gMax = (int)((dynamic)gHp).MaxHp; } catch { }
                                if (gMax > 0) sawExplicitGroupMax = true;
                            }
                            else if (pendCaps != null && pendingCapConsumed < pendCaps.Count)
                            {
                                bool matchedPref = false;
                                int prefHp = checkHp, prefMax = checkMax;
                                for (int pi = pendingCapConsumed; pi < pendCaps.Count; pi++)
                                {
                                    int capVal = pendCaps[pi].CapMaxHp;
                                    prefMax = capVal;
                                    if (prefHp > 0) prefHp = Math.Min(prefHp, capVal);
                                    if (TryMatchCranePreDamage1047Heal(prefHp, prefMax, craneMax, gHp, out nh, out nm))
                                    {
                                        checkHp = nh;
                                        checkMax = nm;
                                        pendingCapConsumed = pi + 1;
                                        int gMax = 0;
                                        try { gMax = (int)((dynamic)gHp).MaxHp; } catch { }
                                        if (gMax > 0) sawExplicitGroupMax = true;
                                        matchedPref = true;
                                        break;
                                    }
                                }
                                if (!matchedPref && TryComputeNextHpFromEffect(checkHp, checkMax, gHp, out nh, out nm, out _))
                                {
                                    checkHp = nh;
                                    checkMax = nm;
                                }
                            }
                            else if (TryComputeNextHpFromEffect(checkHp, checkMax, gHp, out nh, out nm, out _))
                            {
                                checkHp = nh;
                                checkMax = nm;
                            }
                        }
                    }
                }
                // R8-F7 + R9-F8: Admit a cap-only receipt as a pure neutral no-op when it repeats the exact unchanged cap
                // (checkMax == capVal && checkHp <= capVal); only fold remaining pending caps when the group has not
                // already explicitly confirmed checkMax.
                if (TryExtractCapOnlyMaxHp(hpRaw, out int neuCapVal))
                {
                    if (checkMax <= 0 || neuCapVal != checkMax || checkHp > neuCapVal)
                        return false;
                    if (!sawExplicitGroupMax && pendCaps != null && pendingCapConsumed < pendCaps.Count)
                    {
                        int foldHp = checkHp, foldMax = checkMax;
                        for (int pi = pendingCapConsumed; pi < pendCaps.Count; pi++)
                        {
                            int cv = pendCaps[pi].CapMaxHp;
                            foldMax = cv;
                            if (foldHp > 0) foldHp = Math.Min(foldHp, cv);
                        }
                        if (foldMax != neuCapVal || foldHp > neuCapVal)
                            return false;
                    }
                }
                else if (checkHp <= 0 || !IsNeutralNoOpHpEffect(checkHp, checkMax, hpRaw))
                {
                    return false;
                }
                skips ??= new List<(long, int, int)>(2);
                skips.Add((hpPid, frameJ, neIdx));
            }
            // R9-F6: Pure non-HP / non-buff frames (e.g. gold-only updates) change neither HP nor tracked buffs,
            // so bridge them cleanly (with skips == null) without interrupting reunion grouping or authentication.
            return true;
        }

        private static bool HasCorroboratingPartnerHealInFrame(
            List<(int FrameIdx, int EffIdx, object HpRaw)> uHpList,
            int initHp,
            int initMaxHp,
            bool requireExplicitMaxHp = false)
        {
            if (uHpList == null || uHpList.Count == 0) return false;
            int substantiveCount = CountSubstantiveNonCapHpEntries(uHpList, initHp, initMaxHp, null, 0, out var neutralIndices);
            if (substantiveCount != 1) return false;

            int uHp = initHp;
            int uMax = initMaxHp;
            for (int hi = 0; hi < uHpList.Count; hi++)
            {
                if (neutralIndices != null && neutralIndices.Contains(hi)) continue;
                var uHpRaw = uHpList[hi].HpRaw;
                if (TryExtractCapOnlyMaxHp(uHpRaw, out int uCapMax))
                {
                    uMax = uCapMax;
                    if (uHp > 0) uHp = Math.Min(uHp, uCapMax);
                    continue;
                }
                if (IsCorroboratingPartner1047Heal(uHpRaw, uHp, uMax))
                {
                    if (!requireExplicitMaxHp) return true;
                    int rawMax = 0;
                    try { rawMax = (int)((dynamic)uHpRaw).MaxHp; } catch { }
                    if (rawMax > 0) return true;
                    return false;
                }
                if (uHp > 0 && TryComputeNextHpFromEffect(uHp, uMax, uHpRaw, out int steppedUH, out int steppedUM, out _))
                {
                    uHp = steppedUH;
                    uMax = steppedUM;
                }
            }
            return false;
        }

        private static bool AppendCraneLookaheadAttrEffects(
            object attrRaw,
            long causeId,
            int frameJ,
            PendingCraneSplitCastState state,
            ref List<CraneBuffOpRecord> frameBuffOps,
            ref Dictionary<long, List<(int FrameIdx, int EffIdx, object HpRaw)>> frameHpByVictim)
        {
            bool addedAny = false;
            dynamic attr = attrRaw;
            if (attr?.EffectDatas == null) return false;
            int neIdx = -1;
            foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
            {
                neIdx++;
                if (eff == null) continue;
                if (TryExtractPlayerBuffOp((object)eff, causeId, frameJ, neIdx, -1, out var bRec) &&
                    state.InitialBuffs.ContainsKey(bRec.TargetPlayerId))
                {
                    frameBuffOps ??= new List<CraneBuffOpRecord>(4);
                    frameBuffOps.Add(bRec);
                    addedAny = true;
                }
                object hpRaw = null;
                try { hpRaw = eff.Hp; } catch { }
                if (hpRaw != null)
                {
                    long hpPid = (long)eff.PlayerId;
                    frameHpByVictim ??= new Dictionary<long, List<(int, int, object)>>(4);
                    if (!frameHpByVictim.TryGetValue(hpPid, out var hList))
                    {
                        hList = new List<(int, int, object)>(2);
                        frameHpByVictim[hpPid] = hList;
                    }
                    hList.Add((frameJ, neIdx, hpRaw));
                    addedAny = true;
                }
            }
            return addedAny;
        }

        private static LiveBuffMap BuildCausalBuffMap(
            PendingCraneSplitCastState state,
            Dictionary<long, List<CraneBuffOpRecord>> interveningBuffOpsByPlayer,
            List<MatchedReunionRecord> matchedMeetings,
            long pid,
            int outerSeqLimit,
            int maxInterveningFrameInclusive)
        {
            if (!state.InitialBuffs.TryGetValue(pid, out var initMap) || initMap == null)
                return null;

            LiveBuffMap map = initMap.Clone();
            state.OuterBuffOpsByPlayer.TryGetValue(pid, out var outList);
            interveningBuffOpsByPlayer.TryGetValue(pid, out var inList);

            List<MatchedReunionRecord> rel = null;
            for (int i = 0; i < matchedMeetings.Count; i++)
            {
                var mr = matchedMeetings[i];
                if (mr.ReunionFrameIdx <= maxInterveningFrameInclusive &&
                    mr.PlaceSeqIdx <= outerSeqLimit &&
                    (mr.LivingOccupants.Contains(pid) || mr.BuffTouchedPlayers.Contains(pid)))
                {
                    rel ??= new List<MatchedReunionRecord>(2);
                    rel.Add(mr);
                }
            }
            if (rel != null && rel.Count > 1)
            {
                rel.Sort((a, b) =>
                {
                    int c = a.PlaceSeqIdx.CompareTo(b.PlaceSeqIdx);
                    return c != 0 ? c : a.ReunionFrameIdx.CompareTo(b.ReunionFrameIdx);
                });
            }

            int oi = 0, ii = 0;
            if (rel != null)
            {
                for (int r = 0; r < rel.Count; r++)
                {
                    var mr = rel[r];
                    while (outList != null && oi < outList.Count && outList[oi].SeqIdx <= mr.PlaceSeqIdx)
                    {
                        var op = outList[oi++];
                        map.ApplyOperation(op.Op, op.Entries, op.CauseId);
                    }
                    while (inList != null && ii < inList.Count && inList[ii].FrameIdx <= mr.ReunionFrameIdx)
                    {
                        var op = inList[ii++];
                        map.ApplyOperation(op.Op, op.Entries, op.CauseId);
                    }
                }
            }
            while (outList != null && oi < outList.Count && outList[oi].SeqIdx <= outerSeqLimit)
            {
                var op = outList[oi++];
                map.ApplyOperation(op.Op, op.Entries, op.CauseId);
            }
            while (inList != null && ii < inList.Count && inList[ii].FrameIdx <= maxInterveningFrameInclusive)
            {
                var op = inList[ii++];
                map.ApplyOperation(op.Op, op.Entries, op.CauseId);
            }
            return map;
        }

        private static bool TryInspectContiguousOuterCranePacket(
            object attrRaw,
            long expectedCasterId,
            int frameIdx,
            List<FrameSlice> frames,
            int[] nextNon1040StateFrame,
            Dictionary<long, UnitSim> players,
            int curLayoutGen,
            Dictionary<long, StagedVictimState> stagedByVictim,
            HashSet<long> remainingCraneDeaths,
            Dictionary<long, (object HpRaw, int PreMax)> provisionalDeathChecks = null,
            Dictionary<long, int> initialHpByPlayer = null,
            Dictionary<long, int> initialMaxHpByPlayer = null,
            HashSet<long> disprovedCraneDeaths = null)
        {
            dynamic attr = attrRaw;
            if (attr?.EffectDatas == null || attr.Cause == null) return false;
            int src = -1;
            long cid = 0, owner = 0;
            try { src = Convert.ToInt32(attr.Cause.S); } catch { }
            try { cid = (long)attr.Cause.Id; } catch { }
            try { owner = (long)attr.PlayerId; } catch { }
            if (src != CraneCauseSourceSkill || cid != (long)MonsterDiceModel.SkillIdCraneTeleport_104501 || owner != expectedCasterId)
                return false;

            if (HasEmptyCausePlaceEffect(attr) && nextNon1040StateFrame != null &&
                frameIdx >= 0 && frameIdx < nextNon1040StateFrame.Length)
            {
                int look = nextNon1040StateFrame[frameIdx];
                if (look >= 0 && look < frames.Count && frames[look].CmdId == 1086 && frames[look].Length > 0)
                    return false;
            }

            foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
            {
                if (eff == null) continue;
                try { if (eff.LandTypeChange != null) return false; } catch { return false; }
                try
                {
                    object hpRaw = eff.Hp;
                    if (hpRaw != null)
                    {
                        dynamic hp = hpRaw;
                        long hpPid = (long)eff.PlayerId;
                        if (stagedByVictim != null && stagedByVictim.TryGetValue(hpPid, out var dupSt))
                        {
                            dupSt.Blocked = true;
                            dupSt.BestMatch = null;
                        }
                        int oriHp = 0, currHp = 0, chg = 0, rChg = 0, realHp = 0, maxHp = 0;
                        bool hasReal = HasRealHpSchema(hpRaw);
                        try { oriHp = (int)hp.OriHp; } catch { }
                        try { currHp = (int)hp.CurrHp; } catch { }
                        try { chg = (int)hp.ChangeHp; } catch { }
                        try { maxHp = (int)hp.MaxHp; } catch { }
                        if (hasReal) { try { realHp = (int)hp.RealHp; rChg = (int)hp.RealChangeHp; } catch { hasReal = false; } }
                        if (players.TryGetValue(hpPid, out var hpUnit) && hpUnit != null && hpUnit.LayoutGeneration == curLayoutGen)
                        {
                            int initMax = initialMaxHpByPlayer != null && initialMaxHpByPlayer.TryGetValue(hpPid, out int im) ? im : hpUnit.MaxHp;
                            int initHp = initialHpByPlayer != null && initialHpByPlayer.TryGetValue(hpPid, out int ih) ? ih : hpUnit.Hp;
                            int preMax = maxHp > 0 ? maxHp : initMax;
                            int basePre = oriHp > 0 ? oriHp : initHp;
                            if (basePre > 0 &&
                                (disprovedCraneDeaths == null || !disprovedCraneDeaths.Contains(hpPid)) &&
                                TryComputeNextHpFromEffect(basePre, preMax, hpRaw, out int postHp, out _, out bool isDmg) &&
                                isDmg && (chg < 0 || rChg < 0) && postHp <= 0 && currHp <= 0 && (!hasReal || realHp <= 0))
                            {
                                remainingCraneDeaths.Add(hpPid);
                                if (provisionalDeathChecks != null)
                                    provisionalDeathChecks[hpPid] = (hpRaw, preMax);
                            }
                        }
                    }
                }
                catch { }
            }
            return true;
        }

        private static MatchedReunionRecord TryMatchReunionFrame(
            PendingCraneSplitCastState state,
            Dictionary<long, List<CraneBuffOpRecord>> interveningBuffOpsByPlayer,
            List<MatchedReunionRecord> matchedMeetings,
            HashSet<int> consumedMeetings,
            int groupStartJ,
            int groupEndJ,
            int nextCauseSource,
            long nextCauseId,
            HashSet<long> groupOwners,
            List<CraneBuffOpRecord> frameBuffOps,
            Dictionary<long, List<(int FrameIdx, int EffIdx, object HpRaw)>> frameHpByVictim,
            Dictionary<long, int> trackedHpByPlayer = null,
            Dictionary<long, int> trackedMaxHpByPlayer = null,
            Dictionary<long, StagedVictimState> stagedByVictim = null,
            Dictionary<long, List<(int FrameIdx, int EffIdx, int CapMaxHp)>> nonStagedPendingCapSteps = null)
        {
            if (nextCauseSource != CraneCauseSourceHeroBuff || nextCauseId <= 0 || frameBuffOps == null || frameBuffOps.Count == 0)
                return null;

            for (int mi = 0; mi < state.MeetingEvents.Count; mi++)
            {
                if (consumedMeetings.Contains(mi)) continue;
                var ev = state.MeetingEvents[mi];
                foreach (long q in ev.LivingOccupantsAtIdx)
                {
                    var preOwnerMap = BuildCausalBuffMap(state, interveningBuffOpsByPlayer, matchedMeetings, q, ev.PlaceSeqIdx, groupStartJ - 1);
                    if (preOwnerMap == null) continue;
                    bool ownerHadKnownMark = ContainsUidWithBuffId(preOwnerMap, nextCauseId, BuffIdMandarinDuck_10470101);
                    if (!ownerHadKnownMark && preOwnerMap.HasCompleteInventory)
                        continue;

                    var postOwnerMap = preOwnerMap.Clone();
                    bool sawExplicitRemovalOnOwner = false;
                    for (int bi = 0; bi < frameBuffOps.Count; bi++)
                    {
                        var bRec = frameBuffOps[bi];
                        if (bRec.TargetPlayerId != q) continue;
                        bool hadBefore = ContainsUidWithBuffId(postOwnerMap, nextCauseId, BuffIdMandarinDuck_10470101);
                        postOwnerMap.ApplyOperation(bRec.Op, bRec.Entries, bRec.CauseId);
                        if (hadBefore && (bRec.Op == 0 || bRec.Op == 2) &&
                            !ContainsUidWithBuffId(postOwnerMap, nextCauseId, BuffIdMandarinDuck_10470101))
                        {
                            sawExplicitRemovalOnOwner = true;
                        }
                        else if (!ownerHadKnownMark && bRec.Op == 2 && bRec.Entries != null)
                        {
                            for (int ei = 0; ei < bRec.Entries.Count; ei++)
                            {
                                if (bRec.Entries[ei].BuffId == BuffIdMandarinDuck_10470101 && bRec.Entries[ei].UniqueId == nextCauseId)
                                {
                                    sawExplicitRemovalOnOwner = true;
                                    break;
                                }
                            }
                        }
                    }
                    if (!sawExplicitRemovalOnOwner || ContainsUidWithBuffId(postOwnerMap, nextCauseId, BuffIdMandarinDuck_10470101))
                        continue;

                    var consumedUids = new HashSet<long> { nextCauseId };
                    var markRemovedPlayers = new HashSet<long> { q };
                    var ownerPreSnap = preOwnerMap.SnapshotEntries();
                    for (int si = 0; si < ownerPreSnap.Count; si++)
                    {
                        var se = ownerPreSnap[si];
                        if (se.BuffId == BuffIdMandarinDuck_10470101 && se.UniqueId > 0 &&
                            !ContainsUidWithBuffId(postOwnerMap, se.UniqueId, BuffIdMandarinDuck_10470101))
                        {
                            consumedUids.Add(se.UniqueId);
                        }
                    }

                    int confirmedOtherCount = 0;
                    List<long> uncertainOthers = null;
                    var eligibleHealParticipants = new HashSet<long> { q };
                    var confirmedMarkedParticipants = new HashSet<long> { q };
                    HashSet<long> ambiguousRestoredUids = null;
                    foreach (long other in ev.LivingOccupantsAtIdx)
                    {
                        if (other == q) continue;
                        var preOther = BuildCausalBuffMap(state, interveningBuffOpsByPlayer, matchedMeetings, other, ev.PlaceSeqIdx, groupStartJ - 1);
                        if (preOther == null) continue;
                        if (preOther.ContainsBuff(BuffIdMandarinDuck_10470101))
                        {
                            confirmedOtherCount++;
                            eligibleHealParticipants.Add(other);
                            confirmedMarkedParticipants.Add(other);
                            var postOther = preOther.Clone();
                            HashSet<long> otherMidRemovedUids = null;
                            for (int bi = 0; bi < frameBuffOps.Count; bi++)
                            {
                                var bRec = frameBuffOps[bi];
                                if (bRec.TargetPlayerId != other) continue;
                                if (bRec.Op == 2 && bRec.Entries != null)
                                {
                                    for (int ei = 0; ei < bRec.Entries.Count; ei++)
                                    {
                                        if (bRec.Entries[ei].BuffId == BuffIdMandarinDuck_10470101 && bRec.Entries[ei].UniqueId > 0)
                                        {
                                            otherMidRemovedUids ??= new HashSet<long>();
                                            otherMidRemovedUids.Add(bRec.Entries[ei].UniqueId);
                                        }
                                    }
                                }
                                postOther.ApplyOperation(bRec.Op, bRec.Entries, bRec.CauseId);
                            }
                            var otherPreSnap = preOther.SnapshotEntries();
                            for (int si = 0; si < otherPreSnap.Count; si++)
                            {
                                var se = otherPreSnap[si];
                                if (se.BuffId == BuffIdMandarinDuck_10470101 && se.UniqueId > 0)
                                {
                                    if (!ContainsUidWithBuffId(postOther, se.UniqueId, BuffIdMandarinDuck_10470101))
                                    {
                                        consumedUids.Add(se.UniqueId);
                                        markRemovedPlayers.Add(other);
                                    }
                                    else if (otherMidRemovedUids != null && otherMidRemovedUids.Contains(se.UniqueId))
                                    {
                                        ambiguousRestoredUids ??= new HashSet<long>();
                                        ambiguousRestoredUids.Add(se.UniqueId);
                                    }
                                }
                            }
                        }
                        else if (!preOther.HasCompleteInventory)
                        {
                            uncertainOthers ??= new List<long>(2);
                            uncertainOthers.Add(other);
                            eligibleHealParticipants.Add(other);
                        }
                    }
                    if (confirmedOtherCount == 0 && (uncertainOthers == null || uncertainOthers.Count == 0))
                        continue;

                    var rec = new MatchedReunionRecord
                    {
                        MeetingIdx = mi,
                        PlaceSeqIdx = ev.PlaceSeqIdx,
                        ReunionFrameIdx = groupEndJ,
                        OwnerId = q,
                        CauseId = nextCauseId,
                        HasConfirmedPartner = confirmedOtherCount > 0,
                        LivingOccupants = ev.LivingOccupantsAtIdx,
                        EligibleHealParticipants = eligibleHealParticipants,
                        ConfirmedMarkedParticipants = confirmedMarkedParticipants,
                        UncertainOthers = uncertainOthers != null ? new HashSet<long>(uncertainOthers) : null,
                        Consumed1047Uids = consumedUids,
                        AmbiguousRestored1047Uids = ambiguousRestoredUids,
                        BuffTouchedPlayers = new HashSet<long>(),
                        MarkRemovedPlayers = markRemovedPlayers
                    };
                    if (uncertainOthers != null)
                    {
                        for (int ui = 0; ui < uncertainOthers.Count; ui++)
                        {
                            long uPid = uncertainOthers[ui];
                            var preU = BuildCausalBuffMap(state, interveningBuffOpsByPlayer, matchedMeetings, uPid, ev.PlaceSeqIdx, groupStartJ - 1);
                            var postU = preU != null ? preU.Clone() : new LiveBuffMap();
                            List<long> candRemovedUids = null;
                            bool sawOp2ZeroUid = false;
                            for (int bi = 0; bi < frameBuffOps.Count; bi++)
                            {
                                var bRec = frameBuffOps[bi];
                                if (bRec.TargetPlayerId != uPid) continue;
                                postU.ApplyOperation(bRec.Op, bRec.Entries, bRec.CauseId);
                                if (bRec.Op == 2 && bRec.Entries != null)
                                {
                                    for (int ei = 0; ei < bRec.Entries.Count; ei++)
                                    {
                                        if (bRec.Entries[ei].BuffId == BuffIdMandarinDuck_10470101)
                                        {
                                            long uid = bRec.Entries[ei].UniqueId;
                                            if (uid > 0)
                                            {
                                                candRemovedUids ??= new List<long>(2);
                                                candRemovedUids.Add(uid);
                                            }
                                            else sawOp2ZeroUid = true;
                                        }
                                    }
                                }
                            }
                            bool uOp2Removed = false;
                            if (candRemovedUids != null)
                            {
                                for (int ci = 0; ci < candRemovedUids.Count; ci++)
                                {
                                    long uid = candRemovedUids[ci];
                                    if (!ContainsUidWithBuffId(postU, uid, BuffIdMandarinDuck_10470101))
                                    {
                                        uOp2Removed = true;
                                        consumedUids.Add(uid);
                                    }
                                    else
                                    {
                                        rec.AmbiguousRestored1047Uids ??= new HashSet<long>();
                                        rec.AmbiguousRestored1047Uids.Add(uid);
                                    }
                                }
                            }
                            else if (sawOp2ZeroUid && !postU.ContainsBuff(BuffIdMandarinDuck_10470101))
                            {
                                uOp2Removed = true;
                            }
                            if (uOp2Removed)
                            {
                                confirmedMarkedParticipants.Add(uPid);
                                markRemovedPlayers.Add(uPid);
                            }
                            else if (frameHpByVictim != null && frameHpByVictim.TryGetValue(uPid, out var uHpList))
                            {
                                int uHp = trackedHpByPlayer != null && trackedHpByPlayer.TryGetValue(uPid, out int th) ? th : 0;
                                int uMax = trackedMaxHpByPlayer != null && trackedMaxHpByPlayer.TryGetValue(uPid, out int tm) ? tm : 0;
                                List<(int FrameIdx, int EffIdx, int CapMaxHp)> uPendCaps = null;
                                if (stagedByVictim != null && stagedByVictim.TryGetValue(uPid, out var uSt) && uSt.PendingCapSteps.Count > 0)
                                    uPendCaps = uSt.PendingCapSteps;
                                else if (nonStagedPendingCapSteps != null && nonStagedPendingCapSteps.TryGetValue(uPid, out var nsCaps) && nsCaps.Count > 0)
                                    uPendCaps = nsCaps;
                                if (HasCorroboratingPartnerHealWithPendingCaps(uHpList, uHp, uMax, uPendCaps))
                                {
                                    rec.HealCorroboratedPartners.Add(uPid);
                                }
                            }
                        }
                    }
                    rec.RefreshPartnerConfirmation();

                    // R9-F2: Every explicit positive owner of buff/HP evidence frames in the merged group MUST be a
                    // marked participant of THIS reunion (never an unmarked bystander standing on the meeting tile,
                    // and never supplied by a gold-only packet).
                    if (groupOwners != null && groupOwners.Count > 0)
                    {
                        bool allOwnersMarked = true;
                        foreach (long go in groupOwners)
                        {
                            if (go != q &&
                                !confirmedMarkedParticipants.Contains(go) &&
                                !rec.HealCorroboratedPartners.Contains(go))
                            {
                                allOwnersMarked = false;
                                break;
                            }
                        }
                        if (!allOwnersMarked) continue;
                    }

                    for (int bi = 0; bi < frameBuffOps.Count; bi++)
                        rec.BuffTouchedPlayers.Add(frameBuffOps[bi].TargetPlayerId);

                    return rec;
                }
            }
            return null;
        }

        private static Dictionary<long, LiveBuffMap> TryPreApplyCrane1045Reentrant1047Heals(
            object attrRaw,
            int frameIdx,
            byte[] bytes,
            List<FrameSlice> frames,
            int[] nextNon1040StateFrame,
            IProtocolDecoder decoder,
            Dictionary<long, UnitSim> players,
            Dictionary<long, UnitSim> monsters,
            int curLayoutGen,
            ref PendingCraneSplitCastState splitCastState,
            Dictionary<int, HashSet<int>> preAppliedHpEffectsByFrame,
            Dictionary<int, List<CraneBuffOpRecord>> deferredOuterBuffOpsAfterFrame,
            out HashSet<int> skipOuterBuffEffIndices,
            out HashSet<long> craneForceUnresolvedVictims)
        {
            skipOuterBuffEffIndices = null;
            craneForceUnresolvedVictims = null;
            if (!TryAppendCrane1045OuterPacket(
                    attrRaw, frameIdx, players, monsters, curLayoutGen,
                    ref splitCastState,
                    out var candidates, out var currentFrameHpSeqByPlayer, out _))
            {
                return null;
            }

            var state = splitCastState;
            Dictionary<long, StagedVictimState> stagedByVictim = null;
            List<MatchedReunionRecord> matchedMeetings = null;
            Dictionary<long, List<CraneBuffOpRecord>> interveningBuffOpsByPlayer = null;
            Dictionary<long, int> extraDuplicateHealVictims = null;
            HashSet<long> invalidProvisionalDeathVictims = null;

            int scanEndExclusive = frames.Count;
            for (int pass = 0; pass < 2; pass++)
            {
                stagedByVictim = new Dictionary<long, StagedVictimState>(candidates != null ? candidates.Count : 0);
                if (candidates != null)
                {
                    foreach (var kv in candidates)
                    {
                        stagedByVictim[kv.Key] = new StagedVictimState
                        {
                            Cand = kv.Value,
                            StagedHp = kv.Value.Player.Hp,
                            StagedMaxHp = kv.Value.Player.MaxHp
                        };
                    }
                }

                var remainingCraneDeaths = new HashSet<long>(state.KilledInCrane);
                remainingCraneDeaths.ExceptWith(state.DisprovedCraneDeaths);
                var provisionalDeathChecks = new Dictionary<long, (object HpRaw, int PreMax)>(state.ProvisionalDeathHpByPlayer);
                var crossed1115Frames = new List<(long Pid, int FrameIdx)>(2);
                var trackedHpByPlayer = new Dictionary<long, int>(players.Count);
                var trackedMaxHpByPlayer = new Dictionary<long, int>(players.Count);
                foreach (var p in players.Values)
                {
                    if (p == null || p.LayoutGeneration != curLayoutGen) continue;
                    // R4-F2: Seed pre-cast HP/MaxHp from InitialHp/InitialMaxHp so a split outer Crane packet
                    // after an earlier packet already damaged B still re-verifies B's pre-damage death boundary.
                    trackedHpByPlayer[p.Id] = state.InitialHp.TryGetValue(p.Id, out int ih) ? ih : p.Hp;
                    trackedMaxHpByPlayer[p.Id] = state.InitialMaxHp.TryGetValue(p.Id, out int im) ? im : p.MaxHp;
                }

                bool sawCraneDeathInBurst = false;
                bool stillInOuterCranePrefix = true;
                var consumedMeetings = new HashSet<int>();
                matchedMeetings = new List<MatchedReunionRecord>(2);
                interveningBuffOpsByPlayer = new Dictionary<long, List<CraneBuffOpRecord>>();
                extraDuplicateHealVictims = null;
                var nonStagedBlockedByNonReunionHp = new HashSet<long>();
                var nonStagedAmbiguousHp = new HashSet<long>();
                var nonStagedReunionParticipants = new HashSet<long>();
                var nonStagedPendingCapSteps = new Dictionary<long, List<(int FrameIdx, int EffIdx, int CapMaxHp)>>();
                var nonStagedUnmatchedHeroBuffHpCauseUids = new Dictionary<long, HashSet<long>>();
                var consumedGroupFrames = new HashSet<int>();

                for (int j = frameIdx + 1; j < scanEndExclusive; j++)
                {
                    if (consumedGroupFrames.Contains(j)) continue;
                    int fCmd = frames[j].CmdId;
                    int fLen = frames[j].Length;
                    if (fCmd == CmdRoomHeroCardChange) continue;
                    if (fCmd == CmdGameProgressChange)
                    {
                        if (sawCraneDeathInBurst) continue;
                        break;
                    }
                    if (fCmd == 1115)
                    {
                        if (fLen <= 0 || remainingCraneDeaths.Count == 0) break;
                        dynamic die = decoder.TryDecode("party.protocol.ReplayDieS2C", bytes, frames[j].Offset, fLen);
                        if (die == null) break;
                        long diePid = 0;
                        try { diePid = (long)die.PlayerId; } catch { }
                        if (diePid > 0 && remainingCraneDeaths.Remove(diePid))
                        {
                            crossed1115Frames.Add((diePid, j));
                            sawCraneDeathInBurst = true;
                            stillInOuterCranePrefix = false;
                            continue;
                        }
                        break;
                    }
                    if (fCmd != 1040 || fLen <= 0) break;

                    dynamic nextAttr = decoder.TryDecode("party.protocol.UpdateHeroAttrS2C", bytes, frames[j].Offset, fLen);
                    if (nextAttr == null) break;

                    if (stillInOuterCranePrefix &&
                        TryInspectContiguousOuterCranePacket(
                            (object)nextAttr, state.CasterId, j, frames, nextNon1040StateFrame,
                            players, curLayoutGen, stagedByVictim, remainingCraneDeaths, provisionalDeathChecks,
                            state.InitialHp, state.InitialMaxHp, state.DisprovedCraneDeaths))
                    {
                        continue;
                    }
                    stillInOuterCranePrefix = false;

                    if (HasBlockingMovementOrLayoutEffect((object)nextAttr, players, j, frames, nextNon1040StateFrame))
                        break;

                    int nextCauseSource = CraneCauseSourceUnknown;
                    long nextCauseId = 0;
                    long nextAttrOwner = 0;
                    try { if (nextAttr.Cause != null) nextCauseSource = Convert.ToInt32(nextAttr.Cause.S); } catch { }
                    try { if (nextAttr.Cause != null) nextCauseId = (long)nextAttr.Cause.Id; } catch { }
                    try { nextAttrOwner = (long)nextAttr.PlayerId; } catch { }

                    // R5-F1: Handle Unknown-cause (Cause=null or {S=0,Id=0}) frames through the same neutral/cap/blocking
                    // HP path instead of blindly breaking at a neutral 10->10 receipt before a later reunion.
                    if (nextCauseSource != CraneCauseSourceUnknown &&
                        nextCauseSource != CraneCauseSourceHeroBuff &&
                        nextCauseSource != CraneCauseSourceLandBuff)
                        break;

                    // R5-F5 + R5-F6 + R5-F7 + R6-F5: Merge contiguous same-cause/same-source HeroBuff receipt frames
                    // (bridging pure neutral HP-only frames with no buff ops) into one atomic group before reunion
                    // recognition, duplicate detection, and HP staging.
                    int groupStartJ = j;
                    int groupEndJ = j;
                    // R8-F3 + R9-F2: Collect explicit positive owners ONLY from frames carrying tracked buff/HP
                    // evidence; gold-only packets must neither supply an owner nor taint an ownerless valid reunion!
                    HashSet<long> groupOwners = null;
                    List<CraneBuffOpRecord> frameBuffOps = null;
                    Dictionary<long, List<(int FrameIdx, int EffIdx, object HpRaw)>> frameHpByVictim = null;
                    if (AppendCraneLookaheadAttrEffects((object)nextAttr, nextCauseId, j, state, ref frameBuffOps, ref frameHpByVictim) &&
                        nextAttrOwner > 0)
                    {
                        groupOwners = new HashSet<long> { nextAttrOwner };
                    }
                    if (nextCauseSource == CraneCauseSourceHeroBuff && nextCauseId > 0)
                    {
                        List<(int FrameIdx, List<(long HpPid, int FrameIdx, int EffIdx)> Skips)> pendingBridgedNeutrals = null;
                        for (int lookK = j + 1; lookK < scanEndExclusive; lookK++)
                        {
                            if (consumedGroupFrames.Contains(lookK)) continue;
                            int pCmd = frames[lookK].CmdId;
                            int pLen = frames[lookK].Length;
                            if (pCmd == CmdRoomHeroCardChange) continue;
                            if (pCmd != 1040 || pLen <= 0) break;
                            dynamic peekAttr = decoder.TryDecode("party.protocol.UpdateHeroAttrS2C", bytes, frames[lookK].Offset, pLen);
                            if (peekAttr == null) break;
                            if (HasBlockingMovementOrLayoutEffect((object)peekAttr, players, lookK, frames, nextNon1040StateFrame))
                                break;
                            int peekCauseSource = CraneCauseSourceUnknown;
                            long peekCauseId = 0;
                            long peekOwner = 0;
                            try { if (peekAttr.Cause != null) peekCauseSource = Convert.ToInt32(peekAttr.Cause.S); } catch { }
                            try { if (peekAttr.Cause != null) peekCauseId = (long)peekAttr.Cause.Id; } catch { }
                            try { peekOwner = (long)peekAttr.PlayerId; } catch { }
                            if (peekCauseSource == CraneCauseSourceHeroBuff && peekCauseId == nextCauseId)
                            {
                                if (pendingBridgedNeutrals != null && pendingBridgedNeutrals.Count > 0)
                                {
                                    for (int bi = 0; bi < pendingBridgedNeutrals.Count; bi++)
                                    {
                                        var (bf, bSkips) = pendingBridgedNeutrals[bi];
                                        consumedGroupFrames.Add(bf);
                                        if (bSkips != null)
                                        {
                                            for (int si = 0; si < bSkips.Count; si++)
                                            {
                                                var (bPid, fIdx, eIdx) = bSkips[si];
                                                if (stagedByVictim.TryGetValue(bPid, out var bSt))
                                                    bSt.PendingNeutralNoOpSkips.Add((fIdx, eIdx));
                                            }
                                        }
                                    }
                                    pendingBridgedNeutrals.Clear();
                                }
                                bool peekAdded = AppendCraneLookaheadAttrEffects((object)peekAttr, nextCauseId, lookK, state, ref frameBuffOps, ref frameHpByVictim);
                                consumedGroupFrames.Add(lookK);
                                if (peekAdded && peekOwner > 0)
                                {
                                    groupOwners ??= new HashSet<long>();
                                    groupOwners.Add(peekOwner);
                                }
                                groupEndJ = lookK;
                                continue;
                            }
                            if ((peekCauseSource == CraneCauseSourceUnknown ||
                                 peekCauseSource == CraneCauseSourceHeroBuff ||
                                 peekCauseSource == CraneCauseSourceLandBuff) &&
                                TryExtractPureNeutralBridgeSkips(
                                    (object)peekAttr, lookK, state, stagedByVictim, trackedHpByPlayer, trackedMaxHpByPlayer,
                                    nonStagedPendingCapSteps, nonStagedBlockedByNonReunionHp, nonStagedAmbiguousHp,
                                    frameHpByVictim, out var bridgeSkips))
                            {
                                pendingBridgedNeutrals ??= new List<(int, List<(long, int, int)>)>(2);
                                pendingBridgedNeutrals.Add((lookK, bridgeSkips));
                                continue;
                            }
                            break;
                        }
                    }
                    HashSet<long> effectiveGroupOwners = groupOwners;

                    var matchedRec = TryMatchReunionFrame(
                        state, interveningBuffOpsByPlayer, matchedMeetings, consumedMeetings,
                        groupStartJ, groupEndJ, nextCauseSource, nextCauseId, effectiveGroupOwners, frameBuffOps, frameHpByVictim,
                        trackedHpByPlayer, trackedMaxHpByPlayer, stagedByVictim, nonStagedPendingCapSteps);
                    if (matchedRec != null)
                    {
                        consumedMeetings.Add(matchedRec.MeetingIdx);
                        matchedMeetings.Add(matchedRec);
                    }

                    MatchedReunionRecord causeOwnerMeeting = null;
                    bool causeOwnerIsLatest = false;
                    if (matchedRec == null && nextCauseSource == CraneCauseSourceHeroBuff && nextCauseId > 0)
                    {
                        for (int mi = matchedMeetings.Count - 1; mi >= 0; mi--)
                        {
                            var mrPrev = matchedMeetings[mi];
                            if (mrPrev.Consumed1047Uids != null && mrPrev.Consumed1047Uids.Contains(nextCauseId))
                            {
                                bool allInPrev = true;
                                if (effectiveGroupOwners != null && effectiveGroupOwners.Count > 0)
                                {
                                    foreach (long go in effectiveGroupOwners)
                                    {
                                        if (go != mrPrev.OwnerId &&
                                            (mrPrev.EligibleHealParticipants == null || !mrPrev.EligibleHealParticipants.Contains(go)))
                                        {
                                            allInPrev = false;
                                            break;
                                        }
                                    }
                                }
                                if (!allInPrev) continue;
                                causeOwnerMeeting = mrPrev;
                                causeOwnerIsLatest = (mi == matchedMeetings.Count - 1);
                                break;
                            }
                        }
                        if (causeOwnerMeeting == null && matchedMeetings.Count > 0 && frameBuffOps != null)
                        {
                            var mrLast = matchedMeetings[matchedMeetings.Count - 1];
                            foreach (long qCand in mrLast.LivingOccupants)
                            {
                                if (qCand == mrLast.OwnerId) continue;
                                if (effectiveGroupOwners != null && effectiveGroupOwners.Count > 0)
                                {
                                    bool ownersOk = true;
                                    foreach (long go in effectiveGroupOwners)
                                    {
                                        if (go != qCand && go != mrLast.OwnerId &&
                                            (mrLast.ConfirmedMarkedParticipants == null || !mrLast.ConfirmedMarkedParticipants.Contains(go)) &&
                                            !mrLast.HealCorroboratedPartners.Contains(go))
                                        {
                                            ownersOk = false;
                                            break;
                                        }
                                    }
                                    if (!ownersOk) continue;
                                }
                                var preQ = BuildCausalBuffMap(state, interveningBuffOpsByPlayer, matchedMeetings, qCand, mrLast.PlaceSeqIdx, groupStartJ - 1);
                                if (preQ == null) continue;
                                bool knownMark = ContainsUidWithBuffId(preQ, nextCauseId, BuffIdMandarinDuck_10470101);
                                // R5-F11: Allow an incomplete-inventory partner's explicit Op=2 mark removal under its own UID.
                                if (!knownMark && preQ.HasCompleteInventory) continue;
                                var postQ = preQ.Clone();
                                bool removedQ = false;
                                for (int bi = 0; bi < frameBuffOps.Count; bi++)
                                {
                                    var bRec = frameBuffOps[bi];
                                    if (bRec.TargetPlayerId != qCand) continue;
                                    bool hadBefore = ContainsUidWithBuffId(postQ, nextCauseId, BuffIdMandarinDuck_10470101);
                                    postQ.ApplyOperation(bRec.Op, bRec.Entries, bRec.CauseId);
                                    if (hadBefore && (bRec.Op == 0 || bRec.Op == 2) &&
                                        !ContainsUidWithBuffId(postQ, nextCauseId, BuffIdMandarinDuck_10470101))
                                    {
                                        removedQ = true;
                                    }
                                    else if (!knownMark && bRec.Op == 2 && bRec.Entries != null)
                                    {
                                        for (int ei = 0; ei < bRec.Entries.Count; ei++)
                                        {
                                            if (bRec.Entries[ei].BuffId == BuffIdMandarinDuck_10470101 && bRec.Entries[ei].UniqueId == nextCauseId)
                                            {
                                                removedQ = true;
                                                break;
                                            }
                                        }
                                    }
                                }
                                if (removedQ && !ContainsUidWithBuffId(postQ, nextCauseId, BuffIdMandarinDuck_10470101))
                                {
                                    mrLast.Consumed1047Uids.Add(nextCauseId);
                                    causeOwnerMeeting = mrLast;
                                    causeOwnerIsLatest = true;
                                    break;
                                }
                                else if (removedQ)
                                {
                                    mrLast.AmbiguousRestored1047Uids ??= new HashSet<long>();
                                    mrLast.AmbiguousRestored1047Uids.Add(nextCauseId);
                                }
                            }
                        }
                        // R8-F5 + R9-F4 + R9-F6: If a heal-only split packet arrives under a partner's 10470101 UID
                        // BEFORE a later same-meeting HeroBuff packet removes that partner's mark, authenticate via
                        // cumulative read-only lookahead across the full contiguous meeting window (bridging neutral/gold
                        // packets, and rejecting removal+restore splits such as Op=2 followed by Op=0 retaining the mark).
                        if (causeOwnerMeeting == null && matchedMeetings.Count > 0 && frameHpByVictim != null)
                        {
                            var mrLast = matchedMeetings[matchedMeetings.Count - 1];
                            List<(long Pid, bool KnownMark, LiveBuffMap PostQ, bool SawRemoved, bool SawExplicitOp2)> candStates = null;
                            foreach (long qCand in mrLast.LivingOccupants)
                            {
                                if (qCand == mrLast.OwnerId) continue;
                                if (effectiveGroupOwners != null && effectiveGroupOwners.Count > 0)
                                {
                                    bool ownersOk = true;
                                    foreach (long go in effectiveGroupOwners)
                                    {
                                        if (go != qCand && go != mrLast.OwnerId &&
                                            (mrLast.ConfirmedMarkedParticipants == null || !mrLast.ConfirmedMarkedParticipants.Contains(go)) &&
                                            !mrLast.HealCorroboratedPartners.Contains(go))
                                        {
                                            ownersOk = false;
                                            break;
                                        }
                                    }
                                    if (!ownersOk) continue;
                                }
                                var preQ = BuildCausalBuffMap(state, interveningBuffOpsByPlayer, matchedMeetings, qCand, mrLast.PlaceSeqIdx, groupStartJ - 1);
                                if (preQ == null) continue;
                                bool knownMark = ContainsUidWithBuffId(preQ, nextCauseId, BuffIdMandarinDuck_10470101);
                                if (!knownMark && preQ.HasCompleteInventory) continue;
                                candStates ??= new List<(long, bool, LiveBuffMap, bool, bool)>(2);
                                candStates.Add((qCand, knownMark, preQ.Clone(), false, false));
                            }
                            if (candStates != null)
                            {
                                for (int lookP = groupEndJ + 1; lookP < scanEndExclusive; lookP++)
                                {
                                    if (consumedGroupFrames.Contains(lookP)) continue;
                                    int pCmd = frames[lookP].CmdId;
                                    int pLen = frames[lookP].Length;
                                    if (pCmd == CmdRoomHeroCardChange) continue;
                                    if (pCmd != 1040 || pLen <= 0) break;
                                    dynamic peekAttr = decoder.TryDecode("party.protocol.UpdateHeroAttrS2C", bytes, frames[lookP].Offset, pLen);
                                    if (peekAttr == null) break;
                                    if (HasBlockingMovementOrLayoutEffect((object)peekAttr, players, lookP, frames, nextNon1040StateFrame))
                                        break;
                                    int pCauseSource = CraneCauseSourceUnknown;
                                    long pCauseId = 0;
                                    long pOwner = 0;
                                    try { if (peekAttr.Cause != null) pCauseSource = Convert.ToInt32(peekAttr.Cause.S); } catch { }
                                    try { if (peekAttr.Cause != null) pCauseId = (long)peekAttr.Cause.Id; } catch { }
                                    try { pOwner = (long)peekAttr.PlayerId; } catch { }
                                    if (pCauseSource == CraneCauseSourceHeroBuff && pCauseId > 0 &&
                                        ((mrLast.Consumed1047Uids != null && mrLast.Consumed1047Uids.Contains(pCauseId)) || pCauseId == nextCauseId))
                                    {
                                        List<CraneBuffOpRecord> peekBuffOps = null;
                                        Dictionary<long, List<(int FrameIdx, int EffIdx, object HpRaw)>> peekHp = null;
                                        bool pAdded = AppendCraneLookaheadAttrEffects((object)peekAttr, pCauseId, lookP, state, ref peekBuffOps, ref peekHp);
                                        if (pAdded && pOwner > 0 && pOwner != mrLast.OwnerId &&
                                            (mrLast.EligibleHealParticipants == null || !mrLast.EligibleHealParticipants.Contains(pOwner)))
                                            break;
                                        if (peekBuffOps != null)
                                        {
                                            for (int ci = 0; ci < candStates.Count; ci++)
                                            {
                                                var cs = candStates[ci];
                                                bool removedQ = cs.SawRemoved;
                                                bool explicitOp2Q = cs.SawExplicitOp2;
                                                for (int bi = 0; bi < peekBuffOps.Count; bi++)
                                                {
                                                    var bRec = peekBuffOps[bi];
                                                    if (bRec.TargetPlayerId != cs.Pid) continue;
                                                    bool hadBefore = ContainsUidWithBuffId(cs.PostQ, nextCauseId, BuffIdMandarinDuck_10470101);
                                                    cs.PostQ.ApplyOperation(bRec.Op, bRec.Entries, bRec.CauseId);
                                                    if (hadBefore && (bRec.Op == 0 || bRec.Op == 2) &&
                                                        !ContainsUidWithBuffId(cs.PostQ, nextCauseId, BuffIdMandarinDuck_10470101))
                                                    {
                                                        removedQ = true;
                                                        if (bRec.Op == 2) explicitOp2Q = true;
                                                    }
                                                    else if (!cs.KnownMark && bRec.Op == 2 && bRec.Entries != null)
                                                    {
                                                        for (int ei = 0; ei < bRec.Entries.Count; ei++)
                                                        {
                                                            if (bRec.Entries[ei].BuffId == BuffIdMandarinDuck_10470101 && bRec.Entries[ei].UniqueId == nextCauseId)
                                                            {
                                                                removedQ = true;
                                                                explicitOp2Q = true;
                                                                break;
                                                            }
                                                        }
                                                    }
                                                }
                                                candStates[ci] = (cs.Pid, cs.KnownMark, cs.PostQ, removedQ, explicitOp2Q);
                                            }
                                        }
                                        continue;
                                    }
                                    if ((pCauseSource == CraneCauseSourceUnknown ||
                                         pCauseSource == CraneCauseSourceHeroBuff ||
                                         pCauseSource == CraneCauseSourceLandBuff) &&
                                        TryExtractPureNeutralBridgeSkips(
                                            (object)peekAttr, lookP, state, stagedByVictim, trackedHpByPlayer, trackedMaxHpByPlayer,
                                            nonStagedPendingCapSteps, nonStagedBlockedByNonReunionHp, nonStagedAmbiguousHp,
                                            frameHpByVictim, out _))
                                    {
                                        continue;
                                    }
                                    break;
                                }
                                bool anyRestoredQ = false;
                                for (int ci = 0; ci < candStates.Count; ci++)
                                {
                                    var cs = candStates[ci];
                                    if (!cs.SawRemoved) continue;
                                    if (!ContainsUidWithBuffId(cs.PostQ, nextCauseId, BuffIdMandarinDuck_10470101))
                                    {
                                        mrLast.Consumed1047Uids.Add(nextCauseId);
                                        if (cs.SawExplicitOp2 && mrLast.UncertainOthers != null && mrLast.UncertainOthers.Contains(cs.Pid))
                                        {
                                            mrLast.ConfirmedMarkedParticipants.Add(cs.Pid);
                                            mrLast.RefreshPartnerConfirmation();
                                        }
                                        causeOwnerMeeting = mrLast;
                                        causeOwnerIsLatest = true;
                                        break;
                                    }
                                    anyRestoredQ = true;
                                }
                                if (causeOwnerMeeting == null && anyRestoredQ)
                                {
                                    mrLast.AmbiguousRestored1047Uids ??= new HashSet<long>();
                                    mrLast.AmbiguousRestored1047Uids.Add(nextCauseId);
                                }
                            }
                        }
                        // R9-F5: If a heal-only HeroBuff packet arrives under a participant's 10470101 UID BEFORE the
                        // first mark removal of an unconsumed meeting (e.g. heals under 10472, then removals under 10471),
                        // look ahead across neutral/gold bridges to verify the later removals identify and genuinely
                        // consume both marks without restoring them, and validate all heal packet owners.
                        if (causeOwnerMeeting == null && frameHpByVictim != null && frameBuffOps == null &&
                            state.MeetingEvents.Count > consumedMeetings.Count)
                        {
                            for (int lookP = groupEndJ + 1; lookP < scanEndExclusive; lookP++)
                            {
                                if (consumedGroupFrames.Contains(lookP)) continue;
                                int pCmd = frames[lookP].CmdId;
                                int pLen = frames[lookP].Length;
                                if (pCmd == CmdRoomHeroCardChange) continue;
                                if (pCmd != 1040 || pLen <= 0) break;
                                dynamic peekAttr = decoder.TryDecode("party.protocol.UpdateHeroAttrS2C", bytes, frames[lookP].Offset, pLen);
                                if (peekAttr == null) break;
                                if (HasBlockingMovementOrLayoutEffect((object)peekAttr, players, lookP, frames, nextNon1040StateFrame))
                                    break;
                                int pCauseSource = CraneCauseSourceUnknown;
                                long pCauseId = 0;
                                long pOwner = 0;
                                try { if (peekAttr.Cause != null) pCauseSource = Convert.ToInt32(peekAttr.Cause.S); } catch { }
                                try { if (peekAttr.Cause != null) pCauseId = (long)peekAttr.Cause.Id; } catch { }
                                try { pOwner = (long)peekAttr.PlayerId; } catch { }
                                if (pCauseSource == CraneCauseSourceHeroBuff && pCauseId > 0 && pCauseId != nextCauseId)
                                {
                                    int remStart = lookP;
                                    int remEnd = lookP;
                                    HashSet<long> remOwners = null;
                                    List<CraneBuffOpRecord> remBuffOps = null;
                                    Dictionary<long, List<(int FrameIdx, int EffIdx, object HpRaw)>> remHp = null;
                                    if (AppendCraneLookaheadAttrEffects((object)peekAttr, pCauseId, lookP, state, ref remBuffOps, ref remHp) && pOwner > 0)
                                        remOwners = new HashSet<long> { pOwner };
                                    for (int remK = lookP + 1; remK < scanEndExclusive; remK++)
                                    {
                                        if (consumedGroupFrames.Contains(remK)) continue;
                                        int rCmd = frames[remK].CmdId;
                                        int rLen = frames[remK].Length;
                                        if (rCmd == CmdRoomHeroCardChange) continue;
                                        if (rCmd != 1040 || rLen <= 0) break;
                                        dynamic remAttr = decoder.TryDecode("party.protocol.UpdateHeroAttrS2C", bytes, frames[remK].Offset, rLen);
                                        if (remAttr == null) break;
                                        if (HasBlockingMovementOrLayoutEffect((object)remAttr, players, remK, frames, nextNon1040StateFrame))
                                            break;
                                        int rSrc = CraneCauseSourceUnknown;
                                        long rCid = 0, rOwn = 0;
                                        try { if (remAttr.Cause != null) rSrc = Convert.ToInt32(remAttr.Cause.S); } catch { }
                                        try { if (remAttr.Cause != null) rCid = (long)remAttr.Cause.Id; } catch { }
                                        try { rOwn = (long)remAttr.PlayerId; } catch { }
                                        if (rSrc == CraneCauseSourceHeroBuff && rCid == pCauseId)
                                        {
                                            if (AppendCraneLookaheadAttrEffects((object)remAttr, pCauseId, remK, state, ref remBuffOps, ref remHp) && rOwn > 0)
                                            {
                                                remOwners ??= new HashSet<long>();
                                                remOwners.Add(rOwn);
                                            }
                                            remEnd = remK;
                                            continue;
                                        }
                                        if ((rSrc == CraneCauseSourceUnknown || rSrc == CraneCauseSourceHeroBuff || rSrc == CraneCauseSourceLandBuff) &&
                                            TryExtractPureNeutralBridgeSkips(
                                                (object)remAttr, remK, state, stagedByVictim, trackedHpByPlayer, trackedMaxHpByPlayer,
                                                nonStagedPendingCapSteps, nonStagedBlockedByNonReunionHp, nonStagedAmbiguousHp,
                                                remHp ?? frameHpByVictim, out _))
                                        {
                                            continue;
                                        }
                                        break;
                                    }
                                    var lookRec = TryMatchReunionFrame(
                                        state, interveningBuffOpsByPlayer, matchedMeetings, consumedMeetings,
                                        remStart, remEnd, pCauseSource, pCauseId, remOwners, remBuffOps, remHp,
                                        trackedHpByPlayer, trackedMaxHpByPlayer, stagedByVictim, nonStagedPendingCapSteps);
                                    if (lookRec != null)
                                    {
                                        var ownerPre = BuildCausalBuffMap(state, interveningBuffOpsByPlayer, matchedMeetings, lookRec.OwnerId, lookRec.PlaceSeqIdx, groupStartJ - 1);
                                        var ownerPost = ownerPre != null ? ownerPre.Clone() : new LiveBuffMap();
                                        if (remBuffOps != null)
                                        {
                                            for (int bi = 0; bi < remBuffOps.Count; bi++)
                                                if (remBuffOps[bi].TargetPlayerId == lookRec.OwnerId)
                                                    ownerPost.ApplyOperation(remBuffOps[bi].Op, remBuffOps[bi].Entries, remBuffOps[bi].CauseId);
                                        }
                                        List<(long Pid, bool KnownMark, LiveBuffMap PostQ, bool SawRemoved, bool SawExplicitOp2)> preCands = null;
                                        foreach (long qCand in lookRec.LivingOccupants)
                                        {
                                            var preQ = BuildCausalBuffMap(state, interveningBuffOpsByPlayer, matchedMeetings, qCand, lookRec.PlaceSeqIdx, groupStartJ - 1);
                                            if (preQ == null) continue;
                                            bool knownMark = ContainsUidWithBuffId(preQ, nextCauseId, BuffIdMandarinDuck_10470101);
                                            if (!knownMark && preQ.HasCompleteInventory) continue;
                                            var postQ = preQ.Clone();
                                            bool removedQ = false, explicitOp2Q = false;
                                            if (remBuffOps != null)
                                            {
                                                for (int bi = 0; bi < remBuffOps.Count; bi++)
                                                {
                                                    var bRec = remBuffOps[bi];
                                                    if (bRec.TargetPlayerId != qCand) continue;
                                                    bool hadBefore = ContainsUidWithBuffId(postQ, nextCauseId, BuffIdMandarinDuck_10470101);
                                                    postQ.ApplyOperation(bRec.Op, bRec.Entries, bRec.CauseId);
                                                    if (hadBefore && (bRec.Op == 0 || bRec.Op == 2) && !ContainsUidWithBuffId(postQ, nextCauseId, BuffIdMandarinDuck_10470101))
                                                    {
                                                        removedQ = true;
                                                        if (bRec.Op == 2) explicitOp2Q = true;
                                                    }
                                                    else if (!knownMark && bRec.Op == 2 && bRec.Entries != null)
                                                    {
                                                        for (int ei = 0; ei < bRec.Entries.Count; ei++)
                                                            if (bRec.Entries[ei].BuffId == BuffIdMandarinDuck_10470101 && bRec.Entries[ei].UniqueId == nextCauseId)
                                                            { removedQ = true; explicitOp2Q = true; break; }
                                                    }
                                                }
                                            }
                                            preCands ??= new List<(long, bool, LiveBuffMap, bool, bool)>(2);
                                            preCands.Add((qCand, knownMark, postQ, removedQ, explicitOp2Q));
                                        }
                                        if (preCands != null)
                                        {
                                            for (int tailP = remEnd + 1; tailP < scanEndExclusive; tailP++)
                                            {
                                                if (consumedGroupFrames.Contains(tailP)) continue;
                                                int tCmd = frames[tailP].CmdId;
                                                int tLen = frames[tailP].Length;
                                                if (tCmd == CmdRoomHeroCardChange) continue;
                                                if (tCmd != 1040 || tLen <= 0) break;
                                                dynamic tailAttr = decoder.TryDecode("party.protocol.UpdateHeroAttrS2C", bytes, frames[tailP].Offset, tLen);
                                                if (tailAttr == null) break;
                                                if (HasBlockingMovementOrLayoutEffect((object)tailAttr, players, tailP, frames, nextNon1040StateFrame))
                                                    break;
                                                int tSrc = CraneCauseSourceUnknown;
                                                long tCid = 0, tOwn = 0;
                                                try { if (tailAttr.Cause != null) tSrc = Convert.ToInt32(tailAttr.Cause.S); } catch { }
                                                try { if (tailAttr.Cause != null) tCid = (long)tailAttr.Cause.Id; } catch { }
                                                try { tOwn = (long)tailAttr.PlayerId; } catch { }
                                                if (tSrc == CraneCauseSourceHeroBuff && tCid > 0 &&
                                                    (tCid == pCauseId || tCid == nextCauseId || (lookRec.Consumed1047Uids != null && lookRec.Consumed1047Uids.Contains(tCid))))
                                                {
                                                    List<CraneBuffOpRecord> tBuffOps = null;
                                                    Dictionary<long, List<(int FrameIdx, int EffIdx, object HpRaw)>> tHp = null;
                                                    bool tAdded = AppendCraneLookaheadAttrEffects((object)tailAttr, tCid, tailP, state, ref tBuffOps, ref tHp);
                                                    if (tAdded && tOwn > 0 && tOwn != lookRec.OwnerId &&
                                                        (lookRec.EligibleHealParticipants == null || !lookRec.EligibleHealParticipants.Contains(tOwn)))
                                                        break;
                                                    if (tBuffOps != null)
                                                    {
                                                        for (int bi = 0; bi < tBuffOps.Count; bi++)
                                                            if (tBuffOps[bi].TargetPlayerId == lookRec.OwnerId)
                                                                ownerPost.ApplyOperation(tBuffOps[bi].Op, tBuffOps[bi].Entries, tBuffOps[bi].CauseId);
                                                        for (int ci = 0; ci < preCands.Count; ci++)
                                                        {
                                                            var cs = preCands[ci];
                                                            bool rQ = cs.SawRemoved, eOp2 = cs.SawExplicitOp2;
                                                            for (int bi = 0; bi < tBuffOps.Count; bi++)
                                                            {
                                                                var bRec = tBuffOps[bi];
                                                                if (bRec.TargetPlayerId != cs.Pid) continue;
                                                                bool hadBefore = ContainsUidWithBuffId(cs.PostQ, nextCauseId, BuffIdMandarinDuck_10470101);
                                                                cs.PostQ.ApplyOperation(bRec.Op, bRec.Entries, bRec.CauseId);
                                                                if (hadBefore && (bRec.Op == 0 || bRec.Op == 2) && !ContainsUidWithBuffId(cs.PostQ, nextCauseId, BuffIdMandarinDuck_10470101))
                                                                { rQ = true; if (bRec.Op == 2) eOp2 = true; }
                                                                else if (!cs.KnownMark && bRec.Op == 2 && bRec.Entries != null)
                                                                {
                                                                    for (int ei = 0; ei < bRec.Entries.Count; ei++)
                                                                        if (bRec.Entries[ei].BuffId == BuffIdMandarinDuck_10470101 && bRec.Entries[ei].UniqueId == nextCauseId)
                                                                        { rQ = true; eOp2 = true; break; }
                                                                }
                                                            }
                                                            preCands[ci] = (cs.Pid, cs.KnownMark, cs.PostQ, rQ, eOp2);
                                                        }
                                                    }
                                                    continue;
                                                }
                                                if ((tSrc == CraneCauseSourceUnknown || tSrc == CraneCauseSourceHeroBuff || tSrc == CraneCauseSourceLandBuff) &&
                                                    TryExtractPureNeutralBridgeSkips(
                                                        (object)tailAttr, tailP, state, stagedByVictim, trackedHpByPlayer, trackedMaxHpByPlayer,
                                                        nonStagedPendingCapSteps, nonStagedBlockedByNonReunionHp, nonStagedAmbiguousHp,
                                                        frameHpByVictim, out _))
                                                {
                                                    continue;
                                                }
                                                break;
                                            }
                                            if (!ContainsUidWithBuffId(ownerPost, pCauseId, BuffIdMandarinDuck_10470101))
                                            {
                                                for (int ci = 0; ci < preCands.Count; ci++)
                                                {
                                                    var cs = preCands[ci];
                                                    if (!cs.SawRemoved || ContainsUidWithBuffId(cs.PostQ, nextCauseId, BuffIdMandarinDuck_10470101))
                                                        continue;
                                                    bool healOwnersOk = true;
                                                    if (effectiveGroupOwners != null && effectiveGroupOwners.Count > 0)
                                                    {
                                                        foreach (long go in effectiveGroupOwners)
                                                        {
                                                            if (go != lookRec.OwnerId && go != cs.Pid &&
                                                                (lookRec.ConfirmedMarkedParticipants == null || !lookRec.ConfirmedMarkedParticipants.Contains(go)) &&
                                                                !lookRec.HealCorroboratedPartners.Contains(go))
                                                            {
                                                                healOwnersOk = false;
                                                                break;
                                                            }
                                                        }
                                                    }
                                                    if (!healOwnersOk) continue;
                                                    lookRec.Consumed1047Uids.Add(nextCauseId);
                                                    if (cs.SawExplicitOp2 && lookRec.UncertainOthers != null && lookRec.UncertainOthers.Contains(cs.Pid))
                                                    {
                                                        lookRec.ConfirmedMarkedParticipants.Add(cs.Pid);
                                                        lookRec.RefreshPartnerConfirmation();
                                                    }
                                                    lookRec.BuffTouchedPlayers.Clear();
                                                    lookRec.MarkRemovedPlayers.Clear();
                                                    lookRec.ReunionFrameIdx = groupEndJ;
                                                    consumedMeetings.Add(lookRec.MeetingIdx);
                                                    matchedMeetings.Add(lookRec);
                                                    causeOwnerMeeting = lookRec;
                                                    causeOwnerIsLatest = true;
                                                    break;
                                                }
                                            }
                                        }
                                    }
                                    break;
                                }
                                if ((pCauseSource == CraneCauseSourceUnknown ||
                                     pCauseSource == CraneCauseSourceHeroBuff ||
                                     pCauseSource == CraneCauseSourceLandBuff) &&
                                    TryExtractPureNeutralBridgeSkips(
                                        (object)peekAttr, lookP, state, stagedByVictim, trackedHpByPlayer, trackedMaxHpByPlayer,
                                        nonStagedPendingCapSteps, nonStagedBlockedByNonReunionHp, nonStagedAmbiguousHp,
                                        frameHpByVictim, out _))
                                {
                                    continue;
                                }
                                break;
                            }
                        }
                    }

                    // R4-F3 + R5-F11 + R9-F3 + R9-F4: When a split reunion group under the same consumed 10470101 cause UID
                    // (or partner's own removed UID) carries buff ops, evaluate the NET post-group buff state per participant
                    // BEFORE appending frameBuffOps to interveningBuffOpsByPlayer, so an Op=0 retaining/restoring a mark
                    // never counts as removal (and restored Op=2 UIDs are recorded in AmbiguousRestored1047Uids).
                    if (causeOwnerMeeting != null && causeOwnerIsLatest && frameBuffOps != null)
                    {
                        bool anySplitBuffRemoved = false;
                        HashSet<long> splitTargets = null;
                        for (int bi = 0; bi < frameBuffOps.Count; bi++)
                        {
                            long bPid = frameBuffOps[bi].TargetPlayerId;
                            if (!causeOwnerMeeting.LivingOccupants.Contains(bPid)) continue;
                            splitTargets ??= new HashSet<long>();
                            splitTargets.Add(bPid);
                        }
                        if (splitTargets != null)
                        {
                            foreach (long bPid in splitTargets)
                            {
                                var preB = BuildCausalBuffMap(state, interveningBuffOpsByPlayer, matchedMeetings, bPid, causeOwnerMeeting.PlaceSeqIdx, groupStartJ - 1);
                                var postB = preB != null ? preB.Clone() : new LiveBuffMap();
                                List<long> op2Uids = null;
                                bool sawOp2ZeroUid = false;
                                for (int bi = 0; bi < frameBuffOps.Count; bi++)
                                {
                                    var bRec = frameBuffOps[bi];
                                    if (bRec.TargetPlayerId != bPid) continue;
                                    postB.ApplyOperation(bRec.Op, bRec.Entries, bRec.CauseId);
                                    if (bRec.Op == 2 && bRec.Entries != null)
                                    {
                                        for (int ei = 0; ei < bRec.Entries.Count; ei++)
                                        {
                                            if (bRec.Entries[ei].BuffId == BuffIdMandarinDuck_10470101)
                                            {
                                                long uid = bRec.Entries[ei].UniqueId;
                                                if (uid > 0)
                                                {
                                                    op2Uids ??= new List<long>(2);
                                                    op2Uids.Add(uid);
                                                }
                                                else sawOp2ZeroUid = true;
                                            }
                                        }
                                    }
                                }
                                bool removed1047 = false;
                                if (preB != null)
                                {
                                    var preSnap = preB.SnapshotEntries();
                                    for (int si = 0; si < preSnap.Count; si++)
                                    {
                                        var se = preSnap[si];
                                        if (se.BuffId == BuffIdMandarinDuck_10470101 && se.UniqueId > 0)
                                        {
                                            if (!ContainsUidWithBuffId(postB, se.UniqueId, BuffIdMandarinDuck_10470101))
                                            {
                                                removed1047 = true;
                                                causeOwnerMeeting.Consumed1047Uids.Add(se.UniqueId);
                                            }
                                            else if (op2Uids != null && op2Uids.Contains(se.UniqueId))
                                            {
                                                causeOwnerMeeting.AmbiguousRestored1047Uids ??= new HashSet<long>();
                                                causeOwnerMeeting.AmbiguousRestored1047Uids.Add(se.UniqueId);
                                            }
                                        }
                                    }
                                }
                                if (op2Uids != null)
                                {
                                    for (int ci = 0; ci < op2Uids.Count; ci++)
                                    {
                                        long uid = op2Uids[ci];
                                        if (!ContainsUidWithBuffId(postB, uid, BuffIdMandarinDuck_10470101))
                                        {
                                            removed1047 = true;
                                            causeOwnerMeeting.Consumed1047Uids.Add(uid);
                                        }
                                        else
                                        {
                                            causeOwnerMeeting.AmbiguousRestored1047Uids ??= new HashSet<long>();
                                            causeOwnerMeeting.AmbiguousRestored1047Uids.Add(uid);
                                        }
                                    }
                                }
                                else if (sawOp2ZeroUid && !postB.ContainsBuff(BuffIdMandarinDuck_10470101))
                                {
                                    removed1047 = true;
                                }
                                causeOwnerMeeting.BuffTouchedPlayers.Add(bPid);
                                if (removed1047)
                                {
                                    anySplitBuffRemoved = true;
                                    causeOwnerMeeting.MarkRemovedPlayers ??= new HashSet<long>();
                                    causeOwnerMeeting.MarkRemovedPlayers.Add(bPid);
                                    if (causeOwnerMeeting.UncertainOthers != null && causeOwnerMeeting.UncertainOthers.Contains(bPid))
                                    {
                                        causeOwnerMeeting.ConfirmedMarkedParticipants.Add(bPid);
                                        causeOwnerMeeting.RefreshPartnerConfirmation();
                                    }
                                }
                            }
                        }
                        if (anySplitBuffRemoved)
                            causeOwnerMeeting.ReunionFrameIdx = Math.Max(causeOwnerMeeting.ReunionFrameIdx, groupEndJ);
                    }

                    if (frameBuffOps != null)
                    {
                        for (int bi = 0; bi < frameBuffOps.Count; bi++)
                        {
                            var bRec = frameBuffOps[bi];
                            if (!interveningBuffOpsByPlayer.TryGetValue(bRec.TargetPlayerId, out var bList))
                            {
                                bList = new List<CraneBuffOpRecord>(2);
                                interveningBuffOpsByPlayer[bRec.TargetPlayerId] = bList;
                            }
                            bList.Add(bRec);
                        }
                    }

                    // R7-F2 + R7-F6 + R8-F4 + R9-F1 + R9-F3 + R9-F4: Whenever a pre-damage reunion (or split continuation)
                    // resolves, record confirmed mark-removal participation ONLY for players whose 10470101 mark was
                    // actually removed (never an unchanged Op=0 snapshot), defer pending-cap promotion until after the
                    // lookahead loop so an earlier pending cap never overrides an explicitly capped heal, flush buffered
                    // neutral skips, and mark ambiguous any victim whose split heal matched a consumed or restored UID.
                    MatchedReunionRecord activeMeeting = matchedRec ?? causeOwnerMeeting;
                    if (activeMeeting != null)
                    {
                        foreach (var kvSt in stagedByVictim)
                        {
                            long vPid = kvSt.Key;
                            var vSt = kvSt.Value;
                            if (vSt.UnmatchedHeroBuffHpCauseFrames.Count > 0 &&
                                (activeMeeting.Consumed1047Uids != null || activeMeeting.AmbiguousRestored1047Uids != null) &&
                                vSt.Cand.HpSeqIdx >= activeMeeting.PlaceSeqIdx &&
                                activeMeeting.EligibleHealParticipants != null &&
                                activeMeeting.EligibleHealParticipants.Contains(vPid))
                            {
                                bool hitConsumedUid = false;
                                foreach (long uUid in vSt.UnmatchedHeroBuffHpCauseFrames.Keys)
                                {
                                    if ((activeMeeting.Consumed1047Uids != null && activeMeeting.Consumed1047Uids.Contains(uUid)) ||
                                        (activeMeeting.AmbiguousRestored1047Uids != null && activeMeeting.AmbiguousRestored1047Uids.Contains(uUid)))
                                    { hitConsumedUid = true; break; }
                                }
                                if (hitConsumedUid)
                                {
                                    vSt.Blocked = true;
                                    vSt.BestMatch = null;
                                    vSt.MarkAmbiguousHp = true;
                                    if (groupEndJ > vSt.AmbiguousDupFrameIdx) vSt.AmbiguousDupFrameIdx = groupEndJ;
                                    if (activeMeeting.LivingOccupants.Contains(vPid))
                                        activeMeeting.HealedParticipants.Add(vPid);
                                }
                            }
                            if (!vSt.Blocked && !vSt.MarkAmbiguousHp &&
                                vSt.Cand.HpSeqIdx >= activeMeeting.PlaceSeqIdx &&
                                activeMeeting.MarkRemovedPlayers != null &&
                                activeMeeting.MarkRemovedPlayers.Contains(vPid) &&
                                activeMeeting.ConfirmedMarkedParticipants != null &&
                                activeMeeting.ConfirmedMarkedParticipants.Contains(vPid))
                            {
                                if (!vSt.ParticipatedMeetings.Contains(activeMeeting))
                                    vSt.ParticipatedMeetings.Add(activeMeeting);
                            }
                            if ((vSt.HasAnyHealStep || vSt.ParticipatedMeetings.Count > 0) && vSt.BestMatch != null && !vSt.MarkAmbiguousHp &&
                                vSt.PendingNeutralNoOpSkips.Count > 0 &&
                                vSt.Cand.HpSeqIdx >= activeMeeting.PlaceSeqIdx)
                            {
                                vSt.StagedSkipHpEffects.AddRange(vSt.PendingNeutralNoOpSkips);
                                vSt.PendingNeutralNoOpSkips.Clear();
                                vSt.BestMatch = new StagedCommitSnapshot(
                                    vSt.StagedHp,
                                    vSt.StagedMaxHp,
                                    false,
                                    new List<(int, int)>(vSt.StagedSkipHpEffects));
                            }
                        }
                        if (activeMeeting.MarkRemovedPlayers != null && activeMeeting.ConfirmedMarkedParticipants != null)
                        {
                            foreach (long btPid in activeMeeting.MarkRemovedPlayers)
                            {
                                if (!stagedByVictim.ContainsKey(btPid) &&
                                    activeMeeting.ConfirmedMarkedParticipants.Contains(btPid) &&
                                    (!state.FirstHpByPlayer.TryGetValue(btPid, out var btFirstHp) ||
                                     btFirstHp.SeqIdx >= activeMeeting.PlaceSeqIdx))
                                {
                                    nonStagedReunionParticipants.Add(btPid);
                                }
                            }
                        }
                        if (nonStagedUnmatchedHeroBuffHpCauseUids.Count > 0 &&
                            (activeMeeting.Consumed1047Uids != null || activeMeeting.AmbiguousRestored1047Uids != null))
                        {
                            foreach (var kvNs in nonStagedUnmatchedHeroBuffHpCauseUids)
                            {
                                if (activeMeeting.EligibleHealParticipants != null &&
                                    activeMeeting.EligibleHealParticipants.Contains(kvNs.Key) &&
                                    ((activeMeeting.Consumed1047Uids != null && kvNs.Value.Overlaps(activeMeeting.Consumed1047Uids)) ||
                                     (activeMeeting.AmbiguousRestored1047Uids != null && kvNs.Value.Overlaps(activeMeeting.AmbiguousRestored1047Uids))))
                                {
                                    nonStagedAmbiguousHp.Add(kvNs.Key);
                                    if (activeMeeting.LivingOccupants.Contains(kvNs.Key))
                                        activeMeeting.HealedParticipants.Add(kvNs.Key);
                                }
                            }
                        }
                    }

                    if (frameHpByVictim == null) continue;

                    foreach (var kv in frameHpByVictim)
                    {
                        long hpPid = kv.Key;
                        var recList = kv.Value;
                        bool isStagedVictim = stagedByVictim.TryGetValue(hpPid, out var stPreCheck);
                        int curInitHp = isStagedVictim
                            ? stPreCheck.StagedHp
                            : (trackedHpByPlayer.TryGetValue(hpPid, out int thInit) ? thInit : 0);
                        int curInitMax = isStagedVictim
                            ? stPreCheck.StagedMaxHp
                            : (trackedMaxHpByPlayer.TryGetValue(hpPid, out int tmInit) ? tmInit : 0);
                        List<(int FrameIdx, int EffIdx, int CapMaxHp)> curPendCaps = isStagedVictim
                            ? stPreCheck.PendingCapSteps
                            : (nonStagedPendingCapSteps.TryGetValue(hpPid, out var nsInitCaps) ? nsInitCaps : null);
                        int curCraneMax = isStagedVictim ? stPreCheck.Cand.CraneMaxHp : 0;
                        // R6-F6: Count only substantive non-cap HP entries (excluding zero-delta neutral receipts at
                        // the stepped HP) so a same-UID neutral 11->11 receipt never triggers false duplicate ambiguity.
                        int nonCapCount = CountSubstantiveNonCapHpEntries(
                            recList, curInitHp, curInitMax, curPendCaps, curCraneMax, out var neutralRecIndices);

                        // R3-F1 + R4-F3 + R5-F6 + R6-F3: Cross-frame HeroBuff reusing an already-consumed 10470101 cause UID
                        // is a DUPLICATE iff this participant already received a heal from that meeting (or gets >1
                        // substantive non-cap HP entries here); taint partner heal-only corroboration immediately and
                        // preserve any same-group cap-only update!
                        if (causeOwnerMeeting != null &&
                            causeOwnerMeeting.LivingOccupants.Contains(hpPid) &&
                            nonCapCount > 0 &&
                            (causeOwnerMeeting.HealedParticipants.Contains(hpPid) || nonCapCount > 1))
                        {
                            causeOwnerMeeting.DuplicateTaintedPartners.Add(hpPid);
                            causeOwnerMeeting.RefreshPartnerConfirmation();
                            if (isStagedVictim)
                            {
                                RecordStagedReunionCaps(stPreCheck, recList);
                                stPreCheck.Blocked = true;
                                stPreCheck.BestMatch = null;
                                stPreCheck.MarkAmbiguousHp = true;
                                if (groupEndJ > stPreCheck.AmbiguousDupFrameIdx) stPreCheck.AmbiguousDupFrameIdx = groupEndJ;
                            }
                            else
                            {
                                nonStagedAmbiguousHp.Add(hpPid);
                                extraDuplicateHealVictims ??= new Dictionary<long, int>(2);
                                extraDuplicateHealVictims[hpPid] = extraDuplicateHealVictims.TryGetValue(hpPid, out int prevF) ? Math.Max(prevF, groupEndJ) : groupEndJ;
                            }
                            continue;
                        }

                        MatchedReunionRecord effectiveMeeting = matchedRec;
                        bool isSplitContinuation = false;
                        // R5-F7 + R6-F6 + R7-F7 + R8-F3: Admit continuations when EVERY explicit positive owner in the
                        // group is authorized (meeting owner, target, or confirmed marked participant), including
                        // cap-only / pure-neutral continuations (nonCapCount == 0).
                        if (effectiveMeeting == null &&
                            causeOwnerMeeting != null &&
                            causeOwnerIsLatest &&
                            causeOwnerMeeting.EligibleHealParticipants != null &&
                            causeOwnerMeeting.EligibleHealParticipants.Contains(hpPid) &&
                            (!causeOwnerMeeting.HealedParticipants.Contains(hpPid) || nonCapCount == 0))
                        {
                            bool splitOwnersOk = true;
                            if (effectiveGroupOwners != null && effectiveGroupOwners.Count > 0)
                            {
                                foreach (long go in effectiveGroupOwners)
                                {
                                    if (go != causeOwnerMeeting.OwnerId &&
                                        go != hpPid &&
                                        (causeOwnerMeeting.ConfirmedMarkedParticipants == null ||
                                         !causeOwnerMeeting.ConfirmedMarkedParticipants.Contains(go)) &&
                                        !causeOwnerMeeting.HealCorroboratedPartners.Contains(go))
                                    {
                                        splitOwnersOk = false;
                                        break;
                                    }
                                }
                            }
                            if (splitOwnersOk)
                            {
                                effectiveMeeting = causeOwnerMeeting;
                                isSplitContinuation = true;
                                effectiveMeeting.ReunionFrameIdx = Math.Max(effectiveMeeting.ReunionFrameIdx, groupEndJ);
                            }
                        }

                        if (!isStagedVictim)
                        {
                            if (effectiveMeeting == null)
                            {
                                for (int ri = 0; ri < recList.Count; ri++)
                                {
                                    var (itemFrameIdx, itemEffIdx, hpRaw) = recList[ri];
                                    if (TryExtractCapOnlyMaxHp(hpRaw, out int cMax))
                                    {
                                        // R6-F4: Defer unrelated cap-only updates for non-staged players identically to
                                        // staged victims so split outer packets never eagerly clamp tracked pre-hit HP.
                                        if (!nonStagedPendingCapSteps.TryGetValue(hpPid, out var nsList))
                                        {
                                            nsList = new List<(int, int, int)>(2);
                                            nonStagedPendingCapSteps[hpPid] = nsList;
                                        }
                                        nsList.Add((itemFrameIdx, itemEffIdx, cMax));
                                    }
                                    else
                                    {
                                        int curTh = trackedHpByPlayer.TryGetValue(hpPid, out int th0) ? th0 : 0;
                                        int curTm = trackedMaxHpByPlayer.TryGetValue(hpPid, out int tm0) ? tm0 : 0;
                                        if (!IsNeutralNoOpHpEffect(curTh, curTm, hpRaw))
                                        {
                                            // R5-F3 + R7-F6: Never advance tracked HP on unrelated non-reunion heals (even for
                                            // pending death-check targets); only mark non-reunion blocking so a later
                                            // reunion treats this target's pre-hit HP as ambiguous.
                                            if (nextCauseSource == CraneCauseSourceHeroBuff && nextCauseId > 0)
                                            {
                                                if (!nonStagedUnmatchedHeroBuffHpCauseUids.TryGetValue(hpPid, out var uSet))
                                                {
                                                    uSet = new HashSet<long>();
                                                    nonStagedUnmatchedHeroBuffHpCauseUids[hpPid] = uSet;
                                                }
                                                uSet.Add(nextCauseId);
                                            }
                                            nonStagedBlockedByNonReunionHp.Add(hpPid);
                                        }
                                    }
                                }
                                continue;
                            }

                            if (nonCapCount > 1 && effectiveMeeting.LivingOccupants.Contains(hpPid))
                            {
                                effectiveMeeting.HealedParticipants.Add(hpPid);
                                effectiveMeeting.DuplicateTaintedPartners.Add(hpPid);
                                effectiveMeeting.RefreshPartnerConfirmation();
                                nonStagedAmbiguousHp.Add(hpPid);
                                extraDuplicateHealVictims ??= new Dictionary<long, int>(2);
                                extraDuplicateHealVictims[hpPid] = extraDuplicateHealVictims.TryGetValue(hpPid, out int prevF) ? Math.Max(prevF, groupEndJ) : groupEndJ;
                                continue;
                            }

                            if (nonStagedBlockedByNonReunionHp.Contains(hpPid))
                            {
                                if (effectiveMeeting.EligibleHealParticipants != null &&
                                    effectiveMeeting.EligibleHealParticipants.Contains(hpPid) &&
                                    nonCapCount > 0)
                                {
                                    effectiveMeeting.HealedParticipants.Add(hpPid);
                                    nonStagedAmbiguousHp.Add(hpPid);
                                }
                                continue;
                            }

                            if (isSplitContinuation &&
                                effectiveMeeting.UncertainOthers != null &&
                                effectiveMeeting.UncertainOthers.Contains(hpPid))
                            {
                                int preTh = trackedHpByPlayer.TryGetValue(hpPid, out int th0) ? th0 : 0;
                                int preTm = trackedMaxHpByPlayer.TryGetValue(hpPid, out int tm0) ? tm0 : 0;
                                nonStagedPendingCapSteps.TryGetValue(hpPid, out var nsSplitCaps);
                                if (HasCorroboratingPartnerHealWithPendingCaps(recList, preTh, preTm, nsSplitCaps))
                                {
                                    effectiveMeeting.HealCorroboratedPartners.Add(hpPid);
                                    effectiveMeeting.RefreshPartnerConfirmation();
                                }
                            }
                            bool nonStagedEligible =
                                effectiveMeeting.EligibleHealParticipants != null &&
                                effectiveMeeting.EligibleHealParticipants.Contains(hpPid) &&
                                (!state.FirstHpByPlayer.TryGetValue(hpPid, out var priorFirstHp) ||
                                 priorFirstHp.SeqIdx >= effectiveMeeting.PlaceSeqIdx);
                            for (int ri = 0; ri < recList.Count; ri++)
                            {
                                var hpRaw = recList[ri].HpRaw;
                                if (neutralRecIndices != null && neutralRecIndices.Contains(ri))
                                {
                                    if (trackedHpByPlayer.TryGetValue(hpPid, out int nTh0) &&
                                        !IsNeutralNoOpHpEffect(nTh0, trackedMaxHpByPlayer.TryGetValue(hpPid, out int nTm0) ? nTm0 : 0, hpRaw) &&
                                        nonStagedPendingCapSteps.TryGetValue(hpPid, out var nsNeuCaps) && nsNeuCaps.Count > 0)
                                    {
                                        int prefHp = nTh0, prefMax = trackedMaxHpByPlayer.TryGetValue(hpPid, out int nTm1) ? nTm1 : 0;
                                        for (int pi = 0; pi < nsNeuCaps.Count; pi++)
                                        {
                                            int capVal = nsNeuCaps[pi].CapMaxHp;
                                            prefMax = capVal;
                                            if (prefHp > 0) prefHp = Math.Min(prefHp, capVal);
                                            if (prefHp > 0 && IsNeutralNoOpHpEffect(prefHp, prefMax, hpRaw))
                                            {
                                                nsNeuCaps.RemoveRange(0, pi + 1);
                                                if (nsNeuCaps.Count == 0) nonStagedPendingCapSteps.Remove(hpPid);
                                                trackedHpByPlayer[hpPid] = prefHp;
                                                trackedMaxHpByPlayer[hpPid] = prefMax;
                                                break;
                                            }
                                        }
                                    }
                                    continue;
                                }
                                if (TryExtractCapOnlyMaxHp(hpRaw, out int cMax))
                                {
                                    nonStagedPendingCapSteps.Remove(hpPid);
                                    if (trackedMaxHpByPlayer.ContainsKey(hpPid)) trackedMaxHpByPlayer[hpPid] = cMax;
                                    if (trackedHpByPlayer.TryGetValue(hpPid, out int th)) trackedHpByPlayer[hpPid] = Math.Min(th, cMax);
                                }
                                else if (nonStagedEligible && trackedHpByPlayer.TryGetValue(hpPid, out int curTh))
                                {
                                    int curTm = trackedMaxHpByPlayer.TryGetValue(hpPid, out int tm) ? tm : 0;
                                    if (TryMatchCranePreDamage1047Heal(curTh, curTm, 0, hpRaw, out int nTh, out int nTm))
                                    {
                                        trackedHpByPlayer[hpPid] = nTh;
                                        trackedMaxHpByPlayer[hpPid] = nTm;
                                        nonStagedReunionParticipants.Add(hpPid);
                                    }
                                    else if (nonStagedPendingCapSteps.TryGetValue(hpPid, out var nsHealCaps) && nsHealCaps.Count > 0)
                                    {
                                        int prefHp = curTh, prefMax = curTm;
                                        for (int pi = 0; pi < nsHealCaps.Count; pi++)
                                        {
                                            int capVal = nsHealCaps[pi].CapMaxHp;
                                            prefMax = capVal;
                                            if (prefHp > 0) prefHp = Math.Min(prefHp, capVal);
                                            if (TryMatchCranePreDamage1047Heal(prefHp, prefMax, 0, hpRaw, out nTh, out nTm))
                                            {
                                                nsHealCaps.RemoveRange(0, pi + 1);
                                                if (nsHealCaps.Count == 0) nonStagedPendingCapSteps.Remove(hpPid);
                                                trackedHpByPlayer[hpPid] = nTh;
                                                trackedMaxHpByPlayer[hpPid] = nTm;
                                                nonStagedReunionParticipants.Add(hpPid);
                                                break;
                                            }
                                        }
                                    }
                                }
                            }
                            if (nonCapCount > 0 && effectiveMeeting.LivingOccupants.Contains(hpPid))
                            {
                                effectiveMeeting.HealedParticipants.Add(hpPid);
                            }
                            continue;
                        }
                        var st = stPreCheck;

                        if (st.Blocked)
                        {
                            // R4-F1 + R6-F3 + R7-F5: Record same-reunion cap continuations for already-ambiguous victims,
                            // and invalidate stale BestMatch if a causal reunion follows a blocking non-reunion HP effect.
                            if (effectiveMeeting != null &&
                                st.Cand.HpSeqIdx >= effectiveMeeting.PlaceSeqIdx &&
                                effectiveMeeting.EligibleHealParticipants != null &&
                                effectiveMeeting.EligibleHealParticipants.Contains(hpPid))
                            {
                                if (st.MarkAmbiguousHp)
                                {
                                    RecordStagedReunionCaps(st, recList);
                                }
                                else if (st.BlockedByNonReunionHp && nonCapCount > 0)
                                {
                                    RecordStagedReunionCaps(st, recList);
                                    effectiveMeeting.HealedParticipants.Add(hpPid);
                                    st.BestMatch = null;
                                    st.MarkAmbiguousHp = true;
                                    if (groupEndJ > st.AmbiguousDupFrameIdx) st.AmbiguousDupFrameIdx = groupEndJ;
                                }
                            }
                            else if (effectiveMeeting == null &&
                                     nextCauseSource == CraneCauseSourceHeroBuff &&
                                     nextCauseId > 0 &&
                                     nonCapCount > 0)
                            {
                                st.UnmatchedHeroBuffHpCauseFrames[nextCauseId] = groupEndJ;
                            }
                            continue;
                        }

                        if (effectiveMeeting == null)
                        {
                            // R4-F5 + R4-F1 + R5-F1: Defer non-reunion cap-only updates in PendingCapSteps until evidenced
                            // by CraneMaxHp, downward clamp to CraneOriHp, or a later reunion heal needing the new cap;
                            // buffer pure neutral no-op HP receipts (e.g. 10->10, including Unknown-cause) without blocking later reunions.
                            for (int ri = 0; ri < recList.Count; ri++)
                            {
                                var (itemFrameIdx, effIdx, hpRaw) = recList[ri];
                                if (TryExtractCapOnlyMaxHp(hpRaw, out int capMaxHp))
                                {
                                    st.PendingCapSteps.Add((itemFrameIdx, effIdx, capMaxHp));
                                }
                                else if (IsNeutralNoOpHpEffect(st.StagedHp, st.StagedMaxHp, hpRaw))
                                {
                                    st.PendingNeutralNoOpSkips.Add((itemFrameIdx, effIdx));
                                }
                                else
                                {
                                    if (nextCauseSource == CraneCauseSourceHeroBuff && nextCauseId > 0)
                                        st.UnmatchedHeroBuffHpCauseFrames[nextCauseId] = groupEndJ;
                                    st.Blocked = true;
                                    st.BlockedByNonReunionHp = true;
                                    break;
                                }
                            }
                            continue;
                        }

                        if (isSplitContinuation &&
                            effectiveMeeting.UncertainOthers != null &&
                            effectiveMeeting.UncertainOthers.Contains(hpPid))
                        {
                            if (HasCorroboratingPartnerHealWithPendingCaps(recList, st.StagedHp, st.StagedMaxHp, st.PendingCapSteps))
                            {
                                effectiveMeeting.HealCorroboratedPartners.Add(hpPid);
                                effectiveMeeting.RefreshPartnerConfirmation();
                            }
                        }

                        bool relevantToReunion =
                            st.Cand.HpSeqIdx >= effectiveMeeting.PlaceSeqIdx &&
                            effectiveMeeting.EligibleHealParticipants != null &&
                            effectiveMeeting.EligibleHealParticipants.Contains(hpPid);
                        if (!relevantToReunion)
                        {
                            if (nonCapCount > 0)
                            {
                                if (effectiveMeeting.LivingOccupants.Contains(hpPid))
                                    effectiveMeeting.HealedParticipants.Add(hpPid);
                                if (nonCapCount > 1 && effectiveMeeting.LivingOccupants.Contains(hpPid))
                                {
                                    effectiveMeeting.DuplicateTaintedPartners.Add(hpPid);
                                    effectiveMeeting.RefreshPartnerConfirmation();
                                    st.Blocked = true;
                                    st.BestMatch = null;
                                    st.MarkAmbiguousHp = true;
                                    if (groupEndJ > st.AmbiguousDupFrameIdx) st.AmbiguousDupFrameIdx = groupEndJ;
                                }
                                else
                                {
                                    st.Blocked = true;
                                }
                            }
                            continue;
                        }

                        if (nonCapCount > 1)
                        {
                            // R6-F3 + R7-F3: Preserve independently reported same-group reunion cap-only updates in
                            // receipt order even when duplicate heals mark pre-hit HP ambiguous.
                            RecordStagedReunionCaps(st, recList);
                            effectiveMeeting.HealedParticipants.Add(hpPid);
                            effectiveMeeting.DuplicateTaintedPartners.Add(hpPid);
                            effectiveMeeting.RefreshPartnerConfirmation();
                            st.Blocked = true;
                            st.BestMatch = null;
                            st.MarkAmbiguousHp = true;
                            if (groupEndJ > st.AmbiguousDupFrameIdx) st.AmbiguousDupFrameIdx = groupEndJ;
                            continue;
                        }

                        for (int ri = 0; ri < recList.Count; ri++)
                        {
                            var (itemFrameIdx, itemEffIdx, itemHpRaw) = recList[ri];
                            bool alreadyPreApplied =
                                preAppliedHpEffectsByFrame.TryGetValue(itemFrameIdx, out var existingSet) &&
                                existingSet.Contains(itemEffIdx);
                            if (alreadyPreApplied)
                            {
                                st.Blocked = true;
                                st.BestMatch = null;
                                break;
                            }
                            if (neutralRecIndices != null && neutralRecIndices.Contains(ri))
                            {
                                // R6-F6 + R9-F7: Skip same-UID zero-delta neutral receipts cleanly without poisoning reunion HP;
                                // if neutrality depended on a pending cap prefix, consume that prefix now so subsequent entries
                                // step from the confirmed cap.
                                if (st.StagedHp > 0 && !IsNeutralNoOpHpEffect(st.StagedHp, st.StagedMaxHp, itemHpRaw) && st.PendingCapSteps.Count > 0)
                                {
                                    int prefHp = st.StagedHp, prefMax = st.StagedMaxHp;
                                    for (int pi = 0; pi < st.PendingCapSteps.Count; pi++)
                                    {
                                        int capVal = st.PendingCapSteps[pi].CapMaxHp;
                                        prefMax = capVal;
                                        if (prefHp > 0) prefHp = Math.Min(prefHp, capVal);
                                        if (prefHp > 0 && IsNeutralNoOpHpEffect(prefHp, prefMax, itemHpRaw))
                                        {
                                            for (int pk = 0; pk <= pi; pk++)
                                                st.StagedSkipHpEffects.Add((st.PendingCapSteps[pk].FrameIdx, st.PendingCapSteps[pk].EffIdx));
                                            st.PendingCapSteps.RemoveRange(0, pi + 1);
                                            st.StagedHp = prefHp;
                                            st.StagedMaxHp = prefMax;
                                            int neuExpMax = 0;
                                            try { neuExpMax = (int)((dynamic)itemHpRaw).MaxHp; } catch { }
                                            if (neuExpMax > 0) st.StagedReunionMaxHp = neuExpMax;
                                            trackedHpByPlayer[hpPid] = st.StagedHp;
                                            trackedMaxHpByPlayer[hpPid] = st.StagedMaxHp;
                                            break;
                                        }
                                    }
                                }
                                st.StagedSkipHpEffects.Add((itemFrameIdx, itemEffIdx));
                                if (st.BestMatch != null)
                                {
                                    st.BestMatch = new StagedCommitSnapshot(
                                        st.StagedHp,
                                        st.StagedMaxHp,
                                        false,
                                        new List<(int, int)>(st.StagedSkipHpEffects));
                                }
                                continue;
                            }
                            if (TryExtractCapOnlyMaxHp(itemHpRaw, out int inReCapMax))
                            {
                                if (st.PendingNeutralNoOpSkips.Count > 0)
                                {
                                    st.StagedSkipHpEffects.AddRange(st.PendingNeutralNoOpSkips);
                                    st.PendingNeutralNoOpSkips.Clear();
                                }
                                st.PendingCapSteps.Clear();
                                st.StagedReunionMaxHp = inReCapMax;
                                st.StagedMaxHp = inReCapMax;
                                st.StagedHp = Math.Min(st.StagedHp, inReCapMax);
                                trackedHpByPlayer[hpPid] = st.StagedHp;
                                trackedMaxHpByPlayer[hpPid] = st.StagedMaxHp;
                                st.StagedSkipHpEffects.Add((itemFrameIdx, itemEffIdx));
                                if (st.HasAnyHealStep || st.ParticipatedMeetings.Count > 0)
                                {
                                    st.BestMatch = new StagedCommitSnapshot(
                                        st.StagedHp,
                                        st.StagedMaxHp,
                                        false,
                                        new List<(int, int)>(st.StagedSkipHpEffects));
                                }
                                continue;
                            }

                            int nextHp, nextMaxHp;
                            bool matchedHeal = TryMatchCranePreDamage1047Heal(st.StagedHp, st.StagedMaxHp, st.Cand.CraneMaxHp, itemHpRaw, out nextHp, out nextMaxHp);
                            if (!matchedHeal && st.PendingCapSteps.Count > 0)
                            {
                                int prefHp = st.StagedHp, prefMax = st.StagedMaxHp;
                                for (int pi = 0; pi < st.PendingCapSteps.Count; pi++)
                                {
                                    int capVal = st.PendingCapSteps[pi].CapMaxHp;
                                    prefMax = capVal;
                                    if (prefHp > 0) prefHp = Math.Min(prefHp, capVal);
                                    if (TryMatchCranePreDamage1047Heal(prefHp, prefMax, st.Cand.CraneMaxHp, itemHpRaw, out nextHp, out nextMaxHp))
                                    {
                                        for (int pk = 0; pk <= pi; pk++)
                                            st.StagedSkipHpEffects.Add((st.PendingCapSteps[pk].FrameIdx, st.PendingCapSteps[pk].EffIdx));
                                        st.PendingCapSteps.RemoveRange(0, pi + 1);
                                        matchedHeal = true;
                                        break;
                                    }
                                }
                            }
                            if (!matchedHeal)
                            {
                                st.Blocked = true;
                                st.BestMatch = null;
                                if (st.HasAnyHealStep)
                                {
                                    st.MarkAmbiguousHp = true;
                                    if (groupEndJ > st.AmbiguousDupFrameIdx) st.AmbiguousDupFrameIdx = groupEndJ;
                                }
                                break;
                            }

                            if (st.PendingNeutralNoOpSkips.Count > 0)
                            {
                                st.StagedSkipHpEffects.AddRange(st.PendingNeutralNoOpSkips);
                                st.PendingNeutralNoOpSkips.Clear();
                            }
                            st.StagedHp = nextHp;
                            st.StagedMaxHp = nextMaxHp;
                            int itemExplicitMax = 0;
                            try { itemExplicitMax = (int)((dynamic)itemHpRaw).MaxHp; } catch { }
                            if (itemExplicitMax > 0) st.StagedReunionMaxHp = itemExplicitMax;
                            trackedHpByPlayer[hpPid] = st.StagedHp;
                            trackedMaxHpByPlayer[hpPid] = st.StagedMaxHp;
                            st.HasAnyHealStep = true;
                            if (!st.ParticipatedMeetings.Contains(effectiveMeeting))
                                st.ParticipatedMeetings.Add(effectiveMeeting);
                            effectiveMeeting.HealedParticipants.Add(hpPid);
                            st.StagedSkipHpEffects.Add((itemFrameIdx, itemEffIdx));
                            // R4-F1: Always commit confirmed causal reunion heals so contradictory outer receipts
                            // (e.g. 8->6 or 10->8 after confirmed 8->10->11) trigger Gate 4 preHp contradiction!
                            st.BestMatch = new StagedCommitSnapshot(
                                st.StagedHp,
                                st.StagedMaxHp,
                                false,
                                new List<(int, int)>(st.StagedSkipHpEffects));
                        }
                    }
                }

                // R9-F1 + R8-F4: Promote evidenced pending cap prefixes ONLY after scanning the lookahead burst
                // (symmetrically to non-staged death recheck) so an earlier pending cap can never override an
                // explicitly capped reunion heal before that heal is checked.
                foreach (var kvSt in stagedByVictim)
                {
                    long vPid = kvSt.Key;
                    var vSt = kvSt.Value;
                    if (vSt.MarkAmbiguousHp || vSt.PendingCapSteps.Count == 0) continue;
                    bool eligibleCapPromo =
                        (vSt.HasAnyHealStep && vSt.BestMatch != null) ||
                        (!vSt.Blocked && vSt.ParticipatedMeetings.Count > 0);
                    if (!eligibleCapPromo) continue;
                    int promotedEnd = 0;
                    int curHp = vSt.StagedHp;
                    int curMax = vSt.StagedMaxHp;
                    for (int pi = 0; pi < vSt.PendingCapSteps.Count; pi++)
                    {
                        int candHp = curHp;
                        int candMax = curMax;
                        for (int pk = promotedEnd; pk <= pi; pk++)
                        {
                            int capVal = vSt.PendingCapSteps[pk].CapMaxHp;
                            candMax = capVal;
                            if (candHp > 0) candHp = Math.Min(candHp, capVal);
                        }
                        bool capEvidenced =
                            (vSt.Cand.CraneMaxHp > 0 && candMax == vSt.Cand.CraneMaxHp && candMax != curMax) ||
                            (candHp < curHp && vSt.Cand.CraneOriHp > 0 && candHp == vSt.Cand.CraneOriHp);
                        bool maxOkCap = vSt.Cand.CraneMaxHp <= 0 || candMax <= 0 || candMax == vSt.Cand.CraneMaxHp;
                        if (capEvidenced && maxOkCap)
                        {
                            curHp = candHp;
                            curMax = candMax;
                            promotedEnd = pi + 1;
                        }
                    }
                    if (promotedEnd > 0)
                    {
                        if (vSt.PendingNeutralNoOpSkips.Count > 0)
                        {
                            vSt.StagedSkipHpEffects.AddRange(vSt.PendingNeutralNoOpSkips);
                            vSt.PendingNeutralNoOpSkips.Clear();
                        }
                        for (int pi = 0; pi < promotedEnd; pi++)
                            vSt.StagedSkipHpEffects.Add((vSt.PendingCapSteps[pi].FrameIdx, vSt.PendingCapSteps[pi].EffIdx));
                        vSt.PendingCapSteps.RemoveRange(0, promotedEnd);
                        vSt.StagedHp = curHp;
                        vSt.StagedMaxHp = curMax;
                        trackedHpByPlayer[vPid] = curHp;
                        trackedMaxHpByPlayer[vPid] = curMax;
                        vSt.BestMatch = new StagedCommitSnapshot(
                            vSt.StagedHp,
                            vSt.StagedMaxHp,
                            false,
                            new List<(int, int)>(vSt.StagedSkipHpEffects));
                    }
                }

                // R3-F4 + R4-F2 + R5-F3 + R5-F4: Re-verify EVERY provisionally crossed 1115(diePid) (whether OriHp
                // was omitted or explicit!) against the actual post-reunion pre-hit HP using exact lethal boundary
                // math, and persist disproved deaths on splitCastState so later split outer Crane packets match.
                if (pass == 0 && crossed1115Frames.Count > 0 && provisionalDeathChecks.Count > 0)
                {
                    int earliestInvalid1115 = scanEndExclusive;
                    for (int ci = 0; ci < crossed1115Frames.Count; ci++)
                    {
                        var (diePid, dieFrameIdx) = crossed1115Frames[ci];
                        if (!provisionalDeathChecks.TryGetValue(diePid, out var pchk)) continue;
                        int verPreHp;
                        int verPreMax;
                        bool dieAmbiguous;
                        if (stagedByVictim.TryGetValue(diePid, out var stDie))
                        {
                            dieAmbiguous = stDie.MarkAmbiguousHp;
                            verPreHp = stDie.BestMatch != null ? stDie.BestMatch.FinalHp : stDie.StagedHp;
                            verPreMax = stDie.BestMatch != null && stDie.BestMatch.FinalMaxHp > 0
                                ? stDie.BestMatch.FinalMaxHp
                                : (stDie.StagedMaxHp > 0 ? stDie.StagedMaxHp : pchk.PreMax);
                        }
                        else
                        {
                            dieAmbiguous = nonStagedAmbiguousHp.Contains(diePid) ||
                                           (extraDuplicateHealVictims != null && extraDuplicateHealVictims.ContainsKey(diePid));
                            verPreHp = trackedHpByPlayer.TryGetValue(diePid, out int dth) ? dth : (players.TryGetValue(diePid, out var du) ? du.Hp : 0);
                            verPreMax = trackedMaxHpByPlayer.TryGetValue(diePid, out int dtm) && dtm > 0 ? dtm : pchk.PreMax;
                            // R6-F4 + R7-F4 + R8-F4: Promote deferred non-staged cap-only prefixes step-by-step ONLY when
                            // the player participated in a pre-damage reunion and the prefix is evidenced by pchk.HpRaw
                            // (matching staged TryPromotePendingCapsIfEvidenced symmetrically across split outer packets!).
                            if (!dieAmbiguous &&
                                nonStagedReunionParticipants.Contains(diePid) &&
                                nonStagedPendingCapSteps.TryGetValue(diePid, out var dieCaps) && dieCaps.Count > 0)
                            {
                                int pchkOri = 0, pchkMax = 0;
                                try { pchkOri = (int)((dynamic)pchk.HpRaw).OriHp; } catch { }
                                try { pchkMax = (int)((dynamic)pchk.HpRaw).MaxHp; } catch { }
                                int prefixStart = 0;
                                for (int pi = 0; pi < dieCaps.Count; pi++)
                                {
                                    int candHp = verPreHp;
                                    int candMax = verPreMax;
                                    for (int pk = prefixStart; pk <= pi; pk++)
                                    {
                                        int capVal = dieCaps[pk].CapMaxHp;
                                        candMax = capVal;
                                        if (candHp > 0) candHp = Math.Min(candHp, capVal);
                                    }
                                    bool capEvidenced =
                                        (pchkMax > 0 && candMax == pchkMax && candMax != verPreMax) ||
                                        (candHp < verPreHp && pchkOri > 0 && candHp == pchkOri);
                                    bool maxOkCap = pchkMax <= 0 || candMax <= 0 || candMax == pchkMax;
                                    if (capEvidenced && maxOkCap)
                                    {
                                        verPreHp = candHp;
                                        verPreMax = candMax;
                                        prefixStart = pi + 1;
                                    }
                                }
                            }
                        }
                        if (dieAmbiguous || !IsCraneHpReceiptLethalForPreHp(verPreHp, verPreMax, pchk.HpRaw))
                        {
                            invalidProvisionalDeathVictims ??= new HashSet<long>();
                            invalidProvisionalDeathVictims.Add(diePid);
                            state.DisprovedCraneDeaths.Add(diePid);
                            if (dieFrameIdx < earliestInvalid1115) earliestInvalid1115 = dieFrameIdx;
                        }
                    }
                    if (earliestInvalid1115 < scanEndExclusive)
                    {
                        scanEndExclusive = earliestInvalid1115;
                        continue;
                    }
                }
                break;
            }

            foreach (var kv in stagedByVictim)
            {
                long hpPid = kv.Key;
                var st = kv.Value;
                if (st.MarkAmbiguousHp)
                {
                    // R6-F3 + R7-F3: Apply any independently reported same-reunion cap-only update for Crane's outer
                    // damage audit, without skipping the cap-only receipt during later replay so earlier duplicate
                    // heals (reporting an older MaxHp) cannot overwrite the reunion's final cap!
                    if (st.StagedReunionMaxHp > 0)
                    {
                        st.Cand.Player.MaxHp = st.StagedReunionMaxHp;
                    }
                    st.Cand.Player.HasAmbiguousHp = true;
                    if (st.AmbiguousDupFrameIdx > st.Cand.Player.AmbiguousHpMinClearAfterFrameIdx)
                        st.Cand.Player.AmbiguousHpMinClearAfterFrameIdx = st.AmbiguousDupFrameIdx;
                    craneForceUnresolvedVictims ??= new HashSet<long>();
                    craneForceUnresolvedVictims.Add(hpPid);
                }
                else if (st.BestMatch != null)
                {
                    if (st.BestMatch.FinalMaxHp > 0) st.Cand.Player.MaxHp = st.BestMatch.FinalMaxHp;
                    st.Cand.Player.Hp = st.BestMatch.FinalHp;
                    for (int si = 0; si < st.BestMatch.SkipHpEffects.Count; si++)
                    {
                        var (sf, se) = st.BestMatch.SkipHpEffects[si];
                        if (!preAppliedHpEffectsByFrame.TryGetValue(sf, out var idxSet))
                        {
                            idxSet = new HashSet<int>();
                            preAppliedHpEffectsByFrame[sf] = idxSet;
                        }
                        idxSet.Add(se);
                    }
                    bool hasUncorroborated = st.BestMatch.HasUncorroboratedPartner;
                    if (!hasUncorroborated)
                    {
                        for (int pi = 0; pi < st.ParticipatedMeetings.Count; pi++)
                        {
                            var pm = st.ParticipatedMeetings[pi];
                            if (!pm.HasConfirmedPartner ||
                                (pm.ConfirmedMarkedParticipants != null && !pm.ConfirmedMarkedParticipants.Contains(hpPid)))
                            {
                                hasUncorroborated = true;
                                break;
                            }
                        }
                    }
                    if (hasUncorroborated)
                    {
                        craneForceUnresolvedVictims ??= new HashSet<long>();
                        craneForceUnresolvedVictims.Add(hpPid);
                    }
                }
            }
            if (extraDuplicateHealVictims != null)
            {
                foreach (var kvDup in extraDuplicateHealVictims)
                {
                    long dpPid = kvDup.Key;
                    int dupFrameIdx = kvDup.Value;
                    if (players.TryGetValue(dpPid, out var dpUnit) && dpUnit != null)
                    {
                        dpUnit.HasAmbiguousHp = true;
                        if (dupFrameIdx > dpUnit.AmbiguousHpMinClearAfterFrameIdx)
                            dpUnit.AmbiguousHpMinClearAfterFrameIdx = dupFrameIdx;
                    }
                    if (currentFrameHpSeqByPlayer != null && currentFrameHpSeqByPlayer.ContainsKey(dpPid))
                    {
                        craneForceUnresolvedVictims ??= new HashSet<long>();
                        craneForceUnresolvedVictims.Add(dpPid);
                    }
                }
            }

            if (invalidProvisionalDeathVictims != null)
            {
                foreach (long invPid in invalidProvisionalDeathVictims)
                {
                    if (currentFrameHpSeqByPlayer != null && currentFrameHpSeqByPlayer.ContainsKey(invPid))
                    {
                        craneForceUnresolvedVictims ??= new HashSet<long>();
                        craneForceUnresolvedVictims.Add(invPid);
                    }
                }
            }
            if (state.DisprovedCraneDeaths.Count > 0 && currentFrameHpSeqByPlayer != null)
            {
                foreach (long invPid in state.DisprovedCraneDeaths)
                {
                    if (currentFrameHpSeqByPlayer.ContainsKey(invPid))
                    {
                        craneForceUnresolvedVictims ??= new HashSet<long>();
                        craneForceUnresolvedVictims.Add(invPid);
                    }
                }
            }

            if (matchedMeetings.Count == 0)
                return null;

            Dictionary<long, LiveBuffMap> preDamageBuffOverrides = null;
            if (currentFrameHpSeqByPlayer != null)
            {
                foreach (var kv in currentFrameHpSeqByPlayer)
                {
                    long pid = kv.Key;
                    int hpSeqIdx = kv.Value;
                    int lastReunionFrame = -1;
                    bool hasUncorroboratedMeeting = false;
                    for (int mi = 0; mi < matchedMeetings.Count; mi++)
                    {
                        var mr = matchedMeetings[mi];
                        if (mr.PlaceSeqIdx <= hpSeqIdx &&
                            (mr.LivingOccupants.Contains(pid) || mr.BuffTouchedPlayers.Contains(pid)))
                        {
                            if (mr.ReunionFrameIdx > lastReunionFrame) lastReunionFrame = mr.ReunionFrameIdx;
                            if (!mr.HasConfirmedPartner && mr.EligibleHealParticipants != null && mr.EligibleHealParticipants.Contains(pid))
                                hasUncorroboratedMeeting = true;
                        }
                    }
                    if (lastReunionFrame >= 0)
                    {
                        var damageTimeMap = BuildCausalBuffMap(state, interveningBuffOpsByPlayer, matchedMeetings, pid, hpSeqIdx, lastReunionFrame);
                        if (damageTimeMap != null)
                        {
                            preDamageBuffOverrides ??= new Dictionary<long, LiveBuffMap>(2);
                            preDamageBuffOverrides[pid] = damageTimeMap;
                        }
                        if (hasUncorroboratedMeeting)
                        {
                            craneForceUnresolvedVictims ??= new HashSet<long>();
                            craneForceUnresolvedVictims.Add(pid);
                        }
                    }
                }
            }

            foreach (var kv in state.OuterBuffOpsByPlayer)
            {
                long pid = kv.Key;
                var outOps = kv.Value;
                for (int k = 0; k < outOps.Count; k++)
                {
                    var opRec = outOps[k];
                    int deferAfterFrame = -1;
                    for (int mi = 0; mi < matchedMeetings.Count; mi++)
                    {
                        var mr = matchedMeetings[mi];
                        if (mr.PlaceSeqIdx < opRec.SeqIdx &&
                            (mr.LivingOccupants.Contains(pid) || mr.BuffTouchedPlayers.Contains(pid)) &&
                            mr.ReunionFrameIdx > deferAfterFrame)
                        {
                            deferAfterFrame = mr.ReunionFrameIdx;
                        }
                    }
                    if (deferAfterFrame >= 0)
                    {
                        if (opRec.FrameIdx == frameIdx)
                        {
                            skipOuterBuffEffIndices ??= new HashSet<int>();
                            skipOuterBuffEffIndices.Add(opRec.LocalEffIdx);
                        }
                        if (state.DeferredOuterBuffKeys.Add((opRec.FrameIdx, opRec.LocalEffIdx)))
                        {
                            if (!deferredOuterBuffOpsAfterFrame.TryGetValue(deferAfterFrame, out var defList))
                            {
                                defList = new List<CraneBuffOpRecord>(2);
                                deferredOuterBuffOpsAfterFrame[deferAfterFrame] = defList;
                            }
                            defList.Add(opRec);
                        }
                    }
                }
            }

            return preDamageBuffOverrides;
        }
    }
}
