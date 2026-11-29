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
        private sealed class UnitSim
        {
            public long Id;
            public int Slot;
            public int HeroId;
            public bool IsMonster;
            public int MonsterType; // 1=Thief, 2=Boss, 10=PveBoss, 11=PveMonster, 12=PveElite, 30=PveAlly
            public int NodeId;
            public int BackNodeId;
            public int[] FrontNodeIds = Array.Empty<int>();
            public int Hp;
            public int MaxHp;
            public int Gold;
            public int CrimeNum;
            public int CrimeBuffProgress;
            public bool NotSelect;
            public bool IsConfirmedAbsent;
            public List<(int From, int To)> PendingDisplacementHops = new();
            public SkillMoveKind PendingSkillMoveKind = SkillMoveKind.None;
            public int PendingSkillMoveLandId = -1;
            public int PendingSkillMovePushDirId = -1;
            public int PendingSkillMovePushFromId = -1;
            public int PreTeleportBackNodeId = -1;
            public int PreTeleportLandingNodeId = -1;
            public int TauntSkillId;
            public long BossTargetId;
            public bool IsLaunchFight;
            public bool WardenRevealed;
            public HashSet<int> BuffIds = new();
            public LiveBuffMap BuffMap = new();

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
            long roomId = 0;
            long roomStartTime = 0;
            int curRound = 0;
            int turnStartLandId = -1;
            bool startedOnFork = false, stepped = false, foughtOnTile = false, foughtTurn = false, thiefStoleOnTile = false;
            bool curTurnForceDir = false, playerSteppedThisTurn = false;
            bool bossTargetLockedTurn = false, bossTargetClearedTurn = false;
            int foughtTile = -1, foughtLayoutIdx = -1;
            int thiefStoleTile = -1, thiefStoleLayoutIdx = -1;

            var players = new Dictionary<long, UnitSim>();
            var monsters = new Dictionary<long, UnitSim>();
            var registeredRoomIds = new HashSet<long>();
            var seenMonsters = new HashSet<long>();
            var spawnedAtTile = new Dictionary<long, int>();
            var pendingMoveEffects = new Dictionary<long, Dictionary<int, List<dynamic>>>();
            long curTurnActor = 0;
            bool unknownLayout = false;
            bool parseError = false;
            bool decodeFailed = false;
            var lifecycle = StreamLifecycleState.Unstarted;

            int GetActorTile(long actorId)
            {
                if (actorId == 0) return -1;
                if (monsters.TryGetValue(actorId, out var m)) return m.NodeId;
                if (players.TryGetValue(actorId, out var p)) return p.NodeId;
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
                turnStartLandId = -1;
                startedOnFork = false;
                pendingMoveEffects.Clear();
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

            void SyncRoom(dynamic room, bool preservePendingEffects = false, bool preserveDisplacementHops = false)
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
                    if (catalog.TryGetGraph(mapId, newIdx, out var nb)) { mapIndex = newIdx; board = nb; }
                    else { unknownLayout = true; return; }
                    // Invalidate old-layout turnStartLandId/startedOnFork immediately on layout switch
                    // so a same-numbered tile on the new layout is never excluded as the old turn start.
                    turnStartLandId = -1;
                    startedOnFork = false;
                }
                bool preserveSameLayoutEffects = preservePendingEffects && !layoutChanged;
                bool preserveSameLayoutHops = preserveDisplacementHops && !layoutChanged;
                if (!preserveSameLayoutEffects) pendingMoveEffects.Clear();
                var prevPlayerDisp = new Dictionary<long, List<(int From, int To)>>();
                var prevPlayerPreTeleport = new Dictionary<long, (int Back, int Landing)>();
                var prevMonsterState = new Dictionary<long, (List<(int From, int To)> Hops, SkillMoveKind Kind, int Land, int PushDir, int PushFrom)>();
                var prevWardenRevealed = new Dictionary<long, int>();
                foreach (var kv in monsters)
                {
                    if (kv.Value.WardenRevealed) prevWardenRevealed[kv.Key] = kv.Value.HeroId;
                }
                if (!layoutChanged)
                {
                    // PendingDisplacementHops is turn-scoped (discarded on turn/round switches or layout switches),
                    // whereas PendingSkillMove* and PreTeleportBackNodeId persist on the same layout while standing on that tile.
                    foreach (var kv in players)
                    {
                        if (preserveSameLayoutHops && kv.Value.PendingDisplacementHops.Count > 0)
                            prevPlayerDisp[kv.Key] = new List<(int, int)>(kv.Value.PendingDisplacementHops);
                        if (kv.Value.PreTeleportBackNodeId >= 0 && kv.Value.PreTeleportLandingNodeId >= 0)
                            prevPlayerPreTeleport[kv.Key] = (kv.Value.PreTeleportBackNodeId, kv.Value.PreTeleportLandingNodeId);
                    }
                    foreach (var kv in monsters)
                    {
                        var savedHops = (preserveSameLayoutHops && kv.Value.PendingDisplacementHops.Count > 0)
                            ? new List<(int, int)>(kv.Value.PendingDisplacementHops)
                            : new List<(int, int)>();
                        if (savedHops.Count > 0 || kv.Value.PendingSkillMoveKind != SkillMoveKind.None)
                            prevMonsterState[kv.Key] = (savedHops,
                                kv.Value.PendingSkillMoveKind, kv.Value.PendingSkillMoveLandId,
                                kv.Value.PendingSkillMovePushDirId, kv.Value.PendingSkillMovePushFromId);
                    }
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
                            UnitSim u = BuildUnit(p, false);
                            ValidateUnitPlacement(u, "SyncRoom.Player");
                            if (prevPlayerDisp.TryGetValue(u.Id, out var hops) && hops.Count > 0 && u.NodeId == hops[^1].To)
                            {
                                u.PendingDisplacementHops.AddRange(hops);
                            }
                            if (prevPlayerPreTeleport.TryGetValue(u.Id, out var pt) && u.NodeId == pt.Landing && u.BackNodeId < 0)
                            {
                                u.PreTeleportBackNodeId = pt.Back;
                                u.PreTeleportLandingNodeId = pt.Landing;
                            }
                            players[u.Id] = u;
                        }
                    }
                if (room.Monsters != null)
                    foreach (dynamic m in (IEnumerable)room.Monsters)
                    {
                        if (m == null) continue;
                        long mid = (long)m.Id;
                        if (mid != 0) registeredRoomIds.Add(mid);
                        if (m.Hero != null)
                        {
                            UnitSim u = BuildUnit(m, true);
                            ValidateUnitPlacement(u, "SyncRoom.Monster");
                            // R7-H4: Preserve Warden revealed phase across same-incarnation 1113 snapshots
                            // (matching live monster memory; cleared only on actual 1018 replacement or HeroId change).
                            if (prevWardenRevealed.TryGetValue(u.Id, out int prevHeroId) && prevHeroId == u.HeroId)
                            {
                                u.WardenRevealed = true;
                            }
                            if (prevMonsterState.TryGetValue(u.Id, out var ms))
                            {
                                if (ms.Hops.Count > 0 && u.NodeId == ms.Hops[^1].To)
                                {
                                    u.PendingDisplacementHops.AddRange(ms.Hops);
                                }
                                if (ms.Kind != SkillMoveKind.None && u.NodeId == ms.Land)
                                {
                                    u.PendingSkillMoveKind = ms.Kind;
                                    u.PendingSkillMoveLandId = ms.Land;
                                    u.PendingSkillMovePushDirId = ms.PushDir;
                                    u.PendingSkillMovePushFromId = ms.PushFrom;
                                }
                            }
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
                if (fLen == 0)
                {
                    // State-carrying protocol frames must never have empty payload
                    if (isStateFrame) decodeFailed = true;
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

                    mapStat = new MapStats();
                    summary.ByMap[mapId] = mapStat;
                    SyncRoom(running.Room);
                    if (unknownLayout) break;
                    curRound = (int)running.Room.Round;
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
                        if (finRoomId != 0 || roomStartTime != 0 || finTime != 0)
                        {
                            summary.LegacyMatchIdentity = $"legacy:m{mapId}:r{finRoomId}:st{roomStartTime}:ft{finTime}";
                        }
                    }
                    lifecycle = StreamLifecycleState.Finished;
                }
                else if (cmd == 1026)
                {
                    // R7-C2: Consume ActionStartNotifyS2C (parity with live MonsterStateTracker.Protocol.cs)
                    // so monster turns started without 5022 dice frames still track curTurnActor cleanly!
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
                        curTurnActor = actActor;
                        stepped = foughtTurn = playerSteppedThisTurn = false;
                        curTurnForceDir = false;
                        bossTargetLockedTurn = bossTargetClearedTurn = false;
                        ClearTileScopedTurnFlags();
                        if (monsters.TryGetValue(actActor, out var ma))
                        {
                            turnStartLandId = ma.NodeId;
                            startedOnFork = board.IsFork(ma.NodeId);
                            if (ma.IsLaunchFight) foughtTurn = true;
                        }
                        else
                        {
                            turnStartLandId = -1;
                            startedOnFork = false;
                        }
                    }
                }
                else if (cmd == 1113)
                {
                    dynamic snap = decoder.TryDecode("party.protocol.ReplaySnapshotS2C", bytes, fOff, fLen);
                    if (snap?.Room == null) { decodeFailed = true; break; }
                    int snapRound = (int)snap.Room.Round;
                    long snapActor = (long)snap.PlayerId;
                    // R7-C2: A same-round 1113 with PlayerId=0 must NOT erase an already active curTurnActor!
                    long effectiveSnapActor = (snapActor == 0 && snapRound == curRound && curTurnActor != 0) ? curTurnActor : snapActor;
                    bool sameOngoingTurn = (curTurnActor != 0 && effectiveSnapActor == curTurnActor && snapRound == curRound);
                    // Preserve displacement hops only if we have NOT switched to a different turn/round
                    // (allows an initial 1113 snapshot in the same round when curTurnActor was still unset after 1003,
                    // while clearing stale prior-turn hops whenever actor or round advances).
                    bool isTurnSwitch = (curTurnActor != 0 && effectiveSnapActor != curTurnActor) || (snapRound != curRound);
                    int prevActorTile = sameOngoingTurn ? GetActorTile(curTurnActor) : -1;
                    int prevMapIndex = mapIndex;
                    SyncRoom(snap.Room, preservePendingEffects: sameOngoingTurn, preserveDisplacementHops: !isTurnSwitch);
                    if (unknownLayout || decodeFailed) break;
                    // Reject unregistered non-zero snapshot actor so a bogus 1113.PlayerId cannot hijack
                    // curTurnActor and suppress fork scoring on subsequent valid monster moves.
                    // Check registeredRoomIds (not just Hero != null) because real PVE replays can emit 1113
                    // for a registered player whose Hero object is temporarily null (e.g. dead/respawning).
                    if (snapActor != 0 && !registeredRoomIds.Contains(snapActor))
                    {
                        decodeFailed = true;
                        break;
                    }
                    curRound = snapRound;
                    curTurnActor = effectiveSnapActor;
                    if (!sameOngoingTurn)
                    {
                        stepped = foughtOnTile = foughtTurn = thiefStoleOnTile = false;
                        curTurnForceDir = playerSteppedThisTurn = false;
                        bossTargetLockedTurn = bossTargetClearedTurn = false;
                        foughtTile = foughtLayoutIdx = thiefStoleTile = thiefStoleLayoutIdx = -1;
                        turnStartLandId = monsters.TryGetValue(curTurnActor, out var am) ? am.NodeId : -1;
                        startedOnFork = am != null && board.IsFork(am.NodeId);
                        if (am != null && am.IsLaunchFight) foughtTurn = true;
                    }
                    else
                    {
                        if (mapIndex == prevMapIndex)
                        {
                            // Reconcile deferred 1096 effects at each unit's snapshot-confirmed landing tile:
                            // non-self-displacement attrs (e.g. NotSelect/Buff) are already reflected in 1113
                            // and must be consumed here so later 1040 updates preserve protocol order.
                            void ReconcileSnapshotTileEffects(UnitSim unit)
                            {
                                if (unit == null || unit.NodeId < 0) return;
                                if (!pendingMoveEffects.TryGetValue(unit.Id, out var byTile)) return;
                                if (!byTile.TryGetValue(unit.NodeId, out var list)) return;
                                for (int i = list.Count - 1; i >= 0; i--)
                                {
                                    if (!HasSelfMoveAwayFromTile(list[i], unit.Id, unit.NodeId))
                                        list.RemoveAt(i);
                                }
                                if (list.Count == 0) byTile.Remove(unit.NodeId);
                                if (byTile.Count == 0) pendingMoveEffects.Remove(unit.Id);
                            }
                            foreach (var pUnit in players.Values) ReconcileSnapshotTileEffects(pUnit);
                            foreach (var mUnit in monsters.Values) ReconcileSnapshotTileEffects(mUnit);

                            // If same-turn snapshot confirms the active monster already walked onto a new tile
                            // via a valid incoming neighbor edge (not a pending skill displacement landing),
                            // advance stepped so directed 2-exit arrival forks are scored identically to 5028.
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
                        UnitSim u = BuildUnit(mr.Monster, true);
                        ValidateUnitPlacement(u, "1018.MonsterRefresh");
                        monsters[u.Id] = u;
                        registeredRoomIds.Add(u.Id);
                        seenMonsters.Add(u.Id);
                        spawnedAtTile[u.Id] = u.NodeId;
                        if (u.Id == curTurnActor)
                        {
                            ClearTileScopedTurnFlags();
                            SyncTileScopedTurnFlags();
                        }
                    }
                }
                else if (cmd == 5022)
                {
                    dynamic td = decoder.TryDecode("party.protocol.ThrowDiceS2C", bytes, fOff, fLen);
                    if (td == null) { decodeFailed = true; break; }
                    long actorId = (long)td.PlayerId;
                    // Reject unregistered dice rollers so a bogus 5022 cannot hijack curTurnActor
                    // and suppress fork scoring on subsequent valid monster moves.
                    if (actorId == 0 || (!players.ContainsKey(actorId) && !monsters.ContainsKey(actorId)))
                    {
                        decodeFailed = true;
                        break;
                    }
                    // Discard ALL unreached deferred 1096 tile effects from the previous turn (for any actor)
                    // and any un-echoed pre-dice displacement hops on the rolling actor so they cannot collide
                    // with post-dice normal walking steps.
                    pendingMoveEffects.Clear();
                    if (players.TryGetValue(actorId, out var dicePlayer)) dicePlayer.PendingDisplacementHops.Clear();
                    if (monsters.TryGetValue(actorId, out var diceMonster)) diceMonster.PendingDisplacementHops.Clear();
                    // Always advance active turn context even when a player (non-monster) rolls dice.
                    curTurnActor = actorId;
                    stepped = foughtTurn = playerSteppedThisTurn = false;
                    curTurnForceDir = false;
                    try { curTurnForceDir = (bool)td.ForceDir; } catch { }
                    bossTargetLockedTurn = bossTargetClearedTurn = false;
                    ClearTileScopedTurnFlags();
                    if (monsters.TryGetValue(actorId, out var ma))
                    {
                        turnStartLandId = ma.NodeId;
                        startedOnFork = board.IsFork(ma.NodeId);
                    }
                    else
                    {
                        turnStartLandId = -1;
                        startedOnFork = false;
                    }
                }
                else if (cmd == 1040)
                {
                    dynamic attr = decoder.TryDecode("party.protocol.UpdateHeroAttrS2C", bytes, fOff, fLen);
                    if (attr == null) { decodeFailed = true; break; }
                    // On dynamic-layout maps (e.g. 82012 魔法学院), the server emits relocation 1040.Place frames
                    // immediately before cmd=1086 MapIndexChangeS2C; switch layout ahead so new-layout tiles validate cleanly.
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
                    bool stole = ApplyAttr(attr, board, players, monsters, false, curTurnActor, summary, out bool curActorLeftTile);
                    if (curActorLeftTile) ClearTileScopedTurnFlags();
                    if (stole)
                    {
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
                        // Collect entries first to know if this 1096 bundle is nonempty.
                        var immediateAttrs = new List<dynamic>();
                        var newTileEntries = new List<(int TileId, List<dynamic> Attrs)>();
                        bool hasAnyEntries = false;
                        foreach (dynamic kv in (IEnumerable)sm.EffectData)
                        {
                            if (kv?.Value?.Effects == null) continue;
                            int triggerTile = Convert.ToInt32(kv.Key);
                            bool isUnkeyed = moverUnit == null || triggerTile < 0;
                            List<dynamic> tileList = null;
                            foreach (dynamic attr in (IEnumerable)kv.Value.Effects)
                            {
                                hasAnyEntries = true;
                                if (isUnkeyed)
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

                        // R7-H2: Exact parity with live MonsterStateTracker.EventDrain.cs + SkillMoveBundleLedger.InstallBundleGlobal:
                        // any nonempty 1096 flushes all previously queued unvisited 1096 bundles globally before installing the new one!
                        if (hasAnyEntries && pendingMoveEffects.Count > 0)
                        {
                            FlushAllPendingMoveEffects(pendingMoveEffects, board, players, monsters, curTurnActor, summary, out bool flushLeft);
                            if (flushLeft) ClearTileScopedTurnFlags();
                        }

                        for (int i = 0; i < newTileEntries.Count; i++)
                        {
                            var (triggerTile, tileList) = newTileEntries[i];
                            if (!pendingMoveEffects.TryGetValue(moverId, out var byTile))
                                pendingMoveEffects[moverId] = byTile = new Dictionary<int, List<dynamic>>();
                            if (!byTile.TryGetValue(triggerTile, out var list))
                                byTile[triggerTile] = list = new List<dynamic>();
                            list.AddRange(tileList);
                        }

                        for (int i = 0; i < immediateAttrs.Count; i++)
                        {
                            ApplyAttr(immediateAttrs[i], board, players, monsters, true, curTurnActor, summary, out bool immLeft);
                            if (immLeft) ClearTileScopedTurnFlags();
                        }

                        if (moverUnit != null)
                        {
                            while (true)
                            {
                                int beforeNode = moverUnit.NodeId;
                                bool consumed = ConsumePendingMoveEffects(moverId, moverUnit.NodeId, board, pendingMoveEffects, players, monsters, curTurnActor, summary, out bool chainedLeft);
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
                        if (nid >= 0 && board != null && !board.Contains(nid))
                        {
                            summary.RecordIllegalMoveEdge($"{replayId} map={mapId}[{mapIndex}] R{curRound} F{fi} 5214.MonsterPursuit unit={targetUnit.Id}(m={targetUnit.IsMonster},h={targetUnit.HeroId}) node={nid}");
                            continue;
                        }
                        if (nid >= 0 && nid != targetUnit.NodeId)
                        {
                            targetUnit.NodeId = nid;
                            targetUnit.PendingSkillMoveKind = SkillMoveKind.None;
                            targetUnit.PendingSkillMoveLandId = -1;
                            targetUnit.PendingSkillMovePushDirId = -1;
                            targetUnit.PendingSkillMovePushFromId = -1;
                        }
                        else if (nid >= 0)
                        {
                            targetUnit.NodeId = nid;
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
                        long atk = b.Battle.Attacker != null ? (long)b.Battle.Attacker.PlayerId : 0;
                        long def = b.Battle.Defender != null ? (long)b.Battle.Defender.PlayerId : 0;
                        if (atk == curTurnActor || def == curTurnActor)
                        {
                            foughtTurn = true;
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
                                if (foughtMarked)
                                {
                                    bm.BossTargetId = 0;
                                    bossTargetClearedTurn = true;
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
                    if (players.TryGetValue(pid, out var dp)) dp.Hp = 0;
                    if (monsters.TryGetValue(pid, out var dm)) dm.Hp = 0;
                }
                else if (cmd == 5028)
                {
                    dynamic mv = decoder.TryDecode("party.protocol.MoveS2C", bytes, fOff, fLen);
                    if (mv == null) { decodeFailed = true; continue; }
                    if (!HandleMove(mv, replayId, mapId, curRound, fi, board, players, monsters, spawnedAtTile, pendingMoveEffects,
                            curTurnActor, curTurnForceDir, ref playerSteppedThisTurn, startedOnFork, turnStartLandId, ref stepped, ref foughtOnTile, foughtTurn, ref thiefStoleOnTile,
                            ref bossTargetLockedTurn, bossTargetClearedTurn, mapStat, summary))
                    {
                        decodeFailed = true;
                        break;
                    }
                    if (!foughtOnTile) { foughtTile = -1; foughtLayoutIdx = -1; }
                    if (!thiefStoleOnTile) { thiefStoleTile = -1; thiefStoleLayoutIdx = -1; }
                    SyncTileScopedTurnFlags();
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

            summary.ReplaysVerified = 1;
            if (mapStat != null) mapStat.Replays = 1;
            return summary;
        }
    }
}
