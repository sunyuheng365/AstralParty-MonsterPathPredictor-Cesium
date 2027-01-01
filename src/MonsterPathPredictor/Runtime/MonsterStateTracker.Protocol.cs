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

        private void OnThrowDiceNotify(ThrowDiceS2C msg)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents || msg == null || msg.PlayerId <= 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            int layoutGen = AtomicRead(ref _layoutGeneration);
            // R9-H1 + R9-H4: Validate epoch, reserve EventSeq, assign DiceSeq, and enqueue ATOMICALLY
            // under _eventOrderLock -> _diceQueueLock so dice order strictly matches unified EventSeq!
            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                if (IsDuplicateV13RollLocked(msg.PlayerId, msg.MovePoint, layoutGen, matchRoomId, matchStartTime, matchGen)) return;
                ProbeBeforeTurnLocked();
                long eventSeq = ++_nextEventSeq;
                if (_latestQueuedActionStartActorId != msg.PlayerId &&
                    MatchesQueuedTurnIdentity(_latestQueuedActionStartRoomId, _latestQueuedActionStartTime, _latestQueuedActionStartGen,
                        matchRoomId, matchStartTime, matchGen))
                    _latestQueuedActionStartActorId = 0;
                RecordV13ThrowDiceMovePointLocked(
                    msg.PlayerId, msg.MovePoint, eventSeq, layoutGen, matchRoomId, matchStartTime, matchGen);
                lock (_diceQueueLock)
                {
                    int diceSeq = ++_totalDiceSeq;
                    if (_diceQueue.Count >= MaxQueuedEvents) _diceQueue.Dequeue();
                    _diceQueue.Enqueue(new DiceRollRecord
                    {
                        OwnerId = msg.PlayerId,
                        ActionStartSeq = _latestQueuedActionStartActorId == msg.PlayerId ? _latestQueuedActionStartSeq : 0,
                        MatchRoomId = matchRoomId,
                        MatchStartTime = matchStartTime,
                        MatchGeneration = matchGen,
                        DiceSeq = diceSeq,
                        EventSeq = eventSeq
                    });
                }
            }
        }

        private void EnqueueProtocolTurnLocked(ProtocolTurnEvent ev)
        {
            if (ev.Seq <= 0) ev.Seq = ++_nextEventSeq;
            if (_protocolTurnQueue.Count >= MaxQueuedEvents)
            {
                var droppedTurn = _protocolTurnQueue.Dequeue();
                if (droppedTurn.Kind == 1)
                {
                    // R1-M9 + R2-M7: Scope turn-queue overflow by match identity AND affected unit ID!
                    long droppedSeq = droppedTurn.Seq > 0 ? droppedTurn.Seq : ev.Seq;
                    RecordStreamOverflowLocked(
                        _turnQueueOverflows,
                        droppedSeq,
                        droppedTurn.MatchRoomId,
                        droppedTurn.MatchStartTime,
                        droppedTurn.MatchGeneration,
                        droppedTurn.ActorId);
                }
            }
            _protocolTurnQueue.Enqueue(ev);
        }

        // Same-round SyncRoom refreshes player flags without advancing the round clock.
        // This sequence belongs to the player snapshot accepted under _eventOrderLock.
        private long _latestQueuedPlayerSnapshotSeq;
        private int _latestQueuedPlayerSnapshotMapIndex = -1;
        private long _confirmedPlayerEndSeq;

        private void PublishLivePlayerActionEnd(long actorId)
        {
            lock (_eventOrderLock)
            {
                // The poll belongs to the drained turn. Never release a newer 1026 or
                // overwrite a checkpoint that arrived while the live roster was read.
                if (!_acceptEvents || _latestQueuedActionStartActorId != actorId ||
                    _latestQueuedActionStartSeq > _lastDrainedPresenceSeq ||
                    _latestQueuedPlayerSnapshotSeq > _lastDrainedPresenceSeq ||
                    _latestQueuedRoundSeq > _lastDrainedPresenceSeq ||
                    !IsMatchingEventStamp(_latestQueuedActionStartRoomId, _latestQueuedActionStartTime,
                        _latestQueuedActionStartGen)) return;
                _confirmedPlayerEndSeq = Math.Max(_confirmedPlayerEndSeq, _latestQueuedActionStartSeq);
            }
        }

        private void OnActionStartNotify(ActionStartNotifyS2C msg)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents || msg == null || msg.PlayerId <= 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                // A 1003 or 1113 can confirm the end of the checkpoint actor. Only the
                // first matching 1026 may consume it, before or after the checkpoint drains.
                bool sameReplayPlayer = _playersForReplay.TryGetValue(msg.PlayerId, out var replayPlayer) &&
                    _completedReplayRound > 0 && _completedReplayRound == _latestQueuedRound &&
                    IsMatchingEventStamp(matchRoomId, matchStartTime, matchGen) &&
                    MatchesQueuedTurnIdentity(_latestQueuedRoundRoomId, _latestQueuedRoundTime, _latestQueuedRoundGen,
                        matchRoomId, matchStartTime, matchGen);
                bool sameQueuedActor = _latestQueuedActionStartActorId == msg.PlayerId &&
                    MatchesQueuedTurnIdentity(_latestQueuedActionStartRoomId, _latestQueuedActionStartTime,
                        _latestQueuedActionStartGen, matchRoomId, matchStartTime, matchGen);
                bool previousMoveEnded = _queuedMoveEndedActorId == msg.PlayerId ||
                    (_actorForPlayerEnds == msg.PlayerId && _confirmedPlayerEndSeq > 0 &&
                     _confirmedPlayerEndSeq >= _latestQueuedActionStartSeq &&
                     IsMatchingEventStamp(matchRoomId, matchStartTime, matchGen)) ||
                    (sameReplayPlayer && replayPlayer.ActionEnd &&
                     _latestQueuedActionStartSeq <= Math.Max(_latestQueuedRoundSeq, _latestQueuedPlayerSnapshotSeq));
                if (sameQueuedActor && !previousMoveEnded) return;
                ProbeBeforeTurnLocked();
                _queuedMoveEndedActorId = 0;
                _confirmedPlayerEndSeq = 0;
                long seq = ++_nextEventSeq;
                EnqueueProtocolTurnLocked(new ProtocolTurnEvent
                {
                    Seq = seq,
                    Kind = 1,
                    ActorId = msg.PlayerId,
                    PreviousMoveEnded = previousMoveEnded,
                    Round = -1,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen
                });
                // R10-H3: Record latest queued action start so a combat receipt arriving before the next poll
                // binds to the new actor instead of an obsolete actor in CombatCaptureContext!
                if (sameReplayPlayer)
                {
                    replayPlayer.ActionEnd = false;
                    _playersForReplay[msg.PlayerId] = replayPlayer;
                }
                if (IsMatchingEventStamp(matchRoomId, matchStartTime, matchGen)) _actorForPlayerEnds = msg.PlayerId;
                _latestQueuedActionStartActorId = msg.PlayerId;
                _latestQueuedActionStartSeq = seq;
                _latestQueuedActionStartRoomId = matchRoomId;
                _latestQueuedActionStartTime = matchStartTime;
                _latestQueuedActionStartGen = matchGen;
                // Retire the consumed roll before an identical 5022 can arrive for an extra turn.
                ClearV13MoveStepsForTurnChangeLocked(matchRoomId, matchStartTime, matchGen, boundarySeq: seq,
                    keepActorId: previousMoveEnded ? 0 : msg.PlayerId);
            }
        }

        private void OnRoundStartNotify(RoundStartS2C msg)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents || msg == null || msg.Round < 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                ProbeBeforeTurnLocked();
                long seq = ++_nextEventSeq;
                EnqueueProtocolTurnLocked(new ProtocolTurnEvent
                {
                    Seq = seq,
                    Kind = 2,
                    ActorId = 0,
                    Round = msg.Round,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen
                });
                // V13-R1-M17 + M19: Ignore duplicate same-round notifications before drain verifies round advance!
                bool isDuplicateRound =
                    (MatchesQueuedTurnIdentity(_latestQueuedRoundRoomId, _latestQueuedRoundTime, _latestQueuedRoundGen, matchRoomId, matchStartTime, matchGen) &&
                     _latestQueuedRound >= 0 && msg.Round <= _latestQueuedRound) ||
                    (IsMatchingEventStamp(matchRoomId, matchStartTime, matchGen) &&
                     _roundTracker.LastObservedRound >= 0 && msg.Round <= _roundTracker.LastObservedRound);
                RecordQueuedRoundAdvanceLocked(msg.Round, seq, matchRoomId, matchStartTime, matchGen);
                if (!isDuplicateRound)
                {
                    ClearV13MoveStepsForTurnChangeLocked(matchRoomId, matchStartTime, matchGen, boundarySeq: seq);
                }
            }
        }

        private void OnGameRoundChangedNotify(GameRoundChangeS2C msg)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents || msg == null || msg.Round < 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                ProbeBeforeTurnLocked();
                long seq = ++_nextEventSeq;
                EnqueueProtocolTurnLocked(new ProtocolTurnEvent
                {
                    Seq = seq,
                    Kind = 2,
                    ActorId = 0,
                    Round = msg.Round,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen
                });
                bool isDuplicateRound =
                    (MatchesQueuedTurnIdentity(_latestQueuedRoundRoomId, _latestQueuedRoundTime, _latestQueuedRoundGen, matchRoomId, matchStartTime, matchGen) &&
                     _latestQueuedRound >= 0 && msg.Round <= _latestQueuedRound) ||
                    (IsMatchingEventStamp(matchRoomId, matchStartTime, matchGen) &&
                     _roundTracker.LastObservedRound >= 0 && msg.Round <= _roundTracker.LastObservedRound);
                RecordQueuedRoundAdvanceLocked(msg.Round, seq, matchRoomId, matchStartTime, matchGen);
                if (!isDuplicateRound)
                {
                    ClearV13MoveStepsForTurnChangeLocked(matchRoomId, matchStartTime, matchGen, boundarySeq: seq);
                }
            }
        }

        private static bool MatchesQueuedTurnIdentity(
            long qRoomId,
            long qStartTime,
            int qMatchGen,
            long matchRoomId,
            long matchStartTime,
            int matchGen)
        {
            if (qRoomId == 0 && qStartTime == 0)
                return qMatchGen == matchGen;
            if (matchRoomId == 0 && matchStartTime == 0)
                return qMatchGen == matchGen;
            return qRoomId == matchRoomId && qStartTime == matchStartTime;
        }

        private void RecordQueuedRoundAdvanceLocked(int round, long seq, long roomId, long startTime, int matchGen)
        {
            bool sameMatch = (_latestQueuedRoundRoomId == roomId && _latestQueuedRoundTime == startTime && _latestQueuedRoundGen == matchGen);
            if (!sameMatch || ReplayBoundaryRules.ShouldAcceptExplicitRoundAdvance(_latestQueuedRound, round))
            {
                _latestQueuedRound = round;
                _latestQueuedRoundSeq = seq;
                _latestQueuedRoundRoomId = roomId;
                _latestQueuedRoundTime = startTime;
                _latestQueuedRoundGen = matchGen;
                // A round start, player end and replay rewind can all precede one drain.
                // Retain identities so 1040 can flag the new round's end before a lower
                // replayed 5028 serial arrives. Never carry prior-round completions.
                if (round > _completedReplayRound &&
                    IsMatchingEventStamp(roomId, startTime, matchGen))
                {
                    _completedReplayRound = round;
                    _completedForReplay.Clear();
                    _confirmedPlayerEndSeq = 0;
                    if (_actorForPlayerEnds > 0) _actorForPlayerEnds = -1;
                    foreach (long id in new List<long>(_playersForReplay.Keys))
                    {
                        var player = _playersForReplay[id];
                        player.ActionEnd = false;
                        _playersForReplay[id] = player;
                    }
                }
                if (_latestQueuedActionStartRoomId == roomId &&
                    _latestQueuedActionStartTime == startTime &&
                    _latestQueuedActionStartGen == matchGen)
                {
                    _latestQueuedActionStartActorId = 0;
                    _latestQueuedActionStartSeq = seq;
                }
            }
        }

        private void RecordPresenceOverflowDiscardLocked(long droppedSeq, long roomId, long startTime, int matchGen)
        {
            if (droppedSeq <= 0) return;
            if (IsMatchingEventStamp(roomId, startTime, matchGen))
            {
                long prev = AtomicRead(ref _presenceOverflowDiscardSeq);
                if (droppedSeq > prev) AtomicWrite(ref _presenceOverflowDiscardSeq, droppedSeq);
            }
            var key = (roomId, startTime);
            if (!_presenceOverflowDiscardSeqByMatch.TryGetValue(key, out long prevMatchSeq) || droppedSeq > prevMatchSeq)
            {
                if (_presenceOverflowDiscardSeqByMatch.Count >= 8 && !_presenceOverflowDiscardSeqByMatch.ContainsKey(key))
                {
                    // Evict smallest sequence entry if dictionary fills across many rooms
                    (long, long) evictKey = default;
                    long minSeq = long.MaxValue;
                    foreach (var kv in _presenceOverflowDiscardSeqByMatch)
                    {
                        if (kv.Value < minSeq) { minSeq = kv.Value; evictKey = kv.Key; }
                    }
                    _presenceOverflowDiscardSeqByMatch.Remove(evictKey);
                }
                _presenceOverflowDiscardSeqByMatch[key] = droppedSeq;
            }
        }

        private static long ComputeSpawnPayloadHash(
            int heroId,
            int nodeId,
            int backId,
            int hp,
            bool hasHp,
            int maxHp,
            int monsterIndex,
            int uniqueNum,
            int[] frontIds)
        {
            return ReplayBoundaryRules.ComputeSpawnPayloadHash(
                heroId, nodeId, backId, hp, hasHp, maxHp, monsterIndex, uniqueNum, frontIds);
        }

        private long EnqueuePresenceEventLocked(
            PresenceEventKind kind,
            long unitId,
            long matchRoomId,
            long matchStartTime,
            int matchGen,
            long overrideSeq = 0,
            bool fromDeferredEffect = false,
            long linglingCaster = 0,
            int spawnHeroId = 0,
            int spawnMonsterType = 0,
            int spawnNodeId = -1,
            int spawnBackId = -1,
            int spawnHp = 0,
            bool hasSpawnHp = false,
            int spawnMaxHp = 0,
            int spawnMonsterIndex = 0,
            int spawnUniqueNum = 0,
            int[] spawnFrontIds = null,
            int snapshotRound = -1,
            int snapshotMapIndex = -1,
            int snapshotMapId = -1,
            int snapshotDifficulty = -1,
            long snapshotBossOrderSeq = 0,
            double timestampSec = 0.0,
            bool hasSnapshotPveBossActive = false,
            bool snapshotPveBossActive = false,
            bool isReplaySnapshotSeek = false,
            long snapshotActorId = 0,
            HashSet<long> snapshotUnitIds = null,
            Dictionary<long, SnapshotPlayerExpectation> snapshotPlayers = null,
            List<SnapshotMonsterExpectation> snapshotMonsters = null,
            List<LandBuffNodeDelta> snapshotRoadblocks = null,
            List<KeyValuePair<int, LandType>> snapshotLandTypeOverrides = null,
            List<KeyValuePair<long, int>> snapshotHandCards = null,
            List<KeyValuePair<long, int>> snapshotModityNums = null,
            long spawnLonelyPassiveBuffUid = 0,
            bool spawnHasLonelyHasteBuff = false,
            bool spawnHasObservedAddMove = false,
            int spawnObservedAddMove = 0,
            int spawnActiveSkillCdRemaining = 0,
            bool spawnActiveSkillCdKnown = true,
            MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind spawnSkillCdPayloadKind = MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.NotModeled)
        {
            // Caller MUST already hold _eventOrderLock!
            long pSeq = overrideSeq > 0 ? overrideSeq : ++_nextEventSeq;
            // D6-H6 + R4-M5: Advance overflow-coalescing epoch barriers AND clear enqueue-time 1040 cast dedup
            // strictly at snapshot and unit-incarnation boundaries so replacement monsters' 1040 receipts are
            // NEVER swallowed regardless of queue-drain timing!
            long presenceEpoch = 0;
            if (kind == PresenceEventKind.FullSnapshotReset)
            {
                _attrCoalescingEpoch++;
                _last1040RecordedCastByMonster.Clear();
            }
            else if (linglingCaster == 0 && (kind == PresenceEventKind.Disappear || kind == PresenceEventKind.Spawn) && unitId > 0)
            {
                _enqueuedUnitIncarnationEpoch.TryGetValue(unitId, out long prevUnitEpoch);
                presenceEpoch = prevUnitEpoch + 1L;
                _enqueuedUnitIncarnationEpoch[unitId] = presenceEpoch;
                _last1040RecordedCastByMonster.Remove(unitId);
            }
            long payloadHash = kind == PresenceEventKind.Spawn
                ? ComputeSpawnPayloadHash(spawnHeroId, spawnNodeId, spawnBackId, spawnHp, hasSpawnHp, spawnMaxHp, spawnMonsterIndex, spawnUniqueNum, spawnFrontIds)
                : 0L;
            if (kind == PresenceEventKind.Spawn &&
                spawnUniqueNum == 0 &&
                spawnMonsterIndex == 0 &&
                spawnSkillCdPayloadKind != MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.NotModeled)
            {
                unchecked
                {
                    payloadHash = (payloadHash * 1099511628211L) ^ ((int)spawnSkillCdPayloadKind + 1);
                    if (spawnSkillCdPayloadKind == MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.ExplicitKnown)
                        payloadHash = (payloadHash * 1099511628211L) ^ spawnActiveSkillCdRemaining;
                }
            }
            WeakReference receiptHeroRef = null;
            bool hasReceiptHeroRef = kind == PresenceEventKind.Disappear &&
                                     unitId > 0 &&
                                     TryCaptureObservedHeroRefOnMainThread(unitId, out receiptHeroRef);
            _presenceEventQueue.Add(new QueuedPresenceEvent
            {
                Seq = pSeq,
                Kind = kind,
                UnitId = unitId,
                UnitIncarnationEpoch = presenceEpoch,
                MatchRoomId = matchRoomId,
                MatchStartTime = matchStartTime,
                MatchGeneration = matchGen,
                ClosesPriorIncarnation = kind == PresenceEventKind.Disappear,
                ClosureSeq = kind == PresenceEventKind.Disappear ? pSeq : 0,
                FromDeferredEffect = fromDeferredEffect,
                LinglingCaster = linglingCaster,
                SpawnHeroId = spawnHeroId,
                SpawnMonsterType = spawnMonsterType,
                SpawnNodeId = spawnNodeId,
                SpawnBackId = spawnBackId,
                SpawnHp = spawnHp,
                HasSpawnHp = hasSpawnHp,
                SpawnMaxHp = spawnMaxHp,
                SpawnMonsterIndex = spawnMonsterIndex,
                SpawnUniqueNum = spawnUniqueNum,
                SpawnFrontNodeIds = spawnFrontIds,
                SpawnPayloadHash = payloadHash,
                SpawnLonelyPassiveBuffUid = spawnLonelyPassiveBuffUid,
                SpawnHasLonelyHasteBuff = spawnHasLonelyHasteBuff,
                SpawnHasObservedAddMove = spawnHasObservedAddMove,
                SpawnObservedAddMove = spawnObservedAddMove,
                SpawnActiveSkillCdRemaining = spawnActiveSkillCdRemaining,
                SpawnActiveSkillCdKnown = spawnActiveSkillCdKnown,
                SpawnSkillCdPayloadKind = spawnSkillCdPayloadKind,
                SnapshotRound = snapshotRound,
                SnapshotMapIndex = snapshotMapIndex,
                SnapshotTransitionVersion = _mapIndexTransitionVersion,
                SnapshotMapId = snapshotMapId,
                SnapshotDifficulty = snapshotDifficulty,
                SnapshotBossOrderSeq = snapshotBossOrderSeq,
                HasSnapshotPveBossActive = hasSnapshotPveBossActive,
                SnapshotPveBossActive = snapshotPveBossActive,
                IsReplaySnapshotSeek = isReplaySnapshotSeek,
                SnapshotActorId = snapshotActorId,
                SnapshotUnitIds = snapshotUnitIds,
                SnapshotPlayers = snapshotPlayers,
                SnapshotMonsters = snapshotMonsters,
                SnapshotRoadblocks = snapshotRoadblocks,
                SnapshotLandTypeOverrides = snapshotLandTypeOverrides,
                SnapshotHandCards = snapshotHandCards,
                SnapshotModityNums = snapshotModityNums,
                ObservedHeroRefAtReceipt = receiptHeroRef,
                HasObservedHeroRefAtReceipt = hasReceiptHeroRef,
                TimestampSec = timestampSec
            });
            if (_presenceEventQueue.Count > _presenceCompactionThreshold)
            {
                // Amortized, match-partitioned lossless compaction preserving turn barriers (so compaction
                // never folds a Disappear past an intervening ActionStart/RoundStart!), distinct spawn
                // boundaries, real spawn HP/MonsterIndex/UniqueNum metadata, and stamped snapshot boundaries!
                List<long> turnBarriers = null;
                if (_protocolTurnQueue.Count > 0)
                {
                    turnBarriers = new List<long>(_protocolTurnQueue.Count);
                    foreach (var tev in _protocolTurnQueue)
                    {
                        if (tev.Seq > 0 && tev.Kind != 4) turnBarriers.Add(tev.Seq);
                    }
                }
                var seqEvents = new List<SequencedPresenceEvent>(_presenceEventQueue.Count);
                var metaByKey = new Dictionary<(long Seq, long UnitId), QueuedPresenceEvent>(_presenceEventQueue.Count);
                var rawByUnit = new Dictionary<(long RoomId, long StartTime, int MatchGen, long UnitId), List<QueuedPresenceEvent>>();
                for (int i = 0; i < _presenceEventQueue.Count; i++)
                {
                    var ev = _presenceEventQueue[i];
                    metaByKey[(ev.Seq, ev.UnitId)] = ev;
                    // Never fold a temporary hide into a permanent closure or vice versa.
                    if (ev.LinglingCaster > 0)
                    {
                        if (turnBarriers == null) turnBarriers = new List<long>();
                        turnBarriers.Add(ev.Seq - 1);
                        turnBarriers.Add(ev.Seq);
                    }
                    if (ev.UnitId > 0 && (ev.Kind == PresenceEventKind.Spawn || ev.Kind == PresenceEventKind.Disappear))
                    {
                        var uKey = (ev.MatchRoomId, ev.MatchStartTime, ev.MatchGeneration, ev.UnitId);
                        if (!rawByUnit.TryGetValue(uKey, out var uList))
                        {
                            uList = new List<QueuedPresenceEvent>(2);
                            rawByUnit[uKey] = uList;
                        }
                        uList.Add(ev);
                    }
                    seqEvents.Add(new SequencedPresenceEvent(
                        ev.Seq,
                        ev.Kind,
                        ev.UnitId,
                        ev.MatchRoomId,
                        ev.MatchStartTime,
                        ev.MatchGeneration,
                        ev.ClosesPriorIncarnation,
                        ev.ClosureSeq,
                        ev.SpawnPayloadHash));
                }
                var compacted = UnitPresenceLedger.CompactSequencedEvents(seqEvents, turnBarriers, retainAmbiguousRespawns: true);
                var survivingSeqsByUnit = new Dictionary<(long RoomId, long StartTime, int MatchGen, long UnitId), List<long>>();
                for (int i = 0; i < compacted.Count; i++)
                {
                    var c = compacted[i];
                    if (c.UnitId <= 0) continue;
                    var uKey = (c.MatchRoomId, c.MatchStartTime, c.MatchGeneration, c.UnitId);
                    if (!survivingSeqsByUnit.TryGetValue(uKey, out var sList))
                    {
                        sList = new List<long>(2);
                        survivingSeqsByUnit[uKey] = sList;
                    }
                    sList.Add(c.Sequence);
                }
                _presenceEventQueue.Clear();
                for (int i = 0; i < compacted.Count; i++)
                {
                    var c = compacted[i];
                    metaByKey.TryGetValue((c.Sequence, c.UnitId), out var meta);
                    meta.Seq = c.Sequence;
                    meta.Kind = c.Kind;
                    meta.UnitId = c.UnitId;
                    meta.MatchRoomId = c.MatchRoomId;
                    meta.MatchStartTime = c.MatchStartTime;
                    meta.MatchGeneration = c.MatchGeneration;
                    meta.ClosesPriorIncarnation = c.ClosesPriorIncarnation;
                    meta.ClosureSeq = c.ClosureSeq;
                    meta.SpawnPayloadHash = c.SpawnPayloadHash;
                    if (c.UnitId > 0 && (c.Kind == PresenceEventKind.Spawn || c.Kind == PresenceEventKind.Disappear))
                    {
                        var uKey = (c.MatchRoomId, c.MatchStartTime, c.MatchGeneration, c.UnitId);
                        if (rawByUnit.TryGetValue(uKey, out var uList))
                        {
                            long prevSurvivorSeq = 0;
                            if (survivingSeqsByUnit.TryGetValue(uKey, out var sList))
                            {
                                for (int si = 0; si < sList.Count; si++)
                                {
                                    if (sList[si] < c.Sequence && sList[si] > prevSurvivorSeq)
                                        prevSurvivorSeq = sList[si];
                                }
                            }
                            List<FoldedDisappearRecord> earlierDisappears = null;
                            List<QueuedPresenceEvent> foldedSpawns = null;
                            void AddEarlierDisappear(FoldedDisappearRecord rec)
                            {
                                long effectiveSeq = rec.ClosureSeq > 0 ? rec.ClosureSeq : rec.Seq;
                                if (effectiveSeq <= 0 || effectiveSeq >= c.Sequence) return;
                                if (earlierDisappears == null) earlierDisappears = new List<FoldedDisappearRecord>(4);
                                earlierDisappears.Add(rec);
                            }
                            for (int ui = 0; ui < uList.Count; ui++)
                            {
                                var rawEv = uList[ui];
                                if (rawEv.Seq <= prevSurvivorSeq || rawEv.Seq >= c.Sequence) continue;
                                if (rawEv.CompactionEarlierDisappears != null)
                                {
                                    for (int di = 0; di < rawEv.CompactionEarlierDisappears.Count; di++)
                                        AddEarlierDisappear(rawEv.CompactionEarlierDisappears[di]);
                                }
                                if (rawEv.CompactionSupersededSpawns != null)
                                {
                                    if (foldedSpawns == null) foldedSpawns = new List<QueuedPresenceEvent>(4);
                                    foldedSpawns.AddRange(rawEv.CompactionSupersededSpawns);
                                }
                                if (rawEv.Kind == PresenceEventKind.Disappear)
                                {
                                    long dSeq = rawEv.ClosureSeq > 0 ? rawEv.ClosureSeq : rawEv.Seq;
                                    AddEarlierDisappear(new FoldedDisappearRecord
                                    {
                                        Seq = rawEv.Seq,
                                        ClosureSeq = dSeq,
                                        FromDeferredEffect = rawEv.FromDeferredEffect,
                                        LinglingCaster = rawEv.LinglingCaster,
                                        HideSubIndex = rawEv.HideSubIndex,
                                        ObservedHeroRefAtReceipt = rawEv.ObservedHeroRefAtReceipt,
                                        HasObservedHeroRefAtReceipt = rawEv.HasObservedHeroRefAtReceipt
                                    });
                                }
                                else if (rawEv.Kind == PresenceEventKind.Spawn)
                                {
                                    if (rawEv.ClosesPriorIncarnation && rawEv.ClosureSeq > 0)
                                    {
                                        AddEarlierDisappear(new FoldedDisappearRecord
                                        {
                                            Seq = rawEv.ClosureSeq,
                                            ClosureSeq = rawEv.ClosureSeq,
                                            FromDeferredEffect = rawEv.FromDeferredEffect,
                                            LinglingCaster = rawEv.LinglingCaster,
                                            HideSubIndex = rawEv.HideSubIndex,
                                            ObservedHeroRefAtReceipt = rawEv.ObservedHeroRefAtReceipt,
                                            HasObservedHeroRefAtReceipt = rawEv.HasObservedHeroRefAtReceipt
                                        });
                                    }
                                    var flatCopy = rawEv;
                                    flatCopy.ClosesPriorIncarnation = false;
                                    flatCopy.ClosureSeq = 0;
                                    flatCopy.CompactionEarlierDisappears = null;
                                    flatCopy.CompactionSupersededSpawns = null;
                                    if (foldedSpawns == null) foldedSpawns = new List<QueuedPresenceEvent>(4);
                                    foldedSpawns.Add(flatCopy);
                                }
                            }
                            if (meta.CompactionEarlierDisappears != null)
                            {
                                for (int di = 0; di < meta.CompactionEarlierDisappears.Count; di++)
                                    AddEarlierDisappear(meta.CompactionEarlierDisappears[di]);
                            }
                            if (meta.CompactionSupersededSpawns != null && meta.CompactionSupersededSpawns.Count > 0)
                            {
                                if (foldedSpawns == null) foldedSpawns = new List<QueuedPresenceEvent>(meta.CompactionSupersededSpawns);
                                else foldedSpawns.AddRange(meta.CompactionSupersededSpawns);
                            }
                            if (earlierDisappears != null && earlierDisappears.Count > 1)
                            {
                                earlierDisappears.Sort((a, b) =>
                                {
                                    long sa = a.ClosureSeq > 0 ? a.ClosureSeq : a.Seq;
                                    long sb = b.ClosureSeq > 0 ? b.ClosureSeq : b.Seq;
                                    return sa.CompareTo(sb);
                                });
                                int writeIdx = 1;
                                for (int ri = 1; ri < earlierDisappears.Count; ri++)
                                {
                                    long sCur = earlierDisappears[ri].ClosureSeq > 0 ? earlierDisappears[ri].ClosureSeq : earlierDisappears[ri].Seq;
                                    long sPrev = earlierDisappears[writeIdx - 1].ClosureSeq > 0 ? earlierDisappears[writeIdx - 1].ClosureSeq : earlierDisappears[writeIdx - 1].Seq;
                                    if (sCur != sPrev)
                                        earlierDisappears[writeIdx++] = earlierDisappears[ri];
                                    else if (!earlierDisappears[writeIdx - 1].HasObservedHeroRefAtReceipt && earlierDisappears[ri].HasObservedHeroRefAtReceipt)
                                        earlierDisappears[writeIdx - 1] = earlierDisappears[ri];
                                }
                                if (writeIdx < earlierDisappears.Count)
                                    earlierDisappears.RemoveRange(writeIdx, earlierDisappears.Count - writeIdx);
                                // R9-M9 + R10-H5: Cap folded earlier-disappear history per survivor; record highest discarded seq!
                                if (earlierDisappears.Count > MaxEarlierDisappearsPerSurvivor)
                                {
                                    int dropCount = earlierDisappears.Count - MaxEarlierDisappearsPerSurvivor;
                                    var droppedRec = earlierDisappears[dropCount - 1];
                                    long dropSeq = droppedRec.ClosureSeq > 0 ? droppedRec.ClosureSeq : droppedRec.Seq;
                                    RecordPresenceOverflowDiscardLocked(dropSeq, meta.MatchRoomId, meta.MatchStartTime, meta.MatchGeneration);
                                    earlierDisappears.RemoveRange(0, dropCount);
                                }
                            }
                            meta.CompactionEarlierDisappears = earlierDisappears;
                            if (foldedSpawns != null && foldedSpawns.Count > 1)
                            {
                                foldedSpawns.Sort((a, b) => a.Seq.CompareTo(b.Seq));
                                // R9-M9 + R10-H5: Cap folded superseded-spawn history per survivor and record highest discarded seq!
                                if (foldedSpawns.Count > MaxFoldedSpawnsPerSurvivor)
                                {
                                    int dropCount = foldedSpawns.Count - MaxFoldedSpawnsPerSurvivor;
                                    for (int di = 0; di < dropCount; di++)
                                        RecordPresenceOverflowDiscardLocked(foldedSpawns[di].Seq, foldedSpawns[di].MatchRoomId, foldedSpawns[di].MatchStartTime, foldedSpawns[di].MatchGeneration);
                                    foldedSpawns.RemoveRange(0, dropCount);
                                }
                            }
                            meta.CompactionSupersededSpawns = foldedSpawns;
                        }
                    }
                    _presenceEventQueue.Add(meta);
                }
                // R9-M9 + R10-H5: Enforce strict retained memory ceiling and record highest discarded sequence per match!
                // An older snapshot (seq < maxDiscardedSeq) will NOT clear the overflow gate!
                if (_presenceEventQueue.Count > MaxRetainedPresenceRecords)
                {
                    int latestSnapshotIdx = -1;
                    for (int i = _presenceEventQueue.Count - 1; i >= 0; i--)
                    {
                        if (_presenceEventQueue[i].Kind == PresenceEventKind.FullSnapshotReset)
                        {
                            latestSnapshotIdx = i;
                            break;
                        }
                    }
                    int keepStart = _presenceEventQueue.Count - MaxRetainedPresenceRecords;
                    if (latestSnapshotIdx >= 0 && latestSnapshotIdx < keepStart)
                    {
                        var snapEv = _presenceEventQueue[latestSnapshotIdx];
                        for (int di = 0; di <= keepStart; di++)
                        {
                            if (di == latestSnapshotIdx) continue;
                            var dropped = _presenceEventQueue[di];
                            RecordPresenceOverflowDiscardLocked(dropped.Seq, dropped.MatchRoomId, dropped.MatchStartTime, dropped.MatchGeneration);
                        }
                        _presenceEventQueue.RemoveRange(0, keepStart + 1);
                        _presenceEventQueue.Insert(0, snapEv);
                    }
                    else
                    {
                        for (int di = 0; di < keepStart; di++)
                        {
                            var dropped = _presenceEventQueue[di];
                            RecordPresenceOverflowDiscardLocked(dropped.Seq, dropped.MatchRoomId, dropped.MatchStartTime, dropped.MatchGeneration);
                        }
                        _presenceEventQueue.RemoveRange(0, keepStart);
                    }
                }
                int nextThreshold = Math.Max(MaxQueuedEvents, _presenceEventQueue.Count * 2);
                _presenceCompactionThreshold = Math.Min(MaxRetainedPresenceRecords, nextThreshold);
            }
            return pSeq;
        }

        private void OnFullRoomSnapshotNotify(party.model.Room room)
        {
            OnFullRoomSnapshotNotifyCore(room, isReplaySnapshotSeek: false);
        }

        private void OnReplaySnapshotPacket(ReplaySnapshotS2C packet)
        {
            if (packet.PlayerId > 0)
                OnFullRoomSnapshotNotifyCore(packet.Room, isReplaySnapshotSeek: true, packet.PlayerId);
            else
                OnReplaySnapshotNotify(packet.Room);
        }

        private void OnReplaySnapshotNotify(party.model.Room room)
        {
            OnFullRoomSnapshotNotifyCore(room, isReplaySnapshotSeek: true);
        }

        private void OnFullRoomSnapshotNotifyCore(party.model.Room room, bool isReplaySnapshotSeek, long replayActorId = 0)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents || room == null) return;
            long matchRoomId = room.Id;
            long matchStartTime = room.StartTime;
            if (matchRoomId == 0 && matchStartTime == 0)
            {
                TryStampCurrentMatch(out matchRoomId, out matchStartTime);
            }
            int matchGen = AtomicRead(ref _matchGeneration);
            int snapshotRound = room.Round >= 0 ? room.Round : AtomicRead(ref _combatCaptureContext).CurrentRound;
            // Capture receipt-order domain for snapshot boss assignments alongside OnFightResolved/OnBattleUpdate!
            // Carry room.MapIndex, room.PveBossActive, and room.Monsters membership inside the match-stamped
            // snapshot record so an incoming other-room packet NEVER mutates active state before match acceptance (D3-H4, D3-H8).
            long snapshotBossOrderSeq = Interlocked.Increment(ref _bossOrderSeq);
            int snapshotMapIndex = room.MapIndex;
            int snapshotMapId = room.MapId > 0 ? room.MapId : -1;
            int snapshotDifficulty = room.Difficulty >= 0 ? room.Difficulty : -1;
            bool snapshotPveBossActive = room.PveBossActive;
            var snapshotRoadblocks = ExtractSnapshotRoadblocks(room);
            var snapshotLandTypeOverrides = ExtractSnapshotLandTypeOverrides(room);
            var snapshotHandCards = ExtractSnapshotHandCards(room);
            var snapshotModityNums = ExtractSnapshotModityNums(room);
            var snapshotUnitIds = new HashSet<long>();
            var snapshotPlayers = new Dictionary<long, SnapshotPlayerExpectation>(room.Players.Count);
            foreach (var player in room.Players)
            {
                if (player == null || player.Id <= 0) continue;
                snapshotUnitIds.Add(player.Id);
                var hero = player.Hero;
                if (hero == null) continue;
                snapshotPlayers[player.Id] = new SnapshotPlayerExpectation
                {
                    HeroId = hero.HeroId,
                    UniqueNum = hero.UniqueNum,
                    NodeId = hero.NodeId,
                    ProtocolNodeAtReceipt = -1,
                    ActionEnd = hero.ActionEnd,
                    Hp = hero.Hp,
                    MaxHp = hero.MaxHp
                };
            }
            var snapshotMonsters = new List<SnapshotMonsterExpectation>(room.Monsters != null ? room.Monsters.Count : 0);
            if (room.Monsters != null)
            {
                for (int i = 0; i < room.Monsters.Count; i++)
                {
                    var m = room.Monsters[i];
                    if (m == null || m.Id <= 0) continue;
                    var hero = m.Hero;
                    int heroId = hero != null ? hero.HeroId : 0;
                    int cdRem = -1;
                    bool cdKnown = false;
                    var cdKind = MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.NotModeled;
                    if (hero != null && MonsterDiceModel.HasUpcomingModeledActiveSkill(heroId))
                    {
                        cdKind = MonsterSkillCooldownTracker.ClassifySnapshotSkillCd(heroId, hero.SkillCds, out cdRem, out cdKnown);
                        if (!cdKnown && !isReplaySnapshotSeek && snapshotRound <= 1 &&
                            cdKind == MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.MissingKey &&
                            MonsterDiceModel.OmitsSnapshotSkillCdKey(heroId))
                        {
                            cdRem = 0;
                            cdKnown = true;
                        }
                    }
                    long lonelyPassiveUid = 0;
                    bool hasLonelyHaste = false;
                    int initialAddMove = 0;
                    bool hasInitialAddMove = false;
                    if (hero != null && heroId == MonsterDiceModel.HeroIdLonelyBoss_1048)
                    {
                        ExtractLonelyBuffInfo(hero, out lonelyPassiveUid, out hasLonelyHaste);
                        hasInitialAddMove = TryExtractHeroSnapshotAddMove(hero, out initialAddMove);
                    }
                    int snapshotAtk = 0;
                    bool hasSnapshotAtk = false;
                    if (hero != null && hero.Attack > 0)
                    {
                        int sumAtkAdd = 0;
                        if (hero.AdditionAttrs != null)
                        {
                            foreach (var aKv in hero.AdditionAttrs)
                            {
                                if (aKv.Value != null) sumAtkAdd += aKv.Value.Attack;
                            }
                        }
                        snapshotAtk = Math.Max(0, hero.Attack + sumAtkAdd);
                        hasSnapshotAtk = true;
                    }
                    snapshotUnitIds.Add(m.Id);
                    snapshotMonsters.Add(new SnapshotMonsterExpectation
                    {
                        UnitId = m.Id,
                        HeroId = heroId,
                        MonsterType = hero != null ? (int)hero.MonsterType : 0,
                        NodeId = hero != null ? hero.NodeId : -1,
                        Hp = hero != null ? hero.Hp : 0,
                        MaxHp = hero != null ? hero.MaxHp : 0,
                        // D5-H10: Match live HP-evidence rule (Hp > 0 || MaxHp > 0) so a sparse snapshot with
                        // unset Hp=0/MaxHp=0 never masks an alive listed attacker as dead!
                        HasHp = hero != null && (hero.Hp > 0 || hero.MaxHp > 0),
                        Attack = snapshotAtk,
                        HasAttack = hasSnapshotAtk,
                        ActiveSkillCdRemaining = cdRem,
                        ActiveSkillCdKnown = cdKnown,
                        ActiveSkillCdPayloadKind = cdKind,
                        LonelyPassiveBuffUid = lonelyPassiveUid,
                        HasLonelyHasteBuff = hasLonelyHaste,
                        InitialAddMove = initialAddMove,
                        HasInitialAddMove = hasInitialAddMove,
                        MonsterIndex = hero != null ? hero.MonsterIndex : 0,
                        UniqueNum = hero != null ? hero.UniqueNum : 0,
                        HasActionEnd = hero != null,
                        ActionEnd = hero != null && hero.ActionEnd
                    });
                }
            }
            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                ProbeConsumedSkillMoveTilesLocked();
                // A later walk can update LastNodeId/TargetNodeId before this checkpoint is drained.
                // Prefer the in-flight protocol walk target (which tracks End=true destinations too).
                foreach (var kv in _protocolMoveStepsByPlayer)
                {
                    if (!snapshotPlayers.TryGetValue(kv.Key, out var player)) continue;
                    player.ProtocolNodeAtReceipt = kv.Value.LastNodeId;
                    snapshotPlayers[kv.Key] = player;
                }
                foreach (var kv in _inFlightProtocolWalkByPlayer)
                {
                    if (kv.Value.LayoutGeneration != _layoutGeneration || kv.Value.TargetNodeId < 0) continue;
                    if (!snapshotPlayers.TryGetValue(kv.Key, out var player)) continue;
                    player.ProtocolNodeAtReceipt = kv.Value.TargetNodeId;
                    snapshotPlayers[kv.Key] = player;
                }
                // An omitted identity in a continuous checkpoint must not hide a later
                // same-hero replacement or make it look like the previous player rewound.
                if (snapshotRound > 0 && snapshotRound == _completedReplayRound &&
                    IsMatchingEventStamp(matchRoomId, matchStartTime, matchGen))
                {
                    foreach (var prior in _playersForReplay)
                    {
                        if (!isReplaySnapshotSeek && (prior.Key != _latestQueuedActionStartActorId ||
                            _pendingMapLayoutTransition || _latestQueuedPlayerSnapshotMapIndex != snapshotMapIndex)) continue;
                        if (prior.Value.UniqueNum <= 0 || !snapshotPlayers.TryGetValue(prior.Key, out var current) ||
                            current.UniqueNum > 0 || current.HeroId != prior.Value.HeroId) continue;
                        current.UniqueNum = prior.Value.UniqueNum;
                        snapshotPlayers[prior.Key] = current;
                    }
                }
                long snapSeq = EnqueuePresenceEventLocked(
                    PresenceEventKind.FullSnapshotReset,
                    0,
                    matchRoomId,
                    matchStartTime,
                    matchGen,
                    snapshotRound: snapshotRound,
                    snapshotMapIndex: snapshotMapIndex,
                    snapshotMapId: snapshotMapId,
                    snapshotDifficulty: snapshotDifficulty,
                    snapshotBossOrderSeq: snapshotBossOrderSeq,
                    hasSnapshotPveBossActive: true,
                    snapshotPveBossActive: snapshotPveBossActive,
                    isReplaySnapshotSeek: isReplaySnapshotSeek,
                    snapshotActorId: snapshotUnitIds.Contains(replayActorId) ? replayActorId : 0,
                    snapshotUnitIds: snapshotUnitIds,
                    snapshotPlayers: snapshotPlayers,
                    snapshotMonsters: snapshotMonsters,
                    snapshotRoadblocks: snapshotRoadblocks,
                    snapshotLandTypeOverrides: snapshotLandTypeOverrides,
                    snapshotHandCards: snapshotHandCards,
                    snapshotModityNums: snapshotModityNums);
                if (isReplaySnapshotSeek || (snapshotRound > 0 && snapshotRound < Math.Max(_latestQueuedRound, _roundTracker.LastObservedRound)))
                    _pendingCombatSnapshotSeq = snapSeq;
                // Reset serial-number watermarks at receipt, before replayed lower SNs arrive.
                if (snapshotRound > 0 && IsMatchingEventStamp(matchRoomId, matchStartTime, matchGen))
                {
                    bool backward = snapshotRound < Math.Max(_latestQueuedRound, _roundTracker.LastObservedRound);
                    if (backward || (isReplaySnapshotSeek &&
                        (RewindsCompletedMonsterLocked(snapshotRound, snapshotMonsters) ||
                         (snapshotRound == _completedReplayRound &&
                          RewindsCompletedPlayer(_playersForReplay, snapshotPlayers,
                              endedActorBeforeRoster: _confirmedPlayerEndSeq > 0 ? _actorForPlayerEnds : 0)))))
                        ResetReplayPlaybackMoveTrackingLocked(snapSeq);

                    // Several checkpoints can arrive before a single drain. Compare each with its
                    // immediate predecessor and ignore lagging snapshots of a provisional round.
                    if (backward || snapshotRound >= _completedReplayRound)
                    {
                        // A 1026 may follow this SyncRoom before drain. A replacement or
                        // layout change must be able to start even with the same player ID.
                        long actor = _latestQueuedActionStartActorId;
                        if (!isReplaySnapshotSeek && actor > 0 &&
                            MatchesQueuedTurnIdentity(_latestQueuedActionStartRoomId, _latestQueuedActionStartTime,
                                _latestQueuedActionStartGen, matchRoomId, matchStartTime, matchGen))
                        {
                            bool wasPlayer = _playersForReplay.TryGetValue(actor, out var prior);
                            bool isPlayer = snapshotPlayers.TryGetValue(actor, out var current);
                            bool replaced = wasPlayer && (!SamePlayerIncarnation(prior, current) ||
                                (_latestQueuedPlayerSnapshotMapIndex >= 0 && _latestQueuedPlayerSnapshotMapIndex != snapshotMapIndex));
                            if ((wasPlayer || isPlayer) && (!isPlayer || snapshotRound != _latestQueuedRound ||
                                _pendingMapLayoutTransition || replaced))
                                _latestQueuedActionStartActorId = 0;
                        }
                        if (isReplaySnapshotSeek)
                        {
                            if (replayActorId > 0 && snapshotUnitIds.Contains(replayActorId))
                                _actorForPlayerEnds = replayActorId;
                            else if (snapshotRound != _completedReplayRound || !snapshotUnitIds.Contains(_actorForPlayerEnds))
                                _actorForPlayerEnds = 0;
                        }
                        _completedReplayRound = snapshotRound;
                        _confirmedPlayerEndSeq = 0;
                        _latestQueuedPlayerSnapshotSeq = snapSeq;
                        _latestQueuedPlayerSnapshotMapIndex = snapshotMapIndex;
                        _completedForReplay.Clear();
                        _playersForReplay.Clear();
                        foreach (var entry in snapshotPlayers)
                            _playersForReplay[entry.Key] = entry.Value;
                        foreach (var sm in snapshotMonsters)
                            if (sm.UnitId > 0 && sm.HasActionEnd && sm.ActionEnd)
                                _completedForReplay[sm.UnitId] = (sm.HeroId, sm.MonsterIndex, sm.UniqueNum);
                    }
                }
                if (room.LandBuffs != null)
                {
                    int snapLayoutGen = AtomicRead(ref _layoutGeneration);
                    var bucket = FindOrCreateDelayedSiteBucketForWriteLocked(matchRoomId, matchStartTime, matchGen, snapLayoutGen);
                    bucket.SnapshotMapIndex = snapshotMapIndex;
                    ReplaceDelayedSiteFromSnapshotLocked(matchRoomId, matchStartTime, matchGen, snapLayoutGen, snapSeq, snapshotRoadblocks);
                }
                if (snapshotRound >= 0)
                {
                    if (isReplaySnapshotSeek)
                    {
                        // D3-L3: An explicit 1113 replay seek can jump backward to an earlier round.
                        _latestQueuedRound = snapshotRound;
                        _latestQueuedRoundSeq = snapSeq;
                        _latestQueuedRoundRoomId = matchRoomId;
                        _latestQueuedRoundTime = matchStartTime;
                        _latestQueuedRoundGen = matchGen;
                        if (_latestQueuedActionStartRoomId == matchRoomId &&
                            _latestQueuedActionStartTime == matchStartTime &&
                            _latestQueuedActionStartGen == matchGen)
                        {
                            _latestQueuedActionStartActorId = 0;
                            _latestQueuedActionStartSeq = snapSeq;
                        }
                    }
                    else
                    {
                        RecordQueuedRoundAdvanceLocked(snapshotRound, snapSeq, matchRoomId, matchStartTime, matchGen);
                    }
                }
                EnqueueProtocolTurnLocked(new ProtocolTurnEvent
                {
                    Kind = 3,
                    ActorId = 0,
                    Round = snapshotRound,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen
                });
            }
        }

        private void OnBossSleepNotify(BossSleepS2C msg)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents || msg == null || msg.PlayerId <= 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                long seq = ++_nextEventSeq;
                if (_bossPhaseQueue.Count >= MaxQueuedEvents) _bossPhaseQueue.Dequeue();
                _bossPhaseQueue.Enqueue(new BossPhaseEvent
                {
                    Seq = seq,
                    UnitId = msg.PlayerId,
                    IsSleep = true,
                    IsMapWideWake = false,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen
                });
            }
        }

        private void OnMapEventNotify(MapEventS2C msg)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents || msg == null) return;
            // Verified across 1,200 real replays (25 Pirate King 1004 matches, 200/200 turns):
            // Map events 32004 and 32009 ("恐怖追击") wake Pirate King 1004 from dormant sleep.
            if (msg.EventId != 32004 && msg.EventId != 32009) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                long seq = ++_nextEventSeq;
                if (_bossPhaseQueue.Count >= MaxQueuedEvents) _bossPhaseQueue.Dequeue();
                _bossPhaseQueue.Enqueue(new BossPhaseEvent
                {
                    Seq = seq,
                    UnitId = 0,
                    IsSleep = false,
                    IsMapWideWake = true,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen
                });
            }
        }

        private void OnGameMove(long playerId, int nodeCount, bool isEnd)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents || playerId <= 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            int layoutGen = AtomicRead(ref _layoutGeneration);
            double recvSec = MonotonicSeconds();
            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                ProbeConsumedSkillMoveTilesLocked();
                bool hadPairedRaw5028 = TryDequeueUnpairedRaw5028SeqLocked(playerId, out long rawMoveSeq);
                if (isEnd && !hadPairedRaw5028 &&
                    (_latestQueuedActionStartActorId == 0 || playerId == _latestQueuedActionStartActorId))
                {
                    _queuedMoveEndedActorId = playerId;
                }
                long seq = ++_nextEventSeq;
                if (seq > AtomicRead(ref _latestQueuedMovementSeq)) AtomicWrite(ref _latestQueuedMovementSeq, seq);
                if (_moveWalkQueue.Count >= MaxQueuedEvents) _moveWalkQueue.Dequeue();
                _moveWalkQueue.Enqueue(new MoveWalkRecord
                {
                    Seq = seq,
                    UnitId = playerId,
                    IsMoveEnd = isEnd,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen,
                    LayoutGeneration = layoutGen,
                    TimestampSec = recvSec
                });
                long maxPromptSeqToClear = hadPairedRaw5028 ? rawMoveSeq : 0L;
                EnqueueMovePromptClearLocked(
                    playerId,
                    matchRoomId,
                    matchStartTime,
                    matchGen,
                    layoutGen,
                    maxPromptSeqToClear: maxPromptSeqToClear);
            }
        }

        private void OnMapIndexChangedNotify(MapIndexChangeS2C msg)
        {
            // R9-H1: Capture collection & match-handoff epochs BEFORE entering _eventOrderLock so an in-flight
            // unstamped 1086 callback stalled across Reset() or match handoff can NEVER mutate transition state!
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            int entryHandoffEpoch = AtomicRead(ref _matchHandoffEpoch);
            if (_testHookAfterMapChangeEpochCapture != null) _testHookAfterMapChangeEpochCapture();
            if (!_acceptEvents || msg == null) return;
            int liveMapIdxBeforeChange = (_capturedMapIndex < 0 && _advertisedMapIndex < 0 && !_pendingMapLayoutTransition)
                ? TryReadCurrentMapIndex()
                : -1;
            lock (_eventOrderLock)
            {
                if (!CanPublishUnstampedLocked(entryEpoch, entryHandoffEpoch)) return;
                if (_lastCapturedLandManager == null)
                {
                    // Before initial board capture, record the advertised target index without stranding
                    // a pending transition awaiting a replacement of a non-existent board!
                    _pendingTargetMapIndex = msg.NewIndex;
                    return;
                }
                ProbeConsumedSkillMoveTilesLocked();
                if (_capturedMapIndex < 0 && _advertisedMapIndex < 0 && !_pendingMapLayoutTransition &&
                    liveMapIdxBeforeChange >= 0 && liveMapIdxBeforeChange != msg.NewIndex)
                {
                    // Late-enable fallback: our prefix hook runs before the client updates Room.MapIndex,
                    // so capture the active map index before entering the pending transition.
                    _capturedMapIndex = liveMapIdxBeforeChange;
                }
                int activeCapturedIdx = _capturedMapIndex >= 0 ? _capturedMapIndex : _advertisedMapIndex;
                if (activeCapturedIdx >= 0 && msg.NewIndex == activeCapturedIdx)
                {
                    // Same-index no-op OR authoritative cancellation of a pending transition back to the captured map:
                    // cancel ALL unacknowledged pending transition versions (including chained 0 -> 1 -> 2 -> 0)
                    // and advance version so abandoned destination events can NEVER leak onto the captured board!
                    if (_pendingMapLayoutTransition)
                    {
                        int canceledVer = AtomicRead(ref _mapIndexTransitionVersion);
                        _canceledMapTransitionVersions.Add(canceledVer);
                        foreach (int pendingVer in _pendingMapTransitionTargetByVersion.Keys)
                        {
                            _canceledMapTransitionVersions.Add(pendingVer);
                        }
                        _pendingMapTransitionTargetByVersion.Clear();
                        Interlocked.Increment(ref _mapIndexTransitionVersion);
                        _pendingTargetMapIndex = -1;
                        _pendingMapLayoutTransition = false;
                    }
                    return;
                }
                if (_pendingMapLayoutTransition && msg.NewIndex == _pendingTargetMapIndex)
                {
                    return;
                }
                _pendingTargetMapIndex = msg.NewIndex;
                int newVer = Interlocked.Increment(ref _mapIndexTransitionVersion);
                _pendingMapTransitionTargetByVersion[newVer] = msg.NewIndex;
                _mapTransitionTargetHistoryByVersion[newVer] = msg.NewIndex;
                _pendingMapLayoutTransition = true;
            }
        }

        private void OnMonsterPursuitNotify(MonsterPursuitS2C msg)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents || msg == null || msg.PlayerId <= 0 || msg.NodeId < 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            int layoutGen = AtomicRead(ref _layoutGeneration);
            double recvSec = MonotonicSeconds();
            int[] frontIds = Array.Empty<int>();
            try
            {
                if (msg.FrontIds != null && msg.FrontIds.Count > 0)
                {
                    frontIds = new int[msg.FrontIds.Count];
                    for (int i = 0; i < msg.FrontIds.Count; i++) frontIds[i] = msg.FrontIds[i];
                }
            }
            catch { }
            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                ProbeConsumedSkillMoveTilesLocked();
                bool duringTransLocked = _pendingMapLayoutTransition;
                int transVerLocked = AtomicRead(ref _mapIndexTransitionVersion);
                long seq = ++_nextEventSeq;
                if (seq > AtomicRead(ref _latestQueuedMovementSeq)) AtomicWrite(ref _latestQueuedMovementSeq, seq);
                if (_relocationQueue.Count >= MaxQueuedEvents) _relocationQueue.Dequeue();
                _relocationQueue.Enqueue(new UnitRelocationEvent
                {
                    Seq = seq,
                    UnitId = msg.PlayerId,
                    LandId = msg.NodeId,
                    BackLandId = msg.BackId,
                    FrontNodeIds = frontIds,
                    IsPursuit = true,
                    IsExitPursuit = msg.Exit,
                    DuringPendingTransition = duringTransLocked,
                    TimestampSec = recvSec,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen,
                    LayoutGeneration = layoutGen,
                    MapTransitionVersion = transVerLocked
                });
            }
        }

        private void OnMonsterRefreshNotify(MonsterRefreshS2C msg)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents || msg == null || msg.Monster == null || msg.Monster.Id <= 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            int layoutGen = AtomicRead(ref _layoutGeneration);
            double recvSec = MonotonicSeconds();
            int heroId = 0;
            int monsterType = 0;
            int hp = 0;
            bool hasHp = false;
            int maxHp = 0;
            int monsterIndex = 0;
            int uniqueNum = 0;
            int nodeId = -1;
            int backId = -1;
            int[] frontIds = Array.Empty<int>();
            long spawnLonelyPassiveUid = 0;
            bool spawnHasLonelyHaste = false;
            bool spawnHasObservedAddMove = false;
            int spawnObservedAddMove = 0;
            int spawnActiveSkillCd = 0;
            bool spawnActiveSkillCdKnown = true;
            var spawnSkillCdPayloadKind = MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.NotModeled;
            try
            {
                var h = msg.Monster.Hero;
                if (h != null)
                {
                    heroId = h.HeroId;
                    monsterType = (int)h.MonsterType;
                    hp = h.Hp;
                    maxHp = h.MaxHp;
                    hasHp = hp > 0 || maxHp > 0;
                    monsterIndex = h.MonsterIndex;
                    uniqueNum = h.UniqueNum;
                    nodeId = h.NodeId;
                    backId = h.BackNodeId;
                    if (MonsterDiceModel.HasUpcomingModeledActiveSkill(heroId))
                    {
                        spawnSkillCdPayloadKind = MonsterSkillCooldownTracker.ClassifySnapshotSkillCd(
                            heroId, h.SkillCds, out spawnActiveSkillCd, out spawnActiveSkillCdKnown);
                        if (!spawnActiveSkillCdKnown &&
                            spawnSkillCdPayloadKind == MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.MissingKey &&
                            MonsterDiceModel.OmitsSnapshotSkillCdKey(heroId))
                        {
                            spawnActiveSkillCd = 0;
                            spawnActiveSkillCdKnown = true;
                        }
                    }
                    if (heroId == MonsterDiceModel.HeroIdLonelyBoss_1048)
                    {
                        ExtractLonelyBuffInfo(h, out spawnLonelyPassiveUid, out spawnHasLonelyHaste);
                        spawnHasObservedAddMove = TryExtractHeroSnapshotAddMove(h, out spawnObservedAddMove);
                    }
                    if (h.FrontNodeIds != null && h.FrontNodeIds.Count > 0)
                    {
                        frontIds = new int[h.FrontNodeIds.Count];
                        for (int i = 0; i < h.FrontNodeIds.Count; i++) frontIds[i] = h.FrontNodeIds[i];
                    }
                }
            }
            catch { }
            long spawnBossOrderSeq = Interlocked.Increment(ref _bossOrderSeq);
            int spawnRound = AtomicRead(ref _combatCaptureContext).CurrentRound;
            // Reserve and publish Spawn presence + Spawn relocation ATOMICALLY under one _eventOrderLock
            // acquisition so overlapping 1018 callbacks can NEVER interleave parts of two incarnations!
            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                ProbeConsumedSkillMoveTilesLocked();
                bool duringTransLocked = _pendingMapLayoutTransition;
                int transVerLocked = AtomicRead(ref _mapIndexTransitionVersion);
                long spawnPresenceSeq = EnqueuePresenceEventLocked(
                    PresenceEventKind.Spawn,
                    msg.Monster.Id,
                    matchRoomId,
                    matchStartTime,
                    matchGen,
                    spawnHeroId: heroId,
                    spawnMonsterType: monsterType,
                    spawnNodeId: nodeId,
                    spawnBackId: backId,
                    spawnHp: hp,
                    hasSpawnHp: hasHp,
                    spawnMaxHp: maxHp,
                    spawnMonsterIndex: monsterIndex,
                    spawnUniqueNum: uniqueNum,
                    spawnFrontIds: frontIds,
                    snapshotRound: spawnRound,
                    snapshotBossOrderSeq: spawnBossOrderSeq,
                    timestampSec: recvSec,
                    spawnLonelyPassiveBuffUid: spawnLonelyPassiveUid,
                    spawnHasLonelyHasteBuff: spawnHasLonelyHaste,
                    spawnHasObservedAddMove: spawnHasObservedAddMove,
                    spawnObservedAddMove: spawnObservedAddMove,
                    spawnActiveSkillCdRemaining: spawnActiveSkillCd,
                    spawnActiveSkillCdKnown: spawnActiveSkillCdKnown,
                    spawnSkillCdPayloadKind: spawnSkillCdPayloadKind);
                long seq = ++_nextEventSeq;
                if (seq > AtomicRead(ref _latestQueuedMovementSeq)) AtomicWrite(ref _latestQueuedMovementSeq, seq);
                int subIdx = Interlocked.Increment(ref _nextRelocSubIndex);
                if (_relocationQueue.Count >= MaxQueuedEvents) _relocationQueue.Dequeue();
                _relocationQueue.Enqueue(new UnitRelocationEvent
                {
                    Seq = seq,
                    SubIndex = subIdx,
                    UnitId = msg.Monster.Id,
                    LandId = nodeId,
                    BackLandId = backId,
                    FrontNodeIds = frontIds,
                    IsSpawn = true,
                    SpawnPresenceSeq = spawnPresenceSeq,
                    DuringPendingTransition = duringTransLocked,
                    TimestampSec = recvSec,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen,
                    LayoutGeneration = layoutGen,
                    MapTransitionVersion = transVerLocked
                });
            }
        }

        private static int FindFirstLandIndex(List<int> list, int landId)
        {
            if (list == null) return int.MaxValue;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] == landId) return i;
            }
            return int.MaxValue;
        }

        private static List<int> BuildEffectiveTileOrder(List<int> observedArrivalOrder, List<int> plannedMoveNodeOrder)
        {
            int obsCount = observedArrivalOrder != null ? observedArrivalOrder.Count : 0;
            int planCount = plannedMoveNodeOrder != null ? plannedMoveNodeOrder.Count : 0;
            var order = new List<int>(obsCount + planCount);
            if (obsCount > 0)
            {
                for (int i = 0; i < obsCount; i++)
                {
                    int landId = observedArrivalOrder[i];
                    if (FindFirstLandIndex(order, landId) == int.MaxValue)
                        order.Add(landId);
                }
            }
            if (planCount > 0)
            {
                // One-shot 1096 tile effects trigger on the FIRST arrival at each tile, so deduplicate
                // plannedMoveNodeOrder to first occurrences before anchoring unobserved tiles (prevents
                // a later revisit like [6, 5, 6] from pulling tile 5 ahead of the first visit to 6!).
                var uniquePlan = new List<int>(planCount);
                for (int i = 0; i < planCount; i++)
                {
                    int landId = plannedMoveNodeOrder[i];
                    if (FindFirstLandIndex(uniquePlan, landId) == int.MaxValue)
                        uniquePlan.Add(landId);
                }
                for (int i = 0; i < uniquePlan.Count; i++)
                {
                    int landId = uniquePlan[i];
                    if (FindFirstLandIndex(order, landId) != int.MaxValue) continue;
                    int insertIdx = order.Count;
                    for (int j = i + 1; j < uniquePlan.Count; j++)
                    {
                        int laterIdx = FindFirstLandIndex(order, uniquePlan[j]);
                        if (laterIdx != int.MaxValue)
                        {
                            insertIdx = laterIdx;
                            break;
                        }
                    }
                    order.Insert(insertIdx, landId);
                }
            }
            return order;
        }

        private void OnUnitArrivedAtTile(long playerId, int landId)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            int entryHandoffEpoch = AtomicRead(ref _matchHandoffEpoch);
            if (!_acceptEvents || playerId <= 0 || landId < 0) return;
            lock (_eventOrderLock)
            {
                if (!CanPublishUnstampedLocked(entryEpoch, entryHandoffEpoch)) return;
                if (_activeSkillMoveWatches.Count == 0) return;
                for (int wi = 0; wi < _activeSkillMoveWatches.Count; wi++)
                {
                    var w = _activeSkillMoveWatches[wi];
                    if (w != null &&
                        w.MoverId == playerId &&
                        IsMatchingEventStamp(w.MatchRoomId, w.MatchStartTime, w.MatchGeneration))
                    {
                        if (w.ObservedArrivalOrder.Count < 128)
                            w.ObservedArrivalOrder.Add(landId);
                    }
                }
                ProbeConsumedSkillMoveTilesLocked();
            }
        }

        private void OnRawAction(RawActionEvent ev)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents) return;
            if (ev.Id == 5027 || ev.Id == 5077)
            {
                HandleRawActionMovePrompt(ev, entryEpoch);
                return;
            }
            if (ev.Id == 5056 && ev.Data != null && ev.Data.Length > 0)
            {
                HandleRawActionUseEffectCard(ev, entryEpoch);
                return;
            }
            if (ev.Id != 5028 || ev.Data == null || ev.Data.Length == 0) return;
            MoveS2C mv;
            try
            {
                mv = new MoveS2C();
                using (var cis = new Google.Protobuf.CodedInputStream(ev.Data))
                {
                    mv.MergeFrom(cis);
                }
            }
            catch { return; }
            if (mv == null || mv.PlayerId <= 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            int layoutGen = AtomicRead(ref _layoutGeneration);
            lock (_eventOrderLock)
            {
                if (CanPublishLocked(entryEpoch) && IsMatchingEventStamp(matchRoomId, matchStartTime, matchGen))
                {
                    if (!IsDuplicateOrStaleRaw5028Locked(mv, layoutGen, ev.Sn))
                    {
                        if (mv.End && (_latestQueuedActionStartActorId == 0 || mv.PlayerId == _latestQueuedActionStartActorId))
                            _queuedMoveEndedActorId = mv.PlayerId;
                        long moveSeq = ++_nextEventSeq;
                        AtomicWrite(ref _latestQueuedMovementSeq, moveSeq);
                        RecordRawMove5028TrackingLocked(mv, moveSeq, layoutGen, ev.Sn);
                        RecordV13MoveS2CStepsLocked(mv, layoutGen, matchRoomId, matchStartTime, matchGen, ev.Sn);
                    }
                }
            }
            if (mv.NodeIds == null || mv.NodeIds.Count == 0) return;
            RecordSkillMoveWalkOrder(mv.PlayerId, mv.NodeIds, matchRoomId, matchStartTime, matchGen, entryEpoch);
        }

        private void RecordSkillMoveWalkOrder(
            long moverId,
            IReadOnlyList<int> orderedLandIds,
            long matchRoomId,
            long matchStartTime,
            int matchGen,
            int entryEpoch = -1)
        {
            if (moverId <= 0 || orderedLandIds == null || orderedLandIds.Count == 0) return;
            lock (_eventOrderLock)
            {
                if (entryEpoch >= 0 && !CanPublishLocked(entryEpoch)) return;
                if (_activeSkillMoveWatches.Count == 0) return;
                for (int wi = 0; wi < _activeSkillMoveWatches.Count; wi++)
                {
                    var w = _activeSkillMoveWatches[wi];
                    if (w == null || w.MoverId != moverId) continue;
                    bool sameMatch = (matchRoomId != 0 || matchStartTime != 0)
                        ? (w.MatchRoomId == matchRoomId && w.MatchStartTime == matchStartTime)
                        : (w.MatchGeneration == matchGen);
                    if (!sameMatch) continue;
                    for (int ni = 0; ni < orderedLandIds.Count && w.PlannedMoveNodeOrder.Count < 128; ni++)
                    {
                        int landId = orderedLandIds[ni];
                        if (landId >= 0) w.PlannedMoveNodeOrder.Add(landId);
                    }
                }
                ProbeConsumedSkillMoveTilesLocked();
            }
        }

        private void ProbeBeforeTurnLocked()
        {
            if (IsMainThreadOrUnbound())
            {
                ProbeConsumedSkillMoveTilesLocked();
                return;
            }
            // Only the main thread may read the mutable client map. Reserve its ordering slots now.
            foreach (var watch in _activeSkillMoveWatches)
            {
                if (watch.ReservedConsumptionSeq > 0 || watch.RemainingLandIds.Count == 0) continue;
                watch.ReservedConsumptionSeq = _nextEventSeq + 1;
                _attrCoalescingEpoch++;
                _nextEventSeq += watch.RemainingLandIds.Count;
            }
        }

        private void ProbeConsumedSkillMoveTilesLocked()
        {
            // R10-M1: Never reflect or read mutable client ActionLogic._MoveAttrDict / EffectData off main thread.
            if (_activeSkillMoveWatches.Count == 0 || !IsMainThreadOrUnbound()) return;
            IDictionary<long, HeroSkillMoveEffectS2C> moveAttrDict = null;
            bool moveAttrDictChecked = false;
            for (int wi = 0; wi < _activeSkillMoveWatches.Count; wi++)
            {
                var w = _activeSkillMoveWatches[wi];
                if (w == null || w.RemainingLandIds.Count == 0 || w.RawMsgRef == null) continue;
                long reservedSeq = w.ReservedConsumptionSeq;
                w.ReservedConsumptionSeq = 0;
                bool removedFromClientDict = false;
                if (w.ObservedInstalledInClient)
                {
                    if (!moveAttrDictChecked)
                    {
                        moveAttrDictChecked = true;
                        TryReadActionLogicMoveAttrDict(out moveAttrDict);
                    }
                    if (moveAttrDict != null)
                    {
                        try
                        {
                            if (!moveAttrDict.TryGetValue(w.MoverId, out var liveMsg) || !ReferenceEquals(liveMsg, w.RawMsgRef))
                            {
                                removedFromClientDict = true;
                            }
                        }
                        catch
                        {
                            removedFromClientDict = false;
                        }
                    }
                }
                // Collect newly missing tiles; if multiple disappeared between probes, order them by actual
                // tile-arrival order (BattleSignal.minimapMove), then 5028 MoveS2C walk order, then packet order.
                List<(int LandId, int PacketOrder)> newlyMissing = null;
                int li = 0;
                while (li < w.RemainingLandIds.Count)
                {
                    int landId = w.RemainingLandIds[li];
                    bool missing = removedFromClientDict;
                    if (!missing)
                    {
                        try
                        {
                            var ed = w.RawMsgRef.EffectData;
                            missing = ed == null || !ed.ContainsKey(landId);
                        }
                        catch { missing = false; }
                    }
                    if (missing)
                    {
                        if (newlyMissing == null) newlyMissing = new List<(int, int)>(4);
                        newlyMissing.Add((landId, newlyMissing.Count));
                        w.RemainingLandIds.RemoveAt(li);
                    }
                    else
                    {
                        li++;
                    }
                }
                if (newlyMissing != null)
                {
                    if (newlyMissing.Count > 1 && (w.ObservedArrivalOrder.Count > 0 || w.PlannedMoveNodeOrder.Count > 0))
                    {
                        var effectiveOrder = BuildEffectiveTileOrder(w.ObservedArrivalOrder, w.PlannedMoveNodeOrder);
                        newlyMissing.Sort((a, b) =>
                        {
                            int ea = FindFirstLandIndex(effectiveOrder, a.LandId);
                            int eb = FindFirstLandIndex(effectiveOrder, b.LandId);
                            if (ea != eb) return ea.CompareTo(eb);
                            return a.PacketOrder.CompareTo(b.PacketOrder);
                        });
                    }
                    for (int ni = 0; ni < newlyMissing.Count; ni++)
                    {
                        long consumedSeq = reservedSeq > 0 ? reservedSeq + ni : ++_nextEventSeq;
                        _attrCoalescingEpoch++;
                        w.ConsumedStampsByLand[newlyMissing[ni].LandId] = new ConsumedTileStamp
                        {
                            OrderSeq = consumedSeq,
                            DuringPendingTransition = _pendingMapLayoutTransition,
                            MapTransitionVersion = AtomicRead(ref _mapIndexTransitionVersion)
                        };
                    }
                }
            }
        }

        private void RemoveSkillMoveWatchesForMover(long moverId, long maxBundleSeq = long.MaxValue)
        {
            if (moverId <= 0) return;
            lock (_eventOrderLock)
            {
                for (int i = _activeSkillMoveWatches.Count - 1; i >= 0; i--)
                {
                    var w = _activeSkillMoveWatches[i];
                    if (w.MoverId == moverId && w.BundleSeq <= maxBundleSeq)
                        _activeSkillMoveWatches.RemoveAt(i);
                }
            }
        }

        private void RemoveSkillMoveWatchForBundle(SkillMoveBundle<List<UpdateHeroAttrS2C>> b)
        {
            if (b == null) return;
            lock (_eventOrderLock)
            {
                for (int i = _activeSkillMoveWatches.Count - 1; i >= 0; i--)
                {
                    var w = _activeSkillMoveWatches[i];
                    if (w.BundleSeq == b.BundleSeq && w.MoverId == b.MoverId && ReferenceEquals(w.RawMsgRef, b.RawMsgRef))
                    {
                        _activeSkillMoveWatches.RemoveAt(i);
                    }
                }
            }
        }

        private void MarkSkillMoveWatchInstalled(SkillMoveBundle<List<UpdateHeroAttrS2C>> b)
        {
            if (b == null) return;
            lock (_eventOrderLock)
            {
                for (int i = 0; i < _activeSkillMoveWatches.Count; i++)
                {
                    var w = _activeSkillMoveWatches[i];
                    if (w.BundleSeq == b.BundleSeq && w.MoverId == b.MoverId && ReferenceEquals(w.RawMsgRef, b.RawMsgRef))
                    {
                        w.ObservedInstalledInClient = true;
                        break;
                    }
                }
            }
        }

        private bool TryTakeWatchConsumedStamp(SkillMoveBundle<List<UpdateHeroAttrS2C>> b, int landId, out ConsumedTileStamp stamp)
        {
            stamp = default;
            if (b == null) return false;
            lock (_eventOrderLock)
            {
                for (int i = 0; i < _activeSkillMoveWatches.Count; i++)
                {
                    var w = _activeSkillMoveWatches[i];
                    if (w.BundleSeq == b.BundleSeq && w.MoverId == b.MoverId && ReferenceEquals(w.RawMsgRef, b.RawMsgRef))
                    {
                        if (w.ConsumedStampsByLand.TryGetValue(landId, out stamp))
                        {
                            w.ConsumedStampsByLand.Remove(landId);
                            w.RemainingLandIds.Remove(landId);
                            return true;
                        }
                        w.RemainingLandIds.Remove(landId);
                        return false;
                    }
                }
            }
            return false;
        }

        private void SnapshotConsumedSkillMoveTilesLocked(long maxOrderSeq)
        {
            if (_activeSkillMoveWatches.Count == 0) return;
            for (int wi = 0; wi < _activeSkillMoveWatches.Count; wi++)
            {
                var w = _activeSkillMoveWatches[wi];
                if (w == null || w.ConsumedStampsByLand.Count == 0) continue;
                // Keep incoming other-match consumed stamps intact on their watch until ResetForNewMatch adopts them!
                if (!IsMatchingEventStamp(w.MatchRoomId, w.MatchStartTime, w.MatchGeneration)) continue;
                List<int> takenKeys = null;
                foreach (var kv in w.ConsumedStampsByLand)
                {
                    if (kv.Value.OrderSeq <= maxOrderSeq)
                    {
                        _snapshottedConsumedTilesBuf.Add((w.MoverId, w.BundleSeq, w.RawMsgRef, kv.Key, kv.Value));
                        if (takenKeys == null) takenKeys = new List<int>(4);
                        takenKeys.Add(kv.Key);
                    }
                }
                if (takenKeys != null)
                {
                    for (int ki = 0; ki < takenKeys.Count; ki++)
                    {
                        w.ConsumedStampsByLand.Remove(takenKeys[ki]);
                    }
                }
            }
            if (_snapshottedConsumedTilesBuf.Count > 1)
            {
                _snapshottedConsumedTilesBuf.Sort((a, b) => a.Stamp.OrderSeq.CompareTo(b.Stamp.OrderSeq));
            }
        }

        private void OnSkillMoveEffectsNotify(HeroSkillMoveEffectS2C msg)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents || msg == null || msg.EffectData == null || msg.EffectData.Count == 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            int layoutGen = AtomicRead(ref _layoutGeneration);
            // Mirror shipped ActionLogic.OnHeroSkillMoveEffectS2CServerCallBack: ANY nonempty EffectData map
            // (even one whose per-tile effect lists are all empty!) triggers a GLOBAL flush of all existing
            // movers in _MoveAttrDict before installing the incoming message!
            var entriesByLand = new List<(int LandId, List<UpdateHeroAttrS2C> Attrs)>(msg.EffectData.Count);
            foreach (var kv in msg.EffectData)
            {
                int triggerTile = kv.Key;
                var bundle = kv.Value;
                if (triggerTile < 0 || bundle == null || bundle.Effects == null || bundle.Effects.Count == 0) continue;
                var list = new List<UpdateHeroAttrS2C>(bundle.Effects.Count);
                for (int i = 0; i < bundle.Effects.Count; i++)
                {
                    if (bundle.Effects[i] != null) list.Add(bundle.Effects[i]);
                }
                if (list.Count > 0) entriesByLand.Add((triggerTile, list));
            }

            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                ProbeConsumedSkillMoveTilesLocked();
                bool duringTransLocked = _pendingMapLayoutTransition;
                int transVerLocked = AtomicRead(ref _mapIndexTransitionVersion);
                _attrCoalescingEpoch++;
                long seq = ++_nextEventSeq;
                if (msg.PlayerId > 0 && entriesByLand.Count > 0)
                {
                    var watch = new ActiveSkillMoveWatch
                    {
                        MoverId = msg.PlayerId,
                        BundleSeq = seq,
                        MatchRoomId = matchRoomId,
                        MatchStartTime = matchStartTime,
                        MatchGeneration = matchGen,
                        DuringPendingTransition = duringTransLocked,
                        MapTransitionVersion = transVerLocked,
                        RawMsgRef = msg
                    };
                    for (int ei = 0; ei < entriesByLand.Count; ei++)
                    {
                        watch.RemainingLandIds.Add(entriesByLand[ei].LandId);
                    }
                    if (_activeSkillMoveWatches.Count >= 32) _activeSkillMoveWatches.RemoveAt(0);
                    _activeSkillMoveWatches.Add(watch);
                }
                if (_skillMoveQueue.Count >= MaxQueuedEvents) _skillMoveQueue.Dequeue();
                _skillMoveQueue.Enqueue(new SkillMoveQueueRecord
                {
                    EventSeq = seq,
                    MoverId = msg.PlayerId,
                    RawMsgRef = msg,
                    HasNonEmptyEffectMap = true,
                    EntriesByLand = entriesByLand,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen,
                    LayoutGeneration = layoutGen,
                    DuringPendingTransition = duringTransLocked,
                    MapTransitionVersion = transVerLocked
                });
            }
        }

        private static void TryStampCurrentMatch(out long roomId, out long startTime)
        {
            roomId = 0;
            startTime = 0;
            try
            {
                if (Players.TryGetMatch(out var info))
                {
                    roomId = info.RoomId;
                    startTime = info.StartTime;
                }
            }
            catch { }
        }

        private void OnHeroAttrUpdated(UpdateHeroAttrS2C attr)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents || attr == null) return;
            if (attr.Cause != null && attr.Cause.S == CauseOrigin.Types.source.LandBuff && attr.Cause.Id > 0)
            {
                long causeUid = attr.Cause.Id;
                TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
                int matchGen = AtomicRead(ref _matchGeneration);
                int layoutGen = AtomicRead(ref _layoutGeneration);
                int mapTransVer = AtomicRead(ref _mapIndexTransitionVersion);
                lock (_eventOrderLock)
                {
                    if (CanPublishLocked(entryEpoch) &&
                        ContainsDelayedSite250001UidLocked(matchRoomId, matchStartTime, matchGen, layoutGen, causeUid))
                    {
                        EnqueueProtocolTurnLocked(new ProtocolTurnEvent
                        {
                            Seq = ++_nextEventSeq,
                            Kind = 5,
                            ActorId = 0,
                            Round = -1,
                            MatchRoomId = matchRoomId,
                            MatchStartTime = matchStartTime,
                            MatchGeneration = matchGen,
                            LayoutGeneration = layoutGen,
                            MapTransitionVersion = mapTransVer
                        });
                    }
                }
            }
            if (attr.EffectDatas == null || attr.EffectDatas.Count == 0) return;
            IngestHeroAttrEffects(attr, allowThiefSteal: true, requireCollectionEpoch: entryEpoch);
        }

        private static long ResolvePlaceRecipient(HeroAttrEffect effect)
        {
            var change = effect.Place;
            if (change == null || change.Place == null || change.Place.NodeId < 0) return 0;
            long id = change.PlayerId > 0 ? change.PlayerId : effect.PlayerId;
            return effect.PlayerId <= 0 || id == effect.PlayerId ? id : 0;
        }

        private void IngestHeroAttrEffects(
            UpdateHeroAttrS2C attr,
            bool allowThiefSteal,
            long overrideEventSeq = 0,
            bool fromDeferredEffect = false,
            long overrideBaselineCutoffSeq = 0,
            long overrideOrderSeq = 0,
            DeferredDrainBatch targetBatch = null,
            long overrideMatchRoomId = 0,
            long overrideMatchStartTime = 0,
            int overrideMatchGeneration = -1,
            int overrideLayoutGeneration = -1,
            bool? overrideDuringTransition = null,
            int overrideMapTransitionVersion = -1,
            int requireCollectionEpoch = -1)
        {
            if (attr == null || attr.EffectDatas == null || attr.EffectDatas.Count == 0) return;

            long ownerId = attr.PlayerId;
            var pubTurn = AtomicRead(ref _publishedTurn);
            var ctx = AtomicRead(ref _combatCaptureContext);
            int curDiceSeq = CommittedDiceSequence;
            long curPlaceSeq = LatestPlaceSequence;
            long rawCauseId = attr.Cause != null ? attr.Cause.Id : 0L;
            bool causeIsSkill = attr.Cause != null && attr.Cause.S == CauseOrigin.Types.source.Skill;
            int causeId = (rawCauseId > 0 && rawCauseId <= int.MaxValue) ? (int)rawCauseId : 0;
            long linglingCaster = causeIsSkill && (causeId == 12801 || causeId == 12802) ? ownerId : 0;
            long matchRoomId;
            long matchStartTime;
            if (overrideMatchGeneration >= 0)
            {
                matchRoomId = overrideMatchRoomId;
                matchStartTime = overrideMatchStartTime;
            }
            else
            {
                TryStampCurrentMatch(out matchRoomId, out matchStartTime);
            }
            int matchGen = overrideMatchGeneration >= 0 ? overrideMatchGeneration : AtomicRead(ref _matchGeneration);
            int eventLayoutGen = overrideLayoutGeneration >= 0 ? overrideLayoutGeneration : AtomicRead(ref _layoutGeneration);
            int transVer = overrideMapTransitionVersion >= 0 ? overrideMapTransitionVersion : AtomicRead(ref _mapIndexTransitionVersion);
            bool duringTrans = overrideDuringTransition.HasValue ? overrideDuringTransition.Value : _pendingMapLayoutTransition;
            double nowSec = MonotonicSeconds();
            bool ctxMatches = ctx != null &&
                              ctx.LayoutGeneration == eventLayoutGen &&
                              ((matchRoomId == 0 && matchStartTime == 0) ||
                               (ctx.MatchRoomId == matchRoomId && ctx.MatchStartTime == matchStartTime));
            long liveActorId = ctx != null && ctx.ActiveActorId > 0 ? ctx.ActiveActorId : pubTurn.RawActorId;
            int curRound = ctx != null && ctx.CurrentRound >= 0 ? ctx.CurrentRound : pubTurn.AcceptedRound;
            ObserveV13AttrEffects(attr, rawCauseId, causeIsSkill, curRound, eventLayoutGen, matchRoomId, matchStartTime, matchGen, requireCollectionEpoch, overrideEventSeq, overrideOrderSeq);

            for (int i = 0; i < attr.EffectDatas.Count; i++)
            {
                var eff = attr.EffectDatas[i];
                if (eff == null) continue;

                // R9-H3: Read immutable main-thread capture snapshot on live callbacks (zero Unity/dictionary traversal!).
                bool ownerIsHero = targetBatch != null
                    ? TryIsUnitHero(ownerId)
                    : (ctxMatches && ctx.HeroUnitIds.Contains(ownerId));
                bool hasSteal = allowThiefSteal && ownerId > 0 && eff.Gold != null && eff.Gold.ChangeGold < 0 && eff.PlayerId > 0 && eff.PlayerId != ownerId && !ownerIsHero;
                int stealOwnerLand = -1;
                if (hasSteal)
                {
                    if (targetBatch != null) stealOwnerLand = TryReadLiveUnitLandId(ownerId);
                    else if (ctxMatches && ctx.UnitLandIds.TryGetValue(ownerId, out int snapLand)) stealOwnerLand = snapLand;
                }

                long placeId = ResolvePlaceRecipient(eff);
                bool hasPlace = placeId > 0;
                // Distinguish unavailable FrontNodeIds (null on read failure) from an explicitly empty list (Array.Empty<int>())
                // so shipped UnitLand.GetNextLandId(emptyList) matches the first valid neighbor!
                int[] placeFrontIds = null;
                bool placeTargetIsHero = false;
                if (hasPlace)
                {
                    try
                    {
                        var rf = eff.Place.Place.FrontNodeIds;
                        if (rf != null)
                        {
                            if (rf.Count > 0)
                            {
                                placeFrontIds = new int[rf.Count];
                                for (int fi = 0; fi < rf.Count; fi++) placeFrontIds[fi] = rf[fi];
                            }
                            else
                            {
                                placeFrontIds = Array.Empty<int>();
                            }
                        }
                    }
                    catch { }
                    placeTargetIsHero = targetBatch != null
                        ? TryIsUnitHero(placeId)
                        : (ctxMatches && ctx.HeroUnitIds.Contains(placeId));
                }

                if (targetBatch != null)
                {
                    // Expand directly into the caller's unbounded local drain batch — zero round-trip through
                    // bounded 256-cap concurrent queues and zero extra event-boundary lock reads!
                    AppendDeferredAttrDeltas(
                        eff,
                        matchRoomId,
                        matchStartTime,
                        matchGen,
                        overrideEventSeq,
                        fromDeferredEffect,
                        overrideBaselineCutoffSeq,
                        overrideOrderSeq,
                        nowSec,
                        targetBatch,
                        rawCauseId, linglingCaster);

                    if (hasPlace)
                    {
                        long relocSeq = overrideEventSeq > 0 ? overrideEventSeq : overrideOrderSeq;
                        long relocOrderSeq = overrideOrderSeq > 0 ? overrideOrderSeq : relocSeq;
                        int relocSub = Interlocked.Increment(ref _nextRelocSubIndex);
                        targetBatch.Relocs.Add(new UnitRelocationEvent
                        {
                            Seq = relocSeq,
                            OrderSeq = relocOrderSeq,
                            SubIndex = relocSub,
                            UnitId = placeId,
                            LandId = eff.Place.Place.NodeId,
                            BackLandId = eff.Place.Place.BackNodeId,
                            FrontNodeIds = placeFrontIds,
                            LinglingCaster = eff.Disappear == null ? linglingCaster : 0,
                            DuringPendingTransition = duringTrans,
                            TimestampSec = nowSec,
                            MatchRoomId = matchRoomId,
                            MatchStartTime = matchStartTime,
                            MatchGeneration = matchGen,
                            LayoutGeneration = eventLayoutGen,
                            MapTransitionVersion = transVer
                        });

                        if (!placeTargetIsHero)
                        {
                            long placeSeq;
                            lock (_placeQueueLock)
                            {
                                placeSeq = ++_nextPlaceSeq;
                            }
                            targetBatch.Places.Add(new SkillDisplacementRecord
                            {
                                EventSeq = relocSeq,
                                OrderSeq = relocOrderSeq,
                                PlaceSeq = placeSeq,
                                TargetMonsterId = placeId,
                                RelocationSubIndex = relocSub,
                                LinglingCaster = eff.Disappear == null ? linglingCaster : 0,
                                CasterPlayerId = ownerId,
                                SkillId = causeId,
                                NewLandId = eff.Place.Place.NodeId,
                                BackLandId = eff.Place.Place.BackNodeId,
                                FrontNodeIds = placeFrontIds,
                                MatchRoomId = matchRoomId,
                                MatchStartTime = matchStartTime,
                                MatchGeneration = matchGen,
                                LayoutGeneration = eventLayoutGen,
                                MapTransitionVersion = transVer,
                                DuringPendingTransition = duringTrans,
                                TimestampSec = nowSec
                            });
                        }
                    }
                    continue;
                }

                lock (_eventOrderLock)
                {
                    if (requireCollectionEpoch >= 0 && !CanPublishLocked(requireCollectionEpoch)) return;
                    if (i == 0)
                    {
                        ProbeConsumedSkillMoveTilesLocked();
                    }
                    EnqueueLiveAttrDeltasLocked(
                        eff,
                        matchRoomId,
                        matchStartTime,
                        matchGen,
                        overrideEventSeq,
                        fromDeferredEffect,
                        overrideBaselineCutoffSeq,
                        overrideOrderSeq,
                        rawCauseId, linglingCaster);

                    if (hasSteal)
                    {
                        long stealSeq = overrideEventSeq > 0 ? overrideEventSeq : ++_nextEventSeq;
                        long stealActor = liveActorId;
                        long stealActionStartSeq = 0;
                        int stealRound = curRound;
                        long stealCtxSeq = ctx != null ? ctx.SnapshotEventSeq : 0L;
                        bool stealNewerRound =
                            _latestQueuedRoundSeq > stealCtxSeq &&
                            _latestQueuedRound >= 0 &&
                            MatchesQueuedTurnIdentity(_latestQueuedRoundRoomId, _latestQueuedRoundTime, _latestQueuedRoundGen, matchRoomId, matchStartTime, matchGen);
                        if (stealNewerRound) stealRound = _latestQueuedRound;
                        bool stealNewerAction =
                            _latestQueuedActionStartSeq > stealCtxSeq &&
                            MatchesQueuedTurnIdentity(_latestQueuedActionStartRoomId, _latestQueuedActionStartTime, _latestQueuedActionStartGen, matchRoomId, matchStartTime, matchGen);
                        if (stealNewerAction)
                        {
                            stealActor = _latestQueuedActionStartActorId;
                            stealActionStartSeq = _latestQueuedActionStartActorId > 0 ? _latestQueuedActionStartSeq : 0L;
                        }
                        else if (stealNewerRound)
                        {
                            stealActor = 0;
                        }
                        bool stealTilesCover = ctxMatches && !stealNewerRound && !stealNewerAction &&
                                               AtomicRead(ref _latestQueuedMovementSeq) <= stealCtxSeq;
                        if (_thiefStealQueue.Count >= MaxQueuedEvents) _thiefStealQueue.Dequeue();
                        _thiefStealQueue.Enqueue(new ThiefStealRecord
                        {
                            EventSeq = stealSeq,
                            ThiefId = ownerId,
                            VictimId = eff.PlayerId,
                            LandId = stealTilesCover ? stealOwnerLand : -1,
                            ActiveActorAtEvent = stealActor,
                            ActionStartSeqAtEvent = stealActionStartSeq,
                            PublishedActorAtEvent = pubTurn.RawActorId,
                            PublishedTurnSequenceAtEvent = pubTurn.TurnSequence,
                            PublishedRoundAtEvent = pubTurn.AcceptedRound,
                            DiceSeqAtEvent = curDiceSeq,
                            PlaceSeqAtEvent = curPlaceSeq,
                            Round = stealRound,
                            MatchRoomId = matchRoomId,
                            MatchStartTime = matchStartTime,
                            MatchGeneration = matchGen,
                            LayoutGeneration = eventLayoutGen
                        });
                    }

                    if (hasPlace)
                    {
                        long relocSeq = overrideEventSeq > 0 ? overrideEventSeq : ++_nextEventSeq;
                        if (relocSeq > AtomicRead(ref _latestQueuedMovementSeq)) AtomicWrite(ref _latestQueuedMovementSeq, relocSeq);
                        long relocOrderSeq = overrideOrderSeq > 0 ? overrideOrderSeq : relocSeq;
                        int relocSub = Interlocked.Increment(ref _nextRelocSubIndex);
                        if (_relocationQueue.Count >= MaxQueuedEvents) _relocationQueue.Dequeue();
                        _relocationQueue.Enqueue(new UnitRelocationEvent
                        {
                            Seq = relocSeq,
                            OrderSeq = relocOrderSeq,
                            SubIndex = relocSub,
                            UnitId = placeId,
                            LandId = eff.Place.Place.NodeId,
                            BackLandId = eff.Place.Place.BackNodeId,
                            FrontNodeIds = placeFrontIds,
                            LinglingCaster = eff.Disappear == null ? linglingCaster : 0,
                            DuringPendingTransition = duringTrans,
                            TimestampSec = nowSec,
                            MatchRoomId = matchRoomId,
                            MatchStartTime = matchStartTime,
                            MatchGeneration = matchGen,
                            LayoutGeneration = eventLayoutGen,
                            MapTransitionVersion = transVer
                        });

                        if (!placeTargetIsHero)
                        {
                            // Consistent lock order (_eventOrderLock -> _placeQueueLock) guarantees logical
                            // relocation and exact Place publish atomically as one ordered operation!
                            lock (_placeQueueLock)
                            {
                                long placeSeq = ++_nextPlaceSeq;
                                if (_placeQueue.Count >= MaxQueuedEvents) _placeQueue.Dequeue();
                                _placeQueue.Enqueue(new SkillDisplacementRecord
                                {
                                    EventSeq = relocSeq,
                                    OrderSeq = relocOrderSeq,
                                    PlaceSeq = placeSeq,
                                    TargetMonsterId = placeId,
                                    RelocationSubIndex = relocSub,
                                    LinglingCaster = eff.Disappear == null ? linglingCaster : 0,
                                    CasterPlayerId = ownerId,
                                    SkillId = causeId,
                                    NewLandId = eff.Place.Place.NodeId,
                                    BackLandId = eff.Place.Place.BackNodeId,
                                    FrontNodeIds = placeFrontIds,
                                    MatchRoomId = matchRoomId,
                                    MatchStartTime = matchStartTime,
                                    MatchGeneration = matchGen,
                                    LayoutGeneration = eventLayoutGen,
                                    MapTransitionVersion = transVer,
                                    DuringPendingTransition = duringTrans,
                                    TimestampSec = nowSec
                                });
                            }
                        }
                    }
                }
            }
        }

        private static bool TryExtractLiveAttrEvents(
            HeroAttrEffect eff,
            long matchRoomId,
            long matchStartTime,
            int matchGen,
            out LiveAttrEvent rec,
            out bool hasSeparateBuffRec,
            out LiveAttrEvent buffRec)
        {
            // D6-H5: Match shipped BattleLogic.UpdateAllHeroAttr/UpdateBaseAttr IL (IL_003f-0044, IL_015c-0177)
            // and BuffLogic.OnBuffChanged IL (IL_002b-0035):
            //   - Hp, Gold, CrimeNum, NotSelect, AddMove ALWAYS dispatch to outer eff.PlayerId.
            //   - Buff dispatches to eff.Buff.PlayerId (fallback eff.PlayerId when <= 0).
            long outerId = eff.PlayerId;
            bool anyPrimary = false;
            hasSeparateBuffRec = false;
            buffRec = default;
            rec = new LiveAttrEvent
            {
                UnitId = outerId,
                MatchRoomId = matchRoomId,
                MatchStartTime = matchStartTime,
                MatchGeneration = matchGen
            };

            if (outerId > 0)
            {
                if (eff.Hp != null)
                {
                    rec.HasHp = true;
                    rec.RealHp = eff.Hp.RealHp;
                    rec.RealChangeHp = eff.Hp.RealChangeHp;
                    rec.MaxHp = eff.Hp.MaxHp;
                    anyPrimary = true;
                }
                if (eff.Gold != null)
                {
                    rec.HasGold = true;
                    rec.CurrGold = eff.Gold.CurrGold;
                    rec.ChangeGold = eff.Gold.ChangeGold;
                    anyPrimary = true;
                }
                if (eff.CrimeNum != null)
                {
                    rec.HasCrimeNum = true;
                    rec.CrimeNum = Math.Max(0, eff.CrimeNum.CurrNum);
                    anyPrimary = true;
                }
                if (eff.MarkNum != null)
                {
                    rec.HasMarkNum = true;
                    rec.MarkNum = Math.Max(0, eff.MarkNum.CurrNum);
                    anyPrimary = true;
                }
                // Invalid values must not evict the last usable CD in an overflow bucket.
                if (eff.Cd != null && MonsterSkillCooldownTracker.IsLiveCooldownPayload(eff.Cd.Cd))
                {
                    rec.HasCd = true;
                    rec.CurrCd = eff.Cd.Cd;
                    anyPrimary = true;
                }
                if (eff.NotSelect != null)
                {
                    rec.HasNotSelect = true;
                    rec.NotSelect = eff.NotSelect.NotSelect;
                    anyPrimary = true;
                }
                if (eff.AddMove != null)
                {
                    rec.HasAddMove = true;
                    // Preserve signed modifiers without per-component clamping (D1-M3).
                    rec.CurrAddMove = eff.AddMove.CurrAddMove;
                    rec.CurrDecMove = eff.AddMove.CurrDecMove;
                    anyPrimary = true;
                }
            }
            if (eff.Atk != null)
            {
                long atkTargetId = eff.Atk.PlayerId > 0 ? eff.Atk.PlayerId : outerId;
                if (atkTargetId > 0)
                {
                    rec.HasAtk = true;
                    rec.AtkUnitId = atkTargetId;
                    rec.CurrAtk = eff.Atk.CurrAtk;
                    if (rec.UnitId <= 0) rec.UnitId = atkTargetId;
                    anyPrimary = true;
                }
            }
            if (eff.Buff != null)
            {
                long buffTargetId = eff.Buff.PlayerId > 0 ? eff.Buff.PlayerId : outerId;
                var entries = new List<LiveBuffEntry>(4);
                int buffOp = (int)eff.Buff.Op;
                if (buffOp == 0)
                {
                    // D3-M4: Shipped BuffLogic.<OnBuffChanged> reads ONLY eff.Buff.Buffs for Full (Op == 0),
                    // even when the map is empty and/or singular eff.Buff.Buff is also populated.
                    if (eff.Buff.Buffs != null)
                    {
                        foreach (var kv in eff.Buff.Buffs)
                        {
                            var b = kv.Value;
                            if (b == null) continue;
                            long uid = b.UniqueId != 0 ? b.UniqueId : kv.Key;
                            entries.Add(new LiveBuffEntry(uid, b.BuffId, b.Progress, b.Source != null ? b.Source.Id : 0, hasExplicitKey: true));
                        }
                    }
                }
                else if (eff.Buff.Buff != null)
                {
                    var b = eff.Buff.Buff;
                    entries.Add(new LiveBuffEntry(b.UniqueId, b.BuffId, b.Progress, b.Source != null ? b.Source.Id : 0, hasExplicitKey: true));
                }
                else if (eff.Buff.Buffs != null)
                {
                    foreach (var kv in eff.Buff.Buffs)
                    {
                        var b = kv.Value;
                        if (b == null) continue;
                        long uid = b.UniqueId != 0 ? b.UniqueId : kv.Key;
                        entries.Add(new LiveBuffEntry(uid, b.BuffId, b.Progress, b.Source != null ? b.Source.Id : 0, hasExplicitKey: true));
                    }
                }

                if (buffTargetId > 0)
                {
                    if (!anyPrimary || buffTargetId == outerId)
                    {
                        rec.UnitId = buffTargetId;
                        rec.HasBuff = true;
                        rec.BuffOp = buffOp;
                        rec.BuffEntries = entries;
                        anyPrimary = true;
                    }
                    else
                    {
                        hasSeparateBuffRec = true;
                        buffRec = new LiveAttrEvent
                        {
                            UnitId = buffTargetId,
                            HasBuff = true,
                            BuffOp = buffOp,
                            BuffEntries = entries,
                            MatchRoomId = matchRoomId,
                            MatchStartTime = matchStartTime,
                            MatchGeneration = matchGen
                        };
                    }
                }
            }
            return anyPrimary;
        }

        private void AppendDeferredAttrDeltas(
            HeroAttrEffect eff,
            long matchRoomId,
            long matchStartTime,
            int matchGen,
            long overrideEventSeq,
            bool fromDeferredEffect,
            long overrideBaselineCutoffSeq,
            long overrideOrderSeq,
            double nowSec,
            DeferredDrainBatch targetBatch,
            long attrCauseId = 0,
            long linglingCaster = 0)
        {
            if (TryExtractLiveAttrEvents(eff, matchRoomId, matchStartTime, matchGen, out var rec, out bool hasSepBuff, out var buffRec))
            {
                if (rec.HasAddMove) rec.AddMoveCauseId = attrCauseId;
                if (rec.HasBuff) rec.BuffCauseId = attrCauseId;
                rec.Seq = overrideEventSeq > 0 ? overrideEventSeq : overrideOrderSeq;
                rec.OrderSeq = overrideOrderSeq > 0 ? overrideOrderSeq : rec.Seq;
                rec.BaselineCutoffSeq = overrideBaselineCutoffSeq > 0 ? overrideBaselineCutoffSeq : rec.Seq;
                rec.FromDeferredEffect = fromDeferredEffect;
                targetBatch.Attrs.Add(rec);
                if (hasSepBuff)
                {
                    buffRec.BuffCauseId = attrCauseId;
                    buffRec.Seq = rec.Seq;
                    buffRec.OrderSeq = rec.OrderSeq;
                    buffRec.BaselineCutoffSeq = rec.BaselineCutoffSeq;
                    buffRec.FromDeferredEffect = fromDeferredEffect;
                    targetBatch.Attrs.Add(buffRec);
                }
            }

            if (eff.Disappear != null && (linglingCaster <= 0 || eff.PlayerId <= 0 ||
                eff.Disappear.PlayerId <= 0 || eff.Disappear.PlayerId == eff.PlayerId))
            {
                long disUnitId = eff.Disappear.PlayerId > 0 ? eff.Disappear.PlayerId : eff.PlayerId;
                long disOrderSeq = overrideOrderSeq > 0 ? overrideOrderSeq : overrideEventSeq;
                long disIncarnationSeq = overrideEventSeq > 0 ? overrideEventSeq : disOrderSeq;
                if (disUnitId > 0)
                {
                    targetBatch.Presence.Add(new QueuedPresenceEvent
                    {
                        Seq = disIncarnationSeq,
                        Kind = PresenceEventKind.Disappear,
                        UnitId = disUnitId,
                        MatchRoomId = matchRoomId,
                        MatchStartTime = matchStartTime,
                        MatchGeneration = matchGen,
                        FromDeferredEffect = fromDeferredEffect,
                        LinglingCaster = linglingCaster,
                        HideSubIndex = linglingCaster > 0 ? Interlocked.Increment(ref _nextRelocSubIndex) : 0,
                        ClosureSeq = disOrderSeq,
                        TimestampSec = nowSec
                    });
                }
            }
        }

        private bool TryCaptureObservedHeroRefOnMainThread(long unitId, out WeakReference heroRef)
        {
            heroRef = null;
            if (unitId <= 0 || !IsMainThreadOrUnbound()) return false;
            try
            {
                var pd = Players.Get(unitId);
                var hero = pd != null && pd.player != null ? pd.player.Hero : null;
                if (hero != null)
                {
                    heroRef = new WeakReference(hero);
                    return true;
                }
            }
            catch { }
            return false;
        }

        private void CoalesceOverflowLiveAttrLocked(LiveAttrEvent dropped)
        {
            // Caller MUST hold _eventOrderLock. Preserves the newest scalar value per field + match stamp,
            // folds HP losslessly within ONE (snapshotEpoch, incarnationEpoch) via ClampedHpTransform (D6-H6/H7),
            // and flags any evicted buff delta for explicit inventory invalidation/reseed (D3-H1).
            if (dropped.UnitId <= 0) return;
            var key = (dropped.UnitId, dropped.MatchRoomId, dropped.MatchStartTime, dropped.MatchGeneration, dropped.SnapshotEpoch, dropped.UnitIncarnationEpoch);
            _overflowAttrBuckets.TryGetValue(key, out var bucket);
            bucket.UnitId = dropped.UnitId;
            bucket.MatchRoomId = dropped.MatchRoomId;
            bucket.MatchStartTime = dropped.MatchStartTime;
            bucket.MatchGeneration = dropped.MatchGeneration;
            bucket.SnapshotEpoch = dropped.SnapshotEpoch;
            bucket.UnitIncarnationEpoch = dropped.UnitIncarnationEpoch;
            long dOrder = dropped.OrderSeq > 0 ? dropped.OrderSeq : dropped.Seq;
            long dCutoff = dropped.BaselineCutoffSeq > 0 ? dropped.BaselineCutoffSeq : dropped.Seq;

            if (dropped.HasHp)
            {
                // D4-H1 / D5-H8 / D6-H6 / D6-H7: Every BattleProperty.OnLifeChanged carries an explicit client cap
                // Math.Max(0, dropped.MaxHp), so ALL HP updates in the same (snapshotEpoch, incarnationEpoch) compose
                // in exact O(1) space into ClampedHpTransform with zero eviction and zero drain-timing divergence!
                var tf = bucket.HasHpTransform ? bucket.HpTransform : default;
                tf.Compose(dropped.RealHp, dropped.RealChangeHp, dropped.MaxHp);
                bucket.HasHpTransform = true;
                bucket.HpTransform = tf;
                if (dropped.Seq >= bucket.HpTransformSeq) bucket.HpTransformSeq = dropped.Seq;
                if (dOrder >= bucket.HpTransformOrderSeq) bucket.HpTransformOrderSeq = dOrder;
                if (bucket.HpTransformCutoffSeq == 0 || dCutoff < bucket.HpTransformCutoffSeq) bucket.HpTransformCutoffSeq = dCutoff;
                bucket.HpTransformFromDeferred = dropped.FromDeferredEffect;
                bucket.HpTransformHeroRef = dropped.ObservedHeroRefAtReceipt;
                bucket.HasHpTransformHeroRef = dropped.HasObservedHeroRefAtReceipt;
            }
            if (dropped.HasGold && (!bucket.HasGold || dOrder >= bucket.GoldOrderSeq))
            {
                bucket.HasGold = true;
                bucket.GoldSeq = dropped.Seq;
                bucket.GoldOrderSeq = dOrder;
                bucket.GoldFromDeferred = dropped.FromDeferredEffect;
                bucket.CurrGold = dropped.CurrGold;
                bucket.ChangeGold = dropped.ChangeGold;
                bucket.GoldHeroRef = dropped.ObservedHeroRefAtReceipt;
                bucket.HasGoldHeroRef = dropped.HasObservedHeroRefAtReceipt;
            }
            if (dropped.HasCrimeNum && (!bucket.HasCrimeNum || dOrder >= bucket.CrimeOrderSeq))
            {
                bucket.HasCrimeNum = true;
                bucket.CrimeSeq = dropped.Seq;
                bucket.CrimeOrderSeq = dOrder;
                bucket.CrimeFromDeferred = dropped.FromDeferredEffect;
                bucket.CrimeNum = dropped.CrimeNum;
                bucket.CrimeHeroRef = dropped.ObservedHeroRefAtReceipt;
                bucket.HasCrimeHeroRef = dropped.HasObservedHeroRefAtReceipt;
            }
            if (dropped.HasMarkNum && (!bucket.HasMarkNum || dOrder >= bucket.MarkOrderSeq))
            {
                bucket.HasMarkNum = true;
                bucket.MarkSeq = dropped.Seq;
                bucket.MarkOrderSeq = dOrder;
                bucket.MarkFromDeferred = dropped.FromDeferredEffect;
                bucket.MarkNum = dropped.MarkNum;
                bucket.MarkHeroRef = dropped.ObservedHeroRefAtReceipt;
                bucket.HasMarkHeroRef = dropped.HasObservedHeroRefAtReceipt;
            }
            if (dropped.HasCd && (!bucket.HasCd || dOrder >= bucket.CdOrderSeq))
            {
                bucket.HasCd = true;
                bucket.CdSeq = dropped.Seq;
                bucket.CdOrderSeq = dOrder;
                bucket.CdFromDeferred = dropped.FromDeferredEffect;
                bucket.CurrCd = dropped.CurrCd;
                bucket.CdHeroRef = dropped.ObservedHeroRefAtReceipt;
                bucket.HasCdHeroRef = dropped.HasObservedHeroRefAtReceipt;
            }
            if (dropped.HasNotSelect && (!bucket.HasNotSelect || dOrder >= bucket.NotSelectOrderSeq))
            {
                bucket.HasNotSelect = true;
                bucket.NotSelectSeq = dropped.Seq;
                bucket.NotSelectOrderSeq = dOrder;
                bucket.NotSelectFromDeferred = dropped.FromDeferredEffect;
                bucket.NotSelect = dropped.NotSelect;
                bucket.NotSelectHeroRef = dropped.ObservedHeroRefAtReceipt;
                bucket.HasNotSelectHeroRef = dropped.HasObservedHeroRefAtReceipt;
            }
            if (dropped.HasAddMove)
            {
                bucket.AddMoveOverflowed = true;
                if (!bucket.HasAddMove || dOrder >= bucket.AddMoveOrderSeq)
                {
                    bucket.HasAddMove = true;
                    bucket.AddMoveSeq = dropped.Seq;
                    bucket.AddMoveOrderSeq = dOrder;
                    bucket.AddMoveFromDeferred = dropped.FromDeferredEffect;
                    bucket.CurrAddMove = dropped.CurrAddMove;
                    bucket.CurrDecMove = dropped.CurrDecMove;
                    bucket.AddMoveCauseId = dropped.AddMoveCauseId;
                    bucket.AddMoveHeroRef = dropped.ObservedHeroRefAtReceipt;
                    bucket.HasAddMoveHeroRef = dropped.HasObservedHeroRefAtReceipt;
                }
            }
            if (dropped.HasBuff && (!bucket.HasBuffOverflow || dropped.Seq >= bucket.BuffOverflowSeq))
            {
                bucket.HasBuffOverflow = true;
                bucket.BuffOverflowSeq = dropped.Seq;
                bucket.BuffOverflowHeroRef = dropped.ObservedHeroRefAtReceipt;
                bucket.HasBuffOverflowHeroRef = dropped.HasObservedHeroRefAtReceipt;
            }
            _overflowAttrBuckets[key] = bucket;
        }

        private void EnqueueLiveAttrDeltasLocked(
            HeroAttrEffect eff,
            long matchRoomId,
            long matchStartTime,
            int matchGen,
            long overrideEventSeq = 0,
            bool fromDeferredEffect = false,
            long overrideBaselineCutoffSeq = 0,
            long overrideOrderSeq = 0,
            long attrCauseId = 0,
            long linglingCaster = 0)
        {
            // Caller MUST already hold _eventOrderLock so attr + Disappear publish atomically!
            // A direct 1040 ModifyNum can explicitly signal end-of-turn. A MarkNum decrease
            // alone has no such meaning. Keep this signal ordered with action starts and snapshots.
            if (!fromDeferredEffect && eff.ModifyNum != null && eff.ModifyNum.IsActionEnd)
            {
                long actor = eff.ModifyNum.PlayerId > 0 ? eff.ModifyNum.PlayerId : eff.PlayerId;
                if (actor > 0)
                {
                    EnqueueProtocolTurnLocked(new ProtocolTurnEvent
                    {
                        Kind = 6,
                        ActorId = actor,
                        Round = -1,
                        MatchRoomId = matchRoomId,
                        MatchStartTime = matchStartTime,
                        MatchGeneration = matchGen
                    });
                    // Match the ordered drain's active-actor check even while 1113
                    // leaves the duplicate-start guard unbound. An unfinished sync can
                    // supersede this end independently of a real Move.End.
                    if ((_actorForPlayerEnds == 0 || _actorForPlayerEnds == actor) &&
                        IsMatchingEventStamp(matchRoomId, matchStartTime, matchGen))
                    {
                        _confirmedPlayerEndSeq = _nextEventSeq;
                        // Another 1113 can arrive before this end reaches the ordered drain.
                        if (_completedReplayRound == _latestQueuedRound &&
                            _playersForReplay.TryGetValue(actor, out var replayPlayer))
                        {
                            replayPlayer.ActionEnd = true;
                            _playersForReplay[actor] = replayPlayer;
                        }
                    }
                }
            }
            long targetId = eff.PlayerId;
            if (TryExtractLiveAttrEvents(eff, matchRoomId, matchStartTime, matchGen, out var rec, out bool hasSepBuff, out var buffRec))
            {
                if (rec.HasAddMove) rec.AddMoveCauseId = attrCauseId;
                if (rec.HasBuff) rec.BuffCauseId = attrCauseId;
                if (hasSepBuff) buffRec.BuffCauseId = attrCauseId;
                void StampAndEnqueue(LiveAttrEvent item)
                {
                    long applySeq = ++_nextEventSeq;
                    item.Seq = overrideEventSeq > 0 ? overrideEventSeq : applySeq;
                    item.OrderSeq = overrideOrderSeq > 0 ? overrideOrderSeq : applySeq;
                    item.BaselineCutoffSeq = overrideBaselineCutoffSeq > 0 ? overrideBaselineCutoffSeq : item.Seq;
                    item.FromDeferredEffect = fromDeferredEffect;
                    item.SnapshotEpoch = _attrCoalescingEpoch;
                    item.UnitIncarnationEpoch = _enqueuedUnitIncarnationEpoch.TryGetValue(item.UnitId, out long uEp) ? uEp : 0L;
                    if (TryCaptureObservedHeroRefOnMainThread(item.UnitId, out var heroRef))
                    {
                        item.ObservedHeroRefAtReceipt = heroRef;
                        item.HasObservedHeroRefAtReceipt = true;
                    }
                    if (_liveAttrQueue.Count >= MaxQueuedEvents)
                    {
                        CoalesceOverflowLiveAttrLocked(_liveAttrQueue.Dequeue());
                    }
                    _liveAttrQueue.Enqueue(item);
                }

                StampAndEnqueue(rec);
                if (hasSepBuff)
                {
                    StampAndEnqueue(buffRec);
                }
            }

            if (eff.Disappear != null && (linglingCaster <= 0 || eff.PlayerId <= 0 ||
                eff.Disappear.PlayerId <= 0 || eff.Disappear.PlayerId == eff.PlayerId))
            {
                long disUnitId = eff.Disappear.PlayerId > 0 ? eff.Disappear.PlayerId : targetId;
                EnqueuePresenceEventLocked(
                    PresenceEventKind.Disappear,
                    disUnitId,
                    matchRoomId,
                    matchStartTime,
                    matchGen,
                    overrideSeq: overrideEventSeq,
                    fromDeferredEffect: fromDeferredEffect,
                    linglingCaster: linglingCaster);
            }
        }

        private void OnFightResolved(FightSnapshot snap)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            int handoffEpoch = AtomicRead(ref _matchHandoffEpoch);
            if (!_acceptEvents) return;
            PublishCombatEvent(snap.BattleId, snap.AttackerPlayerId, snap.DefenderPlayerId, entryEpoch, handoffEpoch);
        }

        private void OnBattleUpdate(Battle b)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            int handoffEpoch = AtomicRead(ref _matchHandoffEpoch);
            if (!_acceptEvents || b == null) return;
            long atk = b.Attacker != null ? b.Attacker.PlayerId : 0;
            long def = b.Defender != null ? b.Defender.PlayerId : 0;
            PublishCombatEvent(b.BattleId, atk, def, entryEpoch, handoffEpoch);
        }

        /// <summary>
        /// Single publication owner for combat receipts (R9-H1, R9-H2, R9-H3, R10-H3, R10-M1, R10-M2, Opt #1):
        /// validates participants, reads ZERO live client state (no <c>Players.TryGetMatch</c>, no reflection,
        /// no client dictionary probe), binds match identity + sequenced action/round state + BattleId registration
        /// + queue insertion atomically under <see cref="_eventOrderLock"/>.
        /// </summary>
        private void PublishCombatEvent(long battleId, long atk, long def, int entryEpoch, int handoffEpoch)
        {
            if (!ReplayBoundaryRules.HasValidCombatParticipant(atk, def)) return;
            int layoutGen = AtomicRead(ref _layoutGeneration);
            var pubTurn = AtomicRead(ref _publishedTurn);
            var ctx = AtomicRead(ref _combatCaptureContext);
            int curDiceSeq = CommittedDiceSequence;
            long curPlaceSeq = LatestPlaceSequence;
            long orderSeq = Interlocked.Increment(ref _bossOrderSeq);

            lock (_eventOrderLock)
            {
                if (!CanPublishUnstampedLocked(entryEpoch, handoffEpoch)) return;
                // R10-M1: Read main-thread published match identity atomically under _eventOrderLock (zero client reads!).
                long matchRoomId = AtomicRead(ref _matchRoomId);
                long matchStartTime = AtomicRead(ref _matchStartTime);
                if (matchRoomId == 0 && matchStartTime == 0 && ctx != null && (ctx.MatchRoomId != 0 || ctx.MatchStartTime != 0))
                {
                    matchRoomId = ctx.MatchRoomId;
                    matchStartTime = ctx.MatchStartTime;
                }
                int matchGen = AtomicRead(ref _matchGeneration);

                bool ctxMatches = ctx != null &&
                                  ctx.LayoutGeneration == layoutGen &&
                                  ((matchRoomId == 0 && matchStartTime == 0) ||
                                   (ctx.MatchRoomId == matchRoomId && ctx.MatchStartTime == matchStartTime));
                long ctxSeq = ctx != null ? ctx.SnapshotEventSeq : 0L;

                // R10-H3: If a queued 1026 ActionStart or 1015/1117 round change arrived AFTER the immutable
                // CombatCaptureContext was published, bind to that sequenced turn state instead of an obsolete actor!
                bool hasNewerQueuedRound =
                    _latestQueuedRoundSeq > ctxSeq &&
                    _latestQueuedRound >= 0 &&
                    MatchesQueuedTurnIdentity(_latestQueuedRoundRoomId, _latestQueuedRoundTime, _latestQueuedRoundGen, matchRoomId, matchStartTime, matchGen);
                bool hasNewerQueuedAction =
                    _latestQueuedActionStartSeq > ctxSeq &&
                    MatchesQueuedTurnIdentity(_latestQueuedActionStartRoomId, _latestQueuedActionStartTime, _latestQueuedActionStartGen, matchRoomId, matchStartTime, matchGen);

                long liveActor = ctxMatches && ctx.ActiveActorId > 0 ? ctx.ActiveActorId : pubTurn.RawActorId;
                long actionStartSeq = 0L;
                int curRound = ctxMatches && ctx.CurrentRound >= 0 ? ctx.CurrentRound : pubTurn.AcceptedRound;
                if (hasNewerQueuedRound)
                {
                    curRound = _latestQueuedRound;
                }
                if (hasNewerQueuedAction)
                {
                    liveActor = _latestQueuedActionStartActorId;
                    actionStartSeq = _latestQueuedActionStartActorId > 0 ? _latestQueuedActionStartSeq : 0L;
                }
                else if (hasNewerQueuedRound)
                {
                    liveActor = 0;
                }

                // R10-H3: Use snapshot tile data ONLY when its SnapshotEventSeq covers the receipt (no newer
                // turn/round switch or queued movement since the snapshot was captured!).
                bool ctxTilesCoverReceipt = ctxMatches &&
                                            !hasNewerQueuedRound &&
                                            !hasNewerQueuedAction &&
                                            AtomicRead(ref _latestQueuedMovementSeq) <= ctxSeq;
                IReadOnlyList<LiveBuffEntry> atkLiveMarks = null;
                IReadOnlyList<LiveBuffEntry> defLiveMarks = null;
                int atkLand = -1;
                int defLand = -1;
                if (ctxMatches)
                {
                    if (atk > 0)
                    {
                        if (ctxTilesCoverReceipt && ctx.UnitLandIds.TryGetValue(atk, out int aLand)) atkLand = aLand;
                        ctx.UnitBossMarks.TryGetValue(atk, out atkLiveMarks);
                    }
                    if (def > 0)
                    {
                        if (ctxTilesCoverReceipt && ctx.UnitLandIds.TryGetValue(def, out int dLand)) defLand = dLand;
                        ctx.UnitBossMarks.TryGetValue(def, out defLiveMarks);
                    }
                }

                // R10-M1 + R10-M2: Register generation/match-scoped BattleId and enqueue immediately with ZERO
                // client reflection/dictionary probes in between so no probe exception can swallow a registered fight!
                // Snapshot continuity is decided by the ordered drain. Defer registration across that boundary.
                bool registerAfterSnapshot = _pendingCombatSnapshotSeq > 0;
                if (!registerAfterSnapshot && !_battleRegistry.TryRegisterFirstReceipt(matchRoomId, matchStartTime, matchGen, battleId)) return;
                long seq = ++_nextEventSeq;
                if (_combatQueue.Count >= MaxQueuedEvents) _combatQueue.Dequeue();
                _combatQueue.Enqueue(new CombatRecord
                {
                    EventSeq = seq,
                    RegisterAfterSnapshot = registerAfterSnapshot,
                    BattleId = battleId,
                    CombatOrderSeq = orderSeq,
                    AttackerId = atk,
                    DefenderId = def,
                    AttackerLandId = atkLand,
                    DefenderLandId = defLand,
                    AttackerLiveBossMarkEntries = atkLiveMarks,
                    DefenderLiveBossMarkEntries = defLiveMarks,
                    ActiveActorAtEvent = liveActor,
                    ActionStartSeqAtEvent = actionStartSeq,
                    PublishedActorAtEvent = pubTurn.RawActorId,
                    PublishedTurnSequenceAtEvent = pubTurn.TurnSequence,
                    PublishedRoundAtEvent = pubTurn.AcceptedRound,
                    DiceSeqAtEvent = curDiceSeq,
                    PlaceSeqAtEvent = curPlaceSeq,
                    Round = curRound,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen,
                    LayoutGeneration = layoutGen
                });
            }
        }

        private void OnSkillUsed(long playerId, int skillId)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            int layoutGen = AtomicRead(ref _layoutGeneration);
            int curRound = AtomicRead(ref _publishedTurn).AcceptedRound;
            // R3-M3: GameEvents.SkillUsed is an unkeyed SDK pre-handler callback; NEVER stamp HasExplicitCdPayload=true
            // from a pre-handler live probe (which could read a stale value like 4 and overwrite a wire 5056 sentinel 98!).
            // Wire 5056 always takes precedence; absent wire 5056, post-dispatch live reads resolve it cleanly.
            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                bool queuedRoundMatches = _latestQueuedRound >= 0 &&
                                          _latestQueuedRoundRoomId == matchRoomId &&
                                          _latestQueuedRoundTime == matchStartTime &&
                                          _latestQueuedRoundGen == matchGen;
                if (queuedRoundMatches && _latestQueuedRoundSeq > AtomicRead(ref _lastAppliedRoundEventSeq))
                {
                    // Honor BOTH forward RoundStart AND backward 1113 seek round updates strictly by sequence (Codex Med #2)!
                    curRound = _latestQueuedRound;
                }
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
                        RecordStreamOverflowLocked(_skillQueueOverflows, seq, matchRoomId, matchStartTime, matchGen, playerId);
                    }
                }
                _skillQueue.Enqueue(new SkillCastRecord
                {
                    EventSeq = seq,
                    CapturedRound = curRound,
                    CasterPlayerId = playerId,
                    SkillId = skillId,
                    HasExplicitCdPayload = false,
                    AppliedCd = -1,
                    IsSentinelCd = false,
                    FromRawProtocol = false,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen,
                    LayoutGeneration = layoutGen,
                    TimestampSec = MonotonicSeconds()
                });
            }
        }
    }
}
