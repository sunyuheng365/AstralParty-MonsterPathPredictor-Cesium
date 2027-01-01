using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using CesiumLoader.SDK.Engine;
using CesiumLoader.SDK.Gameplay;
using Core.Unit;
using GameLogic;
using party.model;
using party.protocol;
using UnityEngine;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Runtime
{
    internal sealed partial class MonsterStateTracker
    {
        public void SyncAndSnapshot(
            BoardGraph board,
            BattleLogic battle,
            Camera camera,
            PredictorSettings settings,
            out List<LiveMonsterInfo> monsters,
            out List<TrackedPlayer> players,
            out List<long> confirmedAbsentHeroIds,
            out List<long> suspendedReplacementHeroIds,
            out MatchSyncResult matchSync,
            out bool snapshotValid,
            out bool playersAuthoritative,
            out bool playerPositionsReady)
        {
            RecordMainThread();
            monsters = new List<LiveMonsterInfo>();
            players = new List<TrackedPlayer>();
            confirmedAbsentHeroIds = null;
            suspendedReplacementHeroIds = null;
            snapshotValid = false;
            playersAuthoritative = false;
            playerPositionsReady = false;

            matchSync = ObserveTurnBoundary(battle, out bool sampleRejected, out _);
            // Return immediately on a match switch, initial match acquisition, or rejected regressing-round sample
            // BEFORE draining queues or interpreting any unit ActionEnd/tile against an inconsistent turn state.
            // Reset consecutive-miss counters on unavailable/indeterminate samples while preserving Warden deadlines!
            if (matchSync == MatchSyncResult.Unavailable || sampleRejected)
            {
                ResetAbsenceCountersOnIndeterminateRoster();
            }
            if (matchSync == MatchSyncResult.Switched ||
                matchSync == MatchSyncResult.InitialAcquired ||
                matchSync == MatchSyncResult.Unavailable ||
                sampleRejected ||
                HasUncoveredPresenceOverflow ||
                board == null ||
                battle == null)
            {
                _latestLogicalThreatMonsters.Clear();
                _latestThreatRosterIncomplete = true;
                return;
            }

            IReadOnlyList<BattlePlayerData> allUnits;
            int curLayoutGen = AtomicRead(ref _layoutGeneration);
            try
            {
                allUnits = Players.All();
            }
            catch
            {
                _latestLogicalThreatMonsters.Clear();
                _latestThreatRosterIncomplete = true;
                ResetAbsenceCountersOnIndeterminateRoster();
                _syncDirtyTracker.RecordUnavailableSnapshot(
                    curLayoutGen,
                    _appliedStateRevision,
                    _roundTracker.EffectiveActiveActorId,
                    _roundTracker.LastObservedRound,
                    _roundTracker.TurnSequence);
                return;
            }
            if (allUnits == null || allUnits.Count == 0)
            {
                _latestLogicalThreatMonsters.Clear();
                _latestThreatRosterIncomplete = true;
                ResetAbsenceCountersOnIndeterminateRoster();
                _syncDirtyTracker.RecordUnavailableSnapshot(
                    curLayoutGen,
                    _appliedStateRevision,
                    _roundTracker.EffectiveActiveActorId,
                    _roundTracker.LastObservedRound,
                    _roundTracker.TurnSequence);
                return;
            }
            snapshotValid = true;
            _snapshotArrowReadsByMonster.Clear();

            DrainEventQueues();
            RefreshV12SnapshotState(battle, _lastCapturedLandManager as LandManager, board);

            // Use ONE consistent accepted turn & round observation throughout the snapshot (no second round read!).
            long curActorId = _roundTracker.EffectiveActiveActorId;
            int turnSeq = _roundTracker.TurnSequence;
            int acceptedRound = _roundTracker.LastObservedRound;
            int curUnityFrame = UnityTime.FrameCount;
            bool allowAbsenceIncrementThisSample = (curUnityFrame != _lastAbsenceStepFrame);
            _lastAbsenceStepFrame = curUnityFrame;

            // Opt #3: Reuse main-thread scratch collections across 120ms syncs (cleared on teardown).
            var playerPositions = _snapPlayerPositionsBuf; playerPositions.Clear();
            var heroIdToPlayerId = _snapHeroIdToPlayerIdBuf; heroIdToPlayerId.Clear();
            var seenPlayerIds = _snapSeenPlayerIdsBuf; seenPlayerIds.Clear();
            var presentUnitIds = _snapPresentUnitIdsBuf; presentUnitIds.Clear();
            var rosterAliveIds = _snapRosterAliveIdsBuf; rosterAliveIds.Clear();
            var explicitDeadMonsterIds = _snapExplicitDeadMonsterIdsBuf; explicitDeadMonsterIds.Clear();
            _snapTrueCulpritIds.Clear();
            bool rosterAuthoritative = true;
            bool heroesReadable = true;
            bool allLivingHeroPositionsConfirmed = true;
            var allSeenUnitIds = _snapAllSeenUnitIdsBuf; allSeenUnitIds.Clear();
            var conflictingUnitIds = _snapConflictingUnitIdsBuf; conflictingUnitIds.Clear();

            // FIRST pass: shared roster-identity scan BEFORE reconnect comparison so duplicate/conflicting IDs
            // NEVER trigger a full-room reconnect reset, and cache guarded (Pd, UnitId, CharType) entries once!
            ScanRosterIdentities(allUnits, allSeenUnitIds, conflictingUnitIds, out bool anyInvalidUnitEntry);
            foreach (long seenId in allSeenUnitIds) presentUnitIds.Add(seenId);
            if (anyInvalidUnitEntry || conflictingUnitIds.Count > 0)
            {
                rosterAuthoritative = false;
                heroesReadable = false;
            }

            _rosterEntriesBuf.Clear();
            _reconcileBuf.Clear();
            for (int i = 0; i < allUnits.Count; i++)
            {
                var pd = allUnits[i];
                if (pd == null || pd.player == null) continue;
                long uid;
                try { uid = pd.player.Id; }
                catch { rosterAuthoritative = false; heroesReadable = false; continue; }
                if (uid <= 0 || conflictingUnitIds.Contains(uid)) continue;
                CharacterType cType;
                object heroRef;
                try
                {
                    cType = pd.characterType;
                    heroRef = pd.player.Hero;
                }
                catch { rosterAuthoritative = false; heroesReadable = false; continue; }
                if (cType == CharacterType.None)
                {
                    rosterAuthoritative = false;
                    heroesReadable = false;
                    continue;
                }
                AddRosterEntry(pd, uid, cType, heroRef, presentUnitIds, ref confirmedAbsentHeroIds);
            }

            // Do NOT treat Round 1 as proof of a witnessed full snapshot (enabling mid-Round-1 after a move
            // must still use the unwitnessed late-enable fallback!).
            _reconnectReconciler.Reconcile(_reconcileBuf, _replacedUnitIdsBuf, _spawnReplacedUnitIdsBuf, out bool triggerReconnectReset, out bool shouldReseedRoundTracker);
            if (_replacedUnitIdsBuf.Count > 0) ReconcileLiveIncarnations();
            if (triggerReconnectReset)
            {
                // D4-H2: Establish the exact same published sequence boundary and replacement Hero map
                // in the secondary SyncAndSnapshot reconciliation path as in ObserveTurnBoundary!
                long inferredBoundarySeq = CurrentPublishedEventSeq();
                _inferredReplacementHeroRefByUnit.Clear();
                _inferredAmbiguousReseedUnits.Clear();
                for (int ri = 0; ri < _reconcileBuf.Count; ri++)
                {
                    var item = _reconcileBuf[ri];
                    if (item.UnitId > 0 && item.HeroRef != null)
                        _inferredReplacementHeroRefByUnit[item.UnitId] = new WeakReference(item.HeroRef);
                }
                ResetOccurrenceScopedStateOnFullSnapshot(inferredBoundarySeq, isInferredReconnect: true);
            }
            _replacedUnitIdsThisSample.Clear();
            foreach (long rId in _pendingReplacedUnitIdsForSnapshot) _replacedUnitIdsThisSample.Add(rId);
            _pendingReplacedUnitIdsForSnapshot.Clear();
            for (int i = 0; i < _replacedUnitIdsBuf.Count; i++) _replacedUnitIdsThisSample.Add(_replacedUnitIdsBuf[i]);

            _spawnReplacedUnitIdsThisSample.Clear();
            foreach (long sId in _pendingSpawnReplacedUnitIdsForSnapshot) _spawnReplacedUnitIdsThisSample.Add(sId);
            _pendingSpawnReplacedUnitIdsForSnapshot.Clear();
            for (int i = 0; i < _spawnReplacedUnitIdsBuf.Count; i++) _spawnReplacedUnitIdsThisSample.Add(_spawnReplacedUnitIdsBuf[i]);

            // Reopen incarnation event gates closed BEFORE a full snapshot once the authoritative replacement
            // reference is confirmed (preserving pre-snapshot cutoffs and honoring any post-snapshot Disappear!).
            foreach (long rId in _replacedUnitIdsThisSample)
            {
                if (!_presenceLedger.IsMarkedDisappeared(rId))
                {
                    _incarnationGate.ReopenFromFullSnapshot(rId, _lastFullSnapshotResetSeq);
                }
            }
            if (_hasSeenFreshFullSnapshot && _lastFullSnapshotResetSeq > 0)
            {
                for (int i = 0; i < _rosterEntriesBuf.Count; i++)
                {
                    long uid = _rosterEntriesBuf[i].UnitId;
                    if (!_presenceLedger.IsMarkedDisappeared(uid) && !_reconnectReconciler.IsAwaitingReplacement(uid))
                    {
                        _incarnationGate.ReopenFromFullSnapshot(uid, _lastFullSnapshotResetSeq);
                    }
                }
            }

            bool doReseedRoundTracker = shouldReseedRoundTracker || _pendingReseedRoundTracker;
            _pendingReseedRoundTracker = false;
            var reseededActionEndThisSample = _snapReseededActionEndBuf; reseededActionEndThisSample.Clear();
            if (doReseedRoundTracker)
            {
                _hasSeenFreshFullSnapshot = true;
                var reseedEntries = new List<(long MonsterId, bool ActionEnd)>(8);
                for (int i = 0; i < _rosterEntriesBuf.Count; i++)
                {
                    var entry = _rosterEntriesBuf[i];
                    if (entry.CharType != CharacterType.Monster || !_replacedUnitIdsThisSample.Contains(entry.UnitId)) continue;
                    var ae = SafeActionEnd(entry.Pd);
                    if (ae.HasValue)
                    {
                        reseedEntries.Add((entry.UnitId, ae.Value));
                        reseededActionEndThisSample.Add(entry.UnitId);
                        if (_memories.TryGetValue(entry.UnitId, out var rMem)) rMem.PendingActionEndSeed = false;
                    }
                    else if (_memories.TryGetValue(entry.UnitId, out var rMem))
                    {
                        rMem.PendingActionEndSeed = true;
                    }
                }
                int boundaryRound = (_hasSnapshotBoundary && _lastSnapshotBoundaryRound >= 0) ? _lastSnapshotBoundaryRound : acceptedRound;
                int boundaryTurn = _hasSnapshotBoundary ? _lastSnapshotBoundaryTurnSeq : turnSeq;
                _roundTracker.ReseedFromSnapshotBoundary(boundaryRound, boundaryTurn, reseedEntries);
            }
            int curSnapshotGen = _rosterSnapshotGeneration;

            // Arrival Pre-Pass: synchronize ALL active 1096 skill-move bundles with client ActionLogic._MoveAttrDict
            // (or visual arrival / StopMove fallback) BEFORE projecting ANY hero or monster so cross-unit Disappear
            // or lethal HP never publishes a ghost or double-subtracts!
            double snapNowSec = MonotonicSeconds();
            var arrivalSuspendedWardenIds = _snapArrivalSuspendedWardenIdsBuf; arrivalSuspendedWardenIds.Clear();
            if (_skillMoveBundles.Count > 0)
            {
                SyncDeferredSkillMoveBundlesWithClient(curLayoutGen);
                if (_skillMoveBundles.Count > 0)
                {
                    for (int i = 0; i < _rosterEntriesBuf.Count; i++)
                    {
                        var entry = _rosterEntriesBuf[i];
                        if (_presenceLedger.IsMarkedDisappeared(entry.UnitId)) continue;
                        int visLand = ReadUnitLandIdVerified(entry.Pd, out bool fromVis);
                        if (!fromVis || visLand < 0 || !board.Contains(visLand)) continue;

                        if (entry.CharType == CharacterType.Monster)
                        {
                            if (_memories.TryGetValue(entry.UnitId, out var mPrev) &&
                                mPrev.HasBeenObservedOnBoard &&
                                mPrev.LastVisualLandId >= 0 &&
                                mPrev.LastVisualLandId != visLand)
                            {
                                SyncDeferredSkillMoveBundlesWithClient(curLayoutGen, entry.UnitId, visLand);
                            }
                        }
                        else if (entry.CharType == CharacterType.Hero)
                        {
                            if (_lastHeroVisualLandForArrival.TryGetValue(entry.UnitId, out int prevHeroLand) &&
                                prevHeroLand >= 0 &&
                                prevHeroLand != visLand)
                            {
                                SyncDeferredSkillMoveBundlesWithClient(curLayoutGen, entry.UnitId, visLand);
                            }
                        }
                    }
                }
            }
            for (int i = 0; i < _rosterEntriesBuf.Count; i++)
            {
                var entry = _rosterEntriesBuf[i];
                if (entry.CharType == CharacterType.Monster)
                    ReconcileWardenPhaseTwoHp(entry.UnitId, entry.Pd);
                if (entry.CharType != CharacterType.Hero) continue;
                int visLand = ReadUnitLandIdVerified(entry.Pd, out bool fromVis);
                if (fromVis && visLand >= 0 && board.Contains(visLand))
                {
                    _lastHeroVisualLandForArrival[entry.UnitId] = visLand;
                }
            }
            ResolveArrivalLethals(snapNowSec, explicitDeadMonsterIds, arrivalSuspendedWardenIds);

            long preProjectionRevision = _appliedStateRevision;
            long hpBaselineObservedSeq = _lastDrainedPresenceSeq;

            for (int i = 0; i < _rosterEntriesBuf.Count; i++)
            {
                var entry = _rosterEntriesBuf[i];
                if (entry.CharType != CharacterType.Hero) continue;
                var pd = entry.Pd;
                long uid = entry.UnitId;
                {
                    seenPlayerIds.Add(uid);

                    // Every positive hero sighting immediately clears its departure miss counter,
                    // even if another unit on this frame is temporarily unreadable.
                    _missingHeroAuthoritativeFrames.Remove(uid);

                    // Check replacement status BEFORE recording HP baseline or publishing liveness so an outgoing
                    // zero-HP Hero can NEVER erase virtual edits or seed the replacement's HP delta baseline!
                    if (_reconnectReconciler.IsAwaitingReplacement(uid))
                    {
                        heroesReadable = false;
                        rosterAuthoritative = false;
                        if (suspendedReplacementHeroIds == null) suspendedReplacementHeroIds = new List<long>(4);
                        if (!suspendedReplacementHeroIds.Contains(uid)) suspendedReplacementHeroIds.Add(uid);
                        continue;
                    }

                    if (!IsHeroConfirmedLethalByEvent(uid, pd))
                    {
                        SafeHp(pd, out int liveHeroHp, out int liveHeroMaxHp, out bool liveHeroHasHp, out _);
                        if (liveHeroHasHp && (liveHeroHp > 0 || liveHeroMaxHp > 0))
                        {
                            _observedHpBaselineByUnit[uid] = (liveHeroHp, liveHeroMaxHp, hpBaselineObservedSeq);
                        }
                    }

                    var tp = BuildTrackedPlayer(pd, board, settings, out bool isTrueCulprit, out bool livenessConfirmed, out bool posConfirmedOnLayout);
                    if (isTrueCulprit) _snapTrueCulpritIds.Add(uid);
                    if (!livenessConfirmed)
                    {
                        heroesReadable = false;
                        rosterAuthoritative = false;
                    }
                    if (tp != null)
                    {
                        players.Add(tp);
                        if (tp.LandId >= 0 && !tp.IsPresenceQuarantined && !tp.IsConfirmedAbsent) playerPositions[tp.PlayerId] = tp.LandId;
                        if (tp.IsAlive && !tp.IsPresenceQuarantined && !tp.IsConfirmedAbsent && (!posConfirmedOnLayout || !board.Contains(tp.LandId)))
                        {
                            allLivingHeroPositionsConfirmed = false;
                        }
                        try { if (Players.IsSelf(tp.PlayerId)) _localPlayerId = tp.PlayerId; } catch { }
                        int pHeroId = SafeHeroId(pd);
                        if (pHeroId > 0 && tp.IsAlive && !tp.IsPresenceQuarantined && !tp.IsConfirmedAbsent && !heroIdToPlayerId.ContainsKey(pHeroId))
                            heroIdToPlayerId[pHeroId] = tp.PlayerId;
                    }
                    else
                    {
                        heroesReadable = false;
                        rosterAuthoritative = false;
                    }
                }
            }

            // Publish ALL confirmed disappearances from _presenceLedger (including heroes first seen on a
            // partial roster frame before _knownPlayerIds absorbed them!) AND any awaiting-replacement heroes
            // so partial/conflicting frames immediately clear disappeared heroes and suspend replacing heroes!
            if (_presenceLedger.DisappearedCount > 0)
            {
                if (confirmedAbsentHeroIds == null) confirmedAbsentHeroIds = new List<long>(_presenceLedger.DisappearedCount);
                _presenceLedger.CopyDisappearedUnitIdsInto(confirmedAbsentHeroIds);
                // An absorbed player is untargetable but keeps life and virtual position.
                for (int i = confirmedAbsentHeroIds.Count - 1; i >= 0; i--)
                {
                    long id = confirmedAbsentHeroIds[i];
                    if (!IsAbsorbed(id)) continue;
                    confirmedAbsentHeroIds.RemoveAt(i);
                    if (suspendedReplacementHeroIds == null) suspendedReplacementHeroIds = new List<long>(4);
                    if (!suspendedReplacementHeroIds.Contains(id)) suspendedReplacementHeroIds.Add(id);
                }
            }
            if (_reconnectReconciler.HasAnyAwaitingReplacement)
            {
                if (suspendedReplacementHeroIds == null) suspendedReplacementHeroIds = new List<long>(4);
                _reconnectReconciler.CopyAwaitingReplacementIdsInto(suspendedReplacementHeroIds);
            }
            for (int i = 0; i < players.Count; i++)
            {
                if (players[i] != null && players[i].IsConfirmedAbsent &&
                    (confirmedAbsentHeroIds == null || !confirmedAbsentHeroIds.Contains(players[i].PlayerId)))
                {
                    if (confirmedAbsentHeroIds == null) confirmedAbsentHeroIds = new List<long>(4);
                    confirmedAbsentHeroIds.Add(players[i].PlayerId);
                }
            }

            // Retire genuinely departed heroes after 3 consecutive clean full-roster frames (including when
            // the last hero departs). Gate increments by Unity frame so an immediate same-frame popup sync
            // never double-counts absence!
            if (!heroesReadable)
            {
                _missingHeroAuthoritativeFrames.Clear();
            }
            else if (_knownPlayerIds.Count > 0)
            {
                List<long> departedHeroes = null;
                foreach (long knownPid in _knownPlayerIds)
                {
                    if (seenPlayerIds.Contains(knownPid) || IsAbsorbed(knownPid))
                    {
                        _missingHeroAuthoritativeFrames.Remove(knownPid);
                    }
                    else if (allowAbsenceIncrementThisSample)
                    {
                        _missingHeroAuthoritativeFrames.TryGetValue(knownPid, out int misses);
                        misses++;
                        if (misses >= 3)
                        {
                            if (departedHeroes == null) departedHeroes = new List<long>();
                            departedHeroes.Add(knownPid);
                        }
                        else
                        {
                            _missingHeroAuthoritativeFrames[knownPid] = misses;
                        }
                    }
                }
                if (departedHeroes != null)
                {
                    long departCutoffSeq = hpBaselineObservedSeq;
                    for (int i = 0; i < departedHeroes.Count; i++)
                    {
                        long dep = departedHeroes[i];
                        _knownPlayerIds.Remove(dep);
                        _missingHeroAuthoritativeFrames.Remove(dep);
                        _lastKnownPlayerAlive.Remove(dep);
                        _lastHeroProtoNodeId.Remove(dep);
                        _preLayoutHeroProtoNodeId.Remove(dep);
                        _heroConfirmedOnCurrentLayout.Remove(dep);
                        _heroVisualConfirmedOnCurrentLayout.Remove(dep);
                        ClearUnitIncarnationState(dep);
                        if (departCutoffSeq > 0) _incarnationGate.RecordRetirementCutoff(dep, departCutoffSeq);
                        _reconnectReconciler.OnUnitRemoved(dep);
                    }
                    _knownPlayerCount = _knownPlayerIds.Count;
                }
            }

            bool allKnownPlayersPresent = true;
            foreach (long knownPid in _knownPlayerIds)
            {
                if (!seenPlayerIds.Contains(knownPid))
                {
                    allKnownPlayersPresent = false;
                    break;
                }
            }

            playersAuthoritative = heroesReadable &&
                                   (players.Count > 0 || _knownPlayerCount == 0) &&
                                   players.Count >= _knownPlayerCount &&
                                   allKnownPlayersPresent;

            if (playersAuthoritative)
            {
                foreach (long pid in seenPlayerIds)
                {
                    _knownPlayerIds.Add(pid);
                    _missingHeroAuthoritativeFrames.Remove(pid);
                }
                _knownPlayerCount = _knownPlayerIds.Count;
                _lastAcceptedTrueCulpritIds.Clear();
                _lastAcceptedHeroIdToPlayerId.Clear();
                foreach (var kv in heroIdToPlayerId) _lastAcceptedHeroIdToPlayerId[kv.Key] = kv.Value;

                playerPositionsReady = allLivingHeroPositionsConfirmed && (players.Count > 0 || _knownPlayerCount > 0);
                if (playerPositionsReady && _awaitingPostLayoutHeroConfirmation)
                {
                    _awaitingPostLayoutHeroConfirmation = false;
                }
            }
            else
            {
                if (_knownPlayerCount > 0) rosterAuthoritative = false;
                if (_lastAcceptedHeroIdToPlayerId.Count > 0)
                {
                    foreach (var kv in _lastAcceptedHeroIdToPlayerId)
                    {
                        if (!heroIdToPlayerId.ContainsKey(kv.Key))
                            heroIdToPlayerId[kv.Key] = kv.Value;
                    }
                }
            }

            // Keep partial-frame evidence per player so omitting one hero cannot erase another's mark.
            foreach (long id in _snapTrueCulpritIds) _lastAcceptedTrueCulpritIds.Add(id);
            bool anyPlayerHasTrueCulprit = _lastAcceptedTrueCulpritIds.Count > 0;
            PrepareMonsterNames(
                board,
                explicitDeadMonsterIds,
                arrivalSuspendedWardenIds,
                out var snapshotNameLookup,
                out var quarantinedHiddenIds,
                out var batchSpawnSeq,
                out var batchNameOrd);

            var logicalMonsters = _snapLogicalMonstersBuf;
            logicalMonsters.Clear();
            _snapOnlyReinforcementsBuf.Clear();
            _snapOnlyReinforcementIdsBuf.Clear();
            // D4-M3 / D4-H5: Only mark unresolved skipped monsters for arrival-suspended Wardens here;
            // quarantined hidden IDs are classified ONCE against passive/non-attacker exemptions below!
            bool hasUnresolvedSkippedMonsters = arrivalSuspendedWardenIds.Count > 0;
            for (int i = 0; i < _rosterEntriesBuf.Count; i++)
            {
                var entry = _rosterEntriesBuf[i];
                if (entry.CharType != CharacterType.Monster) continue;
                var pd = entry.Pd;
                long mid = entry.UnitId;
                if (explicitDeadMonsterIds.Contains(mid) || arrivalSuspendedWardenIds.Contains(mid))
                {
                    continue;
                }
                // Strict order: (1) explicit Disappear, (2) confirmed HP death (with non-destructive instant-revive
                // suspension strictly for Library 82016 Phase-1 Warden 1067 passive 7809), (3) presence/quarantine.
                if (_presenceLedger.IsMarkedDisappeared(mid))
                {
                    // Permanent disappearances were retired at the protocol boundary.
                    continue;
                }
                if (IsRetiredLethalMonsterStillSameObject(mid, pd))
                {
                    continue;
                }
                // Gate ALL incarnation-specific reads & death checks on the expected replacement reference for a
                // same-ID 1018 respawn so the outgoing corpse can NEVER retire or initialize its replacement!
                if (_reconnectReconciler.IsAwaitingReplacement(mid))
                {
                    hasUnresolvedSkippedMonsters = true;
                    continue;
                }
                bool isFirstSightingSuspendedWarden = _firstSightingWardenReviveUntilSec.TryGetValue(mid, out var fsPreChk);
                bool isCurrentlySuspendedWarden = (_memories.TryGetValue(mid, out var existingWardenMem) && existingWardenMem.IsZeroHpSuspended) ||
                                                  isFirstSightingSuspendedWarden;
                bool sawZeroLiveHpBeforeCheck =
                    (existingWardenMem != null && existingWardenMem.SawZeroLiveHpDuringSuspension) ||
                    (isFirstSightingSuspendedWarden && fsPreChk.SawZeroLiveHpDuringSuspension);
                if (!TryCheckRosterMonsterAlive(pd, out bool isAlive))
                {
                    rosterAuthoritative = false;
                    continue;
                }
                if (!isAlive || (isCurrentlySuspendedWarden && !HasFreshPositiveHpForRevival(pd, mid, existingWardenMem)))
                {
                    if (!isAlive)
                    {
                        sawZeroLiveHpBeforeCheck = true;
                        if (isCurrentlySuspendedWarden)
                        {
                            if (existingWardenMem != null) existingWardenMem.SawZeroLiveHpDuringSuspension = true;
                            if (_firstSightingWardenReviveUntilSec.TryGetValue(mid, out var fsUpd))
                            {
                                fsUpd.SawZeroLiveHpDuringSuspension = true;
                                _firstSightingWardenReviveUntilSec[mid] = fsUpd;
                            }
                        }
                    }
                    // Do not retire a monster awaiting a 1003 replacement on lagging pre-1003 zero HP!
                    int dyingHeroId = SafeHeroId(pd);
                    SafeHp(pd, out _, out int dyingMaxHp, out _, out _);
                    if (_retiredZeroHpWardenIds.Contains(mid) && existingWardenMem == null) continue;
                    if (EvaluateZeroHpWardenRevive(
                        mid, pd, dyingHeroId, dyingMaxHp, snapNowSec,
                        allowStartTimer: true,
                        allowFirstSighting: true,
                        anyPlayerHasTrueCulprit: anyPlayerHasTrueCulprit))
                    {
                        // Keep memory, SpawnSequence, NameOrdinal, WardenRevealedLatched, round acted state,
                        // pending Place/Combat/Steal, and selection lock intact during the passive-10671101
                        // revive window (including first sightings, D3-M2 / D4-H5) while hiding from rendering!
                        hasUnresolvedSkippedMonsters = true;
                        continue;
                    }
                    RecordExpiredWardenZeroHpRetirement(
                        mid,
                        pd,
                        dyingHeroId,
                        isAlive,
                        isCurrentlySuspendedWarden,
                        sawZeroLiveHpBeforeCheck,
                        hpBaselineObservedSeq);
                    explicitDeadMonsterIds.Add(mid);
                    continue;
                }
                // Confirmed fresh positive HP: clear any Warden zero-HP suspension timer & zero-HP retirement marker
                // BEFORE applying visibility/quarantine filters so a quarantined revival never retains an expired timer!
                ClearWardenSuspensionOnConfirmedPositiveHp(mid, existingWardenMem);

                var animVis = TryGetAnimatorVisibility(pd);
                if (EvaluateMonsterPresence(mid, pd, board, animVis, allowRecordQuarantine: true) != UnitPresenceStatus.Present)
                {
                    // Unknown late-enable / post-reconnect hidden unit (possible pre-absorbed model):
                    // record available HeroId/MonsterType metadata so passive units never trigger false uncertainty (D4-M3).
                    quarantinedHiddenIds.Add(mid);
                    RecordQuarantinedMonsterMetadata(mid, pd);
                    continue;
                }

                rosterAliveIds.Add(mid);
                _quarantinedMonsterMetaByUnit.Remove(mid);
                _retiredMonsterSec.Remove(mid);

                int rawHeroId = SafeHeroId(pd);
                string resolvedName;
                bool nameIsProvisional;
                if (snapshotNameLookup.TryGetValue(mid, out var nt))
                {
                    resolvedName = nt.Name;
                    nameIsProvisional = nt.IsProvisional;
                }
                else
                {
                    resolvedName = ResolveMonsterName(pd, rawHeroId, out nameIsProvisional);
                }
                bool? serverActionEnd = SafeActionEnd(pd);
                object curHeroRef = null;
                try { curHeroRef = pd.player.Hero; } catch { }
                bool awaitingHeroReplacement = _reconnectReconciler.IsAwaitingReplacement(mid);
                bool heroRefReplacedThisSample = _replacedUnitIdsThisSample.Contains(mid);
                bool spawnRefReplacedThisSample = _spawnReplacedUnitIdsThisSample.Contains(mid);
                bool anyRefReplacedThisSample = heroRefReplacedThisSample || spawnRefReplacedThisSample;

                bool isNew = !_memories.TryGetValue(mid, out var mem);
                if (isNew)
                {
                    int nextOrd = (batchNameOrd != null && batchNameOrd.TryGetValue(mid, out int ord))
                        ? ord
                        : AllocateNameOrdinal(resolvedName);
                    int assignedSeq = (batchSpawnSeq != null && batchSpawnSeq.TryGetValue(mid, out int seq))
                        ? seq
                        : _nextSpawnSequence++;
                    mem = new MonsterMemory
                    {
                        SpawnSequence = assignedSeq,
                        NameOrdinal = nextOrd,
                        NameBucket = resolvedName,
                        NameBucketIsProvisional = nameIsProvisional,
                        LastHeroRef = curHeroRef
                    };
                    _memories[mid] = mem;
                    if (!awaitingHeroReplacement &&
                        _roundTracker.IsMonsterPhaseFrozen &&
                        !_expectedFullSnapshotMonsters.ContainsKey(mid) &&
                        !_roundTracker.HasExplicitSpawnClassification(mid))
                    {
                        _snapOnlyReinforcementsBuf.Add((mid, assignedSeq));
                        _snapOnlyReinforcementIdsBuf.Add(mid);
                    }
                    // Only seed frozen Hero.ActionEnd on first observation when NOT awaiting replacement ref
                    // and backed by a fresh snapshot or 1018 spawn!
                    bool fromFreshSnapshotOrSpawn = _hasSeenFreshFullSnapshot || _freshSpawnedMonsterIds.Contains(mid) || spawnRefReplacedThisSample;
                    if (!awaitingHeroReplacement && !reseededActionEndThisSample.Contains(mid) && fromFreshSnapshotOrSpawn)
                    {
                        if (serverActionEnd.HasValue)
                        {
                            if (anyRefReplacedThisSample)
                            {
                                GetReplacementBoundary(mid, heroRefReplacedThisSample, spawnRefReplacedThisSample, acceptedRound, turnSeq, out int bRound, out int bTurn, out _);
                                _roundTracker.ReseedFromSnapshotBoundary(bRound, bTurn, new[] { (mid, serverActionEnd.Value) });
                            }
                            else
                            {
                                _roundTracker.SeedInitialServerActionEnd(mid, serverActionEnd.Value, acceptedRound);
                            }
                            mem.PendingActionEndSeed = false;
                        }
                        else
                        {
                            mem.PendingActionEndSeed = true;
                        }
                    }
                    else if (!awaitingHeroReplacement && !reseededActionEndThisSample.Contains(mid) &&
                             serverActionEnd.HasValue && !serverActionEnd.Value)
                    {
                        // Mid-match attachment without a fresh snapshot/spawn: recording an explicit ActionEnd=false
                        // baseline is always safe (never miscredits acted) and enables live false -> true detection!
                        _roundTracker.ReconcileServerActionEnd(mid, false, acceptedRound);
                        mem.PendingActionEndSeed = false;
                    }
                }
                else
                {
                    mem.ZeroHpSuspendedSinceSec = -1.0;
                    mem.SawZeroLiveHpDuringSuspension = false;
                    mem.MissingAuthoritativeFrames = 0;
                    mem.AbsentFromAuthoritativeSnapshot = false;
                    if (curHeroRef != null) mem.LastHeroRef = curHeroRef;
                    // For a delayed replacement ref arrival or previously unreadable ActionEnd, seed once at the
                    // unit's own replacement boundary (1018 spawn OR 1003 snapshot, honoring turnSeq == 0!).
                    bool fromFreshSnapshotOrSpawn = _hasSeenFreshFullSnapshot || _freshSpawnedMonsterIds.Contains(mid) || spawnRefReplacedThisSample;
                    if (!awaitingHeroReplacement && !reseededActionEndThisSample.Contains(mid) &&
                        (anyRefReplacedThisSample || mem.PendingActionEndSeed) &&
                        fromFreshSnapshotOrSpawn)
                    {
                        if (serverActionEnd.HasValue)
                        {
                            GetReplacementBoundary(mid, heroRefReplacedThisSample, spawnRefReplacedThisSample, acceptedRound, turnSeq, out int bRound, out int bTurn, out _);
                            _roundTracker.ReseedFromSnapshotBoundary(bRound, bTurn, new[] { (mid, serverActionEnd.Value) });
                            mem.PendingActionEndSeed = false;
                        }
                        else
                        {
                            mem.PendingActionEndSeed = true;
                        }
                    }
                    else if (!awaitingHeroReplacement && !reseededActionEndThisSample.Contains(mid) &&
                             serverActionEnd.HasValue && !mem.PendingActionEndSeed)
                    {
                        // Reconcile live Hero.ActionEnd updates (e.g. false -> true when the final active monster
                        // finishes before a closing deployment) while preserving carried-stale-true and round guards.
                        if (fromFreshSnapshotOrSpawn || !serverActionEnd.Value ||
                            _roundTracker.HasObservedServerActionEndFalseInCurrentRound(mid))
                        {
                            _roundTracker.ReconcileServerActionEnd(mid, serverActionEnd.Value, acceptedRound);
                        }
                    }
                }

                // Seed frozen Hero.IsLaunchFight strictly once per replacement Hero reference (never from a lagging
                // pre-1003 Hero object!) while preserving later turn events.
                bool alreadySeededThisHeroRef = curHeroRef != null && ReferenceEquals(mem.LastSeededHeroRef, curHeroRef);
                bool shouldSeedFrozenHeroFields = !awaitingHeroReplacement && !alreadySeededThisHeroRef &&
                    (anyRefReplacedThisSample ||
                     ((isNew || mem.LastSeededHeroRef == null) && (_hasSeenFreshFullSnapshot || _freshSpawnedMonsterIds.Contains(mid) || spawnRefReplacedThisSample)));
                if (shouldSeedFrozenHeroFields)
                {
                    mem.LastObservedSnapshotGen = curSnapshotGen;
                    GetReplacementBoundary(mid, heroRefReplacedThisSample, spawnRefReplacedThisSample, acceptedRound, turnSeq, out _, out int lfBoundaryTurn, out _);
                    if (!anyRefReplacedThisSample && !_hasSnapshotBoundary &&
                        (!_lastExplicitSpawnByUnit.TryGetValue(mid, out var lfSpFp) || lfSpFp.Retired))
                        lfBoundaryTurn = turnSeq;
                    mem.LaunchFightGuard.SeedFromFreshSnapshot(curSnapshotGen, lfBoundaryTurn, SafeIsLaunchFight(pd), curActorId == mid && lfBoundaryTurn == turnSeq);
                    if (mem.LaunchFightGuard.IsSeededLaunchFightActive(turnSeq))
                        mem.Encounter.Record(turnSeq, 0, curLayoutGen, mem.MoveSequence, -1, false);
                }

                int heroId = rawHeroId > 0 ? rawHeroId : mem.LastHeroId;
                if (!awaitingHeroReplacement && heroId > 0)
                {
                    int liveMIdx = 0;
                    int liveUNum = 0;
                    try
                    {
                        var hObj = pd.player.Hero;
                        if (hObj != null)
                        {
                            liveMIdx = hObj.MonsterIndex;
                            liveUNum = hObj.UniqueNum;
                        }
                    }
                    catch { }
                    if (!_lastMonsterIncarnationByUnit.TryGetValue(mid, out var prevLiveInc))
                    {
                        _lastMonsterIncarnationByUnit[mid] = (heroId, liveMIdx, liveUNum);
                    }
                    else if ((prevLiveInc.HeroId <= 0 && heroId > 0) ||
                             (prevLiveInc.MonsterIndex <= 0 && liveMIdx > 0) ||
                             (prevLiveInc.UniqueNum <= 0 && liveUNum > 0))
                    {
                        _lastMonsterIncarnationByUnit[mid] = (
                            prevLiveInc.HeroId > 0 ? prevLiveInc.HeroId : heroId,
                            prevLiveInc.MonsterIndex > 0 ? prevLiveInc.MonsterIndex : liveMIdx,
                            prevLiveInc.UniqueNum > 0 ? prevLiveInc.UniqueNum : liveUNum);
                    }
                }
                // Publish the accepted authoritative NameBucket so a resolved name never reverts to a nickname.
                string monsterName = !string.IsNullOrEmpty(mem.NameBucket) ? mem.NameBucket : resolvedName;

                int landId = ReadUnitLandIdVerified(pd, out bool landFromVisual);
                if (!landFromVisual) landId = ResolveMonsterLandAfterWalk(mid, landId, curLayoutGen);
                int serverNodeId = SafeRoomPlayerNodeId(pd);
                bool onBoard = board.Contains(landId);
                var chForFacing = pd.CharacterInst;
                bool hasLiveChar = UnityObject.IsAlive(chForFacing);
                bool visualConfirmed = landFromVisual && hasLiveChar;
                if (onBoard && _lastExplicitSpawnByUnit.TryGetValue(mid, out var spFp) && !spFp.Retired)
                {
                    bool fpChanged = false;
                    if (!spFp.ObservedOnBoard)
                    {
                        spFp.ObservedOnBoard = true;
                        fpChanged = true;
                    }
                    if (!awaitingHeroReplacement && curHeroRef != null &&
                        (!spFp.HasBoundHeroRef || spFp.BoundHeroRef == null || !ReferenceEquals(spFp.BoundHeroRef.Target, curHeroRef)))
                    {
                        spFp.BoundHeroRef = new WeakReference(curHeroRef);
                        spFp.HasBoundHeroRef = true;
                        fpChanged = true;
                    }
                    if (fpChanged) _lastExplicitSpawnByUnit[mid] = spFp;
                }
                // Visibility is recorded strictly through EvaluateMonsterPresence (gated on !awaitingReplacement
                // and keyed to (HeroRef, CharRef, SnapshotGen)) so an outgoing visible Hero can never leak visibility!

                bool isFirstBoardObs = !mem.HasBeenObservedOnBoard || mem.LastLandId < 0;
                bool isFreshSnapshotRebaseline = !isNew && !isFirstBoardObs && mem.AwaitingFreshSnapshotBaseline && !awaitingHeroReplacement && onBoard;
                bool isBaselineObservation = isFirstBoardObs || isFreshSnapshotRebaseline;
                bool isFirstVisualObs = !isBaselineObservation && visualConfirmed && mem.LastVisualLandId < 0;
                bool isTileMove = !isBaselineObservation && !isFirstVisualObs && visualConfirmed && mem.LastVisualLandId != landId;

                int liveArrowCount = 0;
                VisualArrowReadStatus arrowReadStatus = VisualArrowReadStatus.Unreadable;
                int firstArrowInstanceId = 0;
                // Only sample live walk-direction arrows & visual fromLandId when standLand is verified on current LandManager!
                int[] liveVisualArrows = (onBoard && visualConfirmed)
                    ? TryReadLiveWalkDirectionArrows(board, chForFacing, landId, mid, out liveArrowCount, out arrowReadStatus, out firstArrowInstanceId)
                    : null;
                int rawBackNodeId = onBoard ? SafeRoomPlayerBackNodeId(pd) : -1;
                int rawFromLandId = onBoard
                    ? (visualConfirmed ? SafeFromLandId(pd) : rawBackNodeId)
                    : -1;
                int nextStandLandId = (onBoard && visualConfirmed) ? TryReadNextStandLandId(chForFacing) : -1;

                // Resolve movement provenance (off-turn / non-adjacent skill displacement vs normal walk) AND
                // independent zero-predecessor corroboration BEFORE peeking relocations or running ResolveZeroSentinelOnce!
                bool isSuspectedNonWalkTileMove = false;
                if (onBoard && isTileMove)
                {
                    int prevMoveLand = mem.LastVisualLandId;
                    bool confirmedOffTurnMove = curActorId > 0 && curActorId != mid;
                    bool movedNonAdjacentlyMove = prevMoveLand >= 0 && !board.IsValidNeighbor(prevMoveLand, landId);
                    bool recentActiveWalkMove = curActorId == mid &&
                                                _lastWalkEventSecByUnit.TryGetValue(mid, out double walkSec) &&
                                                (snapNowSec - walkSec) <= 2.0;
                    isSuspectedNonWalkTileMove = confirmedOffTurnMove || (movedNonAdjacentlyMove && !recentActiveWalkMove) || mem.AwaitingFreshSnapshotBaseline;
                }

                // Expire invalid/superseded Pursuit records BEFORE checking historical arrow completion or peeking!
                PrunePendingPursuitIfInvalid(mid, board, curLayoutGen);
                bool hasAnyPendingReloc = _pendingPlaceByMonster.ContainsKey(mid) || _pendingPursuitByMonster.ContainsKey(mid);
                bool sameOccurrenceArrowCompleteBeforePeek = !isBaselineObservation && !isTileMove &&
                    mem.ArrowLoad.IsCurrentRequestCompleteForSentinel(
                        curLayoutGen, landId, rawFromLandId, mem.FacingOccurrenceEpoch, chForFacing,
                        arrowReadStatus, firstArrowInstanceId, hasPendingRelocation: hasAnyPendingReloc);
                bool zeroIndependentlyCorroborated = false;
                if (onBoard && rawFromLandId == 0)
                {
                    bool visExcludesZero = liveVisualArrows != null && liveVisualArrows.Length > 0 && Array.IndexOf(liveVisualArrows, 0) < 0;
                    zeroIndependentlyCorroborated =
                        rawBackNodeId == 0 ||
                        (nextStandLandId >= 0 && nextStandLandId != landId && board.IsValidNeighbor(landId, nextStandLandId)) ||
                        (!isSuspectedNonWalkTileMove && isTileMove && mem.LastVisualLandId == 0 && board.IsValidNeighbor(0, landId)) ||
                        (!isTileMove && !isBaselineObservation && mem.ArrivedByNormalWalk && mem.LastFromLandId == 0) ||
                        (sameOccurrenceArrowCompleteBeforePeek && board.IsValidNeighbor(landId, 0) && visExcludesZero);
                }

                // Select ONE eligible relocation record (Place vs Pursuit ordered by unified EventSeq) and carry
                // that EXACT selected record + corroboration into consumption so peek and consume never disagree!
                SkillDisplacementRecord eligiblePlacePeek = null;
                PendingPursuitRecord eligiblePursuitPeek = null;
                if (onBoard)
                {
                    int peekOldLand = isTileMove ? mem.LastVisualLandId : (isBaselineObservation || isFirstVisualObs ? rawFromLandId : mem.LastVisualLandId);
                    TryFindEligiblePlaceMatch(
                        board, mid, peekOldLand, landId,
                        rawFromLandId,
                        zeroIndependentlyCorroborated,
                        serverNodeId,
                        leftPreviousTile: isTileMove,
                        isInitialBoardObservation: isBaselineObservation || isFirstVisualObs,
                        curLayoutGen,
                        null,
                        out _,
                        out eligiblePlacePeek);
                    long minPursuitSeqPeek = isTileMove ? 0 : mem.LastAppliedFacingEventSeq;
                    TrySelectEligiblePursuitForTile(board, mid, landId, curLayoutGen, out eligiblePursuitPeek, minFacingEventSeq: minPursuitSeqPeek);
                }

                bool walkedSinceSnap = _observedWalkSinceSnapshotIds.Contains(mid);
                bool hasWitnessedFreshProtocol =
                    isFreshSnapshotRebaseline ||
                    spawnRefReplacedThisSample ||
                    (_freshSpawnedMonsterIds.Contains(mid) && !walkedSinceSnap) ||
                    (_hasSeenFreshFullSnapshot && !awaitingHeroReplacement && !walkedSinceSnap && (heroRefReplacedThisSample || isNew));
                int[] knownUpdateLandExplicitForTile = (!isTileMove && !isFreshSnapshotRebaseline && mem.ExplicitFrontLandId == landId && mem.ExplicitFrontFromUpdateLand)
                    ? mem.ExplicitFrontNodeIds
                    : null;
                int effectiveBackForSentinel = rawBackNodeId;
                bool placeCanMutateFacingPeek = eligiblePlacePeek != null && (isTileMove || eligiblePlacePeek.EffectiveOrderSeq >= mem.LastAppliedFacingEventSeq);
                bool pursuitCanMutateFacingPeek = eligiblePursuitPeek != null && (isTileMove || eligiblePursuitPeek.EventSeq >= mem.LastAppliedFacingEventSeq);
                bool hasEligibleReloc = eligiblePlacePeek != null || eligiblePursuitPeek != null;
                if (placeCanMutateFacingPeek || pursuitCanMutateFacingPeek)
                {
                    bool pursuitWinsPeek = pursuitCanMutateFacingPeek &&
                                           (!placeCanMutateFacingPeek || eligiblePursuitPeek.EventSeq >= eligiblePlacePeek.EffectiveOrderSeq);
                    if (pursuitWinsPeek)
                    {
                        knownUpdateLandExplicitForTile = (eligiblePursuitPeek.FrontNodeIds != null && eligiblePursuitPeek.FrontNodeIds.Length > 0)
                            ? eligiblePursuitPeek.FrontNodeIds
                            : null;
                        // Unconditionally use the winning packet's BackLandId (including explicit -1) instead of
                        // inheriting an older snapshot's 0!
                        effectiveBackForSentinel = eligiblePursuitPeek.BackLandId;
                    }
                    else if (placeCanMutateFacingPeek)
                    {
                        knownUpdateLandExplicitForTile = (eligiblePlacePeek.FrontNodeIds != null && eligiblePlacePeek.FrontNodeIds.Length > 0)
                            ? eligiblePlacePeek.FrontNodeIds
                            : null;
                        effectiveBackForSentinel = eligiblePlacePeek.BackLandId;
                    }
                }
                else if (onBoard && isBaselineObservation && hasWitnessedFreshProtocol)
                {
                    if (serverNodeId == landId)
                    {
                        int[] firstRawProto = SafeRawProtocolFrontNodeIds(pd);
                        if (firstRawProto.Length > 0) knownUpdateLandExplicitForTile = firstRawProto;
                    }
                    if ((knownUpdateLandExplicitForTile == null || knownUpdateLandExplicitForTile.Length == 0) &&
                        _lastExplicitSpawnByUnit.TryGetValue(mid, out var initSpFp) &&
                        !initSpFp.Retired &&
                        initSpFp.NodeId == landId &&
                        initSpFp.FrontNodeIds != null &&
                        initSpFp.FrontNodeIds.Length > 0)
                    {
                        knownUpdateLandExplicitForTile = initSpFp.FrontNodeIds;
                        effectiveBackForSentinel = initSpFp.BackId;
                    }
                }

                // Classify movement provenance (normal walk vs relocation) AND exact current-request arrow completeness
                // BEFORE ResolveZeroSentinelOnce (rejecting replaced arrow instance IDs, mismatched fromLandId, and pending relocations!).
                bool effectiveNormalWalkForSentinel = isTileMove
                    ? (!hasEligibleReloc && !isSuspectedNonWalkTileMove)
                    : (mem.ArrivedByNormalWalk && !mem.AwaitingFreshSnapshotBaseline && !hasEligibleReloc);
                bool sameOccurrenceArrowComplete = !isBaselineObservation && !isTileMove &&
                    mem.ArrowLoad.IsCurrentRequestCompleteForSentinel(
                        curLayoutGen,
                        landId,
                        rawFromLandId,
                        mem.FacingOccurrenceEpoch,
                        chForFacing,
                        arrowReadStatus,
                        firstArrowInstanceId,
                        hasPendingRelocation: hasEligibleReloc);
                bool exactMatchesExplicitForSentinel = knownUpdateLandExplicitForTile != null &&
                    knownUpdateLandExplicitForTile.Length > 0 &&
                    LiveFacingResolver.AreExactSameExitSet(board, landId, liveVisualArrows, knownUpdateLandExplicitForTile);
                bool visualArrowsCompleteForSentinel = liveVisualArrows != null && liveVisualArrows.Length > 0 &&
                    (exactMatchesExplicitForSentinel ||
                     sameOccurrenceArrowComplete ||
                     ((knownUpdateLandExplicitForTile == null || knownUpdateLandExplicitForTile.Length == 0) && effectiveNormalWalkForSentinel));

                bool contradictsStaleFullFront = false;
                int effectiveRawFrom = onBoard
                    ? LiveFacingResolver.ResolveZeroSentinelOnce(
                        board,
                        landId,
                        rawFromLandId,
                        effectiveBackForSentinel,
                        nextStandLandId,
                        liveVisualArrows,
                        visualArrowsCompleteForSentinel,
                        knownUpdateLandExplicitForTile,
                        effectiveNormalWalkForSentinel,
                        out _,
                        out contradictsStaleFullFront)
                    : rawFromLandId;
                if (contradictsStaleFullFront && mem.ExplicitFrontLandId == landId)
                {
                    // Live complete arrows excluded tile 0 while retaining genuine predecessor 0 -> drop stale full-front set!
                    mem.ExplicitFrontNodeIds = null;
                    mem.ExplicitFrontLandId = -1;
                    mem.ExplicitFrontFromLandId = -1;
                    mem.ExplicitFrontFromUpdateLand = false;
                    mem.HasPendingExpectedFrom = false;
                    mem.PendingExpectedCoversAll = false;
                    mem.PendingExpectedIsPursuit = false;
                    mem.PendingExpectedVisualFromLandId = -1;
                }

                LiveFacingResolver.SanitizeInFlightMovement(
                    board,
                    landId,
                    effectiveRawFrom,
                    nextStandLandId,
                    mem.LastLandId,
                    mem.LastFromLandId,
                    out int fromLandId,
                    out int[] inFlightFrontOverride,
                    out bool isInFlightSelfLoop);
                bool? knownThiefOpt = TryReadMonsterIsThief(pd);
                bool? knownAggOpt = TryReadIsNormalAggressive(pd);
                int? knownWeightOpt = TryReadActionWeight(pd);
                bool isThief = knownThiefOpt.HasValue ? knownThiefOpt.Value : (mem.HasConfirmedClassification ? mem.LastIsThief : false);
                bool isNormalAggressive = knownAggOpt.HasValue ? knownAggOpt.Value : (mem.HasConfirmedClassification ? mem.LastIsNormalAggressive : true);
                int actionWeight = (knownWeightOpt.HasValue && knownWeightOpt.Value > 0)
                    ? knownWeightOpt.Value
                    : (mem.HasConfirmedActionWeight ? mem.LastActionWeight : 0);
                bool movedSinceLastSnapshot = false;
                int[] frontIds = Array.Empty<int>();
                PruneExpiredHeuristicClaims(mem, snapNowSec, curLayoutGen);

                if (onBoard)
                {
                    if (isBaselineObservation)
                    {
                        bool firstOnBoard = !mem.HasBeenObservedOnBoard;
                        mem.HasBeenObservedOnBoard = true;
                        mem.AwaitingFreshSnapshotBaseline = false;
                        mem.ArrivedByNormalWalk = false;
                        if (isFreshSnapshotRebaseline)
                        {
                            mem.JustSpawnedOnFork = false;
                            mem.JustFoughtOnFork = false;
                            mem.CombatForkLandId = -1;
                            mem.SkillMoveKind = SkillMoveKind.None;
                            mem.SkillMoveFromHeuristic = false;
                            mem.HeuristicSkillCast = null;
                            mem.UnmatchedOffTurnMoveSeq = -1;
                            mem.SkillMoveLandId = -1;
                            mem.SkillMovePushDirId = -1;
                            mem.SkillMovePushFromId = -1;
                        }
                        int[] rawProtoFront = SafeRawProtocolFrontNodeIds(pd);
                        int effectiveProtoNodeId = serverNodeId;
                        // Retain the 1018 spawn packet's destination and fronts if RoomPlayer.FrontIds lags or is empty!
                        if ((rawProtoFront.Length == 0 || serverNodeId != landId) &&
                            _lastExplicitSpawnByUnit.TryGetValue(mid, out var spawnProtoFp) &&
                            !spawnProtoFp.Retired &&
                            spawnProtoFp.NodeId == landId &&
                            spawnProtoFp.FrontNodeIds != null &&
                            spawnProtoFp.FrontNodeIds.Length > 0)
                        {
                            rawProtoFront = spawnProtoFp.FrontNodeIds;
                            effectiveProtoNodeId = spawnProtoFp.NodeId;
                        }
                        int[] initialExplicitFront = null;
                        bool explicitFromWitnessedProtocol = false;
                        if (hasWitnessedFreshProtocol)
                        {
                            initialExplicitFront = LiveFacingResolver.TryAcceptInitialProtocolFrontIds(
                                board, landId, effectiveProtoNodeId, fromLandId, rawProtoFront, liveVisualArrows);
                            explicitFromWitnessedProtocol = initialExplicitFront != null;
                        }
                        else if (liveVisualArrows == null || liveVisualArrows.Length == 0)
                        {
                            // Unwitnessed late-enable sighting with empty arrows: only accept a consistent strict
                            // restricted front as provisional fallback without locking out live arrows!
                            int[] cand = LiveFacingResolver.TryAcceptInitialProtocolFrontIds(
                                board, landId, effectiveProtoNodeId, fromLandId, rawProtoFront, liveVisualArrows);
                            if (cand != null && cand.Length > 0 && cand.Length < board.GetValidNeighbors(landId).Count)
                            {
                                initialExplicitFront = cand;
                            }
                        }
                        mem.LastLandId = landId;
                        if (visualConfirmed) mem.LastVisualLandId = landId;
                        mem.LastFromLandId = fromLandId;
                        mem.ExplicitFrontNodeIds = initialExplicitFront;
                        mem.ExplicitFrontLandId = initialExplicitFront != null ? landId : -1;
                        mem.ExplicitFrontFromLandId = initialExplicitFront != null ? fromLandId : -1;
                        mem.ExplicitFrontFromUpdateLand = explicitFromWitnessedProtocol;
                        mem.HasPendingExpectedFrom = false;
                        mem.PendingExpectedCoversAll = false;
                        mem.PendingExpectedVisualFromLandId = -1;
                        mem.FacingOccurrenceEpoch++;
                        mem.ArrowLoad.Reset();

                        ExactPlaceLookup initPlace = ExactPlaceLookup.NotFound;
                        bool initConsumedPursuit = false;
                        if (visualConfirmed)
                        {
                            ConsumeRelocationsInSequenceOrder(
                                board, mid, mem, fromLandId, landId, rawFromLandId, fromLandId, zeroIndependentlyCorroborated, serverNodeId,
                                leftPreviousTile: false, isInitialBoardObservation: true,
                                curLayoutGen, eligiblePlacePeek, eligiblePursuitPeek, playerPositions, allUnits,
                                out initPlace, out _, out initConsumedPursuit);
                        }
                        frontIds = ResolveMonsterFrontNodeIds(board, visualConfirmed, curLayoutGen, chForFacing, landId, fromLandId, rawFromLandId, mem, liveVisualArrows, arrowReadStatus, firstArrowInstanceId, snapNowSec, inFlightFrontOverride);
                        if (firstOnBoard && initPlace == ExactPlaceLookup.NotFound && !initConsumedPursuit)
                        {
                            bool confirmedFreshSpawn = _freshSpawnedMonsterIds.Remove(mid);
                            bool noIncomingEdge = !board.IsValidNeighbor(fromLandId, landId) && !board.IsValidNeighbor(landId, fromLandId);
                            mem.JustSpawnedOnFork = board.IsFork(landId) && serverNodeId == landId && (confirmedFreshSpawn || noIncomingEdge);
                        }
                    }
                    else
                    {
                        if (mem.JustFoughtOnFork && mem.CombatTurnSequence != turnSeq)
                        {
                            mem.JustFoughtOnFork = false;
                            mem.CombatForkLandId = -1;
                        }
                        if (mem.StolenTurnSequence != -1 && mem.StolenTurnSequence != turnSeq)
                        {
                            mem.StolenTurnSequence = -1;
                        }
                        if (mem.LaunchedFightTurnSequence != -1 && mem.LaunchedFightTurnSequence != turnSeq)
                        {
                            mem.LaunchedFightTurnSequence = -1;
                        }

                        if (isFirstVisualObs)
                        {
                            mem.LastVisualLandId = landId;
                            mem.LastLandId = landId;
                            if (!isInFlightSelfLoop)
                            {
                                mem.LastFromLandId = fromLandId;
                                if (mem.ExplicitFrontNodeIds != null &&
                                    mem.ExplicitFrontLandId == landId &&
                                    mem.ExplicitFrontFromLandId < 0 &&
                                    !mem.HasPendingExpectedFrom &&
                                    LiveFacingResolver.IsExplicitFrontConsistentWithFrom(board, landId, fromLandId, mem.ExplicitFrontNodeIds))
                                {
                                    if (fromLandId >= 0) mem.ExplicitFrontFromLandId = fromLandId;
                                }
                            }
                            ConsumeRelocationsInSequenceOrder(
                                board, mid, mem, fromLandId, landId, rawFromLandId, fromLandId, zeroIndependentlyCorroborated, serverNodeId,
                                leftPreviousTile: false, isInitialBoardObservation: true,
                                curLayoutGen, eligiblePlacePeek, eligiblePursuitPeek, playerPositions, allUnits,
                                out _, out _, out _);
                        }
                        else if (isTileMove)
                        {
                            movedSinceLastSnapshot = true;
                            int prevLandId = mem.LastVisualLandId;

                            mem.JustSpawnedOnFork = false;
                            mem.JustFoughtOnFork = false;
                            mem.CombatForkLandId = -1;
                            mem.SkillMoveKind = SkillMoveKind.None;
                            mem.SkillMoveFromHeuristic = false;
                            mem.HeuristicSkillCast = null;
                            mem.UnmatchedOffTurnMoveSeq = -1;
                            mem.SkillMoveLandId = -1;
                            mem.SkillMovePushDirId = -1;
                            mem.SkillMovePushFromId = -1;
                            mem.SkillMoveCasterPlayerId = 0;
                            mem.SkillMoveTimestampSec = 0;
                            mem.ExplicitFrontNodeIds = null;
                            mem.ExplicitFrontLandId = -1;
                            mem.ExplicitFrontFromLandId = -1;
                            mem.ExplicitFrontFromUpdateLand = false;
                            mem.HasPendingExpectedFrom = false;
                            mem.PendingExpectedCoversAll = false;
                            mem.PendingExpectedVisualFromLandId = -1;
                            mem.FacingOccurrenceEpoch++;
                            mem.ArrowLoad.Reset();

                            ConsumeRelocationsInSequenceOrder(
                                board, mid, mem, prevLandId, landId, rawFromLandId, fromLandId, zeroIndependentlyCorroborated, serverNodeId,
                                leftPreviousTile: true, isInitialBoardObservation: false,
                                curLayoutGen, eligiblePlacePeek, eligiblePursuitPeek, playerPositions, allUnits,
                                out var exactLookup, out int consumedTileHops, out bool consumedPursuit);
                            if (consumedTileHops == 0)
                            {
                                mem.MoveSequence++;
                            }
                            if (exactLookup == ExactPlaceLookup.NotFound && !consumedPursuit && isSuspectedNonWalkTileMove)
                            {
                                if (!TryTagSkillDisplacementFromWindow(board, mid, mem, prevLandId, landId, playerPositions, allUnits))
                                {
                                    mem.UnmatchedOffTurnMoveSeq = mem.MoveSequence;
                                    mem.UnmatchedOffTurnFromLandId = prevLandId;
                                    mem.UnmatchedOffTurnToLandId = landId;
                                    mem.UnmatchedOffTurnTimestampSec = snapNowSec;
                                }
                            }
                            mem.ArrivedByNormalWalk = (exactLookup == ExactPlaceLookup.NotFound) &&
                                                      !consumedPursuit &&
                                                      !isSuspectedNonWalkTileMove &&
                                                      mem.SkillMoveKind == SkillMoveKind.None;

                            mem.LastVisualLandId = landId;
                            mem.LastLandId = landId;
                            if (!isInFlightSelfLoop) mem.LastFromLandId = fromLandId;
                        }
                        else if (visualConfirmed)
                        {
                            // Consume same-tile Place and Pursuit in strict unified EventSeq order so the newest
                            // compatible relocation always wins!
                            ConsumeRelocationsInSequenceOrder(
                                board, mid, mem, mem.LastVisualLandId, landId, rawFromLandId, fromLandId, zeroIndependentlyCorroborated, serverNodeId,
                                leftPreviousTile: false, isInitialBoardObservation: false,
                                curLayoutGen, eligiblePlacePeek, eligiblePursuitPeek, playerPositions, allUnits,
                                out var sameTilePlaceLookup, out _, out bool consumedSameTilePursuit);

                            bool consumedAnySameTileReloc = sameTilePlaceLookup != ExactPlaceLookup.NotFound || consumedSameTilePursuit;
                            if (consumedAnySameTileReloc)
                            {
                                mem.UnmatchedOffTurnMoveSeq = -1;
                                mem.ArrivedByNormalWalk = false;
                                if (!isInFlightSelfLoop) mem.LastFromLandId = fromLandId;
                            }

                            bool boundPendingExplicit = consumedAnySameTileReloc;
                            if (!boundPendingExplicit && !isInFlightSelfLoop)
                            {
                                // Recognize delayed visual catch-up of a previously consumed Place/Pursuit's
                                // computed UpdateLand predecessor (including all-exit coversAll -> fromLandId < 0)!
                                if (mem.HasPendingExpectedFrom &&
                                    mem.ExplicitFrontNodeIds != null &&
                                    mem.ExplicitFrontLandId == landId)
                                {
                                    if (IsPendingExpectedFromCaughtUp(mem, fromLandId, rawFromLandId))
                                    {
                                        mem.ExplicitFrontFromLandId = fromLandId >= 0 ? fromLandId : -1;
                                        ClearPendingExpectedFrom(mem);
                                        mem.LastFromLandId = fromLandId;
                                        boundPendingExplicit = true;
                                    }
                                    else if (fromLandId < 0 || fromLandId == mem.LastFromLandId)
                                    {
                                        // Retain pending expectation across intermediate -1 or unchanged pre-relocation fromLandId!
                                        boundPendingExplicit = true;
                                    }
                                    else
                                    {
                                        mem.ExplicitFrontNodeIds = null;
                                        mem.ExplicitFrontLandId = -1;
                                        mem.ExplicitFrontFromLandId = -1;
                                        mem.ExplicitFrontFromUpdateLand = false;
                                        ClearPendingExpectedFrom(mem);
                                        mem.FacingOccurrenceEpoch++;
                                        mem.ArrowLoad.Reset();
                                        mem.LastFromLandId = fromLandId;
                                    }
                                }
                                else if (mem.ExplicitFrontNodeIds != null &&
                                         mem.ExplicitFrontLandId == landId &&
                                         mem.ExplicitFrontFromLandId < 0)
                                {
                                    if (LiveFacingResolver.IsExplicitFrontConsistentWithFrom(board, landId, fromLandId, mem.ExplicitFrontNodeIds))
                                    {
                                        if (fromLandId >= 0) mem.ExplicitFrontFromLandId = fromLandId;
                                        mem.LastFromLandId = fromLandId;
                                        boundPendingExplicit = true;
                                    }
                                    else
                                    {
                                        mem.ExplicitFrontNodeIds = null;
                                        mem.ExplicitFrontLandId = -1;
                                        mem.ExplicitFrontFromLandId = -1;
                                        mem.ExplicitFrontFromUpdateLand = false;
                                        mem.FacingOccurrenceEpoch++;
                                        mem.ArrowLoad.Reset();
                                    }
                                }
                            }

                            if (!boundPendingExplicit && !isInFlightSelfLoop && mem.LastFromLandId != fromLandId)
                            {
                                mem.ExplicitFrontNodeIds = null;
                                mem.ExplicitFrontLandId = -1;
                                mem.ExplicitFrontFromLandId = -1;
                                mem.ExplicitFrontFromUpdateLand = false;
                                mem.HasPendingExpectedFrom = false;
                                mem.PendingExpectedCoversAll = false;
                                mem.PendingExpectedVisualFromLandId = -1;
                                mem.FacingOccurrenceEpoch++;
                                mem.ArrowLoad.Reset();
                                mem.LastFromLandId = fromLandId;
                            }

                            if (mem.UnmatchedOffTurnMoveSeq == mem.MoveSequence &&
                                mem.UnmatchedOffTurnToLandId == landId &&
                                mem.SkillMoveKind == SkillMoveKind.None)
                            {
                                if ((snapNowSec - mem.UnmatchedOffTurnTimestampSec) > 2.5)
                                {
                                    mem.UnmatchedOffTurnMoveSeq = -1;
                                }
                                else if (_recentSkills.Count > 0 &&
                                         TryTagSkillDisplacementFromWindow(board, mid, mem, mem.UnmatchedOffTurnFromLandId, landId, playerPositions, allUnits))
                                {
                                    mem.UnmatchedOffTurnMoveSeq = -1;
                                    mem.ArrivedByNormalWalk = false;
                                }
                            }
                        }

                        frontIds = ResolveMonsterFrontNodeIds(board, visualConfirmed, curLayoutGen, chForFacing, landId, fromLandId, rawFromLandId, mem, liveVisualArrows, arrowReadStatus, firstArrowInstanceId, snapNowSec, inFlightFrontOverride);
                    }
                }

                bool usesBossTarget = (heroId == 1018 || heroId == 1047);
                bool shouldSeedBossLock = usesBossTarget && !awaitingHeroReplacement &&
                    (anyRefReplacedThisSample || mem.PendingBossLockSeed ||
                     (!alreadySeededThisHeroRef && mem.BossLock.SeededSnapshotGeneration == 0));
                bool bossLockSeededOk = !shouldSeedBossLock;
                if (shouldSeedBossLock)
                {
                    long? serverBossTargetOpt = TryReadBossTargetId(pd);
                    if (serverBossTargetOpt.HasValue)
                    {
                        // Seed delayed replacement snapshot/spawn at its own captured boundary (turn, orderSeq)
                        // honoring turnSeq == 0 and preserving any newer post-boundary assignments or marked fights!
                        GetReplacementBoundary(
                            mid,
                            heroRefReplacedThisSample,
                            spawnRefReplacedThisSample,
                            acceptedRound,
                            turnSeq,
                            out _,
                            out int boundaryTurn,
                            out long boundaryOrder);
                        mem.BossLock.SeedFromSnapshotBoundary(
                            serverBossTargetOpt.Value,
                            curSnapshotGen,
                            boundaryTurn,
                            boundaryOrder);
                        mem.PendingBossLockSeed = false;
                        bossLockSeededOk = true;
                    }
                    else
                    {
                        mem.PendingBossLockSeed = true;
                    }
                }
                if ((shouldSeedFrozenHeroFields || (shouldSeedBossLock && bossLockSeededOk)) &&
                    bossLockSeededOk && curHeroRef != null)
                {
                    mem.LastSeededHeroRef = curHeroRef;
                }

                // Evaluate retained per-monster combat records using tri-state turn matching (Pending/Matched/Superseded),
                // strict mark-verified boss-lock clearance (expired-mark fights preserve the lock!), and movement checks.
                if (_pendingCombatByMonster.TryGetValue(mid, out var combatList))
                {
                    for (int ci = 0; ci < combatList.Count; )
                    {
                        var combatEvt = combatList[ci];
                        if ((combatEvt.EventSeq > 0 && _incarnationGate.IsSupersededByClosure(mid, combatEvt.EventSeq)) ||
                            (_lastFullSnapshotResetSeq > 0 && combatEvt.EventSeq > 0 && combatEvt.EventSeq <= _lastFullSnapshotResetSeq))
                        {
                            combatList.RemoveAt(ci);
                            continue;
                        }
                        var turnMatch = MatchEventTurn(
                            curActorId,
                            mid,
                            turnSeq,
                            combatEvt.ActiveActor,
                            combatEvt.PublishedActorAtEvent,
                            combatEvt.PublishedTurnSequenceAtEvent,
                            combatEvt.PublishedRoundAtEvent,
                            combatEvt.DiceSeqAtEvent,
                            combatEvt.Round,
                            ref combatEvt.BoundTurnSequence,
                            combatEvt.ActionStartSeqAtEvent);
                        combatList[ci] = combatEvt;

                        if (turnMatch == EventTurnMatch.Pending)
                        {
                            ci++;
                            continue;
                        }

                        // Record confirmed monster-initiated ordinary attacks at the turn level even on non-fork tiles!
                        if (turnMatch == EventTurnMatch.Matched && combatEvt.IsAttacker)
                        {
                            mem.LaunchedFightTurnSequence = turnSeq;
                        }

                        int fightTurnSeq = combatEvt.BoundTurnSequence >= 0 ? combatEvt.BoundTurnSequence : combatEvt.PublishedTurnSequenceAtEvent;
                        bool recentOwnTurnBossFight = usesBossTarget &&
                                                      !combatEvt.BossLockEvaluated &&
                                                      combatEvt.OpponentId != 0 &&
                                                      (turnMatch == EventTurnMatch.Matched ||
                                                       (combatEvt.ActiveActor == mid && fightTurnSeq >= turnSeq - 1));

                        if (recentOwnTurnBossFight)
                        {
                            bool? oppMarkAtFight = heroId == 1018
                                ? combatEvt.OpponentHadProblemStudent
                                : combatEvt.OpponentHadMandarinDuck;

                            if (oppMarkAtFight.HasValue || turnMatch != EventTurnMatch.Matched)
                            {
                                combatEvt.BossLockEvaluated = true;
                                combatList[ci] = combatEvt;
                                mem.BossLock.TryClearOnMarkedCombat(
                                    oppMarkAtFight,
                                    fightTurnSeq,
                                    combatEvt.CombatOrderSeq,
                                    turnSeq,
                                    isCurrentTurn: turnMatch == EventTurnMatch.Matched);
                            }
                        }

                        if (turnMatch == EventTurnMatch.Superseded)
                        {
                            combatList.RemoveAt(ci);
                            continue;
                        }

                        bool movedPastCombat = EncounterLocation.HasMovedPast(combatEvt.LandId,
                            combatEvt.CreatedLandId, combatEvt.CreatedMoveSeq, mem.MoveSequence,
                            movedSinceLastSnapshot, combatEvt.PlaceSeqAtEvent, mem.LastAppliedPlaceSeq);
                        if (combatEvt.IsAttacker)
                            mem.Encounter.Record(turnSeq, combatEvt.EventSeq, combatEvt.LayoutGeneration,
                                mem.MoveSequence, combatEvt.LandId, movedPastCombat);
                        if (combatEvt.LayoutGeneration != curLayoutGen || movedPastCombat)
                        {
                            combatList.RemoveAt(ci);
                            continue;
                        }

                        if (!onBoard || !visualConfirmed)
                        {
                            ci++;
                            continue;
                        }

                        if (isNew && combatEvt.LandId < 0)
                        {
                            combatList.RemoveAt(ci);
                            continue;
                        }

                        int actualCombatTile = combatEvt.LandId >= 0 ? combatEvt.LandId : landId;
                        if (actualCombatTile == landId)
                        {
                            if (combatEvt.IsAttacker)
                            {
                                mem.Encounter.Record(turnSeq, combatEvt.EventSeq, curLayoutGen, mem.MoveSequence, landId, false);
                            }
                            if (board.IsForkForContext(landId, fromLandId, arrivedFromIncomingEdge: true))
                            {
                                mem.JustFoughtOnFork = true;
                                mem.CombatForkLandId = landId;
                                mem.CombatTurnSequence = turnSeq;
                            }
                            combatList.RemoveAt(ci);
                            continue;
                        }

                        ci++;
                    }
                    if (combatList.Count == 0) _pendingCombatByMonster.Remove(mid);
                }

                // If the active actor just received its 1003 replacement (or started while awaiting replacement),
                // anchor _activeActorStartLandId directly to the accepted replacement's tile; for non-replaced
                // actors, require verified visual confirmation so a frozen pre-walk RoomPlayer.NodeId is never latched!
                if (curActorId == mid && !awaitingHeroReplacement && onBoard && landId >= 0 && board.Contains(landId) &&
                    _continuousReplayActorId != mid &&
                    (heroRefReplacedThisSample || (visualConfirmed && !_turnStartLayoutInvalidated && _activeActorStartLandId < 0)))
                {
                    _activeActorStartLandId = landId;
                    _activeActorStartFromVisual = visualConfirmed;
                    _activeActorLastSeenLandId = landId;
                    _activeActorLastSeenFromVisual = visualConfirmed;
                    if (heroRefReplacedThisSample) _activeActorSteppedThisTurn = false;
                }

                // Evaluate nearest marked target UNCONDITIONALLY at each actual turn start (even if an older
                // BossTargetId was retained!) so a closer marked target replaces the old lock (1795616950353775).
                // Gate on !awaitingHeroReplacement so outgoing pre-1003 state never blocks delayed replacement seeding!
                if (usesBossTarget &&
                    !awaitingHeroReplacement &&
                    onBoard &&
                    curActorId == mid &&
                    mem.BossLock.LastEvaluatedTurnSequence != turnSeq &&
                    mem.BossLock.ClearedTurnSequence != turnSeq &&
                    playersAuthoritative &&
                    playerPositionsReady &&
                    _activeActorStartLandId >= 0 &&
                    board.Contains(_activeActorStartLandId))
                {
                    long lockedMarkedId = FindNearestMarkedPlayerId(board, heroId, _activeActorStartLandId, players);
                    mem.BossLock.EvaluateTurnStart(lockedMarkedId, turnSeq, Interlocked.Increment(ref _bossOrderSeq));
                }

                // Process retained per-monster thief steals independently of combat with deferred classification.
                if (_pendingStealByMonster.TryGetValue(mid, out var stealList))
                {
                    for (int si = 0; si < stealList.Count; )
                    {
                        var stealEvt = stealList[si];
                        if ((stealEvt.EventSeq > 0 && _incarnationGate.IsSupersededByClosure(mid, stealEvt.EventSeq)) ||
                            (_lastFullSnapshotResetSeq > 0 && stealEvt.EventSeq > 0 && stealEvt.EventSeq <= _lastFullSnapshotResetSeq))
                        {
                            stealList.RemoveAt(si);
                            continue;
                        }
                        // If definitively NOT a thief (or victim definitively not a hero), discard.
                        if (knownThiefOpt == false || (stealEvt.VictimId > 0 && _memories.ContainsKey(stealEvt.VictimId)))
                        {
                            stealList.RemoveAt(si);
                            continue;
                        }
                        if (knownThiefOpt == null)
                        {
                            si++;
                            continue;
                        }
                        if (stealEvt.VictimId > 0 && !seenPlayerIds.Contains(stealEvt.VictimId) && !_knownPlayerIds.Contains(stealEvt.VictimId) && !TryIsUnitHero(stealEvt.VictimId))
                        {
                            // Victim classification temporarily unknown unless confirmed non-hero; retain briefly if pending.
                            if (playersAuthoritative)
                            {
                                stealList.RemoveAt(si);
                                continue;
                            }
                            si++;
                            continue;
                        }

                        var stealMatch = MatchEventTurn(
                            curActorId,
                            mid,
                            turnSeq,
                            stealEvt.ActiveActor,
                            stealEvt.PublishedActorAtEvent,
                            stealEvt.PublishedTurnSequenceAtEvent,
                            stealEvt.PublishedRoundAtEvent,
                            stealEvt.DiceSeqAtEvent,
                            stealEvt.Round,
                            ref stealEvt.BoundTurnSequence,
                            stealEvt.ActionStartSeqAtEvent);
                        stealList[si] = stealEvt;

                        if (stealMatch == EventTurnMatch.Pending)
                        {
                            si++;
                            continue;
                        }
                        if (stealMatch == EventTurnMatch.Superseded)
                        {
                            stealList.RemoveAt(si);
                            continue;
                        }

                        // Turn-level steal flag applies immediately regardless of layout or visual lag.
                        mem.StolenTurnSequence = turnSeq;
                        bool movedPastSteal = EncounterLocation.HasMovedPast(stealEvt.LandId,
                            stealEvt.CreatedLandId, stealEvt.CreatedMoveSeq, mem.MoveSequence,
                            movedSinceLastSnapshot, stealEvt.PlaceSeqAtEvent, mem.LastAppliedPlaceSeq);
                        mem.Encounter.Record(turnSeq, stealEvt.EventSeq, stealEvt.LayoutGeneration,
                            mem.MoveSequence, stealEvt.LandId, movedPastSteal);
                        if (stealEvt.LayoutGeneration != curLayoutGen || movedPastSteal)
                        {
                            stealList.RemoveAt(si);
                            continue;
                        }

                        if (!onBoard || !visualConfirmed)
                        {
                            si++;
                            continue;
                        }

                        if (isNew && stealEvt.LandId < 0)
                        {
                            stealList.RemoveAt(si);
                            continue;
                        }

                        int actualStealTile = stealEvt.LandId >= 0 ? stealEvt.LandId : landId;
                        if (actualStealTile == landId)
                        {
                            mem.Encounter.Record(turnSeq, stealEvt.EventSeq, curLayoutGen, mem.MoveSequence, landId, false);
                            if (board.IsForkForContext(landId, fromLandId, arrivedFromIncomingEdge: true))
                            {
                                mem.JustFoughtOnFork = true;
                                mem.CombatForkLandId = landId;
                                mem.CombatTurnSequence = turnSeq;
                            }
                            stealList.RemoveAt(si);
                            continue;
                        }

                        si++;
                    }
                    if (stealList.Count == 0) _pendingStealByMonster.Remove(mid);
                }

                var ch = chForFacing;
                int canStep = hasLiveChar ? SafeCanStep(ch) : 0;

                bool justFought = onBoard &&
                                  (curActorId == mid) &&
                                  mem.JustFoughtOnFork &&
                                  mem.CombatTurnSequence == turnSeq &&
                                  mem.CombatForkLandId == landId &&
                                  board.IsForkForContext(landId, fromLandId, arrivedFromIncomingEdge: true);
                bool isMovingMidTurn = onBoard && (curActorId == mid) && _activeActorSteppedThisTurn && !justFought;
                bool launchedFightThisTurn = (curActorId == mid) &&
                                             (mem.LaunchFightGuard.IsSeededLaunchFightActive(turnSeq) ||
                                              mem.LaunchedFightTurnSequence == turnSeq ||
                                              (isThief && mem.StolenTurnSequence == turnSeq));
                bool hasStartedMovingThisTurn = (curActorId == mid) &&
                                                (_activeActorSteppedThisTurn || mem.JustFoughtOnFork || launchedFightThisTurn);
                bool bossLockInferenceReady = !awaitingHeroReplacement &&
                                              ((curActorId != mid) ||
                                               (playersAuthoritative &&
                                                playerPositionsReady &&
                                                _activeActorStartLandId >= 0 &&
                                                board.Contains(_activeActorStartLandId)));

                LiveBuffMap monsterBuffLedger = TryEnsureMonsterBuffLedger(pd, mid, out var ensuredMonsterLedger)
                    ? ensuredMonsterLedger
                    : null;
                bool isTaunted = TryReadTauntTargetFromLedger(monsterBuffLedger, heroIdToPlayerId, out long tauntTargetId);
                bool requiresCrimeTarget = IsCrimeRestrictedMonster(monsterBuffLedger, mem, heroId, anyPlayerHasTrueCulprit);
                ReadAuthoritativeHpForProjection(
                    pd, mid, awaitingHeroReplacement,
                    out int hp, out int maxHp, out bool hasHp,
                    out int liveHpForBaseline, out int liveMaxHpForBaseline, out bool liveHasHpForBaseline);
                bool bossTargetClearedThisTurn = (curActorId == mid) && (mem.BossLock.ClearedTurnSequence == turnSeq);

                if (knownWeightOpt.HasValue && knownWeightOpt.Value > 0)
                {
                    mem.LastActionWeight = actionWeight;
                    mem.HasConfirmedActionWeight = true;
                }
                if (heroId > 0) mem.LastHeroId = heroId;
                if (knownAggOpt.HasValue || knownThiefOpt.HasValue)
                {
                    if (knownAggOpt.HasValue) mem.LastIsNormalAggressive = isNormalAggressive;
                    if (knownThiefOpt.HasValue) mem.LastIsThief = isThief;
                    mem.HasConfirmedClassification = true;
                }
                mem.LastHp = hp;
                mem.LastMaxHp = maxHp;
                mem.LastHasHp = hasHp;
                if (!awaitingHeroReplacement && liveHasHpForBaseline && (liveHpForBaseline > 0 || liveMaxHpForBaseline > 0))
                {
                    _observedHpBaselineByUnit[mid] = (liveHpForBaseline, liveMaxHpForBaseline, hpBaselineObservedSeq);
                }

                bool isCurrentlyActing = (curActorId == mid);
                if (isCurrentlyActing) _roundTracker.ClearActedThisRound(mid);
                bool hasActedThisRound = !isCurrentlyActing && _roundTracker.HasActedThisRound(mid);

                ReadExtraMovePointsLiveFirst(pd, mid, out int extraAddMove, out int extraMinusMove, out bool movePointsKnown);
                var monsterBuffSummary = monsterBuffLedger != null ? monsterBuffLedger.BuildSummary() : default;
                var diceMode = MonsterDiceModel.ResolveDiceMode(heroId, monsterBuffSummary);
                bool isDormantSleeping = false;
                bool boss1004PhaseUnknown = false;
                if (heroId == 1004)
                {
                    ResolveBoss1004PhaseForSnapshot(mid, out isDormantSleeping, out boss1004PhaseUnknown);
                }
                bool initiatesMovementCombat = !isDormantSleeping && MonsterDiceModel.CanInitiateMovementCombat(
                    heroId, isNormalAggressive, isThief, diceMode);
                bool hasCompleteMonsterBuffs = monsterBuffLedger != null && monsterBuffLedger.HasCompleteInventory;
                if (movePointsKnown && hasCompleteMonsterBuffs)
                {
                    _inferredAmbiguousReseedUnits.Remove(mid);
                }
                bool unknown1032Unlock = heroId == 1032 && !monsterBuffSummary.HasUnlock1032Buff && !hasCompleteMonsterBuffs;
                bool unknown1068CrimeUnlock = heroId == 1068 && requiresCrimeTarget && !hasCompleteMonsterBuffs;
                bool unknownWardenReveal = heroId == 1067 && requiresCrimeTarget && !hasCompleteMonsterBuffs;
                bool unknownMovePoints = !movePointsKnown &&
                                         !isDormantSleeping &&
                                         initiatesMovementCombat &&
                                         diceMode == MonsterDiceMode.StandardUniform1To10;
                bool hasUnresolvedCombatState = _buffOverflowPendingReseedByUnit.ContainsKey(mid) ||
                                                _inferredAmbiguousReseedUnits.Contains(mid) ||
                                                unknown1032Unlock ||
                                                unknown1068CrimeUnlock ||
                                                unknownWardenReveal ||
                                                boss1004PhaseUnknown ||
                                                unknownMovePoints;
                mem.LastHasUnresolvedCombatState = hasUnresolvedCombatState;

                ResolveMonsterActiveSkillDisplayCd(pd, mid, heroId, awaitingHeroReplacement, out int activeSkillCdRem, out bool activeSkillCdKnown, out int activeSkillCdCap);
                ResolveMonsterLonelyHaste(mid, heroId, extraAddMove, monsterBuffLedger, out bool hasLonelyHasteBuff, out bool hasLonelyHasteKnown);
                int liveAttack = -1;
                bool hasLiveAttack = !awaitingHeroReplacement && TryReadMonsterLiveAttack(pd, mid, out liveAttack);
                if (!hasLiveAttack)
                {
                    try
                    {
                        var hAtk = pd != null && pd.player != null ? pd.player.Hero : null;
                        if (hAtk != null && hAtk.Attack > 0)
                        {
                            int baseAtk = hAtk.Attack;
                            if (hAtk.AdditionAttrs != null)
                            {
                                foreach (var kv in hAtk.AdditionAttrs)
                                {
                                    if (kv.Value != null) baseAtk += kv.Value.Attack;
                                }
                            }
                            liveAttack = Math.Max(0, baseAtk);
                        }
                    }
                    catch { }
                }
                bool? encounterOnCurrentLand = curActorId == mid
                    ? mem.Encounter.OnCurrentLand(turnSeq, curLayoutGen, mem.MoveSequence, onBoard ? landId : -1)
                    : null;
                var state = new MonsterState
                {
                    MonsterId = mid,
                    Name = monsterName,
                    DisplayName = monsterName,
                    HeroId = heroId,
                    Hp = hp,
                    MaxHp = maxHp,
                    HasHp = hasHp,
                    LiveAttack = liveAttack,
                    HasLiveAttack = hasLiveAttack,
                    Has1071HighDiffPassive = monsterBuffSummary.HasGawuHighDiffPassiveBuff,
                    EnhancedMagic1078Stacks = monsterBuffSummary.EnhancedMagic1078Stacks,
                    Has1018ExtremeMartialLawPassive = monsterBuffSummary.Has1018ExtremeMartialLawPassive,
                    Has1019ExtremeCounterPassive = monsterBuffSummary.Has1019ExtremeCounterPassive,
                    ActiveSkillDisabledThisRound = IsAzusa1026DisabledThisRound(mid, heroId),
                    IsNormalAggressive = isNormalAggressive,
                    IsThief = isThief,
                    InitiatesMovementCombat = initiatesMovementCombat,
                    IsDormantSleeping = isDormantSleeping,
                    HasUnresolvedCombatState = hasUnresolvedCombatState,
                    HasSwallowHasteBuff = monsterBuffSummary.HasSwallowHasteBuff,
                    HasLonelyHasteBuff = hasLonelyHasteBuff,
                    HasLonelyHasteKnown = hasLonelyHasteKnown,
                    HasCompleteBuffInventory = hasCompleteMonsterBuffs,
                    ActiveSkillCooldownRemaining = activeSkillCdRem,
                    ActiveSkillCooldownKnown = activeSkillCdKnown,
                    ActiveSkillCooldownCap = activeSkillCdCap,
                    ActionWeight = actionWeight,
                    SpawnSequence = mem.SpawnSequence,
                    TailAppendOrder = _roundTracker.GetTailAppendOrder(mid),
                    DeferredToNextRound = !isCurrentlyActing && _roundTracker.IsDeferredToNextRound(mid),
                    NameOrdinal = mem.NameOrdinal,
                    NameGroupDisambiguated = _disambiguatedNames.Contains(mem.NameBucket),
                    IsCurrentlyActing = isCurrentlyActing,
                    HasActedThisRound = hasActedThisRound,
                    CurrentLandId = onBoard ? landId : -1,
                    FromLandId = fromLandId,
                    FrontNodeIds = frontIds,
                    CanStep = canStep,
                    IsCurrentlyMovingMidTurn = isMovingMidTurn,
                    HasStartedMovingThisTurn = hasStartedMovingThisTurn,
                    BossLockInferenceReady = bossLockInferenceReady,
                    TurnStartLandId = (curActorId == mid) ? _activeActorStartLandId : (onBoard ? landId : -1),
                    JustFoughtOnCurrentFork = justFought,
                    HasLaunchedFightThisTurn = launchedFightThisTurn,
                    EncounterOnCurrentLand = encounterOnCurrentLand,
                    JustSpawnedOnFork = onBoard && mem.JustSpawnedOnFork && board.IsFork(landId),
                    IsTaunted = isTaunted,
                    TauntTargetPlayerId = tauntTargetId,
                    RequiresCrimeTarget = requiresCrimeTarget,
                    ChasesProblemStudent = (heroId == 1018),
                    ChasesMandarinDuckMark = (heroId == 1047),
                    BossTargetPlayerId = bossTargetClearedThisTurn ? 0L : (usesBossTarget ? mem.EffectiveBossTargetId : 0L),
                    BossTargetClearedThisTurn = bossTargetClearedThisTurn,
                    SkillMoveKind = (onBoard && mem.SkillMoveLandId == landId) ? mem.SkillMoveKind : SkillMoveKind.None,
                    SkillMovePushDirectionLandId = (onBoard && mem.SkillMoveLandId == landId) ? mem.SkillMovePushDirId : -1,
                    SkillMovePushFromLandId = (onBoard && mem.SkillMoveLandId == landId) ? mem.SkillMovePushFromId : -1,
                    ExtraAddMovePoint = extraAddMove,
                    ExtraMinusMovePoint = extraMinusMove,
                    DiceMode = diceMode
                };

                Vector3 feetPos = Vector3.zero;
                MonsterVisualBounds visualBounds = default;
                // Only positively confirmed visible animators on a verified current-board tile enter the rendered list.
                bool canRender = onBoard && visualConfirmed && animVis == AnimatorVisibilityState.Visible;
                if (canRender)
                {
                    if (board.TryGetNode(landId, out var landNode))
                        feetPos = new Vector3(landNode.X, landNode.Y, landNode.Z);
                    else
                        feetPos = TransformService.GetPosition(UnityObject.GetTransform(ch));
                    visualBounds = SpriteBoundsReader.Capture(ch, feetPos, camera);
                }

                logicalMonsters.Add(new LiveMonsterInfo
                {
                    State = state,
                    CharacterRef = canRender ? ch : null,
                    FeetWorldPos = feetPos,
                    VisualBounds = visualBounds,
                    LastObservedArrowCount = liveArrowCount
                });
            }

            // All player slots and monster ActionEnd flags are now available.
            ProjectMonsterPhaseMarks(players);

            // Sort players by seat slot ASC (P1-P4) so virtual-move UI is always cleanly ordered.
            players.Sort((a, b) =>
            {
                int slotCmp = a.Slot.CompareTo(b.Slot);
                return slotCmp != 0 ? slotCmp : a.PlayerId.CompareTo(b.PlayerId);
            });

            double nowSec = MonotonicSeconds();
            // Explicitly dead monsters are retired immediately even if the rest of the frame was partial,
            // recording the observation boundary (hpBaselineObservedSeq) rather than CurrentPublishedEventSeq()!
            foreach (long deadId in explicitDeadMonsterIds)
            {
                // A late delta-only heal still needs the acknowledged zero as its
                // baseline. The retirement cutoff rejects packets from before death.
                bool acknowledgedWarden = _retiredZeroHpWardenIds.Contains(deadId) &&
                                          !_retiredLethalMonsterByUnit.ContainsKey(deadId);
                _eventMaxHpByUnit.TryGetValue(deadId, out int cap);
                if (cap <= 0 && _memories.TryGetValue(deadId, out var dying)) cap = dying.LastMaxHp;
                RetireMonster(deadId, nowSec, preserveReconnectBaselineForSpawn: false, retirementCutoffSeq: hpBaselineObservedSeq);
                if (acknowledgedWarden && cap > 0)
                    _observedHpBaselineByUnit[deadId] = (0, cap, hpBaselineObservedSeq);
            }

            // Reset absence counters for any known monster ID positively present in allUnits even if
            // its CharacterType or HP was temporarily unreadable on this frame.
            foreach (var kv in _memories)
            {
                if (presentUnitIds.Contains(kv.Key))
                {
                    kv.Value.MissingAuthoritativeFrames = 0;
                }
            }

            // Evaluate absent suspended Warden revive deadlines INDEPENDENTLY of rosterAuthoritative so an
            // unrelated unreadable entry on a partial roster can NEVER extend a Warden's revive deadline!
            List<long> expiredAbsentWardens = null;
            foreach (var kv in _memories)
            {
                if (!IsAbsorbed(kv.Key) && kv.Value.IsZeroHpSuspended &&
                    !rosterAliveIds.Contains(kv.Key) &&
                    !presentUnitIds.Contains(kv.Key) &&
                    !MonsterClassifier.ShouldProtectSuspendedFromAbsence(kv.Value.IsZeroHpSuspended, kv.Value.ZeroHpSuspendedSinceSec, nowSec, WardenReviveGraceSec))
                {
                    _retiredZeroHpWardenIds.Add(kv.Key);
                    if (!kv.Value.SawZeroLiveHpDuringSuspension && kv.Value.LastHeroRef != null)
                    {
                        _retiredLethalMonsterByUnit[kv.Key] = new LethalIncarnationRecord
                        {
                            EventSeq = hpBaselineObservedSeq,
                            ExpiredPhaseOne = true,
                            BoundHeroRef = new WeakReference(kv.Value.LastHeroRef),
                            HasBoundHeroRef = true
                        };
                    }
                    if (expiredAbsentWardens == null) expiredAbsentWardens = new List<long>(2);
                    expiredAbsentWardens.Add(kv.Key);
                }
            }
            if (expiredAbsentWardens != null)
            {
                for (int i = 0; i < expiredAbsentWardens.Count; i++)
                {
                    RetireMonster(expiredAbsentWardens[i], nowSec, preserveReconnectBaselineForSpawn: false, retirementCutoffSeq: hpBaselineObservedSeq);
                }
            }

            if (rosterAuthoritative)
            {
                List<long> stale = null;
                foreach (var kv in _memories)
                {
                    if (!IsAbsorbed(kv.Key) && !rosterAliveIds.Contains(kv.Key) && !presentUnitIds.Contains(kv.Key))
                    {
                        if (kv.Value.IsZeroHpSuspended)
                        {
                            // Protect suspended Warden memory from ordinary 2-frame absence until its revive deadline;
                            // once expired while absent, retire and record zero-HP retirement immediately.
                            if (MonsterClassifier.ShouldProtectSuspendedFromAbsence(kv.Value.IsZeroHpSuspended, kv.Value.ZeroHpSuspendedSinceSec, nowSec, WardenReviveGraceSec))
                            {
                                continue;
                            }
                            _retiredZeroHpWardenIds.Add(kv.Key);
                            if (!kv.Value.SawZeroLiveHpDuringSuspension && kv.Value.LastHeroRef != null)
                            {
                                _retiredLethalMonsterByUnit[kv.Key] = new LethalIncarnationRecord
                                {
                                    EventSeq = hpBaselineObservedSeq,
                                    BoundHeroRef = new WeakReference(kv.Value.LastHeroRef),
                                    HasBoundHeroRef = true
                                };
                            }
                            if (stale == null) stale = new List<long>();
                            stale.Add(kv.Key);
                            continue;
                        }
                        if (allowAbsenceIncrementThisSample)
                        {
                            kv.Value.MissingAuthoritativeFrames++;
                            if (kv.Value.MissingAuthoritativeFrames >= 2)
                            {
                                if (stale == null) stale = new List<long>();
                                stale.Add(kv.Key);
                            }
                        }
                    }
                }
                if (stale != null)
                {
                    for (int i = 0; i < stale.Count; i++)
                    {
                        RetireMonster(stale[i], nowSec, preserveReconnectBaselineForSpawn: false, retirementCutoffSeq: hpBaselineObservedSeq);
                    }
                }

                _rosterAliveMonsterIds.Clear();
                foreach (long id in rosterAliveIds) _rosterAliveMonsterIds.Add(id);
                foreach (var kv in _memories)
                {
                    if (!quarantinedHiddenIds.Contains(kv.Key) &&
                        !kv.Value.IsZeroHpSuspended &&
                        !_retiredLethalMonsterByUnit.ContainsKey(kv.Key) &&
                        !_quarantinedMonsterIds.Contains(kv.Key) &&
                        !_presenceLedger.IsMarkedDisappeared(kv.Key) &&
                        !kv.Value.AbsentFromAuthoritativeSnapshot)
                        _rosterAliveMonsterIds.Add(kv.Key);
                }

                PruneHeroPendingKeys(_pendingPlaceByMonster, seenPlayerIds);
                PruneHeroPendingKeys(_pendingPursuitByMonster, seenPlayerIds);
                PruneHeroPendingKeys(_pendingCombatByMonster, seenPlayerIds);
                PruneHeroPendingKeys(_pendingStealByMonster, seenPlayerIds);
            }
            else
            {
                // Indeterminate/partial roster: reset consecutive monster absence counters while preserving
                // independent Warden revive deadlines, and keep persistently quarantined monsters out of alive roster!
                foreach (var m in _memories.Values) m.MissingAuthoritativeFrames = 0;
                _rosterAliveMonsterIds.ExceptWith(_quarantinedMonsterIds);
                foreach (var kv in _memories)
                    if (kv.Value.IsZeroHpSuspended || _retiredLethalMonsterByUnit.ContainsKey(kv.Key))
                        _rosterAliveMonsterIds.Remove(kv.Key);
                foreach (long id in rosterAliveIds) _rosterAliveMonsterIds.Add(id);
            }

            // Bridge one frame of uncertain absence only for living monsters. Keep the
            // identity of a suspended Warden without predicting attacks at zero HP.
            foreach (var kv in _memories)
            {
                long mid = kv.Key;
                if (rosterAliveIds.Contains(mid) ||
                    kv.Value.IsZeroHpSuspended ||
                    _retiredLethalMonsterByUnit.ContainsKey(mid) ||
                    quarantinedHiddenIds.Contains(mid) ||
                    _quarantinedMonsterIds.Contains(mid) ||
                    _presenceLedger.IsMarkedDisappeared(mid) ||
                    kv.Value.AbsentFromAuthoritativeSnapshot)
                {
                    continue;
                }
                logicalMonsters.Add(BuildRememberedPlaceholderMonster(mid, kv.Value, curActorId));
            }

            // Classify snapshot-only mid-phase reinforcements in assigned chronological batchSpawnSeq order
            // (not _rosterEntriesBuf enumeration order) using the freshly synced alive roster before sorting.
            if (_snapOnlyReinforcementsBuf.Count > 0)
            {
                _snapOnlyReinforcementsBuf.Sort((a, b) => a.AssignedSeq != b.AssignedSeq
                    ? a.AssignedSeq.CompareTo(b.AssignedSeq)
                    : a.UnitId.CompareTo(b.UnitId));
                for (int ri = 0; ri < _snapOnlyReinforcementsBuf.Count; ri++)
                {
                    long rmid = _snapOnlyReinforcementsBuf[ri].UnitId;
                    _roundTracker.RecordMonsterPhaseSpawn(rmid, IsMonsterPhaseClosingForNewSpawn(rmid, _snapOnlyReinforcementIdsBuf));
                }
                for (int li = 0; li < logicalMonsters.Count; li++)
                {
                    var st = logicalMonsters[li].State;
                    if (st != null && _snapOnlyReinforcementIdsBuf.Contains(st.MonsterId))
                    {
                        st.TailAppendOrder = _roundTracker.GetTailAppendOrder(st.MonsterId);
                        st.DeferredToNextRound = !st.IsCurrentlyActing && _roundTracker.IsDeferredToNextRound(st.MonsterId);
                    }
                }
                _snapOnlyReinforcementsBuf.Clear();
                _snapOnlyReinforcementIdsBuf.Clear();
            }

            // Compute action ranks & persistent display names across the FULL logical living monster roster,
            // export ALL confirmed living monsters on valid tiles to LatestLogicalThreatMonsters (even if their
            // visual animator is temporarily unrenderable, D1-H2), and keep picker/overlay list strictly renderable.
            MonsterActionOrder.SortAndAssign(logicalMonsters, m => m.State);
            var exportedOnBoardThreatIds = new HashSet<long>();
            var accountedOffBoardThreatIds = new HashSet<long>();
            bool threatRosterIncomplete = !rosterAuthoritative ||
                conflictingUnitIds.Count > 0 ||
                !playersAuthoritative ||
                !playerPositionsReady ||
                HasUncoveredPresenceOverflow ||
                hasUnresolvedSkippedMonsters ||
                _reconnectReconciler.HasAnyAwaitingReplacement;
            PopulateLogicalThreatRosterWithAccounting(logicalMonsters, monsters, exportedOnBoardThreatIds, accountedOffBoardThreatIds, ref threatRosterIncomplete);
            // D2-H5 / D3-H4 / D3-M2 / D3-M3: Reconcile player reseed flags, first-sighting Warden revival windows,
            // expected 1003 snapshot monsters, newly announced 1018 spawns, fresh spawn markers, and persistent
            // hidden-monster quarantines before declaring the threat roster complete.
            if (!threatRosterIncomplete)
            {
                for (int pi = 0; pi < players.Count; pi++)
                {
                    long pid = players[pi].PlayerId;
                    if (_buffOverflowPendingReseedByUnit.ContainsKey(pid) || _inferredAmbiguousReseedUnits.Contains(pid))
                    {
                        threatRosterIncomplete = true;
                        break;
                    }
                }
            }
            if (_firstSightingWardenReviveUntilSec.Count > 0)
            {
                List<long> expiredFirstSighting = null;
                foreach (var kv in _firstSightingWardenReviveUntilSec)
                {
                    long wid = kv.Key;
                    if (IsAbsorbed(wid)) continue;
                    if (nowSec >= kv.Value.UntilSec && !presentUnitIds.Contains(wid))
                    {
                        // Retain the evidence until an authoritative sample can retire or revive it.
                        continue;
                    }
                    if (exportedOnBoardThreatIds.Contains(wid) ||
                        _presenceLedger.IsMarkedDisappeared(wid) ||
                        explicitDeadMonsterIds.Contains(wid) ||
                        _retiredZeroHpWardenIds.Contains(wid))
                    {
                        if (expiredFirstSighting == null) expiredFirstSighting = new List<long>(2);
                        expiredFirstSighting.Add(wid);
                    }
                    else
                    {
                        threatRosterIncomplete = true;
                    }
                }
                if (expiredFirstSighting != null)
                {
                    for (int ei = 0; ei < expiredFirstSighting.Count; ei++)
                    {
                        _firstSightingWardenReviveUntilSec.Remove(expiredFirstSighting[ei]);
                    }
                }
            }
            if (!threatRosterIncomplete &&
                HasUnaccountedExpectedSnapshotOrSpawnThreat(exportedOnBoardThreatIds, accountedOffBoardThreatIds, explicitDeadMonsterIds))
            {
                threatRosterIncomplete = true;
            }
            if (_freshSpawnedMonsterIds.Count > 0)
            {
                List<long> resolvedFresh = null;
                foreach (long fid in _freshSpawnedMonsterIds)
                {
                    if (IsAbsorbed(fid)) continue;
                    if (exportedOnBoardThreatIds.Contains(fid) ||
                        _presenceLedger.IsMarkedDisappeared(fid) ||
                        explicitDeadMonsterIds.Contains(fid) ||
                        _retiredMonsterSec.ContainsKey(fid) ||
                        _retiredZeroHpWardenIds.Contains(fid) ||
                        _retiredLethalMonsterByUnit.ContainsKey(fid))
                    {
                        if (resolvedFresh == null) resolvedFresh = new List<long>(2);
                        resolvedFresh.Add(fid);
                        continue;
                    }
                    if (accountedOffBoardThreatIds.Contains(fid) || _roundTracker.IsDeferredToNextRound(fid))
                    {
                        continue;
                    }
                    if (_lastExplicitSpawnByUnit.TryGetValue(fid, out var freshFp))
                    {
                        if (freshFp.Retired ||
                            (freshFp.HasHp && freshFp.Hp <= 0) ||
                            (MonsterDiceModel.IsNonMovementCombatHero(freshFp.HeroId) && !MonsterDiceModel.HasModeledDirectDamageAbility(freshFp.HeroId)) ||
                            (MonsterClassifier.TryClassifyAggressive(freshFp.MonsterType) == false && !MonsterDiceModel.HasModeledDirectDamageAbility(freshFp.HeroId)) ||
                            (freshFp.HeroId == 1004 && IsBossKnownSleeping(fid)))
                        {
                            continue;
                        }
                    }
                    else if (_memories.TryGetValue(fid, out var freshMem))
                    {
                        bool hasDirect = MonsterDiceModel.HasModeledDirectDamageAbility(freshMem.LastHeroId);
                        if ((freshMem.LastHasHp && freshMem.LastHp <= 0) ||
                            (!freshMem.LastIsNormalAggressive && !hasDirect) ||
                            (freshMem.LastIsThief && !hasDirect) ||
                            (MonsterDiceModel.IsNonMovementCombatHero(freshMem.LastHeroId) && !hasDirect) ||
                            (freshMem.LastHeroId == 1004 && IsBossKnownSleeping(fid)))
                        {
                            continue;
                        }
                    }
                    threatRosterIncomplete = true;
                }
                if (resolvedFresh != null)
                {
                    for (int ri = 0; ri < resolvedFresh.Count; ri++)
                    {
                        _freshSpawnedMonsterIds.Remove(resolvedFresh[ri]);
                    }
                }
            }
            if (_quarantinedMonsterIds.Count > 0)
            {
                List<long> resolvedQuarantined = null;
                foreach (long qid in _quarantinedMonsterIds)
                {
                    if (exportedOnBoardThreatIds.Contains(qid) ||
                        _presenceLedger.IsMarkedDisappeared(qid) ||
                        explicitDeadMonsterIds.Contains(qid) ||
                        _retiredMonsterSec.ContainsKey(qid) ||
                        _retiredZeroHpWardenIds.Contains(qid) ||
                        _retiredLethalMonsterByUnit.ContainsKey(qid) ||
                        (_hasExpectedFullSnapshotMonsters &&
                         !_expectedFullSnapshotMonsters.ContainsKey(qid) &&
                         !_lastExplicitSpawnByUnit.ContainsKey(qid)))
                    {
                        if (resolvedQuarantined == null) resolvedQuarantined = new List<long>(2);
                        resolvedQuarantined.Add(qid);
                        continue;
                    }
                    // D4-M3: Honor passive/non-attacker/sleeping exemptions consistently from BOTH quarantined
                    // metadata and active memories so hidden passive units never overstate roster uncertainty.
                    if (_quarantinedMonsterMetaByUnit.TryGetValue(qid, out var qMeta))
                    {
                        bool qHasDirect = MonsterDiceModel.HasModeledDirectDamageAbility(qMeta.HeroId);
                        if ((MonsterDiceModel.IsNonMovementCombatHero(qMeta.HeroId) && !qHasDirect) ||
                            (MonsterClassifier.TryClassifyAggressive(qMeta.MonsterType) == false && !qHasDirect) ||
                            (qMeta.HeroId == 1004 && IsBossKnownSleeping(qid)))
                        {
                            continue;
                        }
                    }
                    if (_memories.TryGetValue(qid, out var qMem))
                    {
                        bool qMemHasDirect = MonsterDiceModel.HasModeledDirectDamageAbility(qMem.LastHeroId);
                        if ((!qMem.LastIsNormalAggressive && !qMemHasDirect) ||
                            (qMem.LastIsThief && !qMemHasDirect) ||
                            (MonsterDiceModel.IsNonMovementCombatHero(qMem.LastHeroId) && !qMemHasDirect) ||
                            (qMem.LastHeroId == 1004 && IsBossKnownSleeping(qid)))
                        {
                            continue;
                        }
                    }
                    threatRosterIncomplete = true;
                }
                if (resolvedQuarantined != null)
                {
                    for (int qi = 0; qi < resolvedQuarantined.Count; qi++)
                    {
                        _quarantinedMonsterIds.Remove(resolvedQuarantined[qi]);
                        _quarantinedMonsterMetaByUnit.Remove(resolvedQuarantined[qi]);
                    }
                }
            }
            _latestThreatRosterIncomplete = threatRosterIncomplete;

            RecordRosterObservations(curLayoutGen, preProjectionRevision, conflictingUnitIds.Count > 0, curActorId, acceptedRound, turnSeq);
            PublishCompletedMonsterIdentities();
            PublishCombatCaptureContext(players, logicalMonsters, curLayoutGen, curActorId, acceptedRound);
            _snapshotArrowReadsByMonster.Clear();
            RecordUnappliedBundleWatermarks(hpBaselineObservedSeq);
            // R9-M8: Release reference-bearing roster/reconcile/logical scratch entries immediately after sync
            // while retaining underlying list capacity for the next 120ms tick.
            _rosterEntriesBuf.Clear();
            _reconcileBuf.Clear();
            _snapLogicalMonstersBuf.Clear();
            _snapNameLookupBuf.Clear();
        }

        private void PublishCombatCaptureContext(
            List<TrackedPlayer> players,
            List<LiveMonsterInfo> logicalMonsters,
            int curLayoutGen,
            long curActorId,
            int acceptedRound)
        {
            var unitLands = new Dictionary<long, int>(players.Count + logicalMonsters.Count + 4);
            var heroIds = new HashSet<long>();
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p == null || p.PlayerId <= 0) continue;
                heroIds.Add(p.PlayerId);
                if (p.LandId >= 0) unitLands[p.PlayerId] = p.LandId;
            }
            for (int i = 0; i < logicalMonsters.Count; i++)
            {
                var lm = logicalMonsters[i];
                if (lm == null || lm.State == null || lm.State.MonsterId <= 0) continue;
                if (lm.State.CurrentLandId >= 0) unitLands[lm.State.MonsterId] = lm.State.CurrentLandId;
            }
            foreach (var kv in _latestLogicalLandByUnit)
            {
                if (kv.Value.LayoutGen == curLayoutGen && kv.Value.LandId >= 0 && !unitLands.ContainsKey(kv.Key))
                {
                    int resolvedLand = ResolveMonsterLandAfterWalk(kv.Key, kv.Value.LandId, curLayoutGen);
                    if (resolvedLand >= 0) unitLands[kv.Key] = resolvedLand;
                }
            }

            var bossMarks = new Dictionary<long, IReadOnlyList<LiveBuffEntry>>(players.Count + 2);
            for (int i = 0; i < _rosterEntriesBuf.Count; i++)
            {
                var entry = _rosterEntriesBuf[i];
                if (entry.UnitId <= 0 || _reconnectReconciler.IsAwaitingReplacement(entry.UnitId)) continue;
                if (entry.CharType == CharacterType.Hero) heroIds.Add(entry.UnitId);
                if (TryReadDirectLiveBuffEntriesInto(entry.Pd, _liveBuffScratchBuf))
                {
                    List<LiveBuffEntry> marks = null;
                    for (int bi = 0; bi < _liveBuffScratchBuf.Count; bi++)
                    {
                        var be = _liveBuffScratchBuf[bi];
                        if (be.BuffId == 2101001 || be.BuffId == 10470101)
                        {
                            if (marks == null) marks = new List<LiveBuffEntry>(2);
                            marks.Add(be);
                        }
                    }
                    bossMarks[entry.UnitId] = marks != null
                        ? (IReadOnlyList<LiveBuffEntry>)marks
                        : Array.Empty<LiveBuffEntry>();
                }
            }
            _liveBuffScratchBuf.Clear();

            AtomicWrite(ref _combatCaptureContext, new CombatCaptureContext(
                _matchRoomId,
                _matchStartTime,
                curLayoutGen,
                curActorId > 0 ? curActorId : _roundTracker.ActiveActorId,
                acceptedRound,
                unitLands,
                bossMarks,
                heroIds,
                _lastDrainedPresenceSeq));
        }

        private void ReconcileWardenPhaseTwoHp(long id, BattlePlayerData pd)
        {
            // The reveal can replace the live pool without another 1018. A phase-one
            // 1040 must not override the larger pool or seed a phase-two damage delta.
            if (!_eventMaxHpByUnit.TryGetValue(id, out int oldMax) || oldMax <= 0 || oldMax >= 100 ||
                _presenceLedger.IsMarkedDisappeared(id) || _reconnectReconciler.IsAwaitingReplacement(id) ||
                _reconnectReconciler.IsAwaitingPendingSpawnReplacement(id) ||
                !HasPositiveLiveHp(pd, requirePhaseTwo: true)) return;

            _eventHpByUnit.Remove(id);
            _eventMaxHpByUnit.Remove(id);
            _arrivalLethalHpSeqByUnit.Remove(id);
            _lastLethalEventHpOrderSeqByUnit.Remove(id);
            SafeHp(pd, out int hp, out int cap, out _, out _);
            _observedHpBaselineByUnit[id] = (hp, cap, _lastDrainedPresenceSeq);
            _appliedStateRevision++;
        }

        private void ResolveArrivalLethals(
            double snapNowSec,
            HashSet<long> explicitDeadMonsterIds,
            HashSet<long> arrivalSuspendedWardenIds)
        {
            if (_arrivalLethalHpSeqByUnit.Count == 0) return;
            // NEVER call RetireMonster inside foreach (RetireMonster removes from _arrivalLethalHpSeqByUnit,
            // which throws InvalidOperationException on Unity Mono!). Bind lethal evidence to protocol
            // incarnation first and attach a concrete Hero ONLY when NOT awaiting replacement!
            // Retain unresolved non-present entries so a lethal arrival before first roster projection is NOT forgotten!
            List<long> resolvedLethalIds = null;
            foreach (var kvLethal in _arrivalLethalHpSeqByUnit)
            {
                long lethalId = kvLethal.Key;
                long lethalSeq = kvLethal.Value;
                if (IsAbsorbed(lethalId)) continue;
                if (_presenceLedger.IsMarkedDisappeared(lethalId) ||
                    _incarnationGate.IsSupersededByClosure(lethalId, lethalSeq) ||
                    !_eventHpByUnit.TryGetValue(lethalId, out int evHp) ||
                    evHp > 0)
                {
                    if (resolvedLethalIds == null) resolvedLethalIds = new List<long>(4);
                    resolvedLethalIds.Add(lethalId);
                    continue;
                }

                BattlePlayerData lethalPd = null;
                CharacterType lethalType = CharacterType.None;
                for (int i = 0; i < _rosterEntriesBuf.Count; i++)
                {
                    if (_rosterEntriesBuf[i].UnitId == lethalId)
                    {
                        lethalPd = _rosterEntriesBuf[i].Pd;
                        lethalType = _rosterEntriesBuf[i].CharType;
                        break;
                    }
                }
                bool awaitingRep = _reconnectReconciler.IsAwaitingReplacement(lethalId) ||
                                   _reconnectReconciler.IsAwaitingPendingSpawnReplacement(lethalId);
                object lethalHeroRef = null;
                if (!awaitingRep)
                {
                    try { lethalHeroRef = lethalPd != null && lethalPd.player != null ? lethalPd.player.Hero : null; } catch { }
                }

                bool isHeroUnit = lethalType == CharacterType.Hero ||
                                  (lethalType == CharacterType.None && _knownPlayerIds.Contains(lethalId));
                if (isHeroUnit)
                {
                    _confirmedLethalHeroByUnit[lethalId] = new LethalIncarnationRecord
                    {
                        EventSeq = lethalSeq,
                        BoundHeroRef = lethalHeroRef != null ? new WeakReference(lethalHeroRef) : null,
                        HasBoundHeroRef = lethalHeroRef != null
                    };
                    if (resolvedLethalIds == null) resolvedLethalIds = new List<long>(4);
                    resolvedLethalIds.Add(lethalId);
                    continue;
                }

                bool isMonsterUnit = lethalType == CharacterType.Monster ||
                                     (lethalType == CharacterType.None && _memories.ContainsKey(lethalId));
                if (!isMonsterUnit)
                {
                    // Unit has not yet projected onto the roster or into _memories (e.g. fresh 1018 spawn
                    // that took deferred lethal damage before its model appeared): retain until projected!
                    continue;
                }

                if (resolvedLethalIds == null) resolvedLethalIds = new List<long>(4);
                resolvedLethalIds.Add(lethalId);

                if (awaitingRep)
                {
                    // Do NOT bind or retire against the outgoing Hero object: store an unresolved incarnation
                    // lethal record so it binds strictly once the replacement Hero object is accepted!
                    _retiredLethalMonsterByUnit[lethalId] = new LethalIncarnationRecord
                    {
                        EventSeq = lethalSeq,
                        BoundHeroRef = null,
                        HasBoundHeroRef = false
                    };
                    continue;
                }

                int dyingHeroId = lethalPd != null ? SafeHeroId(lethalPd) : (_memories.TryGetValue(lethalId, out var lm) ? lm.LastHeroId : 0);
                int dyingMaxHp = 0;
                if (lethalPd != null) SafeHp(lethalPd, out _, out dyingMaxHp, out _, out _);
                // D4-H5 / D5-H6: Share the unified first-sighting Phase-1 Warden revival window with ResolveArrivalLethals,
                // carrying the lethal event sequence cutoff so stale positive HP cannot prematurely clear suspension!
                if (EvaluateZeroHpWardenRevive(
                    lethalId, lethalPd, dyingHeroId, dyingMaxHp, snapNowSec,
                    allowStartTimer: true,
                    allowFirstSighting: true,
                    anyPlayerHasTrueCulprit: _lastAcceptedTrueCulpritIds.Count > 0,
                    lethalEventSeq: lethalSeq))
                {
                    arrivalSuspendedWardenIds.Add(lethalId);
                }
                else
                {
                    if (dyingHeroId == 1067 || (_memories.TryGetValue(lethalId, out var lm2) && lm2.LastHeroId == 1067))
                    {
                        _retiredZeroHpWardenIds.Add(lethalId);
                    }
                    if (!IsLivePropertyZeroOrDead(lethalPd))
                    {
                        _retiredLethalMonsterByUnit[lethalId] = new LethalIncarnationRecord
                        {
                            EventSeq = lethalSeq,
                            BoundHeroRef = lethalHeroRef != null ? new WeakReference(lethalHeroRef) : null,
                            HasBoundHeroRef = lethalHeroRef != null
                        };
                    }
                    else
                    {
                        _retiredLethalMonsterByUnit.Remove(lethalId);
                    }
                    explicitDeadMonsterIds.Add(lethalId);
                }
            }
            if (resolvedLethalIds != null)
            {
                for (int i = 0; i < resolvedLethalIds.Count; i++)
                {
                    _arrivalLethalHpSeqByUnit.Remove(resolvedLethalIds[i]);
                }
            }
        }

        private void RecordQuarantinedMonsterMetadata(long monsterId, BattlePlayerData pd)
        {
            if (monsterId <= 0 || pd == null) return;
            int hid = SafeHeroId(pd);
            int mtype = 0;
            try
            {
                var h = pd.player != null ? pd.player.Hero : null;
                if (h != null) mtype = (int)h.MonsterType;
            }
            catch { }
            if (hid > 0 || mtype > 0)
            {
                _quarantinedMonsterMetaByUnit[monsterId] = (hid, mtype);
            }
        }

        private static bool IsMatchingArchivedHeroRef(List<ExplicitSpawnFingerprint> archived, object liveHeroRef)
        {
            if (archived == null || liveHeroRef == null) return false;
            for (int i = 0; i < archived.Count; i++)
            {
                var fp = archived[i];
                if (fp.HasBoundHeroRef && fp.BoundHeroRef != null && ReferenceEquals(fp.BoundHeroRef.Target, liveHeroRef))
                    return true;
            }
            return false;
        }

        private void AddRosterEntry(BattlePlayerData pd, long uid, CharacterType type, object heroRef,
            HashSet<long> presentUnitIds, ref List<long> confirmedAbsentHeroIds)
        {
            if (type == CharacterType.Monster ? IsOmittedOutgoingMonster(uid, heroRef) :
                _reconnectReconciler.IsRemovedReference(uid, heroRef))
            {
                presentUnitIds.Remove(uid);
                if (type == CharacterType.Hero)
                {
                    // Partial samples merge into the controller's previous roster. Explicitly
                    // retire its cached target even if other replacements are still pending.
                    if (confirmedAbsentHeroIds == null) confirmedAbsentHeroIds = new List<long>(4);
                    confirmedAbsentHeroIds.Add(uid);
                    _knownPlayerIds.Remove(uid);
                    _knownPlayerCount = _knownPlayerIds.Count;
                    _missingHeroAuthoritativeFrames.Remove(uid);
                    _lastKnownPlayerAlive.Remove(uid);
                    _confirmedHeroFields.Remove(uid);
                    _lastAcceptedTrueCulpritIds.Remove(uid);
                    if (heroRef is party.model.Hero hero &&
                        _lastAcceptedHeroIdToPlayerId.TryGetValue(hero.HeroId, out long cached) && cached == uid)
                        _lastAcceptedHeroIdToPlayerId.Remove(hero.HeroId);
                }
                return;
            }
            _rosterEntriesBuf.Add((pd, uid, type));
            if (heroRef != null) _reconcileBuf.Add((uid, heroRef));
        }

        private void PrepareMonsterNames(
            BoardGraph board,
            HashSet<long> explicitDeadMonsterIds,
            HashSet<long> arrivalSuspendedWardenIds,
            out Dictionary<long, (string Name, bool IsProvisional)> snapshotNameLookup,
            out HashSet<long> quarantinedHiddenIds,
            out Dictionary<long, int> batchSpawnSeq,
            out Dictionary<long, int> batchNameOrd)
        {
            // Single name lookup per living monster: carry (Name, IsProvisional, SpawnSeq, NameOrd) into the main loop
            // and apply simultaneous provisional->authoritative / hero-replacement rebinds in strict SpawnSequence order.
            List<long> newlyDiscoveredIds = null;
            snapshotNameLookup = _snapNameLookupBuf;
            snapshotNameLookup.Clear();
            quarantinedHiddenIds = _snapQuarantinedHiddenIdsBuf;
            quarantinedHiddenIds.Clear();
            List<(long Id, int SpawnSeq, string Name)> pendingRebinds = null;
            for (int i = 0; i < _rosterEntriesBuf.Count; i++)
            {
                var entry = _rosterEntriesBuf[i];
                if (entry.CharType != CharacterType.Monster) continue;
                var pd = entry.Pd;
                long mid = entry.UnitId;
                if (snapshotNameLookup.ContainsKey(mid)) continue;
                TryResolvePendingAmbiguousSpawn(mid, pd, MonotonicSeconds());
                if (explicitDeadMonsterIds.Contains(mid) || arrivalSuspendedWardenIds.Contains(mid)) continue;
                // Strict order: (1) explicit Disappear, (2) pending same-ID 1018 spawn replacement / retired lethal object,
                // (3) confirmed HP death (with instant-revive suspension), (4) presence/quarantine check.
                if (_presenceLedger.IsMarkedDisappeared(mid)) continue;
                if (IsRetiredLethalMonsterStillSameObject(mid, pd)) continue;
                if (_reconnectReconciler.IsAwaitingReplacement(mid)) continue;
                if (!TryCheckRosterMonsterAlive(pd, out bool alive) || !alive) continue;
                bool suspended = (_memories.TryGetValue(mid, out var nameSuspMem) && nameSuspMem.IsZeroHpSuspended) ||
                                 _firstSightingWardenReviveUntilSec.ContainsKey(mid);
                if (suspended && !HasFreshPositiveHpForRevival(pd, mid, nameSuspMem)) continue;
                if ((suspended || _retiredZeroHpWardenIds.Contains(mid)) && !_reconnectReconciler.IsAwaitingReplacement(mid))
                {
                    _quarantinedMonsterIds.Remove(mid);
                    _quarantinedMonsterMetaByUnit.Remove(mid);
                    _freshSpawnVisibilityExemptIds.Add(mid);
                }

                var vis = TryGetAnimatorVisibility(pd);
                if (EvaluateMonsterPresence(mid, pd, board, vis, allowRecordQuarantine: true) != UnitPresenceStatus.Present)
                {
                    quarantinedHiddenIds.Add(mid);
                    RecordQuarantinedMonsterMetadata(mid, pd);
                    continue;
                }

                int liveHeroId = SafeHeroId(pd);
                string resolvedName = ResolveMonsterName(pd, liveHeroId, out bool isProv);
                snapshotNameLookup[mid] = (resolvedName, isProv);

                if (!_memories.TryGetValue(mid, out var existingMem))
                {
                    if (newlyDiscoveredIds == null) newlyDiscoveredIds = new List<long>(4);
                    newlyDiscoveredIds.Add(mid);
                }
                else
                {
                    bool heroTypeChanged = existingMem.LastHeroId > 0 && liveHeroId > 0 && existingMem.LastHeroId != liveHeroId;
                    bool replacedWithDifferentName = (_replacedUnitIdsThisSample.Contains(mid) || heroTypeChanged) &&
                                                     !isProv &&
                                                     !string.Equals(existingMem.NameBucket, resolvedName, StringComparison.Ordinal);
                    if ((existingMem.NameBucketIsProvisional && !isProv && !string.Equals(existingMem.NameBucket, resolvedName, StringComparison.Ordinal)) ||
                        (string.Equals(existingMem.NameBucket, "怪物", StringComparison.Ordinal) && !string.Equals(resolvedName, "怪物", StringComparison.Ordinal)) ||
                        replacedWithDifferentName)
                    {
                        if (pendingRebinds == null) pendingRebinds = new List<(long, int, string)>(4);
                        pendingRebinds.Add((mid, existingMem.SpawnSequence, resolvedName));
                    }
                }
            }

            if (pendingRebinds != null && pendingRebinds.Count > 0)
            {
                pendingRebinds.Sort((a, b) =>
                {
                    int cmp = a.SpawnSeq.CompareTo(b.SpawnSeq);
                    return cmp != 0 ? cmp : a.Id.CompareTo(b.Id);
                });
                for (int i = 0; i < pendingRebinds.Count; i++)
                {
                    var rb = pendingRebinds[i];
                    var em = _memories[rb.Id];
                    em.NameBucket = rb.Name;
                    em.NameOrdinal = AllocateNameOrdinal(rb.Name);
                    em.NameBucketIsProvisional = snapshotNameLookup[rb.Id].IsProvisional;
                }
            }

            batchSpawnSeq = null;
            batchNameOrd = null;
            if (newlyDiscoveredIds != null && newlyDiscoveredIds.Count > 0)
            {
                MonsterActionOrder.OrderBatchedNewSpawnIds(newlyDiscoveredIds);
                batchSpawnSeq = new Dictionary<long, int>(newlyDiscoveredIds.Count);
                batchNameOrd = new Dictionary<long, int>(newlyDiscoveredIds.Count);
                for (int i = 0; i < newlyDiscoveredIds.Count; i++)
                {
                    long nid = newlyDiscoveredIds[i];
                    batchSpawnSeq[nid] = _nextSpawnSequence++;
                    batchNameOrd[nid] = AllocateNameOrdinal(snapshotNameLookup[nid].Name);
                }
            }
        }

        private void RecordRosterObservations(
            int curLayoutGen,
            long preProjectionRevision,
            bool hasConflictingIds,
            long curActorId,
            int acceptedRound,
            int turnSeq)
        {
            // Capture raw per-roster-ID observations keyed to preProjectionRevision + accepted turn state so
            // arrival effects OR stationary actor/round transitions trigger an immediate follow-up sync!
            _syncDirtyTracker.BeginSnapshot(curLayoutGen, preProjectionRevision, hasConflictingIds, curActorId, acceptedRound, turnSeq);
            var recordedHeroIds = _snapRecordedHeroIdsBuf; recordedHeroIds.Clear();
            var recordedMonsterIds = _snapRecordedMonsterIdsBuf; recordedMonsterIds.Clear();
            for (int i = 0; i < _rosterEntriesBuf.Count; i++)
            {
                try
                {
                    var entry = _rosterEntriesBuf[i];
                    if (entry.CharType == CharacterType.Hero && recordedHeroIds.Add(entry.UnitId))
                        _syncDirtyTracker.RecordHero(entry.UnitId, ReadRawHeroSyncObservation(entry.UnitId, entry.Pd));
                    else if (entry.CharType == CharacterType.Monster && recordedMonsterIds.Add(entry.UnitId))
                        _syncDirtyTracker.RecordMonster(entry.UnitId, ReadRawMonsterSyncObservation(entry.UnitId, entry.Pd, useSnapshotArrowCache: true));
                }
                catch { }
            }
        }

        private void RecordUnappliedBundleWatermarks(long hpBaselineObservedSeq)
        {
            // Record confirmed-unapplied sequence watermarks for active 1096 bundles still intact in
            // ActionLogic._MoveAttrDict so their deferred HP deltas apply cleanly against the exact
            // pre-application live HP baseline without ever double-subtracting!
            if (_skillMoveBundles.Count > 0 && hpBaselineObservedSeq > 0 && TryReadActionLogicMoveAttrDict(out var postMoveAttrDict))
            {
                foreach (var b in _skillMoveBundles.ActiveBundles)
                {
                    if (b == null || b.RawMsgRef == null || b.RemainingByLandId.Count == 0) continue;
                    if (!postMoveAttrDict.TryGetValue(b.MoverId, out var liveMsg) ||
                        liveMsg == null ||
                        !ReferenceEquals(liveMsg, b.RawMsgRef) ||
                        liveMsg.EffectData == null)
                    {
                        continue;
                    }
                    bool allRemainingStillUnapplied = true;
                    foreach (int landKey in b.RemainingByLandId.Keys)
                    {
                        if (!liveMsg.EffectData.ContainsKey(landKey))
                        {
                            allRemainingStillUnapplied = false;
                            break;
                        }
                    }
                    if (allRemainingStillUnapplied && hpBaselineObservedSeq > b.LastConfirmedUnappliedSeq)
                    {
                        b.LastConfirmedUnappliedSeq = hpBaselineObservedSeq;
                    }
                }
            }
        }

        private void ResetAbsenceCountersOnIndeterminateRoster()
        {
            _missingHeroAuthoritativeFrames.Clear();
            foreach (var m in _memories.Values)
            {
                m.MissingAuthoritativeFrames = 0;
            }
        }

        private static void PruneHeroPendingKeys<T>(Dictionary<long, List<T>> map, HashSet<long> heroIds)
        {
            if (map.Count == 0 || heroIds.Count == 0) return;
            List<long> toRemove = null;
            foreach (long k in map.Keys)
            {
                if (heroIds.Contains(k))
                {
                    if (toRemove == null) toRemove = new List<long>();
                    toRemove.Add(k);
                }
            }
            if (toRemove != null)
            {
                for (int i = 0; i < toRemove.Count; i++) map.Remove(toRemove[i]);
            }
        }

        private int AllocateNameOrdinal(string name)
        {
            string key = name ?? string.Empty;
            _nextNameOrdinalByName.TryGetValue(key, out int nextOrd);
            nextOrd++;
            _nextNameOrdinalByName[key] = nextOrd;
            if (nextOrd >= 2) _disambiguatedNames.Add(key);
            return nextOrd;
        }

        private void RecordExpiredWardenZeroHpRetirement(
            long mid,
            BattlePlayerData pd,
            int dyingHeroId,
            bool isAlive,
            bool isCurrentlySuspendedWarden,
            bool sawZeroLiveHpBeforeCheck,
            long hpBaselineObservedSeq)
        {
            if (dyingHeroId == 1067 || (_memories.TryGetValue(mid, out var expiredMem) && expiredMem.LastHeroId == 1067))
            {
                _retiredZeroHpWardenIds.Add(mid);
            }
            // Retain the retired Hero identity ONLY when live Property.HP remained stale positive
            // (never transitioned to 0/Dead yet) so the next sample cannot recreate the same corpse!
            // Once live Property.HP IS 0/Dead, the live roster already acknowledges death — do NOT
            // bind _retiredLethalMonsterByUnit, otherwise a later in-place 0 -> positive revival on
            // the same Hero object (CharacterShowComponent_1067.Resurrection) is permanently hidden!
            if (isAlive && !sawZeroLiveHpBeforeCheck && (isCurrentlySuspendedWarden || dyingHeroId == 1067))
            {
                object expiredHeroRef = null;
                try { expiredHeroRef = pd != null && pd.player != null ? pd.player.Hero : null; } catch { }
                if (expiredHeroRef == null && _memories.TryGetValue(mid, out var expRefMem))
                    expiredHeroRef = expRefMem.LastHeroRef;
                if (expiredHeroRef != null)
                {
                    _retiredLethalMonsterByUnit[mid] = new LethalIncarnationRecord
                    {
                        EventSeq = hpBaselineObservedSeq,
                        ExpiredPhaseOne = isCurrentlySuspendedWarden,
                        BoundHeroRef = new WeakReference(expiredHeroRef),
                        HasBoundHeroRef = true
                    };
                }
            }
            else
            {
                _retiredLethalMonsterByUnit.Remove(mid);
            }
        }

        private void ClearWardenSuspensionOnConfirmedPositiveHp(long mid, MonsterMemory existingWardenMem)
        {
            // D6-H1: Clear first-sighting suspension independently and only mutate existingWardenMem when non-null.
            if (_retiredZeroHpWardenIds.Remove(mid) || _firstSightingWardenReviveUntilSec.ContainsKey(mid) ||
                (existingWardenMem != null && existingWardenMem.IsZeroHpSuspended))
                ForgetAcknowledgedLethalHp(mid);
            _firstSightingWardenReviveUntilSec.Remove(mid);
            if (existingWardenMem != null && existingWardenMem.IsZeroHpSuspended)
            {
                existingWardenMem.ZeroHpSuspendedSinceSec = -1.0;
                existingWardenMem.SawZeroLiveHpDuringSuspension = false;
            }
        }

        private void ResolveBoss1004PhaseForSnapshot(long mid, out bool isDormantSleeping, out bool boss1004PhaseUnknown)
        {
            // D3-H8 / D4-H6 / D5-H5 / D6-M3: Resolve Pirate King 1004 dormant/awake phase strictly from
            // authoritative snapshots or observed wake/sleep events! Shipped BossSleepS2C leaves
            // Room.PveBossActive=true untouched, so on late-enable (no observed wake/sleep or snapshot)
            // we MUST keep phase unknown rather than falsely promoting the stale room flag as confirmed awake!
            if (IsBossKnownAwake(mid))
            {
                isDormantSleeping = false;
                boss1004PhaseUnknown = false;
            }
            else if (IsBossKnownSleeping(mid))
            {
                isDormantSleeping = true;
                boss1004PhaseUnknown = false;
            }
            else
            {
                isDormantSleeping = false;
                boss1004PhaseUnknown = true;
            }
        }

        private LiveMonsterInfo BuildRememberedPlaceholderMonster(long mid, MonsterMemory m, long curActorId)
        {
            bool isActing = (curActorId == mid);
            var phBuff = _unitBuffLedgers.TryGetValue(mid, out var phLedger) ? phLedger.BuildSummary() : default;
            var phDice = MonsterDiceModel.ResolveDiceMode(m.LastHeroId, phBuff);
            bool phHasCompleteBuffs = phLedger != null && phLedger.HasCompleteInventory;
            // R6-H4: Propagate recorded Boss 1004 dormant/awake/unknown phase into remembered off-board placeholders
            // so a sleeping Pirate omitted from a live sample is NEVER promoted to a certain awake killer!
            bool phDormantSleeping = false;
            bool phBoss1004PhaseUnknown = false;
            if (m.LastHeroId == 1004)
            {
                ResolveBoss1004PhaseForSnapshot(mid, out phDormantSleeping, out phBoss1004PhaseUnknown);
            }
            bool phUnknown1032Unlock = m.LastHeroId == 1032 && !phBuff.HasUnlock1032Buff && !phHasCompleteBuffs;
            bool phInitiatesMovementCombat = !phDormantSleeping &&
                MonsterDiceModel.CanInitiateMovementCombat(m.LastHeroId, m.LastIsNormalAggressive, m.LastIsThief, phDice);
            bool phUnresolved = !phDormantSleeping &&
                                (m.LastHasUnresolvedCombatState ||
                                 phUnknown1032Unlock ||
                                 phBoss1004PhaseUnknown ||
                                 _buffOverflowPendingReseedByUnit.ContainsKey(mid) ||
                                 _inferredAmbiguousReseedUnits.Contains(mid));
            ResolveMonsterActiveSkillDisplayCd(null, mid, m.LastHeroId, awaitingHeroReplacement: false, out int phActiveSkillCd, out bool phActiveSkillCdKnown, out int phActiveSkillCdCap);
            return new LiveMonsterInfo
            {
                State = new MonsterState
                {
                    MonsterId = mid,
                    Name = m.NameBucket,
                    DisplayName = m.NameBucket,
                    HeroId = m.LastHeroId,
                    Hp = m.LastHp,
                    MaxHp = m.LastMaxHp,
                    HasHp = m.LastHasHp,
                    Has1071HighDiffPassive = phBuff.HasGawuHighDiffPassiveBuff,
                    EnhancedMagic1078Stacks = phBuff.EnhancedMagic1078Stacks,
                    Has1018ExtremeMartialLawPassive = phBuff.Has1018ExtremeMartialLawPassive,
                    Has1019ExtremeCounterPassive = phBuff.Has1019ExtremeCounterPassive,
                    HasCompleteBuffInventory = phHasCompleteBuffs,
                    ActiveSkillDisabledThisRound = IsAzusa1026DisabledThisRound(mid, m.LastHeroId),
                    IsNormalAggressive = m.LastIsNormalAggressive,
                    IsThief = m.LastIsThief,
                    InitiatesMovementCombat = phInitiatesMovementCombat,
                    IsDormantSleeping = phDormantSleeping,
                    HasUnresolvedCombatState = phUnresolved,
                    DiceMode = phDice,
                    ActiveSkillCooldownRemaining = phActiveSkillCd,
                    ActiveSkillCooldownKnown = phActiveSkillCdKnown,
                    ActiveSkillCooldownCap = phActiveSkillCdCap,
                    ActionWeight = m.LastActionWeight,
                    SpawnSequence = m.SpawnSequence,
                    TailAppendOrder = _roundTracker.GetTailAppendOrder(mid),
                    DeferredToNextRound = !isActing && _roundTracker.IsDeferredToNextRound(mid),
                    NameOrdinal = m.NameOrdinal,
                    NameGroupDisambiguated = _disambiguatedNames.Contains(m.NameBucket),
                    IsCurrentlyActing = isActing,
                    HasActedThisRound = !isActing && _roundTracker.HasActedThisRound(mid),
                    CurrentLandId = -1
                },
                CharacterRef = null
            };
        }

        internal void PopulateLogicalThreatRoster(
            IReadOnlyList<LiveMonsterInfo> logicalMonsters,
            List<LiveMonsterInfo> renderedMonsters,
            HashSet<long> exportedOnBoardThreatIds,
            ref bool threatRosterIncomplete)
        {
            PopulateLogicalThreatRosterWithAccounting(
                logicalMonsters, renderedMonsters, exportedOnBoardThreatIds, accountedOffBoardThreatIds: null, ref threatRosterIncomplete);
        }

        internal void PopulateLogicalThreatRosterWithAccounting(
            IReadOnlyList<LiveMonsterInfo> logicalMonsters,
            List<LiveMonsterInfo> renderedMonsters,
            HashSet<long> exportedOnBoardThreatIds,
            HashSet<long> accountedOffBoardThreatIds,
            ref bool threatRosterIncomplete)
        {
            _latestLogicalThreatMonsters.Clear();
            if (logicalMonsters == null) return;
            for (int i = 0; i < logicalMonsters.Count; i++)
            {
                var lm = logicalMonsters[i];
                if (lm.State != null)
                {
                    if (lm.State.CurrentLandId >= 0)
                    {
                        _latestLogicalThreatMonsters.Add(lm.State);
                        exportedOnBoardThreatIds?.Add(lm.State.MonsterId);
                    }
                    else if (lm.State.DeferredToNextRound)
                    {
                        // Deferred closing deployments do not act in the current round; account for them explicitly
                        // without falsely marking current-round landing forecasts incomplete!
                        accountedOffBoardThreatIds?.Add(lm.State.MonsterId);
                    }
                    else
                    {
                        bool aliveUpcomingNonDormant =
                            !lm.State.IsDormantSleeping &&
                            !lm.State.IsCurrentlyActing &&
                            !lm.State.HasActedThisRound &&
                            !lm.State.DeferredToNextRound &&
                            (!lm.State.HasHp || lm.State.Hp > 0);
                        bool keepOffBoardSkillCaster =
                            aliveUpcomingNonDormant &&
                            (MonsterDiceModel.HasUpcomingModeledActiveSkill(lm.State.HeroId) ||
                             MonsterDiceModel.HasModeledDirectDamageAbility(lm.State.HeroId) ||
                             lm.State.HeroId == MonsterDiceModel.HeroIdSecurityOfficer_1018);
                        // R6-H2: Retain identified living upcoming off-board combatants at their exact action rank
                        // EVEN when HasUnresolvedCombatState is true (e.g. unknown move points) so earlier unplaced
                        // Guards still widen HP bounds before subsequent skills (like Pirate), while ALSO setting
                        // threatRosterIncomplete = true for the unresolved combat fields!
                        bool keepOffBoardCombatant =
                            aliveUpcomingNonDormant &&
                            lm.State.InitiatesMovementCombat &&
                            MonsterDiceModel.CanInitiateMovementCombat(
                                lm.State.HeroId, lm.State.IsNormalAggressive, lm.State.IsThief, lm.State.DiceMode);
                        if (keepOffBoardSkillCaster)
                        {
                            // R4-H2 + R5-M5: Always preserve living off-board casters in the logical threat roster
                            // with their hero, cooldown, and action order, and ONLY raise global threatRosterIncomplete
                            // when the off-board caster can actually cast this turn or has unresolved combat state!
                            _latestLogicalThreatMonsters.Add(lm.State);
                            accountedOffBoardThreatIds?.Add(lm.State.MonsterId);
                            if (CanOffBoardCasterTriggerSkillThisTurn(lm.State, _currentDifficulty) ||
                                lm.State.HasUnresolvedCombatState)
                            {
                                threatRosterIncomplete = true;
                            }
                        }
                        else if (keepOffBoardCombatant)
                        {
                            _latestLogicalThreatMonsters.Add(lm.State);
                            accountedOffBoardThreatIds?.Add(lm.State.MonsterId);
                            if (lm.State.HasUnresolvedCombatState)
                            {
                                threatRosterIncomplete = true;
                            }
                        }
                        else if (ShouldFlagOffBoardMonsterIncompleteForDifficulty(lm.State, _currentDifficulty))
                        {
                            // D4-H8 / D5-H9: Preserve off-board living attackers with unresolved combat fields (e.g. unplaced 1032)
                            // or currently acting off-board attackers!
                            threatRosterIncomplete = true;
                        }
                        else
                        {
                            // R6-M2: Explicitly accounted-for inactive/dormant/acted/dead off-board unit.
                            accountedOffBoardThreatIds?.Add(lm.State.MonsterId);
                        }
                    }
                }
                if (lm.CharacterRef != null && lm.State != null && lm.State.CurrentLandId >= 0)
                {
                    renderedMonsters?.Add(lm);
                }
            }
        }

        internal bool HasUnaccountedExpectedSnapshotOrSpawnThreat(
            HashSet<long> exportedOnBoardThreatIds,
            HashSet<long> accountedOffBoardThreatIds,
            HashSet<long> explicitDeadMonsterIds)
        {
            bool IsAccounted(long id) =>
                (exportedOnBoardThreatIds != null && exportedOnBoardThreatIds.Contains(id)) ||
                (accountedOffBoardThreatIds != null && accountedOffBoardThreatIds.Contains(id));

            if (_expectedFullSnapshotMonsters.Count > 0)
            {
                foreach (var kv in _expectedFullSnapshotMonsters)
                {
                    long eid = kv.Key;
                    var exp = kv.Value;
                    if (_presenceLedger.IsMarkedDisappeared(eid) ||
                        (explicitDeadMonsterIds != null && explicitDeadMonsterIds.Contains(eid)) ||
                        _retiredMonsterSec.ContainsKey(eid) ||
                        _retiredZeroHpWardenIds.Contains(eid) ||
                        _retiredLethalMonsterByUnit.ContainsKey(eid))
                    {
                        continue;
                    }
                    if (exp.HasHp && exp.Hp <= 0) continue;
                    if (_roundTracker.IsDeferredToNextRound(eid)) continue;
                    if (MonsterDiceModel.IsNonMovementCombatHero(exp.HeroId) && !MonsterDiceModel.HasModeledDirectDamageAbility(exp.HeroId)) continue;
                    if (MonsterClassifier.TryClassifyAggressive(exp.MonsterType) == false && !MonsterDiceModel.HasModeledDirectDamageAbility(exp.HeroId)) continue;
                    if (exp.HeroId == 1004 && IsBossKnownSleeping(eid)) continue;
                    if (!IsAccounted(eid)) return true;
                }
            }
            foreach (var kv in _lastExplicitSpawnByUnit)
            {
                long sid = kv.Key;
                var fp = kv.Value;
                if (fp.Retired || _presenceLedger.IsMarkedDisappeared(sid) ||
                    (explicitDeadMonsterIds != null && explicitDeadMonsterIds.Contains(sid)))
                    continue;
                if (fp.HasHp && fp.Hp <= 0) continue;
                if (_roundTracker.IsDeferredToNextRound(sid)) continue;
                if (MonsterDiceModel.IsNonMovementCombatHero(fp.HeroId) && !MonsterDiceModel.HasModeledDirectDamageAbility(fp.HeroId)) continue;
                if (MonsterClassifier.TryClassifyAggressive(fp.MonsterType) == false && !MonsterDiceModel.HasModeledDirectDamageAbility(fp.HeroId)) continue;
                if (fp.HeroId == 1004 && IsBossKnownSleeping(sid)) continue;
                if (!IsAccounted(sid)) return true;
            }
            if (_ambiguousDuplicateSpawnByUnit.Count > 0)
            {
                foreach (var kv in _ambiguousDuplicateSpawnByUnit)
                {
                    var amb = kv.Value;
                    if (amb.HasSpawnHp && amb.SpawnHp <= 0) continue;
                    if (MonsterDiceModel.IsNonMovementCombatHero(amb.SpawnHeroId) && !MonsterDiceModel.HasModeledDirectDamageAbility(amb.SpawnHeroId)) continue;
                    if (MonsterClassifier.TryClassifyAggressive(amb.SpawnMonsterType) == false && !MonsterDiceModel.HasModeledDirectDamageAbility(amb.SpawnHeroId)) continue;
                    if (amb.SpawnHeroId == 1004 && IsBossKnownSleeping(kv.Key)) continue;
                    if (!IsAccounted(kv.Key)) return true;
                }
            }
            return false;
        }

        private static bool CanOffBoardCasterTriggerSkillThisTurn(MonsterState st, int difficulty)
        {
            return LandingThreatPredictor.CanOffBoardMonsterTriggerSkillOrPassive(st, difficulty);
        }

        private static bool ShouldFlagOffBoardMonsterIncomplete(MonsterState st)
        {
            return ShouldFlagOffBoardMonsterIncompleteForDifficulty(st, -1);
        }

        private static bool ShouldFlagOffBoardMonsterIncompleteForDifficulty(MonsterState st, int difficulty)
        {
            if (st == null || st.IsDormantSleeping || st.DeferredToNextRound || (st.HasHp && st.Hp <= 0) || st.HasActedThisRound) return false;
            if (CanOffBoardCasterTriggerSkillThisTurn(st, difficulty)) return true;
            return (st.InitiatesMovementCombat || st.HasUnresolvedCombatState) &&
                   st.IsNormalAggressive &&
                   !st.IsThief &&
                   !MonsterDiceModel.IsNonMovementCombatHero(st.HeroId);
        }
    }
}
