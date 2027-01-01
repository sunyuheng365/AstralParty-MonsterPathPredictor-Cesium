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
        private static readonly FieldInfo ActionLogicMoveAttrDictField = typeof(ActionLogic).GetField(
            "_MoveAttrDict",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private bool TryReadActionLogicMoveAttrDict(out IDictionary<long, HeroSkillMoveEffectS2C> moveAttrDict)
        {
            moveAttrDict = null;
            object actionLogic = _rpcHooks.CurrentActionLogic;
            if (actionLogic == null) return false;
            try
            {
                FieldInfo field = (ActionLogicMoveAttrDictField != null && ActionLogicMoveAttrDictField.DeclaringType.IsInstanceOfType(actionLogic))
                    ? ActionLogicMoveAttrDictField
                    : actionLogic.GetType().GetField("_MoveAttrDict", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (field == null) return false;
                moveAttrDict = field.GetValue(actionLogic) as IDictionary<long, HeroSkillMoveEffectS2C>;
                return moveAttrDict != null;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsUnitVisuallyMoving(long unitId)
        {
            try
            {
                var pd = Players.Get(unitId);
                var ch = pd != null ? pd.CharacterInst : null;
                if (!UnityObject.IsAlive(ch)) return false;
                return TryReadNextStandLandId(ch) >= 0;
            }
            catch
            {
                return false;
            }
        }

        // The first explicit spawn does not close an earlier incarnation in
        // the general event gate, but a pending 1096 cannot bind to that spawn.
        private bool IsSkillMoveSuperseded(long unitId, long receiptSeq)
        {
            return _incarnationGate.IsSupersededByClosure(unitId, receiptSeq) ||
                (unitId > 0 && receiptSeq > 0 && _lastExplicitSpawnByUnit.TryGetValue(unitId, out var spawn) &&
                    receiptSeq < spawn.Seq);
        }

        private long FindMoveEndBeforeBoundary(long moverId, long bundleSeq, int layoutGeneration,
            long boundarySeq, long recordedEndSeq = 0)
        {
            long endSeq = recordedEndSeq > bundleSeq && recordedEndSeq < boundarySeq ? recordedEndSeq : 0;
            // The walk pass runs after snapshots and turn changes. Check this drain
            // as well as Move.End already recorded by an earlier walk pass.
            foreach (var move in _drainWalksBuf)
            {
                if (move.IsMoveEnd && move.UnitId == moverId && move.Seq > bundleSeq &&
                    move.Seq < boundarySeq && (endSeq == 0 || move.Seq < endSeq) &&
                    move.LayoutGeneration == layoutGeneration &&
                    IsMatchingEventStamp(move.MatchRoomId, move.MatchStartTime, move.MatchGeneration))
                    endSeq = move.Seq;
            }
            return endSeq;
        }

        private void RetainPendingSkillCounters(long resetSeq, int mapIndex, long actorId,
            List<SnapshotMonsterExpectation> monsters, HashSet<long> priorMonsters, HashSet<long> sameMonsters,
            Dictionary<long, SnapshotPlayerExpectation> players, Dictionary<long, SnapshotPlayerExpectation> priorPlayers)
        {
            // A mid-match attach can capture the board before its first roster snapshot.
            // The advertised map already reflects the incoming checkpoint.
            int priorMap = _snapshotPlayerMapIndex >= 0 ? _snapshotPlayerMapIndex : _capturedMapIndex;
            if (_skillMoveBundles.Count == 0 || actorId <= 0 || resetSeq <= 0 ||
                _pendingMapLayoutTransition || mapIndex < 0 || mapIndex != priorMap) return;

            var survivors = new Dictionary<long, (int Node, bool Ended)>();
            if (players != null && priorPlayers != null)
            {
                foreach (var kv in players)
                {
                    if (priorPlayers.TryGetValue(kv.Key, out var prior) && SamePlayerIncarnation(prior, kv.Value))
                        survivors[kv.Key] = (kv.Value.NodeId, kv.Value.ActionEnd);
                }
            }
            foreach (var m in monsters)
            {
                if (priorMonsters.Contains(m.UnitId) && sameMonsters.Contains(m.UnitId))
                    survivors[m.UnitId] = (m.NodeId, m.ActionEnd);
            }
            if (!survivors.TryGetValue(actorId, out var actor) || actor.Ended) return;

            foreach (var b in _skillMoveBundles.ActiveBundles)
            {
                if (b.BundleSeq >= resetSeq || b.BundleSeq < _lastEffectiveRoundAdvanceSeq ||
                    b.BundleSeq < _lastAcceptedActionStartSeq || b.MoveEndRpcReceived || b.DuringPendingTransition ||
                    b.LayoutGeneration != AtomicRead(ref _layoutGeneration) ||
                    !IsMatchingEventStamp(b.MatchRoomId, b.MatchStartTime, b.MatchGeneration) ||
                    IsSkillMoveSuperseded(b.MoverId, b.BundleSeq) ||
                    !survivors.TryGetValue(b.MoverId, out var mover) || mover.Node < 0) continue;

                for (int i = b.OrderedLandIds.Count - 1; i >= 0; i--)
                {
                    int node = b.OrderedLandIds[i];
                    var kept = new UpdateHeroAttrS2C();
                    if (node != mover.Node)
                    {
                        foreach (var msg in b.RemainingByLandId[node])
                        foreach (var effect in msg.EffectDatas)
                        {
                            if ((effect.Cd != null || effect.MarkNum != null) && survivors.ContainsKey(effect.PlayerId) &&
                                !IsSkillMoveSuperseded(effect.PlayerId, b.BundleSeq))
                                kept.EffectDatas.Add(effect);
                        }
                    }
                    if (kept.EffectDatas.Count == 0) b.RemoveTile(node);
                    else b.RemainingByLandId[node] = new List<UpdateHeroAttrS2C>(1) { kept };
                }
                b.CountersConfirmedAtSnapshot = resetSeq;
            }
        }

        private bool IsSkillMoveBundleValid(
            SkillMoveBundle<List<UpdateHeroAttrS2C>> b,
            int curLayoutGen,
            bool preValidatedBeforeMoverClosure = false,
            bool allowEmptyRemaining = false)
        {
            if (b == null || b.MoverId < 0 || (!allowEmptyRemaining && b.RemainingByLandId.Count == 0)) return false;
            if (b.LayoutGeneration != curLayoutGen) return false;
            if (!IsMatchingEventStamp(b.MatchRoomId, b.MatchStartTime, b.MatchGeneration)) return false;
            if (!preValidatedBeforeMoverClosure && IsSkillMoveSuperseded(b.MoverId, b.BundleSeq)) return false;
            if (!preValidatedBeforeMoverClosure && b.MoverId > 0 &&
                (b.BundleSeq < _lastAcceptedActionStartSeq || b.BundleSeq < _lastEffectiveRoundAdvanceSeq)) return false;
            if (_lastFullSnapshotResetSeq > 0 && b.BundleSeq <= _lastFullSnapshotResetSeq &&
                b.CountersConfirmedAtSnapshot != _lastFullSnapshotResetSeq) return false;
            if (!preValidatedBeforeMoverClosure &&
                b.MoverSpawnSequence > 0 &&
                _memories.TryGetValue(b.MoverId, out var moverMem) &&
                moverMem.SpawnSequence > 0 &&
                moverMem.SpawnSequence != b.MoverSpawnSequence)
            {
                return false;
            }
            return true;
        }

        private bool IngestSkillMoveBundleAttrs(
            SkillMoveBundle<List<UpdateHeroAttrS2C>> b,
            List<UpdateHeroAttrS2C> attrs,
            long cutoffSeq,
            long overrideOrderSeq = 0,
            DeferredDrainBatch targetBatch = null,
            bool? overrideDuringTransition = null,
            int overrideMapTransitionVersion = -1)
        {
            if (b == null || attrs == null || attrs.Count == 0) return false;
            // A tile arrival or global flush has its own sequence. A retirement
            // inferred from Move.End alone cannot safely replay arbitrary effects.
            bool inferredEnd = b.MoveEndSeq > 0 && overrideOrderSeq == b.MoveEndSeq;
            bool any = false;
            for (int i = 0; i < attrs.Count; i++)
            {
                var attr = attrs[i];
                if (attr == null) continue;
                if (targetBatch != null && (inferredEnd || targetBatch.BeforeSnapshotSeq > 0 ||
                    b.CountersConfirmedAtSnapshot > 0 || b.MoverId == 0))
                {
                    // Across checkpoints retain only the two scalar fields. The original
                    // receipt still fences replacements, even after a later arrival.
                    foreach (var effect in attr.EffectDatas)
                    {
                        if (effect == null || (effect.Cd == null && effect.MarkNum == null) ||
                            IsSkillMoveSuperseded(effect.PlayerId, b.BundleSeq)) continue;
                        // HeroAttrEffect uses a protobuf oneof. Assigning the other
                        // field even to null would clear the selected payload.
                        var counters = new HeroAttrEffect { PlayerId = effect.PlayerId };
                        if (effect.Cd != null) counters.Cd = effect.Cd;
                        else if (targetBatch.BeforeSnapshotSeq == 0) counters.MarkNum = effect.MarkNum;
                        else continue;
                        long receipt = b.CountersConfirmedAtSnapshot > 0 ? overrideOrderSeq : b.BundleSeq;
                        AppendDeferredAttrDeltas(counters, b.MatchRoomId, b.MatchStartTime, b.MatchGeneration,
                            receipt, true, cutoffSeq, overrideOrderSeq, 0, targetBatch);
                        any = true;
                    }
                    continue;
                }
                IngestHeroAttrEffects(
                    attr,
                    allowThiefSteal: false,
                    overrideEventSeq: b.BundleSeq,
                    fromDeferredEffect: true,
                    overrideBaselineCutoffSeq: cutoffSeq,
                    overrideOrderSeq: overrideOrderSeq,
                    targetBatch: targetBatch,
                    overrideMatchRoomId: b.MatchRoomId,
                    overrideMatchStartTime: b.MatchStartTime,
                    overrideMatchGeneration: b.MatchGeneration,
                    overrideLayoutGeneration: b.LayoutGeneration,
                    overrideDuringTransition: overrideDuringTransition,
                    overrideMapTransitionVersion: overrideMapTransitionVersion);
                any = true;
            }
            return any;
        }

        private bool ExpandFlushedSkillMoveBundlesToBatch(
            List<(SkillMoveBundle<List<UpdateHeroAttrS2C>> Bundle, long FlushOrderSeq, bool DuringPendingTransition, int MapTransitionVersion, bool PreValidatedBeforeMoverClosure)> flushedBundles,
            int curLayoutGen,
            DeferredDrainBatch targetBatch)
        {
            if (flushedBundles == null || flushedBundles.Count == 0 || targetBatch == null) return false;
            bool anyIngested = false;
            for (int bi = 0; bi < flushedBundles.Count; bi++)
            {
                var entry = flushedBundles[bi];
                var b = entry.Bundle;
                long flushOrderSeq = entry.FlushOrderSeq;
                if (!IsSkillMoveBundleValid(b, curLayoutGen, entry.PreValidatedBeforeMoverClosure))
                {
                    RemoveSkillMoveWatchForBundle(b);
                    continue;
                }
                long cutoffSeq = b.LastConfirmedUnappliedSeq > 0 ? b.LastConfirmedUnappliedSeq + 1 : b.BundleSeq;
                // R10-H9: Iterate explicit packet insertion order (matching ReplayEvaluator!) rather than Dictionary order.
                if (b.OrderedLandIds.Count > 0)
                {
                    for (int oi = 0; oi < b.OrderedLandIds.Count; oi++)
                    {
                        int landKey = b.OrderedLandIds[oi];
                        if (!b.RemainingByLandId.TryGetValue(landKey, out var attrs)) continue;
                        // Consult ONLY the drain's pre-snapshotted consumed stamps (strictly <= seqWatermark)
                        // so consumption stamps arriving AFTER detachment never cross this drain boundary!
                        if (TryTakeSnapshottedConsumedStamp(b, landKey, flushOrderSeq, out var cStamp))
                        {
                            if (IngestSkillMoveBundleAttrs(
                                b, attrs, cutoffSeq, cStamp.OrderSeq, targetBatch,
                                overrideDuringTransition: cStamp.DuringPendingTransition,
                                overrideMapTransitionVersion: cStamp.MapTransitionVersion))
                            {
                                anyIngested = true;
                            }
                        }
                        else
                        {
                            if (IngestSkillMoveBundleAttrs(
                                b, attrs, cutoffSeq, flushOrderSeq, targetBatch,
                                overrideDuringTransition: entry.DuringPendingTransition,
                                overrideMapTransitionVersion: entry.MapTransitionVersion))
                            {
                                anyIngested = true;
                            }
                        }
                    }
                }
                else
                {
                    foreach (var kv in b.RemainingByLandId)
                    {
                        if (TryTakeSnapshottedConsumedStamp(b, kv.Key, flushOrderSeq, out var cStamp))
                        {
                            if (IngestSkillMoveBundleAttrs(
                                b, kv.Value, cutoffSeq, cStamp.OrderSeq, targetBatch,
                                overrideDuringTransition: cStamp.DuringPendingTransition,
                                overrideMapTransitionVersion: cStamp.MapTransitionVersion))
                            {
                                anyIngested = true;
                            }
                        }
                        else
                        {
                            if (IngestSkillMoveBundleAttrs(
                                b, kv.Value, cutoffSeq, flushOrderSeq, targetBatch,
                                overrideDuringTransition: entry.DuringPendingTransition,
                                overrideMapTransitionVersion: entry.MapTransitionVersion))
                            {
                                anyIngested = true;
                            }
                        }
                    }
                }
                b.RemainingByLandId.Clear();
                b.OrderedLandIds.Clear();
                RemoveSkillMoveWatchForBundle(b);
            }
            return anyIngested;
        }

        private bool ExpandSnapshottedConsumedSkillMoveTilesToBatch(int curLayoutGen, DeferredDrainBatch targetBatch)
        {
            if (_skillMoveBundles.Count == 0 || _snapshottedConsumedTilesBuf.Count == 0 || targetBatch == null) return false;
            bool any = false;
            for (int i = 0; i < _snapshottedConsumedTilesBuf.Count; i++)
            {
                var snap = _snapshottedConsumedTilesBuf[i];
                if (targetBatch.BeforeSnapshotSeq > 0 && snap.Stamp.OrderSeq >= targetBatch.BeforeSnapshotSeq)
                    continue;
                if (!_skillMoveBundles.TryGetBundle(snap.MoverId, out var b) ||
                    b == null ||
                    b.BundleSeq != snap.BundleSeq ||
                    !ReferenceEquals(b.RawMsgRef, snap.RawMsgRef))
                {
                    continue;
                }
                if (!IsSkillMoveBundleValid(b, curLayoutGen)) continue;
                long cutoffSeq = b.LastConfirmedUnappliedSeq > 0 ? b.LastConfirmedUnappliedSeq + 1 : b.BundleSeq;
                if (_skillMoveBundles.TryConsumeTile(b.MoverId, snap.LandId, out var attrs, out _))
                {
                    if (IngestSkillMoveBundleAttrs(
                        b, attrs, cutoffSeq, snap.Stamp.OrderSeq, targetBatch,
                        overrideDuringTransition: snap.Stamp.DuringPendingTransition,
                        overrideMapTransitionVersion: snap.Stamp.MapTransitionVersion))
                    {
                        any = true;
                    }
                    if (b.RemainingByLandId.Count == 0) RemoveSkillMoveWatchForBundle(b);
                }
            }
            return any;
        }

        private bool SyncDeferredSkillMoveBundlesWithClient(
            int curLayoutGen,
            long fallbackArrivedMoverId = 0,
            int fallbackArrivedLandId = -1)
        {
            if (_skillMoveBundles.Count == 0) return false;
            // Drain all queued protocol events up to now BEFORE probing/reserving new poll consumption seqs
            // so a newly consumed tile can NEVER overtake an already-queued ordinary UpdateHeroAttrS2C!
            DrainLiveAttrAndRelocationQueues();
            if (_skillMoveBundles.Count == 0) return false;
            bool hasMoveAttrDict = TryReadActionLogicMoveAttrDict(out var moveAttrDict);
            var snapshot = new List<SkillMoveBundle<List<UpdateHeroAttrS2C>>>(_skillMoveBundles.Count);
            foreach (var b in _skillMoveBundles.ActiveBundles)
            {
                if (b != null) snapshot.Add(b);
            }

            _deferredBatchBuf.Clear();
            bool anyIngested = false;
            for (int i = 0; i < snapshot.Count; i++)
            {
                var b = snapshot[i];
                if (!IsSkillMoveBundleValid(b, curLayoutGen))
                {
                    _skillMoveBundles.ClearForMover(b.MoverId);
                    RemoveSkillMoveWatchForBundle(b);
                    continue;
                }
                long cutoffSeq = b.LastConfirmedUnappliedSeq > 0 ? b.LastConfirmedUnappliedSeq + 1 : b.BundleSeq;

                if (hasMoveAttrDict)
                {
                    if (moveAttrDict.TryGetValue(b.MoverId, out var liveMsg) &&
                        liveMsg != null &&
                        ReferenceEquals(liveMsg, b.RawMsgRef))
                    {
                        b.ObservedInstalledInClient = true;
                        MarkSkillMoveWatchInstalled(b);
                        List<int> triggeredKeys = null;
                        if (b.OrderedLandIds.Count > 0)
                        {
                            for (int oi = 0; oi < b.OrderedLandIds.Count; oi++)
                            {
                                int landKey = b.OrderedLandIds[oi];
                                if (!b.RemainingByLandId.ContainsKey(landKey)) continue;
                                if (liveMsg.EffectData == null || !liveMsg.EffectData.ContainsKey(landKey))
                                {
                                    if (triggeredKeys == null) triggeredKeys = new List<int>(2);
                                    triggeredKeys.Add(landKey);
                                }
                            }
                        }
                        else
                        {
                            foreach (int landKey in b.RemainingByLandId.Keys)
                            {
                                if (liveMsg.EffectData == null || !liveMsg.EffectData.ContainsKey(landKey))
                                {
                                    if (triggeredKeys == null) triggeredKeys = new List<int>(2);
                                    triggeredKeys.Add(landKey);
                                }
                            }
                        }
                        if (triggeredKeys != null)
                        {
                            for (int ti = 0; ti < triggeredKeys.Count; ti++)
                            {
                                int landKey = triggeredKeys[ti];
                                if (_skillMoveBundles.TryConsumeTile(b.MoverId, landKey, out var attrs, out _))
                                {
                                    bool hadStamp = TryTakeWatchConsumedStamp(b, landKey, out var cStamp) && cStamp.OrderSeq > 0;
                                    long tileOrderSeq = hadStamp ? cStamp.OrderSeq : ReserveNextEventSeq();
                                    if (IngestSkillMoveBundleAttrs(
                                        b, attrs, cutoffSeq, tileOrderSeq, _deferredBatchBuf,
                                        overrideDuringTransition: hadStamp ? (bool?)cStamp.DuringPendingTransition : null,
                                        overrideMapTransitionVersion: hadStamp ? cStamp.MapTransitionVersion : -1))
                                    {
                                        anyIngested = true;
                                    }
                                }
                            }
                            if (b.RemainingByLandId.Count == 0) RemoveSkillMoveWatchForBundle(b);
                        }
                    }
                    else if (b.ObservedInstalledInClient ||
                             (b.MoveEndRpcReceived && !IsUnitVisuallyMoving(b.MoverId)))
                    {
                        if (_skillMoveBundles.TryRemoveBundle(b.MoverId, out var removed))
                        {
                            long fallbackFlushSeq = ReserveNextEventSeq();
                            if (removed.OrderedLandIds.Count > 0)
                            {
                                for (int oi = 0; oi < removed.OrderedLandIds.Count; oi++)
                                {
                                    int landKey = removed.OrderedLandIds[oi];
                                    if (!removed.RemainingByLandId.TryGetValue(landKey, out var attrs)) continue;
                                    bool hadStamp = TryTakeWatchConsumedStamp(removed, landKey, out var cStamp) && cStamp.OrderSeq > 0;
                                    long tileOrderSeq = hadStamp ? cStamp.OrderSeq : fallbackFlushSeq;
                                    if (IngestSkillMoveBundleAttrs(
                                        removed, attrs, cutoffSeq, tileOrderSeq, _deferredBatchBuf,
                                        overrideDuringTransition: hadStamp ? (bool?)cStamp.DuringPendingTransition : null,
                                        overrideMapTransitionVersion: hadStamp ? cStamp.MapTransitionVersion : -1))
                                    {
                                        anyIngested = true;
                                    }
                                }
                            }
                            else
                            {
                                foreach (var kv in removed.RemainingByLandId)
                                {
                                    bool hadStamp = TryTakeWatchConsumedStamp(removed, kv.Key, out var cStamp) && cStamp.OrderSeq > 0;
                                    long tileOrderSeq = hadStamp ? cStamp.OrderSeq : fallbackFlushSeq;
                                    if (IngestSkillMoveBundleAttrs(
                                        removed, kv.Value, cutoffSeq, tileOrderSeq, _deferredBatchBuf,
                                        overrideDuringTransition: hadStamp ? (bool?)cStamp.DuringPendingTransition : null,
                                        overrideMapTransitionVersion: hadStamp ? cStamp.MapTransitionVersion : -1))
                                    {
                                        anyIngested = true;
                                    }
                                }
                            }
                            removed.RemainingByLandId.Clear();
                            removed.OrderedLandIds.Clear();
                            RemoveSkillMoveWatchForBundle(removed);
                        }
                    }
                }
                else
                {
                    if (fallbackArrivedMoverId == b.MoverId && fallbackArrivedLandId >= 0)
                    {
                        if (_skillMoveBundles.TryConsumeTile(b.MoverId, fallbackArrivedLandId, out var attrs, out _))
                        {
                            bool hadStamp = TryTakeWatchConsumedStamp(b, fallbackArrivedLandId, out var cStamp) && cStamp.OrderSeq > 0;
                            long tileOrderSeq = hadStamp ? cStamp.OrderSeq : ReserveNextEventSeq();
                            if (IngestSkillMoveBundleAttrs(
                                b, attrs, b.BundleSeq, tileOrderSeq, _deferredBatchBuf,
                                overrideDuringTransition: hadStamp ? (bool?)cStamp.DuringPendingTransition : null,
                                overrideMapTransitionVersion: hadStamp ? cStamp.MapTransitionVersion : -1))
                            {
                                anyIngested = true;
                            }
                            if (b.RemainingByLandId.Count == 0) RemoveSkillMoveWatchForBundle(b);
                        }
                    }
                    if (b.MoveEndRpcReceived &&
                        b.RemainingByLandId.Count > 0 &&
                        !IsUnitVisuallyMoving(b.MoverId) &&
                        _skillMoveBundles.TryRemoveBundle(b.MoverId, out var flushed))
                    {
                        long fallbackFlushSeq = ReserveNextEventSeq();
                        if (flushed.OrderedLandIds.Count > 0)
                        {
                            for (int oi = 0; oi < flushed.OrderedLandIds.Count; oi++)
                            {
                                int landKey = flushed.OrderedLandIds[oi];
                                if (!flushed.RemainingByLandId.TryGetValue(landKey, out var attrs)) continue;
                                bool hadStamp = TryTakeWatchConsumedStamp(flushed, landKey, out var cStamp) && cStamp.OrderSeq > 0;
                                long tileOrderSeq = hadStamp ? cStamp.OrderSeq : fallbackFlushSeq;
                                if (IngestSkillMoveBundleAttrs(
                                    flushed, attrs, flushed.BundleSeq, tileOrderSeq, _deferredBatchBuf,
                                    overrideDuringTransition: hadStamp ? (bool?)cStamp.DuringPendingTransition : null,
                                    overrideMapTransitionVersion: hadStamp ? cStamp.MapTransitionVersion : -1))
                                {
                                    anyIngested = true;
                                }
                            }
                        }
                        else
                        {
                            foreach (var kv in flushed.RemainingByLandId)
                            {
                                bool hadStamp = TryTakeWatchConsumedStamp(flushed, kv.Key, out var cStamp) && cStamp.OrderSeq > 0;
                                long tileOrderSeq = hadStamp ? cStamp.OrderSeq : fallbackFlushSeq;
                                if (IngestSkillMoveBundleAttrs(
                                    flushed, kv.Value, flushed.BundleSeq, tileOrderSeq, _deferredBatchBuf,
                                    overrideDuringTransition: hadStamp ? (bool?)cStamp.DuringPendingTransition : null,
                                    overrideMapTransitionVersion: hadStamp ? cStamp.MapTransitionVersion : -1))
                                {
                                    anyIngested = true;
                                }
                            }
                        }
                        flushed.RemainingByLandId.Clear();
                        flushed.OrderedLandIds.Clear();
                        RemoveSkillMoveWatchForBundle(flushed);
                    }
                }
            }

            if (anyIngested && _deferredBatchBuf.HasAny)
            {
                ApplyDeferredDrainBatch(_deferredBatchBuf, curLayoutGen, _rosterSnapshotGeneration, MonotonicSeconds(), mergeAttrsIntoDrainBuf: false);
            }
            return anyIngested;
        }


        private void PrunePendingPursuitIfInvalid(long monsterId, BoardGraph board, int curLayoutGen)
        {
            if (!_pendingPursuitByMonster.TryGetValue(monsterId, out var list) || list == null) return;
            // Retain ordered, destination-bound Pursuit occurrences without wall-clock expiry until
            // acknowledged by the visual or superseded by a later layout, snapshot, or incarnation!
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var p = list[i];
                if (p == null ||
                    p.LayoutGeneration != curLayoutGen ||
                    _incarnationGate.IsSupersededByClosure(monsterId, p.EventSeq) ||
                    (_lastFullSnapshotResetSeq > 0 && p.EventSeq <= _lastFullSnapshotResetSeq) ||
                    (p.NeedsLayoutValidation && board != null && !IsPursuitCompatibleWithBoard(p, board)))
                {
                    list.RemoveAt(i);
                }
            }
            if (list.Count == 0) _pendingPursuitByMonster.Remove(monsterId);
        }

        private bool TrySelectEligiblePursuitForTile(
            BoardGraph board,
            long monsterId,
            int landId,
            int curLayoutGen,
            out PendingPursuitRecord eligiblePursuit,
            long minFacingEventSeq = 0)
        {
            eligiblePursuit = null;
            if (board == null || !_pendingPursuitByMonster.TryGetValue(monsterId, out var list) || list == null || list.Count == 0)
                return false;
            // Pick the newest compatible destination-bound Pursuit matching landId that is not superseded!
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var cand = list[i];
                if (cand == null || cand.LayoutGeneration != curLayoutGen || cand.LandId != landId) continue;
                if (minFacingEventSeq > 0 && cand.EventSeq < minFacingEventSeq) continue;
                if (_incarnationGate.IsSupersededByClosure(monsterId, cand.EventSeq)) continue;
                if (_lastFullSnapshotResetSeq > 0 && cand.EventSeq <= _lastFullSnapshotResetSeq) continue;
                if (!IsPursuitCompatibleWithBoard(cand, board)) continue;
                eligiblePursuit = cand;
                return true;
            }
            return false;
        }

        private static bool MatchesPlaceVisualPredecessor(BoardGraph board, int newLandId, int liveFromLandId, SkillDisplacementRecord r)
        {
            return r != null && LiveFacingResolver.MatchesPlaceVisualPredecessor(board, newLandId, liveFromLandId, r.BackLandId, r.FrontNodeIds);
        }

        private bool HasPlacePredecessorConflict(
            BoardGraph board,
            int newLandId,
            int liveFromLandId,
            bool zeroIndependentlyCorroborated,
            SkillDisplacementRecord r)
        {
            return r != null && LiveFacingResolver.HasPlacePredecessorConflict(
                board, newLandId, liveFromLandId, zeroIndependentlyCorroborated, r.BackLandId, r.FrontNodeIds);
        }

        private bool TryFindEligiblePlaceMatch(
            BoardGraph board,
            long monsterId,
            int oldLandId,
            int newLandId,
            int liveFromLandId,
            bool zeroIndependentlyCorroborated,
            int serverNodeId,
            bool leftPreviousTile,
            bool isInitialBoardObservation,
            int curLayoutGen,
            List<int> validatedIndicesOut,
            out int matchValidPos,
            out SkillDisplacementRecord eligibleRecord)
        {
            matchValidPos = -1;
            eligibleRecord = null;
            if (board == null || !_pendingPlaceByMonster.TryGetValue(monsterId, out var list) || list == null || list.Count == 0)
                return false;

            var validatedIndices = validatedIndicesOut ?? new List<int>(list.Count);
            validatedIndices.Clear();
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (r == null || r.LayoutGeneration != curLayoutGen || !r.ValidatedForCurrentLayout) continue;
                if (_incarnationGate.IsSupersededByClosure(monsterId, r.EventSeq)) continue;
                if (_lastFullSnapshotResetSeq > 0 && r.EventSeq <= _lastFullSnapshotResetSeq) continue;
                validatedIndices.Add(i);
            }
            if (validatedIndices.Count == 0) return false;

            bool HasConflict(SkillDisplacementRecord r) =>
                HasPlacePredecessorConflict(board, newLandId, liveFromLandId, zeroIndependentlyCorroborated, r);

            if (!leftPreviousTile)
            {
                var firstValid = list[validatedIndices[0]];
                if (firstValid.NewLandId >= 0 && firstValid.NewLandId == newLandId && !HasConflict(firstValid))
                {
                    matchValidPos = 0;
                }
                else if (isInitialBoardObservation)
                {
                    for (int k = 0; k < validatedIndices.Count; k++)
                    {
                        var r = list[validatedIndices[k]];
                        if (r.NewLandId != newLandId || HasConflict(r)) continue;
                        if (MatchesPlaceVisualPredecessor(board, newLandId, liveFromLandId, r))
                        {
                            matchValidPos = k;
                            break;
                        }
                        if (serverNodeId == newLandId && k == validatedIndices.Count - 1)
                        {
                            matchValidPos = k;
                        }
                    }
                }
                else if (validatedIndices.Count >= 2 && serverNodeId == newLandId && liveFromLandId >= 0)
                {
                    for (int k = 1; k < validatedIndices.Count; k++)
                    {
                        var r = list[validatedIndices[k]];
                        if (r.NewLandId == newLandId && MatchesPlaceVisualPredecessor(board, newLandId, liveFromLandId, r))
                        {
                            matchValidPos = k;
                            break;
                        }
                    }
                }
            }
            else
            {
                int firstCompatibleDestPos = -1;
                for (int k = 0; k < validatedIndices.Count; k++)
                {
                    var r = list[validatedIndices[k]];
                    if (r.NewLandId != newLandId || HasConflict(r)) continue;
                    if (liveFromLandId < 0)
                    {
                        bool corroborated = r.BackLandId < 0 ||
                                            r.BackLandId == oldLandId ||
                                            (serverNodeId == newLandId && k == validatedIndices.Count - 1);
                        if (!corroborated) continue;
                    }
                    if (firstCompatibleDestPos < 0) firstCompatibleDestPos = k;
                    if (MatchesPlaceVisualPredecessor(board, newLandId, liveFromLandId, r))
                    {
                        matchValidPos = k;
                        break;
                    }
                }
                if (matchValidPos < 0) matchValidPos = firstCompatibleDestPos;
            }

            if (matchValidPos < 0) return false;
            // Fold all contiguous compatible same-tile validated Places together so an older Place cannot
            // remain behind to overwrite a newer Pursuit on the next sync!
            while (matchValidPos + 1 < validatedIndices.Count)
            {
                var nextRec = list[validatedIndices[matchValidPos + 1]];
                if (nextRec.NewLandId == newLandId && !HasConflict(nextRec))
                {
                    matchValidPos++;
                }
                else
                {
                    break;
                }
            }

            eligibleRecord = list[validatedIndices[matchValidPos]];
            return eligibleRecord != null;
        }

        private void ConsumeRelocationsInSequenceOrder(
            BoardGraph board,
            long monsterId,
            MonsterMemory mem,
            int oldLandId,
            int landId,
            int rawMatchFromLandId,
            int boundFromLandId,
            bool zeroIndependentlyCorroborated,
            int serverNodeId,
            bool leftPreviousTile,
            bool isInitialBoardObservation,
            int curLayoutGen,
            SkillDisplacementRecord preselectedPlace,
            PendingPursuitRecord preselectedPursuit,
            Dictionary<long, int> playerPositions,
            IReadOnlyList<BattlePlayerData> allUnits,
            out ExactPlaceLookup placeLookup,
            out int consumedTileHops,
            out bool consumedPursuit)
        {
            placeLookup = ExactPlaceLookup.NotFound;
            consumedTileHops = 0;
            consumedPursuit = false;

            PrunePendingPursuitIfInvalid(monsterId, board, curLayoutGen);
            var eligiblePlace = preselectedPlace;
            bool hasPlace = eligiblePlace != null;
            if (!hasPlace)
            {
                hasPlace = TryFindEligiblePlaceMatch(
                    board, monsterId, oldLandId, landId, rawMatchFromLandId, zeroIndependentlyCorroborated, serverNodeId,
                    leftPreviousTile, isInitialBoardObservation, curLayoutGen, null, out _, out eligiblePlace);
            }
            var eligiblePursuit = preselectedPursuit;
            bool hasPursuit = eligiblePursuit != null;
            if (!hasPursuit)
            {
                long minPursuitSeq = leftPreviousTile ? 0 : (mem != null ? mem.LastAppliedFacingEventSeq : 0);
                hasPursuit = TrySelectEligiblePursuitForTile(board, monsterId, landId, curLayoutGen, out eligiblePursuit, minFacingEventSeq: minPursuitSeq);
            }

            if (hasPlace && hasPursuit)
            {
                if (eligiblePursuit.EventSeq >= eligiblePlace.EffectiveOrderSeq)
                {
                    // Newer Pursuit wins facing: consume all eligible Places first (tile hops / skill tag), then apply Pursuit!
                    placeLookup = TryConsumeExactPlaceDisplacement(
                        board, monsterId, mem, oldLandId, landId, rawMatchFromLandId, boundFromLandId,
                        zeroIndependentlyCorroborated, serverNodeId, leftPreviousTile, isInitialBoardObservation,
                        eligiblePlace, playerPositions, allUnits, out consumedTileHops);
                    consumedPursuit = TryConsumePendingPursuitForTile(board, monsterId, mem, landId, boundFromLandId, curLayoutGen, eligiblePursuit);
                }
                else
                {
                    // Newer Place wins facing: discard superseded older Pursuits up through Place's EffectiveOrderSeq, then apply Place!
                    DiscardPendingPursuitsUpTo(monsterId, eligiblePlace.EffectiveOrderSeq);
                    placeLookup = TryConsumeExactPlaceDisplacement(
                        board, monsterId, mem, oldLandId, landId, rawMatchFromLandId, boundFromLandId,
                        zeroIndependentlyCorroborated, serverNodeId, leftPreviousTile, isInitialBoardObservation,
                        eligiblePlace, playerPositions, allUnits, out consumedTileHops);
                }
            }
            else if (hasPlace)
            {
                placeLookup = TryConsumeExactPlaceDisplacement(
                    board, monsterId, mem, oldLandId, landId, rawMatchFromLandId, boundFromLandId,
                    zeroIndependentlyCorroborated, serverNodeId, leftPreviousTile, isInitialBoardObservation,
                    eligiblePlace, playerPositions, allUnits, out consumedTileHops);
            }
            else
            {
                // Still allow TryConsumeExactPlaceDisplacement to retire overtaken head entries on tile moves!
                if (leftPreviousTile && _pendingPlaceByMonster.ContainsKey(monsterId))
                {
                    placeLookup = TryConsumeExactPlaceDisplacement(
                        board, monsterId, mem, oldLandId, landId, rawMatchFromLandId, boundFromLandId,
                        zeroIndependentlyCorroborated, serverNodeId, leftPreviousTile, isInitialBoardObservation,
                        null, playerPositions, allUnits, out consumedTileHops);
                }
                if (hasPursuit)
                {
                    consumedPursuit = TryConsumePendingPursuitForTile(board, monsterId, mem, landId, boundFromLandId, curLayoutGen, eligiblePursuit);
                }
            }
        }

        private void DiscardPendingPursuitsUpTo(long monsterId, long maxEventSeq)
        {
            if (!_pendingPursuitByMonster.TryGetValue(monsterId, out var list) || list == null) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] == null || list[i].EventSeq <= maxEventSeq)
                    list.RemoveAt(i);
            }
            if (list.Count == 0) _pendingPursuitByMonster.Remove(monsterId);
        }

        private bool TryConsumePendingPursuitForTile(
            BoardGraph board,
            long monsterId,
            MonsterMemory mem,
            int landId,
            int liveFromLandId,
            int curLayoutGen,
            PendingPursuitRecord targetPursuit = null)
        {
            if (mem == null || !_pendingPursuitByMonster.TryGetValue(monsterId, out var list) || list == null || list.Count == 0)
                return false;
            PendingPursuitRecord p = targetPursuit;
            if (p == null)
            {
                if (!TrySelectEligiblePursuitForTile(board, monsterId, landId, curLayoutGen, out p))
                    return false;
            }
            if (p.LayoutGeneration != curLayoutGen ||
                _incarnationGate.IsSupersededByClosure(monsterId, p.EventSeq) ||
                (_lastFullSnapshotResetSeq > 0 && p.EventSeq <= _lastFullSnapshotResetSeq) ||
                p.LandId != landId ||
                (board != null && !IsPursuitCompatibleWithBoard(p, board)))
            {
                return false;
            }

            // Consume all entries up through p.EventSeq while preserving any LATER destination-bound Pursuits!
            DiscardPendingPursuitsUpTo(monsterId, p.EventSeq);
            if (p.EventSeq < mem.LastAppliedFacingEventSeq)
            {
                return false;
            }
            if (_pendingPlaceByMonster.TryGetValue(monsterId, out var places))
            {
                for (int i = places.Count - 1; i >= 0; i--)
                    if (places[i].EffectiveOrderSeq <= p.EventSeq) places.RemoveAt(i);
                if (places.Count == 0) _pendingPlaceByMonster.Remove(monsterId);
            }
            mem.LastAppliedFacingEventSeq = p.EventSeq;
            mem.ArrivedByNormalWalk = false;
            mem.JustSpawnedOnFork = false;
            mem.FacingOccurrenceEpoch++;
            mem.ArrowLoad.Reset();
            if (p.FrontNodeIds != null && p.FrontNodeIds.Length > 0)
            {
                mem.ExplicitFrontNodeIds = p.FrontNodeIds;
                mem.ExplicitFrontLandId = landId;
                // Compute Unity's actual UpdateLand predecessor GetNextLandId(fronts) rather than comparing against
                // packet BackId (which can differ on >=3-way forks), preserving a distinct pending flag even when
                // all exits are covered (where normalized predecessor is -1 and raw sentinel is 0)!
                int expectedVisualFrom = LiveFacingResolver.ComputeExpectedUpdateLandFromId(board, landId, p.FrontNodeIds, out bool coversAll);
                if (!coversAll && expectedVisualFrom >= 0)
                {
                    if (liveFromLandId == expectedVisualFrom)
                    {
                        mem.ExplicitFrontFromLandId = expectedVisualFrom;
                        mem.HasPendingExpectedFrom = false;
                        mem.PendingExpectedCoversAll = false;
                        mem.PendingExpectedIsPursuit = false;
                        mem.PendingExpectedVisualFromLandId = -1;
                    }
                    else
                    {
                        mem.ExplicitFrontFromLandId = -1;
                        mem.HasPendingExpectedFrom = true;
                        mem.PendingExpectedCoversAll = false;
                        mem.PendingExpectedIsPursuit = true;
                        mem.PendingExpectedVisualFromLandId = expectedVisualFrom;
                    }
                }
                else
                {
                    // Shipped Pursuit calls CharacterMove.SendCharacter -> UnitLand.GetFromLandId(RepeatedField<int>),
                    // whose all-covered return is raw -1 (NOT UpdateLand's raw 0)! Wait until rawFromLandId < 0!
                    mem.ExplicitFrontFromLandId = -1;
                    if (liveFromLandId < 0)
                    {
                        // May still be lagging raw 0 normalized to -1; verify raw < 0 on stationary catch-up!
                        mem.HasPendingExpectedFrom = true;
                        mem.PendingExpectedCoversAll = true;
                        mem.PendingExpectedIsPursuit = true;
                        mem.PendingExpectedVisualFromLandId = -1;
                    }
                    else
                    {
                        mem.HasPendingExpectedFrom = true;
                        mem.PendingExpectedCoversAll = true;
                        mem.PendingExpectedIsPursuit = true;
                        mem.PendingExpectedVisualFromLandId = -1;
                    }
                }
                mem.ExplicitFrontFromUpdateLand = true;
            }
            else
            {
                mem.ExplicitFrontNodeIds = null;
                mem.ExplicitFrontLandId = -1;
                mem.ExplicitFrontFromLandId = -1;
                mem.ExplicitFrontFromUpdateLand = false;
                mem.HasPendingExpectedFrom = false;
                mem.PendingExpectedCoversAll = false;
                mem.PendingExpectedIsPursuit = false;
                mem.PendingExpectedVisualFromLandId = -1;
            }
            return true;
        }

        private bool IsSuppressedPlace(SkillDisplacementRecord pl)
        {
            if (_knownPlayerIds.Contains(pl.TargetMonsterId) ||
                _incarnationGate.IsSupersededByClosure(pl.TargetMonsterId, pl.EventSeq)) return true;
            if (!_linglingByUnit.TryGetValue(pl.TargetMonsterId, out var state)) return false;
            if (state.ReleaseSeq > 0) return state.HideSeq > 0 && state.BeforeRelease(pl.EventSeq, pl.EffectiveOrderSeq, pl.RelocationSubIndex);
            // Board adoption can validate the exact facing before the logical
            // relocation runs. Only the matching release may wait in that queue.
            return pl.LinglingCaster != state.Caster || !state.AfterHide(pl.EventSeq, pl.EffectiveOrderSeq, pl.RelocationSubIndex);
        }

        private void InsertPendingPlaceOrdered(SkillDisplacementRecord pl)
        {
            const int MaxPendingPlacesPerMonster = 16;
            if (pl == null || pl.TargetMonsterId == 0 || pl.NewLandId < 0) return;
            if (IsSuppressedPlace(pl)) return;
            if (!_pendingPlaceByMonster.TryGetValue(pl.TargetMonsterId, out var list))
            {
                list = new List<SkillDisplacementRecord>(4);
                _pendingPlaceByMonster[pl.TargetMonsterId] = list;
            }
            if (list.Count >= MaxPendingPlacesPerMonster)
            {
                list.RemoveAt(0);
            }
            // Maintain strict application order (EffectiveOrderSeq, breaking ties by PlaceSeq).
            int insertPos = list.Count;
            while (insertPos > 0)
            {
                var prev = list[insertPos - 1];
                if (prev.EffectiveOrderSeq < pl.EffectiveOrderSeq ||
                    (prev.EffectiveOrderSeq == pl.EffectiveOrderSeq && prev.PlaceSeq <= pl.PlaceSeq))
                {
                    break;
                }
                insertPos--;
            }
            list.Insert(insertPos, pl);
        }

        private void DrainPlaceQueue()
        {
            double nowSec = MonotonicSeconds();
            List<SkillDisplacementRecord> batch = null;
            long presenceCutoff = _lastDrainedPresenceSeq;
            lock (_placeQueueLock)
            {
                int qCount = _placeQueue.Count;
                if (qCount == 0) return;
                batch = new List<SkillDisplacementRecord>(qCount);
                for (int i = 0; i < qCount; i++)
                {
                    var item = _placeQueue.Dequeue();
                    if (item != null && item.EventSeq > 0 && item.EventSeq > presenceCutoff)
                    {
                        // Published AFTER the latest drained presence barrier: leave in _placeQueue so it
                        // can NEVER overtake its own Spawn/Disappear on the next drain!
                        _placeQueue.Enqueue(item);
                    }
                    else
                    {
                        batch.Add(item);
                    }
                }
                if (batch.Count == 0) return;
            }
            ApplyDrainedPlaceBatch(batch, nowSec);
        }

        private void ApplyDrainedPlaceBatch(List<SkillDisplacementRecord> batch, double nowSec)
        {
            if (batch == null || batch.Count == 0) return;
            int curLayoutGen;
            long oldValidatedSeq;
            long curValidatedSeq;
            BoardGraph oldBoard;
            BoardGraph curBoard;
            lock (_placeQueueLock)
            {
                curLayoutGen = AtomicRead(ref _layoutGeneration);
                oldValidatedSeq = _lastOldLayoutValidatedSeq;
                curValidatedSeq = _validatedPlaceSeq;
                oldBoard = _previousBoardBeforeTopologyChange;
                curBoard = _lastValidatedBoard;
            }

            long maxParkedOrDroppedPlaceSeq = 0;
            for (int i = 0; i < batch.Count; i++)
            {
                var pl = batch[i];
                if (pl == null || pl.TargetMonsterId == 0 || pl.NewLandId < 0) continue;
                if (!IsMatchingEventStamp(pl.MatchRoomId, pl.MatchStartTime, pl.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(pl.MatchRoomId, pl.MatchStartTime))
                    {
                        ParkOtherMatchRecord(_parkedOtherMatchPlaces, pl);
                    }
                    if (pl.PlaceSeq > maxParkedOrDroppedPlaceSeq) maxParkedOrDroppedPlaceSeq = pl.PlaceSeq;
                    continue;
                }
                if (IsSuppressedPlace(pl))
                {
                    if (pl.PlaceSeq > maxParkedOrDroppedPlaceSeq) maxParkedOrDroppedPlaceSeq = pl.PlaceSeq;
                    continue;
                }
                if (_lastFullSnapshotResetSeq > 0 && pl.EventSeq <= _lastFullSnapshotResetSeq)
                {
                    if (pl.PlaceSeq > maxParkedOrDroppedPlaceSeq) maxParkedOrDroppedPlaceSeq = pl.PlaceSeq;
                    continue;
                }
                if (IsRecentlyRetiredMonster(pl.TargetMonsterId, nowSec))
                {
                    if (pl.PlaceSeq > maxParkedOrDroppedPlaceSeq) maxParkedOrDroppedPlaceSeq = pl.PlaceSeq;
                    continue;
                }
                if (pl.DuringPendingTransition && IsCanceledMapTransitionVersion(pl.MapTransitionVersion))
                {
                    if (pl.PlaceSeq > maxParkedOrDroppedPlaceSeq) maxParkedOrDroppedPlaceSeq = pl.PlaceSeq;
                    continue;
                }

                // Hold transition-period Places arriving after 1086 until the replacement board is captured!
                if (_pendingMapLayoutTransition && pl.MapTransitionVersion > _ackedMapIndexTransitionVersion)
                {
                    if (_heldTransitionPlaces.Count >= MaxQueuedEvents) _heldTransitionPlaces.RemoveAt(0);
                    _heldTransitionPlaces.Add(pl);
                    continue;
                }

                // Apply the exact same board-transition decision to late-enqueued old-generation records
                // as to records already in _pendingPlaceByMonster during NotifyBoardTopologyChanged.
                if (pl.LayoutGeneration < curLayoutGen)
                {
                    if (pl.LayoutGeneration == curLayoutGen - 1 &&
                        TryMigratePlaceAcrossLayoutChange(pl, oldBoard, curBoard, oldValidatedSeq, curLayoutGen, curValidatedSeq))
                    {
                        // Migrated cleanly via positive new-layout evidence.
                    }
                    else
                    {
                        if (pl.PlaceSeq > maxParkedOrDroppedPlaceSeq) maxParkedOrDroppedPlaceSeq = pl.PlaceSeq;
                        continue;
                    }
                }

                InsertPendingPlaceOrdered(pl);
            }

            if (maxParkedOrDroppedPlaceSeq > 0)
            {
                lock (_placeQueueLock)
                {
                    if (maxParkedOrDroppedPlaceSeq > _validatedPlaceSeq)
                        _validatedPlaceSeq = maxParkedOrDroppedPlaceSeq;
                }
            }
        }

        private ExactPlaceLookup TryConsumeExactPlaceDisplacement(
            BoardGraph board,
            long monsterId,
            MonsterMemory mem,
            int oldLandId,
            int newLandId,
            int rawMatchFromLandId,
            int boundFromLandId,
            bool zeroIndependentlyCorroborated,
            int serverNodeId,
            bool leftPreviousTile,
            bool isInitialBoardObservation,
            SkillDisplacementRecord preselectedPlace,
            Dictionary<long, int> playerPositions,
            IReadOnlyList<BattlePlayerData> allUnits,
            out int consumedTileHops)
        {
            consumedTileHops = 0;
            if (!_pendingPlaceByMonster.TryGetValue(monsterId, out var list) || list.Count == 0)
            {
                return ExactPlaceLookup.NotFound;
            }

            // Prune records from superseded layouts, closed incarnations, or pre-1003 resets FIRST!
            int curLayoutGen = AtomicRead(ref _layoutGeneration);
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var r = list[i];
                if (r == null ||
                    r.LayoutGeneration < curLayoutGen ||
                    _incarnationGate.IsSupersededByClosure(monsterId, r.EventSeq) ||
                    (_lastFullSnapshotResetSeq > 0 && r.EventSeq <= _lastFullSnapshotResetSeq))
                {
                    list.RemoveAt(i);
                }
            }
            if (list.Count == 0)
            {
                _pendingPlaceByMonster.Remove(monsterId);
                return ExactPlaceLookup.NotFound;
            }

            // Carry the EXACT preselected peek record + corroboration into consumption so a Place whose
            // fronts influenced ResolveZeroSentinelOnce can NEVER fail to consume after zero sanitization!
            var validatedIndices = new List<int>(list.Count);
            bool foundMatch = false;
            int matchValidPos = -1;
            if (preselectedPlace != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var r = list[i];
                    if (r == null || r.LayoutGeneration != curLayoutGen || !r.ValidatedForCurrentLayout) continue;
                    if (_incarnationGate.IsSupersededByClosure(monsterId, r.EventSeq)) continue;
                    if (_lastFullSnapshotResetSeq > 0 && r.EventSeq <= _lastFullSnapshotResetSeq) continue;
                    validatedIndices.Add(i);
                    if (ReferenceEquals(r, preselectedPlace))
                    {
                        matchValidPos = validatedIndices.Count - 1;
                        foundMatch = true;
                    }
                }
            }
            if (!foundMatch)
            {
                foundMatch = TryFindEligiblePlaceMatch(
                    board, monsterId, oldLandId, newLandId, rawMatchFromLandId, zeroIndependentlyCorroborated,
                    serverNodeId, leftPreviousTile, isInitialBoardObservation, curLayoutGen,
                    validatedIndices, out matchValidPos, out _);
            }

            if (!foundMatch || matchValidPos < 0)
            {
                if (leftPreviousTile && validatedIndices.Count > 0)
                {
                    // Retire overtaken leading validated Place: targeting oldLandId after stepping off it,
                    // OR targeting newLandId with a contradicting explicit predecessor (overtaken visit).
                    int headIdx = validatedIndices[0];
                    var head = list[headIdx];
                    bool overtakenOldTile = oldLandId >= 0 && head.NewLandId == oldLandId;
                    bool overtakenConflictingDest = head.NewLandId == newLandId &&
                        HasPlacePredecessorConflict(board, newLandId, rawMatchFromLandId, zeroIndependentlyCorroborated, head);
                    if (overtakenOldTile || overtakenConflictingDest)
                    {
                        if (overtakenOldTile &&
                            IdentifyDisplacementSkill(head.SkillId, head.CasterPlayerId, allUnits, allowCasterHeroFallback: false) == SkillMoveKind.None)
                        {
                            ReleaseLatestHeuristicClaimForLand(mem, monsterId, oldLandId, mem.MoveSequence);
                        }
                        list.RemoveAt(headIdx);
                        if (list.Count == 0) _pendingPlaceByMonster.Remove(monsterId);
                    }
                }
                return ExactPlaceLookup.NotFound;
            }

            // Sequentially fold validated entries 0..matchValidPos in arrival order, discarding any contradicted
            // prefix entries without mutating skill state, facing, or cast accounting.
            int simLand = oldLandId;
            for (int k = 0; k <= matchValidPos; k++)
            {
                var rec = list[validatedIndices[k]];
                if (rec.NewLandId < 0) continue;
                if (k < matchValidPos && rec.NewLandId == newLandId &&
                    HasPlacePredecessorConflict(board, newLandId, rawMatchFromLandId, zeroIndependentlyCorroborated, rec))
                {
                    continue;
                }
                int nextLand = rec.NewLandId;
                bool hopChangedTile = (nextLand != simLand);
                // Enforce strict event sequence ordering BEFORE EVERY facing clear or write so replaying an older
                // A -> B -> A Place chain can NEVER erase newer Pursuit facing on A!
                long recOrderSeq = rec.EffectiveOrderSeq;
                bool canMutateFacing = recOrderSeq >= mem.LastAppliedFacingEventSeq;
                if (rec.PlaceSeq > mem.LastAppliedPlaceSeq) mem.LastAppliedPlaceSeq = rec.PlaceSeq;
                if (hopChangedTile)
                {
                    // Count EVERY actual tile-changing hop and historical movement/skill state independently of facing order.
                    mem.MoveSequence++;
                    consumedTileHops++;
                    mem.JustSpawnedOnFork = false;
                    mem.JustFoughtOnFork = false;
                    mem.CombatForkLandId = -1;
                    mem.SkillMoveKind = SkillMoveKind.None;
                    mem.SkillMoveFromHeuristic = false;
                    mem.HeuristicSkillCast = null;
                    mem.SkillMoveLandId = -1;
                    mem.SkillMovePushDirId = -1;
                    mem.SkillMovePushFromId = -1;
                    mem.SkillMoveCasterPlayerId = 0;
                    mem.SkillMoveTimestampSec = 0;
                    if (canMutateFacing)
                    {
                        mem.ExplicitFrontNodeIds = null;
                        mem.ExplicitFrontLandId = -1;
                        mem.ExplicitFrontFromLandId = -1;
                        mem.HasPendingExpectedFrom = false;
                        mem.PendingExpectedCoversAll = false;
                        mem.PendingExpectedVisualFromLandId = -1;
                    }
                }

                int validRecBack = (rec.BackLandId >= 0 && rec.BackLandId != nextLand && board.Contains(rec.BackLandId))
                    ? rec.BackLandId
                    : -1;

                if (canMutateFacing)
                {
                    if (recOrderSeq > mem.LastAppliedFacingEventSeq) mem.LastAppliedFacingEventSeq = recOrderSeq;
                    // Discard superseded older Pursuits on EVERY accepted newer Place (even targeting a different tile!)
                    // so walking back to an older Pursuit's destination later can never revive stale facing!
                    DiscardPendingPursuitsUpTo(monsterId, recOrderSeq);
                    mem.HasPendingExpectedFrom = false;
                    mem.PendingExpectedCoversAll = false;
                    mem.PendingExpectedIsPursuit = false;
                    mem.PendingExpectedVisualFromLandId = -1;
                    if (rec.FrontNodeIds != null && rec.FrontNodeIds.Length > 0)
                    {
                        mem.ExplicitFrontNodeIds = rec.FrontNodeIds;
                        mem.ExplicitFrontLandId = nextLand;
                        mem.ExplicitFrontFromUpdateLand = true;
                        mem.FacingOccurrenceEpoch++;
                        mem.ArrowLoad.Reset();
                        if (k == matchValidPos)
                        {
                            // Compute Unity's actual UpdateLand predecessor GetNextLandId(fronts) rather than binding
                            // to a lagging visual predecessor (e.g. packet back 3 on exits [2,3,4] when fronts=[4] -> expected 2)!
                            int expectedVisualFrom = LiveFacingResolver.ComputeExpectedUpdateLandFromId(board, nextLand, rec.FrontNodeIds, out bool coversAll);
                            if (!coversAll && expectedVisualFrom >= 0)
                            {
                                if (boundFromLandId == expectedVisualFrom)
                                {
                                    mem.ExplicitFrontFromLandId = expectedVisualFrom;
                                }
                                else
                                {
                                    mem.ExplicitFrontFromLandId = -1;
                                    mem.HasPendingExpectedFrom = true;
                                    mem.PendingExpectedCoversAll = false;
                                    mem.PendingExpectedVisualFromLandId = expectedVisualFrom;
                                }
                            }
                            else
                            {
                                if (boundFromLandId < 0)
                                {
                                    mem.ExplicitFrontFromLandId = -1;
                                }
                                else
                                {
                                    mem.ExplicitFrontFromLandId = -1;
                                    mem.HasPendingExpectedFrom = true;
                                    mem.PendingExpectedCoversAll = true;
                                    mem.PendingExpectedVisualFromLandId = -1;
                                }
                            }
                        }
                        else
                        {
                            mem.ExplicitFrontFromLandId = validRecBack >= 0 ? validRecBack : (hopChangedTile ? simLand : boundFromLandId);
                        }
                    }
                    else
                    {
                        // Same-tile Place with empty FrontNodeIds explicitly clears any prior explicit front set!
                        mem.ExplicitFrontNodeIds = null;
                        mem.ExplicitFrontLandId = -1;
                        mem.ExplicitFrontFromLandId = -1;
                        mem.ExplicitFrontFromUpdateLand = false;
                        mem.FacingOccurrenceEpoch++;
                        mem.ArrowLoad.Reset();
                    }
                }

                // Exact 1040.Place records MUST specify an explicit active displacement SkillId;
                // never infer Shirley/Trashcan/Lingling from caster HeroId when Cause is absent (SkillId == 0).
                SkillMoveKind kind = IdentifyDisplacementSkill(rec.SkillId, rec.CasterPlayerId, allUnits, allowCasterHeroFallback: false);
                if (kind != SkillMoveKind.None)
                {
                    // Prefer a protocol BackLandId that validates as a direct incoming neighbor of nextLand
                    // over an ambiguous older multi-hop origin tile.
                    int directIncomingPredecessor = (validRecBack >= 0 && board.IsValidNeighbor(validRecBack, nextLand))
                        ? validRecBack
                        : -1;
                    int pushOrigin = directIncomingPredecessor >= 0
                        ? directIncomingPredecessor
                        : ((hopChangedTile && simLand >= 0) ? simLand : validRecBack);

                    // Deduplicate identical same-tile exact Lingling notifications BEFORE charging another cast,
                    // requiring matching caster & tight cast timestamp so a second Lingling caster isn't conflated.
                    bool duplicateSameTileLingling =
                        !hopChangedTile &&
                        kind == SkillMoveKind.LinglingPush &&
                        mem.SkillMoveKind == SkillMoveKind.LinglingPush &&
                        !mem.SkillMoveFromHeuristic &&
                        mem.SkillMoveLandId == nextLand &&
                        mem.SkillMovePushFromId >= 0 &&
                        (validRecBack < 0 || validRecBack == mem.SkillMovePushFromId) &&
                        Math.Abs(rec.TimestampSec - mem.SkillMoveTimestampSec) <= 1.0 &&
                        (rec.CasterPlayerId == 0 || mem.SkillMoveCasterPlayerId == 0 || rec.CasterPlayerId == mem.SkillMoveCasterPlayerId);

                    if (!duplicateSameTileLingling)
                    {
                        bool alreadyClaimedMatchingCast = false;
                        SkillCastRecord hCast = (!hopChangedTile && mem.SkillMoveFromHeuristic && mem.SkillMoveLandId == nextLand)
                            ? mem.HeuristicSkillCast
                            : null;
                        if (hCast == null)
                        {
                            hCast = TryTakeLiveHeuristicClaim(mem, nextLand, mem.MoveSequence);
                        }
                        else
                        {
                            RemoveHeuristicClaimEntry(mem, nextLand, mem.MoveSequence, hCast);
                        }
                        if (hCast != null && _recentSkills.Contains(hCast))
                        {
                            SkillMoveKind hKind = IdentifyDisplacementSkill(hCast.SkillId, hCast.CasterPlayerId, allUnits, allowCasterHeroFallback: true);
                            bool casterMatches = rec.CasterPlayerId == 0 || hCast.CasterPlayerId == 0 || hCast.CasterPlayerId == rec.CasterPlayerId;
                            bool timeMatches = Math.Abs(hCast.TimestampSec - rec.TimestampSec) <= 2.5;
                            if (hKind == kind && casterMatches && timeMatches)
                            {
                                alreadyClaimedMatchingCast = true;
                            }
                            else
                            {
                                hCast.AppliedMonsterIds.Remove(monsterId);
                            }
                        }
                        mem.HeuristicSkillCast = null;

                        if (!alreadyClaimedMatchingCast)
                        {
                            if (!ConsumeRecentSkillCastForMonster(monsterId, kind, rec.CasterPlayerId, rec.TimestampSec, allUnits))
                            {
                                // Exact Place arrived before SkillUsed: store a receipt with the original event timestamp
                                // so delayed rendering cannot correlate an old effect with a fresh cast.
                                if (_recentExactDisplacements.Count >= 32) _recentExactDisplacements.RemoveAt(0);
                                _recentExactDisplacements.Add(new ExactDisplacementReceipt
                                {
                                    MonsterId = monsterId,
                                    Kind = kind,
                                    CasterPlayerId = rec.CasterPlayerId,
                                    TimestampSec = rec.TimestampSec
                                });
                            }
                        }

                        // Compute candidate Lingling predecessor FIRST before overwriting an existing validated
                        // same-arrival predecessor so an inconclusive board-present non-adjacent BackLandId never erases it!
                        bool hasExistingSameArrivalLingling =
                            !hopChangedTile &&
                            kind == SkillMoveKind.LinglingPush &&
                            mem.SkillMoveKind == SkillMoveKind.LinglingPush &&
                            mem.SkillMoveLandId == nextLand &&
                            mem.SkillMovePushFromId >= 0;

                        if (hasExistingSameArrivalLingling)
                        {
                            int candPushNext = -1;
                            int candPushFrom = -1;
                            if (directIncomingPredecessor >= 0 && board.Contains(directIncomingPredecessor) && board.Contains(nextLand))
                            {
                                candPushFrom = directIncomingPredecessor;
                                var fwd = board.GetForwardNeighbors(nextLand, directIncomingPredecessor);
                                if (fwd.Count == 1) candPushNext = fwd[0];
                            }
                            else
                            {
                                InferLinglingPushDirection(board, pushOrigin, nextLand, rec.CasterPlayerId, playerPositions,
                                    out candPushNext, out candPushFrom);
                            }
                            if (candPushFrom >= 0)
                            {
                                mem.SkillMovePushFromId = candPushFrom;
                                mem.SkillMovePushDirId = candPushNext;
                            }
                            mem.SkillMoveFromHeuristic = false;
                            mem.SkillMoveCasterPlayerId = rec.CasterPlayerId;
                            mem.SkillMoveTimestampSec = rec.TimestampSec;
                        }
                        else
                        {
                            ApplyDisplacementTag(board, mem, kind, pushOrigin, nextLand, rec.CasterPlayerId, playerPositions, directIncomingPredecessor);
                            mem.SkillMoveFromHeuristic = false;
                            mem.SkillMoveCasterPlayerId = rec.CasterPlayerId;
                            mem.SkillMoveTimestampSec = rec.TimestampSec;
                        }
                    }
                }
                else
                {
                    // Even on a hop or after leaving a tile, a late authoritative ordinary Place releases any
                    // unresolved provisional heuristic claim for this movement occurrence!
                    ReleaseHeuristicClaim(mem, monsterId, nextLand, mem.MoveSequence);
                    if (!hopChangedTile && mem.SkillMoveFromHeuristic && mem.SkillMoveLandId == nextLand)
                    {
                        if (mem.HeuristicSkillCast != null)
                        {
                            mem.HeuristicSkillCast.AppliedMonsterIds.Remove(monsterId);
                            mem.HeuristicSkillCast = null;
                        }
                        mem.SkillMoveKind = SkillMoveKind.None;
                        mem.SkillMoveFromHeuristic = false;
                        mem.SkillMoveLandId = -1;
                        mem.SkillMovePushDirId = -1;
                        mem.SkillMovePushFromId = -1;
                        mem.SkillMoveCasterPlayerId = 0;
                        mem.SkillMoveTimestampSec = 0;
                    }
                }

                simLand = nextLand;
            }

            // Consume ONLY the validated entries 0..matchValidPos (leaving any quarantined future-layout records intact!).
            for (int k = matchValidPos; k >= 0; k--)
            {
                list.RemoveAt(validatedIndices[k]);
            }
            if (list.Count == 0) _pendingPlaceByMonster.Remove(monsterId);

            return (mem.SkillMoveKind != SkillMoveKind.None && mem.SkillMoveLandId == newLandId)
                ? ExactPlaceLookup.TaggedDisplacement
                : ExactPlaceLookup.KnownOtherCause;
        }

        private bool ConsumeRecentSkillCastForMonster(
            long monsterId,
            SkillMoveKind kind,
            long casterPlayerId,
            double recTimestampSec,
            IReadOnlyList<BattlePlayerData> allUnits)
        {
            if (_recentSkills.Count == 0 || kind == SkillMoveKind.None) return false;

            // Consume at most ONE matching cast whose original event timestamp lies within 2.5s of the
            // exact Place effect (preventing a delayed Place held for validation from consuming a fresh cast!).
            for (int i = 0; i < _recentSkills.Count; i++)
            {
                var sk = _recentSkills[i];
                if (sk.AppliedMonsterIds.Contains(monsterId)) continue;
                if (Math.Abs(sk.TimestampSec - recTimestampSec) > 2.5) continue;
                SkillMoveKind skKind = IdentifyDisplacementSkill(sk.SkillId, sk.CasterPlayerId, allUnits, allowCasterHeroFallback: true);
                if (skKind != kind) continue;
                if (casterPlayerId != 0 && sk.CasterPlayerId != 0 && sk.CasterPlayerId != casterPlayerId) continue;

                sk.AppliedMonsterIds.Add(monsterId);
                return true;
            }
            return false;
        }

        private void PruneExpiredHeuristicClaims(MonsterMemory mem, double nowSec, int curLayoutGen)
        {
            for (int i = mem.HeuristicClaims.Count - 1; i >= 0; i--)
            {
                var c = mem.HeuristicClaims[i].Cast;
                if (c == null || c.LayoutGeneration != curLayoutGen || (nowSec - c.TimestampSec) > 2.5 || !_recentSkills.Contains(c))
                {
                    mem.HeuristicClaims.RemoveAt(i);
                }
            }
        }

        private SkillCastRecord TryTakeLiveHeuristicClaim(MonsterMemory mem, int landId, int moveSeq)
        {
            for (int i = mem.HeuristicClaims.Count - 1; i >= 0; i--)
            {
                var entry = mem.HeuristicClaims[i];
                if (entry.LandId == landId && entry.MoveSeq == moveSeq)
                {
                    mem.HeuristicClaims.RemoveAt(i);
                    return entry.Cast;
                }
            }
            return null;
        }

        private static void RemoveHeuristicClaimEntry(MonsterMemory mem, int landId, int moveSeq, SkillCastRecord cast)
        {
            for (int i = mem.HeuristicClaims.Count - 1; i >= 0; i--)
            {
                var entry = mem.HeuristicClaims[i];
                if (entry.LandId == landId && entry.MoveSeq == moveSeq && ReferenceEquals(entry.Cast, cast))
                {
                    mem.HeuristicClaims.RemoveAt(i);
                }
            }
        }

        private static void ReleaseHeuristicClaim(MonsterMemory mem, long monsterId, int landId, int moveSeq)
        {
            for (int i = mem.HeuristicClaims.Count - 1; i >= 0; i--)
            {
                var entry = mem.HeuristicClaims[i];
                if (entry.LandId == landId && entry.MoveSeq == moveSeq)
                {
                    entry.Cast?.AppliedMonsterIds.Remove(monsterId);
                    mem.HeuristicClaims.RemoveAt(i);
                }
            }
        }

        private static void ReleaseLatestHeuristicClaimForLand(MonsterMemory mem, long monsterId, int landId, int maxMoveSeq)
        {
            for (int i = mem.HeuristicClaims.Count - 1; i >= 0; i--)
            {
                var entry = mem.HeuristicClaims[i];
                if (entry.LandId == landId && entry.MoveSeq <= maxMoveSeq)
                {
                    entry.Cast?.AppliedMonsterIds.Remove(monsterId);
                    mem.HeuristicClaims.RemoveAt(i);
                    return;
                }
            }
        }

        private bool TryTagSkillDisplacementFromWindow(
            BoardGraph board,
            long monsterId,
            MonsterMemory mem,
            int oldLandId,
            int newLandId,
            Dictionary<long, int> playerPositions,
            IReadOnlyList<BattlePlayerData> allUnits)
        {
            // Fallback to SkillUsed window ONLY when unambiguous: if multiple conflicting displacement kinds
            // (or different Lingling push casters) occurred within the same window, leave SkillMoveKind unknown
            // instead of cross-attributing Cast 2 onto Cast 1's victim.
            if (_recentSkills.Count == 0) return false;

            SkillCastRecord uniqueCast = null;
            SkillMoveKind uniqueKind = SkillMoveKind.None;
            for (int i = _recentSkills.Count - 1; i >= 0; i--)
            {
                var sk = _recentSkills[i];
                if (sk.AppliedMonsterIds.Contains(monsterId)) continue;

                SkillMoveKind kind = IdentifyDisplacementSkill(sk.SkillId, sk.CasterPlayerId, allUnits, allowCasterHeroFallback: true);
                if (kind == SkillMoveKind.None) continue;

                if (uniqueCast == null)
                {
                    uniqueCast = sk;
                    uniqueKind = kind;
                }
                else if (kind != uniqueKind || (kind == SkillMoveKind.LinglingPush && sk.CasterPlayerId != uniqueCast.CasterPlayerId))
                {
                    // Ambiguous concurrent displacement casts in window: do not guess.
                    return false;
                }
            }

            if (uniqueCast == null) return false;

            uniqueCast.AppliedMonsterIds.Add(monsterId);
            ApplyDisplacementTag(board, mem, uniqueKind, oldLandId, newLandId, uniqueCast.CasterPlayerId, playerPositions, directIncomingPredecessor: -1);
            mem.SkillMoveFromHeuristic = true;
            mem.HeuristicSkillCast = uniqueCast;
            mem.SkillMoveCasterPlayerId = uniqueCast.CasterPlayerId;
            mem.SkillMoveTimestampSec = uniqueCast.TimestampSec;
            PruneExpiredHeuristicClaims(mem, MonotonicSeconds(), AtomicRead(ref _layoutGeneration));
            if (mem.HeuristicClaims.Count >= 4)
            {
                // Release BOTH sides when evicting an unresolved claim so victim isn't stranded in AppliedMonsterIds.
                var evicted = mem.HeuristicClaims[0];
                evicted.Cast?.AppliedMonsterIds.Remove(monsterId);
                mem.HeuristicClaims.RemoveAt(0);
            }
            mem.HeuristicClaims.Add(new HeuristicClaimEntry
            {
                MoveSeq = mem.MoveSequence,
                LandId = newLandId,
                Cast = uniqueCast
            });
            return true;
        }

        private static void ApplyDisplacementTag(
            BoardGraph board,
            MonsterMemory mem,
            SkillMoveKind kind,
            int oldLandId,
            int newLandId,
            long casterPlayerId,
            Dictionary<long, int> playerPositions,
            int directIncomingPredecessor)
        {
            mem.SkillMoveKind = kind;
            mem.SkillMoveLandId = newLandId;
            mem.SkillMovePushDirId = -1;
            mem.SkillMovePushFromId = -1;
            mem.JustSpawnedOnFork = false;

            if (kind == SkillMoveKind.LinglingPush)
            {
                if (directIncomingPredecessor >= 0 && board.Contains(directIncomingPredecessor) && board.Contains(newLandId))
                {
                    mem.SkillMovePushFromId = directIncomingPredecessor;
                    var fwd = board.GetForwardNeighbors(newLandId, directIncomingPredecessor);
                    if (fwd.Count == 1) mem.SkillMovePushDirId = fwd[0];
                }
                else
                {
                    InferLinglingPushDirection(board, oldLandId, newLandId, casterPlayerId, playerPositions,
                        out int pushNextId, out int pushFromId);
                    mem.SkillMovePushDirId = pushNextId;
                    mem.SkillMovePushFromId = pushFromId;
                }
            }
        }

        private static SkillMoveKind IdentifyDisplacementSkill(
            int skillId,
            long casterPlayerId,
            IReadOnlyList<BattlePlayerData> allUnits,
            bool allowCasterHeroFallback)
        {
            if (skillId > 0)
            {
                return SkillMoveClassifier.IdentifyActiveDisplacementSkill(skillId);
            }

            if (!allowCasterHeroFallback || casterPlayerId == 0) return SkillMoveKind.None;

            // Fallback ONLY on confirmed SkillUsed events where SDK SkillId is unavailable (0):
            // match caster HeroId directly via the shared Core classifier.
            for (int i = 0; i < allUnits.Count; i++)
            {
                var pd = allUnits[i];
                if (pd == null || pd.player == null) continue;
                long uid;
                try { uid = pd.player.Id; } catch { continue; }
                if (uid != casterPlayerId) continue;
                return SkillMoveClassifier.IdentifyDisplacementByHeroId(SafeHeroId(pd));
            }
            return SkillMoveKind.None;
        }

        private static void InferLinglingPushDirection(
            BoardGraph board,
            int oldLandId,
            int newLandId,
            long casterPlayerId,
            Dictionary<long, int> playerPositions,
            out int pushNextId,
            out int pushFromId)
        {
            int casterLand = playerPositions != null && playerPositions.TryGetValue(casterPlayerId, out int cl) ? cl : -1;
            SkillMoveClassifier.InferLinglingPushDirection(board, oldLandId, newLandId, casterLand, out pushNextId, out pushFromId);
        }

    }
}
