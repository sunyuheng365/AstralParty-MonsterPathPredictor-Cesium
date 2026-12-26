using System;
using System.Collections.Generic;
using Core.Unit;
using GameLogic;
using party.model;
using party.protocol;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Runtime
{
    internal sealed partial class MonsterStateTracker
    {
        private struct ProtocolMoveStepState
        {
            public int RemainingSteps;
            public int InitialMovePoint;
            public int LayoutGeneration;
            public int LastNodeId;
            public int[] LastPacketNodeIds;
            public long RollEventSeq;
            public bool Valid;
        }

        private readonly Dictionary<int, (LandType Type, long Seq)> _protocolLandTypeByLand = new Dictionary<int, (LandType, long)>(16);
        private int _protocolLandTypeLayoutGen = -1;
        private readonly Dictionary<int, (LandType Type, long Seq)> _pendingSnapshotLandTypeByLand = new Dictionary<int, (LandType, long)>(16);
        private bool _protocolLandTypePendingBoardAck;
        private int _protocolLandTypePendingMapIndex = -1;
        private readonly Dictionary<long, (int Value, long Seq)> _protocolLiveAtkByMonster = new Dictionary<long, (int, long)>(16);
        private readonly Dictionary<long, (int Value, long Seq)> _protocolHandCardsByPlayer = new Dictionary<long, (int, long)>(8);
        private readonly Dictionary<long, (int Value, long Seq)> _protocolModityNumByPlayer = new Dictionary<long, (int, long)>(8);
        private sealed class AzusaDisableLatch
        {
            public long HitSeq;
            public readonly List<(long Seq, int Hp)> HpSamples = new List<(long, int)>(4);
            public readonly List<(long Seq, int PostHp)> DisablingHits = new List<(long, int)>(2);

            public void RecordDisablingHit(long seq, int postHp)
            {
                if (postHp <= 0) return;
                // R2-H5: When multiple qualifying >20 hits share one 1040 packet (same seq, e.g. 100->75->50),
                // keep the MAXIMUM qualifying post-hit HP for that seq so restoring 75 HP retains the disabling hit!
                if (DisablingHits.Count > 0 && DisablingHits[DisablingHits.Count - 1].Seq == seq)
                {
                    int bestPostHp = Math.Max(DisablingHits[DisablingHits.Count - 1].PostHp, postHp);
                    DisablingHits[DisablingHits.Count - 1] = (seq, bestPostHp);
                    return;
                }
                DisablingHits.Add((seq, postHp));
            }

            public bool HasDisablingHitAtOrAboveHp(long cutoffSeq, int snapHp)
            {
                if (snapHp <= 0) return false;
                for (int i = 0; i < DisablingHits.Count; i++)
                {
                    var dh = DisablingHits[i];
                    if ((cutoffSeq <= 0 || dh.Seq <= cutoffSeq) && snapHp <= dh.PostHp)
                        return true;
                }
                return false;
            }

            public void RecordHpSample(long seq, int hp)
            {
                if (hp <= 0) return;
                if (HpSamples.Count > 0 && HpSamples[HpSamples.Count - 1].Seq == seq)
                {
                    HpSamples[HpSamples.Count - 1] = (seq, hp);
                    return;
                }
                // V13-R1-H10: Never evict unconsumed pre-snapshot samples while packets are still queued;
                // obsolete samples strictly before an already-drained snapshot are pruned at drain time!
                HpSamples.Add((seq, hp));
            }

            public void PruneConsumedSamplesBefore(long drainedSeq)
            {
                if (drainedSeq <= 0 || HpSamples.Count <= 2) return;
                int latestAtOrBefore = -1;
                for (int i = 0; i < HpSamples.Count; i++)
                {
                    if (HpSamples[i].Seq <= drainedSeq) latestAtOrBefore = i;
                }
                if (latestAtOrBefore > 0)
                    HpSamples.RemoveRange(0, latestAtOrBefore);
            }

            public bool TryGetCausalHpAtOrBefore(long cutoffSeq, out int hp)
            {
                hp = 0;
                bool found = false;
                long bestSeq = long.MinValue;
                for (int i = 0; i < HpSamples.Count; i++)
                {
                    var s = HpSamples[i];
                    if ((cutoffSeq <= 0 || s.Seq <= cutoffSeq) && s.Seq >= bestSeq)
                    {
                        bestSeq = s.Seq;
                        hp = s.Hp;
                        found = true;
                    }
                }
                return found;
            }
        }

        private readonly Dictionary<long, long> _lastEndedTurnByUnit = new Dictionary<long, long>();
        private readonly Dictionary<long, AzusaDisableLatch> _azusa1026DisabledNextTurnSeqByMonster = new Dictionary<long, AzusaDisableLatch>(4);
        private long _azusa1026ActiveTurnActorId;
        private long _azusa1026ActiveTurnStartSeq;
        private long _azusa1026LastTurnEventSeq;
        private readonly Queue<ProtocolTurnEvent> _v13DiceTurnQueue = new Queue<ProtocolTurnEvent>(16);
        private readonly Dictionary<long, (int Round, int SkillId)> _last1040RecordedCastByMonster = new Dictionary<long, (int, int)>(8);
        private readonly Dictionary<long, ProtocolMoveStepState> _protocolMoveStepsByPlayer = new Dictionary<long, ProtocolMoveStepState>(8);
        private readonly List<long> _v13TurnOrRoundBoundarySeqsThisDrain = new List<long>(8);
        private int _lastAcceptedRoundAdvanceRound;
        private long _lastAcceptedRoundAdvanceSeq;
        private int _currentMapId = -1;

        public int CurrentMapId => _currentMapId;

        private void ExpirePendingAlanaShieldAttentionAllUnits(long exceptUnitId = 0)
        {
            foreach (var kv in _unitBuffLedgers)
            {
                if (exceptUnitId > 0 && kv.Key == exceptUnitId) continue;
                kv.Value.ExpirePendingAlanaShieldAttention();
            }
        }

        private void ResetV13State()
        {
            lock (_eventOrderLock)
            {
                _protocolLandTypeByLand.Clear();
                _protocolLandTypeLayoutGen = -1;
                _pendingSnapshotLandTypeByLand.Clear();
                _protocolLandTypePendingBoardAck = false;
                _protocolLandTypePendingMapIndex = -1;
                _protocolLiveAtkByMonster.Clear();
                _protocolHandCardsByPlayer.Clear();
                _protocolModityNumByPlayer.Clear();
                _lastEndedTurnByUnit.Clear();
                _azusa1026DisabledNextTurnSeqByMonster.Clear();
                _azusa1026ActiveTurnActorId = 0;
                _azusa1026ActiveTurnStartSeq = 0;
                _azusa1026LastTurnEventSeq = 0;
                _v13DiceTurnQueue.Clear();
                _last1040RecordedCastByMonster.Clear();
                _protocolMoveStepsByPlayer.Clear();
                _lastAcceptedRoundAdvanceRound = 0;
                _lastAcceptedRoundAdvanceSeq = 0;
                _knownMonsterHeroIdByUnit.Clear();
                _currentMapId = -1;
            }
        }

        private static void PruneSequencedDictLocked<TKey, TVal>(Dictionary<TKey, (TVal Value, long Seq)> dict, long cutoffSeq)
        {
            if (dict.Count == 0) return;
            if (cutoffSeq <= 0) { dict.Clear(); return; }
            var toRemove = new List<TKey>(dict.Count);
            foreach (var kv in dict)
            {
                if (kv.Value.Seq <= cutoffSeq) toRemove.Add(kv.Key);
            }
            for (int i = 0; i < toRemove.Count; i++) dict.Remove(toRemove[i]);
        }

        private static void PruneAzusaLatchDictLocked(Dictionary<long, AzusaDisableLatch> dict, long cutoffSeq)
        {
            if (dict.Count == 0) return;
            if (cutoffSeq <= 0) { dict.Clear(); return; }
            var toRemove = new List<long>(dict.Count);
            foreach (var kv in dict)
            {
                if (kv.Value == null || kv.Value.HitSeq <= cutoffSeq) toRemove.Add(kv.Key);
            }
            for (int i = 0; i < toRemove.Count; i++) dict.Remove(toRemove[i]);
        }

        private void InvalidateV13StateAtSnapshotBoundary(
            long resetSeq,
            int curLayoutGen,
            bool clearContinuousIncarnationState,
            int snapshotRound = -1,
            bool isReplaySnapshotSeek = false,
            bool isSameRoundReplaySeek = false,
            List<SnapshotMonsterExpectation> snapshotMonsters = null)
        {
            lock (_eventOrderLock)
            {
                // V13-R1-H9 + H10: ALWAYS prune ONLY records at or before resetSeq (never erase newer post-snapshot
                // deltas with Seq > resetSeq, even on replay seeks!). When resetSeq <= 0 (inferred reconnect), all
                // dictionaries clear completely.
                PruneSequencedDictLocked(_protocolLandTypeByLand, resetSeq);
                if (_protocolLandTypeLayoutGen < 0) _protocolLandTypeLayoutGen = curLayoutGen;
                PruneSequencedDictLocked(_pendingSnapshotLandTypeByLand, resetSeq);
                if (_pendingSnapshotLandTypeByLand.Count == 0)
                {
                    _protocolLandTypePendingBoardAck = false;
                    _protocolLandTypePendingMapIndex = -1;
                }
                PruneSequencedDictLocked(_protocolHandCardsByPlayer, resetSeq);
                PruneSequencedDictLocked(_protocolModityNumByPlayer, resetSeq);
                _last1040RecordedCastByMonster.Clear();
                ClearV13MoveStepsBeforeSeqLocked(resetSeq, _continuousReplayActorId);

                if (clearContinuousIncarnationState)
                {
                    // Backward seek / inferred reconnect must clear pre-cutoff live ATK & Azusa disable latch
                    // while preserving any post-cutoff deltas (Seq > resetSeq).
                    PruneSequencedDictLocked(_protocolLiveAtkByMonster, resetSeq);
                    _lastEndedTurnByUnit.Clear();
                    PruneAzusaLatchDictLocked(_azusa1026DisabledNextTurnSeqByMonster, resetSeq);
                    if (resetSeq <= 0 || _azusa1026LastTurnEventSeq <= resetSeq)
                    {
                        _azusa1026ActiveTurnActorId = 0;
                        _azusa1026ActiveTurnStartSeq = 0;
                        _azusa1026LastTurnEventSeq = resetSeq > 0 ? resetSeq : 0;
                    }
                }
                else if (isReplaySnapshotSeek)
                {
                    // V13-R1-H10: Reconcile pre-snapshot ATK & Azusa disable state against the incoming snapshot's
                    // actual monster stats so forward periodic R6 1113 (still showing Azusa at 75 HP or matching ATK)
                    // preserves the latch, while a rewind 1113 restoring Azusa's HP (e.g. 100 > 75) or regressing
                    // Firecracker ATK clears stale state!
                    Dictionary<long, SnapshotMonsterExpectation> snapById = null;
                    if (snapshotMonsters != null && snapshotMonsters.Count > 0)
                    {
                        snapById = new Dictionary<long, SnapshotMonsterExpectation>(snapshotMonsters.Count);
                        for (int i = 0; i < snapshotMonsters.Count; i++)
                        {
                            var sm = snapshotMonsters[i];
                            if (sm.UnitId > 0) snapById[sm.UnitId] = sm;
                        }
                    }
                    bool hasRoundSeq = snapshotRound > 0 &&
                        _lastAcceptedRoundAdvanceRound == snapshotRound && _lastAcceptedRoundAdvanceSeq > 0;
                    long rSeq = hasRoundSeq ? _lastAcceptedRoundAdvanceSeq : 0L;

                    if (_protocolLiveAtkByMonster.Count > 0)
                    {
                        var staleAtk = new List<long>(_protocolLiveAtkByMonster.Count);
                        foreach (var kv in _protocolLiveAtkByMonster)
                        {
                            if (resetSeq > 0 && kv.Value.Seq > resetSeq) continue;
                            SnapshotMonsterExpectation sm = default;
                            bool hasSm = snapById != null && snapById.TryGetValue(kv.Key, out sm);
                            if (hasSm && sm.HasAttack && sm.Attack == kv.Value.Value)
                                continue;
                            bool mutatedThisRound = hasRoundSeq ? (kv.Value.Seq > rSeq) : isSameRoundReplaySeek;
                            if (mutatedThisRound || (hasSm && sm.HasAttack && sm.Attack != kv.Value.Value))
                                staleAtk.Add(kv.Key);
                        }
                        for (int i = 0; i < staleAtk.Count; i++) _protocolLiveAtkByMonster.Remove(staleAtk[i]);
                    }
                    if (_azusa1026DisabledNextTurnSeqByMonster.Count > 0)
                    {
                        var staleAz = new List<long>(_azusa1026DisabledNextTurnSeqByMonster.Count);
                        foreach (var kv in _azusa1026DisabledNextTurnSeqByMonster)
                        {
                            var latch = kv.Value;
                            if (latch == null) { staleAz.Add(kv.Key); continue; }
                            if (resetSeq > 0 && latch.HitSeq > resetSeq) continue;
                            SnapshotMonsterExpectation sm = default;
                            bool hasSm = snapById != null && snapById.TryGetValue(kv.Key, out sm);
                            if (hasSm && sm.HasHp && latch.TryGetCausalHpAtOrBefore(resetSeq, out int causalHp))
                            {
                                // V13-R1-H10: Rewinding only a later small hit (e.g. 100->75->74 then restoring 75 HP)
                                // STILL contains the disabling hit (75 <= 75), so keep the latch active! Only clear
                                // when the snapshot HP strictly exceeds BOTH causalHp AND every recorded disabling hit's post-HP!
                                if (sm.Hp > causalHp && !latch.HasDisablingHitAtOrAboveHp(resetSeq, sm.Hp))
                                    staleAz.Add(kv.Key);
                                else
                                {
                                    latch.PruneConsumedSamplesBefore(resetSeq);
                                    if (sm.Hp > causalHp && resetSeq > 0)
                                        latch.RecordHpSample(resetSeq, sm.Hp);
                                }
                            }
                            else
                            {
                                bool mutatedThisRound = hasRoundSeq ? (latch.HitSeq > rSeq) : isSameRoundReplaySeek;
                                if (mutatedThisRound)
                                    staleAz.Add(kv.Key);
                            }
                        }
                        for (int i = 0; i < staleAz.Count; i++) _azusa1026DisabledNextTurnSeqByMonster.Remove(staleAz[i]);
                    }
                }
            }
        }

        private void ClearV13UnitState(long unitId, long cutoffSeq = -1)
        {
            if (unitId <= 0) return;
            lock (_eventOrderLock)
            {
                // V13-R1-H9: Respect disappearance cutoff sequence so an older queued Disappear(seq=5) can NEVER
                // erase a newer post-snapshot incarnation's live ATK / hand / modity / disable / move steps (seq=7)!
                if (cutoffSeq <= 0 || (_protocolLiveAtkByMonster.TryGetValue(unitId, out var la) && la.Seq <= cutoffSeq))
                    _protocolLiveAtkByMonster.Remove(unitId);
                if (cutoffSeq <= 0 || (_protocolHandCardsByPlayer.TryGetValue(unitId, out var hc) && hc.Seq <= cutoffSeq))
                    _protocolHandCardsByPlayer.Remove(unitId);
                if (cutoffSeq <= 0 || (_protocolModityNumByPlayer.TryGetValue(unitId, out var mn) && mn.Seq <= cutoffSeq))
                    _protocolModityNumByPlayer.Remove(unitId);
                if (cutoffSeq <= 0 || (_lastEndedTurnByUnit.TryGetValue(unitId, out long end) && end <= cutoffSeq))
                    _lastEndedTurnByUnit.Remove(unitId);
                if (cutoffSeq <= 0 || (_azusa1026DisabledNextTurnSeqByMonster.TryGetValue(unitId, out var azs) && (azs == null || azs.HitSeq <= cutoffSeq)))
                    _azusa1026DisabledNextTurnSeqByMonster.Remove(unitId);
                if (_azusa1026ActiveTurnActorId == unitId && (cutoffSeq <= 0 || _azusa1026ActiveTurnStartSeq <= cutoffSeq))
                {
                    _azusa1026ActiveTurnActorId = 0;
                    _azusa1026ActiveTurnStartSeq = 0;
                }
                _last1040RecordedCastByMonster.Remove(unitId);
                if (cutoffSeq <= 0 || (_protocolMoveStepsByPlayer.TryGetValue(unitId, out var ms) && ms.RollEventSeq <= cutoffSeq))
                    _protocolMoveStepsByPlayer.Remove(unitId);
            }
        }

        private void PromotePendingSnapshotLandTypesLocked(int targetLayoutGen)
        {
            // Keep any deltas stamped strictly newer than the pending snapshot baseline on the new layout.
            var promoted = new Dictionary<int, (LandType Type, long Seq)>(_pendingSnapshotLandTypeByLand.Count + 4);
            foreach (var kv in _pendingSnapshotLandTypeByLand)
            {
                promoted[kv.Key] = kv.Value;
            }
            if (_protocolLandTypeLayoutGen == targetLayoutGen)
            {
                foreach (var kv in _protocolLandTypeByLand)
                {
                    if (!promoted.TryGetValue(kv.Key, out var cur) || kv.Value.Seq > cur.Seq)
                        promoted[kv.Key] = kv.Value;
                }
            }
            _protocolLandTypeByLand.Clear();
            foreach (var kv in promoted) _protocolLandTypeByLand[kv.Key] = kv.Value;
            _protocolLandTypeLayoutGen = targetLayoutGen;
            _pendingSnapshotLandTypeByLand.Clear();
            _protocolLandTypePendingBoardAck = false;
            _protocolLandTypePendingMapIndex = -1;
        }

        private void ConfirmPendingSnapshotLandTypesForBoard(int curLayoutGen)
        {
            lock (_eventOrderLock)
            {
                if (!_protocolLandTypePendingBoardAck) return;
                bool mapMatches = _protocolLandTypePendingMapIndex < 0 ||
                                  (_capturedMapIndex >= 0 && _capturedMapIndex == _protocolLandTypePendingMapIndex);
                if (mapMatches)
                {
                    PromotePendingSnapshotLandTypesLocked(curLayoutGen);
                    _appliedStateRevision++;
                }
            }
        }

        private void OnV13BoardTopologyChanged(int newLayoutGen)
        {
            lock (_eventOrderLock)
            {
                // V13-R1-M12: Mirror roadblock staging promotion so snapshot LandTypeOverride promotes ONLY onto its target map!
                bool promotePending =
                    _protocolLandTypePendingBoardAck &&
                    (_protocolLandTypePendingMapIndex < 0 ||
                     (_capturedMapIndex >= 0 && _capturedMapIndex == _protocolLandTypePendingMapIndex));
                bool retainPendingForUnmatched =
                    _protocolLandTypePendingBoardAck &&
                    _protocolLandTypePendingMapIndex >= 0 &&
                    !promotePending;
                if (promotePending)
                {
                    PromotePendingSnapshotLandTypesLocked(newLayoutGen);
                }
                else
                {
                    _protocolLandTypeByLand.Clear();
                    _protocolLandTypeLayoutGen = newLayoutGen;
                    if (!retainPendingForUnmatched)
                    {
                        _pendingSnapshotLandTypeByLand.Clear();
                        _protocolLandTypePendingBoardAck = false;
                        _protocolLandTypePendingMapIndex = -1;
                    }
                }
                _protocolMoveStepsByPlayer.Clear();
            }
        }

        private void OnLandTypeChangeNotify(LandTypeChangeS2C msg)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents || msg == null || msg.NodeId < 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            int layoutGen = AtomicRead(ref _layoutGeneration);
            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                if (!IsMatchingEventStamp(matchRoomId, matchStartTime, matchGen)) return;
                long seq = ++_nextEventSeq;
                ApplyProtocolLandTypeLocked(msg.NodeId, (LandType)msg.NewLandType, layoutGen, seq);
            }
        }

        private void ApplyProtocolLandTypeLocked(int nodeId, LandType newLandType, int layoutGen, long eventSeq)
        {
            if (nodeId < 0) return;
            // V13-R1-M12: When a new map snapshot is staged awaiting board validation, route intervening
            // 1119 / 1040 LandTypeChange deltas into the staged map merged by sequence instead of the outgoing map!
            if (_protocolLandTypePendingBoardAck)
            {
                if (!_pendingSnapshotLandTypeByLand.TryGetValue(nodeId, out var prevPending) || eventSeq >= prevPending.Seq)
                {
                    bool changedPending = !_pendingSnapshotLandTypeByLand.ContainsKey(nodeId) || prevPending.Type != newLandType;
                    _pendingSnapshotLandTypeByLand[nodeId] = (newLandType, eventSeq);
                    if (changedPending) _appliedStateRevision++;
                }
                return;
            }
            if (_protocolLandTypeLayoutGen != layoutGen)
            {
                _protocolLandTypeByLand.Clear();
                _protocolLandTypeLayoutGen = layoutGen;
            }
            if (!_protocolLandTypeByLand.TryGetValue(nodeId, out var prev) || eventSeq >= prev.Seq)
            {
                bool changed = !prev.Equals((newLandType, prev.Seq)) || !_protocolLandTypeByLand.ContainsKey(nodeId);
                _protocolLandTypeByLand[nodeId] = (newLandType, eventSeq);
                if (changed) _appliedStateRevision++;
            }
        }

        private static List<KeyValuePair<int, LandType>> ExtractSnapshotLandTypeOverrides(party.model.Room room)
        {
            if (room == null) return null;
            try
            {
                if (room.LandTypeOverride == null || room.LandTypeOverride.Count == 0) return null;
                var list = new List<KeyValuePair<int, LandType>>(room.LandTypeOverride.Count);
                foreach (var kv in room.LandTypeOverride)
                {
                    if (kv.Key >= 0) list.Add(new KeyValuePair<int, LandType>(kv.Key, (LandType)kv.Value));
                }
                return list;
            }
            catch { return null; }
        }

        private static List<KeyValuePair<long, int>> ExtractSnapshotHandCards(party.model.Room room)
        {
            if (room == null) return null;
            try
            {
                if (room.Players == null || room.Players.Count == 0) return null;
                var list = new List<KeyValuePair<long, int>>(room.Players.Count);
                for (int i = 0; i < room.Players.Count; i++)
                {
                    var pl = room.Players[i];
                    if (pl != null && pl.Id > 0 && pl.Hero != null && pl.Hero.Cards != null)
                        list.Add(new KeyValuePair<long, int>(pl.Id, pl.Hero.Cards.Count));
                }
                return list;
            }
            catch { return null; }
        }

        private static List<KeyValuePair<long, int>> ExtractSnapshotModityNums(party.model.Room room)
        {
            if (room == null) return null;
            try
            {
                if (room.Players == null || room.Players.Count == 0) return null;
                var list = new List<KeyValuePair<long, int>>(room.Players.Count);
                for (int i = 0; i < room.Players.Count; i++)
                {
                    var pl = room.Players[i];
                    if (pl != null && pl.Id > 0 && pl.Hero != null)
                        list.Add(new KeyValuePair<long, int>(pl.Id, pl.Hero.ModityNum));
                }
                return list;
            }
            catch { return null; }
        }

        private void ApplySnapshotV13State(
            long snapshotSeq,
            int snapshotMapId,
            int snapshotMapIndex,
            bool clearContinuousIncarnationState,
            List<KeyValuePair<int, LandType>> snapshotLandTypes,
            List<KeyValuePair<long, int>> snapshotHandCards,
            List<KeyValuePair<long, int>> snapshotModityNums,
            List<SnapshotMonsterExpectation> snapshotMonsters,
            int layoutGen,
            HashSet<long> changedIncarnationUnitIds = null)
        {
            lock (_eventOrderLock)
            {
                if (snapshotMapId > 0) _currentMapId = snapshotMapId;

                // V13-R1-M12 + H9: Stage snapshot LandTypeOverride against snapshotMapIndex when the new board
                // has not been validated yet, migrate post-snapshot deltas (Seq > snapshotSeq) into the staged map,
                // and NEVER overwrite newer post-snapshot deltas even on replay seeks!
                bool pendingBoardForSnapshot =
                    _pendingMapLayoutTransition ||
                    (snapshotMapIndex >= 0 && (_capturedMapIndex != snapshotMapIndex || _lastValidatedBoard == null));
                if (pendingBoardForSnapshot)
                {
                    PruneSequencedDictLocked(_pendingSnapshotLandTypeByLand, snapshotSeq);
                    if (snapshotLandTypes != null)
                    {
                        for (int i = 0; i < snapshotLandTypes.Count; i++)
                        {
                            var kv = snapshotLandTypes[i];
                            if (kv.Key >= 0 && (!_pendingSnapshotLandTypeByLand.TryGetValue(kv.Key, out var cur) || cur.Seq <= snapshotSeq))
                                _pendingSnapshotLandTypeByLand[kv.Key] = (kv.Value, snapshotSeq);
                        }
                    }
                    if (snapshotSeq > 0 && _protocolLandTypeByLand.Count > 0)
                    {
                        var migrated = new List<int>(4);
                        foreach (var kv in _protocolLandTypeByLand)
                        {
                            if (kv.Value.Seq > snapshotSeq)
                            {
                                if (!_pendingSnapshotLandTypeByLand.TryGetValue(kv.Key, out var cur) || kv.Value.Seq >= cur.Seq)
                                    _pendingSnapshotLandTypeByLand[kv.Key] = kv.Value;
                                migrated.Add(kv.Key);
                            }
                        }
                        for (int i = 0; i < migrated.Count; i++) _protocolLandTypeByLand.Remove(migrated[i]);
                    }
                    _protocolLandTypePendingBoardAck = true;
                    _protocolLandTypePendingMapIndex = snapshotMapIndex;
                }
                else
                {
                    // V13-R1-M12: Preserve any post-snapshot 1119 deltas (Seq > snapshotSeq) that arrived while
                    // _protocolLandTypePendingBoardAck was still true before this returning snapshot drained!
                    List<KeyValuePair<int, (LandType Type, long Seq)>> newerPendingLandTypes = null;
                    if (_pendingSnapshotLandTypeByLand.Count > 0)
                    {
                        foreach (var kv in _pendingSnapshotLandTypeByLand)
                        {
                            if (kv.Value.Seq > snapshotSeq)
                            {
                                if (newerPendingLandTypes == null) newerPendingLandTypes = new List<KeyValuePair<int, (LandType, long)>>(4);
                                newerPendingLandTypes.Add(kv);
                            }
                        }
                    }
                    _pendingSnapshotLandTypeByLand.Clear();
                    _protocolLandTypePendingBoardAck = false;
                    _protocolLandTypePendingMapIndex = -1;
                    if (_protocolLandTypeLayoutGen != layoutGen)
                    {
                        _protocolLandTypeByLand.Clear();
                        _protocolLandTypeLayoutGen = layoutGen;
                    }
                    else
                    {
                        PruneSequencedDictLocked(_protocolLandTypeByLand, snapshotSeq);
                    }
                    if (newerPendingLandTypes != null)
                    {
                        for (int i = 0; i < newerPendingLandTypes.Count; i++)
                        {
                            var kv = newerPendingLandTypes[i];
                            if (kv.Key >= 0 && (!_protocolLandTypeByLand.TryGetValue(kv.Key, out var cur) || kv.Value.Seq > cur.Seq))
                                _protocolLandTypeByLand[kv.Key] = kv.Value;
                        }
                    }
                    if (snapshotLandTypes != null)
                    {
                        for (int i = 0; i < snapshotLandTypes.Count; i++)
                        {
                            var kv = snapshotLandTypes[i];
                            if (kv.Key >= 0 && (!_protocolLandTypeByLand.TryGetValue(kv.Key, out var cur) || cur.Seq <= snapshotSeq))
                                _protocolLandTypeByLand[kv.Key] = (kv.Value, snapshotSeq);
                        }
                    }
                }

                // V13-R1-H9: Always prune ONLY pre-snapshot records (Seq <= snapshotSeq), preserving newer packets!
                PruneSequencedDictLocked(_protocolHandCardsByPlayer, snapshotSeq);
                PruneSequencedDictLocked(_protocolModityNumByPlayer, snapshotSeq);
                ClearV13MoveStepsBeforeSeqLocked(snapshotSeq, _continuousReplayActorId);

                if (clearContinuousIncarnationState)
                {
                    PruneSequencedDictLocked(_protocolLiveAtkByMonster, snapshotSeq);
                    PruneAzusaLatchDictLocked(_azusa1026DisabledNextTurnSeqByMonster, snapshotSeq);
                    if (snapshotSeq <= 0 || _azusa1026LastTurnEventSeq <= snapshotSeq)
                    {
                        _azusa1026ActiveTurnActorId = 0;
                        _azusa1026ActiveTurnStartSeq = 0;
                        _azusa1026LastTurnEventSeq = snapshotSeq > 0 ? snapshotSeq : 0;
                    }
                }
                else if (snapshotMonsters != null)
                {
                    // V13-R1-H10: Prune pre-snapshot ATK / Azusa disable state for units absent, dead, OR replaced
                    // with a new incarnation (changed UniqueNum/MonsterIndex/HeroId while reusing UnitId)!
                    var aliveIds = new HashSet<long>();
                    for (int i = 0; i < snapshotMonsters.Count; i++)
                    {
                        var sm = snapshotMonsters[i];
                        if (sm.UnitId > 0 && (!sm.HasHp || sm.Hp > 0)) aliveIds.Add(sm.UnitId);
                    }
                    var staleAtk = new List<long>();
                    foreach (var kv in _protocolLiveAtkByMonster)
                    {
                        if (kv.Value.Seq <= snapshotSeq &&
                            (!aliveIds.Contains(kv.Key) || (changedIncarnationUnitIds != null && changedIncarnationUnitIds.Contains(kv.Key))))
                            staleAtk.Add(kv.Key);
                    }
                    for (int i = 0; i < staleAtk.Count; i++) _protocolLiveAtkByMonster.Remove(staleAtk[i]);
                    var staleAzusa = new List<long>();
                    foreach (var kv in _azusa1026DisabledNextTurnSeqByMonster)
                    {
                        if (kv.Value == null || (kv.Value.HitSeq <= snapshotSeq &&
                            (!aliveIds.Contains(kv.Key) || (changedIncarnationUnitIds != null && changedIncarnationUnitIds.Contains(kv.Key)))))
                            staleAzusa.Add(kv.Key);
                    }
                    for (int i = 0; i < staleAzusa.Count; i++) _azusa1026DisabledNextTurnSeqByMonster.Remove(staleAzusa[i]);
                }

                if (snapshotHandCards != null)
                {
                    for (int i = 0; i < snapshotHandCards.Count; i++)
                    {
                        var kv = snapshotHandCards[i];
                        if (kv.Key > 0 && (!_protocolHandCardsByPlayer.TryGetValue(kv.Key, out var cur) || cur.Seq <= snapshotSeq))
                            _protocolHandCardsByPlayer[kv.Key] = (kv.Value, snapshotSeq);
                    }
                }
                if (snapshotModityNums != null)
                {
                    for (int i = 0; i < snapshotModityNums.Count; i++)
                    {
                        var kv = snapshotModityNums[i];
                        if (kv.Key > 0 && (!_protocolModityNumByPlayer.TryGetValue(kv.Key, out var cur) || cur.Seq <= snapshotSeq))
                            _protocolModityNumByPlayer[kv.Key] = (kv.Value, snapshotSeq);
                    }
                }
            }
        }

        private void OnV13TurnTransitionLocked(
            long nextActorId,
            long eventSeq,
            long matchRoomId,
            long matchStartTime,
            int matchGen,
            bool newRound = false)
        {
            if (!IsMatchingEventStamp(matchRoomId, matchStartTime, matchGen)) return;
            // V13-R1-M19: Enforce strict eventSeq monotonicity so an older queued ActionStart can NEVER
            // replay after a newer turn transition and prematurely consume Azusa's disable latch!
            if (eventSeq > 0 && eventSeq <= _azusa1026LastTurnEventSeq) return;

            long nextId = nextActorId > 0 ? nextActorId : 0L;
            if (_azusa1026ActiveTurnActorId > 0 && (newRound || _azusa1026ActiveTurnActorId != nextId))
            {
                // Empirical server ground truth (verified 89/89 across 1,800 replays, 0 exceptions):
                // Passive 10261101 fires a 1040 BUFF Update at the END of every Azusa turn that unconditionally
                // clears the disable latch — including >20 counterattack hits taken DURING Azusa's own turn
                // (1788713327156144 R5 F1573->R6 F1801, 1790173029549006 R11 F3431->R12 F3697,
                // 1795087707901953 R7 F2671->R8 F3103: 3/3 cast next turn!).
                // Any >20 hit taken DURING another actor's turn (same round 82/82 + cross-round 4/4:
                // 1789560680503339, 1790873539300593, 1794505407295182, 1795108010119700) persists across
                // 1015 RoundStart and disables her next turn (86/86 = 100%).
                // Preserve only hits with hitSeq > eventSeq (arrived AFTER the ending turn transition).
                _lastEndedTurnByUnit[_azusa1026ActiveTurnActorId] = eventSeq;
                if (_azusa1026DisabledNextTurnSeqByMonster.TryGetValue(_azusa1026ActiveTurnActorId, out var hitEntry) &&
                    (hitEntry == null || hitEntry.HitSeq <= 0 || eventSeq <= 0 || hitEntry.HitSeq <= eventSeq))
                {
                    _azusa1026DisabledNextTurnSeqByMonster.Remove(_azusa1026ActiveTurnActorId);
                }
                else if (hitEntry != null)
                {
                    for (int i = hitEntry.DisablingHits.Count - 1; i >= 0; i--)
                        if (hitEntry.DisablingHits[i].Seq <= eventSeq) hitEntry.DisablingHits.RemoveAt(i);
                    for (int i = hitEntry.HpSamples.Count - 1; i >= 0; i--)
                        if (hitEntry.HpSamples[i].Seq <= eventSeq) hitEntry.HpSamples.RemoveAt(i);
                }
            }
            if (newRound || nextId != _azusa1026ActiveTurnActorId)
            {
                _azusa1026ActiveTurnActorId = nextId;
                _azusa1026ActiveTurnStartSeq = eventSeq;
            }
            if (eventSeq > _azusa1026LastTurnEventSeq)
            {
                _azusa1026LastTurnEventSeq = eventSeq;
            }
        }

        private void ReconcilePlayerRollAtCheckpoint(long id, SnapshotPlayerExpectation player, int mapIndex, long resetSeq)
        {
            lock (_eventOrderLock)
            {
                if (!_protocolMoveStepsByPlayer.TryGetValue(id, out var roll) || roll.RollEventSeq > resetSeq) return;
                int lastNode = player.ProtocolNodeAtReceipt;
                if (lastNode < 0 && _snapshotPlayers != null && _snapshotPlayers.TryGetValue(id, out var prior))
                    lastNode = prior.NodeId;
                if (roll.LayoutGeneration != _layoutGeneration || (_snapshotPlayerMapIndex >= 0 && mapIndex != _snapshotPlayerMapIndex) ||
                    player.NodeId < 0 || (lastNode >= 0 && lastNode != player.NodeId))
                {
                    _protocolMoveStepsByPlayer.Remove(id);
                    return;
                }
                if (roll.LastNodeId < 0)
                {
                    roll.LastNodeId = player.NodeId;
                    _protocolMoveStepsByPlayer[id] = roll;
                }
            }
        }

        private bool IsDuplicateV13RollLocked(long playerId, int movePoint, int layoutGen, long room, long start, int generation)
        {
            return IsMatchingEventStamp(room, start, generation) &&
                _protocolMoveStepsByPlayer.TryGetValue(playerId, out var roll) &&
                roll.LayoutGeneration == layoutGen && roll.InitialMovePoint == movePoint;
        }

        private void RecordV13ThrowDiceMovePointLocked(
            long playerId,
            int movePoint,
            long eventSeq,
            int layoutGen,
            long matchRoomId,
            long matchStartTime,
            int matchGen)
        {
            if (playerId <= 0) return;
            if (!IsMatchingEventStamp(matchRoomId, matchStartTime, matchGen)) return;
            // V13-R1-M19: Enqueue dice-only turn transition to merge in strict unified Seq order during drain!
            if (_v13DiceTurnQueue.Count >= MaxQueuedEvents) _v13DiceTurnQueue.Dequeue();
            _v13DiceTurnQueue.Enqueue(new ProtocolTurnEvent
            {
                Seq = eventSeq,
                Kind = 4,
                ActorId = playerId,
                Round = -1,
                MatchRoomId = matchRoomId,
                MatchStartTime = matchStartTime,
                MatchGeneration = matchGen
            });
            // V13-R1-M17: Any dice-only turn by another player (even MovePoint == 0!) clears prior turns'
            // consumed-roll tombstones (e.g. P20) so P20's next genuine roll of the same value is never dropped!
            ClearV13MoveStepsBeforeSeqLocked(eventSeq, keepActorId: playerId);
            int standLand = -1;
            var ctx = AtomicRead(ref _combatCaptureContext);
            if (ctx != null && ctx.LayoutGeneration == layoutGen && ctx.UnitLandIds != null)
            {
                if (!ctx.UnitLandIds.TryGetValue(playerId, out standLand))
                    standLand = -1;
            }
            _protocolMoveStepsByPlayer[playerId] = new ProtocolMoveStepState
            {
                RemainingSteps = movePoint,
                InitialMovePoint = movePoint,
                LayoutGeneration = layoutGen,
                LastNodeId = standLand,
                LastPacketNodeIds = null,
                RollEventSeq = eventSeq,
                Valid = movePoint > 0
            };
        }

        private void RecordV13MoveS2CStepsLocked(
            MoveS2C mv,
            int layoutGen,
            long matchRoomId,
            long matchStartTime,
            int matchGen)
        {
            if (mv == null || mv.PlayerId <= 0) return;
            if (!IsMatchingEventStamp(matchRoomId, matchStartTime, matchGen)) return;
            if (!_protocolMoveStepsByPlayer.TryGetValue(mv.PlayerId, out var st) || !st.Valid || st.LayoutGeneration != layoutGen)
                return;
            if (mv.End)
            {
                // V13-R1-M17: Keep consumed-roll tombstone (Valid=false, ConsumedAnyEdge=true) through end of turn!
                st.RemainingSteps = 0;
                st.Valid = false;
                _protocolMoveStepsByPlayer[mv.PlayerId] = st;
                return;
            }
            if (mv.NodeIds == null || mv.NodeIds.Count == 0) return;

            int[] curPacketNodes = new int[mv.NodeIds.Count];
            for (int i = 0; i < mv.NodeIds.Count; i++) curPacketNodes[i] = mv.NodeIds[i];
            int firstNode = curPacketNodes[0];
            int lastNode = curPacketNodes[curPacketNodes.Length - 1];
            // R2-M3: Compare the FULL ordered NodeIds sequence (not just count + endpoints!) so distinct equal-length
            // loops such as [0,1,2,0] and [0,3,4,0] each consume their own edges while exact retransmissions deduplicate!
            if (st.LastPacketNodeIds != null &&
                AreIntArraysEqual(st.LastPacketNodeIds, curPacketNodes) &&
                st.LastNodeId == lastNode)
            {
                return;
            }

            int consumed = 0;
            int prev = st.LastNodeId;
            if (prev < 0)
            {
                if (curPacketNodes.Length <= 1)
                {
                    // Ambiguous single-node packet without known starting node: keep invalidated marker so duplicate 5022 cannot reinstate!
                    st.RemainingSteps = 0;
                    st.Valid = false;
                    _protocolMoveStepsByPlayer[mv.PlayerId] = st;
                    return;
                }
                prev = firstNode;
                for (int i = 1; i < curPacketNodes.Length; i++)
                {
                    int nid = curPacketNodes[i];
                    if (nid != prev)
                    {
                        consumed++;
                        prev = nid;
                    }
                }
            }
            else
            {
                for (int i = 0; i < curPacketNodes.Length; i++)
                {
                    int nid = curPacketNodes[i];
                    if (nid == prev) continue;
                    consumed++;
                    prev = nid;
                }
            }

            st.LastPacketNodeIds = curPacketNodes;
            if (consumed > 0)
            {
                st.RemainingSteps = Math.Max(0, st.RemainingSteps - consumed);
                st.LastNodeId = prev;
                if (st.RemainingSteps <= 0) st.Valid = false;
                _protocolMoveStepsByPlayer[mv.PlayerId] = st;
            }
            else
            {
                // R3-M5: Retain the observed starting node even when a multi-element packet consumed zero edges
                // (e.g. [1, 1] followed by [2]), so the next packet transitions cleanly instead of invalidating!
                if (st.LastNodeId < 0 && prev >= 0)
                {
                    st.LastNodeId = prev;
                }
                _protocolMoveStepsByPlayer[mv.PlayerId] = st;
            }
        }

        private void InvalidateV13MoveStepsForUnitLocked(long playerId, long orderSeq)
        {
            if (playerId <= 0) return;
            if (_protocolMoveStepsByPlayer.TryGetValue(playerId, out var st) && st.RollEventSeq <= orderSeq)
            {
                st.RemainingSteps = 0;
                st.Valid = false;
                _protocolMoveStepsByPlayer[playerId] = st;
            }
        }

        private void ClearV13MoveStepsBeforeSeqLocked(long boundarySeq, long keepActorId = 0)
        {
            if (_protocolMoveStepsByPlayer.Count == 0) return;
            if (boundarySeq <= 0 && keepActorId <= 0)
            {
                _protocolMoveStepsByPlayer.Clear();
                return;
            }
            var toRemove = new List<long>(_protocolMoveStepsByPlayer.Count);
            foreach (var kv in _protocolMoveStepsByPlayer)
            {
                // V13-R1-M17: Retain keepActorId's consumed-roll tombstone (!Valid) across duplicate same-actor 1026!
                if (keepActorId > 0 && kv.Key == keepActorId) continue;
                if (boundarySeq <= 0 || kv.Value.RollEventSeq <= boundarySeq)
                    toRemove.Add(kv.Key);
            }
            for (int i = 0; i < toRemove.Count; i++) _protocolMoveStepsByPlayer.Remove(toRemove[i]);
        }

        private void ClearV13MoveStepsForTurnChangeLocked(long matchRoomId, long matchStartTime, int matchGen, long boundarySeq = 0, long keepActorId = 0)
        {
            if (_protocolMoveStepsByPlayer.Count == 0) return;
            if (!IsMatchingEventStamp(matchRoomId, matchStartTime, matchGen)) return;
            ClearV13MoveStepsBeforeSeqLocked(boundarySeq, keepActorId);
        }

        // Main-thread prompt reduction and callback-side movement updates meet here. A queued
        // prompt or boundary must be drained before its budget can be paired with a prompt.
        internal bool TryGetAtomicProtocolMovePromptSnapshot(int layoutGeneration, out ActiveMovePrompt prompt,
            out int remainingSteps, out int protocolNodeId, out long movementSequence)
        {
            lock (_eventOrderLock)
            {
                prompt = default;
                remainingSteps = protocolNodeId = -1;
                movementSequence = _latestQueuedMovementSeq;
                if (!IsMainThreadOrUnbound() || layoutGeneration != _layoutGeneration ||
                    _pendingMapLayoutTransition || _movePromptQueue.Count != 0 || _protocolTurnQueue.Count != 0 ||
                    _v13DiceTurnQueue.Count != 0 || _presenceEventQueue.Count != 0 || !_activeMovePrompt.IsActive)
                    return false;
                prompt = _activeMovePrompt;
                movementSequence = Math.Max(movementSequence, prompt.EventSeq);
                if (_protocolMoveStepsByPlayer.TryGetValue(prompt.ActorPlayerId, out var roll) &&
                    roll.LayoutGeneration == layoutGeneration)
                {
                    movementSequence = Math.Max(movementSequence, roll.RollEventSeq);
                    if (roll.Valid)
                    {
                        remainingSteps = roll.RemainingSteps;
                        protocolNodeId = roll.LastNodeId;
                    }
                }
                return true;
            }
        }

        public bool TryGetProtocolRemainingSteps(long playerId, int curLayoutGen, out int remainingSteps)
        {
            remainingSteps = 0;
            if (playerId <= 0) return false;
            lock (_eventOrderLock)
            {
                // Collect moves immediately, but don't publish a queued 1026's budget
                // against the previous action before ordered reduction.
                if (_latestQueuedActionStartActorId == playerId && _latestQueuedActionStartSeq > _lastDrainedPresenceSeq)
                    return false;
                if (_protocolMoveStepsByPlayer.TryGetValue(playerId, out var st) &&
                    st.Valid && st.LayoutGeneration == curLayoutGen && st.RemainingSteps > 0)
                {
                    remainingSteps = st.RemainingSteps;
                    return true;
                }
            }
            return false;
        }

        private void ObserveV13AttrEffects(
            UpdateHeroAttrS2C attr,
            long rawCauseId,
            bool causeIsSkill,
            int curRound,
            int layoutGen,
            long matchRoomId,
            long matchStartTime,
            int matchGen,
            int requireCollectionEpoch = -1,
            long overrideEventSeq = 0,
            long overrideOrderSeq = 0)
        {
            if (attr == null || attr.EffectDatas == null) return;
            long ownerId = attr.PlayerId;

            lock (_eventOrderLock)
            {
                if (requireCollectionEpoch >= 0 && !CanPublishLocked(requireCollectionEpoch)) return;
                if (!IsMatchingEventStamp(matchRoomId, matchStartTime, matchGen)) return;

                int effRound = curRound;
                bool queuedRoundMatches = _latestQueuedRound >= 0 &&
                                          _latestQueuedRoundRoomId == matchRoomId &&
                                          _latestQueuedRoundTime == matchStartTime &&
                                          _latestQueuedRoundGen == matchGen;
                if (queuedRoundMatches && _latestQueuedRoundSeq > AtomicRead(ref _lastAppliedRoundEventSeq))
                {
                    effRound = _latestQueuedRound;
                }
                if (effRound <= 0) effRound = Math.Max(1, _roundTracker.EffectiveRoundNumber);

                // R2-M2: Deferred 1096 effects execute at flush order (overrideOrderSeq), NOT bundle receipt
                // (overrideEventSeq), so flushed ModifyNum/Card/Atk/LandType properly supersede earlier ordinary 1040s!
                long attrSeq = overrideOrderSeq > 0
                    ? overrideOrderSeq
                    : (overrideEventSeq > 0 ? overrideEventSeq : ++_nextEventSeq);
                bool AcceptRecipient(long id) => id > 0 && (overrideEventSeq <= 0 ||
                    !_incarnationGate.IsSupersededByClosure(id, overrideEventSeq));
                for (int i = 0; i < attr.EffectDatas.Count; i++)
                {
                    var eff = attr.EffectDatas[i];
                    if (eff == null) continue;

                    if (eff.LandTypeChange != null && eff.LandTypeChange.NodeId >= 0)
                    {
                        ApplyProtocolLandTypeLocked(eff.LandTypeChange.NodeId, (LandType)eff.LandTypeChange.NewLandType, layoutGen, attrSeq);
                    }

                    long placeId = ResolvePlaceRecipient(eff);
                    if (AcceptRecipient(placeId)) InvalidateV13MoveStepsForUnitLocked(placeId, attrSeq);

                    if (eff.Atk != null)
                    {
                        long atkId = eff.Atk.PlayerId > 0 ? eff.Atk.PlayerId : eff.PlayerId;
                        if (AcceptRecipient(atkId) && (!_protocolLiveAtkByMonster.TryGetValue(atkId, out var prevAtk) || attrSeq >= prevAtk.Seq))
                        {
                            _protocolLiveAtkByMonster[atkId] = (eff.Atk.CurrAtk, attrSeq);
                        }
                    }

                    if (eff.Card != null && eff.Card.Cards != null)
                    {
                        // V13-R1-M18: Prefer HeroCardChangeS2C.PlayerId (>0) over outer fallbacks so targeted discards update the victim!
                        long cardPid = eff.Card.PlayerId > 0 ? eff.Card.PlayerId : (eff.PlayerId > 0 ? eff.PlayerId : ownerId);
                        if (AcceptRecipient(cardPid) && (!_protocolHandCardsByPlayer.TryGetValue(cardPid, out var prevCards) || attrSeq >= prevCards.Seq))
                        {
                            _protocolHandCardsByPlayer[cardPid] = (eff.Card.Cards.Count, attrSeq);
                        }
                    }

                    if (eff.ModifyNum != null)
                    {
                        long modPid = eff.ModifyNum.PlayerId > 0 ? eff.ModifyNum.PlayerId : eff.PlayerId;
                        if (AcceptRecipient(modPid) && (!_protocolModityNumByPlayer.TryGetValue(modPid, out var prevMod) || attrSeq >= prevMod.Seq))
                        {
                            _protocolModityNumByPlayer[modPid] = (eff.ModifyNum.CurrNum, attrSeq);
                        }
                    }

                    if (eff.Hp != null)
                    {
                        long victimId = eff.PlayerId;
                        if (!AcceptRecipient(victimId) ||
                            (_lastEndedTurnByUnit.TryGetValue(victimId, out long ended) && attrSeq <= ended)) continue;
                        int dmg = Math.Max(-eff.Hp.ChangeHp, -eff.Hp.RealChangeHp);
                        int obsPostHp = eff.Hp.RealHp > 0 ? eff.Hp.RealHp : eff.Hp.CurrHp;
                        if (dmg > MonsterDiceModel.DreamSingleHitDisableThreshold)
                        {
                            if (!_azusa1026DisabledNextTurnSeqByMonster.TryGetValue(victimId, out var latch) || latch == null)
                            {
                                latch = new AzusaDisableLatch { HitSeq = attrSeq };
                                _azusa1026DisabledNextTurnSeqByMonster[victimId] = latch;
                            }
                            else if (attrSeq >= latch.HitSeq)
                            {
                                latch.HitSeq = attrSeq;
                            }
                            if (obsPostHp > 0)
                            {
                                latch.RecordDisablingHit(attrSeq, obsPostHp);
                                latch.RecordHpSample(attrSeq, obsPostHp);
                            }
                        }
                        else if (obsPostHp > 0 &&
                                 _azusa1026DisabledNextTurnSeqByMonster.TryGetValue(victimId, out var existingLatch) &&
                                 existingLatch != null && attrSeq >= existingLatch.HitSeq)
                        {
                            // V13-R1-H10: Append immutable (attrSeq, obsPostHp) sample instead of mutating an earlier
                            // hit's HP in-place, so snapshot causality is invariant to queue-drain timing!
                            existingLatch.RecordHpSample(attrSeq, obsPostHp);
                        }
                    }
                }

                // Fallback cast recorder for heroes that omit SkillCds on snapshots (100401) in case 1040 is witnessed without 5056.
                // V13-R1-M15 + M16 + R3-H3: Require Cause.S == Skill and full-width 64-bit ID in int range (never accept
                // Battle/HeroBuff or truncated 64-bit IDs), resolve unique skill without unsynchronized _memories reads,
                // use the overflow-aware enqueue path, and record deduplication ONLY after enqueue succeeds!
                if (AcceptRecipient(ownerId) && causeIsSkill && rawCauseId > 0 && rawCauseId <= int.MaxValue &&
                    MonsterDiceModel.IsModeledActiveSkillId((int)rawCauseId))
                {
                    int causeId = (int)rawCauseId;
                    int resolvedHero = MonsterDiceModel.ResolveHeroIdForActiveSkill(causeId, 0);
                    if (resolvedHero > 0 && MonsterDiceModel.OmitsSnapshotSkillCdKey(resolvedHero))
                    {
                        int defCd = MonsterDiceModel.GetDefaultModeledSkillCooldown(resolvedHero);
                        if (defCd > 0 &&
                            (!_last1040RecordedCastByMonster.TryGetValue(ownerId, out var prev) ||
                             prev.Round != effRound || prev.SkillId != causeId))
                        {
                            long seq = ++_nextEventSeq;
                            if (_skillQueue.Count >= MaxQueuedEvents)
                            {
                                var droppedSk = _skillQueue.Count > 0 ? _skillQueue.Dequeue() : null;
                                if (droppedSk != null)
                                {
                                    RecordStreamOverflowLocked(
                                        _skillQueueOverflows,
                                        droppedSk.EventSeq > 0 ? droppedSk.EventSeq : seq,
                                        droppedSk.MatchRoomId,
                                        droppedSk.MatchStartTime,
                                        droppedSk.MatchGeneration,
                                        droppedSk.CasterPlayerId);
                                }
                                else
                                {
                                    RecordStreamOverflowLocked(_skillQueueOverflows, seq, matchRoomId, matchStartTime, matchGen, ownerId);
                                }
                            }
                            _skillQueue.Enqueue(new SkillCastRecord
                            {
                                EventSeq = seq,
                                CapturedRound = effRound,
                                CasterPlayerId = ownerId,
                                SkillId = causeId,
                                // R2-H8: Fallback 1040 receipt MUST NOT claim HasExplicitCdPayload so an explicit
                                // wire 5056 SkillCds value (e.g. CD=1) always retains precedence over guessed default CD=3!
                                HasExplicitCdPayload = false,
                                AppliedCd = defCd,
                                IsSentinelCd = false,
                                FromRawProtocol = true,
                                MatchRoomId = matchRoomId,
                                MatchStartTime = matchStartTime,
                                MatchGeneration = matchGen,
                                LayoutGeneration = layoutGen,
                                TimestampSec = MonotonicSeconds()
                            });
                            _last1040RecordedCastByMonster[ownerId] = (effRound, causeId);
                        }
                    }
                }
            }
        }

        private readonly Dictionary<long, int> _knownMonsterHeroIdByUnit = new Dictionary<long, int>(16);

        private int ResolveCachedMonsterHeroId(long monsterId)
        {
            if (monsterId <= 0) return 0;
            if (_knownMonsterHeroIdByUnit.TryGetValue(monsterId, out int knownHero) && knownHero > 0)
                return knownHero;
            if (_snapshotMonsterIdentityByUnit.TryGetValue(monsterId, out var sid) && sid.HeroId > 0)
                return sid.HeroId;
            if (_memories.TryGetValue(monsterId, out var mem) && mem != null && mem.LastHeroId > 0)
                return mem.LastHeroId;
            return 0;
        }

        private static int TryReadLiveMapId()
        {
            try
            {
                if (!Tools.SimpleSingletonProvider<GameLogicManager>.hasInstance) return -1;
                var room = Tools.SimpleSingletonProvider<GameLogicManager>.inst.room;
                var info = room != null ? room.curRoomInfo : null;
                if (info == null) return -1;
                return info.MapId > 0 ? info.MapId : -1;
            }
            catch { return -1; }
        }

        private bool TryReadMonsterLiveAttack(BattlePlayerData pd, long monsterId, out int atk)
        {
            atk = -1;
            try
            {
                var prop = pd != null ? pd.Property : null;
                if (prop != null && prop.ATK != null)
                {
                    atk = prop.ATK.Value;
                    return true;
                }
            }
            catch { }
            lock (_eventOrderLock)
            {
                if (_protocolLiveAtkByMonster.TryGetValue(monsterId, out var patk))
                {
                    atk = patk.Value;
                    return true;
                }
            }
            return false;
        }

        private bool TryReadPlayerHandCardCount(BattlePlayerData pd, long playerId, RoomPlayer p, out int count)
        {
            count = -1;
            try
            {
                var cc = pd != null ? pd.cardContainer : null;
                if (cc != null)
                {
                    count = cc.CardCount;
                    return true;
                }
            }
            catch { }
            lock (_eventOrderLock)
            {
                if (_protocolHandCardsByPlayer.TryGetValue(playerId, out var pcnt))
                {
                    count = pcnt.Value;
                    return true;
                }
            }
            try
            {
                if (p != null && p.Hero != null && p.Hero.Cards != null)
                {
                    count = p.Hero.Cards.Count;
                    return true;
                }
            }
            catch { }
            return false;
        }

        private bool TryReadPlayerModityNum(long playerId, RoomPlayer p, out int modityNum)
        {
            modityNum = 0;
            lock (_eventOrderLock)
            {
                if (_protocolModityNumByPlayer.TryGetValue(playerId, out var pmod))
                {
                    modityNum = pmod.Value;
                    return true;
                }
            }
            try
            {
                if (p != null && p.Hero != null)
                {
                    modityNum = p.Hero.ModityNum;
                    return true;
                }
            }
            catch { }
            return false;
        }

        private bool IsAzusa1026DisabledThisRound(long monsterId, int heroId)
        {
            if (heroId != MonsterDiceModel.HeroIdDreamAzusa_1026 || monsterId <= 0) return false;
            lock (_eventOrderLock)
            {
                return _azusa1026DisabledNextTurnSeqByMonster.ContainsKey(monsterId);
            }
        }

        private void OverlayProtocolLandTypesIntoTileStops(Dictionary<int, TileStopFlags> nextStops, BoardGraph board, int curLayoutGen)
        {
            OverlayProtocolLandTypesIntoMaps(nextStops, board, curLayoutGen, nextLandTypes: null);
        }

        private void OverlayProtocolLandTypesIntoMaps(
            Dictionary<int, TileStopFlags> nextStops,
            BoardGraph board,
            int curLayoutGen,
            Dictionary<int, int> nextLandTypes)
        {
            const TileStopFlags LandTypeDerivedMask = TileStopFlags.OptionalFillingStation | TileStopFlags.BornTile;
            lock (_eventOrderLock)
            {
                if (_protocolLandTypeLayoutGen != curLayoutGen || _protocolLandTypeByLand.Count == 0) return;
                foreach (var kv in _protocolLandTypeByLand)
                {
                    if (board != null && !board.Contains(kv.Key)) continue;
                    if (nextLandTypes != null)
                        nextLandTypes[kv.Key] = (int)kv.Value.Type;
                    nextStops.TryGetValue(kv.Key, out var existing);
                    // R2-M10: Replace ALL mutually exclusive land-type-derived flags (FillingStation + BornTile)
                    // while preserving independent forced-stop land buffs (Roadblock / Gourd / Immortal Brew)!
                    var updated = existing & ~LandTypeDerivedMask;
                    if (kv.Value.Type == LandType.FillingStation)
                        updated |= TileStopFlags.OptionalFillingStation;
                    else if (kv.Value.Type == LandType.Born)
                        updated |= TileStopFlags.BornTile;

                    if (updated == TileStopFlags.None) nextStops.Remove(kv.Key);
                    else nextStops[kv.Key] = updated;
                }
            }
        }
    }
}
