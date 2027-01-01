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
        public bool HasPendingMapLayoutTransition => _pendingMapLayoutTransition;
        public int CurrentMapTransitionVersion => AtomicRead(ref _mapIndexTransitionVersion);

        public bool IsLandManagerInstanceReplaced(LandManager manager)
        {
            if (manager == null) return false;
            if (_lastCapturedLandManager != null && !ReferenceEquals(_lastCapturedLandManager, manager))
            {
                return true;
            }
            if (_lastCapturedNodeDict != null && manager.NodeDict != null && !ReferenceEquals(_lastCapturedNodeDict, manager.NodeDict))
            {
                return true;
            }
            return false;
        }

        public bool IsAwaitingMapLayoutReplacement(LandManager manager)
        {
            if (!_pendingMapLayoutTransition) return false;
            return !IsLandManagerInstanceReplaced(manager);
        }

        public bool ShouldForceTopologyReplaced(LandManager manager, int capturedTransitionVersion = -1)
        {
            _ = capturedTransitionVersion;
            // Require POSITIVE replacement evidence (replaced LandManager or NodeDict instance) rather than
            // blindly forcing topology replacement on the still-live old board after a timeout!
            return IsLandManagerInstanceReplaced(manager);
        }

        // Called on the main thread before detaching the drain queues, under _eventOrderLock.
        private void PruneMapTransitionHistoryLocked()
        {
            if (_mapTransitionTargetHistoryByVersion.Count <= 1 && _canceledMapTransitionVersions.Count == 0) return;
            var keep = new HashSet<int>(_pendingMapTransitionTargetByVersion.Keys)
            {
                _mapIndexTransitionVersion, _ackedMapIndexTransitionVersion, _pendingSnapshotDelayedSite250001TransitionVer
            };
            foreach (var rel in _relocationQueue) keep.Add(rel.MapTransitionVersion);
            foreach (var rel in _heldTransitionRelocations) keep.Add(rel.MapTransitionVersion);
            foreach (var move in _skillMoveQueue) keep.Add(move.MapTransitionVersion);
            foreach (var move in _heldTransitionSkillMoves) keep.Add(move.MapTransitionVersion);
            foreach (var place in _heldTransitionPlaces) keep.Add(place.MapTransitionVersion);
            lock (_placeQueueLock)
            {
                foreach (var place in _placeQueue) keep.Add(place.MapTransitionVersion);
            }
            foreach (var bundle in _skillMoveBundles.ActiveBundles) keep.Add(bundle.MapTransitionVersion);
            foreach (var watch in _activeSkillMoveWatches)
            {
                keep.Add(watch.MapTransitionVersion);
                foreach (var stamp in watch.ConsumedStampsByLand.Values) keep.Add(stamp.MapTransitionVersion);
            }
            foreach (var bucket in _delayedSite250001Buckets)
                foreach (var delta in bucket.LatestDeltaByNode.Values)
                    if (delta.DuringTransition) keep.Add(delta.TransitionVersion);

            var obsolete = new List<int>();
            foreach (int version in _mapTransitionTargetHistoryByVersion.Keys)
                if (!keep.Contains(version)) obsolete.Add(version);
            foreach (int version in obsolete)
            {
                _mapTransitionTargetHistoryByVersion.Remove(version);
                _canceledMapTransitionVersions.Remove(version);
            }
        }

        private void ResetReplayMapLocked(int snapshotMap, int snapshotVersion)
        {
            _capturedMapIndex = -1;
            _advertisedMapIndex = snapshotMap;
            _replayBoardAckPending = true;
            _ackedTransitionSourceLayoutGen = _ackedTransitionTargetLayoutGen = -1;
            // The version was sampled under this same lock at snapshot receipt. Never
            // acknowledge a later 1086 or discard the manager needed to detect its replacement.
            if (snapshotVersion >= 0 && snapshotVersion < _mapIndexTransitionVersion)
            {
                var stale = new List<int>();
                foreach (int version in _mapTransitionTargetHistoryByVersion.Keys)
                    if (version <= snapshotVersion) stale.Add(version);
                foreach (int version in stale)
                {
                    _pendingMapTransitionTargetByVersion.Remove(version);
                    _mapTransitionTargetHistoryByVersion.Remove(version);
                    _canceledMapTransitionVersions.Remove(version);
                }
                _ackedMapIndexTransitionVersion = Math.Max(_ackedMapIndexTransitionVersion, snapshotVersion);
                _prevAckedTransitionVersion = _ackedMapIndexTransitionVersion;
                return;
            }
            _pendingTargetMapIndex = -1;
            _pendingMapLayoutTransition = false;
            _pendingMapTransitionTargetByVersion.Clear();
            _mapTransitionTargetHistoryByVersion.Clear();
            _canceledMapTransitionVersions.Clear();
            _ackedMapIndexTransitionVersion = Interlocked.Increment(ref _mapIndexTransitionVersion);
            _prevAckedTransitionVersion = _ackedMapIndexTransitionVersion;
            // Only interactive jumps also invalidate the controller's cached board.
            if (snapshotVersion < 0)
            {
                _lastCapturedLandManager = null;
                _lastCapturedNodeDict = null;
            }
        }

        public void MarkMapLayoutCaptured(LandManager manager, int capturedTransitionVersion = -1, bool boardReplaced = false)
        {
            int liveMapIdx = boardReplaced ? TryReadCurrentMapIndex() : -1;
            lock (_eventOrderLock)
            {
                if (capturedTransitionVersion >= 0 && capturedTransitionVersion < _ackedMapIndexTransitionVersion) return;
                _lastCapturedLandManager = manager;
                _lastCapturedNodeDict = manager != null ? manager.NodeDict : null;
                // Only acknowledge a pending 1086 transition on POSITIVE replacement evidence (initial capture,
                // topology change, or replaced LandManager/NodeDict instance) — never clearing held post-1086
                // events onto the still-live old board!
                if (boardReplaced || (_replayBoardAckPending && !_pendingMapLayoutTransition))
                {
                    _replayBoardAckPending = false;
                    int currentVer = AtomicRead(ref _mapIndexTransitionVersion);
                    int ackVer = capturedTransitionVersion >= 0 ? capturedTransitionVersion : currentVer;
                    bool coversLatestTransition = currentVer <= ackVer;

                    if (_pendingMapTransitionTargetByVersion.TryGetValue(ackVer, out int ackedTargetIdx) && ackedTargetIdx >= 0)
                    {
                        _capturedMapIndex = ackedTargetIdx;
                    }
                    else if (_mapTransitionTargetHistoryByVersion.TryGetValue(ackVer, out int histTargetIdx) && histTargetIdx >= 0)
                    {
                        _capturedMapIndex = histTargetIdx;
                    }
                    else if (coversLatestTransition && _pendingTargetMapIndex >= 0)
                    {
                        _capturedMapIndex = _pendingTargetMapIndex;
                    }
                    else if (_advertisedMapIndex >= 0)
                    {
                        _capturedMapIndex = _advertisedMapIndex;
                        _advertisedMapIndex = -1;
                    }
                    else if (_capturedMapIndex < 0 && liveMapIdx >= 0)
                    {
                        _capturedMapIndex = liveMapIdx;
                    }

                    if (_pendingMapTransitionTargetByVersion.Count > 0)
                    {
                        List<int> staleVersions = null;
                        foreach (int v in _pendingMapTransitionTargetByVersion.Keys)
                        {
                            if (v <= ackVer)
                            {
                                if (staleVersions == null) staleVersions = new List<int>(4);
                                staleVersions.Add(v);
                            }
                        }
                        if (staleVersions != null)
                        {
                            for (int i = 0; i < staleVersions.Count; i++)
                                _pendingMapTransitionTargetByVersion.Remove(staleVersions[i]);
                        }
                    }

                    if (ackVer > _ackedMapIndexTransitionVersion)
                    {
                        _prevAckedTransitionVersion = _ackedMapIndexTransitionVersion;
                        _ackedMapIndexTransitionVersion = ackVer;
                    }
                    if (coversLatestTransition)
                    {
                        _pendingTargetMapIndex = -1;
                        _pendingMapLayoutTransition = false;
                    }
                }
            }
        }

        public void AcknowledgeBoardValidatedUpTo(BoardGraph completeBoard, long placeSeq, int capturedTransitionVersion = -1)
        {
            if (completeBoard == null) return;
            int ackVer = capturedTransitionVersion >= 0 ? capturedTransitionVersion : _ackedMapIndexTransitionVersion;
            int curLayoutGen = AtomicRead(ref _layoutGeneration);
            // Flush held transition records ONLY when this exact transition version was positively acknowledged
            // and no newer 1086 transition is pending!
            if (!_pendingMapLayoutTransition && ackVer == _ackedMapIndexTransitionVersion &&
                (_heldTransitionPlaces.Count > 0 || _heldTransitionRelocations.Count > 0))
            {
                if (_heldTransitionPlaces.Count > 0)
                {
                    var remainingPlaces = new List<SkillDisplacementRecord>(_heldTransitionPlaces.Count);
                    for (int i = 0; i < _heldTransitionPlaces.Count; i++)
                    {
                        var hp = _heldTransitionPlaces[i];
                        if (hp.MapTransitionVersion > ackVer)
                        {
                            remainingPlaces.Add(hp);
                            continue;
                        }
                        if (hp.MapTransitionVersion == ackVer && hp.MapTransitionVersion > _prevAckedTransitionVersion &&
                            IsPlaceCompatibleWithBoard(hp, completeBoard))
                        {
                            hp.LayoutGeneration = curLayoutGen;
                            InsertPendingPlaceOrdered(hp);
                        }
                    }
                    _heldTransitionPlaces.Clear();
                    _heldTransitionPlaces.AddRange(remainingPlaces);
                }
                if (_heldTransitionRelocations.Count > 0)
                {
                    var remainingRelocs = new List<UnitRelocationEvent>(_heldTransitionRelocations.Count);
                    lock (_eventOrderLock)
                    {
                        for (int i = 0; i < _heldTransitionRelocations.Count; i++)
                        {
                            var hr = _heldTransitionRelocations[i];
                            if (hr.MapTransitionVersion > ackVer)
                            {
                                remainingRelocs.Add(hr);
                                continue;
                            }
                            if (hr.MapTransitionVersion == ackVer && hr.MapTransitionVersion > _prevAckedTransitionVersion &&
                                IsRelocationCompatibleWithBoard(hr, completeBoard))
                            {
                                hr.LayoutGeneration = curLayoutGen;
                                hr.NeedsLayoutValidation = true;
                                if (_relocationQueue.Count >= MaxQueuedEvents) _relocationQueue.Dequeue();
                                _relocationQueue.Enqueue(hr);
                            }
                        }
                    }
                    _heldTransitionRelocations.Clear();
                    _heldTransitionRelocations.AddRange(remainingRelocs);
                }
            }
            DrainPlaceQueue();
            int curBoardRev = Interlocked.Increment(ref _boardScanRevision);
            lock (_placeQueueLock)
            {
                _lastValidatedBoard = completeBoard;
                if (placeSeq > _validatedPlaceSeq) _validatedPlaceSeq = placeSeq;
            }
            ConfirmPendingSnapshotRoadblocksForBoard(curLayoutGen);

            foreach (var list in _pendingPlaceByMonster.Values)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var rec = list[i];
                    if (rec.LayoutGeneration != curLayoutGen || rec.PlaceSeq > placeSeq) continue;
                    rec.LastCheckedBoardRevision = curBoardRev;
                    bool compatible = IsPlaceCompatibleWithBoard(rec, completeBoard);
                    if (compatible)
                    {
                        rec.ValidatedForCurrentLayout = true;
                        rec.ObservedIncompatibleWithPreviousBoard = false;
                    }
                    else
                    {
                        rec.ValidatedForCurrentLayout = false;
                        rec.ObservedIncompatibleWithPreviousBoard = true;
                    }
                }
            }
        }

        private static bool AreNodeAndFacingCompatibleWithBoard(int landId, int backLandId, int[] frontNodeIds, BoardGraph board)
        {
            if (board == null || !board.Contains(landId)) return false;
            // BackLandId may be non-adjacent (e.g. after teleport/displacement), so verify node membership only.
            if (backLandId >= 0 && !board.Contains(backLandId)) return false;
            // Supplied FrontNodeIds represent outgoing exits from landId: verify outgoing adjacency.
            if (frontNodeIds != null && frontNodeIds.Length > 0)
            {
                for (int i = 0; i < frontNodeIds.Length; i++)
                {
                    int fid = frontNodeIds[i];
                    if (fid >= 0 && !board.IsValidNeighbor(landId, fid)) return false;
                }
            }
            return true;
        }

        private static bool IsRelocationCompatibleWithBoard(UnitRelocationEvent rel, BoardGraph board)
        {
            return AreNodeAndFacingCompatibleWithBoard(rel.LandId, rel.BackLandId, rel.FrontNodeIds, board);
        }

        private static bool IsPlaceCompatibleWithBoard(SkillDisplacementRecord rec, BoardGraph board)
        {
            return rec != null && AreNodeAndFacingCompatibleWithBoard(rec.NewLandId, rec.BackLandId, rec.FrontNodeIds, board);
        }

        private static bool IsPursuitCompatibleWithBoard(PendingPursuitRecord p, BoardGraph board)
        {
            return p != null && AreNodeAndFacingCompatibleWithBoard(p.LandId, p.BackLandId, p.FrontNodeIds, board);
        }

        private bool TryMigratePlaceAcrossLayoutChange(
            SkillDisplacementRecord rec,
            BoardGraph oldBoard,
            BoardGraph newBoard,
            long oldValidatedSeq,
            int newLayoutGen,
            long newBoardScanMaxSeq)
        {
            if (rec == null || newBoard == null) return false;
            if (!IsPlaceCompatibleWithBoard(rec, newBoard)) return false;
            _ = oldValidatedSeq;

            // Positive new-layout evidence ONLY: previously observed incompatible with oldBoard,
            // directly incompatible with oldBoard, OR received DURING this specific non-canceled pending 1086
            // transition bound to ONE (sourceLayoutGen -> targetLayoutGen) pair! Consume eligibility on adoption
            // so the same Place can NEVER migrate twice across a subsequent topology-only change!
            bool isCanceledVer = rec.DuringPendingTransition && IsCanceledMapTransitionVersion(rec.MapTransitionVersion);
            if (isCanceledVer) return false;
            bool receivedDuringThisTransition = rec.DuringPendingTransition &&
                                                _ackedTransitionSourceLayoutGen >= 0 &&
                                                rec.LayoutGeneration == _ackedTransitionSourceLayoutGen &&
                                                _ackedTransitionTargetLayoutGen == newLayoutGen &&
                                                rec.MapTransitionVersion > _prevAckedTransitionVersion &&
                                                rec.MapTransitionVersion == _ackedMapIndexTransitionVersion;
            bool positiveNewLayoutEvidence =
                rec.ObservedIncompatibleWithPreviousBoard ||
                (oldBoard != null && !IsPlaceCompatibleWithBoard(rec, oldBoard)) ||
                receivedDuringThisTransition;

            if (positiveNewLayoutEvidence)
            {
                rec.LayoutGeneration = newLayoutGen;
                rec.DuringPendingTransition = false;
                rec.ObservedIncompatibleWithPreviousBoard = false;
                rec.LastCheckedBoardRevision = AtomicRead(ref _boardScanRevision);
                rec.ValidatedForCurrentLayout = newBoardScanMaxSeq > 0 && rec.PlaceSeq <= newBoardScanMaxSeq;
                return true;
            }

            // Otherwise the record's tile IDs & facing exits existed on oldBoard: quarantine ambiguous overlapping IDs.
            return false;
        }



        /// <summary>
        /// Clears old-layout turn-start anchor and tile-scoped memory when the board topology switches mid-match,
        /// migrating ONLY records with positive new-layout evidence and quarantining old/ambiguous overlapping IDs.
        /// </summary>
        public void NotifyBoardTopologyChanged(BoardGraph newBoard = null, long newBoardScanMaxSeq = 0, int capturedTransitionVersion = -1)
        {
            int targetTransVer = capturedTransitionVersion >= 0 ? capturedTransitionVersion : _ackedMapIndexTransitionVersion;
            BoardGraph oldBoard;
            long oldValidatedSeq;
            int prevLayoutGen;
            int newLayoutGen;
            lock (_placeQueueLock)
            {
                oldBoard = _lastValidatedBoard;
                oldValidatedSeq = _validatedPlaceSeq;
                _lastOldLayoutValidatedSeq = oldValidatedSeq;
                _previousBoardBeforeTopologyChange = oldBoard;
                _lastValidatedBoard = newBoard;
                if (newBoard != null && newBoardScanMaxSeq > _validatedPlaceSeq)
                {
                    _validatedPlaceSeq = newBoardScanMaxSeq;
                }
                prevLayoutGen = AtomicRead(ref _layoutGeneration);
                newLayoutGen = Interlocked.Increment(ref _layoutGeneration);
            }

            _activeActorStartLandId = -1;
            _activeActorStartFromVisual = false;
            _activeActorLastSeenLandId = -1;
            _activeActorLastSeenFromVisual = false;
            _turnStartLayoutInvalidated = true;
            _recentSkills.Clear();
            _recentExactDisplacements.Clear();
            OnV12BoardTopologyChanged(newLayoutGen);

            // Snapshot pre-layout hero protocol tiles and drop old-layout pending relocations & walk timers so
            // overlapping tile IDs or old walk timestamps can NEVER validate or classify the replacement board!
            _preLayoutHeroProtoNodeId.Clear();
            foreach (var kv in _lastHeroProtoNodeId) _preLayoutHeroProtoNodeId[kv.Key] = kv.Value;
            _heroConfirmedOnCurrentLayout.Clear();
            _heroVisualConfirmedOnCurrentLayout.Clear();
            // Bind each acknowledged, non-canceled 1086 transition strictly ONCE to ONE (sourceGen -> targetGen) pair
            // so a subsequent topology-only B -> C change can NEVER rebind the old version or migrate a Place twice!
            bool canBindMigrationPair = newBoard != null &&
                                        targetTransVer > _prevAckedTransitionVersion &&
                                        targetTransVer == _ackedMapIndexTransitionVersion &&
                                        targetTransVer != _consumedMigrationTransitionVersion &&
                                        !IsCanceledMapTransitionVersion(targetTransVer);
            if (canBindMigrationPair)
            {
                _consumedMigrationTransitionVersion = targetTransVer;
                _ackedTransitionSourceLayoutGen = prevLayoutGen;
                _ackedTransitionTargetLayoutGen = newLayoutGen;
            }
            else
            {
                _ackedTransitionSourceLayoutGen = -1;
                _ackedTransitionTargetLayoutGen = -1;
            }
            _lastHeroVisualLandForArrival.Clear();
            _pendingLogicalRelocByUnit.Clear();
            _observedWalkSinceSnapshotIds.Clear();
            _lastWalkSeqByUnit.Clear();
            _lastWalkEventSecByUnit.Clear();
            // D3-H5: Carry destination-map 1096 bundles across their matching, acknowledged 1086 transition
            // instead of unconditionally discarding them on board adoption; invalidate affected fields if
            // an acknowledged destination bundle cannot be validated on the new board.
            if (canBindMigrationPair && newBoard != null && _skillMoveBundles.Count > 0)
            {
                _skillMoveBundles.RemoveWhere(b =>
                {
                    if (b == null) return true;
                    if (b.DuringPendingTransition &&
                        b.MapTransitionVersion == targetTransVer &&
                        !IsCanceledMapTransitionVersion(b.MapTransitionVersion))
                    {
                        if (AreLandIdsCompatibleWithBoard(b.OrderedLandIds, newBoard))
                        {
                            b.LayoutGeneration = newLayoutGen;
                            b.DuringPendingTransition = false;
                            return false;
                        }
                        InvalidateSkillMoveBundleEffects(b);
                    }
                    return true;
                });
            }
            else
            {
                _skillMoveBundles.Clear();
            }
            foreach (var hc in _confirmedHeroFields.Values)
            {
                hc.LandId = -1;
                // R3-M6: Invalidate cached Born tile ownership across board layout transitions!
                hc.BornLandId = -1;
                hc.HasBornLandId = false;
            }
            _pendingPursuitByMonster.Clear();
            _latestLogicalLandByUnit.Clear();
            _awaitingPostLayoutHeroConfirmation = newBoard != null;
            Interlocked.Increment(ref _boardScanRevision);

            // Validate and re-enqueue ONLY held transition-period relocations matching this exact captured transition
            // version in FIFO order (discarding older intermediate-map records and keeping newer transitions held!).
            if (_heldTransitionRelocations.Count > 0)
            {
                if (newBoard == null)
                {
                    _heldTransitionRelocations.Clear();
                }
                else
                {
                    var keepRelocs = new List<UnitRelocationEvent>(_heldTransitionRelocations.Count);
                    lock (_eventOrderLock)
                    {
                        for (int i = 0; i < _heldTransitionRelocations.Count; i++)
                        {
                            var hr = _heldTransitionRelocations[i];
                            if (hr.MapTransitionVersion > targetTransVer)
                            {
                                keepRelocs.Add(hr);
                                continue;
                            }
                            if (hr.MapTransitionVersion == targetTransVer && IsRelocationCompatibleWithBoard(hr, newBoard))
                            {
                                hr.LayoutGeneration = newLayoutGen;
                                hr.NeedsLayoutValidation = true;
                                if (_relocationQueue.Count >= MaxQueuedEvents) _relocationQueue.Dequeue();
                                _relocationQueue.Enqueue(hr);
                            }
                        }
                    }
                    _heldTransitionRelocations.Clear();
                    _heldTransitionRelocations.AddRange(keepRelocs);
                }
            }
            if (_heldTransitionPlaces.Count > 0)
            {
                if (newBoard == null)
                {
                    _heldTransitionPlaces.Clear();
                }
                else
                {
                    var keepPlaces = new List<SkillDisplacementRecord>(_heldTransitionPlaces.Count);
                    for (int i = 0; i < _heldTransitionPlaces.Count; i++)
                    {
                        var hp = _heldTransitionPlaces[i];
                        if (hp.MapTransitionVersion > targetTransVer)
                        {
                            keepPlaces.Add(hp);
                            continue;
                        }
                        if (hp.MapTransitionVersion == targetTransVer &&
                            hp.MapTransitionVersion > _prevAckedTransitionVersion &&
                            !IsCanceledMapTransitionVersion(targetTransVer) &&
                            IsPlaceCompatibleWithBoard(hp, newBoard))
                        {
                            hp.LayoutGeneration = newLayoutGen;
                            hp.DuringPendingTransition = false;
                            hp.ObservedIncompatibleWithPreviousBoard = false;
                            hp.LastCheckedBoardRevision = AtomicRead(ref _boardScanRevision);
                            hp.ValidatedForCurrentLayout = newBoardScanMaxSeq > 0 && hp.PlaceSeq <= newBoardScanMaxSeq;
                            InsertPendingPlaceOrdered(hp);
                        }
                    }
                    _heldTransitionPlaces.Clear();
                    _heldTransitionPlaces.AddRange(keepPlaces);
                }
            }
            if (_heldTransitionSkillMoves.Count > 0)
            {
                if (newBoard == null)
                {
                    _heldTransitionSkillMoves.Clear();
                }
                else
                {
                    var keepSkillMoves = new List<SkillMoveQueueRecord>(_heldTransitionSkillMoves.Count);
                    lock (_eventOrderLock)
                    {
                        for (int i = 0; i < _heldTransitionSkillMoves.Count; i++)
                        {
                            var hs = _heldTransitionSkillMoves[i];
                            if (hs.MapTransitionVersion > targetTransVer)
                            {
                                keepSkillMoves.Add(hs);
                                continue;
                            }
                            if (hs.MapTransitionVersion == targetTransVer &&
                                hs.MapTransitionVersion > _prevAckedTransitionVersion &&
                                !IsCanceledMapTransitionVersion(targetTransVer))
                            {
                                if (IsSkillMoveRecordCompatibleWithBoard(hs, newBoard))
                                {
                                    hs.LayoutGeneration = newLayoutGen;
                                    hs.DuringPendingTransition = false;
                                    if (_skillMoveQueue.Count >= MaxQueuedEvents) _skillMoveQueue.Dequeue();
                                    _skillMoveQueue.Enqueue(hs);
                                }
                                else
                                {
                                    InvalidateSkillMoveEntries(hs.EntriesByLand, hs.EventSeq);
                                }
                            }
                        }
                    }
                    _heldTransitionSkillMoves.Clear();
                    _heldTransitionSkillMoves.AddRange(keepSkillMoves);
                }
            }

            DrainPlaceQueue();
            if (newBoard == null)
            {
                _pendingPlaceByMonster.Clear();
            }
            else
            {
                List<long> emptyKeys = null;
                foreach (var kv in _pendingPlaceByMonster)
                {
                    var list = kv.Value;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        var rec = list[i];
                        if (rec.LayoutGeneration == newLayoutGen)
                        {
                            // Already produced under newLayoutGen (or migrated on drain): validate compatibility.
                            if (IsPlaceCompatibleWithBoard(rec, newBoard))
                            {
                                if (newBoardScanMaxSeq > 0 && rec.PlaceSeq <= newBoardScanMaxSeq)
                                    rec.ValidatedForCurrentLayout = true;
                            }
                            else
                            {
                                rec.ObservedIncompatibleWithPreviousBoard = true;
                                rec.ValidatedForCurrentLayout = false;
                            }
                        }
                        else if (!TryMigratePlaceAcrossLayoutChange(rec, oldBoard, newBoard, oldValidatedSeq, newLayoutGen, newBoardScanMaxSeq))
                        {
                            list.RemoveAt(i);
                        }
                    }
                    if (list.Count == 0)
                    {
                        if (emptyKeys == null) emptyKeys = new List<long>();
                        emptyKeys.Add(kv.Key);
                    }
                }
                if (emptyKeys != null)
                {
                    for (int i = 0; i < emptyKeys.Count; i++) _pendingPlaceByMonster.Remove(emptyKeys[i]);
                }
            }

            foreach (var mem in _memories.Values)
            {
                mem.LastLandId = -1;
                mem.LastVisualLandId = -1;
                mem.LastFromLandId = -1;
                mem.LastAppliedFacingEventSeq = 0;
                mem.ArrivedByNormalWalk = false;
                mem.AwaitingFreshSnapshotBaseline = false;
                mem.JustSpawnedOnFork = false;
                mem.JustFoughtOnFork = false;
                mem.CombatForkLandId = -1;
                mem.SkillMoveKind = SkillMoveKind.None;
                mem.SkillMoveFromHeuristic = false;
                mem.HeuristicSkillCast = null;
                mem.HeuristicClaims.Clear();
                mem.UnmatchedOffTurnMoveSeq = -1;
                mem.UnmatchedOffTurnFromLandId = -1;
                mem.UnmatchedOffTurnToLandId = -1;
                mem.SkillMoveLandId = -1;
                mem.SkillMovePushDirId = -1;
                mem.SkillMovePushFromId = -1;
                mem.ExplicitFrontNodeIds = null;
                mem.ExplicitFrontLandId = -1;
                mem.ExplicitFrontFromLandId = -1;
                mem.ExplicitFrontFromUpdateLand = false;
                mem.HasPendingExpectedFrom = false;
                mem.PendingExpectedCoversAll = false;
                mem.PendingExpectedVisualFromLandId = -1;
                mem.FacingOccurrenceEpoch++;
                mem.ArrowLoad.Reset();
            }
            _syncDirtyTracker.Clear();
        }



        public BoardGraph CaptureBoard(LandManager manager, out bool isComplete)
        {
            var nodes = new List<LandNodeSnapshot>();
            isComplete = false;
            if (manager == null || manager.NodeDict == null || manager.NodeDict.Count == 0)
                return new BoardGraph(nodes);

            bool complete = true;
            var presentNodeIds = new HashSet<int>();
            var activeNodeIds = new HashSet<int>();
            var liveLandObjs = new Dictionary<int, object>(manager.NodeDict.Count);
            foreach (var pair in manager.NodeDict)
            {
                var land = pair.Value;
                if (!UnityObject.IsAlive(land))
                {
                    complete = false;
                    continue;
                }

                bool disabled;
                try
                {
                    disabled = land.Disable;
                }
                catch
                {
                    complete = false;
                    continue;
                }

                Vector3 pos = Vector3.zero;
                try { pos = TransformService.GetPosition(UnityObject.GetTransform(land)); }
                catch
                {
                    if (!disabled)
                    {
                        complete = false;
                        continue;
                    }
                }

                if (disabled)
                {
                    if (pair.Key < 0) continue;
                    // Disabled placeholder tiles do not require neighbor metadata; record membership only.
                    presentNodeIds.Add(pair.Key);
                    nodes.Add(new LandNodeSnapshot(pair.Key, Array.Empty<int>(), true, pos.x, pos.y, pos.z));
                    continue;
                }

                if (pair.Key < 0)
                {
                    // R9-M10: Reject negative active tile IDs so live admission matches BoardGraph filtering.
                    complete = false;
                    continue;
                }

                int[] neighborIds;
                try
                {
                    var nodeInfo = land.GetNodeInfo();
                    if (nodeInfo == null || nodeInfo.neighborLandIds == null)
                    {
                        complete = false;
                        continue;
                    }
                    var raw = nodeInfo.neighborLandIds;
                    neighborIds = new int[raw.Count];
                    for (int i = 0; i < raw.Count; i++) neighborIds[i] = raw[i];
                }
                catch
                {
                    complete = false;
                    continue;
                }

                presentNodeIds.Add(pair.Key);
                activeNodeIds.Add(pair.Key);
                liveLandObjs[pair.Key] = land;
                nodes.Add(new LandNodeSnapshot(pair.Key, neighborIds, false, pos.x, pos.y, pos.z));
            }

            // Validate active-graph closure and reject degenerate graphs with no active-to-active edges:
            // require every active node's non-sentinel neighbor (>= 0) to exist in presentNodeIds,
            // and verify the constructed BoardGraph itself passes IsCompletePlayableBoard() before publishing!
            if (complete && activeNodeIds.Count >= 2)
            {
                for (int i = 0; i < nodes.Count; i++)
                {
                    var node = nodes[i];
                    if (node.Disabled) continue;
                    var nbs = node.NeighborIds;
                    for (int j = 0; j < nbs.Length; j++)
                    {
                        int nid = nbs[j];
                        if (nid >= 0 && !presentNodeIds.Contains(nid))
                        {
                            complete = false;
                            break;
                        }
                    }
                    if (!complete) break;
                }
            }

            var graph = new BoardGraph(nodes);
            isComplete = complete && graph.IsCompletePlayableBoard();
            if (isComplete)
            {
                _currentLayoutLandById.Clear();
                foreach (var kv in liveLandObjs) _currentLayoutLandById[kv.Key] = kv.Value;
            }
            return graph;
        }



        private bool IsCanceledMapTransitionVersion(int version)
        {
            lock (_eventOrderLock)
            {
                return _canceledMapTransitionVersions.Contains(version);
            }
        }

        private static bool AreLandIdsCompatibleWithBoard(IReadOnlyList<int> landIds, BoardGraph board)
        {
            if (board == null) return false;
            if (landIds == null || landIds.Count == 0) return true;
            for (int i = 0; i < landIds.Count; i++)
            {
                if (landIds[i] < 0 || !board.Contains(landIds[i])) return false;
            }
            return true;
        }

        private static bool IsSkillMoveRecordCompatibleWithBoard(SkillMoveQueueRecord sm, BoardGraph board)
        {
            if (board == null) return false;
            if (sm.EntriesByLand == null || sm.EntriesByLand.Count == 0) return sm.HasNonEmptyEffectMap;
            for (int i = 0; i < sm.EntriesByLand.Count; i++)
            {
                int lid = sm.EntriesByLand[i].LandId;
                if (lid < 0 || !board.Contains(lid)) return false;
            }
            return true;
        }

        private void InvalidateSkillMoveBundleEffects(SkillMoveBundle<List<UpdateHeroAttrS2C>> bundle)
        {
            if (bundle == null || bundle.RemainingByLandId.Count == 0) return;
            foreach (var kv in bundle.RemainingByLandId)
            {
                InvalidateUpdateHeroAttrList(kv.Value, bundle.BundleSeq);
            }
        }

        private void InvalidateSkillMoveEntries(List<(int LandId, List<UpdateHeroAttrS2C> Attrs)> entries, long eventSeq)
        {
            if (entries == null) return;
            for (int i = 0; i < entries.Count; i++)
            {
                InvalidateUpdateHeroAttrList(entries[i].Attrs, eventSeq);
            }
        }

        private void InvalidateUpdateHeroAttrList(List<UpdateHeroAttrS2C> attrs, long eventSeq)
        {
            // D4-H4: Make incompatible-destination 1096 invalidation strictly field-, target-, and order-aware:
            // preserve any demonstrably newer protocol scalar (orderSeq > eventSeq); where no newer value exists,
            // clear both protocol override and live fallback cache and mark uncertainty until reseed!
            if (attrs == null) return;
            for (int i = 0; i < attrs.Count; i++)
            {
                var msg = attrs[i];
                if (msg == null || msg.EffectDatas == null) continue;
                for (int j = 0; j < msg.EffectDatas.Count; j++)
                {
                    var eff = msg.EffectDatas[j];
                    if (eff == null) continue;
                    long uid = eff.PlayerId;
                    if (eff.AddMove != null)
                    {
                        if (uid > 0 && (!_eventAddMoveOrderSeqByUnit.TryGetValue(uid, out long ord) || ord <= eventSeq))
                        {
                            _eventAddMoveByUnit.Remove(uid);
                            _eventAddMoveOrderSeqByUnit.Remove(uid);
                            _cachedLiveAddMoveByUnit.Remove(uid);
                            _inferredAmbiguousReseedUnits.Add(uid);
                        }
                    }
                    if (eff.NotSelect != null && uid > 0 &&
                        (!_eventNotSelectOrderSeqByUnit.TryGetValue(uid, out long nsOrd) || nsOrd <= eventSeq))
                    {
                        _eventNotSelectByUnit.Remove(uid);
                        _eventNotSelectOrderSeqByUnit.Remove(uid);
                        _pendingEventNotSelectUnits.Remove(uid);
                        if (_confirmedHeroFields.TryGetValue(uid, out var hc)) hc.HasRawNotSelect = false;
                        _inferredAmbiguousReseedUnits.Add(uid);
                    }
                    if (eff.CrimeNum != null && uid > 0 &&
                        (!_eventCrimeOrderSeqByUnit.TryGetValue(uid, out long crOrd) || crOrd <= eventSeq))
                    {
                        _eventCrimeByUnit.Remove(uid);
                        _eventCrimeOrderSeqByUnit.Remove(uid);
                        _pendingEventCrimeUnits.Remove(uid);
                        if (_confirmedHeroFields.TryGetValue(uid, out var hc)) hc.HasCrimeNum = false;
                        _inferredAmbiguousReseedUnits.Add(uid);
                    }
                    if (eff.MarkNum != null && uid > 0 &&
                        (!_eventMarkOrderSeqByUnit.TryGetValue(uid, out long mkOrd) || mkOrd <= eventSeq))
                    {
                        _eventMarkByUnit.Remove(uid);
                        // Keep the rejected bundle's cutoff until a strictly newer mark arrives.
                        // Older 1040s may still be buffered when this invalidation runs.
                        _eventMarkOrderSeqByUnit[uid] = eventSeq;
                        _pendingMarkReseedUnits.Add(uid);
                        if (_confirmedHeroFields.TryGetValue(uid, out var hc)) hc.HasMarkNum = false;
                        _inferredAmbiguousReseedUnits.Add(uid);
                    }
                    if (eff.Gold != null && uid > 0 &&
                        (!_eventGoldOrderSeqByUnit.TryGetValue(uid, out long gOrd) || gOrd <= eventSeq))
                    {
                        _eventGoldByUnit.Remove(uid);
                        _eventGoldOrderSeqByUnit.Remove(uid);
                        _pendingEventGoldUnits.Remove(uid);
                        if (_confirmedHeroFields.TryGetValue(uid, out var hc)) hc.HasGold = false;
                    }
                    if (eff.Hp != null)
                    {
                        // D6-H5: Match shipped BattleLogic.UpdateAllHeroAttr/UpdateBaseAttr IL (IL_003f-0044, IL_015c-0177):
                        // HP dispatches strictly to outer HeroAttrEffect.PlayerId (never redirecting to nested Hp.PlayerId!).
                        if (uid > 0 && (!_eventHpOrderSeqByUnit.TryGetValue(uid, out long hpOrd) || hpOrd <= eventSeq))
                        {
                            _eventHpByUnit.Remove(uid);
                            _eventHpOrderSeqByUnit.Remove(uid);
                            _lastLethalEventHpOrderSeqByUnit.Remove(uid);
                            _eventMaxHpByUnit.Remove(uid);
                            _observedHpBaselineByUnit.Remove(uid);
                            _inferredAmbiguousReseedUnits.Add(uid);
                        }
                    }
                    if (eff.Buff != null)
                    {
                        long t = eff.Buff.PlayerId > 0 ? eff.Buff.PlayerId : uid;
                        if (t > 0 && (!_lastFullBuffOpSeqByUnit.TryGetValue(t, out long fullSeq) || fullSeq <= eventSeq))
                        {
                            if (_unitBuffLedgers.TryGetValue(t, out var ledger)) ledger.ClearAll();
                            _buffOverflowPendingReseedByUnit[t] = eventSeq;
                        }
                    }
                }
            }
        }

    }
}
