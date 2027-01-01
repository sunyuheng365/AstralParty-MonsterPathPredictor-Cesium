using System;
using System.Buffers.Binary;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.ReplayCertifier
{
    internal enum StreamLifecycleState
    {
        Unstarted = 0,
        Running = 1,
        Finished = 2
    }

    internal static partial class ReplayEvaluator
    {
        private sealed class PendingMoveEffectBundle
        {
            public int Incarnation;
            public int LastIncarnationAtReceipt;
            public int TurnSeq;
            public Dictionary<int, List<dynamic>> ByTile = new();
            public List<int> OrderedTileIds = new();

            public void AddTileEffects(int tileId, List<dynamic> attrs)
            {
                if (!ByTile.TryGetValue(tileId, out var list))
                {
                    ByTile[tileId] = list = new List<dynamic>();
                    OrderedTileIds.Add(tileId);
                }
                list.AddRange(attrs);
            }

            public bool RemoveTile(int tileId)
            {
                if (!ByTile.Remove(tileId)) return false;
                OrderedTileIds.Remove(tileId);
                return true;
            }
        }

        private sealed class TurnMonsterHintHistory
        {
            public bool PreTurnExisted;
            public bool PreTurnHasAtk;
            public bool PreTurnAzusaDisabled;
            // R2-H6: Ordered chronological stack of prior live ATKs during this turn so direct rewind
            // (e.g. 1 -> 4 -> 7 -> 1) truncates the abandoned suffix [4] while chained rewind (7 -> 4 -> 1) works!
            public List<int> AtkHistory;
        }

        internal sealed class UnitSim
        {
            public long Id;
            public int Slot;
            public int HeroId;
            public bool IsMonster;
            public int MonsterType; // 1=Thief, 2=Boss, 10=PveBoss, 11=PveMonster, 12=PveElite, 30=PveAlly
            public int MonsterIndex;
            public int UniqueNum;
            public long SpawnPayloadHash;
            public int SpawnNodeId = -1;
            public int SpawnBackNodeId = -1;
            public int SpawnHp;
            public int SpawnMaxHp;
            public int[] SpawnFrontNodeIds = Array.Empty<int>();
            public int SpawnActiveSkillCdRemaining;
            public MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind SpawnSkillCdPayloadKind;
            public int NodeId;
            public int BornNodeId = -1;
            public int BackNodeId;
            public int[] FrontNodeIds = Array.Empty<int>();
            public int Hp;
            public int MaxHp;
            public bool HasAmbiguousHp;
            public int AmbiguousHpMinClearAfterFrameIdx = -1;
            public int LiveAttack = -1;
            public bool HasLiveAttack;
            public int HandCardCount = -1;
            public bool HasHandCardCount;
            public int ModityNum;
            public bool AzusaNextTurnDisabled;
            public int RemainingRollSteps = -1;
            public int ExtraAddMove;
            public int Gold;
            public int CrimeNum;
            public int CrimeBuffProgress;
            public int MarkNum;
            public bool NotSelect;
            public bool IsConfirmedAbsent;
            public long AbsorbedByCasterId;
            public bool IsPermanentlyAbsent => IsConfirmedAbsent && AbsorbedByCasterId == 0;
            public int LayoutGeneration;
            public int Incarnation;
            public List<(int From, int To)> PendingDisplacementHops = new();
            public SkillMoveKind PendingSkillMoveKind = SkillMoveKind.None;
            public int PendingSkillMoveLandId = -1;
            public int PendingSkillMovePushDirId = -1;
            public int PendingSkillMovePushFromId = -1;
            public int PreTeleportBackNodeId = -1;
            public int PreTeleportLandingNodeId = -1;
            public int TauntSkillId;
            public long BossTargetId;
            public BossTargetLockState BossLock;
            public bool IsLaunchFight;
            public bool ConfirmedActionEnd;
            public bool WardenRevealed;
            public HashSet<int> BuffIds = new();
            public LiveBuffMap BuffMap = new();

            public bool SameIncarnation(int heroId, int uniqueNum, int monsterIndex = 0) =>
                HeroId == heroId &&
                (UniqueNum <= 0 || uniqueNum <= 0 || UniqueNum == uniqueNum) &&
                (MonsterIndex <= 0 || monsterIndex <= 0 || MonsterIndex == monsterIndex);

            public void SyncBuffSummary()
            {
                var summary = BuffMap.BuildSummary();
                TauntSkillId = summary.HasTaunt ? summary.TauntSourceSkillId : 0;
                CrimeBuffProgress = summary.CrimeBuffProgress;
                if (summary.HasWardenReveal) WardenRevealed = true;
                BuffIds.Clear();
                if (summary.HasTaunt) BuffIds.Add(10011);
                if (summary.HasProblemStudent) BuffIds.Add(2101001);
                if (summary.HasMandarinDuck) BuffIds.Add(10470101);
                if (summary.IsTrueCulprit) BuffIds.Add(10671302);
                if (summary.HasUnchallengeableStealth) BuffIds.Add(1270202);
                if (BuffMap.ContainsBuff(10681202)) BuffIds.Add(10681202);
                if (BuffMap.ContainsBuff(10671303)) BuffIds.Add(10671303);
            }
        }

        public static CertificationSummary EvaluateBytes(string replayId, byte[] bytes, IProtocolDecoder decoder, BoardCatalog catalog)
        {
            var summary = new CertificationSummary
            {
                ReplaysAttempted = 1,
                RequestedReplayId = replayId,
                ContentSha256 = (bytes != null && bytes.Length > 0) ? Convert.ToHexString(SHA256.HashData(bytes)) : null
            };
            var (frames, isTruncated) = ReadFrameSlices(bytes);
            if (frames.Count == 0 || isTruncated)
            {
                summary.TruncatedOrCorrupt = 1;
                return summary;
            }
            summary.CanonicalStreamSha256 = ComputeCanonicalStateStreamSha256(bytes, frames);

            // Opt #2: Precompute next non-1040 state frame index in one O(N) reverse pass so consecutive
            // relocation 1040 frames before a 1086 layout change look ahead in O(1) instead of O(k^2).
            var nextNon1040StateFrame = new int[frames.Count];
            int nextNon1040Idx = -1;
            for (int i = frames.Count - 1; i >= 0; i--)
            {
                nextNon1040StateFrame[i] = nextNon1040Idx;
                int c = frames[i].CmdId;
                if (c != 1040 && IsStateFrame(c)) nextNon1040Idx = i;
            }
            int lastLookahead1086Frame = -1;

            BoardGraph board = null;
            MapStats mapStat = null;
            int mapId = 0;
            int mapIndex = 0;
            int curLayoutGen = 1;
            int snapshotGen = 0;
            int nextIncarnation = 1;
            long eventOrderSeq = 0;
            long roomId = 0;
            long roomStartTime = 0;
            int curRound = 0;
            int turnSeq = 0;
            int turnStartLandId = -1;
            bool startedOnFork = false, stepped = false, foughtOnTile = false, launchedFightTurn = false;
            bool thiefStoleOnTile = false, thiefStoleTurn = false;
            bool curTurnForceDir = false, playerSteppedThisTurn = false;
            bool curTurnActorValid = false, actorAwaitingFirstDice = false;
            int foughtTile = -1, foughtLayoutIdx = -1;
            int thiefStoleTile = -1, thiefStoleLayoutIdx = -1;

            var players = new Dictionary<long, UnitSim>();
            var monsters = new Dictionary<long, UnitSim>();
            var registeredRoomIds = new HashSet<long>();
            var seenMonsters = new HashSet<long>();
            var spawnedAtTile = new Dictionary<long, int>();
            var pendingMoveEffects = new Dictionary<long, PendingMoveEffectBundle>();
            var preAppliedHpEffectsByFrame = new Dictionary<int, HashSet<int>>();
            var deferredOuterBuffOpsAfterFrame = new Dictionary<int, List<CraneBuffOpRecord>>();
            PendingCraneSplitCastState pendingCraneSplitCast = null;
            var battleRegistry = new CombatBattleRegistry();
            var auditor = new ReplayMechanicAuditor(replayId, summary);
            Dictionary<int, int> curLandTypes = null;
            Dictionary<int, int> BuildMutableLandTypes(int targetMapId, int targetMapIndex, dynamic snapRoom = null)
            {
                var dict = new Dictionary<int, int>();
                if (catalog.TryGetLandTypes(targetMapId, targetMapIndex, out var baseLt) && baseLt != null)
                {
                    foreach (var kv in baseLt) dict[kv.Key] = kv.Value;
                }
                if (snapRoom != null)
                {
                    try
                    {
                        if (snapRoom.LandTypeOverride != null)
                        {
                            foreach (dynamic kv in (IEnumerable)snapRoom.LandTypeOverride)
                            {
                                int nid = Convert.ToInt32(kv.Key);
                                int ltv = Convert.ToInt32(kv.Value);
                                if (nid >= 0) dict[nid] = ltv;
                            }
                        }
                    }
                    catch { }
                }
                return dict;
            }
            long curTurnActor = 0;
            bool curTurnOpenedBy1026 = false;
            bool curTurnReceivedDice = false;
            int curTurnInitialMovePoint = -1;
            bool curTurnMoveEnded = false;
            int lastSnapshotRound = 0;
            var hintMutatedMonsterIdsDuringCurTurn = new Dictionary<long, TurnMonsterHintHistory>();
            var actedActorsThisRound = new HashSet<long>();
            var snapshotActorsSeenThisRound = new HashSet<long>();
            var checkpointHintsByKey = new Dictionary<(int Round, long ActorId), Dictionary<long, (int HeroId, int Incarnation, int LiveAttack, bool HasLiveAttack, bool AzusaDisabled)>>();
            bool unknownLayout = false;
            bool parseError = false;
            bool decodeFailed = false;
            var lifecycle = StreamLifecycleState.Unstarted;

            int GetActorTile(long actorId)
            {
                if (actorId == 0) return -1;
                if (monsters.TryGetValue(actorId, out var m))
                    return ReplayBoundaryRules.IsUnitOnCurrentLayout(m.LayoutGeneration, curLayoutGen) ? m.NodeId : -1;
                if (players.TryGetValue(actorId, out var p))
                    return ReplayBoundaryRules.IsUnitOnCurrentLayout(p.LayoutGeneration, curLayoutGen) ? p.NodeId : -1;
                return -1;
            }

            void ClearTileScopedTurnFlags()
            {
                foughtOnTile = false;
                foughtTile = -1;
                foughtLayoutIdx = -1;
                thiefStoleOnTile = false;
                thiefStoleTile = -1;
                thiefStoleLayoutIdx = -1;
            }

            static Dictionary<long, (int LiveAttack, bool HasLiveAttack, bool AzusaDisabled)> SnapshotMonsterRuntimeHints(Dictionary<long, UnitSim> map)
            {
                var snap = new Dictionary<long, (int, bool, bool)>(map.Count);
                foreach (var kv in map)
                {
                    var u = kv.Value;
                    snap[kv.Key] = (u.LiveAttack, u.HasLiveAttack, u.AzusaNextTurnDisabled);
                }
                return snap;
            }

            void ClearAllPlayerRemainingRollSteps(long keepPlayerId = 0)
            {
                foreach (var pl in players.Values)
                {
                    if (keepPlayerId > 0 && pl.Id == keepPlayerId) continue;
                    pl.RemainingRollSteps = -1;
                }
            }

            void ExpirePendingAlanaShieldAttentionAllUnits()
            {
                foreach (var pl in players.Values) pl.BuffMap.ExpirePendingAlanaShieldAttention();
                foreach (var mo in monsters.Values) mo.BuffMap.ExpirePendingAlanaShieldAttention();
            }

            void ClearAzusaDisableIfTurnEnded()
            {
                // Empirical server ground truth (verified 89/89 across 1,800 replays, 0 exceptions):
                // Passive 10261101 fires a 1040 BUFF Update at the end of EVERY Azusa turn that unconditionally
                // clears the disable latch, including >20 counterattack hits taken during Azusa's own turn
                // (1788713327156144 R5->R6, 1790173029549006 R11->R12, 1795087707901953 R7->R8: 3/3 cast).
                // Any >20 hit on another actor's turn (same-round 82/82 + cross-round 4/4) persists until Azusa's
                // next turn ends (86/86 disabled).
                if (curTurnActorValid && curTurnActor != 0 &&
                    monsters.TryGetValue(curTurnActor, out var prevAz) &&
                    prevAz.HeroId == MonsterDiceModel.HeroIdDreamAzusa_1026)
                {
                    prevAz.AzusaNextTurnDisabled = false;
                }
            }

            void SyncTileScopedTurnFlags()
            {
                int actorTile = GetActorTile(curTurnActor);
                if (foughtOnTile && (actorTile < 0 || actorTile != foughtTile || mapIndex != foughtLayoutIdx))
                {
                    foughtOnTile = false;
                    foughtTile = -1;
                    foughtLayoutIdx = -1;
                }
                if (thiefStoleOnTile && (actorTile < 0 || actorTile != thiefStoleTile || mapIndex != thiefStoleLayoutIdx))
                {
                    thiefStoleOnTile = false;
                    thiefStoleTile = -1;
                    thiefStoleLayoutIdx = -1;
                }
            }

            int currentFrameIndex = -1;
            void ValidateUnitPlacement(UnitSim u, string site)
            {
                if (u == null || u.NodeId < 0 || board == null) return;
                // Dead monsters (Hp <= 0) can linger in 1113 room.Monsters with old-layout tile IDs after a mid-match layout switch.
                if (u.IsMonster && u.Hp <= 0) return;
                if (!board.Contains(u.NodeId))
                {
                    summary.RecordIllegalMoveEdge($"{replayId} map={mapId}[{mapIndex}] R{curRound} F{currentFrameIndex} {site} unit={u.Id}(m={u.IsMonster},h={u.HeroId},hp={u.Hp}) node={u.NodeId}");
                }
            }

            bool TrySwitchMapLayout(int targetMapId, int newIdx)
            {
                if (targetMapId != 0 && mapId != 0 && targetMapId != mapId)
                {
                    decodeFailed = true;
                    return false;
                }
                if (board != null && newIdx == mapIndex) return true;
                if (!catalog.TryGetGraph(mapId, newIdx, out var nb))
                {
                    unknownLayout = true;
                    return false;
                }
                mapIndex = newIdx;
                board = nb;
                curLandTypes = BuildMutableLandTypes(mapId, mapIndex);
                curLayoutGen++;
                auditor.OnLayoutChanged();
                turnStartLandId = -1;
                startedOnFork = false;
                pendingMoveEffects.Clear();
                pendingCraneSplitCast = null;
                spawnedAtTile.Clear();
                ClearTileScopedTurnFlags();
                foreach (var pUnit in players.Values)
                {
                    pUnit.PendingDisplacementHops.Clear();
                    pUnit.PreTeleportBackNodeId = -1;
                    pUnit.PreTeleportLandingNodeId = -1;
                }
                foreach (var mUnit in monsters.Values)
                {
                    mUnit.PendingDisplacementHops.Clear();
                    mUnit.PendingSkillMoveKind = SkillMoveKind.None;
                    mUnit.PendingSkillMoveLandId = -1;
                    mUnit.PendingSkillMovePushDirId = -1;
                    mUnit.PendingSkillMovePushFromId = -1;
                }
                return true;
            }

            void SyncRoom(dynamic room, bool preservePendingEffects = false, bool preserveDisplacementHops = false, bool isInitial1003 = false, bool preserveLiveRuntimeHints = true, HashSet<long> excludedLiveHintMonsterIds = null)
            {
                int snapMapId = (int)room.MapId;
                if (mapId != 0 && snapMapId != 0 && snapMapId != mapId)
                {
                    decodeFailed = true;
                    return;
                }
                int newIdx = (int)room.MapIndex;
                bool layoutChanged = (board == null || newIdx != mapIndex);
                if (layoutChanged)
                {
                    if (catalog.TryGetGraph(mapId, newIdx, out var nb))
                    {
                        bool hadBoard = board != null;
                        mapIndex = newIdx;
                        board = nb;
                        curLandTypes = BuildMutableLandTypes(mapId, mapIndex, room);
                        if (hadBoard) curLayoutGen++;
                    }
                    else { unknownLayout = true; return; }
                    // Invalidate old-layout turnStartLandId/startedOnFork/spawnedAtTile immediately on layout switch
                    // so a same-numbered tile on the new layout is never excluded as the old turn start.
                    turnStartLandId = -1;
                    startedOnFork = false;
                    spawnedAtTile.Clear();
                }
                else
                {
                    curLandTypes = BuildMutableLandTypes(mapId, mapIndex, room);
                }
                snapshotGen++;
                bool preserveSameLayoutEffects = preservePendingEffects && !layoutChanged;
                bool preserveSameLayoutHops = preserveDisplacementHops && !layoutChanged;
                if (!preserveSameLayoutEffects) pendingMoveEffects.Clear();
                var prevPlayerMeta = new Dictionary<long, (int HeroId, int UniqueNum, int Incarnation, List<(int From, int To)> Hops, int PreBack, int PreLanding, int RemainingRollSteps, int LastNodeId)>();
                var prevValidatedBornByPlayer = new Dictionary<long, int>();
                var prevMonsterMeta = new Dictionary<long, (int HeroId, int Incarnation, bool WardenRevealed, BossTargetLockState BossLock, List<(int From, int To)> Hops, SkillMoveKind Kind, int Land, int PushDir, int PushFrom, long SpawnHash, int SpawnNodeId, int SpawnBackNodeId, int SpawnHp, int SpawnMaxHp, int[] SpawnFrontNodeIds, int MonsterIndex, int UniqueNum, int LiveAttack, bool HasLiveAttack, bool AzusaNextTurnDisabled)>();
                foreach (var kv in players)
                {
                    var hops = (!layoutChanged && preserveSameLayoutHops && kv.Value.PendingDisplacementHops.Count > 0)
                        ? new List<(int, int)>(kv.Value.PendingDisplacementHops)
                        : new List<(int, int)>();
                    int preBack = !layoutChanged ? kv.Value.PreTeleportBackNodeId : -1;
                    int preLand = !layoutChanged ? kv.Value.PreTeleportLandingNodeId : -1;
                    int remRoll = preserveSameLayoutEffects ? kv.Value.RemainingRollSteps : -1;
                    prevPlayerMeta[kv.Key] = (kv.Value.HeroId, kv.Value.UniqueNum, kv.Value.Incarnation, hops, preBack, preLand, remRoll, kv.Value.NodeId);
                    if (!layoutChanged && kv.Value.BornNodeId >= 0)
                        prevValidatedBornByPlayer[kv.Key] = kv.Value.BornNodeId;
                }
                foreach (var kv in monsters)
                {
                    var hops = (!layoutChanged && preserveSameLayoutHops && kv.Value.PendingDisplacementHops.Count > 0)
                        ? new List<(int, int)>(kv.Value.PendingDisplacementHops)
                        : new List<(int, int)>();
                    var kind = !layoutChanged ? kv.Value.PendingSkillMoveKind : SkillMoveKind.None;
                    int land = !layoutChanged ? kv.Value.PendingSkillMoveLandId : -1;
                    int pushDir = !layoutChanged ? kv.Value.PendingSkillMovePushDirId : -1;
                    int pushFrom = !layoutChanged ? kv.Value.PendingSkillMovePushFromId : -1;
                    prevMonsterMeta[kv.Key] = (kv.Value.HeroId, kv.Value.Incarnation, kv.Value.WardenRevealed, kv.Value.BossLock,
                        hops, kind, land, pushDir, pushFrom,
                        kv.Value.SpawnPayloadHash, kv.Value.SpawnNodeId, kv.Value.SpawnBackNodeId,
                        kv.Value.SpawnHp, kv.Value.SpawnMaxHp, kv.Value.SpawnFrontNodeIds,
                        kv.Value.MonsterIndex, kv.Value.UniqueNum,
                        kv.Value.LiveAttack, kv.Value.HasLiveAttack, kv.Value.AzusaNextTurnDisabled);
                }
                players.Clear();
                monsters.Clear();
                registeredRoomIds.Clear();
                if (room.Players != null)
                    foreach (dynamic p in (IEnumerable)room.Players)
                    {
                        if (p == null) continue;
                        long pid = (long)p.Id;
                        if (pid != 0) registeredRoomIds.Add(pid);
                        if (p.Hero != null)
                        {
                            UnitSim u = BuildUnit((object)p, false, curLayoutGen, incarnation: 0);
                            bool sameInc = prevPlayerMeta.TryGetValue(pid, out var pm) &&
                                           u.SameIncarnation(pm.HeroId, pm.UniqueNum);
                            u.Incarnation = sameInc ? pm.Incarnation : nextIncarnation++;
                            // A snapshot can omit UniqueNum between two reports of the same HeroId.
                            if (sameInc && u.UniqueNum <= 0 && pm.UniqueNum > 0) u.UniqueNum = pm.UniqueNum;
                            if (!sameInc)
                            {
                                pendingMoveEffects.Remove(pid);
                                prevValidatedBornByPlayer.Remove(pid);
                            }
                            ValidateUnitPlacement(u, "SyncRoom.Player");
                            if (sameInc && pm.Hops.Count > 0 && u.NodeId == pm.Hops[^1].To)
                            {
                                u.PendingDisplacementHops.AddRange(pm.Hops);
                            }
                            if (sameInc && pm.PreBack >= 0 && u.NodeId == pm.PreLanding && u.BackNodeId < 0)
                            {
                                u.PreTeleportBackNodeId = pm.PreBack;
                                u.PreTeleportLandingNodeId = pm.PreLanding;
                            }
                            // R2-M5: Preserve player RemainingRollSteps across continuous forward same-incarnation,
                            // same-position, same-layout snapshots so Gate 4 forced-stop budget checks stay accurate!
                            if (sameInc && preserveSameLayoutEffects && pm.RemainingRollSteps >= 0 && u.NodeId == pm.LastNodeId)
                            {
                                u.RemainingRollSteps = pm.RemainingRollSteps;
                            }
                            players[u.Id] = u;
                        }
                    }
                ValidatePlayerBornNodeIds(players, board, curLandTypes, isInitial1003, prevValidatedBornByPlayer);
                if (room.Monsters != null)
                    foreach (dynamic m in (IEnumerable)room.Monsters)
                    {
                        if (m == null) continue;
                        long mid = (long)m.Id;
                        if (mid != 0) registeredRoomIds.Add(mid);
                        if (m.Hero != null)
                        {
                            UnitSim u = BuildUnit((object)m, true, curLayoutGen, incarnation: 0);
                            bool sameInc = prevMonsterMeta.TryGetValue(mid, out var mm) &&
                                           u.SameIncarnation(mm.HeroId, mm.UniqueNum, mm.MonsterIndex);
                            u.Incarnation = sameInc ? mm.Incarnation : nextIncarnation++;
                            ValidateUnitPlacement(u, "SyncRoom.Monster");
                            if (sameInc)
                            {
                                // A rewind takes Warden reveal from the incoming buff snapshot alone.
                                if (preserveLiveRuntimeHints && mm.WardenRevealed) u.WardenRevealed = true;
                                bool allowHintsForThisMonster = preserveLiveRuntimeHints &&
                                    (excludedLiveHintMonsterIds == null || !excludedLiveHintMonsterIds.Contains(mid));
                                if (allowHintsForThisMonster && mm.HasLiveAttack)
                                {
                                    u.LiveAttack = mm.LiveAttack;
                                    u.HasLiveAttack = true;
                                }
                                if (allowHintsForThisMonster && mm.AzusaNextTurnDisabled)
                                {
                                    u.AzusaNextTurnDisabled = true;
                                }
                                u.BossLock = mm.BossLock;
                                // R4-M9: Retain newly learned non-default identity fields (e.g. 0->77) instead of overwriting
                                // them with stale zero values, and refresh SpawnPayloadHash when identity was learned!
                                if (u.MonsterIndex <= 0 && mm.MonsterIndex > 0) u.MonsterIndex = mm.MonsterIndex;
                                if (u.UniqueNum <= 0 && mm.UniqueNum > 0) u.UniqueNum = mm.UniqueNum;
                                if (mm.SpawnHash != 0)
                                {
                                    u.SpawnPayloadHash = (u.MonsterIndex == mm.MonsterIndex && u.UniqueNum == mm.UniqueNum)
                                        ? mm.SpawnHash
                                        : ReplayBoundaryRules.ComputeSpawnPayloadHash(
                                            u.HeroId, mm.SpawnNodeId, mm.SpawnBackNodeId, mm.SpawnHp,
                                            mm.SpawnHp > 0 || mm.SpawnMaxHp > 0, mm.SpawnMaxHp,
                                            u.MonsterIndex, u.UniqueNum, mm.SpawnFrontNodeIds ?? Array.Empty<int>());
                                    u.SpawnNodeId = mm.SpawnNodeId;
                                    u.SpawnBackNodeId = mm.SpawnBackNodeId;
                                    u.SpawnHp = mm.SpawnHp;
                                    u.SpawnMaxHp = mm.SpawnMaxHp;
                                    u.SpawnFrontNodeIds = mm.SpawnFrontNodeIds ?? Array.Empty<int>();
                                }
                                if (mm.Hops.Count > 0 && u.NodeId == mm.Hops[^1].To)
                                {
                                    u.PendingDisplacementHops.AddRange(mm.Hops);
                                }
                                if (preserveLiveRuntimeHints && mm.Kind != SkillMoveKind.None && u.NodeId == mm.Land)
                                {
                                    u.PendingSkillMoveKind = mm.Kind;
                                    u.PendingSkillMoveLandId = mm.Land;
                                    u.PendingSkillMovePushDirId = mm.PushDir;
                                    u.PendingSkillMovePushFromId = mm.PushFrom;
                                }
                            }
                            // R8-H2: Seed fresh snapshot into shared BossTargetLockState reducer so positive
                            // authoritative 1113.BossTargetId overrides earlier turn-clear state!
                            u.BossLock.SeedFromFreshSnapshot(u.BossTargetId, snapshotGen, turnSeq, ++eventOrderSeq);
                            u.BossTargetId = u.BossLock.ActiveBossTargetId;
                            monsters[u.Id] = u;
                            if (seenMonsters.Add(u.Id)) spawnedAtTile[u.Id] = u.NodeId;
                        }
                    }
            }

            for (int fi = 0; fi < frames.Count && !unknownLayout && !decodeFailed && !parseError; fi++)
            {
                currentFrameIndex = fi;
                var frame = frames[fi];
                int cmd = frame.CmdId;
                int fOff = frame.Offset;
                int fLen = frame.Length;
                bool isStateFrame = IsStateFrame(cmd);
                if (lifecycle == StreamLifecycleState.Running && cmd != 1040 && cmd != CmdRoomHeroCardChange)
                {
                    pendingCraneSplitCast = null;
                }
                if (fLen == 0)
                {
                    // State-carrying protocol frames must never have empty payload
                    if (isStateFrame) decodeFailed = true;
                    else if (lifecycle == StreamLifecycleState.Running && (cmd == 5056 || cmd == 1013 || cmd == 5078))
                        auditor.OnAuditFrameDecodeFailure(cmd);
                    continue;
                }

                // Strict stream lifecycle state machine: Unstarted -> (1003) -> Running -> (1016) -> Finished
                if (cmd == 1003)
                {
                    if (lifecycle != StreamLifecycleState.Unstarted) { decodeFailed = true; break; }
                    dynamic running = decoder.TryDecode("party.protocol.RunningGameS2C", bytes, fOff, fLen);
                    if (running?.Room == null) { parseError = true; break; }

                    mapId = (int)running.Room.MapId;
                    mapIndex = (int)running.Room.MapIndex;
                    try { roomId = (long)running.Room.Id; } catch { }
                    try { roomStartTime = (long)running.Room.StartTime; } catch { }
                    // R7-H8: Missing/zero MapId is a malformed/corrupt stream, never a valid non-PVE skip!
                    if (mapId <= 0)
                    {
                        decodeFailed = true;
                        break;
                    }
                    if (mapId < 82000 || mapId >= 84000)
                    {
                        if (!HasValidFrameStream(bytes, frames, isTruncated, decoder, replayId, out string nonPveReplayId, out string nonPveLegacyId))
                        {
                            // Preserve parsed canonical 1016.ReplayId even on ID mismatch so Pass 2
                            // deduplication can exclude duplicate requests from DownloadFailRatio denominator.
                            summary.VerifiedReplayId = nonPveReplayId;
                            summary.LegacyMatchIdentity = nonPveLegacyId;
                            decodeFailed = true;
                            break;
                        }
                        summary.VerifiedReplayId = nonPveReplayId;
                        summary.LegacyMatchIdentity = nonPveLegacyId;
                        summary.SkippedNonPve = 1;
                        return summary;
                    }
                    if (!catalog.TryGetGraph(mapId, mapIndex, out board)) { unknownLayout = true; break; }
                    curLandTypes = BuildMutableLandTypes(mapId, mapIndex, running.Room);

                    mapStat = new MapStats();
                    summary.ByMap[mapId] = mapStat;
                    SyncRoom(running.Room, isInitial1003: true);
                    if (unknownLayout) break;
                    curRound = (int)running.Room.Round;
                    lastSnapshotRound = curRound;
                    snapshotActorsSeenThisRound.Clear();
                    hintMutatedMonsterIdsDuringCurTurn.Clear();
                    var initCp = new Dictionary<long, (int HeroId, int Incarnation, int LiveAttack, bool HasLiveAttack, bool AzusaDisabled)>();
                    foreach (var kvM in monsters)
                        initCp[kvM.Key] = (kvM.Value.HeroId, kvM.Value.Incarnation, kvM.Value.LiveAttack, kvM.Value.HasLiveAttack, kvM.Value.AzusaNextTurnDisabled);
                    checkpointHintsByKey[(curRound, 0L)] = initCp;
                    auditor.OnRoomSnapshot(running.Room, mapId, curRound, isInitial1003: true, monsters: monsters);
                    lifecycle = StreamLifecycleState.Running;
                    continue;
                }

                if (lifecycle == StreamLifecycleState.Unstarted)
                {
                    if (cmd == 1040)
                    {
                        // Real replays may prepend pre-match setup 1040 attr frames before 1003; verify decodable only.
                        if (decoder.TryDecode("party.protocol.UpdateHeroAttrS2C", bytes, fOff, fLen) == null)
                        {
                            decodeFailed = true;
                            break;
                        }
                        continue;
                    }
                    if (cmd == 1018)
                    {
                        if (!IsValidSetupMonsterRefresh(decoder, bytes, fOff, fLen))
                        {
                            decodeFailed = true;
                            break;
                        }
                        continue;
                    }
                    if (isStateFrame) { decodeFailed = true; break; }
                    continue;
                }

                if (lifecycle == StreamLifecycleState.Finished)
                {
                    if (cmd == 1040)
                    {
                        // Real replays may append post-finish settlement 1040 attr frames; verify decodable only.
                        if (decoder.TryDecode("party.protocol.UpdateHeroAttrS2C", bytes, fOff, fLen) == null)
                        {
                            decodeFailed = true;
                            break;
                        }
                        continue;
                    }
                    if (isStateFrame) { decodeFailed = true; break; }
                    continue;
                }

                if (cmd == 1016)
                {
                    dynamic fin = decoder.TryDecode("party.protocol.GameFinishS2C", bytes, fOff, fLen);
                    if (fin == null) { decodeFailed = true; break; }
                    string finReplayId = null;
                    try { finReplayId = (string)fin.ReplayId; } catch { }
                    finReplayId = finReplayId?.Trim();
                    if (!string.IsNullOrEmpty(finReplayId))
                    {
                        summary.VerifiedReplayId = finReplayId;
                        if (!string.IsNullOrWhiteSpace(replayId) && !string.Equals(finReplayId, replayId, StringComparison.Ordinal))
                        {
                            decodeFailed = true;
                            break;
                        }
                    }
                    else
                    {
                        long finRoomId = roomId;
                        long finTime = 0;
                        try { long fr = (long)fin.RoomId; if (fr != 0) finRoomId = fr; } catch { }
                        try { finTime = (long)fin.FinishTime; } catch { }
                        summary.LegacyMatchIdentity = TryBuildLegacyMatchIdentity(mapId, finRoomId, roomStartTime, finTime);
                    }
                    auditor.FlushOnReplayEnd();
                    lifecycle = StreamLifecycleState.Finished;
                }
                else if (cmd == 1015 || cmd == 1117)
                {
                    // R8-C1 + R9-M1: Share monotonic round-acceptance rule with live ActionRoundTracker
                    // so older/equal round notifications NEVER invalidate an active actor!
                    dynamic rMsg = decoder.TryDecode(
                        cmd == 1015 ? "party.protocol.RoundStartS2C" : "party.protocol.GameRoundChangeS2C",
                        bytes, fOff, fLen);
                    if (rMsg == null) { decodeFailed = true; break; }
                    int nextRound = (int)rMsg.Round;
                    if (ReplayBoundaryRules.ShouldAcceptExplicitRoundAdvance(curRound, nextRound))
                    {
                        // A new 1096 could flush pending effects before the next 1026 arrives.
                        pendingMoveEffects.Clear();
                        ClearAzusaDisableIfTurnEnded();
                        ClearAllPlayerRemainingRollSteps();
                        ExpirePendingAlanaShieldAttentionAllUnits();
                        curRound = nextRound;
                        actedActorsThisRound.Clear();
                        snapshotActorsSeenThisRound.Clear();
                        hintMutatedMonsterIdsDuringCurTurn.Clear();
                        auditor.OnRoundChanged(curRound);
                        curTurnActorValid = false;
                        actorAwaitingFirstDice = false;
                        curTurnOpenedBy1026 = false;
                        curTurnReceivedDice = false;
                        curTurnInitialMovePoint = -1;
                        curTurnMoveEnded = false;
                        foreach (var player in players.Values) player.ConfirmedActionEnd = false;
                        foreach (var monster in monsters.Values) monster.ConfirmedActionEnd = false;
                        ClearTileScopedTurnFlags();
                    }
                }
                else if (cmd == 1026)
                {
                    // R7-C2 + R8-H1 + R9-H5: Open a new turn, retire prior-turn unreached 1096 bundles immediately,
                    // and preserve only bundles installed AFTER this 1026 through the coalesced first owned 5022!
                    dynamic act = decoder.TryDecode("party.protocol.ActionStartNotifyS2C", bytes, fOff, fLen);
                    if (act == null) { decodeFailed = true; break; }
                    long actActor = (long)act.PlayerId;
                    if (actActor != 0 && !registeredRoomIds.Contains(actActor))
                    {
                        decodeFailed = true;
                        break;
                    }
                    if (actActor != 0)
                    {
                        // A direct 1040 or a snapshot can confirm completion before the next
                        // same-ID 1026. Consume it once, preserving duplicates within a turn.
                        if (!players.TryGetValue(actActor, out var incoming)) monsters.TryGetValue(actActor, out incoming);
                        if (curTurnActorValid && curTurnActor == actActor && !curTurnMoveEnded && incoming?.ConfirmedActionEnd != true &&
                            (curTurnReceivedDice || actorAwaitingFirstDice))
                        {
                            continue;
                        }
                        ClearAzusaDisableIfTurnEnded();
                        // V13-R1-M22 + M10: Never carry an earlier turn's RemainingRollSteps or Alana shield latch across turns!
                        if (!curTurnActorValid || curTurnActor != actActor)
                        {
                            ClearAllPlayerRemainingRollSteps();
                            ExpirePendingAlanaShieldAttentionAllUnits();
                        }
                        if (curTurnActorValid && curTurnActor != 0 && curTurnActor != actActor)
                            actedActorsThisRound.Add(curTurnActor);
                        pendingMoveEffects.Clear();
                        turnSeq++;
                        curTurnActor = actActor;
                        if (incoming != null) incoming.ConfirmedActionEnd = false;
                        curTurnActorValid = true;
                        actorAwaitingFirstDice = true;
                        curTurnOpenedBy1026 = true;
                        curTurnReceivedDice = false;
                        curTurnInitialMovePoint = -1;
                        curTurnMoveEnded = false;
                        hintMutatedMonsterIdsDuringCurTurn.Clear();
                        stepped = launchedFightTurn = thiefStoleTurn = playerSteppedThisTurn = false;
                        curTurnForceDir = false;
                        ClearTileScopedTurnFlags();
                        if (monsters.TryGetValue(actActor, out var ma))
                        {
                            turnStartLandId = ReplayBoundaryRules.IsUnitOnCurrentLayout(ma.LayoutGeneration, curLayoutGen) ? ma.NodeId : -1;
                            startedOnFork = turnStartLandId >= 0 && board.IsFork(turnStartLandId);
                            // Do NOT copy stale ma.IsLaunchFight from a previous turn's 1113 snapshot (verified on
                            // real replays 1788704535197898 F3731 & 1795625797815687 F2067: server keeps IsLaunchFight=true
                            // until 5022 ThrowDice). Also do NOT freeze BossLock at 1026 before start-of-turn 1040 passives.
                        }
                        else
                        {
                            turnStartLandId = -1;
                            startedOnFork = false;
                        }
                        auditor.OnActionStart(actActor, board, players, monsters, curLayoutGen);
                    }
                }
                else if (cmd == 1113)
                {
                    dynamic snap = decoder.TryDecode("party.protocol.ReplaySnapshotS2C", bytes, fOff, fLen);
                    if (snap?.Room == null) { decodeFailed = true; break; }
                    int snapRound = (int)snap.Room.Round;
                    long snapActor = (long)snap.PlayerId;
                    bool tentativeSameTurn = curTurnActorValid && curTurnActor != 0 && snapRound == curRound &&
                                             (snapActor == 0 || snapActor == curTurnActor);
                    bool isTurnSwitch = (curTurnActorValid && curTurnActor != 0 && snapActor != 0 && snapActor != curTurnActor) ||
                                        (snapRound != curRound);
                    int prevActorTile = tentativeSameTurn ? GetActorTile(curTurnActor) : -1;
                    int prevMapIndex = mapIndex;
                    int prevActorHeroId = 0;
                    int prevActorIncarnation = 0;
                    if (curTurnActor != 0)
                    {
                        if (monsters.TryGetValue(curTurnActor, out var prevMon))
                        {
                            prevActorHeroId = prevMon.HeroId;
                            prevActorIncarnation = prevMon.Incarnation;
                        }
                        else if (players.TryGetValue(curTurnActor, out var prevPl))
                        {
                            prevActorHeroId = prevPl.HeroId;
                            prevActorIncarnation = prevPl.Incarnation;
                        }
                    }
                    bool isBackwardSeek =
                        (snapRound > 0 && curRound > 0 && snapRound < curRound) ||
                        (snapRound > 0 && lastSnapshotRound > 0 && snapRound < lastSnapshotRound);
                    // V13-R1-H10 + H11: Recognize same-round rewinds against EITHER lastSnapshotRound OR curRound
                    // (including rewinding an active direct-damage monster back to the start of its OWN turn via the
                    // first R6 1113, e.g. Firecracker restoring victim HP!) so any open direct-damage turn is aborted
                    // cleanly as Unresolved and future ATK/Azusa hints are NOT preserved!
                    bool snapRestoredPlayerHpOrShield = false;
                    try
                    {
                        if (snap.Room.Players != null)
                        {
                            foreach (dynamic sp in (IEnumerable)snap.Room.Players)
                            {
                                if (sp?.Hero == null) continue;
                                long spid = (long)sp.Id;
                                int sHp = (int)sp.Hero.Hp;
                                if (players.TryGetValue(spid, out var curP))
                                {
                                    if (curP.Hp >= 0 && sHp > curP.Hp)
                                    {
                                        snapRestoredPlayerHpOrShield = true;
                                        break;
                                    }
                                    if (!curP.BuffIds.Contains(MonsterDiceModel.BuffIdSkillDamageInvuln_107) &&
                                        !curP.BuffMap.ContainsBuff(MonsterDiceModel.BuffIdSkillDamageInvuln_107) &&
                                        sp.Hero.Buffs != null)
                                    {
                                        foreach (dynamic sbkv in (IEnumerable)sp.Hero.Buffs)
                                        {
                                            dynamic sbv = null;
                                            try { sbv = sbkv.Value; } catch { sbv = sbkv; }
                                            if (sbv != null && (int)sbv.BuffId == MonsterDiceModel.BuffIdSkillDamageInvuln_107)
                                            {
                                                snapRestoredPlayerHpOrShield = true;
                                                break;
                                            }
                                        }
                                        if (snapRestoredPlayerHpOrShield) break;
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                    bool snapRegressedMonsterHint = false;
                    HashSet<long> regressedHintIds = null;
                    Dictionary<long, int> regressedAtkIdxByMonster = null;
                    if (hintMutatedMonsterIdsDuringCurTurn.Count > 0)
                    {
                        try
                        {
                            var snapMonstersById = new Dictionary<long, dynamic>();
                            if (snap.Room.Monsters != null)
                            {
                                foreach (dynamic sm in (IEnumerable)snap.Room.Monsters)
                                {
                                    if (sm?.Hero != null) snapMonstersById[(long)sm.Id] = sm;
                                }
                            }
                            foreach (var hkv in hintMutatedMonsterIdsDuringCurTurn)
                            {
                                long hmid = hkv.Key;
                                var preMut = hkv.Value;
                                if (!monsters.TryGetValue(hmid, out var curM)) continue;
                                bool regressed = false;
                                if (!snapMonstersById.TryGetValue(hmid, out dynamic sm))
                                {
                                    // A monster that already existed before this turn disappearing in 1113 died/despawned
                                    // (forward progress!), NOT a rewind! Only treat absence as rewind if it wasn't present before.
                                    if (!preMut.PreTurnExisted)
                                        regressed = true;
                                }
                                else
                                {
                                    int snapAtk = 0;
                                    bool hasSnapAtk = false;
                                    int baseAtk = 0;
                                    try { baseAtk = (int)sm.Hero.Attack; } catch { }
                                    if (baseAtk > 0)
                                    {
                                        int sumAtkAdd = 0;
                                        try
                                        {
                                            if (sm.Hero.AdditionAttrs != null)
                                            {
                                                foreach (dynamic akv in (IEnumerable)sm.Hero.AdditionAttrs)
                                                {
                                                    if (akv?.Value != null)
                                                    {
                                                        try { sumAtkAdd += (int)akv.Value.Attack; } catch { }
                                                    }
                                                }
                                            }
                                        }
                                        catch { }
                                        snapAtk = Math.Max(0, baseAtk + sumAtkAdd);
                                        hasSnapAtk = true;
                                    }
                                    int snapHp = 0;
                                    try { snapHp = (int)sm.Hero.Hp; } catch { }
                                    // V13-R1-H10 + H11 + R2-H6: Match against ordered chronological AtkHistory so
                                    // direct rewind (1 -> 4 -> 7 -> 1) truncates the abandoned future [4] while
                                    // chained rewind (7 -> 4 -> 1) keeps the prefix [1]!
                                    if (curM.HasLiveAttack && hasSnapAtk && snapAtk != curM.LiveAttack)
                                    {
                                        int histIdx = preMut.AtkHistory != null ? preMut.AtkHistory.LastIndexOf(snapAtk) : -1;
                                        if (histIdx >= 0)
                                        {
                                            regressed = true;
                                            regressedAtkIdxByMonster ??= new Dictionary<long, int>();
                                            regressedAtkIdxByMonster[hmid] = histIdx;
                                        }
                                        else if (!preMut.PreTurnHasAtk)
                                        {
                                            regressed = true;
                                            regressedAtkIdxByMonster ??= new Dictionary<long, int>();
                                            regressedAtkIdxByMonster[hmid] = -1;
                                        }
                                    }
                                    if (curM.HeroId == MonsterDiceModel.HeroIdDreamAzusa_1026 && curM.AzusaNextTurnDisabled &&
                                        !preMut.PreTurnAzusaDisabled && curM.Hp >= 0 && snapHp > curM.Hp)
                                    {
                                        regressed = true;
                                    }
                                }
                                if (regressed)
                                {
                                    snapRegressedMonsterHint = true;
                                    regressedHintIds ??= new HashSet<long>();
                                    regressedHintIds.Add(hmid);
                                }
                            }
                        }
                        catch { }
                    }
                    // V13-R1-H11: Rewind classification MUST depend on actual state regression (restored player HP/shield,
                    // regressed monster ATK/Azusa HP, or jumping back to a DIFFERENT earlier actor), and MUST handle
                    // PlayerId == 0 same-round snapshots that carry curTurnActor forward (tentativeSameTurn).
                    // A forward relocation 1113 or duplicate identical forward 1113 for the SAME active actor with zero
                    // state regression MUST NOT classify as a rewind or swallow an open Gate 5 direct-damage audit!
                    bool sameActorSnap =
                        curTurnActorValid &&
                        curTurnActor != 0 &&
                        (snapActor == curTurnActor || (snapActor == 0 && tentativeSameTurn));
                    bool isSameActorStateRewind =
                        !isBackwardSeek &&
                        snapRound > 0 &&
                        snapRound == curRound &&
                        sameActorSnap &&
                        ((snapRestoredPlayerHpOrShield && auditor.HasObservedDirectDamageProgressForActor(curTurnActor)) ||
                         snapRegressedMonsterHint);
                    bool isDifferentEarlierActorRewind =
                        !isBackwardSeek &&
                        snapRound > 0 &&
                        snapActor != 0 &&
                        (!curTurnActorValid || snapActor != curTurnActor) &&
                        ((snapRound == lastSnapshotRound && snapshotActorsSeenThisRound.Contains(snapActor)) ||
                         (snapRound == curRound && actedActorsThisRound.Contains(snapActor)));
                    bool actionEndRewind = snapRound > 0 && snapRound == curRound &&
                        (RewindsCompletedUnit((IEnumerable)snap.Room.Players, players) ||
                         RewindsCompletedUnit((IEnumerable)snap.Room.Monsters, monsters));
                    bool isSameRoundRewind = isDifferentEarlierActorRewind || isSameActorStateRewind || actionEndRewind;
                    bool isAnySeek = isBackwardSeek || isSameRoundRewind;
                    if (isAnySeek) battleRegistry.Reset();
                    bool preserveLiveHints = !isAnySeek && snapRound >= lastSnapshotRound;
                    HashSet<long> excludedHintIds =
                        (preserveLiveHints && sameActorSnap && regressedHintIds != null && regressedHintIds.Count > 0)
                            ? regressedHintIds
                            : null;
                    // V13-R1-M19: A forward 1113 handoff away from Azusa (snapActor != curTurnActor or new round)
                    // ends Azusa's own turn just like 1026/1015, clearing her passive 10261101 disable latch before SyncRoom!
                    if (!isAnySeek && isTurnSwitch)
                    {
                        ClearAzusaDisableIfTurnEnded();
                    }
                    SyncRoom(snap.Room, preservePendingEffects: tentativeSameTurn && !isAnySeek, preserveDisplacementHops: !isTurnSwitch && !isAnySeek, preserveLiveRuntimeHints: preserveLiveHints, excludedLiveHintMonsterIds: excludedHintIds);
                    if (isTurnSwitch || isBackwardSeek || isDifferentEarlierActorRewind || actionEndRewind)
                    {
                        hintMutatedMonsterIdsDuringCurTurn.Clear();
                    }
                    else if (isSameActorStateRewind && regressedHintIds != null)
                    {
                        // R2-H6: Truncate ordered AtkHistory to the strict prefix before the restored checkpoint,
                        // discarding both the restored value AND its abandoned future suffix (e.g. 1->4->7->1 drops 4)!
                        foreach (long rhid in regressedHintIds)
                        {
                            if (hintMutatedMonsterIdsDuringCurTurn.TryGetValue(rhid, out var rh) &&
                                regressedAtkIdxByMonster != null &&
                                regressedAtkIdxByMonster.TryGetValue(rhid, out int matchIdx))
                            {
                                if (matchIdx < 0)
                                {
                                    rh.AtkHistory?.Clear();
                                }
                                else if (rh.AtkHistory != null && matchIdx < rh.AtkHistory.Count)
                                {
                                    rh.AtkHistory.RemoveRange(matchIdx, rh.AtkHistory.Count - matchIdx);
                                }
                                // R2-H6: Once ANY snapshot restores a concrete ATK checkpoint, subsequent unfamiliar ATKs
                                // MUST NOT re-trigger !PreTurnHasAtk (only values still remaining in AtkHistory can rewind)!
                                rh.PreTurnHasAtk = true;
                            }
                        }
                    }
                    if (!preserveLiveHints && checkpointHintsByKey.TryGetValue((snapRound, snapActor), out var savedCp))
                    {
                        foreach (var kvM in monsters)
                        {
                            // Do not overwrite an explicitly regressed monster (e.g. ATK 7 -> 1 or 7 -> 4) with a
                            // post-mutation checkpoint saved earlier in the same turn!
                            if (isSameActorStateRewind && regressedHintIds != null && regressedHintIds.Contains(kvM.Key))
                                continue;
                            if (savedCp.TryGetValue(kvM.Key, out var cp) &&
                                cp.HeroId == kvM.Value.HeroId && cp.Incarnation == kvM.Value.Incarnation)
                            {
                                if (cp.HasLiveAttack)
                                {
                                    kvM.Value.LiveAttack = cp.LiveAttack;
                                    kvM.Value.HasLiveAttack = true;
                                }
                                kvM.Value.AzusaNextTurnDisabled = cp.AzusaDisabled;
                            }
                        }
                    }
                    if (unknownLayout || decodeFailed) break;
                    if (snapActor != 0 && !registeredRoomIds.Contains(snapActor))
                    {
                        decodeFailed = true;
                        break;
                    }
                    // R8-C1: Only preserve curTurnActor across PlayerId=0 same-round 1113 when the actor
                    // was valid AND still exists in the refreshed room roster!
                    long effectiveSnapActor;
                    bool nextActorValid;
                    if (snapActor != 0)
                    {
                        effectiveSnapActor = snapActor;
                        nextActorValid = true;
                    }
                    else if (tentativeSameTurn && registeredRoomIds.Contains(curTurnActor))
                    {
                        effectiveSnapActor = curTurnActor;
                        nextActorValid = true;
                    }
                    else
                    {
                        effectiveSnapActor = 0;
                        nextActorValid = false;
                    }
                    // R2-M13: Include actor HeroId and Incarnation in sameOngoingTurn so replacing Crane 22 with
                    // Swallow 22 on the same round/layout closes the old opportunity and reseeds the replacement!
                    int nextActorHeroId = 0;
                    int nextActorIncarnation = 0;
                    bool snapshotActorEnded = false;
                    if (effectiveSnapActor != 0)
                    {
                        if (monsters.TryGetValue(effectiveSnapActor, out var nextMon))
                        {
                            nextActorHeroId = nextMon.HeroId;
                            nextActorIncarnation = nextMon.Incarnation;
                            snapshotActorEnded = nextMon.ConfirmedActionEnd;
                        }
                        else if (players.TryGetValue(effectiveSnapActor, out var nextPl))
                        {
                            nextActorHeroId = nextPl.HeroId;
                            nextActorIncarnation = nextPl.Incarnation;
                            snapshotActorEnded = nextPl.ConfirmedActionEnd;
                        }
                    }
                    bool sameActorIdentity = (prevActorHeroId == 0 && nextActorHeroId == 0) ||
                                             (prevActorHeroId == nextActorHeroId && prevActorIncarnation == nextActorIncarnation);
                    bool sameOngoingTurn = tentativeSameTurn && !isAnySeek && nextActorValid && effectiveSnapActor == curTurnActor && sameActorIdentity;
                    // Only the active actor's ActionEnd closes pending 1096 effects. Keep the
                    // existing audit window for any final receipts on the same turn.
                    if (!sameOngoingTurn || snapshotActorEnded) pendingMoveEffects.Clear();
                    if (!sameOngoingTurn)
                    {
                        ClearAllPlayerRemainingRollSteps();
                        ExpirePendingAlanaShieldAttentionAllUnits();
                    }
                    auditor.OnRoomSnapshot(
                        snap.Room,
                        mapId,
                        snapRound,
                        isInitial1003: false,
                        layoutChanged: mapIndex != prevMapIndex,
                        sameOngoingTurn: sameOngoingTurn,
                        effectiveActorId: effectiveSnapActor,
                        monsters: monsters,
                        board: board,
                        players: players,
                        curLayoutGen: curLayoutGen,
                        replacedSameActorId: !sameOngoingTurn && effectiveSnapActor != 0 && effectiveSnapActor == curTurnActor,
                        isBackwardSeek: isAnySeek);
                    if (snapRound != curRound) actedActorsThisRound.Clear();
                    else if (curTurnActorValid && curTurnActor != 0 && effectiveSnapActor != curTurnActor)
                        actedActorsThisRound.Add(curTurnActor);
                    if (snapRound != lastSnapshotRound) snapshotActorsSeenThisRound.Clear();
                    lastSnapshotRound = snapRound;
                    if (snapActor != 0) snapshotActorsSeenThisRound.Add(snapActor);
                    if (!checkpointHintsByKey.ContainsKey((snapRound, snapActor)))
                    {
                        var cpSnap = new Dictionary<long, (int HeroId, int Incarnation, int LiveAttack, bool HasLiveAttack, bool AzusaDisabled)>();
                        foreach (var kvM in monsters)
                            cpSnap[kvM.Key] = (kvM.Value.HeroId, kvM.Value.Incarnation, kvM.Value.LiveAttack, kvM.Value.HasLiveAttack, kvM.Value.AzusaNextTurnDisabled);
                        checkpointHintsByKey[(snapRound, snapActor)] = cpSnap;
                    }
                    bool keepHistoryForChainedRewind = isSameActorStateRewind && nextActorValid && effectiveSnapActor == curTurnActor && sameActorIdentity;
                    if (!sameOngoingTurn && !keepHistoryForChainedRewind)
                        hintMutatedMonsterIdsDuringCurTurn.Clear();
                    curRound = snapRound;
                    curTurnActor = effectiveSnapActor;
                    curTurnActorValid = nextActorValid;
                    if (!sameOngoingTurn)
                    {
                        if (curTurnActorValid && curTurnActor != 0) turnSeq++;
                        actorAwaitingFirstDice = isAnySeek && curTurnActorValid && curTurnActor != 0;
                        curTurnOpenedBy1026 = false;
                        curTurnReceivedDice = false;
                        curTurnInitialMovePoint = -1;
                        curTurnMoveEnded = false;
                        stepped = foughtOnTile = launchedFightTurn = thiefStoleOnTile = thiefStoleTurn = false;
                        curTurnForceDir = playerSteppedThisTurn = false;
                        foughtTile = foughtLayoutIdx = thiefStoleTile = thiefStoleLayoutIdx = -1;
                        if (curTurnActorValid && monsters.TryGetValue(curTurnActor, out var am))
                        {
                            turnStartLandId = am.LayoutGeneration == curLayoutGen ? am.NodeId : -1;
                            startedOnFork = turnStartLandId >= 0 && board.IsFork(turnStartLandId);
                        }
                        else
                        {
                            turnStartLandId = -1;
                            startedOnFork = false;
                        }
                    }
                    else
                    {
                        if (mapIndex == prevMapIndex)
                        {
                            // A missing mover has no surviving bundle at this checkpoint, even
                            // when the next 1096 would otherwise flush an absent mover's effects.
                            foreach (long moverId in pendingMoveEffects.Keys.ToArray())
                            {
                                var bundle = pendingMoveEffects[moverId];
                                if ((!players.TryGetValue(moverId, out var unit) && !monsters.TryGetValue(moverId, out unit)) ||
                                    unit.NodeId < 0 || bundle.Incarnation != unit.Incarnation)
                                {
                                    pendingMoveEffects.Remove(moverId);
                                    continue;
                                }
                                if (!bundle.ByTile.TryGetValue(unit.NodeId, out var list)) continue;
                                for (int i = list.Count - 1; i >= 0; i--)
                                {
                                    var displacement = PendingSelfDisplacement((object)list[i], unit.Id, unit.NodeId);
                                    if (displacement == null) list.RemoveAt(i);
                                    else list[i] = displacement;
                                }
                                if (list.Count == 0) bundle.RemoveTile(unit.NodeId);
                                if (bundle.ByTile.Count == 0) pendingMoveEffects.Remove(moverId);
                            }

                            if (!stepped && prevActorTile >= 0 &&
                                monsters.TryGetValue(curTurnActor, out var snapMonster) &&
                                snapMonster.NodeId >= 0 && snapMonster.NodeId != prevActorTile)
                            {
                                bool isSkillLanding = snapMonster.PendingSkillMoveKind != SkillMoveKind.None &&
                                                      snapMonster.PendingSkillMoveLandId == snapMonster.NodeId;
                                if (!isSkillLanding && snapMonster.BackNodeId >= 0 &&
                                    board != null && board.IsValidNeighbor(snapMonster.BackNodeId, snapMonster.NodeId))
                                {
                                    stepped = true;
                                }
                                if (spawnedAtTile.TryGetValue(snapMonster.Id, out int spt) && spt != snapMonster.NodeId)
                                {
                                    spawnedAtTile.Remove(snapMonster.Id);
                                }
                            }
                        }
                        SyncTileScopedTurnFlags();
                    }
                }
                else if (cmd == 1042)
                {
                    dynamic cps = decoder.TryDecode("party.protocol.ChangePlayerSlotS2C", bytes, fOff, fLen);
                    if (cps == null) { decodeFailed = true; break; }
                    if (cps.PlayerSlot != null)
                    {
                        foreach (dynamic ps in (IEnumerable)cps.PlayerSlot)
                        {
                            if (ps == null) continue;
                            long spid = (long)ps.PlayerId;
                            if (!players.TryGetValue(spid, out var sp)) continue;
                            int nextSlot = (int)ps.Slot;
                            try { int cs = (int)ps.ChangeSlot; if (cs >= 0 && cs < 4) nextSlot = cs; } catch { }
                            if (nextSlot >= 0 && nextSlot < 4) sp.Slot = nextSlot;
                        }
                    }
                }
                else if (cmd == 1018)
                {
                    dynamic mr = decoder.TryDecode("party.protocol.MonsterRefreshS2C", bytes, fOff, fLen);
                    if (mr == null) { decodeFailed = true; break; }
                    if (mr.Monster?.Hero != null)
                    {
                        long mid = (long)mr.Monster.Id;
                        bool hadPrev = monsters.TryGetValue(mid, out var prevMonster);
                        // R9-H6: Classify duplicate 1018 payloads BEFORE allocating a new incarnation or mutating state!
                        UnitSim candidate = BuildUnit(mr.Monster, true, curLayoutGen, hadPrev && prevMonster != null ? prevMonster.Incarnation : 0);
                        ValidateUnitPlacement(candidate, "1018.MonsterRefresh");
                        bool isDuplicateLiveSpawn =
                            hadPrev &&
                            prevMonster != null &&
                            prevMonster.Hp > 0 &&
                            !prevMonster.IsConfirmedAbsent &&
                            ReplayBoundaryRules.IsUnitOnCurrentLayout(prevMonster.LayoutGeneration, curLayoutGen) &&
                            IsDuplicateSpawnPayload(prevMonster, candidate);
                        if (isDuplicateLiveSpawn)
                        {
                            // Confirmed idempotent duplicate delivery: preserve incarnation, BossLock, and pending 1096 effects!
                            registeredRoomIds.Add(prevMonster.Id);
                            seenMonsters.Add(prevMonster.Id);
                            continue;
                        }

                        candidate.Incarnation = nextIncarnation++;
                        candidate.BossLock.SeedFromFreshSnapshot(candidate.BossTargetId, ++snapshotGen, turnSeq, ++eventOrderSeq);
                        candidate.BossTargetId = candidate.BossLock.ActiveBossTargetId;
                        monsters[candidate.Id] = candidate;
                        auditor.OnMonsterSpawn(candidate, false, (object)mr.Monster.Hero);
                        registeredRoomIds.Add(candidate.Id);
                        seenMonsters.Add(candidate.Id);
                        spawnedAtTile[candidate.Id] = candidate.NodeId;
                        // R8-H4: Retire any pending 1096 effects bound to a previous incarnation of this ID!
                        pendingMoveEffects.Remove(candidate.Id);
                        if (curTurnActorValid && candidate.Id == curTurnActor)
                        {
                            bool isTrueReplacement = ReplayBoundaryRules.IsReplacementSpawn(
                                hadPrev && prevMonster != null,
                                prevMonster != null ? prevMonster.Hp : 0,
                                prevMonster != null && prevMonster.IsConfirmedAbsent,
                                prevMonster != null ? prevMonster.HeroId : 0,
                                candidate.HeroId);
                            ClearTileScopedTurnFlags();
                            if (isTrueReplacement)
                            {
                                curTurnActorValid = false;
                                actorAwaitingFirstDice = false;
                                stepped = launchedFightTurn = thiefStoleTurn = false;
                            }
                            else
                            {
                                SyncTileScopedTurnFlags();
                            }
                        }
                    }
                }
                else if (cmd == 5022)
                {
                    dynamic td = decoder.TryDecode("party.protocol.ThrowDiceS2C", bytes, fOff, fLen);
                    if (td == null) { decodeFailed = true; break; }
                    long actorId = (long)td.PlayerId;
                    if (actorId == 0 || (!players.ContainsKey(actorId) && !monsters.ContainsKey(actorId)))
                    {
                        decodeFailed = true;
                        break;
                    }
                    // Zero is a real roll for duplicate detection, even though it supplies
                    // no walking budget. Reserve -1 for a missing or invalid MovePoint.
                    int mpVal = -1;
                    try { int mvpt = (int)td.MovePoint; if (mvpt >= 0) mpVal = mvpt; } catch { }
                    bool forceDir = false;
                    try { forceDir = (bool)td.ForceDir; } catch { }

                    // R8-H1 + R9-H5 + V13-R1-H11 + V13-R1-M22:
                    // Deduplicate a retransmitted same-actor 5022 within the same accepted turn BEFORE mutating
                    // RemainingRollSteps or opening a fake dice-only turn that would prematurely close _ddTurn!
                    bool sameMovePoint = (mpVal <= 0 && curTurnInitialMovePoint <= 0) ||
                                         (mpVal > 0 && curTurnInitialMovePoint == mpVal) ||
                                         (mpVal < 0 && curTurnOpenedBy1026);
                    bool actorHasNotStepped = players.ContainsKey(actorId) ? !playerSteppedThisTurn : !stepped;
                    bool isDuplicateRetransmittedRoll =
                        curTurnActorValid && curTurnActor == actorId && !actorAwaitingFirstDice && curTurnReceivedDice &&
                        sameMovePoint &&
                        (curTurnOpenedBy1026 || actorHasNotStepped || (!curTurnMoveEnded && mpVal > 0));
                    if (isDuplicateRetransmittedRoll)
                    {
                        continue;
                    }

                    if (players.TryGetValue(actorId, out var dicePlayer))
                    {
                        dicePlayer.PendingDisplacementHops.Clear();
                        dicePlayer.RemainingRollSteps = mpVal;
                    }
                    if (monsters.TryGetValue(actorId, out var diceMonster)) diceMonster.PendingDisplacementHops.Clear();

                    // A confirmed player end closes the earlier 1026 even if no roll arrived.
                    // Only a newly accepted 5022 can open the next turn and consume that end.
                    bool coalesceFirstOwnedRoll = curTurnActorValid && curTurnActor == actorId &&
                        actorAwaitingFirstDice && dicePlayer?.ConfirmedActionEnd != true;
                    if (coalesceFirstOwnedRoll)
                    {
                        actorAwaitingFirstDice = false;
                        curTurnReceivedDice = true;
                        curTurnInitialMovePoint = mpVal;
                        curTurnMoveEnded = false;
                        curTurnForceDir = forceDir;
                        if (pendingMoveEffects.Count > 0)
                        {
                            List<long> staleBundleIds = null;
                            foreach (var kvb in pendingMoveEffects)
                            {
                                if (kvb.Value.TurnSeq != turnSeq)
                                {
                                    staleBundleIds ??= new List<long>();
                                    staleBundleIds.Add(kvb.Key);
                                }
                            }
                            if (staleBundleIds != null)
                            {
                                for (int sbi = 0; sbi < staleBundleIds.Count; sbi++)
                                    pendingMoveEffects.Remove(staleBundleIds[sbi]);
                            }
                        }
                        if (monsters.TryGetValue(actorId, out var maExisting) &&
                            maExisting.BossLock.LastEvaluatedTurnSequence != turnSeq)
                        {
                            EvaluateTurnStartBossLock(maExisting, board, players, turnStartLandId, curLayoutGen, turnSeq, ref eventOrderSeq);
                        }
                    }
                    else
                    {
                        ClearAzusaDisableIfTurnEnded();
                        ClearAllPlayerRemainingRollSteps(keepPlayerId: actorId);
                        ExpirePendingAlanaShieldAttentionAllUnits();
                        if (curTurnActorValid && curTurnActor != 0 && curTurnActor != actorId)
                            actedActorsThisRound.Add(curTurnActor);
                        // New turn or extra-turn roll: discard unreached deferred 1096 effects from prior turn.
                        pendingMoveEffects.Clear();
                        turnSeq++;
                        curTurnActor = actorId;
                        if (dicePlayer != null) dicePlayer.ConfirmedActionEnd = false;
                        if (diceMonster != null) diceMonster.ConfirmedActionEnd = false;
                        curTurnActorValid = true;
                        actorAwaitingFirstDice = false;
                        curTurnOpenedBy1026 = false;
                        curTurnReceivedDice = true;
                        curTurnInitialMovePoint = mpVal;
                        curTurnMoveEnded = false;
                        hintMutatedMonsterIdsDuringCurTurn.Clear();
                        stepped = launchedFightTurn = thiefStoleTurn = playerSteppedThisTurn = false;
                        curTurnForceDir = forceDir;
                        ClearTileScopedTurnFlags();
                        if (monsters.TryGetValue(actorId, out var ma))
                        {
                            turnStartLandId = ma.LayoutGeneration == curLayoutGen ? ma.NodeId : -1;
                            startedOnFork = turnStartLandId >= 0 && board.IsFork(turnStartLandId);
                            EvaluateTurnStartBossLock(ma, board, players, turnStartLandId, curLayoutGen, turnSeq, ref eventOrderSeq);
                        }
                        else
                        {
                            turnStartLandId = -1;
                            startedOnFork = false;
                        }
                        // R4-H12: Forward dice-only turn openings (5022 without preceding 1026) to the auditor
                        // so subsequent OnMove & OnBattle checks (e.g. non-attacking 1016!) own the new turn!
                        auditor.OnDiceOnlyTurnStart(actorId, board, players, monsters, curLayoutGen);
                    }
                    auditor.OnThrowDice(actorId, monsters);
                }
                else if (cmd == 1040)
                {
                    dynamic attr = decoder.TryDecode("party.protocol.UpdateHeroAttrS2C", bytes, fOff, fLen);
                    if (attr == null) { decodeFailed = true; break; }
                    if (HasEmptyCausePlaceEffect(attr))
                    {
                        int look = nextNon1040StateFrame[fi];
                        if (look >= 0 && look != lastLookahead1086Frame && frames[look].CmdId == 1086 && frames[look].Length > 0)
                        {
                            lastLookahead1086Frame = look;
                            dynamic mic = decoder.TryDecode("party.protocol.MapIndexChangeS2C", bytes, frames[look].Offset, frames[look].Length);
                            if (mic != null && !TrySwitchMapLayout((int)mic.MapId, (int)mic.NewIndex)) break;
                        }
                    }
                    var preHints = SnapshotMonsterRuntimeHints(monsters);
                    var intraPacketPriorAtks = new Dictionary<long, List<int>>(2);
                    HashSet<int> skipHpEffIndices = null;
                    if (preAppliedHpEffectsByFrame.Remove(fi, out var preAppliedSet))
                        skipHpEffIndices = preAppliedSet;
                    var cranePreDamageBuffOverrides = TryPreApplyCrane1045Reentrant1047Heals(
                        (object)attr, fi, bytes, frames, nextNon1040StateFrame, decoder, players, monsters, curLayoutGen,
                        ref pendingCraneSplitCast, preAppliedHpEffectsByFrame, deferredOuterBuffOpsAfterFrame,
                        out var skipOuterBuffEffIndices, out var craneForceUnresolvedVictims);
                    auditor.OnAttrEffectsBeforeApply(attr, board, players, monsters, curLayoutGen, skipHpEffIndices, cranePreDamageBuffOverrides, craneForceUnresolvedVictims, fi);
                    bool stole = ApplyAttr((object)attr, board, players, monsters, false, curTurnActorValid ? curTurnActor : 0L,
                        curLayoutGen, summary, out bool curActorLeftTile, curLandTypes, curRound, intraPacketPriorAtks,
                        skipHpEffIndices, skipOuterBuffEffIndices, fi, auditor);
                    if (deferredOuterBuffOpsAfterFrame.Remove(fi, out var deferredBuffOps))
                    {
                        for (int db = 0; db < deferredBuffOps.Count; db++)
                        {
                            var opRec = deferredBuffOps[db];
                            if (players.TryGetValue(opRec.TargetPlayerId, out var defTarget) && defTarget.LayoutGeneration == curLayoutGen)
                            {
                                defTarget.BuffMap.ApplyOperation(opRec.Op, opRec.Entries, opRec.CauseId);
                                defTarget.SyncBuffSummary();
                            }
                        }
                    }
                    foreach (var kvM in monsters)
                    {
                        var u = kvM.Value;
                        bool hadPre = preHints.TryGetValue(kvM.Key, out var ph);
                        bool hasIntraAtks = intraPacketPriorAtks.TryGetValue(kvM.Key, out var intraList) && intraList.Count > 0;
                        if (!hadPre ||
                            hasIntraAtks ||
                            ph.LiveAttack != u.LiveAttack ||
                            ph.HasLiveAttack != u.HasLiveAttack ||
                            ph.AzusaDisabled != u.AzusaNextTurnDisabled)
                        {
                            if (!hintMutatedMonsterIdsDuringCurTurn.TryGetValue(kvM.Key, out var hist))
                            {
                                hist = new TurnMonsterHintHistory
                                {
                                    PreTurnExisted = hadPre,
                                    PreTurnHasAtk = hadPre && ph.HasLiveAttack,
                                    PreTurnAzusaDisabled = hadPre && ph.AzusaDisabled
                                };
                                hintMutatedMonsterIdsDuringCurTurn[kvM.Key] = hist;
                            }
                            if (hasIntraAtks)
                            {
                                hist.AtkHistory ??= new List<int>(4);
                                for (int ia = 0; ia < intraList.Count; ia++)
                                {
                                    int v = intraList[ia];
                                    if (hist.AtkHistory.Count == 0 || hist.AtkHistory[hist.AtkHistory.Count - 1] != v)
                                        hist.AtkHistory.Add(v);
                                }
                            }
                            else if (hadPre && ph.HasLiveAttack && ph.LiveAttack != u.LiveAttack)
                            {
                                hist.AtkHistory ??= new List<int>(4);
                                if (hist.AtkHistory.Count == 0 || hist.AtkHistory[hist.AtkHistory.Count - 1] != ph.LiveAttack)
                                    hist.AtkHistory.Add(ph.LiveAttack);
                            }
                        }
                    }
                    if (curActorLeftTile) ClearTileScopedTurnFlags();
                    if (stole)
                    {
                        thiefStoleTurn = true;
                        thiefStoleOnTile = true;
                        thiefStoleTile = GetActorTile(curTurnActor);
                        thiefStoleLayoutIdx = mapIndex;
                    }
                    SyncTileScopedTurnFlags();
                }
                else if (cmd == 1086)
                {
                    dynamic mic = decoder.TryDecode("party.protocol.MapIndexChangeS2C", bytes, fOff, fLen);
                    if (mic == null) { decodeFailed = true; break; }
                    if (!TrySwitchMapLayout((int)mic.MapId, (int)mic.NewIndex)) break;
                }
                else if (cmd == 1096)
                {
                    dynamic sm = decoder.TryDecode("party.protocol.HeroSkillMoveEffectS2C", bytes, fOff, fLen);
                    if (sm == null) { decodeFailed = true; break; }
                    long moverId = (long)sm.PlayerId;
                    UnitSim moverUnit = null;
                    if (moverId != 0 && !players.TryGetValue(moverId, out moverUnit))
                        monsters.TryGetValue(moverId, out moverUnit);

                    if (sm.EffectData != null)
                    {
                        // R8-H3: Match live MonsterStateTracker.Protocol.cs exactly:
                        // - Any nonempty EffectData map (even with empty bucket lists) flushes prior bundles globally!
                        // - Negative trigger tiles (< 0) are discarded instead of applied immediately!
                        var immediateAttrs = new List<dynamic>();
                        var newTileEntries = new List<(int TileId, List<dynamic> Attrs)>();
                        bool hasAnyMapKeys = false;
                        foreach (dynamic kv in (IEnumerable)sm.EffectData)
                        {
                            hasAnyMapKeys = true;
                            if (moverId < 0 || kv?.Value?.Effects == null) continue;
                            int triggerTile = Convert.ToInt32(kv.Key);
                            if (triggerTile < 0) continue;
                            List<dynamic> tileList = null;
                            foreach (dynamic attr in (IEnumerable)kv.Value.Effects)
                            {
                                if (moverId == 0)
                                {
                                    immediateAttrs.Add(attr);
                                }
                                else
                                {
                                    if (tileList == null) tileList = new List<dynamic>();
                                    tileList.Add(attr);
                                }
                            }
                            if (tileList != null && tileList.Count > 0)
                            {
                                newTileEntries.Add((triggerTile, tileList));
                            }
                        }

                        if (hasAnyMapKeys && pendingMoveEffects.Count > 0)
                        {
                            FlushAllPendingMoveEffects(pendingMoveEffects, board, players, monsters, curTurnActorValid ? curTurnActor : 0L, curLayoutGen, summary, out bool flushLeft, auditor, curLandTypes, curRound, fi);
                            if (flushLeft) ClearTileScopedTurnFlags();
                        }

                        if (newTileEntries.Count > 0)
                        {
                            // A positive ID still binds the bundle while the mover is absent.
                            // Incarnation zero permits a global flush but cannot match a later spawn.
                            int moverIncarnation = moverUnit?.Incarnation ?? 0;
                            if (!pendingMoveEffects.TryGetValue(moverId, out var bundle) || bundle.Incarnation != moverIncarnation)
                            {
                                bundle = new PendingMoveEffectBundle
                                {
                                    Incarnation = moverIncarnation,
                                    LastIncarnationAtReceipt = nextIncarnation - 1,
                                    TurnSeq = turnSeq
                                };
                                pendingMoveEffects[moverId] = bundle;
                            }
                            else
                            {
                                bundle.TurnSeq = turnSeq;
                            }
                            for (int i = 0; i < newTileEntries.Count; i++)
                            {
                                var (triggerTile, tileList) = newTileEntries[i];
                                bundle.AddTileEffects(triggerTile, tileList);
                            }
                        }

                        for (int i = 0; i < immediateAttrs.Count; i++)
                        {
                            ApplyAttr((object)immediateAttrs[i], board, players, monsters, true,
                                curTurnActorValid ? curTurnActor : 0L, curLayoutGen, summary, out bool immLeft,
                                curLandTypes, curRound, currentFrameIdx: fi, auditor: auditor);
                            if (immLeft) ClearTileScopedTurnFlags();
                        }

                        // R9-H7: Require current-layout placement before tile-triggered immediate 1096 consumption!
                        // Keep bundles pending when moverUnit still holds an outgoing-layout NodeId after 1086.
                        if (moverUnit != null && ReplayBoundaryRules.IsUnitOnCurrentLayout(moverUnit.LayoutGeneration, curLayoutGen))
                        {
                            while (ReplayBoundaryRules.IsUnitOnCurrentLayout(moverUnit.LayoutGeneration, curLayoutGen))
                            {
                                int beforeNode = moverUnit.NodeId;
                                bool consumed = ConsumePendingMoveEffects(moverUnit, moverUnit.NodeId, board, pendingMoveEffects, players, monsters, curTurnActorValid ? curTurnActor : 0L, curLayoutGen, summary, out bool chainedLeft, auditor, curLandTypes, curRound, fi);
                                if (chainedLeft) ClearTileScopedTurnFlags();
                                if (!consumed || moverUnit.NodeId == beforeNode) break;
                            }
                        }
                        SyncTileScopedTurnFlags();
                    }
                }
                else if (cmd == 5214)
                {
                    dynamic mp = decoder.TryDecode("party.protocol.MonsterPursuitS2C", bytes, fOff, fLen);
                    if (mp == null) { decodeFailed = true; continue; }
                    if ((bool)mp.Exit) continue;

                    long mpid = (long)mp.PlayerId;
                    UnitSim targetUnit = null;
                    if (!players.TryGetValue(mpid, out targetUnit))
                        monsters.TryGetValue(mpid, out targetUnit);
                    if (targetUnit != null)
                    {
                        int nid = (int)mp.NodeId;
                        // R8-M2: Reject negative NodeId BEFORE mutating facing (matching live MonsterStateTracker.Protocol.cs:481-484)!
                        if (nid < 0) continue;
                        if (board != null && !board.Contains(nid))
                        {
                            summary.RecordIllegalMoveEdge($"{replayId} map={mapId}[{mapIndex}] R{curRound} F{fi} 5214.MonsterPursuit unit={targetUnit.Id}(m={targetUnit.IsMonster},h={targetUnit.HeroId}) node={nid}");
                            continue;
                        }
                        bool layoutChangedForUnit = targetUnit.LayoutGeneration != curLayoutGen;
                        if (nid != targetUnit.NodeId || layoutChangedForUnit)
                        {
                            targetUnit.NodeId = nid;
                            targetUnit.LayoutGeneration = curLayoutGen;
                            targetUnit.PendingSkillMoveKind = SkillMoveKind.None;
                            targetUnit.PendingSkillMoveLandId = -1;
                            targetUnit.PendingSkillMovePushDirId = -1;
                            targetUnit.PendingSkillMovePushFromId = -1;
                        }
                        targetUnit.BackNodeId = (int)mp.BackId;
                        targetUnit.FrontNodeIds = ToIntArray((IEnumerable)mp.FrontIds);
                        SyncTileScopedTurnFlags();
                    }
                }
                else if (cmd == 1007)
                {
                    dynamic b = decoder.TryDecode("party.protocol.BattleS2C", bytes, fOff, fLen);
                    if (b == null) { decodeFailed = true; continue; }
                    if (b.Battle != null)
                    {
                        // R8-M1 + R9-M2: Validate at least one participant BEFORE registering BattleId
                        // (matching live OnBattleUpdate) so an empty first phase never consumes the BattleId!
                        long atk = b.Battle.Attacker != null ? (long)b.Battle.Attacker.PlayerId : 0;
                        long def = b.Battle.Defender != null ? (long)b.Battle.Defender.PlayerId : 0;
                        long battleId = 0;
                        try { battleId = (long)b.Battle.BattleId; } catch { }
                        if (ReplayBoundaryRules.HasValidCombatParticipant(atk, def) &&
                            battleRegistry.TryRegisterFirstReceipt(battleId))
                        {
                            auditor.OnBattle(atk, def, players, monsters);
                            if (curTurnActorValid && (atk == curTurnActor || def == curTurnActor))
                            {
                                if (atk == curTurnActor) launchedFightTurn = true;
                                int actorTile = GetActorTile(curTurnActor);
                                if (actorTile >= 0)
                                {
                                    foughtOnTile = true;
                                    foughtTile = actorTile;
                                    foughtLayoutIdx = mapIndex;
                                }
                                if (monsters.TryGetValue(curTurnActor, out var bm) && (bm.HeroId == 1018 || bm.HeroId == 1047))
                                {
                                    long oppId = (atk == curTurnActor) ? def : atk;
                                    bool foughtMarked = players.TryGetValue(oppId, out var oppUnit) &&
                                        ((bm.HeroId == 1018 && oppUnit.BuffIds.Contains(2101001)) ||
                                         (bm.HeroId == 1047 && oppUnit.BuffIds.Contains(10470101)));
                                    if (bm.BossLock.TryClearOnMarkedCombat(foughtMarked, turnSeq, ++eventOrderSeq, turnSeq, isCurrentTurn: true))
                                    {
                                        bm.BossTargetId = bm.BossLock.ActiveBossTargetId;
                                    }
                                }
                            }
                        }
                    }
                }
                else if (cmd == 1115)
                {
                    dynamic die = decoder.TryDecode("party.protocol.ReplayDieS2C", bytes, fOff, fLen);
                    if (die == null) { decodeFailed = true; continue; }
                    long pid = (long)die.PlayerId;
                    if (players.TryGetValue(pid, out var dp)) { dp.Hp = 0; dp.HasAmbiguousHp = false; dp.AmbiguousHpMinClearAfterFrameIdx = -1; }
                    if (monsters.TryGetValue(pid, out var dm)) { dm.Hp = 0; dm.HasAmbiguousHp = false; dm.AmbiguousHpMinClearAfterFrameIdx = -1; }
                    auditor.OnUnitDied(pid);
                }
                else if (cmd == 5028)
                {
                    dynamic mv = decoder.TryDecode("party.protocol.MoveS2C", bytes, fOff, fLen);
                    if (mv == null) { decodeFailed = true; continue; }
                    try
                    {
                        long mvPid = (long)mv.PlayerId;
                        int[] mvNodes = ToIntArray((IEnumerable)mv.NodeIds);
                        bool mvEnd = false;
                        try { mvEnd = (bool)mv.End; } catch { }
                        if (mvEnd && curTurnActorValid && mvPid == curTurnActor) curTurnMoveEnded = true;
                        auditor.OnMove(mvPid, mvNodes, mvEnd, players, monsters, curLayoutGen);
                    }
                    catch { }
                    if (!HandleMove(mv, replayId, mapId, curRound, fi, board, curLayoutGen, players, monsters, spawnedAtTile, pendingMoveEffects,
                            curTurnActor, curTurnActorValid, turnSeq, ref eventOrderSeq, curTurnForceDir, ref playerSteppedThisTurn,
                            startedOnFork, turnStartLandId, ref stepped, ref foughtOnTile, launchedFightTurn, ref thiefStoleOnTile, thiefStoleTurn,
                            mapStat, summary, auditor, curLandTypes))
                    {
                        decodeFailed = true;
                        break;
                    }
                    if (!foughtOnTile) { foughtTile = -1; foughtLayoutIdx = -1; }
                    if (!thiefStoleOnTile) { thiefStoleTile = -1; thiefStoleLayoutIdx = -1; }
                    SyncTileScopedTurnFlags();
                }
                else if (cmd == 5056)
                {
                    // Non-state audit frame (IsStateFrame intentionally unchanged per Codex #8; R1-M16 tracks decode integrity).
                    dynamic uec = decoder.TryDecode("party.protocol.UseEffectCardS2C", bytes, fOff, fLen);
                    if (uec != null) auditor.OnUseEffectCardS2C(uec, monsters);
                    else auditor.OnAuditFrameDecodeFailure(cmd);
                }
                else if (cmd == 1013)
                {
                    dynamic lb = decoder.TryDecode("party.protocol.LandBuffsS2C", bytes, fOff, fLen);
                    if (lb != null) auditor.OnLandBuffsS2C(lb);
                    else auditor.OnAuditFrameDecodeFailure(cmd);
                }
                else if (cmd == 5078)
                {
                    dynamic sc = decoder.TryDecode("party.protocol.StopOrContinueS2C", bytes, fOff, fLen);
                    if (sc != null) auditor.OnStopOrContinueS2C(sc, players, curLandTypes, curLayoutGen);
                    else auditor.OnAuditFrameDecodeFailure(cmd);
                }
                else if (cmd == 1043)
                {
                    dynamic bs = decoder.TryDecode("party.protocol.BossSleepS2C", bytes, fOff, fLen);
                    if (bs != null) auditor.OnBossSleepS2C(bs);
                    else auditor.OnAuditFrameDecodeFailure(cmd);
                }
                else if (cmd == 1055)
                {
                    dynamic me = decoder.TryDecode("party.protocol.MapEventS2C", bytes, fOff, fLen);
                    if (me != null) auditor.OnMapEventS2C(me);
                    else auditor.OnAuditFrameDecodeFailure(cmd);
                }
                else if (cmd == 1119)
                {
                    dynamic ltc = decoder.TryDecode("party.protocol.LandTypeChangeS2C", bytes, fOff, fLen);
                    if (ltc != null)
                    {
                        try
                        {
                            int nid = (int)ltc.NodeId;
                            int nlt = (int)ltc.NewLandType;
                            if (nid >= 0)
                            {
                                curLandTypes ??= new Dictionary<int, int>();
                                curLandTypes[nid] = nlt;
                            }
                        }
                        catch { }
                    }
                    else
                    {
                        auditor.OnAuditFrameDecodeFailure(cmd);
                    }
                }
            }

            // Only commit prefix decision/map/calibration stats when the replay passes full lifecycle verification
            // so truncated or corrupt replays can NEVER pollute verified corpus accuracy or calibration bins.
            if (unknownLayout)
            {
                if (!HasValidFrameStream(bytes, frames, isTruncated, decoder, replayId, out string unknownLayoutReplayId, out string unknownLayoutLegacyId))
                {
                    return new CertificationSummary
                    {
                        ReplaysAttempted = 1,
                        RequestedReplayId = replayId,
                        VerifiedReplayId = unknownLayoutReplayId,
                        LegacyMatchIdentity = unknownLayoutLegacyId,
                        ContentSha256 = summary.ContentSha256,
                        CanonicalStreamSha256 = summary.CanonicalStreamSha256,
                        TruncatedOrCorrupt = 1,
                        MissingPredictions = summary.MissingPredictions,
                        OutOfSupportPredictions = summary.OutOfSupportPredictions,
                        IllegalMoveEdges = summary.IllegalMoveEdges,
                        UnresolvedActorForks = summary.UnresolvedActorForks
                    };
                }
                return new CertificationSummary
                {
                    ReplaysAttempted = 1,
                    RequestedReplayId = replayId,
                    VerifiedReplayId = unknownLayoutReplayId,
                    LegacyMatchIdentity = unknownLayoutLegacyId,
                    ContentSha256 = summary.ContentSha256,
                    CanonicalStreamSha256 = summary.CanonicalStreamSha256,
                    MissingMap = 1,
                    MissingPredictions = summary.MissingPredictions,
                    OutOfSupportPredictions = summary.OutOfSupportPredictions,
                    IllegalMoveEdges = summary.IllegalMoveEdges,
                    UnresolvedActorForks = summary.UnresolvedActorForks
                };
            }
            if (parseError)
            {
                return new CertificationSummary
                {
                    ReplaysAttempted = 1,
                    RequestedReplayId = replayId,
                    ContentSha256 = summary.ContentSha256,
                    CanonicalStreamSha256 = summary.CanonicalStreamSha256,
                    ParseErrors = 1
                };
            }
            if (isTruncated || decodeFailed || lifecycle != StreamLifecycleState.Finished)
            {
                return new CertificationSummary
                {
                    ReplaysAttempted = 1,
                    RequestedReplayId = replayId,
                    VerifiedReplayId = summary.VerifiedReplayId,
                    LegacyMatchIdentity = summary.LegacyMatchIdentity,
                    ContentSha256 = summary.ContentSha256,
                    CanonicalStreamSha256 = summary.CanonicalStreamSha256,
                    TruncatedOrCorrupt = 1,
                    MissingPredictions = summary.MissingPredictions,
                    OutOfSupportPredictions = summary.OutOfSupportPredictions,
                    IllegalMoveEdges = summary.IllegalMoveEdges,
                    UnresolvedActorForks = summary.UnresolvedActorForks
                };
            }

            auditor.FlushOnReplayEnd();
            summary.ReplaysVerified = 1;
            if (mapStat != null)
            {
                mapStat.Replays = 1;
                if (auditor.Difficulty >= 0)
                {
                    var diffCopy = new MapStats();
                    diffCopy.MergeFrom(mapStat);
                    summary.ByMapDifficulty[$"{mapId}:{auditor.Difficulty}"] = diffCopy;
                    if (auditor.MapDifficultyId >= 0)
                    {
                        var varCopy = new MapStats();
                        varCopy.MergeFrom(mapStat);
                        summary.ByMapVariantDifficulty[$"{mapId}:{auditor.MapDifficultyId}:{auditor.Difficulty}"] = varCopy;
                    }
                }
            }
            return summary;
        }
    }
}
