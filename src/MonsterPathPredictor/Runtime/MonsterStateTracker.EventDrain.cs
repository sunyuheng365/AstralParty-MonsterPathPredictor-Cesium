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
        private static void ParkOtherMatchRecord<T>(List<T> parked, T item)
        {
            if (parked.Count >= MaxQueuedEvents) parked.RemoveAt(0);
            parked.Add(item);
        }

        private static bool AreIntArraysEqual(int[] a, int[] b)
        {
            int al = a != null ? a.Length : 0;
            int bl = b != null ? b.Length : 0;
            if (al != bl) return false;
            for (int i = 0; i < al; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        private bool _lastAcceptedStartSupersedesRoll;

        private void DrainDiceQueue()
        {
            long presenceWatermark = _lastDrainedPresenceSeq;
            List<DiceRollRecord> batch = null;
            lock (_diceQueueLock)
            {
                if (_diceQueue.Count == 0) return;
                // R9-H4: Detach ONLY dice rolls up to presenceWatermark (leaving newer rolls queued
                // for the next drain so a replacement spawn + roll arriving after presence drain NEVER
                // evaluates against an outgoing closed incarnation!).
                while (_diceQueue.Count > 0)
                {
                    var peek = _diceQueue.Peek();
                    if (peek.EventSeq > 0 && peek.EventSeq > presenceWatermark) break;
                    if (batch == null) batch = new List<DiceRollRecord>(_diceQueue.Count);
                    batch.Add(_diceQueue.Dequeue());
                }
            }
            if (batch == null || batch.Count == 0) return;

            for (int i = 0; i < batch.Count; i++)
            {
                var dr = batch[i];
                if (!IsMatchingEventStamp(dr.MatchRoomId, dr.MatchStartTime, dr.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(dr.MatchRoomId, dr.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchDice, dr);
                    continue;
                }
                if (dr.OwnerId <= 0 || dr.DiceSeq <= _lastConsumedDiceSeq) continue;
                if (dr.EventSeq > 0 && _incarnationGate.IsSupersededByClosure(dr.OwnerId, dr.EventSeq)) continue;
                if (_lastFullSnapshotResetSeq > 0 && dr.EventSeq > 0 && dr.EventSeq <= _lastFullSnapshotResetSeq) continue;
                // D4-H6: Record boss wake in unified receipt-sequence domain so drain order cannot invert Sleep vs Dice!
                if (dr.EventSeq > 0) RecordBossUnitPhase(dr.OwnerId, isAwake: true, dr.EventSeq);
                if (dr.EventSeq > 0 && dr.EventSeq < _lastAcceptedActionStartSeq &&
                    (_lastAcceptedStartSupersedesRoll || dr.ActionStartSeq > 0 ||
                     dr.OwnerId != _roundTracker.EffectiveActiveActorId)) continue;
                if (!_pendingDiceByOwner.TryGetValue(dr.OwnerId, out var seqs))
                {
                    seqs = new List<DiceRollRecord>(4);
                    _pendingDiceByOwner[dr.OwnerId] = seqs;
                }
                if (seqs.Count >= 16) seqs.RemoveAt(0);
                // Keep strictly ordered by DiceSeq.
                int pos = seqs.Count;
                while (pos > 0 && seqs[pos - 1].DiceSeq > dr.DiceSeq) pos--;
                seqs.Insert(pos, dr);
            }
        }

        private bool IsEarlierMonsterPriority(long incomingId, long previousId)
        {
            if (incomingId <= 0 || previousId <= 0 || incomingId == previousId) return false;
            bool baseEarlier = false;
            if (_memories.TryGetValue(incomingId, out var curMem) &&
                _memories.TryGetValue(previousId, out var prevMem) &&
                curMem.HasConfirmedActionWeight && prevMem.HasConfirmedActionWeight &&
                curMem.LastActionWeight > 0 && prevMem.LastActionWeight > 0)
            {
                // Infer a base-cohort round rollover from priority ONLY when BOTH weights are positively confirmed
                // (never using unknown-last int.MaxValue to fabricate a provisional round!).
                if (curMem.LastActionWeight != prevMem.LastActionWeight)
                    baseEarlier = curMem.LastActionWeight < prevMem.LastActionWeight;
                else
                    baseEarlier = curMem.SpawnSequence > 0 && prevMem.SpawnSequence > 0 && curMem.SpawnSequence < prevMem.SpawnSequence;
            }
            return _roundTracker.IsEarlierFrozenQueuePriority(incomingId, previousId, baseEarlier);
        }

        private bool IsKnownAliveMonsterId(long unitId)
        {
            if (unitId <= 0 || _presenceLedger.IsMarkedDisappeared(unitId)) return false;
            if (_rosterAliveMonsterIds.Contains(unitId)) return true;
            if (TryIsUnitHero(unitId)) return false;
            if (_expectedFullSnapshotMonsters.TryGetValue(unitId, out var sm))
                return !sm.HasHp || sm.Hp > 0;
            if (_lastExplicitSpawnByUnit.TryGetValue(unitId, out var sp) && !sp.Retired)
                return !sp.HasHp || sp.Hp > 0;
            return false;
        }

        internal Func<long, bool?> _testLiveActionEndReader;

        private void TryReconcileLiveActiveMonsterActionEndBeforeSpawn(long activeId)
        {
            if (activeId <= 0 || _roundTracker.HasActiveActorConfirmedActionEnd) return;
            if (_reconnectReconciler.IsAwaitingReplacement(activeId) ||
                _reconnectReconciler.IsAwaitingPendingSpawnReplacement(activeId))
            {
                return;
            }
            bool? liveAe = null;
            if (_testLiveActionEndReader != null)
            {
                try { liveAe = _testLiveActionEndReader(activeId); } catch { }
            }
            else
            {
                try
                {
                    var pd = Players.Get(activeId);
                    if (pd != null && pd.player != null)
                        liveAe = SafeActionEnd(pd);
                }
                catch { }
            }
            if (!liveAe.HasValue) return;
            bool fromFresh = _hasSeenFreshFullSnapshot || _freshSpawnedMonsterIds.Contains(activeId);
            if (fromFresh || !liveAe.Value || _roundTracker.HasObservedServerActionEndFalseInCurrentRound(activeId))
            {
                _roundTracker.ReconcileServerActionEnd(activeId, liveAe.Value, _roundTracker.EffectiveRoundNumber);
            }
        }

        private bool IsMonsterPhaseClosingForNewSpawn(long spawningUnitId, HashSet<long> batchExcludedIds = null)
        {
            if (!_roundTracker.IsMonsterPhaseFrozen) return false;
            long activeId = _roundTracker.EffectiveActiveActorId;
            if (activeId > 0 && activeId != spawningUnitId &&
                (batchExcludedIds == null || !batchExcludedIds.Contains(activeId)) &&
                IsKnownAliveMonsterId(activeId))
            {
                // Reconcile eligible live Hero.ActionEnd on the active monster BEFORE classifying a same-frame
                // 1018 closing deployment so live false -> true completion is never observed too late!
                TryReconcileLiveActiveMonsterActionEndBeforeSpawn(activeId);
            }
            if (!_roundTracker.HasAnyMonsterActedThisRound && !_roundTracker.HasActiveActorConfirmedActionEnd)
                return false;
            if (activeId > 0 && activeId != spawningUnitId &&
                (batchExcludedIds == null || !batchExcludedIds.Contains(activeId)) &&
                IsKnownAliveMonsterId(activeId) &&
                !_roundTracker.HasActiveActorConfirmedActionEnd)
            {
                return false;
            }
            foreach (long id in _rosterAliveMonsterIds)
            {
                if (id == spawningUnitId || id == activeId) continue;
                if (batchExcludedIds != null && batchExcludedIds.Contains(id)) continue;
                if (!_roundTracker.HasActedThisRound(id) && !_roundTracker.IsDeferredToNextRound(id))
                    return false;
            }
            foreach (var kv in _expectedFullSnapshotMonsters)
            {
                long id = kv.Key;
                if (id == spawningUnitId || id == activeId || _presenceLedger.IsMarkedDisappeared(id) || _rosterAliveMonsterIds.Contains(id)) continue;
                if (batchExcludedIds != null && batchExcludedIds.Contains(id)) continue;
                if (kv.Value.HasHp && kv.Value.Hp <= 0) continue;
                if (!_roundTracker.HasActedThisRound(id) && !_roundTracker.IsDeferredToNextRound(id))
                    return false;
            }
            return true;
        }

        private bool ConsumePendingExplicitActionReset()
        {
            bool had = _pendingExplicitActionReset;
            _pendingExplicitActionReset = false;
            return had;
        }

        private bool IsIncomingOtherMatchStamp(long eventRoomId, long eventStartTime)
        {
            if (eventRoomId == 0 && eventStartTime == 0) return false;
            if (_matchRoomId == 0 && _matchStartTime == 0) return false;
            if (eventRoomId == _matchRoomId && eventStartTime == _matchStartTime) return false;
            if ((_lastExitedMatchRoomId != 0 || _lastExitedMatchStartTime != 0) &&
                eventRoomId == _lastExitedMatchRoomId && eventStartTime == _lastExitedMatchStartTime)
            {
                return false;
            }
            return true;
        }

        private static bool MatchesSpawnPayload(ExplicitSpawnFingerprint prev, QueuedPresenceEvent pe)
        {
            if (prev.PayloadHash != pe.SpawnPayloadHash ||
                prev.HeroId != pe.SpawnHeroId ||
                prev.NodeId != pe.SpawnNodeId ||
                prev.BackId != pe.SpawnBackId ||
                prev.HasHp != pe.HasSpawnHp ||
                (pe.HasSpawnHp && prev.Hp != pe.SpawnHp) ||
                prev.MaxHp != pe.SpawnMaxHp ||
                prev.MonsterIndex != pe.SpawnMonsterIndex ||
                prev.UniqueNum != pe.SpawnUniqueNum ||
                !AreIntArraysEqual(prev.FrontNodeIds, pe.SpawnFrontNodeIds))
            {
                return false;
            }
            if (prev.UniqueNum == 0 && pe.SpawnUniqueNum == 0 &&
                prev.MonsterIndex == 0 && pe.SpawnMonsterIndex == 0 &&
                !MonsterSkillCooldownTracker.AreRetransmittedSkillCdPayloadsCompatible(
                    prev.SkillCdPayloadKind, prev.ActiveSkillCdRemaining,
                    pe.SpawnSkillCdPayloadKind, pe.SpawnActiveSkillCdRemaining))
            {
                return false;
            }
            return true;
        }

        private void ArchiveSpawnFingerprintAsRetired(long unitId, ExplicitSpawnFingerprint fp)
        {
            if (unitId <= 0) return;
            fp.Retired = true;
            if (!fp.HasBoundHeroRef &&
                _memories.TryGetValue(unitId, out var mem) &&
                mem.LastHeroRef != null)
            {
                fp.BoundHeroRef = new WeakReference(mem.LastHeroRef);
                fp.HasBoundHeroRef = true;
            }
            if (!_retiredSpawnFingerprintsByUnit.TryGetValue(unitId, out var history))
            {
                history = new List<ExplicitSpawnFingerprint>(4);
                _retiredSpawnFingerprintsByUnit[unitId] = history;
            }
            for (int i = history.Count - 1; i >= 0; i--)
            {
                if (history[i].PayloadHash == fp.PayloadHash &&
                    history[i].UniqueNum == fp.UniqueNum &&
                    history[i].HeroId == fp.HeroId &&
                    history[i].NodeId == fp.NodeId)
                {
                    history[i] = fp;
                    return;
                }
            }
            const int MaxRetiredSpawnHistoryPerUnit = 512;
            if (history.Count >= MaxRetiredSpawnHistoryPerUnit)
            {
                history.RemoveAt(0);
            }
            history.Add(fp);
        }

        private bool IsKnownHeroRefForUnit(long unitId, object liveHeroRef, MonsterMemory existingMem)
        {
            if (liveHeroRef == null) return false;
            if (_reconnectReconciler.IsRemovedReference(unitId, liveHeroRef)) return true;
            if (existingMem != null && existingMem.LastHeroRef != null && ReferenceEquals(existingMem.LastHeroRef, liveHeroRef))
                return true;
            if (_lastExplicitSpawnByUnit.TryGetValue(unitId, out var activeFp) &&
                activeFp.HasBoundHeroRef && activeFp.BoundHeroRef != null &&
                ReferenceEquals(activeFp.BoundHeroRef.Target, liveHeroRef))
                return true;
            if (_retiredSpawnFingerprintsByUnit.TryGetValue(unitId, out var history))
            {
                for (int i = 0; i < history.Count; i++)
                {
                    if (history[i].HasBoundHeroRef && history[i].BoundHeroRef != null &&
                        ReferenceEquals(history[i].BoundHeroRef.Target, liveHeroRef))
                        return true;
                }
            }
            if (_retiredLethalMonsterByUnit.TryGetValue(unitId, out var lethalRec) &&
                lethalRec.HasBoundHeroRef && lethalRec.BoundHeroRef != null &&
                ReferenceEquals(lethalRec.BoundHeroRef.Target, liveHeroRef))
                return true;
            return false;
        }

        private static object TryReadLiveHeroRef(long unitId)
        {
            try
            {
                var pd = Players.Get(unitId);
                return pd != null && pd.player != null ? pd.player.Hero : null;
            }
            catch { return null; }
        }

        private bool IsDuplicateExplicitSpawn(QueuedPresenceEvent pe)
        {
            if (pe.UnitId <= 0) return false;
            bool hasMem = _memories.TryGetValue(pe.UnitId, out var existingMem);
            object liveHeroRef = null;
            bool liveHeroRead = false;

            bool IsProvenNewHeroRef(object boundHeroRef)
            {
                if (boundHeroRef == null) return false;
                if (!liveHeroRead)
                {
                    liveHeroRef = TryReadLiveHeroRef(pe.UnitId);
                    liveHeroRead = true;
                }
                return liveHeroRef != null && !IsKnownHeroRefForUnit(pe.UnitId, liveHeroRef, existingMem);
            }

            if (_lastExplicitSpawnByUnit.TryGetValue(pe.UnitId, out var prev) && MatchesSpawnPayload(prev, pe))
            {
                object boundHeroRef = (hasMem && existingMem.LastHeroRef != null)
                    ? existingMem.LastHeroRef
                    : (prev.HasBoundHeroRef && prev.BoundHeroRef != null ? prev.BoundHeroRef.Target : null);
                if (IsProvenNewHeroRef(boundHeroRef)) return false;
                if (prev.Retired) return true;
                if (!hasMem) return !prev.ObservedOnBoard;
                return true;
            }

            if (_retiredSpawnFingerprintsByUnit.TryGetValue(pe.UnitId, out var retiredHistory))
            {
                for (int i = retiredHistory.Count - 1; i >= 0; i--)
                {
                    var oldFp = retiredHistory[i];
                    if (!MatchesSpawnPayload(oldFp, pe)) continue;
                    object oldBound = oldFp.HasBoundHeroRef && oldFp.BoundHeroRef != null ? oldFp.BoundHeroRef.Target : null;
                    if (IsProvenNewHeroRef(oldBound)) return false;
                    return true;
                }
            }

            return false;
        }

        private bool IsRetiredSpawnFingerprint(long unitId)
        {
            return unitId > 0 && _lastExplicitSpawnByUnit.TryGetValue(unitId, out var fp) && fp.Retired;
        }



        private long CurrentPublishedEventSeq()
        {
            lock (_eventOrderLock) return _nextEventSeq;
        }

        private long ReserveNextEventSeq()
        {
            lock (_eventOrderLock) return ++_nextEventSeq;
        }

        private long ReserveNextEventSeqAndAdvanceSnapshotEpoch()
        {
            lock (_eventOrderLock)
            {
                _battleRegistry.Reset();
                _pendingCombatSnapshotSeq = 0;
                _attrCoalescingEpoch++;
                return ++_nextEventSeq;
            }
        }

        private void DrainPresenceEventQueue()
        {
            // Always drain all sequenced streams at ONE unified event boundary so presence closures
            // and 1096 global flushes / attr updates never split across lock acquisitions.
            DrainLiveAttrAndRelocationQueues();
        }

        private void CapturePreRetirementFlushedBundle(long unitId, long disCutoff)
        {
            if (unitId <= 0 || disCutoff <= 0) return;
            if (!_closedUnitCutoffsThisDrain.TryGetValue(unitId, out var cutoffs))
            {
                cutoffs = new List<long>(2);
                _closedUnitCutoffsThisDrain[unitId] = cutoffs;
            }
            int cPos = cutoffs.Count;
            while (cPos > 0 && cutoffs[cPos - 1] > disCutoff) cPos--;
            cutoffs.Insert(cPos, disCutoff);

            if (!_skillMoveBundles.TryGetBundle(unitId, out var existingBundle) || existingBundle == null) return;
            int curLayoutGen = AtomicRead(ref _layoutGeneration);
            long earliestFlushSeq = 0;
            bool flushDuringTrans = false;
            int flushTransVer = -1;
            for (int i = 0; i < _drainSkillMovesBuf.Count; i++)
            {
                var sm = _drainSkillMovesBuf[i];
                if (!sm.HasNonEmptyEffectMap) continue;
                if (sm.LayoutGeneration != curLayoutGen) continue;
                if (!IsMatchingEventStamp(sm.MatchRoomId, sm.MatchStartTime, sm.MatchGeneration)) continue;
                if (_lastFullSnapshotResetSeq > 0 && sm.EventSeq <= _lastFullSnapshotResetSeq) continue;
                if (sm.EventSeq > existingBundle.BundleSeq && sm.EventSeq <= disCutoff)
                {
                    if (earliestFlushSeq == 0 || sm.EventSeq < earliestFlushSeq)
                    {
                        earliestFlushSeq = sm.EventSeq;
                        flushDuringTrans = sm.DuringPendingTransition;
                        flushTransVer = sm.MapTransitionVersion;
                    }
                }
            }
            if (earliestFlushSeq > 0 && _skillMoveBundles.TryRemoveBundle(unitId, out var popped))
            {
                _preRetiredFlushedBundlesBuf.Add((popped, earliestFlushSeq, flushDuringTrans, flushTransVer, true));
                return;
            }
            // Even without a superseding 1096, preserve any tile already consumed BEFORE disCutoff
            // so surviving target units do not lose effects that fired before the mover disappeared!
            if (_snapshottedConsumedTilesBuf.Count > 0 && existingBundle.RemainingByLandId.Count > 0)
            {
                for (int si = _snapshottedConsumedTilesBuf.Count - 1; si >= 0; si--)
                {
                    var snap = _snapshottedConsumedTilesBuf[si];
                    if (snap.MoverId == existingBundle.MoverId &&
                        snap.BundleSeq == existingBundle.BundleSeq &&
                        ReferenceEquals(snap.RawMsgRef, existingBundle.RawMsgRef) &&
                        snap.Stamp.OrderSeq <= disCutoff &&
                        _skillMoveBundles.TryConsumeTile(unitId, snap.LandId, out var attrs, out _))
                    {
                        _preRetiredConsumedTilesBuf.Add((existingBundle, snap.LandId, attrs, snap.Stamp));
                        _snapshottedConsumedTilesBuf.RemoveAt(si);
                    }
                }
            }
        }

        private bool TryFindEarliestActionStartCutoff(long eventSeq, out long earliestActionStartSeq)
        {
            earliestActionStartSeq = 0;
            for (int i = 0; i < _acceptedActionStartSeqsThisDrain.Count; i++)
            {
                if (_acceptedActionStartSeqsThisDrain[i] > eventSeq)
                {
                    earliestActionStartSeq = _acceptedActionStartSeqsThisDrain[i];
                    return true;
                }
            }
            return false;
        }

        private void RetireSkillMoveBundlesBeforeActionStart(long actionStartSeq, bool checkDrainSkillMovesForEarlierFlush,
            bool onlyCompletedMoves = false)
        {
            if (actionStartSeq <= 0 || _skillMoveBundles.Count == 0) return;
            List<SkillMoveBundle<List<UpdateHeroAttrS2C>>> toRetire = null;
            foreach (var b in _skillMoveBundles.ActiveBundles)
            {
                if (b != null && b.BundleSeq < actionStartSeq)
                {
                    if (toRetire == null) toRetire = new List<SkillMoveBundle<List<UpdateHeroAttrS2C>>>(4);
                    toRetire.Add(b);
                }
            }
            if (toRetire == null) return;
            int curLayoutGen = AtomicRead(ref _layoutGeneration);
            for (int ri = 0; ri < toRetire.Count; ri++)
            {
                var b = toRetire[ri];
                if (checkDrainSkillMovesForEarlierFlush && _drainSkillMovesBuf.Count > 0)
                {
                    long earliestFlushSeq = 0;
                    bool flushDuringTrans = false;
                    int flushTransVer = -1;
                    for (int i = 0; i < _drainSkillMovesBuf.Count; i++)
                    {
                        var sm = _drainSkillMovesBuf[i];
                        if (!sm.HasNonEmptyEffectMap) continue;
                        if (sm.LayoutGeneration != curLayoutGen) continue;
                        if (!IsMatchingEventStamp(sm.MatchRoomId, sm.MatchStartTime, sm.MatchGeneration)) continue;
                        if (_lastFullSnapshotResetSeq > 0 && sm.EventSeq <= _lastFullSnapshotResetSeq) continue;
                        if (sm.EventSeq > b.BundleSeq && sm.EventSeq < actionStartSeq)
                        {
                            if (earliestFlushSeq == 0 || sm.EventSeq < earliestFlushSeq)
                            {
                                earliestFlushSeq = sm.EventSeq;
                                flushDuringTrans = sm.DuringPendingTransition;
                                flushTransVer = sm.MapTransitionVersion;
                            }
                        }
                    }
                    if (earliestFlushSeq > 0 && _skillMoveBundles.TryRemoveBundle(b.MoverId, out var popped))
                    {
                        _preRetiredFlushedBundlesBuf.Add((popped, earliestFlushSeq, flushDuringTrans, flushTransVer, true));
                        continue;
                    }
                }
                // Move.End alone still waits for the client's visual StopMove. At a
                // boundary the client can no longer finish it in the previous action.
                // Preserve actual tile arrivals and earlier global flushes first.
                long endSeq = FindMoveEndBeforeBoundary(b.MoverId, b.BundleSeq, b.LayoutGeneration,
                    actionStartSeq, b.MoveEndSeq);
                if (onlyCompletedMoves && (endSeq == 0 || !IsSkillMoveBundleValid(b, curLayoutGen))) continue;
                // Move.End may precede the actual tile arrival. Keep the real stamp
                // up to the retirement boundary and use the end only for leftovers.
                if (_snapshottedConsumedTilesBuf.Count > 0 && b.RemainingByLandId.Count > 0)
                {
                    for (int si = _snapshottedConsumedTilesBuf.Count - 1; si >= 0; si--)
                    {
                        var snap = _snapshottedConsumedTilesBuf[si];
                        if (snap.MoverId == b.MoverId &&
                            snap.BundleSeq == b.BundleSeq &&
                            ReferenceEquals(snap.RawMsgRef, b.RawMsgRef) &&
                            snap.Stamp.OrderSeq > 0 &&
                            snap.Stamp.OrderSeq < actionStartSeq &&
                            _skillMoveBundles.TryConsumeTile(b.MoverId, snap.LandId, out var attrs, out _))
                        {
                            _preRetiredConsumedTilesBuf.Add((b, snap.LandId, attrs, snap.Stamp));
                            _snapshottedConsumedTilesBuf.RemoveAt(si);
                        }
                    }
                }
                if (endSeq > 0 && _skillMoveBundles.TryRemoveBundle(b.MoverId, out var completed))
                {
                    // Only the synthetic fallback uses the Move.End receipt as its order.
                    completed.MoveEndSeq = endSeq;
                    _preRetiredFlushedBundlesBuf.Add((completed, endSeq, b.DuringPendingTransition,
                        b.MapTransitionVersion, !onlyCompletedMoves));
                    continue;
                }
                _skillMoveBundles.ClearForMover(b.MoverId);
                RemoveSkillMoveWatchForBundle(b);
            }
        }

        private bool TryFindEarliestClosureCutoffForEvent(long unitId, long eventSeq, out long earliestCutoff)
        {
            earliestCutoff = 0;
            if (!_closedUnitCutoffsThisDrain.TryGetValue(unitId, out var cutoffs) || cutoffs == null) return false;
            for (int i = 0; i < cutoffs.Count; i++)
            {
                if (cutoffs[i] >= eventSeq)
                {
                    earliestCutoff = cutoffs[i];
                    return true;
                }
            }
            return false;
        }

        private bool TryTakeSnapshottedConsumedStamp(
            SkillMoveBundle<List<UpdateHeroAttrS2C>> b,
            int landId,
            long maxOrderSeqExclusive,
            out ConsumedTileStamp stamp)
        {
            stamp = default;
            if (b == null || _snapshottedConsumedTilesBuf.Count == 0) return false;
            for (int i = 0; i < _snapshottedConsumedTilesBuf.Count; i++)
            {
                var snap = _snapshottedConsumedTilesBuf[i];
                if (snap.MoverId == b.MoverId &&
                    snap.BundleSeq == b.BundleSeq &&
                    ReferenceEquals(snap.RawMsgRef, b.RawMsgRef) &&
                    snap.LandId == landId &&
                    snap.Stamp.OrderSeq > 0 &&
                    snap.Stamp.OrderSeq < maxOrderSeqExclusive)
                {
                    stamp = snap.Stamp;
                    _snapshottedConsumedTilesBuf.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        private void ApplyDrainedTurnsAndPresenceMerged(double nowSec)
        {
            if (_drainTurnsBuf.Count == 0 && _drainPresenceBuf.Count == 0) return;
            if (_drainTurnsBuf.Count > 1) _drainTurnsBuf.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            if (_drainPresenceBuf.Count > 1) _drainPresenceBuf.Sort((a, b) => a.Seq.CompareTo(b.Seq));

            bool appliedAnyPresence = false;
            int ti = 0, pi = 0, combatIndex = 0;
            long reconciledReplayActor = 0;
            while (ti < _drainTurnsBuf.Count || pi < _drainPresenceBuf.Count)
            {
                // Merge-walk protocol turn events and presence barriers in strict unified Seq order
                // so a RoundStart/ActionStart preceding FullSnapshotReset or Spawn ALWAYS advances
                // _roundTracker BEFORE freezing that snapshot/spawn's (round, turnSeq) boundary!
                bool takeTurn = ti < _drainTurnsBuf.Count &&
                                (pi >= _drainPresenceBuf.Count || _drainTurnsBuf[ti].Seq <= _drainPresenceBuf[pi].Seq);
                if (takeTurn)
                {
                    var ev = _drainTurnsBuf[ti++];
                    if (!IsMatchingEventStamp(ev.MatchRoomId, ev.MatchStartTime, ev.MatchGeneration))
                    {
                        if (IsIncomingOtherMatchStamp(ev.MatchRoomId, ev.MatchStartTime))
                            ParkOtherMatchRecord(_parkedOtherMatchTurns, ev);
                        continue;
                    }
                    // D5-H3: Reject queued pre-seek / pre-snapshot turn events so a previously buffered
                    // RoundStart/ActionStart can NEVER undo an interactive replay seek or replay-to-live reset!
                    if (_lastExplicitFullSnapshotResetSeq > 0 && ev.Seq > 0 && ev.Seq <= _lastExplicitFullSnapshotResetSeq)
                    {
                        continue;
                    }
                    if (ev.Kind == 2 && ev.Round >= 0)
                    {
                        int prevAcceptedRound = _roundTracker.LastObservedRound;
                        int prevEffectiveRound = _roundTracker.EffectiveRoundNumber;
                        _roundTracker.ObserveExplicitRoundChange(ev.Round);
                        if (ev.Seq > AtomicRead(ref _lastAppliedRoundEventSeq))
                            AtomicWrite(ref _lastAppliedRoundEventSeq, ev.Seq);
                        // R2-M18: Record EffectiveRoundNumber so provisional N+1 and confirmed N+1 resolve identically!
                        _roundTimelineThisDrain.Add((ev.Seq, Math.Max(1, _roundTracker.EffectiveRoundNumber)));
                        // R1-M11 + V13-R1-M17 + M19 + H10/M13: Clear move prompts/steps, advance Azusa turn boundary, and record round-advance seq!
                        if (_roundTracker.LastObservedRound != prevAcceptedRound && ev.Seq > _latestAcceptedTurnOrRoundBoundarySeq)
                        {
                            reconciledReplayActor = 0;
                            _latestAcceptedTurnOrRoundBoundarySeq = ev.Seq;
                            _lastAcceptedRoundAdvanceRound = _roundTracker.LastObservedRound;
                            _lastAcceptedRoundAdvanceSeq = ev.Seq;
                            // Confirming an already provisional round does not retire pending tile effects.
                            if (_roundTracker.EffectiveRoundNumber > prevEffectiveRound && prevEffectiveRound >= 0)
                            {
                                _lastEffectiveRoundAdvanceSeq = ev.Seq;
                                _acceptedActionStartSeqsThisDrain.Add(ev.Seq);
                                RetireSkillMoveBundlesBeforeActionStart(ev.Seq, checkDrainSkillMovesForEarlierFlush: true);
                            }
                            if (ev.Seq > 0) _v13TurnOrRoundBoundarySeqsThisDrain.Add(ev.Seq);
                            ExpirePendingAlanaShieldAttentionAllUnits();
                            lock (_eventOrderLock)
                            {
                                ClearV13MoveStepsBeforeSeqLocked(ev.Seq);
                                OnV13TurnTransitionLocked(0, ev.Seq, ev.MatchRoomId, ev.MatchStartTime, ev.MatchGeneration);
                            }
                        }
                    }
                    else if (ev.Kind == 1 && ev.ActorId > 0)
                    {
                        // A queued 1113 temporarily unbinds the receipt-side actor. Only the ordered
                        // checkpoint can tell whether this 1026 repeats the ongoing action.
                        if (!ev.PreviousMoveEnded && reconciledReplayActor == ev.ActorId &&
                            _roundTracker.EffectiveActiveActorId == ev.ActorId)
                            continue;
                        reconciledReplayActor = 0;
                        _continuousReplayActorId = 0;
                        long prevActor = _roundTracker.ActiveActorId;
                        // An early 5022 can bind to this 1026 unless a later 1040 already
                        // ended that roll. Check before the new start clears the evidence.
                        bool endedRoll = _roundTracker.HasEndedPendingRoll(ev.ActorId);
                        bool earlier = IsEarlierMonsterPriority(ev.ActorId, _roundTracker.EffectiveActiveActorId);
                        var res = _roundTracker.ObserveExplicitActionStart(
                            ev.ActorId,
                            ev.Round,
                            IsKnownAliveMonsterId,
                            TryIsUnitHero,
                            earlier);
                        if (ev.Seq > 0)
                        {
                            // R2-M18: Capture provisional round N+1 established by this action in the ordered round timeline!
                            _roundTimelineThisDrain.Add((ev.Seq, Math.Max(1, _roundTracker.EffectiveRoundNumber)));
                            RecordV12LonelyActionStart(ev.ActorId, ev.Seq);
                        }
                        if (res.ShouldResetMovementState)
                        {
                            _pendingExplicitActionReset = true;
                            _pendingDiceByOwner.Remove(prevActor);
                            if (endedRoll) _pendingDiceByOwner.Remove(ev.ActorId);
                            _currentTurnOwnerStartDiceSeq = 0;
                            // R10-H2 + R1-M11 + V13-R1-M17 + M19: Retire prior-turn deferred 1096 bundles, stale move steps, and Azusa latch at accepted 1026!
                            if (ev.Seq > 0)
                            {
                                _acceptedActionStartSeqsThisDrain.Add(ev.Seq);
                                _v13TurnOrRoundBoundarySeqsThisDrain.Add(ev.Seq);
                                ExpirePendingAlanaShieldAttentionAllUnits();
                                if (ev.Seq > _lastAcceptedActionStartSeq)
                                {
                                    _lastAcceptedActionStartSeq = ev.Seq;
                                    _lastAcceptedStartSupersedesRoll = endedRoll;
                                }
                                if (ev.Seq > _latestAcceptedTurnOrRoundBoundarySeq) _latestAcceptedTurnOrRoundBoundarySeq = ev.Seq;
                                RetireSkillMoveBundlesBeforeActionStart(ev.Seq, checkDrainSkillMovesForEarlierFlush: true);
                                lock (_eventOrderLock)
                                {
                                    ClearV13MoveStepsBeforeSeqLocked(ev.Seq, keepActorId: ev.PreviousMoveEnded ? 0 : ev.ActorId);
                                    OnV13TurnTransitionLocked(ev.ActorId, ev.Seq, ev.MatchRoomId, ev.MatchStartTime, ev.MatchGeneration);
                                }
                            }
                        }
                    }
                    else if (ev.Kind == 3)
                    {
                        _hasSeenFreshFullSnapshot = true;
                        _appliedStateRevision++;
                    }
                    else if (ev.Kind == 4 && ev.ActorId > 0)
                    {
                        // A fresh 5022 after a confirmed player end starts a new turn
                        // even without a handoff. Duplicate rolls were filtered at receipt.
                        bool extraTurn = ev.PreviousMoveEnded || _roundTracker.HasConfirmedPlayerActionEnd(ev.ActorId);
                        _roundTracker.ObserveOrderedRoll(ev.ActorId);
                        if (ev.ActorId != reconciledReplayActor) reconciledReplayActor = 0;
                        bool actorChanged = _azusa1026ActiveTurnActorId > 0 && _azusa1026ActiveTurnActorId != ev.ActorId;
                        if (actorChanged || extraTurn)
                        {
                            if (ev.Seq > 0) _v13TurnOrRoundBoundarySeqsThisDrain.Add(ev.Seq);
                            _acceptedActionStartSeqsThisDrain.Add(ev.Seq);
                            _latestAcceptedTurnOrRoundBoundarySeq = Math.Max(_latestAcceptedTurnOrRoundBoundarySeq, ev.Seq);
                            RetireSkillMoveBundlesBeforeActionStart(ev.Seq, checkDrainSkillMovesForEarlierFlush: true);
                            ExpirePendingAlanaShieldAttentionAllUnits();
                        }
                        lock (_eventOrderLock)
                        {
                            OnV13TurnTransitionLocked(ev.ActorId, ev.Seq, ev.MatchRoomId, ev.MatchStartTime, ev.MatchGeneration);
                        }
                    }
                    else if (ev.Kind == 5)
                    {
                        int curLayoutGen = AtomicRead(ref _layoutGeneration);
                        int curTransVer = AtomicRead(ref _mapIndexTransitionVersion);
                        if (ev.LayoutGeneration == curLayoutGen && ev.MapTransitionVersion == curTransVer)
                        {
                            _roundTracker.FreezeMonsterPhase();
                        }
                    }
                    else if (ev.Kind == 6 && ev.Seq > _lastFullSnapshotResetSeq)
                    {
                        // An end can be the first observed event on a mid-turn attach.
                        long active = OrderedActorForPlayerEnds();
                        if (active != 0 && active != ev.ActorId) continue;
                        if (ev.ActorId == reconciledReplayActor) reconciledReplayActor = 0;
                        if (ev.ActorId == _continuousReplayActorId) _continuousReplayActorId = 0;
                        _roundTracker.ConfirmPlayerActionEnd(ev.ActorId);
                        _appliedStateRevision++;
                    }
                    continue;
                }

                var pe = _drainPresenceBuf[pi++];
                if (!IsMatchingEventStamp(pe.MatchRoomId, pe.MatchStartTime, pe.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(pe.MatchRoomId, pe.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchPresence, pe);
                    continue;
                }
                // D6-H3: Enforce the explicit full-snapshot / interactive replay-seek cutoff on queued
                // presence & FullSnapshotReset records too so a buffered pre-seek 1113 (e.g. round 8)
                // can NEVER undo a completed JumpToTurnAsync seek (e.g. round 3), while preserving
                // post-seek snapshots whose pe.Seq > _lastExplicitFullSnapshotResetSeq!
                if (_lastExplicitFullSnapshotResetSeq > 0 && pe.Seq > 0 && pe.Seq <= _lastExplicitFullSnapshotResetSeq)
                {
                    continue;
                }
                appliedAnyPresence = true;
                if (pe.Kind == PresenceEventKind.FullSnapshotReset)
                {
                    // A snapshot supersedes earlier effects. Its rewind classification alone
                    // determines whether battle IDs from this occurrence can be reused.
                    lock (_eventOrderLock)
                    {
                        while (combatIndex < _drainCombatsForMarksBuf.Count &&
                            _drainCombatsForMarksBuf[combatIndex].EventSeq < pe.Seq)
                        {
                            var receipt = _drainCombatsForMarksBuf[combatIndex++];
                            if (receipt.RegisterAfterSnapshot && receipt.EventSeq > _lastFullSnapshotResetSeq)
                                _battleRegistry.TryRegisterFirstReceipt(receipt.MatchRoomId, receipt.MatchStartTime,
                                    receipt.MatchGeneration, receipt.BattleId);
                        }
                    }
                    // A 1096 flush or arrival before this snapshot contributes to
                    // omitted-key cooldowns. Other pre-snapshot fields are superseded.
                    if (_skillMoveBundles.Count > 0 || _drainSkillMovesBuf.Count > 0 || _snapshottedConsumedTilesBuf.Count > 0 ||
                        _preRetiredFlushedBundlesBuf.Count > 0 || _preRetiredConsumedTilesBuf.Count > 0)
                    {
                        _deferredBatchBuf.BeforeSnapshotSeq = pe.Seq;
                        ExpandDrainedSkillMoves(AtomicRead(ref _layoutGeneration), _rosterSnapshotGeneration, nowSec);
                        _drainAttrsBuf.AddRange(_deferredBatchBuf.Attrs);
                        _deferredBatchBuf.Clear();
                    }
                    ApplyCooldownTimelineThrough(pe.Seq);
                    int prevRoundBeforeSnap = _roundTracker.LastObservedRound;
                    bool isBackwardRoundSnap = pe.SnapshotRound > 0 && prevRoundBeforeSnap > 0 && pe.SnapshotRound < prevRoundBeforeSnap;
                    bool clearContinuousV13 = isBackwardRoundSnap;
                    _reconnectReconciler.OnFullSnapshotRpcApplied(pe.SnapshotUnitIds);
                    ResetOccurrenceScopedStateOnFullSnapshotCore(
                        pe.Seq,
                        pe.SnapshotRound,
                        pe.SnapshotBossOrderSeq,
                        pe.SnapshotMapIndex,
                        isInferredReconnect: false,
                        isReplaySnapshotSeek: pe.IsReplaySnapshotSeek,
                        isInteractiveReplayJump: false,
                        hasSnapshotPveBossActive: pe.HasSnapshotPveBossActive,
                        snapshotPveBossActive: pe.SnapshotPveBossActive,
                        snapshotMonsters: pe.SnapshotMonsters,
                        snapshotActorId: pe.SnapshotActorId,
                        snapshotPlayers: pe.SnapshotPlayers,
                        snapshotTransitionVersion: pe.SnapshotTransitionVersion);
                    reconciledReplayActor = pe.IsReplaySnapshotSeek ? _roundTracker.EffectiveActiveActorId : 0;
                    ApplySnapshotV12State(
                        pe.Seq,
                        pe.SnapshotRound,
                        pe.SnapshotDifficulty,
                        isInferredReconnect: false,
                        pe.SnapshotMonsters,
                        pe.SnapshotRoadblocks,
                        out HashSet<long> changedIncarnationUnitIds,
                        pe.SnapshotMapIndex);
                    ApplySnapshotV13State(
                        pe.Seq,
                        pe.SnapshotMapId,
                        pe.SnapshotMapIndex,
                        clearContinuousV13,
                        pe.SnapshotLandTypeOverrides,
                        pe.SnapshotHandCards,
                        pe.SnapshotModityNums,
                        pe.SnapshotMonsters,
                        AtomicRead(ref _layoutGeneration),
                        changedIncarnationUnitIds);
                    _roundTimelineThisDrain.Add((pe.Seq, Math.Max(1, _roundTracker.EffectiveRoundNumber)));
                    if (pe.Seq > _latestAcceptedTurnOrRoundBoundarySeq)
                        _latestAcceptedTurnOrRoundBoundarySeq = pe.Seq;
                }
                else if (pe.Kind == PresenceEventKind.Disappear && pe.UnitId > 0)
                {
                    if ((pe.CompactionSupersededSpawns != null && pe.CompactionSupersededSpawns.Count > 0) ||
                        (pe.CompactionEarlierDisappears != null && pe.CompactionEarlierDisappears.Count > 0))
                    {
                        ReplayCompactedPresenceHistory(pe.UnitId, pe.CompactionEarlierDisappears, pe.CompactionSupersededSpawns, nowSec);
                    }
                    TryApplyGuardedDisappear(
                        pe.UnitId,
                        pe.Seq,
                        pe.ClosureSeq,
                        pe.FromDeferredEffect,
                        pe.HasObservedHeroRefAtReceipt,
                        pe.ObservedHeroRefAtReceipt,
                        nowSec, pe.LinglingCaster, pe.HideSubIndex);
                }
                else if (pe.Kind == PresenceEventKind.Spawn && pe.UnitId > 0)
                {
                    bool hasFoldedHistory = (pe.CompactionSupersededSpawns != null && pe.CompactionSupersededSpawns.Count > 0) ||
                                            (pe.CompactionEarlierDisappears != null && pe.CompactionEarlierDisappears.Count > 0);
                    if (hasFoldedHistory)
                    {
                        ReplayCompactedPresenceHistory(pe.UnitId, pe.CompactionEarlierDisappears, pe.CompactionSupersededSpawns, nowSec);
                        pe.ClosesPriorIncarnation = false;
                        pe.ClosureSeq = 0;
                        pe.CompactionEarlierDisappears = null;
                        pe.CompactionSupersededSpawns = null;
                    }
                    ApplyPresenceSpawnCore(pe, nowSec, foldedAlreadyReplayed: hasFoldedHistory);
                }
            }
            _drainTurnsBuf.Clear();
            _drainPresenceBuf.Clear();
            if (appliedAnyPresence) _appliedStateRevision++;
        }

        private void TryApplyGuardedDisappear(
            long unitId,
            long seq,
            long closureSeq,
            bool fromDeferredEffect,
            bool hasObservedHeroRefAtReceipt,
            WeakReference observedHeroRefAtReceipt,
            double nowSec, long linglingCaster, int hideSubIndex)
        {
            if (unitId <= 0) return;
            // Guard against a stale deferred 1096 Disappear arriving after the target unit already respawned!
            if (fromDeferredEffect && IsSkillMoveSuperseded(unitId, seq))
            {
                return;
            }
            // D4-H2 / D5-H2: Enforce the exact same explicit-snapshot & inferred-reconnect Hero-identity boundary
            // on BOTH direct AND compaction-folded disappearances!
            if (_lastExplicitFullSnapshotResetSeq > 0 && seq <= _lastExplicitFullSnapshotResetSeq)
            {
                return;
            }
            if (_lastFullSnapshotResetWasInferred && _lastFullSnapshotResetSeq > 0 && seq <= _lastFullSnapshotResetSeq)
            {
                if (!IsDemonstrablyForInferredReplacement(unitId, hasObservedHeroRefAtReceipt, observedHeroRefAtReceipt))
                {
                    return;
                }
            }
            long disCutoff = closureSeq > 0 ? closureSeq : seq;
            if (linglingCaster > 0)
            {
                // Keep cooldowns, buffs, HP, action state, identity and the reconnect baseline.
                // A delayed bundle must never mask a real combine or a later incarnation.
                if (_incarnationGate.IsSupersededByClosure(unitId, seq) ||
                    (_linglingByUnit.TryGetValue(unitId, out var old) &&
                     (!old.AfterHide(seq, disCutoff, hideSubIndex) ||
                      (old.Caster == linglingCaster && old.BeforeRelease(seq, disCutoff, hideSubIndex))))) return;
                _ambiguousDuplicateSpawnByUnit.Remove(unitId);
                _linglingByUnit[unitId] = new Absorption
                {
                    HideSeq = seq, HideOrder = disCutoff, HideSubIndex = hideSubIndex, Caster = linglingCaster
                };
                _presenceLedger.MarkDisappeared(unitId);
                _rosterAliveMonsterIds.Remove(unitId);
                _pendingLogicalRelocByUnit.Remove(unitId);
                _pendingPlaceByMonster.Remove(unitId);
                _pendingPursuitByMonster.Remove(unitId);
                _latestLogicalLandByUnit.Remove(unitId);
                return;
            }
            ApplyPresenceDisappearCore(unitId, disCutoff, nowSec);
        }

        private bool IsAbsorbed(long id) =>
            _linglingByUnit.TryGetValue(id, out var state) && state.ReleaseSeq == 0;

        private bool AcceptPlacement(UnitRelocationEvent rel)
        {
            long id = rel.UnitId;
            bool absorbed = _linglingByUnit.TryGetValue(id, out var state) && state.ReleaseSeq == 0;
            if (state.BeforeRelease(rel.Seq, rel.EffectiveOrderSeq, rel.SubIndex)) return false;
            if (absorbed && (!state.AfterHide(rel.Seq, rel.EffectiveOrderSeq, rel.SubIndex) ||
                rel.LinglingCaster != state.Caster || !_presenceLedger.IsMarkedDisappeared(id))) return false;
            if (rel.LinglingCaster <= 0) return true;

            // Remember an already delivered release so an older deferred hide
            // cannot subsequently swallow this unit again.
            state.Caster = rel.LinglingCaster;
            state.ReleaseOrder = rel.EffectiveOrderSeq;
            state.ReleaseSeq = rel.Seq;
            state.ReleaseSubIndex = rel.SubIndex;
            _linglingByUnit[id] = state;
            if (!absorbed) return true;
            _presenceLedger.MarkPresent(id);
            _quarantinedMonsterIds.Remove(id);
            _quarantinedMonsterMetaByUnit.Remove(id);
            _quarantinedHeroIds.Remove(id);
            _freshSpawnVisibilityExemptIds.Add(id);
            if (_memories.ContainsKey(id)) _rosterAliveMonsterIds.Add(id);
            return true;
        }

        private void ReplayCompactedPresenceHistory(
            long unitId,
            List<FoldedDisappearRecord> earlierDisappears,
            List<QueuedPresenceEvent> foldedSpawns,
            double nowSec)
        {
            int dCount = earlierDisappears != null ? earlierDisappears.Count : 0;
            int fCount = foldedSpawns != null ? foldedSpawns.Count : 0;
            int di = 0, fi = 0;
            while (di < dCount || fi < fCount)
            {
                long nextD = di < dCount
                    ? (earlierDisappears[di].ClosureSeq > 0 ? earlierDisappears[di].ClosureSeq : earlierDisappears[di].Seq)
                    : long.MaxValue;
                long nextF = fi < fCount ? foldedSpawns[fi].Seq : long.MaxValue;
                if (nextD <= nextF)
                {
                    var dRec = earlierDisappears[di++];
                    TryApplyGuardedDisappear(
                        unitId,
                        dRec.Seq > 0 ? dRec.Seq : nextD,
                        dRec.ClosureSeq,
                        dRec.FromDeferredEffect,
                        dRec.HasObservedHeroRefAtReceipt,
                        dRec.ObservedHeroRefAtReceipt,
                        nowSec, dRec.LinglingCaster, dRec.HideSubIndex);
                }
                else
                {
                    var fsp = foldedSpawns[fi++];
                    if (fsp.Kind == PresenceEventKind.Spawn && fsp.UnitId == unitId)
                    {
                        ApplyPresenceSpawnCore(fsp, nowSec, foldedAlreadyReplayed: true);
                    }
                }
            }
        }

        private ExplicitSpawnFingerprint CreateFingerprintFromSpawnEvent(QueuedPresenceEvent pe, double nowSec)
        {
            int spawnBoundaryRound = pe.SnapshotRound >= 0
                ? Math.Max(pe.SnapshotRound, _roundTracker.LastObservedRound)
                : _roundTracker.LastObservedRound;
            long spawnBoundaryOrder = pe.SnapshotBossOrderSeq > 0
                ? pe.SnapshotBossOrderSeq
                : Interlocked.Increment(ref _bossOrderSeq);
            return new ExplicitSpawnFingerprint
            {
                Seq = pe.Seq,
                HeroId = pe.SpawnHeroId,
                MonsterType = pe.SpawnMonsterType,
                NodeId = pe.SpawnNodeId,
                BackId = pe.SpawnBackId,
                Hp = pe.SpawnHp,
                HasHp = pe.HasSpawnHp,
                MaxHp = pe.SpawnMaxHp,
                MonsterIndex = pe.SpawnMonsterIndex,
                UniqueNum = pe.SpawnUniqueNum,
                FrontNodeIds = pe.SpawnFrontNodeIds ?? Array.Empty<int>(),
                PayloadHash = pe.SpawnPayloadHash,
                ActiveSkillCdRemaining = pe.SpawnActiveSkillCdRemaining,
                SkillCdPayloadKind = pe.SpawnSkillCdPayloadKind,
                BoundaryRound = spawnBoundaryRound,
                BoundaryTurnSeq = _roundTracker.TurnSequence,
                BoundaryBossOrderSeq = spawnBoundaryOrder,
                TimestampSec = pe.TimestampSec > 0.0 ? pe.TimestampSec : nowSec,
                ObservedOnBoard = false
            };
        }

        private void ApplyPresenceDisappearCore(long unitId, long disCutoff, double nowSec)
        {
            CapturePreRetirementFlushedBundle(unitId, disCutoff);
            _incarnationGate.RecordIncarnationClosed(unitId, disCutoff);
            _presenceLedger.MarkDisappeared(unitId);
            _ambiguousDuplicateSpawnByUnit.Remove(unitId);
            _retiredLethalMonsterByUnit.Remove(unitId);
            _retiredZeroHpWardenIds.Remove(unitId);
            if (_memories.ContainsKey(unitId) || _rosterAliveMonsterIds.Contains(unitId))
            {
                RetireMonster(unitId, nowSec, preserveReconnectBaselineForSpawn: false, retirementCutoffSeq: disCutoff);
            }
            else
            {
                ClearUnitIncarnationState(unitId, preserveRetiredSpawnFingerprint: true, retirementCutoffSeq: disCutoff);
                _roundTracker.RemoveDeadMonster(unitId);
            }
        }

        private void ApplyPresenceSpawnCore(QueuedPresenceEvent pe, double nowSec, bool foldedAlreadyReplayed)
        {
            bool isDuplicateSpawn = IsDuplicateExplicitSpawn(pe);
            if (isDuplicateSpawn)
            {
                if (IsAbsorbed(pe.UnitId)) return;
                if (!foldedAlreadyReplayed && pe.ClosesPriorIncarnation)
                {
                    long disCutoff = pe.ClosureSeq > 0 ? pe.ClosureSeq : Math.Max(0, pe.Seq - 1);
                    ApplyPresenceDisappearCore(pe.UnitId, disCutoff, nowSec);
                    return;
                }
                        // Strictly idempotent duplicate delivery: preserve current incarnation AND preserve ALL
                        // subsequent lifecycle mutations (lethal retirement, Warden retirement, visibility)!
                        if (!IsRetiredSpawnFingerprint(pe.UnitId) &&
                            !_retiredLethalMonsterByUnit.ContainsKey(pe.UnitId) &&
                            !_retiredZeroHpWardenIds.Contains(pe.UnitId) &&
                            !_retiredMonsterSec.ContainsKey(pe.UnitId) &&
                            !_presenceLedger.IsMarkedDisappeared(pe.UnitId))
                        {
                            _presenceLedger.MarkPresent(pe.UnitId);
                            _freshSpawnedMonsterIds.Add(pe.UnitId);
                            bool alreadyObservedVis = _observedVisibleMonsters.ContainsKey(pe.UnitId) ||
                                                      (_memories.TryGetValue(pe.UnitId, out var dupVisMem) && dupVisMem.HasBeenObservedVisible);
                            if (!alreadyObservedVis)
                            {
                                _freshSpawnVisibilityExemptIds.Add(pe.UnitId);
                            }
                        }
                        else if (IsRetiredSpawnFingerprint(pe.UnitId) ||
                                 _retiredMonsterSec.ContainsKey(pe.UnitId) ||
                                 _presenceLedger.IsMarkedDisappeared(pe.UnitId) ||
                                 _retiredLethalMonsterByUnit.ContainsKey(pe.UnitId) ||
                                 _retiredZeroHpWardenIds.Contains(pe.UnitId))
                        {
                            // D4-M2 / D6-H2: Identical-payload 1018 arriving after retirement (whether unbound
                            // OR previously bound to an outgoing Hero!) may be a genuine replacement whose new
                            // Hero hasn't projected yet — retain its spawn cutoff until a distinct live Hero
                            // resolves it, while continuing to reject the archived/retired old Hero!
                            if (!_ambiguousDuplicateSpawnByUnit.TryGetValue(pe.UnitId, out var prevAmbig) || pe.Seq > prevAmbig.Seq)
                            {
                                _ambiguousDuplicateSpawnByUnit[pe.UnitId] = pe;
                            }
                        }
                        return;
            }

            // R2-H4: Classify a retransmitted 1018 spawn against the snapshot incarnation BEFORE retiring
            // or calling ClearUnitIncarnationState (which deletes _snapshotMonsterIdentityByUnit and cooldowns)!
            if (!pe.ClosesPriorIncarnation &&
                (!_presenceLedger.IsMarkedDisappeared(pe.UnitId) || IsAbsorbed(pe.UnitId)) &&
                !_retiredMonsterSec.ContainsKey(pe.UnitId) &&
                !_retiredLethalMonsterByUnit.ContainsKey(pe.UnitId) &&
                !_retiredZeroHpWardenIds.Contains(pe.UnitId) &&
                IsRetransmittedSnapshotMonsterIdentity(
                    pe.UnitId,
                    pe.SpawnHeroId,
                    pe.SpawnMonsterIndex,
                    pe.SpawnUniqueNum,
                    pe.SpawnNodeId,
                    pe.SpawnHp,
                    pe.HasSpawnHp,
                    pe.SpawnActiveSkillCdRemaining,
                    pe.SpawnActiveSkillCdKnown,
                    pe.SpawnSkillCdPayloadKind))
            {
                if (IsAbsorbed(pe.UnitId)) return;
                _presenceLedger.MarkPresent(pe.UnitId);
                if (!pe.HasSpawnHp || pe.SpawnHp > 0)
                    _rosterAliveMonsterIds.Add(pe.UnitId);
                // A retransmission must not authorize its paired spawn relocation.
                return;
            }

            // D3-H3 + R4-M5 + R4-M6: Include snapshot-only identities (_snapshotMonsterIdentityByUnit /
            // _lastMonsterIncarnationByUnit) and retirement markers so a same-ID replacement after a room snapshot
            // ALWAYS opens a new incarnation and clears stale live ATK / cooldown / V13 state!
            bool hasExistingIncarnation = pe.ClosesPriorIncarnation ||
                                          IsAbsorbed(pe.UnitId) ||
                                          _memories.ContainsKey(pe.UnitId) ||
                                          _rosterAliveMonsterIds.Contains(pe.UnitId) ||
                                          _lastExplicitSpawnByUnit.ContainsKey(pe.UnitId) ||
                                          _snapshotMonsterIdentityByUnit.ContainsKey(pe.UnitId) ||
                                          _lastMonsterIncarnationByUnit.ContainsKey(pe.UnitId) ||
                                          _retiredLethalMonsterByUnit.ContainsKey(pe.UnitId) ||
                                          _retiredMonsterSec.ContainsKey(pe.UnitId) ||
                                          _retiredZeroHpWardenIds.Contains(pe.UnitId);
            long priorCloseSeq = pe.ClosureSeq > 0 ? pe.ClosureSeq : Math.Max(0, pe.Seq - 1);
            if (_lastExplicitSpawnByUnit.TryGetValue(pe.UnitId, out var outgoingFp))
            {
                ArchiveSpawnFingerprintAsRetired(pe.UnitId, outgoingFp);
            }
            // A mover can receive a pending 1096 before its first 1018. Preserve
            // only earlier arrivals and flushes, as for a replacement spawn.
            CapturePreRetirementFlushedBundle(pe.UnitId, priorCloseSeq);
            _reconnectReconciler.OnExplicitSpawn(pe.UnitId);
            if (hasExistingIncarnation)
            {
                _incarnationGate.RecordIncarnationClosed(pe.UnitId, priorCloseSeq);
                if (_memories.ContainsKey(pe.UnitId) || _rosterAliveMonsterIds.Contains(pe.UnitId))
                {
                    RetireMonster(pe.UnitId, nowSec, preserveReconnectBaselineForSpawn: true, retirementCutoffSeq: priorCloseSeq);
                }
                else
                {
                    ClearUnitIncarnationState(pe.UnitId, preserveRetiredSpawnFingerprint: false, retirementCutoffSeq: priorCloseSeq);
                    _roundTracker.RemoveDeadMonster(pe.UnitId);
                }
            }
            else
            {
                RestoreFirstSpawnBuffs(pe.UnitId);
                _skillMoveBundles.ClearForMover(pe.UnitId);
                RemoveSkillMoveWatchesForMover(pe.UnitId, priorCloseSeq);
            }

            _incarnationGate.RecordIncarnationOpened(pe.UnitId, pe.Seq, hasExistingIncarnation, priorCloseSeq);
            _presenceLedger.MarkPresent(pe.UnitId);
            _freshSpawnedMonsterIds.Add(pe.UnitId);
            _freshSpawnVisibilityExemptIds.Add(pe.UnitId);
            _retiredMonsterSec.Remove(pe.UnitId);
            _retiredZeroHpWardenIds.Remove(pe.UnitId);
            _firstSightingWardenReviveUntilSec.Remove(pe.UnitId);
            _ambiguousDuplicateSpawnByUnit.Remove(pe.UnitId);
            _quarantinedMonsterIds.Remove(pe.UnitId);
            _quarantinedMonsterMetaByUnit.Remove(pe.UnitId);
            _retiredLethalMonsterByUnit.Remove(pe.UnitId);
            if (pe.SpawnHeroId == 1004)
            {
                // D3-H8 / D4-H6: Pirate King 1004 spawns dormant unless PveBossActive is already true at this seq.
                bool awakeAtSpawn = _hasPveBossGlobalPhase && _pveBossGlobalAwake;
                foreach (var phase in _drainBossPhaseBuf)
                {
                    if (phase.IsMapWideWake && phase.Seq > _pveBossGlobalPhaseSeq && phase.Seq < pe.Seq &&
                        phase.Seq > _lastFullSnapshotResetSeq &&
                        IsMatchingEventStamp(phase.MatchRoomId, phase.MatchStartTime, phase.MatchGeneration))
                        awakeAtSpawn = true;
                }
                RecordBossUnitPhase(pe.UnitId, awakeAtSpawn, pe.Seq);
            }
            RecordV12MonsterSpawnReady(
                pe.UnitId,
                pe.SpawnHeroId,
                pe.Seq,
                pe.SpawnLonelyPassiveBuffUid,
                pe.SpawnHasLonelyHasteBuff,
                pe.SpawnMonsterIndex,
                pe.SpawnUniqueNum,
                pe.SpawnNodeId,
                pe.SpawnHp,
                pe.HasSpawnHp,
                pe.SpawnActiveSkillCdRemaining,
                pe.SpawnActiveSkillCdKnown,
                pe.SpawnSkillCdPayloadKind,
                pe.SpawnHasObservedAddMove,
                pe.SpawnObservedAddMove);
            _lastExplicitSpawnByUnit[pe.UnitId] = CreateFingerprintFromSpawnEvent(pe, nowSec);
            RegisterSpawnWithRoster(pe);
        }

        private void RegisterSpawnWithRoster(QueuedPresenceEvent pe)
        {
            if (!pe.HasSpawnHp || pe.SpawnHp > 0)
            {
                _rosterAliveMonsterIds.Add(pe.UnitId);
                if (_memories.TryGetValue(pe.UnitId, out var spawnedMem))
                {
                    spawnedMem.AbsentFromAuthoritativeSnapshot = false;
                }
                if (_roundTracker.IsMonsterPhaseFrozen)
                {
                    _roundTracker.RecordMonsterPhaseSpawn(pe.UnitId, IsMonsterPhaseClosingForNewSpawn(pe.UnitId));
                }
                else
                {
                    _roundTracker.RecordPreFreezeSpawn(pe.UnitId);
                }
            }
            if (pe.HasSpawnHp && (pe.SpawnHp > 0 || pe.SpawnMaxHp > 0))
            {
                _observedHpBaselineByUnit[pe.UnitId] = (pe.SpawnHp, pe.SpawnMaxHp, pe.Seq);
            }
        }

        private void DrainLiveAttrAndRelocationQueues()
        {
            double nowSec = MonotonicSeconds();
            _drainTurnsBuf.Clear();
            _drainPresenceBuf.Clear();
            _drainWalksBuf.Clear();
            _drainRelocsBuf.Clear();
            _drainSkillMovesBuf.Clear();
            _drainAttrsBuf.Clear();
            _drainBuffOverflowsBuf.Clear();
            _drainBossPhaseBuf.Clear();
            _drainCombatsForMarksBuf.Clear();
            _deferredBatchBuf.Clear();
            _preRetiredFlushedBundlesBuf.Clear();
            _preRetiredConsumedTilesBuf.Clear();
            _snapshottedConsumedTilesBuf.Clear();
            _closedUnitCutoffsThisDrain.Clear();
            _acceptedActionStartSeqsThisDrain.Clear();
            _v13TurnOrRoundBoundarySeqsThisDrain.Clear();
            // Seed once per drain, including provisional rounds. Deferred 1096 Disappear
            // events re-enter the presence pass and must retain earlier round boundaries.
            _roundTimelineThisDrain.Clear();
            _roundTimelineThisDrain.Add((0L, Math.Max(1, _roundTracker.EffectiveRoundNumber)));

            // Detach turns, presence, dependent streams, V12 skills/roadblocks/prompts, combats, AND
            // already-consumed tile stamps ATOMICALLY under ONE _eventOrderLock acquisition up to seqWatermark (R1-H5)!
            long seqWatermark;
            lock (_eventOrderLock)
            {
                PruneMapTransitionHistoryLocked();
                ProbeConsumedSkillMoveTilesLocked();
                seqWatermark = _nextEventSeq;
                if (seqWatermark > _lastDrainedPresenceSeq) _lastDrainedPresenceSeq = seqWatermark;
                SnapshotConsumedSkillMoveTilesLocked(seqWatermark);
                while (_protocolTurnQueue.Count > 0) _drainTurnsBuf.Add(_protocolTurnQueue.Dequeue());
                while (_v13DiceTurnQueue.Count > 0) _drainTurnsBuf.Add(_v13DiceTurnQueue.Dequeue());
                if (_presenceEventQueue.Count > 0)
                {
                    for (int i = 0; i < _presenceEventQueue.Count; i++) _drainPresenceBuf.Add(_presenceEventQueue[i]);
                    _presenceEventQueue.Clear();
                    _presenceCompactionThreshold = MaxQueuedEvents;
                }
                while (_moveWalkQueue.Count > 0) _drainWalksBuf.Add(_moveWalkQueue.Dequeue());
                while (_relocationQueue.Count > 0) _drainRelocsBuf.Add(_relocationQueue.Dequeue());
                while (_skillMoveQueue.Count > 0) _drainSkillMovesBuf.Add(_skillMoveQueue.Dequeue());
                if (_overflowAttrBuckets.Count > 0)
                {
                    DrainOverflowAttrBucketsLocked();
                }
                while (_liveAttrQueue.Count > 0) _drainAttrsBuf.Add(_liveAttrQueue.Dequeue());
                while (_bossPhaseQueue.Count > 0) _drainBossPhaseBuf.Add(_bossPhaseQueue.Dequeue());
                while (_combatQueue.Count > 0) _drainCombatsForMarksBuf.Add(_combatQueue.Dequeue());
                DetachV12StreamsLocked();
            }

            if (_drainCombatsForMarksBuf.Count > 1)
                _drainCombatsForMarksBuf.Sort((a, b) => a.EventSeq.CompareTo(b.EventSeq));
            PrepareCooldownTimeline();
            // Apply ALL turn & presence barriers through seqWatermark in strict unified Seq order FIRST!
            ApplyDrainedTurnsAndPresenceMerged(nowSec);
            PublishCompletedMonsterIdentities();
            // Apply V12 streams bound to the SAME seqWatermark immediately after turns/presence (R1-H5, R1-H6, R2-M6, R2-M7, R2-M11, R2-M16)!
            lock (_eventOrderLock)
            {
                if (_pendingCombatSnapshotSeq <= seqWatermark) _pendingCombatSnapshotSeq = 0;
                int kept = 0;
                for (int i = 0; i < _drainCombatsForMarksBuf.Count; i++)
                {
                    var combat = _drainCombatsForMarksBuf[i];
                    if (combat.RegisterAfterSnapshot &&
                        (combat.EventSeq <= _lastFullSnapshotResetSeq || !_battleRegistry.TryRegisterFirstReceipt(
                            combat.MatchRoomId, combat.MatchStartTime, combat.MatchGeneration, combat.BattleId))) continue;
                    if (i != kept) _drainCombatsForMarksBuf[kept] = combat;
                    kept++;
                }
                if (kept < _drainCombatsForMarksBuf.Count)
                    _drainCombatsForMarksBuf.RemoveRange(kept, _drainCombatsForMarksBuf.Count - kept);
            }

            ApplyDetachedV12StreamsAfterTurnsAndPresence(AtomicRead(ref _layoutGeneration));
            if (_drainBossPhaseBuf.Count > 0)
            {
                ApplyDrainedBossPhaseEvents();
            }

            if (_drainWalksBuf.Count == 0 && _drainRelocsBuf.Count == 0 &&
                _drainSkillMovesBuf.Count == 0 && _drainAttrsBuf.Count == 0 &&
                _drainBuffOverflowsBuf.Count == 0 &&
                _drainCombatsForMarksBuf.Count == 0 &&
                _preRetiredFlushedBundlesBuf.Count == 0 && _preRetiredConsumedTilesBuf.Count == 0 &&
                _snapshottedConsumedTilesBuf.Count == 0)
            {
                FinishCooldownTimeline();
                _closedUnitCutoffsThisDrain.Clear();
                _acceptedActionStartSeqsThisDrain.Clear();
                return;
            }

            int curLayoutGen = AtomicRead(ref _layoutGeneration);
            int curSnapshotGen = _rosterSnapshotGeneration;
            ExpandDrainedSkillMoves(curLayoutGen, curSnapshotGen, nowSec);
            if (_deferredBatchBuf.HasAny)
            {
                ApplyDeferredDrainBatch(_deferredBatchBuf, curLayoutGen, _rosterSnapshotGeneration, nowSec, mergeAttrsIntoDrainBuf: true);
            }

            FinishCooldownTimeline();
            ApplyDrainedAttrEvents();
            _closedUnitCutoffsThisDrain.Clear();
            _acceptedActionStartSeqsThisDrain.Clear();
            _v13TurnOrRoundBoundarySeqsThisDrain.Clear();
            _roundTimelineThisDrain.Clear();
            _roundTimelineThisDrain.Add((0L, Math.Max(1, _roundTracker.EffectiveRoundNumber)));
        }

        private void ExpandDrainedSkillMoves(int curLayoutGen, int curSnapshotGen, double nowSec)
        {
            var flushedBundles = ApplyDrainedWalkRelocationAndSkillMoveEvents(curLayoutGen, curSnapshotGen, nowSec);
            if (_deferredBatchBuf.BeforeSnapshotSeq > 0)
                RetireSkillMoveBundlesBeforeActionStart(_deferredBatchBuf.BeforeSnapshotSeq,
                    checkDrainSkillMovesForEarlierFlush: false, onlyCompletedMoves: true);

            // Expand pre-retirement consumed tiles, pre-retirement flushed bundles, superseding-1096 flushed
            // bundles, AND snapshotted consumed tiles (strictly <= seqWatermark!) into _deferredBatchBuf!
            if (_preRetiredConsumedTilesBuf.Count > 0)
            {
                _preRetiredConsumedTilesBuf.Sort((a, b) => a.Stamp.OrderSeq.CompareTo(b.Stamp.OrderSeq));
                for (int i = 0; i < _preRetiredConsumedTilesBuf.Count; i++)
                {
                    var item = _preRetiredConsumedTilesBuf[i];
                    if (!IsSkillMoveBundleValid(item.Bundle, curLayoutGen, preValidatedBeforeMoverClosure: true, allowEmptyRemaining: true)) continue;
                    long cutoffSeq = item.Bundle.LastConfirmedUnappliedSeq > 0 ? item.Bundle.LastConfirmedUnappliedSeq + 1 : item.Bundle.BundleSeq;
                    IngestSkillMoveBundleAttrs(
                        item.Bundle, item.Attrs, cutoffSeq, item.Stamp.OrderSeq, _deferredBatchBuf,
                        overrideDuringTransition: item.Stamp.DuringPendingTransition,
                        overrideMapTransitionVersion: item.Stamp.MapTransitionVersion);
                }
                _preRetiredConsumedTilesBuf.Clear();
            }
            if (_preRetiredFlushedBundlesBuf.Count > 0)
            {
                ExpandFlushedSkillMoveBundlesToBatch(_preRetiredFlushedBundlesBuf, curLayoutGen, _deferredBatchBuf);
                _preRetiredFlushedBundlesBuf.Clear();
            }
            if (flushedBundles != null && flushedBundles.Count > 0)
            {
                ExpandFlushedSkillMoveBundlesToBatch(flushedBundles, curLayoutGen, _deferredBatchBuf);
            }
            if (_snapshottedConsumedTilesBuf.Count > 0 && _skillMoveBundles.Count > 0)
            {
                ExpandSnapshottedConsumedSkillMoveTilesToBatch(curLayoutGen, _deferredBatchBuf);
            }
            if (_deferredBatchBuf.BeforeSnapshotSeq == 0) _snapshottedConsumedTilesBuf.Clear();
        }

        private void ApplyDeferredDrainBatch(
            DeferredDrainBatch batch,
            int curLayoutGen,
            int curSnapshotGen,
            double nowSec,
            bool mergeAttrsIntoDrainBuf)
        {
            if (batch == null || !batch.HasAny) return;
            if (batch.Presence.Count > 0)
            {
                _drainTurnsBuf.Clear();
                _drainPresenceBuf.Clear();
                for (int i = 0; i < batch.Presence.Count; i++) _drainPresenceBuf.Add(batch.Presence[i]);
                ApplyDrainedTurnsAndPresenceMerged(nowSec);
                curSnapshotGen = _rosterSnapshotGeneration;
            }
            if (batch.Relocs.Count > 0)
            {
                _drainWalksBuf.Clear();
                _drainSkillMovesBuf.Clear();
                _drainRelocsBuf.Clear();
                for (int i = 0; i < batch.Relocs.Count; i++) _drainRelocsBuf.Add(batch.Relocs[i]);
                ApplyDrainedWalkRelocationAndSkillMoveEvents(curLayoutGen, curSnapshotGen, nowSec);
            }
            if (batch.Places.Count > 0)
            {
                ApplyDrainedPlaceBatch(batch.Places, nowSec);
            }
            if (batch.Attrs.Count > 0)
            {
                if (!mergeAttrsIntoDrainBuf) _drainAttrsBuf.Clear();
                for (int i = 0; i < batch.Attrs.Count; i++) _drainAttrsBuf.Add(batch.Attrs[i]);
                if (!mergeAttrsIntoDrainBuf)
                {
                    ApplyDrainedAttrEvents();
                }
            }
            batch.Clear();
        }

        private List<(SkillMoveBundle<List<UpdateHeroAttrS2C>> Bundle, long FlushOrderSeq, bool DuringPendingTransition, int MapTransitionVersion, bool PreValidatedBeforeMoverClosure)> ApplyDrainedWalkRelocationAndSkillMoveEvents(
            int curLayoutGen,
            int curSnapshotGen,
            double nowSec)
        {
            long beforeSnapshot = _deferredBatchBuf.BeforeSnapshotSeq;
            // Only process movement effects in the interval ending at the checkpoint.
            // Walks and placements still use the final snapshot's normal cutoff.
            if (beforeSnapshot == 0) PrepareWalksAndRelocations(curLayoutGen);
            int walkCount = beforeSnapshot == 0 ? _drainWalksBuf.Count : 0;
            int relocCount = beforeSnapshot == 0 ? _drainRelocsBuf.Count : 0;
            var moves = _drainSkillMovesBuf;
            if (beforeSnapshot > 0)
            {
                moves = new List<SkillMoveQueueRecord>();
                foreach (var sm in _drainSkillMovesBuf)
                {
                    if (sm.EventSeq > _lastFullSnapshotResetSeq && sm.EventSeq < beforeSnapshot &&
                        IsMatchingEventStamp(sm.MatchRoomId, sm.MatchStartTime, sm.MatchGeneration) &&
                        !sm.DuringPendingTransition && sm.LayoutGeneration == curLayoutGen)
                        moves.Add(sm);
                }
            }

            int validSkillMoveCount = 0;
            long maxNonEmptySkillMoveSeq = 0;
            for (int i = 0; i < moves.Count; i++)
            {
                var sm = moves[i];
                if (!IsMatchingEventStamp(sm.MatchRoomId, sm.MatchStartTime, sm.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(sm.MatchRoomId, sm.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchSkillMoves, sm);
                    continue;
                }
                bool hasEntries = sm.EntriesByLand != null && sm.EntriesByLand.Count > 0;
                if (!hasEntries && !sm.HasNonEmptyEffectMap) continue;
                if (_lastExplicitFullSnapshotResetSeq > 0 && sm.EventSeq <= _lastExplicitFullSnapshotResetSeq) continue;
                if (_lastFullSnapshotResetSeq > 0 && sm.EventSeq <= _lastFullSnapshotResetSeq) continue;
                if (sm.DuringPendingTransition && IsCanceledMapTransitionVersion(sm.MapTransitionVersion)) continue;
                // D3-H5: Hold destination-map 1096 records arriving while 1086 board adoption is pending.
                if (_pendingMapLayoutTransition && sm.MapTransitionVersion > _ackedMapIndexTransitionVersion)
                {
                    if (_heldTransitionSkillMoves.Count >= MaxQueuedEvents) _heldTransitionSkillMoves.RemoveAt(0);
                    _heldTransitionSkillMoves.Add(sm);
                    continue;
                }
                if (sm.LayoutGeneration != curLayoutGen)
                {
                    if (sm.DuringPendingTransition &&
                        _ackedTransitionTargetLayoutGen == curLayoutGen &&
                        sm.LayoutGeneration == curLayoutGen - 1 &&
                        sm.MapTransitionVersion > _prevAckedTransitionVersion &&
                        sm.MapTransitionVersion == _ackedMapIndexTransitionVersion)
                    {
                        if (IsSkillMoveRecordCompatibleWithBoard(sm, _lastValidatedBoard))
                        {
                            sm.LayoutGeneration = curLayoutGen;
                            sm.DuringPendingTransition = false;
                        }
                        else
                        {
                            InvalidateSkillMoveEntries(sm.EntriesByLand, sm.EventSeq);
                            continue;
                        }
                    }
                    else
                    {
                        continue;
                    }
                }
                if (sm.HasNonEmptyEffectMap && sm.EventSeq > maxNonEmptySkillMoveSeq)
                    maxNonEmptySkillMoveSeq = sm.EventSeq;
                moves[validSkillMoveCount++] = sm;
            }
            if (validSkillMoveCount < moves.Count)
                moves.RemoveRange(validSkillMoveCount, moves.Count - validSkillMoveCount);

            if (moves.Count > 1) moves.Sort((a, b) => a.EventSeq.CompareTo(b.EventSeq));

            // 3-way Seq-ordered merge of Walk, Relocation, and 1096 SkillMove bundles so 1096 arrival vs
            // Move.End and superseding global 1096 flush ALWAYS execute in exact client receipt order!
            List<(SkillMoveBundle<List<UpdateHeroAttrS2C>> Bundle, long FlushOrderSeq, bool DuringPendingTransition, int MapTransitionVersion, bool PreValidatedBeforeMoverClosure)> flushedBundles = null;
            List<SkillMoveBundle<List<UpdateHeroAttrS2C>>> flushedThisEvent = null;
            HashSet<SkillMoveBundle<List<UpdateHeroAttrS2C>>> transientClosedMoverBundles = null;
            int wi = 0, ri = 0, si = 0, actionStartIdx = 0;
            while (wi < walkCount || ri < relocCount || si < moves.Count)
            {
                long nextW = wi < walkCount ? _drainWalksBuf[wi].Seq : long.MaxValue;
                long nextR = ri < relocCount ? _drainRelocsBuf[ri].EffectiveOrderSeq : long.MaxValue;
                long nextS = si < moves.Count ? moves[si].EventSeq : long.MaxValue;

                if (nextS <= nextW && nextS <= nextR)
                {
                    var sm = moves[si++];
                    // R10-H2: Retire any bundle installed earlier in this drain before an intervening accepted 1026!
                    while (actionStartIdx < _acceptedActionStartSeqsThisDrain.Count &&
                           _acceptedActionStartSeqsThisDrain[actionStartIdx] < sm.EventSeq)
                    {
                        RetireSkillMoveBundlesBeforeActionStart(_acceptedActionStartSeqsThisDrain[actionStartIdx++], checkDrainSkillMovesForEarlierFlush: false);
                    }

                    bool moverClosed = sm.MoverId > 0 && IsSkillMoveSuperseded(sm.MoverId, sm.EventSeq);
                    bool hasActionCutoff = TryFindEarliestActionStartCutoff(sm.EventSeq, out long earliestActionCutoff);
                    // Mover zero applies immediately and has no pending action to retire.
                    bool retiredBeforeEndOfDrain = sm.MoverId > 0 && (moverClosed || hasActionCutoff);
                    bool allowTransientInstallForLaterFlush = false;
                    long earliestMoverCutoff = 0;
                    bool hasMoverCutoff = moverClosed && TryFindEarliestClosureCutoffForEvent(sm.MoverId, sm.EventSeq, out earliestMoverCutoff);
                    if (retiredBeforeEndOfDrain &&
                        sm.EntriesByLand != null && sm.EntriesByLand.Count > 0 &&
                        (!moverClosed || hasMoverCutoff))
                    {
                        // Compare strictly against the EARLIEST retirement cutoff (mover closure and/or accepted 1026)
                        // so a later turn's 1096 or a second incarnation's Disappear NEVER flushes a retired bundle!
                        if (maxNonEmptySkillMoveSeq > sm.EventSeq)
                        {
                            for (int k = si; k < moves.Count; k++)
                            {
                                var later = moves[k];
                                if (!later.HasNonEmptyEffectMap || later.EventSeq <= sm.EventSeq) continue;
                                if (moverClosed && later.EventSeq > earliestMoverCutoff) continue;
                                if (hasActionCutoff && later.EventSeq >= earliestActionCutoff) continue;
                                allowTransientInstallForLaterFlush = true;
                                break;
                            }
                        }
                        // A 1018 closes the old incarnation through spawnSeq - 1, inclusive.
                        if (!allowTransientInstallForLaterFlush && hasActionCutoff &&
                            (!moverClosed || earliestActionCutoff <= earliestMoverCutoff) &&
                            FindMoveEndBeforeBoundary(sm.MoverId, sm.EventSeq, sm.LayoutGeneration, earliestActionCutoff) > 0)
                            allowTransientInstallForLaterFlush = true;
                        // Also recover any tile consumed strictly BEFORE the retirement cutoff even without a later 1096!
                        if (!allowTransientInstallForLaterFlush && _snapshottedConsumedTilesBuf.Count > 0)
                        {
                            SkillMoveBundle<List<UpdateHeroAttrS2C>> consumedOnlyBundle = null;
                            for (int csi = _snapshottedConsumedTilesBuf.Count - 1; csi >= 0; csi--)
                            {
                                var snap = _snapshottedConsumedTilesBuf[csi];
                                bool beforeMoverClose = !moverClosed || snap.Stamp.OrderSeq <= earliestMoverCutoff;
                                bool beforeActionStart = !hasActionCutoff || (snap.Stamp.OrderSeq > 0 && snap.Stamp.OrderSeq < earliestActionCutoff);
                                if (snap.MoverId == sm.MoverId &&
                                    snap.BundleSeq == sm.EventSeq &&
                                    ReferenceEquals(snap.RawMsgRef, sm.RawMsgRef) &&
                                    beforeMoverClose &&
                                    beforeActionStart)
                                {
                                    for (int ei = 0; ei < sm.EntriesByLand.Count; ei++)
                                    {
                                        if (sm.EntriesByLand[ei].LandId == snap.LandId && sm.EntriesByLand[ei].Attrs != null && sm.EntriesByLand[ei].Attrs.Count > 0)
                                        {
                                            if (consumedOnlyBundle == null)
                                            {
                                                consumedOnlyBundle = new SkillMoveBundle<List<UpdateHeroAttrS2C>>
                                                {
                                                    BundleSeq = sm.EventSeq,
                                                    MoverId = sm.MoverId,
                                                    LayoutGeneration = sm.LayoutGeneration,
                                                    MatchRoomId = sm.MatchRoomId,
                                                    MatchStartTime = sm.MatchStartTime,
                                                    MatchGeneration = sm.MatchGeneration,
                                                    RawMsgRef = sm.RawMsgRef
                                                };
                                            }
                                            consumedOnlyBundle.SetTileEffect(snap.LandId, sm.EntriesByLand[ei].Attrs);
                                            _preRetiredConsumedTilesBuf.Add((consumedOnlyBundle, snap.LandId, sm.EntriesByLand[ei].Attrs, snap.Stamp));
                                            _snapshottedConsumedTilesBuf.RemoveAt(csi);
                                            break;
                                        }
                                    }
                                }
                            }
                        }
                    }

                    SkillMoveBundle<List<UpdateHeroAttrS2C>> bundle = null;
                    if ((!retiredBeforeEndOfDrain || allowTransientInstallForLaterFlush) &&
                        sm.MoverId >= 0 && sm.EntriesByLand != null && sm.EntriesByLand.Count > 0)
                    {
                        int moverSpawnSeq = _memories.TryGetValue(sm.MoverId, out var moverMem) ? moverMem.SpawnSequence : 0;
                        var candidate = new SkillMoveBundle<List<UpdateHeroAttrS2C>>
                        {
                            BundleSeq = sm.EventSeq,
                            MoverId = sm.MoverId,
                            MoverSpawnSequence = moverSpawnSeq,
                            LayoutGeneration = sm.LayoutGeneration,
                            MatchRoomId = sm.MatchRoomId,
                            MatchStartTime = sm.MatchStartTime,
                            MatchGeneration = sm.MatchGeneration,
                            DuringPendingTransition = sm.DuringPendingTransition,
                            MapTransitionVersion = sm.MapTransitionVersion,
                            RawMsgRef = sm.RawMsgRef
                        };
                        for (int ei = 0; ei < sm.EntriesByLand.Count; ei++)
                        {
                            var pair = sm.EntriesByLand[ei];
                            if (pair.LandId >= 0 && pair.Attrs != null && pair.Attrs.Count > 0)
                            {
                                candidate.SetTileEffect(pair.LandId, pair.Attrs);
                            }
                        }
                        if (candidate.RemainingByLandId.Count > 0)
                        {
                            bundle = candidate;
                            if (allowTransientInstallForLaterFlush)
                            {
                                if (transientClosedMoverBundles == null) transientClosedMoverBundles = new HashSet<SkillMoveBundle<List<UpdateHeroAttrS2C>>>();
                                transientClosedMoverBundles.Add(bundle);
                            }
                        }
                    }
                    // Even if sm.MoverId later disappeared in this drain, sm.HasNonEmptyEffectMap STILL executed
                    // the global flush of all earlier bundles before sm.MoverId disappeared!
                    if (bundle != null || sm.HasNonEmptyEffectMap)
                    {
                        if (flushedThisEvent == null) flushedThisEvent = new List<SkillMoveBundle<List<UpdateHeroAttrS2C>>>(2);
                        else flushedThisEvent.Clear();
                        _skillMoveBundles.InstallBundleGlobal(bundle, flushedThisEvent);
                        if (flushedThisEvent.Count > 0)
                        {
                            if (flushedBundles == null) flushedBundles = new List<(SkillMoveBundle<List<UpdateHeroAttrS2C>>, long, bool, int, bool)>(flushedThisEvent.Count);
                            for (int fi = 0; fi < flushedThisEvent.Count; fi++)
                            {
                                var fb = flushedThisEvent[fi];
                                bool preVal = transientClosedMoverBundles != null && transientClosedMoverBundles.Contains(fb);
                                flushedBundles.Add((fb, sm.EventSeq, sm.DuringPendingTransition, sm.MapTransitionVersion, preVal));
                            }
                        }
                        // A zero mover has no arrival to wait for. Apply its own
                        // counters after any bundles flushed by the same packet.
                        if (bundle != null && bundle.MoverId == 0)
                        {
                            if (flushedBundles == null) flushedBundles = new List<(SkillMoveBundle<List<UpdateHeroAttrS2C>>, long, bool, int, bool)>(1);
                            flushedBundles.Add((bundle, sm.EventSeq, sm.DuringPendingTransition, sm.MapTransitionVersion, false));
                        }
                        if (bundle != null || flushedThisEvent.Count > 0)
                        {
                            _appliedStateRevision++;
                        }
                    }
                }
                else if (nextW <= nextR)
                {
                    var mv = _drainWalksBuf[wi++];
                    // A later closure invalidates this walk for the new incarnation.
                    // Keep Move.End in the buffer for an earlier turn's tile settlement.
                    if (_incarnationGate.IsSupersededByClosure(mv.UnitId, mv.Seq)) continue;
                    _lastWalkEventSecByUnit[mv.UnitId] = mv.TimestampSec > 0.0 ? mv.TimestampSec : nowSec;
                    if (!_lastWalkSeqByUnit.TryGetValue(mv.UnitId, out long prevWalkSeq) || mv.Seq > prevWalkSeq)
                        _lastWalkSeqByUnit[mv.UnitId] = mv.Seq;
                    _observedWalkSinceSnapshotIds.Add(mv.UnitId);
                    if (mv.UnitId > 0 && mv.Seq > 0)
                    {
                        // D4-H6: Record boss walk wake in unified receipt-sequence domain.
                        RecordBossUnitPhase(mv.UnitId, isAwake: true, mv.Seq);
                    }
                    _appliedStateRevision++;
                    if (mv.IsMoveEnd &&
                        _skillMoveBundles.TryGetBundle(mv.UnitId, out var activeBundle) &&
                        activeBundle.BundleSeq <= mv.Seq)
                    {
                        // Do NOT delete unconsumed 1096 entries on MoveS2C.End: shipped Character.StopMove calls
                        // ActionLogic.HandleOtherMoveSkillAttr to APPLY all remaining entries! Mark MoveEnd so
                        // fallback flush knows when StopMove finishes if _MoveAttrDict is unavailable.
                        activeBundle.MoveEndRpcReceived = true;
                        // A duplicate end must not move the fallback past newer live updates.
                        if (activeBundle.MoveEndSeq <= 0 || mv.Seq < activeBundle.MoveEndSeq)
                            activeBundle.MoveEndSeq = mv.Seq;
                    }
                    if (_pendingLogicalRelocByUnit.TryGetValue(mv.UnitId, out var plr) &&
                        plr.LayoutGen == curLayoutGen &&
                        plr.SnapshotGen == curSnapshotGen &&
                        (plr.EventSeq > plr.AcknowledgedEventSeq ||
                         (plr.EventSeq == plr.AcknowledgedEventSeq && plr.SubIndex > plr.AcknowledgedSubIndex)) &&
                        plr.EventSeq <= mv.Seq)
                    {
                        plr.AcknowledgedEventSeq = plr.EventSeq;
                        plr.AcknowledgedSubIndex = plr.SubIndex;
                        _pendingLogicalRelocByUnit[mv.UnitId] = plr;
                    }
                }
                else
                {
                    var rel = _drainRelocsBuf[ri++];
                    long relOrder = rel.EffectiveOrderSeq;
                    if (!AcceptPlacement(rel)) continue;
                    _appliedStateRevision++;
                    if (!_latestLogicalLandByUnit.TryGetValue(rel.UnitId, out var curLog) ||
                        curLog.LayoutGen != curLayoutGen ||
                        relOrder > curLog.Seq ||
                        (relOrder == curLog.Seq && rel.SubIndex >= curLog.SubIndex))
                    {
                        _latestLogicalLandByUnit[rel.UnitId] = (rel.LandId, relOrder, rel.SubIndex, curLayoutGen);
                    }
                    // Record logical hero relocations independently of Pursuit flag (5214 ShowSendPlayer can target
                    // heroes too!), excluding only positively known monsters.
                    bool isKnownMonster = rel.IsSpawn ||
                                          _memories.ContainsKey(rel.UnitId) ||
                                          _rosterAliveMonsterIds.Contains(rel.UnitId) ||
                                          _freshSpawnedMonsterIds.Contains(rel.UnitId);
                    bool isKnownHero = _knownPlayerIds.Contains(rel.UnitId) ||
                                       _confirmedHeroFields.ContainsKey(rel.UnitId);
                    if (!isKnownMonster)
                    {
                        bool supersededByNewerWalk = _lastWalkSeqByUnit.TryGetValue(rel.UnitId, out long wSeq) && wSeq >= relOrder;
                        if (!supersededByNewerWalk)
                        {
                            _pendingLogicalRelocByUnit.TryGetValue(rel.UnitId, out var plr);
                            bool sameGen = plr.LayoutGen == curLayoutGen && plr.SnapshotGen == curSnapshotGen;
                            if (!sameGen || relOrder > plr.EventSeq || (relOrder == plr.EventSeq && rel.SubIndex >= plr.SubIndex))
                            {
                                plr.EventSeq = relOrder;
                                plr.SubIndex = rel.SubIndex;
                                plr.LandId = rel.LandId;
                                plr.LayoutGen = curLayoutGen;
                                plr.SnapshotGen = curSnapshotGen;
                                if (!sameGen)
                                {
                                    plr.AcknowledgedEventSeq = 0;
                                    plr.AcknowledgedSubIndex = -1;
                                }
                                _pendingLogicalRelocByUnit[rel.UnitId] = plr;
                            }
                        }
                    }
                    if (rel.IsPursuit && !isKnownHero)
                    {
                        if (!_pendingPursuitByMonster.TryGetValue(rel.UnitId, out var pList))
                        {
                            pList = new List<PendingPursuitRecord>(4);
                            _pendingPursuitByMonster[rel.UnitId] = pList;
                        }
                        if (pList.Count >= 8) pList.RemoveAt(0);
                        var pRec = new PendingPursuitRecord
                        {
                            EventSeq = relOrder,
                            LandId = rel.LandId,
                            BackLandId = rel.BackLandId,
                            FrontNodeIds = (rel.FrontNodeIds != null && rel.FrontNodeIds.Length > 0) ? rel.FrontNodeIds : Array.Empty<int>(),
                            MatchRoomId = rel.MatchRoomId,
                            MatchStartTime = rel.MatchStartTime,
                            MatchGeneration = rel.MatchGeneration,
                            LayoutGeneration = curLayoutGen,
                            NeedsLayoutValidation = rel.NeedsLayoutValidation,
                            TimestampSec = rel.TimestampSec > 0.0 ? rel.TimestampSec : nowSec
                        };
                        int insertPos = pList.Count;
                        while (insertPos > 0 && pList[insertPos - 1].EventSeq > pRec.EventSeq) insertPos--;
                        pList.Insert(insertPos, pRec);
                    }
                }
            }
            while (actionStartIdx < _acceptedActionStartSeqsThisDrain.Count)
            {
                RetireSkillMoveBundlesBeforeActionStart(_acceptedActionStartSeqsThisDrain[actionStartIdx++], checkDrainSkillMovesForEarlierFlush: false);
            }
            if (transientClosedMoverBundles != null)
            {
                foreach (var tb in transientClosedMoverBundles)
                {
                    if (_skillMoveBundles.TryGetBundle(tb.MoverId, out var active) && ReferenceEquals(active, tb))
                    {
                        _skillMoveBundles.ClearForMover(tb.MoverId);
                        RemoveSkillMoveWatchForBundle(tb);
                    }
                }
            }
            if (beforeSnapshot == 0)
            {
                _drainWalksBuf.Clear();
                _drainRelocsBuf.Clear();
                moves.Clear();
            }
            return flushedBundles;
        }

        private void PrepareWalksAndRelocations(int curLayoutGen)
        {
            int validWalkCount = 0;
            for (int i = 0; i < _drainWalksBuf.Count; i++)
            {
                var mv = _drainWalksBuf[i];
                if (!IsMatchingEventStamp(mv.MatchRoomId, mv.MatchStartTime, mv.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(mv.MatchRoomId, mv.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchWalks, mv);
                    continue;
                }
                if (mv.UnitId <= 0 || mv.LayoutGeneration != curLayoutGen) continue;
                if (_lastFullSnapshotResetSeq > 0 && mv.Seq <= _lastFullSnapshotResetSeq) continue;
                _drainWalksBuf[validWalkCount++] = mv;
            }
            if (validWalkCount < _drainWalksBuf.Count) _drainWalksBuf.RemoveRange(validWalkCount, _drainWalksBuf.Count - validWalkCount);

            int validRelocCount = 0;
            for (int i = 0; i < _drainRelocsBuf.Count; i++)
            {
                var rel = _drainRelocsBuf[i];
                if (!IsMatchingEventStamp(rel.MatchRoomId, rel.MatchStartTime, rel.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(rel.MatchRoomId, rel.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchRelocs, rel);
                    continue;
                }
                if (rel.UnitId <= 0 || rel.LandId < 0 || rel.IsExitPursuit) continue;
                // Apply the exact same duplicate-spawn decision to the paired spawn relocation across BOTH
                // compacted and uncompacted drains: accept only the relocation paired with the active spawn seq!
                if (rel.IsSpawn &&
                    (!_lastExplicitSpawnByUnit.TryGetValue(rel.UnitId, out var activeSpawnFp) ||
                     activeSpawnFp.Retired ||
                     activeSpawnFp.Seq != rel.SpawnPresenceSeq))
                {
                    continue;
                }
                if (_incarnationGate.IsSupersededByClosure(rel.UnitId, rel.Seq)) continue;
                if (_lastFullSnapshotResetSeq > 0 && rel.Seq <= _lastFullSnapshotResetSeq) continue;
                if (rel.DuringPendingTransition && IsCanceledMapTransitionVersion(rel.MapTransitionVersion)) continue;
                // Hold transition-period relocations arriving after 1086 until the replacement board is captured!
                if (_pendingMapLayoutTransition && rel.MapTransitionVersion > _ackedMapIndexTransitionVersion)
                {
                    if (_heldTransitionRelocations.Count >= MaxQueuedEvents) _heldTransitionRelocations.RemoveAt(0);
                    _heldTransitionRelocations.Add(rel);
                    continue;
                }
                if (rel.LayoutGeneration != curLayoutGen)
                {
                    // Migrate ONLY a relocation explicitly captured during the pending transition for THIS
                    // exact source->destination layout pair!
                    if (rel.DuringPendingTransition &&
                        _ackedTransitionTargetLayoutGen == curLayoutGen &&
                        rel.LayoutGeneration == curLayoutGen - 1 &&
                        rel.MapTransitionVersion > _prevAckedTransitionVersion &&
                        rel.MapTransitionVersion == _ackedMapIndexTransitionVersion &&
                        IsRelocationCompatibleWithBoard(rel, _lastValidatedBoard))
                    {
                        rel.LayoutGeneration = curLayoutGen;
                        rel.NeedsLayoutValidation = true;
                    }
                    else
                    {
                        continue;
                    }
                }
                _drainRelocsBuf[validRelocCount++] = rel;
            }
            if (validRelocCount < _drainRelocsBuf.Count) _drainRelocsBuf.RemoveRange(validRelocCount, _drainRelocsBuf.Count - validRelocCount);

            if (_drainWalksBuf.Count > 1) _drainWalksBuf.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            if (_drainRelocsBuf.Count > 1)
            {
                _drainRelocsBuf.Sort((a, b) =>
                {
                    int cmp = a.EffectiveOrderSeq.CompareTo(b.EffectiveOrderSeq);
                    return cmp != 0 ? cmp : a.SubIndex.CompareTo(b.SubIndex);
                });
            }
        }

        private void ApplyDrainedAttrEvents()
        {
            if (_drainAttrsBuf.Count > 1)
            {
                // Preserve relative arrival order on equal OrderSeq via insertion sort (small per-frame queue).
                for (int i = 1; i < _drainAttrsBuf.Count; i++)
                {
                    var key = _drainAttrsBuf[i];
                    long keyOrder = key.OrderSeq > 0 ? key.OrderSeq : key.Seq;
                    int j = i - 1;
                    while (j >= 0)
                    {
                        long curOrder = _drainAttrsBuf[j].OrderSeq > 0 ? _drainAttrsBuf[j].OrderSeq : _drainAttrsBuf[j].Seq;
                        if (curOrder <= keyOrder) break;
                        _drainAttrsBuf[j + 1] = _drainAttrsBuf[j];
                        j--;
                    }
                    _drainAttrsBuf[j + 1] = key;
                }
            }
            if (_drainBuffOverflowsBuf.Count > 0)
            {
                for (int bi = 0; bi < _drainBuffOverflowsBuf.Count; bi++)
                {
                    var bo = _drainBuffOverflowsBuf[bi];
                    if (!IsMatchingEventStamp(bo.MatchRoomId, bo.MatchStartTime, bo.MatchGen))
                    {
                        // D4-M1 / D5-M5: Coalesce incoming-match buff overflow invalidations by (unit, match) so
                        // repeated overflows for one unit can never evict another unit's pending reseed!
                        if (IsIncomingOtherMatchStamp(bo.MatchRoomId, bo.MatchStartTime))
                        {
                            var pKey = (bo.UnitId, bo.MatchRoomId, bo.MatchStartTime, bo.MatchGen);
                            if (!_parkedOtherMatchBuffOverflows.TryGetValue(pKey, out var existingBo) || bo.Seq >= existingBo.Seq)
                            {
                                _parkedOtherMatchBuffOverflows[pKey] = bo;
                            }
                        }
                        continue;
                    }
                    if (bo.UnitId <= 0) continue;
                    if (_incarnationGate.IsSupersededByClosure(bo.UnitId, bo.Seq)) continue;
                    if (_lastExplicitFullSnapshotResetSeq > 0 && bo.Seq <= _lastExplicitFullSnapshotResetSeq) continue;
                    if (_lastFullSnapshotResetWasInferred && _lastFullSnapshotResetSeq > 0 && bo.Seq <= _lastFullSnapshotResetSeq)
                    {
                        if (!IsDemonstrablyForInferredReplacement(bo.UnitId, bo.HasHeroRef, bo.HeroRef))
                        {
                            if (!bo.HasHeroRef) _inferredAmbiguousReseedUnits.Add(bo.UnitId);
                            continue;
                        }
                    }
                    if (_unitBuffLedgers.TryGetValue(bo.UnitId, out var invMap))
                    {
                        invMap.ClearAll();
                    }
                    if (!_buffOverflowPendingReseedByUnit.TryGetValue(bo.UnitId, out long prevBoSeq) || bo.Seq > prevBoSeq)
                    {
                        _buffOverflowPendingReseedByUnit[bo.UnitId] = bo.Seq;
                    }
                    _appliedStateRevision++;
                }
                _drainBuffOverflowsBuf.Clear();
            }

            ApplyOrderedAttributesAndCombats(_drainAttrsBuf, _drainCombatsForMarksBuf);
            _drainAttrsBuf.Clear();
            _drainCombatsForMarksBuf.Clear();
        }

        private bool HasDeferredBuffTarget(long unitId)
        {
            return _expectedFullSnapshotMonsters.ContainsKey(unitId) || _snapshotPlayers?.ContainsKey(unitId) == true ||
                   _freshSpawnedMonsterIds.Contains(unitId) || _rosterAliveMonsterIds.Contains(unitId) ||
                   _knownPlayerIds.Contains(unitId) || _confirmedHeroFields.ContainsKey(unitId) || TryIsUnitHero(unitId);
        }

        private void RestoreFirstSpawnBuffs(long unitId)
        {
            if (!_unitBuffLedgers.TryGetValue(unitId, out var map) || map.BeforeUnboundMovement == null) return;
            var baseline = map.BeforeUnboundMovement;
            if (baseline.Direct == null) _unitBuffLedgers.Remove(unitId);
            else _unitBuffLedgers[unitId] = baseline.Direct;
            if (baseline.LastFullSeq > 0) _lastFullBuffOpSeqByUnit[unitId] = baseline.LastFullSeq;
            else _lastFullBuffOpSeqByUnit.Remove(unitId);
            if (baseline.PendingReseedSeq > 0) _buffOverflowPendingReseedByUnit[unitId] = baseline.PendingReseedSeq;
        }

        private void TrackFirstSpawnBuffs(LiveBuffMap map, in LiveAttrEvent attr, bool unbound)
        {
            // A seek can deliver 1096 before a real player or monster is projected. Apply it now,
            // but retain only 1040 operations if the ID later receives its first explicit spawn.
            var baseline = map.BeforeUnboundMovement;
            if (unbound && baseline == null)
            {
                _lastFullBuffOpSeqByUnit.TryGetValue(attr.UnitId, out long full);
                _buffOverflowPendingReseedByUnit.TryGetValue(attr.UnitId, out long reseed);
                map.BeforeUnboundMovement = new LiveBuffMap.FirstSpawnBaseline
                {
                    Direct = map.HasProtocolAuthority ? map.Clone() : null,
                    LastFullSeq = full,
                    PendingReseedSeq = reseed
                };
            }
            else if (!unbound && (attr.FromDeferredEffect || HasDeferredBuffTarget(attr.UnitId)))
            {
                // The unit has since been identified and its movement effects are legitimate.
                map.BeforeUnboundMovement = null;
            }
            else if (baseline != null && !attr.FromDeferredEffect)
            {
                if (baseline.Direct == null) baseline.Direct = new LiveBuffMap();
                baseline.Direct.ApplyOperation(attr.BuffOp, attr.BuffEntries, attr.BuffCauseId);
                if (attr.BuffOp == 0) baseline.LastFullSeq = Math.Max(baseline.LastFullSeq, attr.Seq);
                if (baseline.Direct.HasCompleteInventory && attr.Seq > baseline.PendingReseedSeq)
                    baseline.PendingReseedSeq = 0;
            }
        }

        private void ApplyOrderedAttributesAndCombats(List<LiveAttrEvent> attrs, List<CombatRecord> combats)
        {
            int combatCount = combats != null ? combats.Count : 0;
            int ai = 0, ci = 0;
            long prevBuffAttrSeq = 0;
            long cooldownOrder = 0;
            Dictionary<long, int> cooldowns = null;

            void FlushCooldowns()
            {
                if (cooldowns == null) return;
                foreach (var update in cooldowns)
                    ApplyLiveCooldown(update.Key, update.Value, cooldownOrder);
                cooldowns.Clear();
            }

            while (ai < attrs.Count || ci < combatCount)
            {
                long nextAttrSeq = ai < attrs.Count
                    ? (attrs[ai].OrderSeq > 0 ? attrs[ai].OrderSeq : attrs[ai].Seq)
                    : long.MaxValue;
                long nextCombatSeq = ci < combatCount
                    ? combats[ci].EventSeq
                    : long.MaxValue;

                if (ci < combatCount && nextCombatSeq < nextAttrSeq)
                {
                    var c = combats[ci++];
                    if (!IsMatchingEventStamp(c.MatchRoomId, c.MatchStartTime, c.MatchGeneration))
                    {
                        if (IsIncomingOtherMatchStamp(c.MatchRoomId, c.MatchStartTime))
                            ParkOtherMatchRecord(_parkedOtherMatchCombats, c);
                        continue;
                    }
                    if (_lastFullSnapshotResetSeq > 0 && c.EventSeq <= _lastFullSnapshotResetSeq) continue;
                    if (c.AttackerId != 0 && !_incarnationGate.IsSupersededByClosure(c.AttackerId, c.EventSeq))
                    {
                        // D4-H6: Initiating an attack (AttackerId only — never DefenderId!) proves wake at c.EventSeq.
                        if (c.EventSeq > 0) RecordBossUnitPhase(c.AttackerId, isAwake: true, c.EventSeq);
                        ResolveUnitBossMarksAtDrain(
                            c.AttackerId,
                            c.AttackerLiveBossMarkEntries,
                            c.AttackerHadProblemStudent,
                            c.AttackerHadMandarinDuck,
                            out c.AttackerHadProblemStudent,
                            out c.AttackerHadMandarinDuck);
                    }
                    if (c.DefenderId != 0 && !_incarnationGate.IsSupersededByClosure(c.DefenderId, c.EventSeq))
                    {
                        ResolveUnitBossMarksAtDrain(
                            c.DefenderId,
                            c.DefenderLiveBossMarkEntries,
                            c.DefenderHadProblemStudent,
                            c.DefenderHadMandarinDuck,
                            out c.DefenderHadProblemStudent,
                            out c.DefenderHadMandarinDuck);
                    }
                    if (_markResolvedCombatsBuf.Count >= MaxQueuedEvents) _markResolvedCombatsBuf.RemoveAt(0);
                    _markResolvedCombatsBuf.Add(c);
                    continue;
                }

                var la = attrs[ai++];
                if (!IsMatchingEventStamp(la.MatchRoomId, la.MatchStartTime, la.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(la.MatchRoomId, la.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchAttrs, la);
                    continue;
                }
                long uid = la.UnitId;
                if (uid <= 0) continue;
                if (la.FromDeferredEffect ? IsSkillMoveSuperseded(uid, la.Seq) :
                    _incarnationGate.IsSupersededByClosure(uid, la.Seq))
                {
                    // Keep updates private to the unresolved 1018. Disappear, replacement and
                    // snapshot resets already discard that candidate and its entire buffer.
                    if (_ambiguousDuplicateSpawnByUnit.TryGetValue(uid, out var candidate) &&
                        la.Seq > candidate.Seq && (la.OrderSeq <= 0 || la.OrderSeq > candidate.Seq))
                    {
                        if (candidate.PendingSpawnAttributes == null)
                        {
                            candidate.PendingSpawnAttributes = new List<LiveAttrEvent>(4);
                            _ambiguousDuplicateSpawnByUnit[uid] = candidate;
                        }
                        var pending = candidate.PendingSpawnAttributes;
                        if (pending.Count >= MaxQueuedEvents) pending.RemoveAt(0);
                        pending.Add(la);
                    }
                    continue;
                }
                if (_lastExplicitFullSnapshotResetSeq > 0 && la.Seq <= _lastExplicitFullSnapshotResetSeq) continue;
                if (_lastFullSnapshotResetWasInferred && _lastFullSnapshotResetSeq > 0 && la.Seq <= _lastFullSnapshotResetSeq)
                {
                    // D3-H2: Reject outgoing or ambiguous pre-inferred-reconnect mutations so they cannot
                    // replay onto replacement characters, while preserving updates demonstrably stamped with
                    // the replacement Hero reference.
                    if (!IsDemonstrablyForInferredReplacement(uid, la.HasObservedHeroRefAtReceipt, la.ObservedHeroRefAtReceipt))
                    {
                        if (!la.HasObservedHeroRefAtReceipt)
                        {
                            _inferredAmbiguousReseedUnits.Add(uid);
                        }
                        continue;
                    }
                }
                else if (_lastFullSnapshotResetSeq > 0 && la.Seq <= _lastFullSnapshotResetSeq)
                {
                    continue;
                }
                long orderSeq = la.OrderSeq > 0 ? la.OrderSeq : la.Seq;
                _appliedStateRevision++;
                if (la.HasHp)
                {
                    bool staleHpOrder = _eventHpOrderSeqByUnit.TryGetValue(uid, out long lastHpOrder) && orderSeq < lastHpOrder;
                    if (!staleHpOrder)
                    {
                        bool hasPriorEventHp = _eventHpByUnit.TryGetValue(uid, out int priorEventHp);
                        bool hasObservedBaseline = _observedHpBaselineByUnit.TryGetValue(uid, out var obsHp);
                        _eventMaxHpByUnit.TryGetValue(uid, out int prevMax);
                        long cutoffSeq = la.BaselineCutoffSeq > 0 ? la.BaselineCutoffSeq : la.Seq;
                        bool resolved;
                        int nextHp = 0;
                        int nextMaxHp = prevMax;
                        bool deltaOnly = la.HasClampedHpTransform ? !la.HpTransform.HasAbsoluteReset : la.RealHp == 0;
                        int incomingMax = la.HasClampedHpTransform ? la.HpTransform.EffectiveMaxHp : la.MaxHp;
                        int baselineMax = hasPriorEventHp ? prevMax : obsHp.MaxHp;
                        if (deltaOnly && baselineMax > 0 && baselineMax < 100 && incomingMax >= 100 &&
                            ResolveCachedMonsterHeroId(uid) == 1067)
                        {
                            // The reveal changes HP pools. The next live sample already includes this hit.
                            _eventHpByUnit.Remove(uid);
                            _eventMaxHpByUnit.Remove(uid);
                            _observedHpBaselineByUnit.Remove(uid);
                            _arrivalLethalHpSeqByUnit.Remove(uid);
                            _lastLethalEventHpOrderSeqByUnit.Remove(uid);
                            _eventHpOrderSeqByUnit[uid] = orderSeq;
                            resolved = false;
                        }
                        else if (deltaOnly && hasPriorEventHp && priorEventHp == 0 && hasObservedBaseline &&
                            obsHp.Hp == 0 && obsHp.ObservedSeq >= lastHpOrder &&
                            (la.HasClampedHpTransform ? la.HpTransform.Evaluate(0, incomingMax) == 0 : la.RealChangeHp <= 0))
                        {
                            // Damage cannot confirm another death while the acknowledged zero may predate a revival.
                            resolved = false;
                        }
                        else if (la.HasClampedHpTransform)
                        {
                            // D5-H8 / D6-H6 / D6-H7: Evaluate exact O(1) ClampedHpTransform monoid!
                            // Require an explicit RealHp > 0 reset in THIS epoch OR a valid pre-event baseline,
                            // guaranteeing identical resolved/unresolved state at every drain frequency!
                            nextMaxHp = la.HpTransform.EffectiveMaxHp;
                            if (la.HpTransform.HasAbsoluteReset)
                            {
                                nextHp = la.HpTransform.Evaluate(0, nextMaxHp);
                                resolved = true;
                            }
                            else
                            {
                                bool hasBase = hasPriorEventHp;
                                int baseHp = priorEventHp;
                                if (!hasBase && hasObservedBaseline && obsHp.ObservedSeq < cutoffSeq && (obsHp.Hp > 0 || obsHp.MaxHp > 0))
                                {
                                    baseHp = obsHp.Hp;
                                    hasBase = true;
                                }
                                if (hasBase)
                                {
                                    nextHp = la.HpTransform.Evaluate(baseHp, nextMaxHp);
                                    resolved = true;
                                }
                                else
                                {
                                    resolved = false;
                                }
                            }
                        }
                        else
                        {
                            resolved = LiveHpFormula.TryResolveEventHp(
                                hasPriorEventHp,
                                priorEventHp,
                                hasObservedBaseline,
                                obsHp.Hp,
                                obsHp.MaxHp,
                                obsHp.ObservedSeq,
                                cutoffSeq,
                                prevMax,
                                la.RealHp,
                                la.RealChangeHp,
                                la.MaxHp,
                                out nextHp,
                                out nextMaxHp);
                        }
                        if (resolved)
                        {
                            _eventMaxHpByUnit[uid] = nextMaxHp;
                            _eventHpByUnit[uid] = nextHp;
                            _eventHpOrderSeqByUnit[uid] = orderSeq;
                            if (nextHp > 0)
                            {
                                _arrivalLethalHpSeqByUnit.Remove(uid);
                                _confirmedLethalHeroByUnit.Remove(uid);
                                _retiredLethalMonsterByUnit.Remove(uid);
                                // A post-retirement HP event or a compacted zero-to-positive
                                // prefix is evidence only for this incarnation.
                                bool revivedWarden = _retiredZeroHpWardenIds.Remove(uid);
                                if (revivedWarden)
                                {
                                    _freshSpawnVisibilityExemptIds.Add(uid);
                                    _quarantinedMonsterIds.Remove(uid);
                                    _quarantinedMonsterMetaByUnit.Remove(uid);
                                    _retiredMonsterSec.Remove(uid);
                                }
                                if (revivedWarden ||
                                    (la.HasClampedHpTransform && la.HpTransform.PassedZero(
                                        hasPriorEventHp ? priorEventHp :
                                        hasObservedBaseline && obsHp.ObservedSeq < cutoffSeq ? obsHp.Hp : int.MaxValue)))
                                    _lastLethalEventHpOrderSeqByUnit[uid] = orderSeq - 1;
                                bool isPostLethalPositive =
                                    !_lastLethalEventHpOrderSeqByUnit.TryGetValue(uid, out long lastLethalOrd) ||
                                    orderSeq > lastLethalOrd;
                                if (isPostLethalPositive)
                                {
                                    double reviveNowSec = MonotonicSeconds();
                                    if (_memories.TryGetValue(uid, out var revMem) && revMem.IsZeroHpSuspended &&
                                        reviveNowSec > revMem.ZeroHpSuspendedSinceSec)
                                    {
                                        revMem.ZeroHpSuspendedSinceSec = reviveNowSec;
                                    }
                                    if (_firstSightingWardenReviveUntilSec.TryGetValue(uid, out var fsRev) &&
                                        (fsRev.LethalEventSeq <= 0 || orderSeq > fsRev.LethalEventSeq))
                                    {
                                        double nextUntil = reviveNowSec + WardenReviveGraceSec;
                                        if (nextUntil > fsRev.UntilSec)
                                        {
                                            fsRev.UntilSec = nextUntil;
                                            _firstSightingWardenReviveUntilSec[uid] = fsRev;
                                        }
                                    }
                                }
                            }
                            else
                            {
                                if (!_lastLethalEventHpOrderSeqByUnit.TryGetValue(uid, out long prevLethalOrd) || orderSeq > prevLethalOrd)
                                    _lastLethalEventHpOrderSeqByUnit[uid] = orderSeq;
                                if (la.FromDeferredEffect)
                                {
                                    // Apply deferred lethal semantics strictly from the record itself regardless of which
                                    // drain collects it (never letting an unrelated ordinary HP delta piggyback!).
                                    if (!_arrivalLethalHpSeqByUnit.TryGetValue(uid, out long prevLethalSeq) || la.Seq > prevLethalSeq)
                                        _arrivalLethalHpSeqByUnit[uid] = la.Seq;
                                }
                            }
                        }
                    }
                }
                if (la.HasGold && (!_eventGoldOrderSeqByUnit.TryGetValue(uid, out long lastGoldOrder) || orderSeq >= lastGoldOrder))
                {
                    _eventGoldByUnit[uid] = Math.Max(0, la.CurrGold);
                    _eventGoldOrderSeqByUnit[uid] = orderSeq;
                    _pendingEventGoldUnits.Add(uid);
                }
                if (la.HasCrimeNum && (!_eventCrimeOrderSeqByUnit.TryGetValue(uid, out long lastCrimeOrder) || orderSeq >= lastCrimeOrder))
                {
                    _eventCrimeByUnit[uid] = la.CrimeNum;
                    _eventCrimeOrderSeqByUnit[uid] = orderSeq;
                    _pendingEventCrimeUnits.Add(uid);
                }
                if (la.HasMarkNum && (!_eventMarkOrderSeqByUnit.TryGetValue(uid, out long lastMarkOrder) ||
                    orderSeq > lastMarkOrder || (orderSeq == lastMarkOrder && _eventMarkByUnit.ContainsKey(uid))))
                {
                    _eventMarkByUnit[uid] = la.MarkNum;
                    _eventMarkOrderSeqByUnit[uid] = orderSeq;
                    _pendingMarkReseedUnits.Remove(uid);
                }
                // A consumed 1096 tile or a flush of several tiles shares one order
                // sequence. Keep the final valid CD per target in stable packet order,
                // after the match, snapshot and incarnation checks above.
                if (la.HasCd && MonsterSkillCooldownTracker.IsLiveCooldownPayload(la.CurrCd))
                {
                    if (cooldowns == null) cooldowns = new Dictionary<long, int>(2);
                    else if (orderSeq != cooldownOrder) FlushCooldowns();
                    cooldownOrder = orderSeq;
                    cooldowns[uid] = la.CurrCd;
                }
                if (la.HasNotSelect && (!_eventNotSelectOrderSeqByUnit.TryGetValue(uid, out long lastNsOrder) || orderSeq >= lastNsOrder))
                {
                    _eventNotSelectByUnit[uid] = la.NotSelect;
                    _eventNotSelectOrderSeqByUnit[uid] = orderSeq;
                    _pendingEventNotSelectUnits.Add(uid);
                }
                if (la.HasAddMove && (!_eventAddMoveOrderSeqByUnit.TryGetValue(uid, out long lastAddMoveOrder) || orderSeq >= lastAddMoveOrder))
                {
                    _eventAddMoveByUnit[uid] = (la.CurrAddMove, la.CurrDecMove);
                    _eventAddMoveOrderSeqByUnit[uid] = orderSeq;
                    if (la.AddMoveOverflowed)
                    {
                        // R1-M9: Apply hidden-buff overflow invalidation strictly AFTER match/snapshot/incarnation filtering!
                        RecordV12LonelyOverflow(uid);
                    }
                    else
                    {
                        RecordV12LonelyAddMove(uid, la.CurrAddMove, la.AddMoveCauseId, la.Seq > 0 ? la.Seq : orderSeq);
                    }
                }
                if (la.HasAtk)
                {
                    long atkUid = la.AtkUnitId > 0 ? la.AtkUnitId : uid;
                    if (atkUid > 0)
                    {
                        lock (_eventOrderLock)
                        {
                            if (!_protocolLiveAtkByMonster.TryGetValue(atkUid, out var prevAtk) || orderSeq >= prevAtk.Seq)
                                _protocolLiveAtkByMonster[atkUid] = (la.CurrAtk, orderSeq);
                        }
                    }
                }
                if (la.HasBuff)
                {
                    bool unbound = la.FromDeferredEffect && !HasDeferredBuffTarget(uid);
                    if (unbound && _hasExpectedFullSnapshotMonsters && _snapshotPlayers != null) continue;

                    // V13-R1-M10: Expire any pending single-frame Alana shield-cleanup preservation latch if a
                    // turn/round boundary or another unit's buff op intervened before this buff op!
                    if (la.Seq > prevBuffAttrSeq)
                    {
                        if (prevBuffAttrSeq > 0)
                        {
                            for (int bi = 0; bi < _v13TurnOrRoundBoundarySeqsThisDrain.Count; bi++)
                            {
                                long bSeq = _v13TurnOrRoundBoundarySeqsThisDrain[bi];
                                if (bSeq > prevBuffAttrSeq && bSeq < la.Seq)
                                {
                                    ExpirePendingAlanaShieldAttentionAllUnits();
                                    break;
                                }
                            }
                        }
                        ExpirePendingAlanaShieldAttentionAllUnits(exceptUnitId: uid);
                    }
                    if (!_unitBuffLedgers.TryGetValue(uid, out var map))
                    {
                        map = new LiveBuffMap();
                        _unitBuffLedgers[uid] = map;
                    }
                    if (unbound || map.BeforeUnboundMovement != null) TrackFirstSpawnBuffs(map, la, unbound);
                    // R2-M2: Track Firecracker 10150101 stack loss sequentially in effect application order (orderSeq)
                    // across ordinary 1040s, same-packet Atk+Buff, AND deferred 1096 flushes!
                    int pre1015 = map.CountBuffInstances(MonsterDiceModel.BuffIdFirecrackerAtkPlusOne_10150101);
                    map.ApplyOperation(la.BuffOp, la.BuffEntries, la.BuffCauseId);
                    int post1015 = map.CountBuffInstances(MonsterDiceModel.BuffIdFirecrackerAtkPlusOne_10150101);
                    if (post1015 < pre1015)
                    {
                        int lost1015 = pre1015 - post1015;
                        lock (_eventOrderLock)
                        {
                            if (_protocolLiveAtkByMonster.TryGetValue(uid, out var curAtk) && orderSeq >= curAtk.Seq)
                                _protocolLiveAtkByMonster[uid] = (Math.Max(0, curAtk.Value - lost1015), orderSeq);
                        }
                    }
                    if (la.Seq > prevBuffAttrSeq)
                    {
                        prevBuffAttrSeq = la.Seq;
                    }
                    if (la.BuffOp == 0 && (!_lastFullBuffOpSeqByUnit.TryGetValue(uid, out long prevFullSeq) || la.Seq > prevFullSeq))
                    {
                        _lastFullBuffOpSeqByUnit[uid] = la.Seq;
                    }
                    if (map.HasCompleteInventory &&
                        _buffOverflowPendingReseedByUnit.TryGetValue(uid, out long overflowSeq) &&
                        la.Seq > overflowSeq)
                    {
                        _buffOverflowPendingReseedByUnit.Remove(uid);
                    }
                    if (map.WardenRevealedLatched && _memories.TryGetValue(uid, out var wMem))
                    {
                        wMem.WardenRevealedLatched = true;
                    }
                }
            }
            FlushCooldowns();
            // V13-R1-M10: If a turn/round boundary arrived AFTER the last buff op in this drain (e.g. P20 shield +
            // Bear mark followed by P21 ActionStart before Drain), expire any armed Alana latch before discarding boundaries!
            if (prevBuffAttrSeq > 0)
            {
                for (int bi = 0; bi < _v13TurnOrRoundBoundarySeqsThisDrain.Count; bi++)
                {
                    if (_v13TurnOrRoundBoundarySeqsThisDrain[bi] > prevBuffAttrSeq)
                    {
                        ExpirePendingAlanaShieldAttentionAllUnits();
                        break;
                    }
                }
            }
        }

        private bool IsDemonstrablyForInferredReplacement(long unitId, bool hasHeroRef, WeakReference heroRef)
        {
            if (!hasHeroRef || heroRef == null) return false;
            object receiptTarget = heroRef.Target;
            if (receiptTarget == null) return false;
            if (!_inferredReplacementHeroRefByUnit.TryGetValue(unitId, out var replRef) || replRef == null) return false;
            object replTarget = replRef.Target;
            return replTarget != null && ReferenceEquals(receiptTarget, replTarget);
        }

        private void DrainOverflowAttrBucketsLocked()
        {
            // Caller MUST hold _eventOrderLock.
            foreach (var bucket in _overflowAttrBuckets.Values)
            {
                if (bucket.HasHpTransform)
                {
                    _drainAttrsBuf.Add(new LiveAttrEvent
                    {
                        Seq = bucket.HpTransformSeq,
                        OrderSeq = bucket.HpTransformOrderSeq,
                        BaselineCutoffSeq = bucket.HpTransformCutoffSeq > 0 ? bucket.HpTransformCutoffSeq : bucket.HpTransformSeq,
                        FromDeferredEffect = bucket.HpTransformFromDeferred,
                        UnitId = bucket.UnitId,
                        HasHp = true,
                        HasClampedHpTransform = true,
                        HpTransform = bucket.HpTransform,
                        ObservedHeroRefAtReceipt = bucket.HpTransformHeroRef,
                        HasObservedHeroRefAtReceipt = bucket.HasHpTransformHeroRef,
                        MatchRoomId = bucket.MatchRoomId,
                        MatchStartTime = bucket.MatchStartTime,
                        MatchGeneration = bucket.MatchGeneration,
                        SnapshotEpoch = bucket.SnapshotEpoch,
                        UnitIncarnationEpoch = bucket.UnitIncarnationEpoch
                    });
                }
                if (bucket.HasGold)
                {
                    _drainAttrsBuf.Add(new LiveAttrEvent
                    {
                        Seq = bucket.GoldSeq,
                        OrderSeq = bucket.GoldOrderSeq,
                        BaselineCutoffSeq = bucket.GoldSeq,
                        FromDeferredEffect = bucket.GoldFromDeferred,
                        UnitId = bucket.UnitId,
                        HasGold = true,
                        CurrGold = bucket.CurrGold,
                        ChangeGold = bucket.ChangeGold,
                        ObservedHeroRefAtReceipt = bucket.GoldHeroRef,
                        HasObservedHeroRefAtReceipt = bucket.HasGoldHeroRef,
                        MatchRoomId = bucket.MatchRoomId,
                        MatchStartTime = bucket.MatchStartTime,
                        MatchGeneration = bucket.MatchGeneration
                    });
                }
                if (bucket.HasCrimeNum)
                {
                    _drainAttrsBuf.Add(new LiveAttrEvent
                    {
                        Seq = bucket.CrimeSeq,
                        OrderSeq = bucket.CrimeOrderSeq,
                        BaselineCutoffSeq = bucket.CrimeSeq,
                        FromDeferredEffect = bucket.CrimeFromDeferred,
                        UnitId = bucket.UnitId,
                        HasCrimeNum = true,
                        CrimeNum = bucket.CrimeNum,
                        ObservedHeroRefAtReceipt = bucket.CrimeHeroRef,
                        HasObservedHeroRefAtReceipt = bucket.HasCrimeHeroRef,
                        MatchRoomId = bucket.MatchRoomId,
                        MatchStartTime = bucket.MatchStartTime,
                        MatchGeneration = bucket.MatchGeneration
                    });
                }
                if (bucket.HasMarkNum)
                {
                    _drainAttrsBuf.Add(new LiveAttrEvent
                    {
                        Seq = bucket.MarkSeq,
                        OrderSeq = bucket.MarkOrderSeq,
                        BaselineCutoffSeq = bucket.MarkSeq,
                        FromDeferredEffect = bucket.MarkFromDeferred,
                        UnitId = bucket.UnitId,
                        HasMarkNum = true,
                        MarkNum = bucket.MarkNum,
                        ObservedHeroRefAtReceipt = bucket.MarkHeroRef,
                        HasObservedHeroRefAtReceipt = bucket.HasMarkHeroRef,
                        MatchRoomId = bucket.MatchRoomId,
                        MatchStartTime = bucket.MatchStartTime,
                        MatchGeneration = bucket.MatchGeneration
                    });
                }
                if (bucket.HasCd)
                {
                    _drainAttrsBuf.Add(new LiveAttrEvent
                    {
                        Seq = bucket.CdSeq,
                        OrderSeq = bucket.CdOrderSeq,
                        BaselineCutoffSeq = bucket.CdSeq,
                        FromDeferredEffect = bucket.CdFromDeferred,
                        UnitId = bucket.UnitId,
                        HasCd = true,
                        CurrCd = bucket.CurrCd,
                        ObservedHeroRefAtReceipt = bucket.CdHeroRef,
                        HasObservedHeroRefAtReceipt = bucket.HasCdHeroRef,
                        MatchRoomId = bucket.MatchRoomId,
                        MatchStartTime = bucket.MatchStartTime,
                        MatchGeneration = bucket.MatchGeneration
                    });
                }
                if (bucket.HasNotSelect)
                {
                    _drainAttrsBuf.Add(new LiveAttrEvent
                    {
                        Seq = bucket.NotSelectSeq,
                        OrderSeq = bucket.NotSelectOrderSeq,
                        BaselineCutoffSeq = bucket.NotSelectSeq,
                        FromDeferredEffect = bucket.NotSelectFromDeferred,
                        UnitId = bucket.UnitId,
                        HasNotSelect = true,
                        NotSelect = bucket.NotSelect,
                        ObservedHeroRefAtReceipt = bucket.NotSelectHeroRef,
                        HasObservedHeroRefAtReceipt = bucket.HasNotSelectHeroRef,
                        MatchRoomId = bucket.MatchRoomId,
                        MatchStartTime = bucket.MatchStartTime,
                        MatchGeneration = bucket.MatchGeneration
                    });
                }
                if (bucket.HasAddMove)
                {
                    _drainAttrsBuf.Add(new LiveAttrEvent
                    {
                        Seq = bucket.AddMoveSeq,
                        OrderSeq = bucket.AddMoveOrderSeq,
                        BaselineCutoffSeq = bucket.AddMoveSeq,
                        FromDeferredEffect = bucket.AddMoveFromDeferred,
                        UnitId = bucket.UnitId,
                        HasAddMove = true,
                        CurrAddMove = bucket.CurrAddMove,
                        CurrDecMove = bucket.CurrDecMove,
                        AddMoveCauseId = bucket.AddMoveCauseId,
                        AddMoveOverflowed = bucket.AddMoveOverflowed,
                        ObservedHeroRefAtReceipt = bucket.AddMoveHeroRef,
                        HasObservedHeroRefAtReceipt = bucket.HasAddMoveHeroRef,
                        MatchRoomId = bucket.MatchRoomId,
                        MatchStartTime = bucket.MatchStartTime,
                        MatchGeneration = bucket.MatchGeneration
                    });
                }
                if (bucket.HasBuffOverflow)
                {
                    _drainBuffOverflowsBuf.Add((
                        bucket.UnitId,
                        bucket.BuffOverflowSeq,
                        bucket.MatchRoomId,
                        bucket.MatchStartTime,
                        bucket.MatchGeneration,
                        bucket.BuffOverflowHeroRef,
                        bucket.HasBuffOverflowHeroRef));
                }
            }
            _overflowAttrBuckets.Clear();
        }

        private void RecordBossUnitPhase(long unitId, bool isAwake, long seq)
        {
            if (unitId <= 0 || seq <= 0) return;
            if (_bossPhaseByUnit.TryGetValue(unitId, out var prev) && seq < prev.Seq) return;
            _bossPhaseByUnit[unitId] = (isAwake, seq);
        }

        private void RecordBossGlobalPhase(bool isAwake, long seq)
        {
            if (seq <= 0) return;
            if (!_hasPveBossGlobalPhase || seq >= _pveBossGlobalPhaseSeq)
            {
                _hasPveBossGlobalPhase = true;
                _pveBossGlobalAwake = isAwake;
                _pveBossGlobalPhaseSeq = seq;
            }
            if (_bossPhaseByUnit.Count > 0)
            {
                var keys = new List<long>(_bossPhaseByUnit.Keys);
                for (int i = 0; i < keys.Count; i++)
                {
                    long uid = keys[i];
                    if (_bossPhaseByUnit[uid].Seq <= seq)
                    {
                        _bossPhaseByUnit[uid] = (isAwake, seq);
                    }
                }
            }
            foreach (var kv in _memories)
            {
                if (kv.Value != null && kv.Value.LastHeroId == 1004)
                {
                    RecordBossUnitPhase(kv.Key, isAwake, seq);
                }
            }
        }

        private bool IsBossKnownSleeping(long unitId)
        {
            if (_bossPhaseByUnit.TryGetValue(unitId, out var uPhase))
            {
                if (_hasPveBossGlobalPhase && _pveBossGlobalPhaseSeq > uPhase.Seq)
                    return !_pveBossGlobalAwake;
                return !uPhase.IsAwake;
            }
            return _hasPveBossGlobalPhase && !_pveBossGlobalAwake;
        }

        private bool IsBossKnownAwake(long unitId)
        {
            if (_bossPhaseByUnit.TryGetValue(unitId, out var uPhase))
            {
                if (_hasPveBossGlobalPhase && _pveBossGlobalPhaseSeq > uPhase.Seq)
                    return _pveBossGlobalAwake;
                return uPhase.IsAwake;
            }
            return _hasPveBossGlobalPhase && _pveBossGlobalAwake;
        }

        private void ApplyDrainedBossPhaseEvents()
        {
            if (_drainBossPhaseBuf.Count > 1)
            {
                _drainBossPhaseBuf.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            }
            for (int i = 0; i < _drainBossPhaseBuf.Count; i++)
            {
                var bp = _drainBossPhaseBuf[i];
                if (!IsMatchingEventStamp(bp.MatchRoomId, bp.MatchStartTime, bp.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(bp.MatchRoomId, bp.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchBossPhases, bp);
                    continue;
                }
                if (_lastExplicitFullSnapshotResetSeq > 0 && bp.Seq <= _lastExplicitFullSnapshotResetSeq) continue;
                if (bp.IsMapWideWake)
                {
                    RecordBossGlobalPhase(isAwake: true, bp.Seq);
                    _appliedStateRevision++;
                }
                else if (bp.UnitId > 0)
                {
                    if (_incarnationGate.IsSupersededByClosure(bp.UnitId, bp.Seq)) continue;
                    RecordBossUnitPhase(bp.UnitId, isAwake: !bp.IsSleep, bp.Seq);
                    _appliedStateRevision++;
                }
            }
            _drainBossPhaseBuf.Clear();
        }



        private struct PendingUnitCombat
        {
            public long EventSeq;
            public long CombatOrderSeq;
            public bool IsAttacker;
            public int LandId;
            public long OpponentId;
            public bool? OpponentHadProblemStudent;
            public bool? OpponentHadMandarinDuck;
            public long ActiveActor;
            public long ActionStartSeqAtEvent;
            public long PublishedActorAtEvent;
            public int PublishedTurnSequenceAtEvent;
            public int PublishedRoundAtEvent;
            public int DiceSeqAtEvent;
            public long PlaceSeqAtEvent;
            public int BoundTurnSequence;
            public int CreatedMoveSeq;
            public int CreatedLandId;
            public int Round;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int LayoutGeneration;
            public bool BossLockEvaluated;
        }

        private struct PendingThiefSteal
        {
            public long EventSeq;
            public long VictimId;
            public int LandId;
            public long ActiveActor;
            public long ActionStartSeqAtEvent;
            public long PublishedActorAtEvent;
            public int PublishedTurnSequenceAtEvent;
            public int PublishedRoundAtEvent;
            public int DiceSeqAtEvent;
            public long PlaceSeqAtEvent;
            public int BoundTurnSequence;
            public int CreatedMoveSeq;
            public int CreatedLandId;
            public int Round;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int LayoutGeneration;
        }

        private EventTurnMatch MatchEventTurn(
            long curActorId,
            long unitId,
            int curTurnSeq,
            long activeActorAtEvent,
            long publishedActorAtEvent,
            int publishedTurnSeqAtEvent,
            int publishedRoundAtEvent,
            int diceSeqAtEvent,
            int eventRound,
            ref int boundTurnSeq,
            long actionStartSeqAtEvent = 0)
        {
            // Check already-bound turns FIRST so a fight bound to a provisional next-round turn stays
            // matched across the Room.Round tick (e.g. 7 -> 8 while B remains on the same turnSeq).
            if (boundTurnSeq >= 0)
            {
                return (curActorId == unitId && boundTurnSeq == curTurnSeq)
                    ? EventTurnMatch.Matched
                    : EventTurnMatch.Superseded;
            }

            // R10-H3: If combat was explicitly bound to a sequenced 1026 ActionStart, enforce exact action-start
            // matching (handles multi-turn bursts before poll AND rejects fights from superseded 1026s!).
            if (actionStartSeqAtEvent > 0 && _lastAcceptedActionStartSeq > 0)
            {
                if (actionStartSeqAtEvent < _lastAcceptedActionStartSeq)
                    return EventTurnMatch.Superseded;
                if (actionStartSeqAtEvent == _lastAcceptedActionStartSeq &&
                    curActorId == unitId &&
                    activeActorAtEvent == unitId)
                {
                    boundTurnSeq = curTurnSeq;
                    return EventTurnMatch.Matched;
                }
            }

            // Classify future-round events BEFORE treating a potentially stale live actor as final.
            int effectiveRound = _roundTracker.EffectiveRoundNumber;
            if (eventRound >= 0 && effectiveRound >= 0 && eventRound > effectiveRound)
            {
                return EventTurnMatch.Pending;
            }

            // If Room.Round had already ticked ahead of publishedRoundAtEvent while GetCurrentPlayer()
            // still temporarily reported the previous round's actor, treat that actor stamp as stale rather than rival.
            bool stalePrevRoundActor =
                eventRound >= 0 &&
                publishedRoundAtEvent >= 0 &&
                eventRound > publishedRoundAtEvent &&
                activeActorAtEvent != 0 &&
                activeActorAtEvent == publishedActorAtEvent;

            if (!stalePrevRoundActor && activeActorAtEvent != 0 && activeActorAtEvent != unitId)
                return EventTurnMatch.Superseded;

            if (eventRound >= 0 && effectiveRound >= 0 && eventRound < effectiveRound)
            {
                // Enforce strict 1-round lag ceiling and require positive provisional-turn evidence.
                if (eventRound != effectiveRound - 1)
                    return EventTurnMatch.Superseded;

                bool matchesCurrentProvisionalTurn =
                    curActorId == unitId &&
                    (_roundTracker.IsProvisionalNextRoundActive
                        ? (publishedTurnSeqAtEvent == curTurnSeq ||
                           (activeActorAtEvent == unitId && _currentTurnOwnerStartDiceSeq > 0 && diceSeqAtEvent >= _currentTurnOwnerStartDiceSeq))
                        : (publishedTurnSeqAtEvent == curTurnSeq && activeActorAtEvent == unitId));
                if (!matchesCurrentProvisionalTurn)
                    return EventTurnMatch.Superseded;
            }

            // Event fired 1 poll BEFORE ObserveTurnBoundary observed the actor switch to unitId: keep pending!
            if (curActorId != unitId)
            {
                if ((activeActorAtEvent == unitId || stalePrevRoundActor) && curTurnSeq == publishedTurnSeqAtEvent)
                    return EventTurnMatch.Pending;
                return EventTurnMatch.Superseded;
            }

            if (publishedActorAtEvent == unitId)
            {
                if (publishedTurnSeqAtEvent == curTurnSeq)
                {
                    boundTurnSeq = curTurnSeq;
                    return EventTurnMatch.Matched;
                }
                // Same-actor extra turn(s): handles 1, 2, or N extra rolls before polling AND unrelated
                // rolls by other owners afterwards, using the exact owner-specific roll start sequence!
                if (publishedTurnSeqAtEvent < curTurnSeq &&
                    activeActorAtEvent == unitId &&
                    _currentTurnOwnerStartDiceSeq > 0 &&
                    diceSeqAtEvent >= _currentTurnOwnerStartDiceSeq)
                {
                    boundTurnSeq = curTurnSeq;
                    return EventTurnMatch.Matched;
                }
                return EventTurnMatch.Superseded;
            }

            // Actor switch (A -> unitId): require explicit live-actor confirmation (or proven stale-previous-round actor
            // on the exact arrived round) so an event with unknown live actor (0) can never hijack the next defender.
            bool actorConfirmed = activeActorAtEvent == unitId ||
                                  (stalePrevRoundActor && eventRound >= 0 && eventRound == effectiveRound);
            if (actorConfirmed &&
                (curTurnSeq == publishedTurnSeqAtEvent + 1 ||
                 (curTurnSeq > publishedTurnSeqAtEvent && _currentTurnOwnerStartDiceSeq > 0 && diceSeqAtEvent >= _currentTurnOwnerStartDiceSeq)))
            {
                boundTurnSeq = curTurnSeq;
                return EventTurnMatch.Matched;
            }

            return EventTurnMatch.Superseded;
        }

        private bool IsRecentlyRetiredMonster(long monsterId, double nowSec)
        {
            if (!_retiredMonsterSec.TryGetValue(monsterId, out double retiredAt)) return false;
            if ((nowSec - retiredAt) <= RetiredMonsterGraceSec) return true;
            _retiredMonsterSec.Remove(monsterId);
            return false;
        }


        private void DrainEventQueues()
        {
            const int MaxPendingCombatPerMonster = 16;
            double nowSec = MonotonicSeconds();
            int curLayoutGen = AtomicRead(ref _layoutGeneration);

            for (int i = _recentExactDisplacements.Count - 1; i >= 0; i--)
            {
                if ((nowSec - _recentExactDisplacements[i].TimestampSec) > 2.5)
                    _recentExactDisplacements.RemoveAt(i);
            }

            // Skill casts were already detached atomically under _eventOrderLock at seqWatermark and applied
            // to _skillCooldownTracker; recheck _lastFullSnapshotResetSeq before forwarding to _recentSkills (R2-M6)!
            long dispSkillCutoff = _lastFullSnapshotResetSeq;
            for (int ski = 0; ski < _pendingDisplacementSkillCastsBuf.Count; ski++)
            {
                var sk = _pendingDisplacementSkillCastsBuf[ski];
                if (sk == null) continue;
                if (dispSkillCutoff > 0 && sk.EventSeq > 0 && sk.EventSeq <= dispSkillCutoff) continue;
                if (sk.LayoutGeneration == curLayoutGen)
                {
                    // Reject known non-displacement skills (SkillId > 0 not matching 109/128/306 active skills)
                    // from matching receipts as wildcards, use event timestamps, and correlate ALL victims of one cast!
                    SkillMoveKind skKind = IdentifyDisplacementSkill(sk.SkillId, sk.CasterPlayerId, Array.Empty<BattlePlayerData>(), allowCasterHeroFallback: false);
                    bool knownNonDisplacement = sk.SkillId > 0 && skKind == SkillMoveKind.None;
                    if (!knownNonDisplacement)
                    {
                        for (int ri = _recentExactDisplacements.Count - 1; ri >= 0; ri--)
                        {
                            var r = _recentExactDisplacements[ri];
                            // Tight 1.0s same-cast receipt window prevents grouping victims from two distinct nearby casts.
                            if (Math.Abs(sk.TimestampSec - r.TimestampSec) > 1.0) continue;
                            if (sk.AppliedMonsterIds.Contains(r.MonsterId)) continue;
                            bool kindMatch = sk.SkillId <= 0 || skKind == r.Kind;
                            bool casterMatch = sk.SkillId <= 0
                                ? (sk.CasterPlayerId > 0 && r.CasterPlayerId > 0 && sk.CasterPlayerId == r.CasterPlayerId)
                                : (sk.CasterPlayerId == 0 || r.CasterPlayerId == 0 || sk.CasterPlayerId == r.CasterPlayerId);
                            if (kindMatch && casterMatch)
                            {
                                sk.AppliedMonsterIds.Add(r.MonsterId);
                                _recentExactDisplacements.RemoveAt(ri);
                            }
                        }
                    }
                    _recentSkills.Add(sk);
                }
            }
            _pendingDisplacementSkillCastsBuf.Clear();
            for (int i = _recentSkills.Count - 1; i >= 0; i--)
            {
                if (_recentSkills[i].LayoutGeneration != curLayoutGen || (nowSec - _recentSkills[i].TimestampSec) > 2.5)
                {
                    _recentSkills.RemoveAt(i);
                }
            }

            DrainPlaceQueue();

            int GetMoveSeq(long unitId)
            {
                return _memories.TryGetValue(unitId, out var m) ? m.MoveSequence : -1;
            }
            int GetLastLand(long unitId)
            {
                return _memories.TryGetValue(unitId, out var m) ? m.LastLandId : -1;
            }

            void AddCombat(long unitId, PendingUnitCombat entry)
            {
                if (unitId == 0 || IsRecentlyRetiredMonster(unitId, nowSec)) return;
                if (!_pendingCombatByMonster.TryGetValue(unitId, out var list))
                {
                    list = new List<PendingUnitCombat>(2);
                    _pendingCombatByMonster[unitId] = list;
                }
                if (list.Count >= MaxPendingCombatPerMonster) list.RemoveAt(0);
                list.Add(entry);
            }

            // Ensure any combats queued after ObserveTurnBoundary pass through unified attr/buff-ordered mark resolution!
            bool hasPendingRawCombats;
            lock (_eventOrderLock)
            {
                hasPendingRawCombats = _combatQueue.Count > 0;
            }
            if (hasPendingRawCombats)
            {
                DrainLiveAttrAndRelocationQueues();
            }

            _drainCombatsBuf.Clear();
            _drainStealsBuf.Clear();
            for (int mi = 0; mi < _markResolvedCombatsBuf.Count; mi++)
            {
                _drainCombatsBuf.Add(_markResolvedCombatsBuf[mi]);
            }
            _markResolvedCombatsBuf.Clear();
            lock (_eventOrderLock)
            {
                while (_thiefStealQueue.Count > 0) _drainStealsBuf.Add(_thiefStealQueue.Dequeue());
            }

            for (int ci = 0; ci < _drainCombatsBuf.Count; ci++)
            {
                var c = _drainCombatsBuf[ci];
                if (!IsMatchingEventStamp(c.MatchRoomId, c.MatchStartTime, c.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(c.MatchRoomId, c.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchCombats, c);
                    continue;
                }
                if (_lastFullSnapshotResetSeq > 0 && c.EventSeq <= _lastFullSnapshotResetSeq) continue;
                if (c.AttackerId != 0 && !_incarnationGate.IsSupersededByClosure(c.AttackerId, c.EventSeq))
                    AddCombat(c.AttackerId, new PendingUnitCombat
                    {
                        EventSeq = c.EventSeq,
                        CombatOrderSeq = c.CombatOrderSeq,
                        IsAttacker = true,
                        LandId = c.AttackerLandId,
                        OpponentId = c.DefenderId,
                        OpponentHadProblemStudent = c.DefenderHadProblemStudent,
                        OpponentHadMandarinDuck = c.DefenderHadMandarinDuck,
                        ActiveActor = c.ActiveActorAtEvent,
                        ActionStartSeqAtEvent = c.ActionStartSeqAtEvent,
                        PublishedActorAtEvent = c.PublishedActorAtEvent,
                        PublishedTurnSequenceAtEvent = c.PublishedTurnSequenceAtEvent,
                        PublishedRoundAtEvent = c.PublishedRoundAtEvent,
                        DiceSeqAtEvent = c.DiceSeqAtEvent,
                        PlaceSeqAtEvent = c.PlaceSeqAtEvent,
                        BoundTurnSequence = -1,
                        CreatedMoveSeq = GetMoveSeq(c.AttackerId),
                        CreatedLandId = GetLastLand(c.AttackerId),
                        Round = c.Round,
                        MatchRoomId = c.MatchRoomId,
                        MatchStartTime = c.MatchStartTime,
                        MatchGeneration = c.MatchGeneration,
                        LayoutGeneration = c.LayoutGeneration
                    });
                if (c.DefenderId != 0 && !_incarnationGate.IsSupersededByClosure(c.DefenderId, c.EventSeq))
                    AddCombat(c.DefenderId, new PendingUnitCombat
                    {
                        EventSeq = c.EventSeq,
                        CombatOrderSeq = c.CombatOrderSeq,
                        IsAttacker = false,
                        LandId = c.DefenderLandId,
                        OpponentId = c.AttackerId,
                        OpponentHadProblemStudent = c.AttackerHadProblemStudent,
                        OpponentHadMandarinDuck = c.AttackerHadMandarinDuck,
                        ActiveActor = c.ActiveActorAtEvent,
                        ActionStartSeqAtEvent = c.ActionStartSeqAtEvent,
                        PublishedActorAtEvent = c.PublishedActorAtEvent,
                        PublishedTurnSequenceAtEvent = c.PublishedTurnSequenceAtEvent,
                        PublishedRoundAtEvent = c.PublishedRoundAtEvent,
                        DiceSeqAtEvent = c.DiceSeqAtEvent,
                        PlaceSeqAtEvent = c.PlaceSeqAtEvent,
                        BoundTurnSequence = -1,
                        CreatedMoveSeq = GetMoveSeq(c.DefenderId),
                        CreatedLandId = GetLastLand(c.DefenderId),
                        Round = c.Round,
                        MatchRoomId = c.MatchRoomId,
                        MatchStartTime = c.MatchStartTime,
                        MatchGeneration = c.MatchGeneration,
                        LayoutGeneration = c.LayoutGeneration
                    });
            }

            for (int si = 0; si < _drainStealsBuf.Count; si++)
            {
                var ts = _drainStealsBuf[si];
                if (!IsMatchingEventStamp(ts.MatchRoomId, ts.MatchStartTime, ts.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(ts.MatchRoomId, ts.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchSteals, ts);
                    continue;
                }
                if (_lastFullSnapshotResetSeq > 0 && ts.EventSeq <= _lastFullSnapshotResetSeq) continue;
                if (ts.ThiefId != 0 && !_incarnationGate.IsSupersededByClosure(ts.ThiefId, ts.EventSeq) && !IsRecentlyRetiredMonster(ts.ThiefId, nowSec))
                {
                    if (!_pendingStealByMonster.TryGetValue(ts.ThiefId, out var sList))
                    {
                        sList = new List<PendingThiefSteal>(2);
                        _pendingStealByMonster[ts.ThiefId] = sList;
                    }
                    if (sList.Count >= MaxPendingCombatPerMonster) sList.RemoveAt(0);
                    sList.Add(new PendingThiefSteal
                    {
                        EventSeq = ts.EventSeq,
                        VictimId = ts.VictimId,
                        LandId = ts.LandId,
                        ActiveActor = ts.ActiveActorAtEvent,
                        ActionStartSeqAtEvent = ts.ActionStartSeqAtEvent,
                        PublishedActorAtEvent = ts.PublishedActorAtEvent,
                        PublishedTurnSequenceAtEvent = ts.PublishedTurnSequenceAtEvent,
                        PublishedRoundAtEvent = ts.PublishedRoundAtEvent,
                        DiceSeqAtEvent = ts.DiceSeqAtEvent,
                        PlaceSeqAtEvent = ts.PlaceSeqAtEvent,
                        BoundTurnSequence = -1,
                        CreatedMoveSeq = GetMoveSeq(ts.ThiefId),
                        CreatedLandId = GetLastLand(ts.ThiefId),
                        Round = ts.Round,
                        MatchRoomId = ts.MatchRoomId,
                        MatchStartTime = ts.MatchStartTime,
                        MatchGeneration = ts.MatchGeneration,
                        LayoutGeneration = ts.LayoutGeneration
                    });
                }
            }
            _drainCombatsBuf.Clear();
            _drainStealsBuf.Clear();
        }

    }
}
