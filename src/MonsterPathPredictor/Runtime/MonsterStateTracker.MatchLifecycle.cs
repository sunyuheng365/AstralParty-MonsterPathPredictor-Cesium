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
        private void ResetOccurrenceScopedStateOnFullSnapshot(
            long resetSeq,
            int snapshotRound = -1,
            long snapshotBossOrderSeq = 0,
            int snapshotMapIndex = -1,
            bool isInferredReconnect = false,
            bool isReplaySnapshotSeek = false,
            bool hasSnapshotPveBossActive = false,
            bool snapshotPveBossActive = false,
            List<SnapshotMonsterExpectation> snapshotMonsters = null)
        {
            ResetOccurrenceScopedStateOnFullSnapshotCore(
                resetSeq,
                snapshotRound,
                snapshotBossOrderSeq,
                snapshotMapIndex,
                isInferredReconnect,
                isReplaySnapshotSeek,
                isInteractiveReplayJump: false,
                hasSnapshotPveBossActive,
                snapshotPveBossActive,
                snapshotMonsters);
        }

        private void ResetOccurrenceScopedStateOnFullSnapshotCore(
            long resetSeq,
            int snapshotRound,
            long snapshotBossOrderSeq,
            int snapshotMapIndex,
            bool isInferredReconnect,
            bool isReplaySnapshotSeek,
            bool isInteractiveReplayJump,
            bool hasSnapshotPveBossActive,
            bool snapshotPveBossActive,
            List<SnapshotMonsterExpectation> snapshotMonsters,
            long snapshotActorId = 0,
            Dictionary<long, SnapshotPlayerExpectation> snapshotPlayers = null,
            int snapshotTransitionVersion = -1)
        {
            var priorPlayers = _snapshotPlayers;
            if (priorPlayers == null && snapshotPlayers != null && _confirmedHeroFields.Count > 0)
            {
                priorPlayers = new Dictionary<long, SnapshotPlayerExpectation>();
                CopyAttachedPlayers(priorPlayers);
            }
            _rosterSnapshotGeneration++;
            if (resetSeq > _lastFullSnapshotResetSeq) _lastFullSnapshotResetSeq = resetSeq;
            _lastFullSnapshotResetWasInferred = isInferredReconnect;
            if (!isInferredReconnect)
            {
                if (resetSeq > _lastExplicitFullSnapshotResetSeq) _lastExplicitFullSnapshotResetSeq = resetSeq;
                _inferredReplacementHeroRefByUnit.Clear();
                _inferredAmbiguousReseedUnits.Clear();
            }
            long previousActor = _roundTracker.EffectiveActiveActorId;
            bool activePlayerSurvives = previousActor > 0 && snapshotPlayers != null &&
                snapshotPlayers.TryGetValue(previousActor, out var player) &&
                (priorPlayers == null || (priorPlayers.TryGetValue(previousActor, out var priorPlayer) &&
                    SamePlayerIncarnation(priorPlayer, player)));
            lock (_eventOrderLock)
            {
                // R10-H5: Only an authoritative snapshot whose sequence strictly exceeds the highest
                // discarded presence event can clear the overflow gate!
                long curDiscard = AtomicRead(ref _presenceOverflowDiscardSeq);
                if (resetSeq > 0 && curDiscard > 0 && resetSeq > curDiscard)
                {
                    AtomicWrite(ref _presenceOverflowDiscardSeq, 0L);
                    var key = (_matchRoomId, _matchStartTime);
                    if (_presenceOverflowDiscardSeqByMatch.TryGetValue(key, out long matchDiscard) && resetSeq > matchDiscard)
                        _presenceOverflowDiscardSeqByMatch.Remove(key);
                    if (_presenceOverflowDiscardSeqByMatch.TryGetValue((0L, 0L), out long provDiscard) && resetSeq > provDiscard)
                        _presenceOverflowDiscardSeqByMatch.Remove((0L, 0L));
                }
                if (resetSeq > 0 && resetSeq >= _latestQueuedActionStartSeq)
                {
                    // A same-turn SyncRoom still owns the previous 1026. Its latest ActionEnd
                    // can release the next start, but draining the sync alone must not do so.
                    bool samePlayerTurn = !isReplaySnapshotSeek && !isInferredReconnect && !isInteractiveReplayJump &&
                        activePlayerSurvives && _latestQueuedActionStartActorId == previousActor &&
                        snapshotRound > 0 && snapshotRound == _roundTracker.EffectiveRoundNumber &&
                        !_pendingMapLayoutTransition && (_snapshotPlayerMapIndex < 0 || snapshotMapIndex == _snapshotPlayerMapIndex) &&
                        IsMatchingEventStamp(_latestQueuedActionStartRoomId, _latestQueuedActionStartTime, _latestQueuedActionStartGen);
                    if (!samePlayerTurn) _latestQueuedActionStartActorId = 0;
                }
                if (snapshotMapIndex >= 0)
                {
                    _advertisedMapIndex = snapshotMapIndex;
                }
            }
            // V13-R1-H10 + M13: Capture backward/seek status BEFORE mutating _roundTracker.
            // 1113 ReplaySnapshotS2C invokes OnReplaySnapshotNotify BOTH for normal forward periodic snapshots AND
            // for backward seeks: preserve Pirate 1004 omitted-key CDs on forward continuous transitions (round >= prevRound),
            // while backward round jumps / inferred reconnects clear future CDs!
            int prevRoundBeforeSnapshot = _roundTracker.LastObservedRound;
            int prevEffectiveRoundBeforeSnapshot = _roundTracker.EffectiveRoundNumber;
            bool isBackwardRoundJump = snapshotRound > 0 && prevRoundBeforeSnapshot > 0 && snapshotRound < prevRoundBeforeSnapshot;
            bool isLaggingConfirmedSnapshotDuringProvisional =
                !isInteractiveReplayJump &&
                _roundTracker.IsProvisionalNextRoundActive &&
                snapshotRound > 0 &&
                prevEffectiveRoundBeforeSnapshot > 0 &&
                snapshotRound == prevRoundBeforeSnapshot &&
                snapshotRound < prevEffectiveRoundBeforeSnapshot;
            bool hadPriorAuthoritativeBaseline = _hasExpectedFullSnapshotMonsters || _hasSnapshotBoundary;
            // V13-R1-H10 + M13: Separate hard backward/reconnect transitions from same-round replay snapshots.
            // A repeated or forward R6 snapshot still postdates an R5 Pirate cast (BaseRound 5 < 6), so keep
            // prior-round omitted-key CDs via InvalidatePreSnapshotEntriesAtOrAfterRound(snapshotRound, resetSeq)
            // while still clearing any cast recorded in snapshotRound itself!
            bool isHardBackwardOrReconnect = isInferredReconnect || isBackwardRoundJump;
            bool isSameRoundReplaySeek = isReplaySnapshotSeek && _hasSnapshotBoundary && _lastSnapshotBoundaryRound > 0 && snapshotRound == _lastSnapshotBoundaryRound;
            bool preserveCdForFollowingFullSnapshot = !isHardBackwardOrReconnect && snapshotMonsters != null &&
                (prevRoundBeforeSnapshot <= 0 || snapshotRound <= 0 || snapshotRound >= prevRoundBeforeSnapshot);
            HashSet<long> previousKnownMonsterIds = null;
            if (!isInferredReconnect && snapshotMonsters != null)
            {
                previousKnownMonsterIds = new HashSet<long>(_rosterAliveMonsterIds);
                foreach (long id in _expectedFullSnapshotMonsters.Keys) previousKnownMonsterIds.Add(id);
                foreach (long id in _lastMonsterIncarnationByUnit.Keys) previousKnownMonsterIds.Add(id);
                foreach (var entry in _memories)
                {
                    if (entry.Value.AbsentFromAuthoritativeSnapshot) previousKnownMonsterIds.Remove(entry.Key);
                    else previousKnownMonsterIds.Add(entry.Key);
                }
            }
            HashSet<long> changedIncarnationIds = (!isInferredReconnect && snapshotMonsters != null)
                ? ComputeSnapshotChangedIncarnationIds(snapshotMonsters)
                : null;
            HashSet<long> presentSnapshotIds = null;
            HashSet<long> sameIncarnationSnapshotIds = null;
            if (!isInferredReconnect && snapshotMonsters != null)
            {
                presentSnapshotIds = new HashSet<long>();
                sameIncarnationSnapshotIds = new HashSet<long>();
                for (int smi = 0; smi < snapshotMonsters.Count; smi++)
                {
                    long smUid = snapshotMonsters[smi].UnitId;
                    if (smUid <= 0) continue;
                    if (_memories.TryGetValue(smUid, out var omitted) && omitted.AbsentFromAuthoritativeSnapshot)
                    {
                        if (changedIncarnationIds == null) changedIncarnationIds = new HashSet<long>();
                        changedIncarnationIds.Add(smUid);
                    }
                    presentSnapshotIds.Add(smUid);
                    if (changedIncarnationIds == null || !changedIncarnationIds.Contains(smUid))
                        sameIncarnationSnapshotIds.Add(smUid);
                }
            }
            bool wasAlreadyFrozenSameRound =
                !isInferredReconnect &&
                !isInteractiveReplayJump &&
                !isBackwardRoundJump &&
                !isLaggingConfirmedSnapshotDuringProvisional &&
                _roundTracker.IsMonsterPhaseFrozen &&
                (snapshotRound <= 0 || prevEffectiveRoundBeforeSnapshot <= 0 || snapshotRound == prevEffectiveRoundBeforeSnapshot);
            bool isContinuousSameRoundReplayCheckpoint = false;
            int previousTurnSequence = _roundTracker.TurnSequence;
            // Reconciliation consumes the ordered 5022 and can advance the turn
            // sequence when the presentation poll has not yet seen its owner.
            long pendingRollOwner = _roundTracker.PendingRollActorId;
            bool rollOwnerSurvives = false;
            bool pendingRollEnded = pendingRollOwner > 0 && _roundTracker.HasConfirmedPlayerActionEnd(pendingRollOwner);
            if (isReplaySnapshotSeek)
            {
                if (isLaggingConfirmedSnapshotDuringProvisional)
                {
                    // Non-interactive periodic 1113 lagging at the previously confirmed round while provisional
                    // next-round state is already active: preserve provisional actor, queue, dice, and memories!
                }
                else
                {
                    // D3-L3 / D4-M6: Distinguish genuine seeks / same-round rewinds from ordinary forward periodic 1113
                    // checkpoints within the SAME effective (including provisional) round so continuous checkpoints retain
                    // compatible active-turn continuity, MonsterMemory/SpawnSequence, and frozen-queue tail order!
                    isContinuousSameRoundReplayCheckpoint =
                        !isInteractiveReplayJump &&
                        snapshotRound > 0 &&
                        prevEffectiveRoundBeforeSnapshot > 0 &&
                        snapshotRound == prevEffectiveRoundBeforeSnapshot &&
                        snapshotMonsters != null &&
                        !RewindsCompletedPlayer(priorPlayers, snapshotPlayers, _roundTracker);
                    if (isContinuousSameRoundReplayCheckpoint)
                    {
                        long effActiveId = _roundTracker.EffectiveActiveActorId;
                        bool activeConfirmedEnd = _roundTracker.HasActiveActorConfirmedActionEnd;
                        for (int smi = 0; smi < snapshotMonsters.Count; smi++)
                        {
                            var sm = snapshotMonsters[smi];
                            if (sm.UnitId <= 0 || !sm.HasActionEnd || sm.ActionEnd) continue;
                            if (changedIncarnationIds != null && changedIncarnationIds.Contains(sm.UnitId)) continue;
                            if (_roundTracker.HasActedThisRound(sm.UnitId) ||
                                (sm.UnitId == effActiveId && activeConfirmedEnd))
                            {
                                isContinuousSameRoundReplayCheckpoint = false;
                                break;
                            }
                        }
                    }
                    if (isContinuousSameRoundReplayCheckpoint)
                    {
                        // A 5022 can identify the actor before either a 1026 or the
                        // first poll. Even a completed roll must bind the right actor,
                        // but only an unfinished roll can carry pending effects forward.
                        if (pendingRollOwner > 0 && (snapshotActorId == 0 || snapshotActorId == pendingRollOwner) &&
                            !_pendingMapLayoutTransition && snapshotMapIndex >= 0 &&
                            snapshotMapIndex == (_snapshotPlayerMapIndex >= 0 ? _snapshotPlayerMapIndex : _capturedMapIndex))
                        {
                            if (priorPlayers != null && priorPlayers.TryGetValue(pendingRollOwner, out var priorOwner) &&
                                snapshotPlayers != null && snapshotPlayers.TryGetValue(pendingRollOwner, out var owner) &&
                                SamePlayerIncarnation(priorOwner, owner))
                            {
                                rollOwnerSurvives = true;
                                pendingRollEnded |= owner.ActionEnd;
                            }
                            else if (previousKnownMonsterIds.Contains(pendingRollOwner) &&
                                     sameIncarnationSnapshotIds.Contains(pendingRollOwner))
                            {
                                rollOwnerSurvives = true;
                                foreach (var monster in snapshotMonsters)
                                    if (monster.UnitId == pendingRollOwner)
                                        pendingRollEnded |= monster.ActionEnd;
                            }
                            if (rollOwnerSurvives) snapshotActorId = pendingRollOwner;
                        }
                        _roundTracker.ReconcileContinuousReplayCheckpoint(
                            snapshotRound,
                            sameIncarnationSnapshotIds,
                            changedIncarnationIds,
                            snapshotActorId,
                            activePlayerSurvives);
                        if (rollOwnerSurvives) _roundTracker.ConfirmCheckpointRoll(pendingRollOwner);
                    }
                    else
                    {
                        _roundTracker.ResetForReplaySeek(snapshotRound);
                    }
                    lock (_eventOrderLock)
                    {
                        bool forwardRound = !isInteractiveReplayJump && prevEffectiveRoundBeforeSnapshot > 0 &&
                            snapshotRound > prevEffectiveRoundBeforeSnapshot;
                        if (forwardRound || (isContinuousSameRoundReplayCheckpoint && snapshotActorId > 0 &&
                            previousTurnSequence != _roundTracker.TurnSequence))
                            OnV13TurnTransitionLocked(snapshotActorId, resetSeq, _matchRoomId, _matchStartTime,
                                AtomicRead(ref _matchGeneration), newRound: forwardRound);
                        if (resetSeq <= 0 || resetSeq >= _latestQueuedRoundSeq)
                        {
                            _latestQueuedRound = snapshotRound >= 0 ? snapshotRound : -1;
                            _latestQueuedRoundSeq = resetSeq;
                            _latestQueuedRoundRoomId = _matchRoomId;
                            _latestQueuedRoundTime = _matchStartTime;
                            _latestQueuedRoundGen = AtomicRead(ref _matchGeneration);
                        }
                        if (resetSeq <= 0 || resetSeq >= _latestQueuedActionStartSeq)
                        {
                            _latestQueuedActionStartActorId = isContinuousSameRoundReplayCheckpoint
                                ? _roundTracker.EffectiveActiveActorId : 0;
                            if (_latestQueuedActionStartActorId > 0)
                            {
                                _latestQueuedActionStartRoomId = _matchRoomId;
                                _latestQueuedActionStartTime = _matchStartTime;
                                _latestQueuedActionStartGen = AtomicRead(ref _matchGeneration);
                                if (previousTurnSequence != _roundTracker.TurnSequence) _queuedMoveEndedActorId = 0;
                            }
                            if (resetSeq > 0) _latestQueuedActionStartSeq = resetSeq;
                        }
                    }
                    if (!isContinuousSameRoundReplayCheckpoint)
                    {
                        _pendingDiceByOwner.Clear();
                    }
                    _pendingReseedRoundTracker = true;
                }
            }
            else if (snapshotRound >= 0 && snapshotRound > _roundTracker.LastObservedRound)
            {
                _roundTracker.ObserveExplicitRoundChange(snapshotRound);
            }
            else if (!isLaggingConfirmedSnapshotDuringProvisional)
            {
                // Same-round full snapshot: retire changed-incarnation units (different HeroId/UniqueNum/MonsterIndex)
                // and prune disappeared units from frozen-queue state before reseeding ActionEnd!
                if (changedIncarnationIds != null)
                {
                    foreach (long cid in changedIncarnationIds)
                        _roundTracker.RemoveDeadMonster(cid);
                }
                if (presentSnapshotIds != null)
                {
                    _roundTracker.RetainFrozenQueueUnitIds(presentSnapshotIds);
                }
            }
            bool sameRoundRewind = isReplaySnapshotSeek && !isLaggingConfirmedSnapshotDuringProvisional &&
                !isContinuousSameRoundReplayCheckpoint && snapshotRound > 0 && snapshotRound == prevEffectiveRoundBeforeSnapshot;
            if (isInteractiveReplayJump || isBackwardRoundJump || sameRoundRewind)
            {
                lock (_eventOrderLock)
                {
                    if (!isInteractiveReplayJump) _battleRegistry.Reset();
                    ResetReplayMapLocked(snapshotMapIndex, snapshotTransitionVersion);
                    InvalidateDelayedSitesThroughSeqLocked(resetSeq);
                    ResetReplayPlaybackMoveTrackingLocked(resetSeq);
                }
                _heldTransitionRelocations.Clear();
                _heldTransitionPlaces.Clear();
                _heldTransitionSkillMoves.Clear();
                if (resetSeq <= 0 || _pendingSnapshotDelayedSite250001Seq <= 0 || _pendingSnapshotDelayedSite250001Seq <= resetSeq)
                {
                    _pendingSnapshotDelayedSite250001ByNode.Clear();
                    _pendingSnapshotDelayedSite250001Seq = 0;
                    _pendingSnapshotDelayedSite250001TransitionVer = -1;
                }
            }
            _continuousReplayActorId = isContinuousSameRoundReplayCheckpoint &&
                previousTurnSequence == _roundTracker.TurnSequence &&
                (activePlayerSurvives || sameIncarnationSnapshotIds.Contains(_roundTracker.EffectiveActiveActorId))
                ? _roundTracker.EffectiveActiveActorId : 0;
            if (isContinuousSameRoundReplayCheckpoint)
            {
                // Keep the accepted roll and its tile counters together when
                // reconciliation advances past an older presentation actor.
                if (pendingRollOwner > 0)
                    _continuousReplayActorId = rollOwnerSurvives ? pendingRollOwner : 0;
                // The last roll still identifies a retransmission after an end.
                // Unreached tiles expire as soon as the actor has finished.
                long skillActor = pendingRollEnded ? 0 : _continuousReplayActorId;
                RetainPendingSkillCounters(resetSeq, snapshotMapIndex, skillActor, snapshotMonsters,
                    previousKnownMonsterIds, sameIncarnationSnapshotIds, snapshotPlayers, priorPlayers);
                if (_continuousReplayActorId > 0 && snapshotPlayers != null &&
                    snapshotPlayers.TryGetValue(_continuousReplayActorId, out var rollingPlayer))
                    ReconcilePlayerRollAtCheckpoint(_continuousReplayActorId, rollingPlayer, snapshotMapIndex, resetSeq);
            }
            if (!isLaggingConfirmedSnapshotDuringProvisional)
            {
                if (!isContinuousSameRoundReplayCheckpoint)
                    _roundTracker.ResetPlayerTurnsAtSnapshot();
                if (snapshotPlayers != null)
                {
                    foreach (var entry in snapshotPlayers)
                    {
                        if (entry.Value.ActionEnd) _roundTracker.ConfirmPlayerActionEnd(entry.Key);
                        else if (priorPlayers != null && priorPlayers.TryGetValue(entry.Key, out var prior) &&
                                 !SamePlayerIncarnation(prior, entry.Value))
                            _roundTracker.ForgetPlayerTurn(entry.Key);
                    }
                }
                _snapshotPlayers = snapshotPlayers;
                _snapshotPlayerMapIndex = snapshotMapIndex;
            }
            if (_continuousReplayActorId == 0)
            {
                _activeActorStartLandId = -1;
                _activeActorStartFromVisual = false;
                _activeActorLastSeenLandId = -1;
                _activeActorLastSeenFromVisual = false;
                _activeActorSteppedThisTurn = false;
            }
            if (!isInferredReconnect && !isLaggingConfirmedSnapshotDuringProvisional && snapshotMonsters != null && snapshotMonsters.Count > 0)
            {
                List<(long MonsterId, bool ActionEnd)> snapActionEnds = null;
                for (int smi = 0; smi < snapshotMonsters.Count; smi++)
                {
                    var sm = snapshotMonsters[smi];
                    if (sm.UnitId <= 0 || !sm.HasActionEnd) continue;
                    if (snapActionEnds == null) snapActionEnds = new List<(long, bool)>(snapshotMonsters.Count);
                    snapActionEnds.Add((sm.UnitId, sm.ActionEnd));
                }
                if (snapActionEnds != null && snapActionEnds.Count > 0)
                {
                    int seedRound = snapshotRound >= 0 ? snapshotRound : _roundTracker.EffectiveRoundNumber;
                    _roundTracker.ReseedFromSnapshotBoundary(seedRound, _roundTracker.TurnSequence, snapActionEnds);
                }
            }
            _hasSnapshotBoundary = true;
            _lastSnapshotBoundaryRound = snapshotRound >= 0 ? snapshotRound : _roundTracker.LastObservedRound;
            _lastSnapshotBoundaryTurnSeq = _roundTracker.TurnSequence;
            _lastSnapshotBoundaryBossOrderSeq = snapshotBossOrderSeq > 0
                ? snapshotBossOrderSeq
                : Interlocked.Increment(ref _bossOrderSeq);
            _hasSeenFreshFullSnapshot = true;
            _presenceLedger.Reset();
            _linglingByUnit.Clear();
            _incarnationGate.ReopenAllClosedBeforeSnapshot(resetSeq);
            _observedVisibleHeroes.Clear();
            _observedVisibleMonsters.Clear();
            // D3-H4: Clear pre-snapshot fresh spawn markers so an unprojected pre-snapshot 1018 omitted from
            // the full snapshot cannot pin LatestThreatRosterIncomplete=true forever.
            _freshSpawnedMonsterIds.Clear();
            _freshSpawnVisibilityExemptIds.Clear();
            _quarantinedHeroIds.Clear();
            InvalidateV12StateAtSnapshotBoundary(resetSeq, isInferredReconnect, isHardBackwardOrReconnect, preserveCdForFollowingFullSnapshot, snapshotRound, isReplaySnapshotSeek, isSameRoundReplaySeek, snapshotMonsters);
            _quarantinedMonsterIds.Clear();
            _quarantinedMonsterMetaByUnit.Clear();
            _firstSightingWardenReviveUntilSec.Clear();
            _buffOverflowPendingReseedByUnit.Clear();
            _lastFullBuffOpSeqByUnit.Clear();
            _ambiguousDuplicateSpawnByUnit.Clear();
            if (!isLaggingConfirmedSnapshotDuringProvisional)
            {
                _expectedFullSnapshotMonsters.Clear();
                if (snapshotMonsters != null)
                {
                    _hasExpectedFullSnapshotMonsters = true;
                    if (!isInferredReconnect)
                    {
                        // Rebuild phase-liveness membership directly from the authoritative snapshot so removed or
                        // confirmed-dead monsters cannot block same-drain closing-deployment classification!
                        _rosterAliveMonsterIds.Clear();
                    }
                    for (int smi = 0; smi < snapshotMonsters.Count; smi++)
                    {
                        var sm = snapshotMonsters[smi];
                        if (sm.UnitId > 0)
                        {
                            _expectedFullSnapshotMonsters[sm.UnitId] = sm;
                            // D4-H3: Supersede pre-snapshot retirement markers for IDs explicitly listed alive!
                            if (!sm.HasHp || sm.Hp > 0)
                            {
                                if (!isInferredReconnect)
                                    _rosterAliveMonsterIds.Add(sm.UnitId);
                                _retiredMonsterSec.Remove(sm.UnitId);
                                _retiredZeroHpWardenIds.Remove(sm.UnitId);
                                _retiredLethalMonsterByUnit.Remove(sm.UnitId);
                            }
                        }
                    }
                    // Classify genuinely new or changed-incarnation alive monsters first appearing in an already-frozen
                    // same-round snapshot in chronological order before they could bypass fallback via _expectedFullSnapshotMonsters.
                    if (wasAlreadyFrozenSameRound && previousKnownMonsterIds != null &&
                        (previousKnownMonsterIds.Count > 0 || hadPriorAuthoritativeBaseline))
                    {
                        List<SnapshotMonsterExpectation> newlyIntroduced = null;
                        for (int smi = 0; smi < snapshotMonsters.Count; smi++)
                        {
                            var sm = snapshotMonsters[smi];
                            if (sm.UnitId <= 0 || (sm.HasHp && sm.Hp <= 0)) continue;
                            if (sm.HasActionEnd && sm.ActionEnd) continue;
                            if (sm.UnitId == _roundTracker.EffectiveActiveActorId) continue;
                            if (_roundTracker.HasExplicitSpawnClassification(sm.UnitId)) continue;
                            bool isNewOrReplaced = !previousKnownMonsterIds.Contains(sm.UnitId) ||
                                                   (changedIncarnationIds != null && changedIncarnationIds.Contains(sm.UnitId));
                            if (!isNewOrReplaced) continue;
                            if (newlyIntroduced == null) newlyIntroduced = new List<SnapshotMonsterExpectation>(4);
                            newlyIntroduced.Add(sm);
                        }
                        if (newlyIntroduced != null && newlyIntroduced.Count > 0)
                        {
                            newlyIntroduced.Sort((a, b) =>
                            {
                                int am = a.MonsterIndex > 0 ? a.MonsterIndex : int.MaxValue;
                                int bm = b.MonsterIndex > 0 ? b.MonsterIndex : int.MaxValue;
                                int c = am.CompareTo(bm);
                                if (c != 0) return c;
                                int au = a.UniqueNum > 0 ? a.UniqueNum : int.MaxValue;
                                int bu = b.UniqueNum > 0 ? b.UniqueNum : int.MaxValue;
                                c = au.CompareTo(bu);
                                return c != 0 ? c : a.UnitId.CompareTo(b.UnitId);
                            });
                            var batchNewIds = new HashSet<long>();
                            for (int ni = 0; ni < newlyIntroduced.Count; ni++) batchNewIds.Add(newlyIntroduced[ni].UnitId);
                            for (int ni = 0; ni < newlyIntroduced.Count; ni++)
                            {
                                long nuid = newlyIntroduced[ni].UnitId;
                                _roundTracker.RecordMonsterPhaseSpawn(nuid, IsMonsterPhaseClosingForNewSpawn(nuid, batchNewIds));
                            }
                        }
                    }
                }
                else
                {
                    // D4-M3: Never leave _hasExpectedFullSnapshotMonsters=true with an empty map on inferred reconnect!
                    _hasExpectedFullSnapshotMonsters = false;
                }
            }
            // D3-H8 / D4-H6: Seed unified Pirate King 1004 receipt-sequence phase from verified full-snapshot PveBossActive.
            _bossPhaseByUnit.Clear();
            if (hasSnapshotPveBossActive)
            {
                _hasPveBossGlobalPhase = true;
                _pveBossGlobalAwake = snapshotPveBossActive;
                _pveBossGlobalPhaseSeq = resetSeq;
                if (snapshotMonsters != null)
                {
                    for (int smi = 0; smi < snapshotMonsters.Count; smi++)
                    {
                        var sm = snapshotMonsters[smi];
                        if (sm.UnitId > 0 && sm.HeroId == 1004)
                        {
                            _bossPhaseByUnit[sm.UnitId] = (snapshotPveBossActive, resetSeq);
                        }
                    }
                }
            }
            else if (!isInferredReconnect)
            {
                _hasPveBossGlobalPhase = false;
                _pveBossGlobalAwake = false;
                _pveBossGlobalPhaseSeq = 0;
            }
            _lastExplicitSpawnByUnit.Clear();
            _retiredSpawnFingerprintsByUnit.Clear();
            _observedHpBaselineByUnit.Clear();
            if (snapshotPlayers != null && !isLaggingConfirmedSnapshotDuringProvisional)
            {
                foreach (var kv in snapshotPlayers)
                    if (kv.Value.Hp > 0 || kv.Value.MaxHp > 0)
                        _observedHpBaselineByUnit[kv.Key] = (kv.Value.Hp, kv.Value.MaxHp, resetSeq);
            }
            if (snapshotMonsters != null && !isLaggingConfirmedSnapshotDuringProvisional)
            {
                foreach (var sm in snapshotMonsters)
                    if (sm.UnitId > 0 && sm.HasHp)
                        _observedHpBaselineByUnit[sm.UnitId] = (sm.Hp, sm.MaxHp, resetSeq);
            }
            _confirmedLethalHeroByUnit.Clear();
            _retiredLethalMonsterByUnit.Clear();
            _arrivalLethalHpSeqByUnit.Clear();
            _pendingSpawnReplacedUnitIdsForSnapshot.Clear();
            _spawnReplacedUnitIdsThisSample.Clear();
            // Clear pre-reconnect event-derived attributes & buff ledgers so stale cached deltas
            // (e.g. crime=3) can NEVER override the authoritative 1003 replacement snapshot!
            _eventHpByUnit.Clear();
            _eventMaxHpByUnit.Clear();
            _eventGoldByUnit.Clear();
            _eventCrimeByUnit.Clear();
            _eventMarkByUnit.Clear();
            _eventNotSelectByUnit.Clear();
            _eventAddMoveByUnit.Clear();
            _cachedLiveAddMoveByUnit.Clear();
            _latestLogicalThreatMonsters.Clear();
            _latestThreatRosterIncomplete = true;
            _eventHpOrderSeqByUnit.Clear();
            _lastLethalEventHpOrderSeqByUnit.Clear();
            _eventGoldOrderSeqByUnit.Clear();
            _eventCrimeOrderSeqByUnit.Clear();
            _eventMarkOrderSeqByUnit.Clear();
            _eventNotSelectOrderSeqByUnit.Clear();
            _eventAddMoveOrderSeqByUnit.Clear();
            _pendingEventGoldUnits.Clear();
            _pendingEventCrimeUnits.Clear();
            _pendingMarkReseedUnits.Clear();
            _pendingEventNotSelectUnits.Clear();
            _snapshotArrowReadsByMonster.Clear();
            _preRetiredFlushedBundlesBuf.Clear();
            _preRetiredConsumedTilesBuf.Clear();
            _unitBuffLedgers.Clear();
            _latestLogicalLandByUnit.Clear();
            _pendingLogicalRelocByUnit.Clear();
            _observedWalkSinceSnapshotIds.Clear();
            _lastWalkSeqByUnit.Clear();
            _lastWalkEventSecByUnit.Clear();
            _lastHeroVisualLandForArrival.Clear();
            _heroVisualConfirmedOnCurrentLayout.Clear();
            _heroConfirmedOnCurrentLayout.Clear();
            _lastHeroProtoNodeId.Clear();
            _preLayoutHeroProtoNodeId.Clear();
            _retiredZeroHpWardenIds.Clear();
            _skillMoveBundles.RemoveWhere(b => resetSeq <= 0 ||
                (b.BundleSeq <= resetSeq && b.CountersConfirmedAtSnapshot != resetSeq));
            lock (_eventOrderLock)
            {
                for (int i = _activeSkillMoveWatches.Count - 1; i >= 0; i--)
                {
                    var watch = _activeSkillMoveWatches[i];
                    if (resetSeq > 0 && watch.BundleSeq > resetSeq) continue;
                    if (_skillMoveBundles.TryGetBundle(watch.MoverId, out var kept) &&
                        kept.BundleSeq == watch.BundleSeq && ReferenceEquals(kept.RawMsgRef, watch.RawMsgRef))
                        continue;
                    _activeSkillMoveWatches.RemoveAt(i);
                }
            }

            if (isReplaySnapshotSeek && !isContinuousSameRoundReplayCheckpoint && !isLaggingConfirmedSnapshotDuringProvisional)
            {
                // D4-M6: Seeking in a replay can jump backward or across turns in the same round; clear
                // future-round monster memories, retirements, and reconciler bindings so the rebuilt room reseeds cleanly.
                _nextNameOrdinalByName.Clear();
                _disambiguatedNames.Clear();
                _memories.Clear();
                _retiredMonsterSec.Clear();
                // The outgoing references just excluded by this RPC may still be in Players.All().
                _reconnectReconciler.Reset(preserveRemovedReferences: snapshotPlayers != null);
            }
            else
            {
                // Drop stale MonsterMemory entries for positively identified changed incarnations so selection
                // SpawnSequence, cached ActionWeight, and Warden-specific state NEVER transfer to a different monster!
                if (!isLaggingConfirmedSnapshotDuringProvisional && changedIncarnationIds != null)
                {
                    foreach (long cid in changedIncarnationIds)
                    {
                        _memories.Remove(cid);
                    }
                }
                bool markAbsentFromAuthoritativeSnapshot =
                    !isInferredReconnect && !isLaggingConfirmedSnapshotDuringProvisional && snapshotMonsters != null;
                foreach (var kv in _memories)
                {
                    var m = kv.Value;
                    if (markAbsentFromAuthoritativeSnapshot)
                    {
                        m.AbsentFromAuthoritativeSnapshot = !_rosterAliveMonsterIds.Contains(kv.Key);
                    }
                    if (kv.Key == _continuousReplayActorId && _expectedFullSnapshotMonsters.TryGetValue(kv.Key, out var active) &&
                        active.NodeId == m.LastLandId && active.NodeId >= 0)
                        continue;
                    m.HasBeenObservedVisible = false;
                    m.VisibleHeroRef = null;
                    m.VisibleCharacterRef = null;
                    m.VisibleSnapshotGen = -1;
                    // Mark existing monsters to rebaseline position + refreshed protocol fronts together on the
                    // replacement roster while preserving persistent identity (SpawnSequence, NameOrdinal, NameBucket)!
                    m.AwaitingFreshSnapshotBaseline = true;
                    m.PendingActionEndSeed = true;
                    m.PendingBossLockSeed = true;
                    m.LastAppliedFacingEventSeq = 0;
                    m.ExplicitFrontNodeIds = null;
                    m.ExplicitFrontLandId = -1;
                    m.ExplicitFrontFromLandId = -1;
                    m.ExplicitFrontFromUpdateLand = false;
                    m.ArrivedByNormalWalk = false;
                    m.HasPendingExpectedFrom = false;
                    m.PendingExpectedCoversAll = false;
                    m.PendingExpectedIsPursuit = false;
                    m.PendingExpectedVisualFromLandId = -1;
                    m.FacingOccurrenceEpoch++;
                    m.ArrowLoad.Reset();
                    m.ZeroHpSuspendedSinceSec = -1.0;
                    m.SawZeroLiveHpDuringSuspension = false;
                }
            }
            // Rebaseline hero cached attributes & fallbacks so pre-reconnect values never override the replacement roster.
            foreach (var hc in _confirmedHeroFields.Values)
            {
                hc.ResetCachedAttributes();
            }
            if (_pendingPursuitByMonster.Count > 0)
            {
                List<long> stalePursuits = null;
                foreach (var kv in _pendingPursuitByMonster)
                {
                    var list = kv.Value;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        if (resetSeq <= 0 || list[i].EventSeq <= resetSeq)
                            list.RemoveAt(i);
                    }
                    if (list.Count == 0)
                    {
                        if (stalePursuits == null) stalePursuits = new List<long>();
                        stalePursuits.Add(kv.Key);
                    }
                }
                if (stalePursuits != null)
                {
                    for (int i = 0; i < stalePursuits.Count; i++) _pendingPursuitByMonster.Remove(stalePursuits[i]);
                }
            }
            if (_pendingPlaceByMonster.Count > 0)
            {
                List<long> emptyPlaceKeys = null;
                foreach (var kv in _pendingPlaceByMonster)
                {
                    var list = kv.Value;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        if (resetSeq <= 0 || list[i].EventSeq <= resetSeq)
                            list.RemoveAt(i);
                    }
                    if (list.Count == 0)
                    {
                        if (emptyPlaceKeys == null) emptyPlaceKeys = new List<long>();
                        emptyPlaceKeys.Add(kv.Key);
                    }
                }
                if (emptyPlaceKeys != null)
                {
                    for (int i = 0; i < emptyPlaceKeys.Count; i++) _pendingPlaceByMonster.Remove(emptyPlaceKeys[i]);
                }
            }
            // Discard pre-boundary buffered combat & steal records (including resetSeq==0 inferred reconnects!).
            if (_markResolvedCombatsBuf.Count > 0)
            {
                for (int i = _markResolvedCombatsBuf.Count - 1; i >= 0; i--)
                {
                    if (resetSeq <= 0 || _markResolvedCombatsBuf[i].EventSeq <= resetSeq)
                        _markResolvedCombatsBuf.RemoveAt(i);
                }
            }
            if (_pendingCombatByMonster.Count > 0)
            {
                List<long> emptyCombatKeys = null;
                foreach (var kv in _pendingCombatByMonster)
                {
                    var list = kv.Value;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        if (resetSeq <= 0 || list[i].EventSeq <= resetSeq)
                            list.RemoveAt(i);
                    }
                    if (list.Count == 0)
                    {
                        if (emptyCombatKeys == null) emptyCombatKeys = new List<long>();
                        emptyCombatKeys.Add(kv.Key);
                    }
                }
                if (emptyCombatKeys != null)
                {
                    for (int i = 0; i < emptyCombatKeys.Count; i++) _pendingCombatByMonster.Remove(emptyCombatKeys[i]);
                }
            }
            if (_pendingStealByMonster.Count > 0)
            {
                List<long> emptyStealKeys = null;
                foreach (var kv in _pendingStealByMonster)
                {
                    var list = kv.Value;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        if (resetSeq <= 0 || list[i].EventSeq <= resetSeq)
                            list.RemoveAt(i);
                    }
                    if (list.Count == 0)
                    {
                        if (emptyStealKeys == null) emptyStealKeys = new List<long>();
                        emptyStealKeys.Add(kv.Key);
                    }
                }
                if (emptyStealKeys != null)
                {
                    for (int i = 0; i < emptyStealKeys.Count; i++) _pendingStealByMonster.Remove(emptyStealKeys[i]);
                }
            }
        }

        private void ReconcileLiveIncarnations()
        {
            foreach (var item in _reconcileBuf)
            {
                long id = item.UnitId;
                if (!(item.HeroRef is party.model.Hero hero) || !_replacedUnitIdsBuf.Contains(id) ||
                    !_memories.TryGetValue(id, out var memory)) continue;
                if (!_lastMonsterIncarnationByUnit.TryGetValue(id, out var prior))
                    prior = (memory.LastHeroId, 0, 0);
                if (AreIncarnationIdentitiesCompatible(prior, hero.HeroId, hero.MonsterIndex, hero.UniqueNum)) continue;

                _roundTracker.RemoveDeadMonster(id);
                _memories.Remove(id);
                _rosterAliveMonsterIds.Remove(id);
                ClearUnitIncarnationState(id, retirementCutoffSeq: _lastFullSnapshotResetSeq);
            }
        }

        private void TryDetectAndApplyInferredReconnectBeforeDrain()
        {
            // If an explicit 1003 FullSnapshotReset is already queued, let DrainPresenceEventQueue process it first.
            bool hasQueuedReset = false;
            HashSet<long> queuedSpawnIds = null;
            lock (_eventOrderLock)
            {
                for (int i = 0; i < _presenceEventQueue.Count; i++)
                {
                    var pe = _presenceEventQueue[i];
                    if (!IsMatchingEventStamp(pe.MatchRoomId, pe.MatchStartTime, pe.MatchGeneration)) continue;
                    if (pe.Kind == PresenceEventKind.FullSnapshotReset)
                    {
                        hasQueuedReset = true;
                        break;
                    }
                    if (pe.Kind == PresenceEventKind.Spawn && pe.UnitId > 0)
                    {
                        if (queuedSpawnIds == null) queuedSpawnIds = new HashSet<long>();
                        queuedSpawnIds.Add(pe.UnitId);
                    }
                }
            }
            if (hasQueuedReset) return;

            IReadOnlyList<BattlePlayerData> allUnits;
            try { allUnits = Players.All(); } catch { return; }
            if (allUnits == null || allUnits.Count == 0) return;

            ScanRosterIdentities(allUnits, _dirtySeenAllIds, _dirtyConflictingIds, out _);
            _reconcileBuf.Clear();
            for (int i = 0; i < allUnits.Count; i++)
            {
                var pd = allUnits[i];
                if (pd == null || pd.player == null) continue;
                long uid;
                try { uid = pd.player.Id; } catch { continue; }
                if (uid <= 0 || _dirtyConflictingIds.Contains(uid)) continue;
                if (queuedSpawnIds != null && queuedSpawnIds.Contains(uid)) continue;
                object hRef = null;
                try { hRef = pd.player.Hero; } catch { }
                if (hRef != null) _reconcileBuf.Add((uid, hRef));
            }
            if (!_reconnectReconciler.HasUnannouncedReplacement(_reconcileBuf)) return;

            // Establish the inferred reconnect boundary BEFORE draining same-frame post-reconnect events!
            // D3-H2: Capture the published sequence boundary and replacement Hero references so pre-reconnect
            // outgoing attributes cannot replay onto replacements while demonstrably post-replacement updates survive.
            _reconnectReconciler.Reconcile(_reconcileBuf, _replacedUnitIdsBuf, _spawnReplacedUnitIdsBuf, out bool triggerReset, out bool shouldReseed);
            if (_replacedUnitIdsBuf.Count > 0) ReconcileLiveIncarnations();
            if (triggerReset)
            {
                long inferredBoundarySeq = CurrentPublishedEventSeq();
                _inferredReplacementHeroRefByUnit.Clear();
                _inferredAmbiguousReseedUnits.Clear();
                for (int i = 0; i < _reconcileBuf.Count; i++)
                {
                    var item = _reconcileBuf[i];
                    if (item.UnitId > 0 && item.HeroRef != null)
                    {
                        _inferredReplacementHeroRefByUnit[item.UnitId] = new WeakReference(item.HeroRef);
                    }
                }
                ResetOccurrenceScopedStateOnFullSnapshot(inferredBoundarySeq, isInferredReconnect: true);
            }
            if (shouldReseed) _pendingReseedRoundTracker = true;
            for (int i = 0; i < _replacedUnitIdsBuf.Count; i++)
            {
                long rUid = _replacedUnitIdsBuf[i];
                _pendingReplacedUnitIdsForSnapshot.Add(rUid);
                if (!_presenceLedger.IsMarkedDisappeared(rUid))
                {
                    _incarnationGate.ReopenFromFullSnapshot(rUid, _lastFullSnapshotResetSeq);
                }
            }
            for (int i = 0; i < _spawnReplacedUnitIdsBuf.Count; i++)
            {
                _pendingSpawnReplacedUnitIdsForSnapshot.Add(_spawnReplacedUnitIdsBuf[i]);
            }
        }

        private void GetReplacementBoundary(
            long unitId,
            bool isSnapshotReplaced,
            bool isSpawnReplaced,
            int fallbackRound,
            int fallbackTurnSeq,
            out int boundaryRound,
            out int boundaryTurnSeq,
            out long boundaryBossOrderSeq)
        {
            bool hasPostSnapshotSpawn = _lastExplicitSpawnByUnit.TryGetValue(unitId, out var spFp) &&
                                        !spFp.Retired &&
                                        spFp.Seq > _lastFullSnapshotResetSeq;
            if (hasPostSnapshotSpawn && (isSpawnReplaced || !isSnapshotReplaced))
            {
                boundaryRound = spFp.BoundaryRound >= 0 ? spFp.BoundaryRound : fallbackRound;
                boundaryTurnSeq = spFp.BoundaryTurnSeq;
                boundaryBossOrderSeq = spFp.BoundaryBossOrderSeq > 0
                    ? spFp.BoundaryBossOrderSeq
                    : Interlocked.Increment(ref _bossOrderSeq);
                return;
            }
            if (_hasSnapshotBoundary && (isSnapshotReplaced || !hasPostSnapshotSpawn))
            {
                boundaryRound = _lastSnapshotBoundaryRound >= 0 ? _lastSnapshotBoundaryRound : fallbackRound;
                boundaryTurnSeq = _lastSnapshotBoundaryTurnSeq;
                boundaryBossOrderSeq = _lastSnapshotBoundaryBossOrderSeq > 0
                    ? _lastSnapshotBoundaryBossOrderSeq
                    : Interlocked.Increment(ref _bossOrderSeq);
                return;
            }
            boundaryRound = fallbackRound;
            boundaryTurnSeq = fallbackTurnSeq;
            boundaryBossOrderSeq = Interlocked.Increment(ref _bossOrderSeq);
        }



        private void EnsureMinimapMoveHooked(BattleLogic battle)
        {
            Tools.Signal<long, int> sig = null;
            try { sig = battle != null && battle.signal != null ? battle.signal.minimapMove : null; } catch { }
            if (ReferenceEquals(sig, _hookedMinimapMoveSignal)) return;
            UnhookMinimapMove();
            if (sig == null) return;
            if (_minimapMoveHandler == null) _minimapMoveHandler = OnUnitArrivedAtTile;
            try
            {
                sig.AddListener(_minimapMoveHandler);
                _hookedMinimapMoveSignal = sig;
            }
            catch { }
        }

        private void UnhookMinimapMove()
        {
            var sig = _hookedMinimapMoveSignal;
            _hookedMinimapMoveSignal = null;
            if (sig != null && _minimapMoveHandler != null)
            {
                try { sig.RemoveListener(_minimapMoveHandler); } catch { }
            }
        }

        public MatchSyncResult ObserveTurnBoundary(BattleLogic battle)
        {
            return ObserveTurnBoundary(battle, out _, out _);
        }

        public bool ConsumePlaybackTransitionReset()
        {
            if (!_pendingPlaybackTransitionCleanup) return false;
            _pendingPlaybackTransitionCleanup = false;
            return true;
        }

        internal bool ObserveReplaySessionState(
            bool isReplay,
            int generation,
            int playbackStartFrame,
            object currentPlayerRef,
            object curRoomInfoRef,
            int liveRoomRound,
            bool? livePveBossActive = null)
        {
            if (!isReplay)
            {
                bool wasReplay = _hasObservedReplaySession;
                _hasObservedReplaySession = false;
                _lastReplaySessionGeneration = 0;
                _lastReplayPlaybackStartFrame = -1;
                _lastReplayCurrentPlayerRef = null;
                _lastReplayCurRoomInfoRef = null;
                if (!wasReplay) return false;

                // D5-H3 / D6-H3: Replay-to-live transition even when RoomId & StartTime coincide must reset playback state,
                // advance the explicit cutoff & snapshot epoch past all already-queued events, and trigger controller cleanup!
                long exitSeq = ReserveNextEventSeqAndAdvanceSnapshotEpoch();
                ResetOccurrenceScopedStateOnFullSnapshotCore(
                    exitSeq,
                    snapshotRound: liveRoomRound,
                    snapshotBossOrderSeq: 0,
                    snapshotMapIndex: -1,
                    isInferredReconnect: false,
                    isReplaySnapshotSeek: true,
                    isInteractiveReplayJump: true,
                    hasSnapshotPveBossActive: livePveBossActive.HasValue,
                    snapshotPveBossActive: livePveBossActive.GetValueOrDefault(),
                    snapshotMonsters: null);
                _pendingPlaybackTransitionCleanup = true;
                PublishTurnStampIfChanged();
                return true;
            }

            if (!_hasObservedReplaySession)
            {
                _hasObservedReplaySession = true;
                _lastReplaySessionGeneration = generation;
                _lastReplayPlaybackStartFrame = playbackStartFrame;
                _lastReplayCurrentPlayerRef = currentPlayerRef != null ? new WeakReference(currentPlayerRef) : null;
                _lastReplayCurRoomInfoRef = curRoomInfoRef != null ? new WeakReference(curRoomInfoRef) : null;
                return false;
            }

            bool genChanged = generation != _lastReplaySessionGeneration;
            bool startFrameChanged = playbackStartFrame != _lastReplayPlaybackStartFrame;
            object prevPlayer = _lastReplayCurrentPlayerRef != null ? _lastReplayCurrentPlayerRef.Target : null;
            bool playerChanged = currentPlayerRef != null && !ReferenceEquals(currentPlayerRef, prevPlayer);
            object prevRoom = _lastReplayCurRoomInfoRef != null ? _lastReplayCurRoomInfoRef.Target : null;
            bool roomChanged = curRoomInfoRef != null && !ReferenceEquals(curRoomInfoRef, prevRoom);

            _lastReplaySessionGeneration = generation;
            _lastReplayPlaybackStartFrame = playbackStartFrame;
            _lastReplayCurrentPlayerRef = currentPlayerRef != null ? new WeakReference(currentPlayerRef) : null;
            _lastReplayCurRoomInfoRef = curRoomInfoRef != null ? new WeakReference(curRoomInfoRef) : null;

            if (!genChanged && !startFrameChanged && !playerChanged && !roomChanged)
            {
                return false;
            }

            // D4-M6 / D5-H3 / D6-H3: ReplayLogic.JumpToTurnAsync rebuilds the room directly without firing wrapped 1113 RPC.
            // Reserve a fresh cutoff & snapshot epoch strictly newer than any already-queued pre-seek snapshot/turn/attr,
            // while allowing snapshots/events published AFTER this seek to apply cleanly!
            long seekSeq = ReserveNextEventSeqAndAdvanceSnapshotEpoch();
            ResetOccurrenceScopedStateOnFullSnapshotCore(
                seekSeq,
                snapshotRound: liveRoomRound,
                snapshotBossOrderSeq: 0,
                snapshotMapIndex: -1,
                isInferredReconnect: false,
                isReplaySnapshotSeek: true,
                isInteractiveReplayJump: true,
                hasSnapshotPveBossActive: livePveBossActive.HasValue,
                snapshotPveBossActive: livePveBossActive.GetValueOrDefault(),
                snapshotMonsters: null);
            _pendingPlaybackTransitionCleanup = true;
            PublishTurnStampIfChanged();
            return true;
        }

        public MatchSyncResult ObserveTurnBoundary(BattleLogic battle, out bool sampleRejected, out int sampledRound)
        {
            RecordMainThread();
            sampleRejected = false;
            sampledRound = -1;
            _rpcHooks.EnsureHooked();
            EnsureMinimapMoveHooked(battle);
            var matchSync = EnsureSameMatch();
            // Do NOT drain queues when match identity is temporarily Unavailable: otherwise positively
            // stamped incoming-room events can be discarded before ResetForNewMatch adopts them!
            if (matchSync == MatchSyncResult.Unavailable)
            {
                return matchSync;
            }

            // D4-M6: Detect interactive replay seeks (including seeks within one round) BEFORE draining or clamping!
            if (TryReadReplaySessionState(
                out bool isReplay,
                out int replayGen,
                out int replayStartFrame,
                out object replayPlayerRef,
                out object replayRoomRef))
            {
                ObserveReplaySessionState(
                    isReplay,
                    replayGen,
                    replayStartFrame,
                    replayPlayerRef,
                    replayRoomRef,
                    TryReadCurrentRound(),
                    TryReadLivePveBossActive());
            }

            // Detect unannounced reconnects BEFORE draining queues so same-frame post-reconnect Disappear/Place survive!
            TryDetectAndApplyInferredReconnectBeforeDrain();

            // Atomically drain turns + presence + dependent streams FIRST in strict unified Seq order
            // (advancing _lastDrainedPresenceSeq), then drain Place (gated by _lastDrainedPresenceSeq) & dice!
            DrainLiveAttrAndRelocationQueues();
            DrainPlaceQueue();
            DrainDiceQueue();
            bool explicitActionReset = ConsumePendingExplicitActionReset();
            if (battle == null) return matchSync;

            long rawCurActorId = TryReadRawCurPlayerId(battle);
            var currentActor = rawCurActorId > 0 ? Players.Get(rawCurActorId) : null;
            bool hasCurrentActor = rawCurActorId > 0 && currentActor != null && currentActor.player != null;
            long curActorId = hasCurrentActor ? rawCurActorId : 0;
            int curRound = TryReadCurrentRound();
            if (curRound >= 0 && _roundTracker.LastObservedRound > curRound)
            {
                // Explicit 1015/1117 RPC already advanced ahead of RoomInfo.Round's async presentation await!
                curRound = _roundTracker.LastObservedRound;
            }
            sampledRound = curRound;
            long prevRawActorId = _roundTracker.ActiveActorId;

            List<DiceRollRecord> ownedRollSeqs = null;
            int ownedNewRolls = 0;
            if (hasCurrentActor && _pendingDiceByOwner.TryGetValue(curActorId, out var bufferedSeqs) && bufferedSeqs.Count > 0)
            {
                for (int bi = bufferedSeqs.Count - 1; bi >= 0; bi--)
                {
                    var d = bufferedSeqs[bi];
                    if ((d.EventSeq > 0 && _incarnationGate.IsSupersededByClosure(curActorId, d.EventSeq)) ||
                        (_lastFullSnapshotResetSeq > 0 && d.EventSeq > 0 && d.EventSeq <= _lastFullSnapshotResetSeq))
                    {
                        bufferedSeqs.RemoveAt(bi);
                    }
                }
                if (bufferedSeqs.Count > 0)
                {
                    ownedRollSeqs = bufferedSeqs;
                    ownedNewRolls = bufferedSeqs.Count;
                }
                else
                {
                    _pendingDiceByOwner.Remove(curActorId);
                }
            }

            bool isEarlierPriority = hasCurrentActor && IsEarlierMonsterPriority(curActorId, _roundTracker.EffectiveActiveActorId);
            var boundary = _roundTracker.ObserveWithOwnedRolls(
                hasCurrentActor,
                curActorId,
                curRound,
                ownedNewRolls,
                IsKnownAliveMonsterId,
                TryIsUnitHero,
                isEarlierPriority);

            if (boundary.SampleRejected)
            {
                sampleRejected = true;
                return matchSync;
            }

            int latestConsumedOwnerRollSeq = 0;
            if (ownedRollSeqs != null)
            {
                latestConsumedOwnerRollSeq = ownedRollSeqs[ownedRollSeqs.Count - 1].DiceSeq;
                if (latestConsumedOwnerRollSeq > _lastConsumedDiceSeq) _lastConsumedDiceSeq = latestConsumedOwnerRollSeq;
                _pendingDiceByOwner.Remove(curActorId);
            }

            if (prevRawActorId > 0 && prevRawActorId != _roundTracker.ActiveActorId)
            {
                _pendingDiceByOwner.Remove(prevRawActorId);
            }

            if (boundary.BoundaryAdvanced || explicitActionReset)
            {
                _currentTurnOwnerStartDiceSeq = latestConsumedOwnerRollSeq;
            }
            else if (latestConsumedOwnerRollSeq > 0 && _currentTurnOwnerStartDiceSeq == 0)
            {
                _currentTurnOwnerStartDiceSeq = latestConsumedOwnerRollSeq;
            }

            PublishTurnStampIfChanged();

            bool activeAwaitingReplacement = hasCurrentActor && _reconnectReconciler.IsAwaitingReplacement(curActorId);
            if (boundary.ShouldResetMovementState || explicitActionReset)
            {
                _continuousReplayActorId = 0;
                _turnStartLayoutInvalidated = false;
                if (hasCurrentActor && !activeAwaitingReplacement && curActorId == _roundTracker.EffectiveActiveActorId)
                {
                    int initLand = ReadUnitLandIdVerified(currentActor, out bool initVisual);
                    // Only seed turn-start anchor from verified visual standLand (or confirmed logical relocation);
                    // never from unverified stale RoomPlayer.NodeId or an outgoing pre-1003 model!
                    if (initVisual && initLand >= 0)
                    {
                        _activeActorStartLandId = initLand;
                        _activeActorStartFromVisual = true;
                        _activeActorLastSeenLandId = initLand;
                        _activeActorLastSeenFromVisual = true;
                    }
                    else
                    {
                        _activeActorStartLandId = -1;
                        _activeActorStartFromVisual = false;
                        _activeActorLastSeenLandId = -1;
                        _activeActorLastSeenFromVisual = false;
                    }
                }
                else
                {
                    _activeActorStartLandId = -1;
                    _activeActorStartFromVisual = false;
                    _activeActorLastSeenLandId = -1;
                    _activeActorLastSeenFromVisual = false;
                }
                _activeActorSteppedThisTurn = false;
            }
            else if (hasCurrentActor && !activeAwaitingReplacement && curActorId == _roundTracker.EffectiveActiveActorId)
            {
                int nowLand = ReadUnitLandIdVerified(currentActor, out bool nowFromVisual);
                if (nowLand >= 0 && nowFromVisual)
                {
                    if (!_turnStartLayoutInvalidated && _activeActorStartLandId < 0)
                    {
                        _activeActorStartLandId = nowLand;
                        _activeActorStartFromVisual = true;
                    }
                    if (_activeActorLastSeenLandId < 0)
                    {
                        _activeActorLastSeenLandId = nowLand;
                        _activeActorLastSeenFromVisual = true;
                    }
                    else if (!_activeActorLastSeenFromVisual)
                    {
                        if (!_turnStartLayoutInvalidated && !_activeActorSteppedThisTurn && !_activeActorStartFromVisual)
                        {
                            _activeActorStartLandId = nowLand;
                            _activeActorStartFromVisual = true;
                            _activeActorLastSeenLandId = nowLand;
                            _activeActorLastSeenFromVisual = true;
                        }
                        else if (nowLand == _activeActorLastSeenLandId)
                        {
                            _activeActorLastSeenFromVisual = true;
                        }
                        else
                        {
                            _activeActorSteppedThisTurn = true;
                            _activeActorLastSeenLandId = nowLand;
                            _activeActorLastSeenFromVisual = true;
                        }
                    }
                    else if (nowLand != _activeActorLastSeenLandId)
                    {
                        _activeActorSteppedThisTurn = true;
                        _activeActorLastSeenLandId = nowLand;
                        SyncDeferredSkillMoveBundlesWithClient(AtomicRead(ref _layoutGeneration), curActorId, nowLand);
                    }
                }
            }

            RefreshCombatCaptureAfterPoll(curRound);
            return matchSync;
        }

        private void RefreshCombatCaptureAfterPoll(int curRound)
        {
            // A rejected outgoing poll must never advance the capture watermark with a stale actor.
            var existingCtx = AtomicRead(ref _combatCaptureContext);
            int curLayout = AtomicRead(ref _layoutGeneration);
            long liveActorForCtx = _roundTracker.ActiveActorId;
            int liveRoundForCtx = curRound >= 0 ? curRound : _roundTracker.LastObservedRound;
            long drainedSeq = _lastDrainedPresenceSeq;
            if (existingCtx.ActiveActorId != liveActorForCtx ||
                existingCtx.CurrentRound != liveRoundForCtx ||
                existingCtx.LayoutGeneration != curLayout ||
                existingCtx.MatchRoomId != _matchRoomId ||
                existingCtx.MatchStartTime != _matchStartTime ||
                existingCtx.SnapshotEventSeq < drainedSeq)
            {
                bool keepMaps = existingCtx.LayoutGeneration == curLayout &&
                                existingCtx.MatchRoomId == _matchRoomId &&
                                existingCtx.MatchStartTime == _matchStartTime;
                bool keepTiles = keepMaps && AtomicRead(ref _latestQueuedMovementSeq) <= existingCtx.SnapshotEventSeq;
                AtomicWrite(ref _combatCaptureContext, new CombatCaptureContext(
                    _matchRoomId,
                    _matchStartTime,
                    curLayout,
                    liveActorForCtx,
                    liveRoundForCtx,
                    keepTiles ? existingCtx.UnitLandIds : new Dictionary<long, int>(0),
                    keepMaps ? existingCtx.UnitBossMarks : new Dictionary<long, IReadOnlyList<LiveBuffEntry>>(0),
                    keepMaps ? existingCtx.HeroUnitIds : new HashSet<long>(),
                    drainedSeq));
            }
        }


        private void ClearUnitIncarnationState(long unitId, bool preserveRetiredSpawnFingerprint = false, long retirementCutoffSeq = -1)
        {
            if (unitId <= 0) return;
            _linglingByUnit.Remove(unitId);
            _pendingPlaceByMonster.Remove(unitId);
            _pendingPursuitByMonster.Remove(unitId);
            _pendingCombatByMonster.Remove(unitId);
            _pendingStealByMonster.Remove(unitId);
            _pendingDiceByOwner.Remove(unitId);
            _unitBuffLedgers.Remove(unitId);
            _eventHpByUnit.Remove(unitId);
            _eventMaxHpByUnit.Remove(unitId);
            _eventGoldByUnit.Remove(unitId);
            _eventCrimeByUnit.Remove(unitId);
            _eventMarkByUnit.Remove(unitId);
            _eventNotSelectByUnit.Remove(unitId);
            if (retirementCutoffSeq < 0 || !_eventAddMoveOrderSeqByUnit.TryGetValue(unitId, out long moveOrder) ||
                moveOrder <= retirementCutoffSeq)
            {
                _eventAddMoveByUnit.Remove(unitId);
                _eventAddMoveOrderSeqByUnit.Remove(unitId);
            }
            _cachedLiveAddMoveByUnit.Remove(unitId);
            _eventHpOrderSeqByUnit.Remove(unitId);
            _lastLethalEventHpOrderSeqByUnit.Remove(unitId);
            _eventGoldOrderSeqByUnit.Remove(unitId);
            _eventCrimeOrderSeqByUnit.Remove(unitId);
            _eventMarkOrderSeqByUnit.Remove(unitId);
            _eventNotSelectOrderSeqByUnit.Remove(unitId);
            _pendingEventGoldUnits.Remove(unitId);
            _pendingEventCrimeUnits.Remove(unitId);
            _pendingMarkReseedUnits.Remove(unitId);
            _roundTracker.ForgetPlayerTurn(unitId);
            _pendingEventNotSelectUnits.Remove(unitId);
            _latestLogicalLandByUnit.Remove(unitId);
            _pendingLogicalRelocByUnit.Remove(unitId);
            _observedWalkSinceSnapshotIds.Remove(unitId);
            _lastWalkSeqByUnit.Remove(unitId);
            _lastWalkEventSecByUnit.Remove(unitId);
            _lastHeroVisualLandForArrival.Remove(unitId);
            _arrivalLethalHpSeqByUnit.Remove(unitId);
            _freshSpawnedMonsterIds.Remove(unitId);
            _freshSpawnVisibilityExemptIds.Remove(unitId);
            _quarantinedMonsterIds.Remove(unitId);
            _quarantinedHeroIds.Remove(unitId);
            _observedVisibleHeroes.Remove(unitId);
            _observedVisibleMonsters.Remove(unitId);
            _observedHpBaselineByUnit.Remove(unitId);
            _confirmedLethalHeroByUnit.Remove(unitId);
            _buffOverflowPendingReseedByUnit.Remove(unitId);
            _lastFullBuffOpSeqByUnit.Remove(unitId);
            _inferredAmbiguousReseedUnits.Remove(unitId);
            _firstSightingWardenReviveUntilSec.Remove(unitId);
            _quarantinedMonsterMetaByUnit.Remove(unitId);
            _bossPhaseByUnit.Remove(unitId);
            _expectedFullSnapshotMonsters.Remove(unitId);
            RecordV12MonsterDisappear(unitId, retirementCutoffSeq);
            _freshSpawnedMonsterIds.Remove(unitId);
            if (preserveRetiredSpawnFingerprint)
            {
                if (_lastExplicitSpawnByUnit.TryGetValue(unitId, out var retiredFp))
                {
                    retiredFp.Retired = true;
                    if (!retiredFp.HasBoundHeroRef &&
                        _memories.TryGetValue(unitId, out var retMem) &&
                        retMem.LastHeroRef != null)
                    {
                        retiredFp.BoundHeroRef = new WeakReference(retMem.LastHeroRef);
                        retiredFp.HasBoundHeroRef = true;
                    }
                    _lastExplicitSpawnByUnit[unitId] = retiredFp;
                    ArchiveSpawnFingerprintAsRetired(unitId, retiredFp);
                }
            }
            else
            {
                _lastExplicitSpawnByUnit.Remove(unitId);
            }
            _skillMoveBundles.ClearForMover(unitId);
            RemoveSkillMoveWatchesForMover(unitId, retirementCutoffSeq > 0 ? retirementCutoffSeq : long.MaxValue);
            if (_knownPlayerIds.Contains(unitId))
            {
                if (_confirmedHeroFields.TryGetValue(unitId, out var hc))
                {
                    hc.ResetCachedAttributes();
                }
            }
            else
            {
                _confirmedHeroFields.Remove(unitId);
            }
        }

        private void RetireMonster(long monsterId, double nowSec, bool preserveReconnectBaselineForSpawn = false, long retirementCutoffSeq = -1)
        {
            ClearUnitIncarnationState(monsterId, preserveRetiredSpawnFingerprint: !preserveReconnectBaselineForSpawn, retirementCutoffSeq: retirementCutoffSeq);
            _memories.Remove(monsterId);
            _rosterAliveMonsterIds.Remove(monsterId);
            _confirmedHeroFields.Remove(monsterId);
            if (!preserveReconnectBaselineForSpawn)
            {
                // Record the ACTUAL retirement boundary sequence (Disappear seq or death/departure observation boundary),
                // NEVER CurrentPublishedEventSeq(), so a same-batch respawn's post-spawn Buff/HP updates are NEVER discarded!
                long cutoff = retirementCutoffSeq >= 0 ? retirementCutoffSeq : _lastDrainedPresenceSeq;
                if (cutoff > 0) _incarnationGate.RecordRetirementCutoff(monsterId, cutoff);
                _reconnectReconciler.OnUnitRemoved(monsterId);
            }
            _roundTracker.RemoveDeadMonster(monsterId);
            _retiredMonsterSec[monsterId] = nowSec;
        }



        private bool IsMatchingEventStamp(long eventRoomId, long eventStartTime, int eventMatchGeneration)
        {
            if (_matchRoomId == 0 && _matchStartTime == 0)
                return eventMatchGeneration == AtomicRead(ref _matchGeneration);
            if (eventRoomId != 0 || eventStartTime != 0)
                return eventRoomId == _matchRoomId && eventStartTime == _matchStartTime;
            // Failed-stamp (0,0) events must belong to the current match generation and cannot cross a confirmed match switch.
            return eventMatchGeneration == AtomicRead(ref _matchGeneration);
        }

        private void ResetForNewMatch(long newRoomId, long newStartTime, bool confirmedMatchSwitch)
        {
            RecordMainThread();
            if (confirmedMatchSwitch && (_matchRoomId != 0 || _matchStartTime != 0))
            {
                _lastExitedMatchRoomId = _matchRoomId;
                _lastExitedMatchStartTime = _matchStartTime;
            }
            _memories.Clear();
            _reconnectReconciler.Reset();
            _incarnationGate.Reset();
            _lastFullSnapshotResetSeq = 0;
            _lastExplicitFullSnapshotResetSeq = 0;
            _lastFullSnapshotResetWasInferred = false;
            _inferredReplacementHeroRefByUnit.Clear();
            _inferredAmbiguousReseedUnits.Clear();
            _lastAcceptedActionStartSeq = 0;
            _acceptedActionStartSeqsThisDrain.Clear();
            _dirtySeenAllIds.Clear();
            _dirtyConflictingIds.Clear();
            _dirtySeenHeroIds.Clear();
            _dirtySeenMonsterIds.Clear();
            _nextNameOrdinalByName.Clear();
            _disambiguatedNames.Clear();
            _rosterAliveMonsterIds.Clear();
            _knownPlayerIds.Clear();
            _missingHeroAuthoritativeFrames.Clear();
            _lastKnownPlayerAlive.Clear();
            _lastHeroProtoNodeId.Clear();
            _observedVisibleHeroes.Clear();
            _observedVisibleMonsters.Clear();
            _observedHpBaselineByUnit.Clear();
            _confirmedLethalHeroByUnit.Clear();
            _retiredLethalMonsterByUnit.Clear();
            _hasSnapshotBoundary = false;
            _lastSnapshotBoundaryRound = -1;
            _lastSnapshotBoundaryTurnSeq = 0;
            _lastSnapshotBoundaryBossOrderSeq = 0;
            _lastDrainedPresenceSeq = 0;
            _ackedTransitionSourceLayoutGen = -1;
            _ackedTransitionTargetLayoutGen = -1;
            _consumedMigrationTransitionVersion = 0;
            _nextRelocSubIndex = 0;
            _syncDirtyTracker.Clear();
            _preLayoutHeroProtoNodeId.Clear();
            _heroConfirmedOnCurrentLayout.Clear();
            _heroVisualConfirmedOnCurrentLayout.Clear();
            _confirmedHeroFields.Clear();
            _currentLayoutLandById.Clear();
            _awaitingPostLayoutHeroConfirmation = false;
            _retiredMonsterSec.Clear();
            _presenceLedger.Reset();
            _linglingByUnit.Clear();
            _appliedStateRevision = 0;
            _lastAbsenceStepFrame = -1;
            _pendingReplacedUnitIdsForSnapshot.Clear();
            _pendingSpawnReplacedUnitIdsForSnapshot.Clear();
            _replacedUnitIdsThisSample.Clear();
            _spawnReplacedUnitIdsThisSample.Clear();
            _pendingReseedRoundTracker = false;
            _pendingExplicitActionReset = false;
            _pendingLogicalRelocByUnit.Clear();
            _observedWalkSinceSnapshotIds.Clear();
            _lastWalkSeqByUnit.Clear();
            _lastHeroVisualLandForArrival.Clear();
            _arrivalLethalHpSeqByUnit.Clear();
            _lastExplicitSpawnByUnit.Clear();
            _retiredSpawnFingerprintsByUnit.Clear();
            _heldTransitionRelocations.Clear();
            _heldTransitionPlaces.Clear();
            _heldTransitionSkillMoves.Clear();
            _freshSpawnVisibilityExemptIds.Clear();
            _quarantinedHeroIds.Clear();
            _quarantinedMonsterIds.Clear();
            _quarantinedMonsterMetaByUnit.Clear();
            _retiredZeroHpWardenIds.Clear();
            _firstSightingWardenReviveUntilSec.Clear();
            _buffOverflowPendingReseedByUnit.Clear();
            _lastFullBuffOpSeqByUnit.Clear();
            _ambiguousDuplicateSpawnByUnit.Clear();
            _expectedFullSnapshotMonsters.Clear();
            _hasExpectedFullSnapshotMonsters = false;
            _bossPhaseByUnit.Clear();
            _hasPveBossGlobalPhase = false;
            _pveBossGlobalAwake = false;
            _pveBossGlobalPhaseSeq = 0;
            _hasObservedReplaySession = false;
            _lastReplaySessionGeneration = 0;
            _lastReplayPlaybackStartFrame = -1;
            _lastReplayCurrentPlayerRef = null;
            _lastReplayCurRoomInfoRef = null;
            _drainBuffOverflowsBuf.Clear();
            _drainBossPhaseBuf.Clear();
            _unitBuffLedgers.Clear();
            _skillMoveBundles.Clear();
            _eventHpByUnit.Clear();
            _eventMaxHpByUnit.Clear();
            _eventGoldByUnit.Clear();
            _eventCrimeByUnit.Clear();
            _eventMarkByUnit.Clear();
            _eventNotSelectByUnit.Clear();
            _eventAddMoveByUnit.Clear();
            _cachedLiveAddMoveByUnit.Clear();
            _latestLogicalThreatMonsters.Clear();
            _latestThreatRosterIncomplete = true;
            _eventHpOrderSeqByUnit.Clear();
            _lastLethalEventHpOrderSeqByUnit.Clear();
            _eventGoldOrderSeqByUnit.Clear();
            _eventCrimeOrderSeqByUnit.Clear();
            _eventMarkOrderSeqByUnit.Clear();
            _eventNotSelectOrderSeqByUnit.Clear();
            _eventAddMoveOrderSeqByUnit.Clear();
            _pendingEventGoldUnits.Clear();
            _pendingEventCrimeUnits.Clear();
            _pendingMarkReseedUnits.Clear();
            _pendingEventNotSelectUnits.Clear();
            _snapshotArrowReadsByMonster.Clear();
            _deferredBatchBuf.Clear();
            _preRetiredFlushedBundlesBuf.Clear();
            _preRetiredConsumedTilesBuf.Clear();
            _snapshottedConsumedTilesBuf.Clear();
            _closedUnitCutoffsThisDrain.Clear();
            _drainCombatsForMarksBuf.Clear();
            _markResolvedCombatsBuf.Clear();
            _latestLogicalLandByUnit.Clear();
            _lastWalkEventSecByUnit.Clear();
            _freshSpawnedMonsterIds.Clear();
            _hasSeenFreshFullSnapshot = false;
            _rosterEntriesBuf.Clear();
            _reconcileBuf.Clear();
            _snapLogicalMonstersBuf.Clear();
            _snapNameLookupBuf.Clear();
            _liveBuffScratchBuf.Clear();
            _rosterSnapshotGeneration++;
            _recentExactDisplacements.Clear();
            _lastAcceptedHeroIdToPlayerId.Clear();
            _lastAcceptedTrueCulpritIds.Clear();
            _knownPlayerCount = 0;
            _nextSpawnSequence = 1;
            _localPlayerId = 0;
            _activeActorStartLandId = -1;
            _activeActorStartFromVisual = false;
            _activeActorLastSeenLandId = -1;
            _activeActorLastSeenFromVisual = false;
            _turnStartLayoutInvalidated = false;
            _snapshotPlayers = null;
            _snapshotPlayerMapIndex = -1;
            _continuousReplayActorId = 0;
            _activeActorSteppedThisTurn = false;
            _currentTurnOwnerStartDiceSeq = 0;
            _roundTracker.Reset(0);
            PublishTurnStampIfChanged();

            bool hasNewIdentity = newRoomId != 0 || newStartTime != 0;
            int prevMatchGen = 0;
            int newMatchGen;
            int newLayoutGen;
            long latestSeqSnapshot;
            long minAdoptedPlaceSeq = long.MaxValue;

            bool IsIncomingMatchRecord(long rRoom, long rStart, int rGen)
            {
                if (hasNewIdentity && (rRoom != 0 || rStart != 0))
                    return rRoom == newRoomId && rStart == newStartTime;
                return !confirmedMatchSwitch && rGen == prevMatchGen;
            }

            // R10-H4: Perform closing the old handoff epoch, clearing ALL callback-owned map/turn state,
            // publishing the new match identity/generation, restoring incoming-match presence overflow state,
            // and adopting queued/parked records as ONE SINGLE synchronized transition under _eventOrderLock
            // (with _placeQueueLock nested in canonical _eventOrderLock -> _placeQueueLock order) so NO
            // outgoing 1086 / minimap / combat callback can slip into the handoff interval!
            lock (_eventOrderLock)
            {
                if (confirmedMatchSwitch)
                {
                    _matchHandoffEpoch++;
                    _pendingCombatSnapshotSeq = 0;
                }
                _advertisedMapIndex = -1;
                _capturedMapIndex = -1;
                _replayBoardAckPending = false;
                _pendingTargetMapIndex = -1;
                _pendingMapTransitionTargetByVersion.Clear();
                _mapTransitionTargetHistoryByVersion.Clear();
                _canceledMapTransitionVersions.Clear();
                _pendingMapLayoutTransition = false;
                _ackedMapIndexTransitionVersion = AtomicRead(ref _mapIndexTransitionVersion);
                _prevAckedTransitionVersion = _ackedMapIndexTransitionVersion;
                _lastCapturedLandManager = null;
                _lastCapturedNodeDict = null;
                _queuedMoveEndedActorId = 0;
                _latestQueuedActionStartActorId = 0;
                _latestQueuedActionStartSeq = 0;
                _latestQueuedActionStartRoomId = 0;
                _latestQueuedActionStartTime = 0;
                _latestQueuedActionStartGen = 0;
                _latestQueuedRound = -1;
                _latestQueuedRoundSeq = 0;
                _latestQueuedRoundRoomId = 0;
                _latestQueuedRoundTime = 0;
                _latestQueuedRoundGen = 0;
                AtomicWrite(ref _latestQueuedMovementSeq, 0L);

                prevMatchGen = AtomicRead(ref _matchGeneration);
                AtomicWrite(ref _matchRoomId, newRoomId);
                AtomicWrite(ref _matchStartTime, newStartTime);
                newMatchGen = confirmedMatchSwitch ? Interlocked.Increment(ref _matchGeneration) : prevMatchGen;
                AtomicWrite(ref _combatCaptureContext, CombatCaptureContext.Empty);

                // R10-H5: Restore any recorded presence-overflow discard sequence belonging to the incoming match
                // (never blindly clearing overflow across match adoption!).
                long adoptedDiscardSeq = 0;
                if (_presenceOverflowDiscardSeqByMatch.TryGetValue((newRoomId, newStartTime), out long incomingDiscard))
                    adoptedDiscardSeq = incomingDiscard;
                if (!confirmedMatchSwitch &&
                    hasNewIdentity &&
                    _presenceOverflowDiscardSeqByMatch.TryGetValue((0L, 0L), out long provDiscard) &&
                    provDiscard > adoptedDiscardSeq)
                {
                    adoptedDiscardSeq = provDiscard;
                }
                _presenceOverflowDiscardSeqByMatch.Clear();
                if (adoptedDiscardSeq > 0)
                    _presenceOverflowDiscardSeqByMatch[(newRoomId, newStartTime)] = adoptedDiscardSeq;
                AtomicWrite(ref _presenceOverflowDiscardSeq, adoptedDiscardSeq);

                // R10-M2: Retain generation/match-scoped battle registrations cleanly across match handoff.
                _battleRegistry.RetainMatch(newRoomId, newStartTime, newMatchGen, confirmedMatchSwitch);

                lock (_placeQueueLock)
                {
                    latestSeqSnapshot = _nextPlaceSeq;
                    _lastValidatedBoard = null;
                    _previousBoardBeforeTopologyChange = null;
                    newLayoutGen = Interlocked.Increment(ref _layoutGeneration);
                    var combinedPlaces = new List<SkillDisplacementRecord>(_parkedOtherMatchPlaces.Count + _placeQueue.Count);
                    for (int i = 0; i < _parkedOtherMatchPlaces.Count; i++) combinedPlaces.Add(_parkedOtherMatchPlaces[i]);
                    _parkedOtherMatchPlaces.Clear();
                    while (_placeQueue.Count > 0) combinedPlaces.Add(_placeQueue.Dequeue());
                    for (int i = 0; i < combinedPlaces.Count; i++)
                    {
                        var pl = combinedPlaces[i];
                        if (pl == null || pl.TargetMonsterId == 0 || pl.NewLandId < 0) continue;
                        if (!IsIncomingMatchRecord(pl.MatchRoomId, pl.MatchStartTime, pl.MatchGeneration)) continue;
                        pl.MatchGeneration = newMatchGen;
                        pl.LayoutGeneration = newLayoutGen;
                        pl.ValidatedForCurrentLayout = false;
                        pl.ObservedIncompatibleWithPreviousBoard = false;
                        pl.LastCheckedBoardRevision = 0;
                        if (pl.PlaceSeq < minAdoptedPlaceSeq) minAdoptedPlaceSeq = pl.PlaceSeq;
                        if (_placeQueue.Count >= MaxQueuedEvents) _placeQueue.Dequeue();
                        _placeQueue.Enqueue(pl);
                    }
                }
                Interlocked.Increment(ref _boardScanRevision);
                PromoteDelayedSiteBucketsOnMatchSwitchLocked(newRoomId, newStartTime, newMatchGen, newLayoutGen, IsIncomingMatchRecord);

                for (int i = _activeSkillMoveWatches.Count - 1; i >= 0; i--)
                {
                    var w = _activeSkillMoveWatches[i];
                    if (w != null && IsIncomingMatchRecord(w.MatchRoomId, w.MatchStartTime, w.MatchGeneration))
                    {
                        w.MatchGeneration = newMatchGen;
                        w.DuringPendingTransition = false;
                        if (w.ConsumedStampsByLand.Count > 0)
                        {
                            var landKeys = new List<int>(w.ConsumedStampsByLand.Keys);
                            for (int ki = 0; ki < landKeys.Count; ki++)
                            {
                                var st = w.ConsumedStampsByLand[landKeys[ki]];
                                st.DuringPendingTransition = false;
                                w.ConsumedStampsByLand[landKeys[ki]] = st;
                            }
                        }
                    }
                    else
                    {
                        _activeSkillMoveWatches.RemoveAt(i);
                    }
                }
                var keptPresence = new List<QueuedPresenceEvent>(_parkedOtherMatchPresence.Count + _presenceEventQueue.Count);
                for (int i = 0; i < _parkedOtherMatchPresence.Count; i++)
                {
                    var pe = _parkedOtherMatchPresence[i];
                    if (IsIncomingMatchRecord(pe.MatchRoomId, pe.MatchStartTime, pe.MatchGeneration))
                    {
                        pe.MatchGeneration = newMatchGen;
                        keptPresence.Add(pe);
                    }
                }
                _parkedOtherMatchPresence.Clear();
                for (int i = 0; i < _presenceEventQueue.Count; i++)
                {
                    var pe = _presenceEventQueue[i];
                    if (IsIncomingMatchRecord(pe.MatchRoomId, pe.MatchStartTime, pe.MatchGeneration))
                    {
                        pe.MatchGeneration = newMatchGen;
                        keptPresence.Add(pe);
                    }
                }
                _presenceEventQueue.Clear();
                _presenceEventQueue.AddRange(keptPresence);
                _presenceCompactionThreshold = Math.Max(MaxQueuedEvents, _presenceEventQueue.Count * 2);

                var combinedTurns = new List<ProtocolTurnEvent>(_parkedOtherMatchTurns.Count + _protocolTurnQueue.Count);
                for (int i = 0; i < _parkedOtherMatchTurns.Count; i++) combinedTurns.Add(_parkedOtherMatchTurns[i]);
                _parkedOtherMatchTurns.Clear();
                while (_protocolTurnQueue.Count > 0) combinedTurns.Add(_protocolTurnQueue.Dequeue());
                for (int i = 0; i < combinedTurns.Count; i++)
                {
                    var pt = combinedTurns[i];
                    if (IsIncomingMatchRecord(pt.MatchRoomId, pt.MatchStartTime, pt.MatchGeneration))
                    {
                        pt.MatchGeneration = newMatchGen;
                        if (pt.Kind == 5)
                        {
                            pt.LayoutGeneration = newLayoutGen;
                            pt.MapTransitionVersion = AtomicRead(ref _mapIndexTransitionVersion);
                        }
                        if (_protocolTurnQueue.Count >= MaxQueuedEvents) _protocolTurnQueue.Dequeue();
                        _protocolTurnQueue.Enqueue(pt);
                    }
                }

                var combinedRelocs = new List<UnitRelocationEvent>(_parkedOtherMatchRelocs.Count + _relocationQueue.Count);
                for (int i = 0; i < _parkedOtherMatchRelocs.Count; i++) combinedRelocs.Add(_parkedOtherMatchRelocs[i]);
                _parkedOtherMatchRelocs.Clear();
                while (_relocationQueue.Count > 0) combinedRelocs.Add(_relocationQueue.Dequeue());
                for (int i = 0; i < combinedRelocs.Count; i++)
                {
                    var rel = combinedRelocs[i];
                    if (IsIncomingMatchRecord(rel.MatchRoomId, rel.MatchStartTime, rel.MatchGeneration))
                    {
                        rel.MatchGeneration = newMatchGen;
                        rel.LayoutGeneration = newLayoutGen;
                        rel.NeedsLayoutValidation = true;
                        if (_relocationQueue.Count >= MaxQueuedEvents) _relocationQueue.Dequeue();
                        _relocationQueue.Enqueue(rel);
                    }
                }

                var combinedAttrs = new List<LiveAttrEvent>(_parkedOtherMatchAttrs.Count + _liveAttrQueue.Count);
                for (int i = 0; i < _parkedOtherMatchAttrs.Count; i++) combinedAttrs.Add(_parkedOtherMatchAttrs[i]);
                _parkedOtherMatchAttrs.Clear();
                while (_liveAttrQueue.Count > 0) combinedAttrs.Add(_liveAttrQueue.Dequeue());
                for (int i = 0; i < combinedAttrs.Count; i++)
                {
                    var la = combinedAttrs[i];
                    if (IsIncomingMatchRecord(la.MatchRoomId, la.MatchStartTime, la.MatchGeneration))
                    {
                        la.MatchGeneration = newMatchGen;
                        if (_liveAttrQueue.Count >= MaxQueuedEvents)
                        {
                            CoalesceOverflowLiveAttrLocked(_liveAttrQueue.Dequeue());
                        }
                        _liveAttrQueue.Enqueue(la);
                    }
                }
                if (_overflowAttrBuckets.Count > 0)
                {
                    var keptOverflow = new List<OverflowAttrBucket>(_overflowAttrBuckets.Count);
                    foreach (var ob in _overflowAttrBuckets.Values)
                    {
                        if (IsIncomingMatchRecord(ob.MatchRoomId, ob.MatchStartTime, ob.MatchGeneration))
                        {
                            var copy = ob;
                            copy.MatchGeneration = newMatchGen;
                            keptOverflow.Add(copy);
                        }
                    }
                    _overflowAttrBuckets.Clear();
                    for (int oi = 0; oi < keptOverflow.Count; oi++)
                    {
                        var ob = keptOverflow[oi];
                        _overflowAttrBuckets[(ob.UnitId, ob.MatchRoomId, ob.MatchStartTime, ob.MatchGeneration, ob.SnapshotEpoch, ob.UnitIncarnationEpoch)] = ob;
                    }
                }
                if (_parkedOtherMatchBuffOverflows.Count > 0)
                {
                    // D4-M1 / D5-M5: Adopt match+unit coalesced incoming-room buff overflow invalidations!
                    foreach (var bo in _parkedOtherMatchBuffOverflows.Values)
                    {
                        if (!IsIncomingMatchRecord(bo.MatchRoomId, bo.MatchStartTime, bo.MatchGen)) continue;
                        var bKey = (bo.UnitId, bo.MatchRoomId, bo.MatchStartTime, newMatchGen, 0L, 0L);
                        _overflowAttrBuckets.TryGetValue(bKey, out var bucket);
                        bucket.UnitId = bo.UnitId;
                        bucket.MatchRoomId = bo.MatchRoomId;
                        bucket.MatchStartTime = bo.MatchStartTime;
                        bucket.MatchGeneration = newMatchGen;
                        bucket.SnapshotEpoch = 0L;
                        bucket.UnitIncarnationEpoch = 0L;
                        if (!bucket.HasBuffOverflow || bo.Seq >= bucket.BuffOverflowSeq)
                        {
                            bucket.HasBuffOverflow = true;
                            bucket.BuffOverflowSeq = bo.Seq;
                            bucket.BuffOverflowHeroRef = bo.HeroRef;
                            bucket.HasBuffOverflowHeroRef = bo.HasHeroRef;
                        }
                        _overflowAttrBuckets[bKey] = bucket;
                    }
                    _parkedOtherMatchBuffOverflows.Clear();
                }
                if (confirmedMatchSwitch)
                {
                    _enqueuedUnitIncarnationEpoch.Clear();
                    void RetainEpoch(long id, long epoch)
                    {
                        if (epoch > 0 && (!_enqueuedUnitIncarnationEpoch.TryGetValue(id, out long old) || old < epoch))
                            _enqueuedUnitIncarnationEpoch[id] = epoch;
                    }
                    foreach (var attr in _liveAttrQueue) RetainEpoch(attr.UnitId, attr.UnitIncarnationEpoch);
                    foreach (var bucket in _overflowAttrBuckets.Values) RetainEpoch(bucket.UnitId, bucket.UnitIncarnationEpoch);
                    foreach (var presence in keptPresence) RetainEpoch(presence.UnitId, presence.UnitIncarnationEpoch);
                }
                var combinedBossPhases = new List<BossPhaseEvent>(_parkedOtherMatchBossPhases.Count + _bossPhaseQueue.Count);
                for (int i = 0; i < _parkedOtherMatchBossPhases.Count; i++) combinedBossPhases.Add(_parkedOtherMatchBossPhases[i]);
                _parkedOtherMatchBossPhases.Clear();
                while (_bossPhaseQueue.Count > 0) combinedBossPhases.Add(_bossPhaseQueue.Dequeue());
                for (int i = 0; i < combinedBossPhases.Count; i++)
                {
                    var bp = combinedBossPhases[i];
                    if (IsIncomingMatchRecord(bp.MatchRoomId, bp.MatchStartTime, bp.MatchGeneration))
                    {
                        bp.MatchGeneration = newMatchGen;
                        if (_bossPhaseQueue.Count >= MaxQueuedEvents) _bossPhaseQueue.Dequeue();
                        _bossPhaseQueue.Enqueue(bp);
                    }
                }

                var combinedWalks = new List<MoveWalkRecord>(_parkedOtherMatchWalks.Count + _moveWalkQueue.Count);
                for (int i = 0; i < _parkedOtherMatchWalks.Count; i++) combinedWalks.Add(_parkedOtherMatchWalks[i]);
                _parkedOtherMatchWalks.Clear();
                while (_moveWalkQueue.Count > 0) combinedWalks.Add(_moveWalkQueue.Dequeue());
                for (int i = 0; i < combinedWalks.Count; i++)
                {
                    var mv = combinedWalks[i];
                    if (IsIncomingMatchRecord(mv.MatchRoomId, mv.MatchStartTime, mv.MatchGeneration))
                    {
                        mv.MatchGeneration = newMatchGen;
                        mv.LayoutGeneration = newLayoutGen;
                        if (_moveWalkQueue.Count >= MaxQueuedEvents) _moveWalkQueue.Dequeue();
                        _moveWalkQueue.Enqueue(mv);
                    }
                }

                var combinedSkillMoves = new List<SkillMoveQueueRecord>(_parkedOtherMatchSkillMoves.Count + _skillMoveQueue.Count);
                for (int i = 0; i < _parkedOtherMatchSkillMoves.Count; i++) combinedSkillMoves.Add(_parkedOtherMatchSkillMoves[i]);
                _parkedOtherMatchSkillMoves.Clear();
                while (_skillMoveQueue.Count > 0) combinedSkillMoves.Add(_skillMoveQueue.Dequeue());
                for (int i = 0; i < combinedSkillMoves.Count; i++)
                {
                    var sm = combinedSkillMoves[i];
                    if (IsIncomingMatchRecord(sm.MatchRoomId, sm.MatchStartTime, sm.MatchGeneration))
                    {
                        sm.MatchGeneration = newMatchGen;
                        sm.LayoutGeneration = newLayoutGen;
                        sm.DuringPendingTransition = false;
                        if (_skillMoveQueue.Count >= MaxQueuedEvents) _skillMoveQueue.Dequeue();
                        _skillMoveQueue.Enqueue(sm);
                    }
                }

                var combinedCombats = new List<CombatRecord>(_parkedOtherMatchCombats.Count + _combatQueue.Count);
                for (int i = 0; i < _parkedOtherMatchCombats.Count; i++) combinedCombats.Add(_parkedOtherMatchCombats[i]);
                _parkedOtherMatchCombats.Clear();
                while (_combatQueue.Count > 0) combinedCombats.Add(_combatQueue.Dequeue());
                for (int i = 0; i < combinedCombats.Count; i++)
                {
                    var cq = combinedCombats[i];
                    if (IsIncomingMatchRecord(cq.MatchRoomId, cq.MatchStartTime, cq.MatchGeneration))
                    {
                        cq.MatchGeneration = newMatchGen;
                        cq.LayoutGeneration = newLayoutGen;
                        cq.PublishedActorAtEvent = 0;
                        cq.PublishedTurnSequenceAtEvent = 0;
                        cq.PublishedRoundAtEvent = -1;
                        if (!cq.RegisterAfterSnapshot && cq.BattleId > 0) _battleRegistry.TryRegisterFirstReceipt(cq.MatchRoomId, cq.MatchStartTime, newMatchGen, cq.BattleId);
                        if (_combatQueue.Count >= MaxQueuedEvents) _combatQueue.Dequeue();
                        _combatQueue.Enqueue(cq);
                    }
                }

                var combinedSteals = new List<ThiefStealRecord>(_parkedOtherMatchSteals.Count + _thiefStealQueue.Count);
                for (int i = 0; i < _parkedOtherMatchSteals.Count; i++) combinedSteals.Add(_parkedOtherMatchSteals[i]);
                _parkedOtherMatchSteals.Clear();
                while (_thiefStealQueue.Count > 0) combinedSteals.Add(_thiefStealQueue.Dequeue());
                for (int i = 0; i < combinedSteals.Count; i++)
                {
                    var tsq = combinedSteals[i];
                    if (IsIncomingMatchRecord(tsq.MatchRoomId, tsq.MatchStartTime, tsq.MatchGeneration))
                    {
                        tsq.MatchGeneration = newMatchGen;
                        tsq.LayoutGeneration = newLayoutGen;
                        tsq.PublishedActorAtEvent = 0;
                        tsq.PublishedTurnSequenceAtEvent = 0;
                        tsq.PublishedRoundAtEvent = -1;
                        if (_thiefStealQueue.Count >= MaxQueuedEvents) _thiefStealQueue.Dequeue();
                        _thiefStealQueue.Enqueue(tsq);
                    }
                }
            }

            if (_pendingPursuitByMonster.Count > 0)
            {
                List<long> dropPursuits = null;
                foreach (var kv in _pendingPursuitByMonster)
                {
                    var list = kv.Value;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        var p = list[i];
                        if (p != null && IsIncomingMatchRecord(p.MatchRoomId, p.MatchStartTime, p.MatchGeneration))
                        {
                            p.MatchGeneration = newMatchGen;
                            p.LayoutGeneration = newLayoutGen;
                            p.NeedsLayoutValidation = true;
                        }
                        else
                        {
                            list.RemoveAt(i);
                        }
                    }
                    if (list.Count == 0)
                    {
                        if (dropPursuits == null) dropPursuits = new List<long>();
                        dropPursuits.Add(kv.Key);
                    }
                }
                if (dropPursuits != null)
                {
                    for (int i = 0; i < dropPursuits.Count; i++) _pendingPursuitByMonster.Remove(dropPursuits[i]);
                }
            }

            // Partition existing main-thread pending Places by incoming match identity.
            List<long> emptyMonsters = null;
            foreach (var kv in _pendingPlaceByMonster)
            {
                var list = kv.Value;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var rec = list[i];
                    if (IsIncomingMatchRecord(rec.MatchRoomId, rec.MatchStartTime, rec.MatchGeneration))
                    {
                        rec.MatchGeneration = newMatchGen;
                        rec.LayoutGeneration = newLayoutGen;
                        rec.ValidatedForCurrentLayout = false;
                        rec.ObservedIncompatibleWithPreviousBoard = false;
                        rec.LastCheckedBoardRevision = 0;
                        if (rec.PlaceSeq < minAdoptedPlaceSeq) minAdoptedPlaceSeq = rec.PlaceSeq;
                    }
                    else
                    {
                        list.RemoveAt(i);
                    }
                }
                if (list.Count == 0)
                {
                    if (emptyMonsters == null) emptyMonsters = new List<long>();
                    emptyMonsters.Add(kv.Key);
                }
            }
            if (emptyMonsters != null)
            {
                for (int i = 0; i < emptyMonsters.Count; i++) _pendingPlaceByMonster.Remove(emptyMonsters[i]);
            }

            // Set watermarks BELOW any adopted incoming-match Place so the new match's first complete
            // board scan validates them cleanly.
            long initialWatermark = minAdoptedPlaceSeq < long.MaxValue ? (minAdoptedPlaceSeq - 1) : latestSeqSnapshot;
            lock (_placeQueueLock)
            {
                _lastOldLayoutValidatedSeq = initialWatermark;
                _validatedPlaceSeq = initialWatermark;
            }

            // Partition existing + parked + queued SkillUsed records by incoming match identity and re-stamp to newLayoutGen.
            for (int i = _recentSkills.Count - 1; i >= 0; i--)
            {
                var sk = _recentSkills[i];
                if (IsIncomingMatchRecord(sk.MatchRoomId, sk.MatchStartTime, sk.MatchGeneration))
                {
                    sk.MatchGeneration = newMatchGen;
                    sk.LayoutGeneration = newLayoutGen;
                }
                else
                {
                    _recentSkills.RemoveAt(i);
                }
            }
            var promotedIncomingCasts = new List<SkillCastRecord>(4);
            for (int i = 0; i < _parkedOtherMatchSkills.Count; i++)
            {
                var skp = _parkedOtherMatchSkills[i];
                if (skp != null && IsIncomingMatchRecord(skp.MatchRoomId, skp.MatchStartTime, skp.MatchGeneration))
                {
                    skp.MatchGeneration = newMatchGen;
                    skp.LayoutGeneration = newLayoutGen;
                    _recentSkills.Add(skp);
                    promotedIncomingCasts.Add(skp);
                }
            }
            _parkedOtherMatchSkills.Clear();
            lock (_eventOrderLock)
            {
                while (_skillQueue.Count > 0)
                {
                    var skq = _skillQueue.Dequeue();
                    if (skq != null && IsIncomingMatchRecord(skq.MatchRoomId, skq.MatchStartTime, skq.MatchGeneration))
                    {
                        skq.MatchGeneration = newMatchGen;
                        skq.LayoutGeneration = newLayoutGen;
                        _recentSkills.Add(skq);
                        promotedIncomingCasts.Add(skq);
                    }
                }
                // Re-enqueue promoted incoming-match casts in EventSeq order while holding _eventOrderLock
                // so concurrent OnSkillUsed protocol callbacks cannot race with Queue<SkillCastRecord>.
                promotedIncomingCasts.Sort((a, b) => a.EventSeq.CompareTo(b.EventSeq));
                for (int i = 0; i < promotedIncomingCasts.Count; i++)
                {
                    _skillQueue.Enqueue(promotedIncomingCasts[i]);
                }
            }
            PromoteOrClearParkedV12RecordsOnMatchSwitch(newMatchGen, newLayoutGen, IsIncomingMatchRecord);

            // Partition BOTH already-drained pending dice rolls AND parked + queued dice rolls in receipt order.
            List<DiceRollRecord> drainedDice = null;
            int latestDiceSeq;
            lock (_diceQueueLock)
            {
                if (_parkedOtherMatchDice.Count > 0 || _diceQueue.Count > 0)
                {
                    drainedDice = new List<DiceRollRecord>(_parkedOtherMatchDice.Count + _diceQueue.Count);
                    for (int i = 0; i < _parkedOtherMatchDice.Count; i++) drainedDice.Add(_parkedOtherMatchDice[i]);
                    _parkedOtherMatchDice.Clear();
                    while (_diceQueue.Count > 0) drainedDice.Add(_diceQueue.Dequeue());
                }
                latestDiceSeq = _totalDiceSeq;
            }
            int minAdoptedDiceSeq = int.MaxValue;
            List<long> emptyDiceOwners = null;
            foreach (var kv in _pendingDiceByOwner)
            {
                var list = kv.Value;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var dr = list[i];
                    if (IsIncomingMatchRecord(dr.MatchRoomId, dr.MatchStartTime, dr.MatchGeneration))
                    {
                        dr.MatchGeneration = newMatchGen;
                        list[i] = dr;
                        if (dr.DiceSeq < minAdoptedDiceSeq) minAdoptedDiceSeq = dr.DiceSeq;
                    }
                    else
                    {
                        list.RemoveAt(i);
                    }
                }
                if (list.Count == 0)
                {
                    if (emptyDiceOwners == null) emptyDiceOwners = new List<long>();
                    emptyDiceOwners.Add(kv.Key);
                }
            }
            if (emptyDiceOwners != null)
            {
                for (int i = 0; i < emptyDiceOwners.Count; i++) _pendingDiceByOwner.Remove(emptyDiceOwners[i]);
            }
            if (drainedDice != null)
            {
                for (int i = 0; i < drainedDice.Count; i++)
                {
                    var dr = drainedDice[i];
                    if (dr.OwnerId <= 0) continue;
                    if (!IsIncomingMatchRecord(dr.MatchRoomId, dr.MatchStartTime, dr.MatchGeneration)) continue;
                    dr.MatchGeneration = newMatchGen;
                    if (dr.DiceSeq < minAdoptedDiceSeq) minAdoptedDiceSeq = dr.DiceSeq;
                    if (!_pendingDiceByOwner.TryGetValue(dr.OwnerId, out var seqs))
                    {
                        seqs = new List<DiceRollRecord>(4);
                        _pendingDiceByOwner[dr.OwnerId] = seqs;
                    }
                    if (seqs.Count >= 16) seqs.RemoveAt(0);
                    seqs.Add(dr);
                }
            }
            lock (_diceQueueLock)
            {
                _lastConsumedDiceSeq = minAdoptedDiceSeq < int.MaxValue ? (minAdoptedDiceSeq - 1) : latestDiceSeq;
            }

            // Partition already-drained pending combat/steal records by incoming match identity (queued incoming
            // combat/steal records remain in _combatQueue/_thiefStealQueue and pass through DrainEventQueues
            // AFTER DrainPresenceEventQueue so they never bypass _incarnationGate!).
            List<long> emptyCombatUnits = null;
            foreach (var kv in _pendingCombatByMonster)
            {
                var list = kv.Value;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var pc = list[i];
                    if (IsIncomingMatchRecord(pc.MatchRoomId, pc.MatchStartTime, pc.MatchGeneration))
                    {
                        pc.MatchGeneration = newMatchGen;
                        pc.LayoutGeneration = newLayoutGen;
                        pc.PublishedActorAtEvent = 0;
                        pc.PublishedTurnSequenceAtEvent = 0;
                        pc.PublishedRoundAtEvent = -1;
                        pc.BoundTurnSequence = -1;
                        pc.CreatedMoveSeq = -1;
                        pc.CreatedLandId = -1;
                        pc.BossLockEvaluated = false;
                        list[i] = pc;
                    }
                    else
                    {
                        list.RemoveAt(i);
                    }
                }
                if (list.Count == 0)
                {
                    if (emptyCombatUnits == null) emptyCombatUnits = new List<long>();
                    emptyCombatUnits.Add(kv.Key);
                }
            }
            if (emptyCombatUnits != null)
            {
                for (int i = 0; i < emptyCombatUnits.Count; i++) _pendingCombatByMonster.Remove(emptyCombatUnits[i]);
            }

            List<long> emptyStealUnits = null;
            foreach (var kv in _pendingStealByMonster)
            {
                var list = kv.Value;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var ps = list[i];
                    if (IsIncomingMatchRecord(ps.MatchRoomId, ps.MatchStartTime, ps.MatchGeneration))
                    {
                        ps.MatchGeneration = newMatchGen;
                        ps.LayoutGeneration = newLayoutGen;
                        ps.PublishedActorAtEvent = 0;
                        ps.PublishedTurnSequenceAtEvent = 0;
                        ps.PublishedRoundAtEvent = -1;
                        ps.BoundTurnSequence = -1;
                        ps.CreatedMoveSeq = -1;
                        ps.CreatedLandId = -1;
                        list[i] = ps;
                    }
                    else
                    {
                        list.RemoveAt(i);
                    }
                }
                if (list.Count == 0)
                {
                    if (emptyStealUnits == null) emptyStealUnits = new List<long>();
                    emptyStealUnits.Add(kv.Key);
                }
            }
            if (emptyStealUnits != null)
            {
                for (int i = 0; i < emptyStealUnits.Count; i++) _pendingStealByMonster.Remove(emptyStealUnits[i]);
            }
        }

        public MatchSyncResult EnsureSameMatch()
        {
            RecordMainThread();
            if (!Players.TryGetMatch(out var info) || (info.RoomId == 0 && info.StartTime == 0))
            {
                return MatchSyncResult.Unavailable;
            }
            bool hadMatch = _matchRoomId != 0 || _matchStartTime != 0;
            if (_matchRoomId != info.RoomId || _matchStartTime != info.StartTime)
            {
                ResetForNewMatch(info.RoomId, info.StartTime, confirmedMatchSwitch: hadMatch);
                return hadMatch ? MatchSyncResult.Switched : MatchSyncResult.InitialAcquired;
            }
            return MatchSyncResult.Same;
        }
    }
}
