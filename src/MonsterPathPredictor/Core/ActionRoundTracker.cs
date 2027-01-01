using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    public readonly struct TurnBoundaryResult
    {
        public bool BoundaryAdvanced { get; }
        public bool RoundChanged { get; }
        public bool ShouldResetMovementState { get; }
        public bool SampleRejected { get; }

        public TurnBoundaryResult(
            bool boundaryAdvanced,
            bool roundChanged,
            bool shouldResetMovementState,
            bool sampleRejected = false)
        {
            BoundaryAdvanced = boundaryAdvanced;
            RoundChanged = roundChanged;
            ShouldResetMovementState = shouldResetMovementState;
            SampleRejected = sampleRejected;
        }
    }

    /// <summary>
    /// Pure-C# turn/round/acted-monster tracker handling all asynchronous client delivery orders:
    ///   - (7,A) -> (8,A) -> (8,A) -> (8,B): repeated stale-actor reads never fabricate a round-8 turn for A.
    ///   - (7,A) -> (7,null) -> (7,A): transient null actor preserves A's active turn state.
    ///   - (7,A) -> (8,null) -> (8,A): pending null-round reset advances cleanly once identity returns.
    ///   - (3,A) -> (3,B,dice=1) -> (3,B,dice=2,owner=B): actor-first first dice roll coalesces with B's turn.
    ///   - (7,A) -> (8,A) -> (-1,B): unavailable round read uses _lastObservedRound=8, never miscrediting A.
    /// </summary>
    public sealed class ActionRoundTracker
    {
        // Inferred completions observed from actor switches (A -> B): value tracks whether server ActionEnd=true
        // has caught up yet, preventing a lagging server ActionEnd=false from erasing a just-completed turn.
        private readonly Dictionary<long, bool> _inferredActedSawServerTrue = new Dictionary<long, bool>();
        private readonly HashSet<long> _serverActedMonsterIdsThisRound = new HashSet<long>();
        private readonly Dictionary<long, bool> _provisionalInferredActedSawServerTrue = new Dictionary<long, bool>();
        private readonly Dictionary<long, (bool Value, int Round, bool IsCarriedStale)> _serverActionEndHistory =
            new Dictionary<long, (bool Value, int Round, bool IsCarriedStale)>();
        private readonly Dictionary<long, int> _lastActedTurnSeqByMonster = new Dictionary<long, int>();
        private readonly Dictionary<long, int> _provisionalLastActedTurnSeqByMonster = new Dictionary<long, int>();
        private readonly Dictionary<long, int> _tailAppendOrderByMonster = new Dictionary<long, int>();
        private readonly HashSet<long> _deferredToNextRoundMonsters = new HashSet<long>();
        private readonly HashSet<long> _explicitBaseCohortMonsters = new HashSet<long>();
        private readonly Dictionary<long, int> _provisionalTailAppendOrderByMonster = new Dictionary<long, int>();
        private readonly HashSet<long> _provisionalDeferredToNextRoundMonsters = new HashSet<long>();
        private readonly HashSet<long> _provisionalExplicitBaseCohortMonsters = new HashSet<long>();

        // Player completions must never participate in monster queue freezing or rollover detection.
        // The active player can already be finished while presentation waits for the next actor.
        // An inferred switch alone cannot prove a rewind. A confirmed end after
        // a buffered roll must also survive that owner's first delayed poll.
        private enum PlayerTurnEnd { Inferred, Confirmed, ConfirmedAfterRoll }
        private readonly Dictionary<long, PlayerTurnEnd> _completedPlayerTurns = new Dictionary<long, PlayerTurnEnd>();
        private int _playerSnapshotBindingTurnSeq = -1;
        private bool _awaitingPlayerSnapshotPoll;
        internal long PendingRollActorId { get; private set; }

        private long _activeActorId;
        private int _activeActorStartedRound = -1;
        private int _lastObservedRound = -1;
        private bool _pendingNullRoundReset;
        private bool _staleActorRoundPending;
        private bool _activeActorProvisionalNextRound;
        private bool _hasProvisionalNextRound;
        private int _provisionalNextRoundNumber = -1;
        private bool _activeActorSawServerActionEndTrue;
        private bool _activeActorIncarnationRetired;
        private bool _actorAwaitingFirstDice;
        // Presentation can trail a whole burst of 1026s, including the first outgoing actor.
        private readonly HashSet<long> _outgoingActorsAwaitingPoll = new HashSet<long>();
        private bool _monsterPhaseFrozen;
        private int _nextTailAppendOrder;
        private bool _provisionalMonsterPhaseFrozen;
        private int _provisionalNextTailAppendOrder;
        private int _turnSequence;
        private int _lastConsumedDiceEpoch;

        public long ActiveActorId => _activeActorId;
        public long EffectiveActiveActorId => (_staleActorRoundPending || _pendingNullRoundReset || _activeActorIncarnationRetired) ? 0L : _activeActorId;
        public bool IsCurrentActorStalePendingRound => _staleActorRoundPending;
        public bool IsPendingNullRoundReset => _pendingNullRoundReset;
        public bool IsProvisionalNextRoundActive => _hasProvisionalNextRound;
        public bool IsMonsterPhaseFrozen => _hasProvisionalNextRound ? _provisionalMonsterPhaseFrozen : _monsterPhaseFrozen;
        public bool HasActiveActorConfirmedActionEnd => _activeActorSawServerActionEndTrue;
        public bool HasAnyMonsterActedThisRound => _hasProvisionalNextRound
            ? _provisionalInferredActedSawServerTrue.Count > 0
            : (_inferredActedSawServerTrue.Count > 0 || _serverActedMonsterIdsThisRound.Count > 0);
        public int ActiveActorStartedRound => _activeActorStartedRound;
        public int LastObservedRound => _lastObservedRound;
        public int EffectiveRoundNumber => _hasProvisionalNextRound ? _provisionalNextRoundNumber : _lastObservedRound;
        public int TurnSequence => _turnSequence;

        private void FreezeForConfirmedMonsterInActiveRound(long monsterId)
        {
            FreezeMonsterPhase();
            if (monsterId > 0)
            {
                if (_hasProvisionalNextRound) _provisionalDeferredToNextRoundMonsters.Remove(monsterId);
                else _deferredToNextRoundMonsters.Remove(monsterId);
            }
        }

        public void ReconcileContinuousReplayCheckpoint(
            int checkpointRound,
            HashSet<long> survivingSameIncarnationIds,
            HashSet<long> changedIncarnationIds,
            long checkpointActorId = 0,
            bool activePlayerSurvives = false)
        {
            PendingRollActorId = 0;
            bool sameTurn = checkpointRound == EffectiveRoundNumber && EffectiveActiveActorId > 0 &&
                (activePlayerSurvives || survivingSameIncarnationIds == null || survivingSameIncarnationIds.Contains(EffectiveActiveActorId)) &&
                (changedIncarnationIds == null || !changedIncarnationIds.Contains(EffectiveActiveActorId));
            if (_hasProvisionalNextRound && checkpointRound == _provisionalNextRoundNumber)
            {
                PromoteProvisionalRound(checkpointRound);
                _lastObservedRound = checkpointRound;
            }
            else if (checkpointRound >= 0 && !_hasProvisionalNextRound && checkpointRound > _lastObservedRound)
            {
                _lastObservedRound = checkpointRound;
            }

            if (changedIncarnationIds != null)
            {
                foreach (long cid in changedIncarnationIds)
                {
                    RemoveDeadMonster(cid);
                }
            }

            bool isLaggingDuringProvisional =
                _hasProvisionalNextRound && checkpointRound >= 0 && checkpointRound < _provisionalNextRoundNumber;
            if (!isLaggingDuringProvisional && survivingSameIncarnationIds != null)
            {
                RetainFrozenQueueUnitIds(survivingSameIncarnationIds);
            }

            if (checkpointActorId > 0 && checkpointActorId != EffectiveActiveActorId)
            {
                // The checkpoint already fixes the round. Do not infer a rollover from presentation order.
                ObserveExplicitActionStart(checkpointActorId, checkpointRound,
                    id => survivingSameIncarnationIds != null && survivingSameIncarnationIds.Contains(id), null);
            }
            else if (!sameTurn) _turnSequence++;
        }

        public void FreezeMonsterPhase()
        {
            if (_hasProvisionalNextRound)
                _provisionalMonsterPhaseFrozen = true;
            else
                _monsterPhaseFrozen = true;
        }

        public int GetTailAppendOrder(long monsterId)
        {
            if (monsterId <= 0) return 0;
            if (_hasProvisionalNextRound)
                return _provisionalTailAppendOrderByMonster.TryGetValue(monsterId, out int pOrd) ? pOrd : 0;
            return _tailAppendOrderByMonster.TryGetValue(monsterId, out int ord) ? ord : 0;
        }

        public bool IsDeferredToNextRound(long monsterId)
        {
            if (monsterId <= 0) return false;
            return _hasProvisionalNextRound
                ? _provisionalDeferredToNextRoundMonsters.Contains(monsterId)
                : _deferredToNextRoundMonsters.Contains(monsterId);
        }

        public bool HasObservedServerActionEndFalseInCurrentRound(long monsterId)
        {
            if (monsterId <= 0) return false;
            if (!_serverActionEndHistory.TryGetValue(monsterId, out var prev) || prev.Value) return false;
            int effRound = EffectiveRoundNumber;
            return effRound < 0 || prev.Round == effRound;
        }

        public bool HasExplicitSpawnClassification(long monsterId)
        {
            if (monsterId <= 0) return false;
            if (_hasProvisionalNextRound)
            {
                return _provisionalExplicitBaseCohortMonsters.Contains(monsterId) ||
                       _provisionalTailAppendOrderByMonster.ContainsKey(monsterId) ||
                       _provisionalDeferredToNextRoundMonsters.Contains(monsterId);
            }
            return _explicitBaseCohortMonsters.Contains(monsterId) ||
                   _tailAppendOrderByMonster.ContainsKey(monsterId) ||
                   _deferredToNextRoundMonsters.Contains(monsterId);
        }

        public void RecordPreFreezeSpawn(long monsterId)
        {
            if (monsterId <= 0 || IsMonsterPhaseFrozen) return;
            if (_hasProvisionalNextRound)
            {
                _provisionalExplicitBaseCohortMonsters.Add(monsterId);
                _provisionalTailAppendOrderByMonster.Remove(monsterId);
                _provisionalDeferredToNextRoundMonsters.Remove(monsterId);
                return;
            }
            _explicitBaseCohortMonsters.Add(monsterId);
            _tailAppendOrderByMonster.Remove(monsterId);
            _deferredToNextRoundMonsters.Remove(monsterId);
        }

        public void RetainFrozenQueueUnitIds(HashSet<long> presentUnitIds)
        {
            if (presentUnitIds == null) return;
            PruneFrozenQueueMaps(_tailAppendOrderByMonster, _deferredToNextRoundMonsters, _explicitBaseCohortMonsters, presentUnitIds);
            PruneFrozenQueueMaps(_provisionalTailAppendOrderByMonster, _provisionalDeferredToNextRoundMonsters, _provisionalExplicitBaseCohortMonsters, presentUnitIds);
        }

        private static void PruneFrozenQueueMaps(
            Dictionary<long, int> tailMap,
            HashSet<long> deferredSet,
            HashSet<long> baseSet,
            HashSet<long> keepIds)
        {
            if (tailMap.Count > 0)
            {
                List<long> drop = null;
                foreach (long id in tailMap.Keys)
                {
                    if (!keepIds.Contains(id))
                    {
                        if (drop == null) drop = new List<long>(4);
                        drop.Add(id);
                    }
                }
                if (drop != null)
                {
                    for (int i = 0; i < drop.Count; i++) tailMap.Remove(drop[i]);
                }
            }
            deferredSet.IntersectWith(keepIds);
            baseSet.IntersectWith(keepIds);
        }

        /// <summary>
        /// Records a brand-new monster spawn / new incarnation arriving while the current round's monster action
        /// queue is frozen. Mid-monster-phase spawns receive a monotonic 1-based <see cref="MonsterState.TailAppendOrder"/>;
        /// round-closing deployments (after all queued monsters finished acting) are marked deferred until next round.
        /// Idempotent for the same unit within the active round.
        /// </summary>
        public void RecordMonsterPhaseSpawn(long monsterId, bool isClosingDeployment = false)
        {
            if (monsterId <= 0 || !IsMonsterPhaseFrozen) return;
            if (_hasProvisionalNextRound)
            {
                if (_provisionalExplicitBaseCohortMonsters.Contains(monsterId) ||
                    _provisionalTailAppendOrderByMonster.ContainsKey(monsterId) ||
                    _provisionalDeferredToNextRoundMonsters.Contains(monsterId))
                    return;
                if (isClosingDeployment)
                {
                    _provisionalDeferredToNextRoundMonsters.Add(monsterId);
                }
                else
                {
                    _provisionalTailAppendOrderByMonster[monsterId] = ++_provisionalNextTailAppendOrder;
                }
                return;
            }
            if (_explicitBaseCohortMonsters.Contains(monsterId) ||
                _tailAppendOrderByMonster.ContainsKey(monsterId) ||
                _deferredToNextRoundMonsters.Contains(monsterId))
                return;
            if (isClosingDeployment)
            {
                _deferredToNextRoundMonsters.Add(monsterId);
            }
            else
            {
                _tailAppendOrderByMonster[monsterId] = ++_nextTailAppendOrder;
            }
        }

        /// <summary>
        /// Frozen-queue-aware priority comparison for round-rollover inference: a mid-monster-phase reinforcement
        /// (TailAppendOrder &gt; 0) acting AFTER a base-cohort monster (TailAppendOrder == 0) is strictly LATER in the
        /// same round even if its ActionWeight is lower, preventing false provisional round N+1 rollovers.
        /// </summary>
        public bool IsEarlierFrozenQueuePriority(long incomingId, long previousId, bool fallbackBasePriorityEarlier)
        {
            if (incomingId <= 0 || previousId <= 0 || incomingId == previousId) return false;
            bool curDeferred = IsDeferredToNextRound(incomingId);
            bool prevDeferred = IsDeferredToNextRound(previousId);
            if (curDeferred) return false;
            if (prevDeferred) return true;

            int curTail = GetTailAppendOrder(incomingId);
            int prevTail = GetTailAppendOrder(previousId);
            if (curTail > 0 && prevTail <= 0) return false;
            if (curTail <= 0 && prevTail > 0) return true;
            if (curTail > 0 && prevTail > 0) return curTail < prevTail;
            return fallbackBasePriorityEarlier;
        }

        public void Reset(int currentDiceEpoch = 0)
        {
            _inferredActedSawServerTrue.Clear();
            _serverActedMonsterIdsThisRound.Clear();
            _provisionalInferredActedSawServerTrue.Clear();
            _serverActionEndHistory.Clear();
            _completedPlayerTurns.Clear();
            PendingRollActorId = 0;
            _awaitingPlayerSnapshotPoll = false;
            _lastActedTurnSeqByMonster.Clear();
            _provisionalLastActedTurnSeqByMonster.Clear();
            _tailAppendOrderByMonster.Clear();
            _deferredToNextRoundMonsters.Clear();
            _explicitBaseCohortMonsters.Clear();
            _provisionalTailAppendOrderByMonster.Clear();
            _provisionalDeferredToNextRoundMonsters.Clear();
            _provisionalExplicitBaseCohortMonsters.Clear();
            _outgoingActorsAwaitingPoll.Clear();
            _activeActorId = 0;
            _activeActorStartedRound = -1;
            _lastObservedRound = -1;
            _pendingNullRoundReset = false;
            _staleActorRoundPending = false;
            _activeActorProvisionalNextRound = false;
            _hasProvisionalNextRound = false;
            _provisionalNextRoundNumber = -1;
            _activeActorSawServerActionEndTrue = false;
            _activeActorIncarnationRetired = false;
            _actorAwaitingFirstDice = false;
            _monsterPhaseFrozen = false;
            _nextTailAppendOrder = 0;
            _provisionalMonsterPhaseFrozen = false;
            _provisionalNextTailAppendOrder = 0;
            _turnSequence = 0;
            _playerSnapshotBindingTurnSeq = -1;
            _lastConsumedDiceEpoch = currentDiceEpoch;
        }

        /// <summary>
        /// Resets round and acted-monster state when an explicit <c>1113 ReplaySnapshotS2C</c> seeks
        /// backward to an earlier round, while advancing <see cref="TurnSequence"/> monotonically so
        /// stale pre-seek turn tokens cannot match the rebuilt replay state (D3-L3).
        /// </summary>
        public void ResetForReplaySeek(int targetRound, HashSet<long> preserveFrozenQueueForUnitIds = null)
        {
            _inferredActedSawServerTrue.Clear();
            _serverActedMonsterIdsThisRound.Clear();
            _provisionalInferredActedSawServerTrue.Clear();
            _serverActionEndHistory.Clear();
            _completedPlayerTurns.Clear();
            PendingRollActorId = 0;
            _awaitingPlayerSnapshotPoll = false;
            _lastActedTurnSeqByMonster.Clear();
            _provisionalLastActedTurnSeqByMonster.Clear();
            bool preserveFrozen = preserveFrozenQueueForUnitIds != null;
            if (preserveFrozen)
            {
                if (_hasProvisionalNextRound && targetRound == _provisionalNextRoundNumber)
                {
                    _monsterPhaseFrozen = _provisionalMonsterPhaseFrozen;
                    _nextTailAppendOrder = _provisionalNextTailAppendOrder;
                    _tailAppendOrderByMonster.Clear();
                    foreach (var kv in _provisionalTailAppendOrderByMonster)
                        _tailAppendOrderByMonster[kv.Key] = kv.Value;
                    _deferredToNextRoundMonsters.Clear();
                    foreach (long id in _provisionalDeferredToNextRoundMonsters)
                        _deferredToNextRoundMonsters.Add(id);
                    _explicitBaseCohortMonsters.Clear();
                    foreach (long id in _provisionalExplicitBaseCohortMonsters)
                        _explicitBaseCohortMonsters.Add(id);
                }
                PruneFrozenQueueMaps(_tailAppendOrderByMonster, _deferredToNextRoundMonsters, _explicitBaseCohortMonsters, preserveFrozenQueueForUnitIds);
            }
            else
            {
                _tailAppendOrderByMonster.Clear();
                _deferredToNextRoundMonsters.Clear();
                _explicitBaseCohortMonsters.Clear();
                _monsterPhaseFrozen = false;
                _nextTailAppendOrder = 0;
            }
            _provisionalTailAppendOrderByMonster.Clear();
            _provisionalDeferredToNextRoundMonsters.Clear();
            _provisionalExplicitBaseCohortMonsters.Clear();
            _outgoingActorsAwaitingPoll.Clear();
            _activeActorId = 0;
            _activeActorStartedRound = -1;
            _lastObservedRound = targetRound >= 0 ? targetRound : -1;
            _pendingNullRoundReset = false;
            _staleActorRoundPending = false;
            _activeActorProvisionalNextRound = false;
            _hasProvisionalNextRound = false;
            _provisionalNextRoundNumber = -1;
            _activeActorSawServerActionEndTrue = false;
            _activeActorIncarnationRetired = false;
            _actorAwaitingFirstDice = false;
            _provisionalMonsterPhaseFrozen = false;
            _provisionalNextTailAppendOrder = 0;
            _turnSequence++;
        }

        public bool HasPlayerFinishedTurn(long playerId) => _completedPlayerTurns.ContainsKey(playerId);
        internal bool HasConfirmedPlayerActionEnd(long playerId) =>
            _completedPlayerTurns.TryGetValue(playerId, out var end) && end != PlayerTurnEnd.Inferred;
        internal bool HasEndedPendingRoll(long playerId) =>
            _completedPlayerTurns.TryGetValue(playerId, out var end) && end == PlayerTurnEnd.ConfirmedAfterRoll;
        internal bool IsPlayerSnapshotBindingTurn => _playerSnapshotBindingTurnSeq == _turnSequence;

        // A deduplicated 5022 establishes who may end the turn before the
        // presentation poll consumes the roll. Keep movement and turn counting
        // on their existing poll path.
        internal void ObserveOrderedRoll(long actorId)
        {
            // A completed action cannot absorb the next roll as its first.
            // The consuming poll must advance the turn before sampling live flags.
            if (actorId == EffectiveActiveActorId && HasConfirmedPlayerActionEnd(actorId))
                _actorAwaitingFirstDice = false;
            PendingRollActorId = actorId;
            _completedPlayerTurns.Remove(actorId);
        }

        internal void ConfirmCheckpointRoll(long actorId)
        {
            // The snapshot retired the buffered roll before its first poll.
            // A later distinct roll must advance the turn.
            if (actorId > 0 && actorId == EffectiveActiveActorId)
                _actorAwaitingFirstDice = false;
        }

        public void ConfirmPlayerActionEnd(long playerId)
        {
            if (playerId > 0) _completedPlayerTurns[playerId] = PendingRollActorId == playerId
                ? PlayerTurnEnd.ConfirmedAfterRoll : PlayerTurnEnd.Confirmed;
        }

        public void ForgetPlayerTurn(long playerId) => _completedPlayerTurns.Remove(playerId);

        public void ResetPlayerTurnsAtSnapshot()
        {
            _completedPlayerTurns.Clear();
            PendingRollActorId = 0;
            _awaitingPlayerSnapshotPoll = true;
            _playerSnapshotBindingTurnSeq = -1;
        }

        private void BeginActorTurn(long incomingId, bool outgoingWasMonster, bool startsProvisionalRound)
        {
            if (startsProvisionalRound)
            {
                _completedPlayerTurns.Clear();
            }
            else if (!outgoingWasMonster && EffectiveActiveActorId > 0 &&
                     (_activeActorStartedRound < 0 || _activeActorStartedRound == EffectiveRoundNumber))
            {
                // During a burst of 1026s the roster may not have arrived yet. Only a subsequent
                // player lookup can consume this evidence, even if the actor's role was unknown.
                if (!_completedPlayerTurns.ContainsKey(_activeActorId))
                    _completedPlayerTurns[_activeActorId] = PlayerTurnEnd.Inferred;
            }
            // An extra turn (including a same-actor roll) makes the player pending again.
            _completedPlayerTurns.Remove(incomingId);
        }

        public bool HasActedThisRound(long monsterId)
        {
            if (monsterId == 0 || monsterId == EffectiveActiveActorId) return false;
            if (_hasProvisionalNextRound)
            {
                return _provisionalInferredActedSawServerTrue.ContainsKey(monsterId);
            }
            return _inferredActedSawServerTrue.ContainsKey(monsterId) ||
                   _serverActedMonsterIdsThisRound.Contains(monsterId);
        }

        public void MarkActedThisRound(long monsterId)
        {
            if (monsterId == 0 || monsterId == EffectiveActiveActorId) return;
            if (_hasProvisionalNextRound)
            {
                _provisionalInferredActedSawServerTrue[monsterId] = true;
                return;
            }
            if (_inferredActedSawServerTrue.ContainsKey(monsterId))
            {
                _inferredActedSawServerTrue[monsterId] = true;
            }
            _serverActedMonsterIdsThisRound.Add(monsterId);
        }

        public void ClearActedThisRound(long monsterId)
        {
            if (monsterId == 0) return;
            _inferredActedSawServerTrue.Remove(monsterId);
            _serverActedMonsterIdsThisRound.Remove(monsterId);
            _provisionalInferredActedSawServerTrue.Remove(monsterId);
        }

        /// <summary>
        /// Reconciles protocol <c>Hero.ActionEnd</c> against observed turn completions without letting
        /// a stale/lagging <c>ActionEnd=false</c> erase a just-completed turn or a carried prior-round
        /// <c>ActionEnd=true</c> miscredit the new round, while still crediting genuine cross-round
        /// <c>false -&gt; true</c> completions and preserving confirmations sampled while active.
        /// </summary>
        public void ReconcileServerActionEnd(long monsterId, bool serverActionEnd, int currentRound)
        {
            if (monsterId == 0) return;

            // Ignore samples stamped with a regressing round number.
            if (currentRound >= 0 && _lastObservedRound >= 0 && currentRound < _lastObservedRound)
            {
                return;
            }

            // While waiting for Room.Round to catch up to an already-started provisional next round,
            // non-active monsters' protocol ActionEnd still reflects the previous round.
            bool laggingRoundDuringProvisional =
                _hasProvisionalNextRound && currentRound >= 0 && currentRound < _provisionalNextRoundNumber;

            int roundKey = currentRound >= 0 ? currentRound : EffectiveRoundNumber;
            bool hasPrev = _serverActionEndHistory.TryGetValue(monsterId, out var prev);

            if (monsterId == EffectiveActiveActorId)
            {
                FreezeForConfirmedMonsterInActiveRound(monsterId);
                _inferredActedSawServerTrue.Remove(monsterId);
                _serverActedMonsterIdsThisRound.Remove(monsterId);
                _provisionalInferredActedSawServerTrue.Remove(monsterId);

                int activeRoundKey = _activeActorStartedRound >= 0 ? _activeActorStartedRound : roundKey;
                bool isCarriedStaleTrue = serverActionEnd && hasPrev && prev.Value &&
                    (prev.IsCarriedStale || (activeRoundKey >= 0 && prev.Round >= 0 && prev.Round < activeRoundKey));

                _serverActionEndHistory[monsterId] = (serverActionEnd, isCarriedStaleTrue ? prev.Round : activeRoundKey, isCarriedStaleTrue);

                if (serverActionEnd)
                {
                    if (!isCarriedStaleTrue)
                    {
                        _activeActorSawServerActionEndTrue = true;
                    }
                }
                else
                {
                    _activeActorSawServerActionEndTrue = false;
                }
                return;
            }

            if (laggingRoundDuringProvisional)
            {
                // Still record raw history on the lagging round without mutating provisional next-round acted state.
                if (!hasPrev || prev.Round <= currentRound)
                {
                    _serverActionEndHistory[monsterId] = (serverActionEnd, currentRound, false);
                }
                return;
            }

            bool isCarriedStale = serverActionEnd && hasPrev && prev.Value &&
                (prev.IsCarriedStale || (roundKey >= 0 && prev.Round >= 0 && prev.Round < roundKey));
            _serverActionEndHistory[monsterId] = (serverActionEnd, isCarriedStale ? prev.Round : roundKey, isCarriedStale);

            if (serverActionEnd)
            {
                if (!isCarriedStale)
                {
                    if (_inferredActedSawServerTrue.ContainsKey(monsterId))
                    {
                        _inferredActedSawServerTrue[monsterId] = true;
                    }
                    _serverActedMonsterIdsThisRound.Add(monsterId);
                    FreezeMonsterPhase();
                }
            }
            else
            {
                _serverActedMonsterIdsThisRound.Remove(monsterId);
                if (_inferredActedSawServerTrue.TryGetValue(monsterId, out bool sawServerTrue) && sawServerTrue)
                {
                    // Server previously confirmed true in this round (or while active) and now explicitly reset back to false.
                    _inferredActedSawServerTrue.Remove(monsterId);
                }
            }
        }

        public void ReseedFromFullSnapshot(int snapshotRound, IReadOnlyList<(long MonsterId, bool ActionEnd)> entries)
        {
            ReseedFromSnapshotBoundary(snapshotRound, snapshotTurnSeq: int.MaxValue, entries);
        }

        public void ReseedFromSnapshotBoundary(int snapshotRound, int snapshotTurnSeq, IReadOnlyList<(long MonsterId, bool ActionEnd)> entries)
        {
            if (snapshotRound >= 0)
            {
                if (_lastObservedRound >= 0 && snapshotRound < _lastObservedRound)
                {
                    return;
                }
                if (_hasProvisionalNextRound && snapshotRound >= _provisionalNextRoundNumber)
                {
                    PromoteProvisionalRound(snapshotRound);
                    _lastObservedRound = snapshotRound;
                }
                else if (_lastObservedRound >= 0 && snapshotRound > _lastObservedRound)
                {
                    ClearActedSetsForNewRound();
                    _lastObservedRound = snapshotRound;
                }
                else if (_lastObservedRound < 0)
                {
                    _lastObservedRound = snapshotRound;
                }
            }

            if (entries == null || entries.Count == 0) return;
            int roundKey = snapshotRound >= 0 ? snapshotRound : EffectiveRoundNumber;
            // When a provisional next round (e.g. R7) is already active and this delayed snapshot belongs to
            // the earlier confirmed round (e.g. R6), apply snapshot entries strictly to the confirmed round's
            // sets without erasing or polluting provisional-round completions!
            bool applyOnlyToConfirmedRound = _hasProvisionalNextRound &&
                                             snapshotRound >= 0 &&
                                             snapshotRound < _provisionalNextRoundNumber;
            for (int i = 0; i < entries.Count; i++)
            {
                long mid = entries[i].MonsterId;
                bool actionEnd = entries[i].ActionEnd;
                if (mid == 0) continue;

                // Preserve any turn completion observed AFTER this snapshot boundary!
                if (!actionEnd &&
                    snapshotTurnSeq < int.MaxValue &&
                    ((_lastActedTurnSeqByMonster.TryGetValue(mid, out int actedTurn) && actedTurn > snapshotTurnSeq) ||
                     (_hasProvisionalNextRound && _provisionalLastActedTurnSeqByMonster.TryGetValue(mid, out int provActedTurn) && provActedTurn > snapshotTurnSeq)))
                {
                    continue;
                }

                if (applyOnlyToConfirmedRound)
                {
                    _serverActionEndHistory[mid] = (actionEnd, roundKey, false);
                    if (actionEnd)
                    {
                        _serverActedMonsterIdsThisRound.Add(mid);
                    }
                    else
                    {
                        _serverActedMonsterIdsThisRound.Remove(mid);
                        _inferredActedSawServerTrue.Remove(mid);
                    }
                    continue;
                }

                // A fresh full roster / reconnect snapshot is authoritative for its round even when
                // the numeric ActionEnd value equals a prior round's cached true!
                _serverActionEndHistory[mid] = (actionEnd, roundKey, false);
                if (mid == EffectiveActiveActorId)
                {
                    FreezeForConfirmedMonsterInActiveRound(mid);
                    _activeActorSawServerActionEndTrue = actionEnd;
                    ClearActedThisRound(mid);
                }
                else if (actionEnd)
                {
                    MarkActedThisRound(mid);
                    FreezeMonsterPhase();
                }
                else
                {
                    ClearActedThisRound(mid);
                }
            }
        }

        public TurnBoundaryResult ObserveExplicitRoundChange(int newRound)
        {
            if (!ReplayBoundaryRules.ShouldAcceptExplicitRoundAdvance(_lastObservedRound, newRound))
            {
                bool rejected = _lastObservedRound >= 0 && newRound >= 0 && newRound < _lastObservedRound;
                return new TurnBoundaryResult(false, false, false, sampleRejected: rejected);
            }

            bool roundChanged = _lastObservedRound >= 0 && newRound > _lastObservedRound;
            if (roundChanged) _outgoingActorsAwaitingPoll.Clear();
            bool wasUnobservedRound = _lastObservedRound < 0;
            _lastObservedRound = newRound;
            if (wasUnobservedRound && _activeActorId != 0 && _activeActorStartedRound < 0)
            {
                _activeActorStartedRound = newRound;
            }

            if (_hasProvisionalNextRound && newRound >= _provisionalNextRoundNumber)
            {
                PromoteProvisionalRound(newRound);
                if (_activeActorId != 0 && _activeActorStartedRound >= 0 && _activeActorStartedRound < newRound)
                {
                    _staleActorRoundPending = true;
                }
                return new TurnBoundaryResult(false, roundChanged, false);
            }

            if (roundChanged)
            {
                ClearActedSetsForNewRound();
                if (_activeActorId != 0 && _activeActorStartedRound >= 0 && _activeActorStartedRound < newRound)
                {
                    _staleActorRoundPending = true;
                }
                else if (_activeActorId == 0)
                {
                    _pendingNullRoundReset = true;
                }
            }
            return new TurnBoundaryResult(false, roundChanged, false);
        }

        public TurnBoundaryResult ObserveExplicitActionStart(
            long actorId,
            int roundHint,
            Func<long, bool> isAliveMonster,
            Func<long, bool> isHeroUnit,
            bool isEarlierRoundPriorityThanPrevious = false)
        {
            if (actorId <= 0)
            {
                return new TurnBoundaryResult(false, false, false);
            }

            bool roundChanged = false;
            bool promotedProvisional = false;
            if (roundHint >= 0)
            {
                bool wasProvisional = _hasProvisionalNextRound && roundHint >= _provisionalNextRoundNumber;
                var rRes = ObserveExplicitRoundChange(roundHint);
                if (rRes.SampleRejected) return rRes;
                roundChanged = rRes.RoundChanged;
                promotedProvisional = wasProvisional && !_hasProvisionalNextRound;
            }

            int effectiveRound = EffectiveRoundNumber;
            bool outgoingWasAliveMonster = _activeActorId != 0 && !_activeActorIncarnationRetired && isAliveMonster != null && isAliveMonster(_activeActorId);
            bool incomingIsHero = isHeroUnit != null && isHeroUnit(actorId);
            bool actorChanged = actorId != _activeActorId;
            bool incomingAlreadyActedInActiveRound = _hasProvisionalNextRound
                ? _provisionalInferredActedSawServerTrue.ContainsKey(actorId)
                : (_inferredActedSawServerTrue.ContainsKey(actorId) || _serverActedMonsterIdsThisRound.Contains(actorId));

            bool looksLikeEarlyNextRound =
                !roundChanged && actorChanged && _activeActorId != 0 &&
                !_hasProvisionalNextRound && !_staleActorRoundPending && !_pendingNullRoundReset &&
                (incomingAlreadyActedInActiveRound ||
                 (outgoingWasAliveMonster && incomingIsHero) ||
                 (outgoingWasAliveMonster && isEarlierRoundPriorityThanPrevious));

            if ((!roundChanged || promotedProvisional) && actorChanged && outgoingWasAliveMonster && !_activeActorIncarnationRetired)
            {
                bool startedInActiveRound = !_staleActorRoundPending &&
                                            !_pendingNullRoundReset &&
                                            (_activeActorStartedRound < 0 || effectiveRound < 0 || _activeActorStartedRound == effectiveRound);
                if (startedInActiveRound)
                {
                    int completedTurnSeq = _turnSequence + 1;
                    if (_hasProvisionalNextRound)
                    {
                        _provisionalInferredActedSawServerTrue[_activeActorId] = _activeActorSawServerActionEndTrue;
                        _provisionalLastActedTurnSeqByMonster[_activeActorId] = completedTurnSeq;
                    }
                    else
                    {
                        _inferredActedSawServerTrue[_activeActorId] = _activeActorSawServerActionEndTrue;
                        _lastActedTurnSeqByMonster[_activeActorId] = completedTurnSeq;
                    }
                }
            }

            if (looksLikeEarlyNextRound)
            {
                if (_lastObservedRound < 0)
                {
                    ClearActedSetsForNewRound();
                }
                else
                {
                    _hasProvisionalNextRound = true;
                    _provisionalNextRoundNumber = _lastObservedRound + 1;
                    _provisionalInferredActedSawServerTrue.Clear();
                    _provisionalLastActedTurnSeqByMonster.Clear();
                    _provisionalMonsterPhaseFrozen = false;
                    _provisionalNextTailAppendOrder = 0;
                    _provisionalTailAppendOrderByMonster.Clear();
                    _provisionalDeferredToNextRoundMonsters.Clear();
                    _provisionalExplicitBaseCohortMonsters.Clear();
                    _activeActorProvisionalNextRound = true;
                }
            }
            else if (_hasProvisionalNextRound)
            {
                _activeActorProvisionalNextRound = true;
            }
            else
            {
                _activeActorProvisionalNextRound = false;
            }

            if (_lastObservedRound < 0 && (_inferredActedSawServerTrue.Count > 0 || _serverActedMonsterIdsThisRound.Count > 0) && incomingIsHero)
            {
                ClearActedSetsForNewRound();
            }

            bool incomingIsMonster = !incomingIsHero && isAliveMonster != null && isAliveMonster(actorId);
            if (incomingIsMonster)
            {
                FreezeMonsterPhase();
                if (_hasProvisionalNextRound) _provisionalDeferredToNextRoundMonsters.Remove(actorId);
                else _deferredToNextRoundMonsters.Remove(actorId);
            }

            _awaitingPlayerSnapshotPoll = false;
            PendingRollActorId = 0;
            BeginActorTurn(actorId, outgoingWasAliveMonster, looksLikeEarlyNextRound);
            if (actorChanged && _activeActorId > 0) _outgoingActorsAwaitingPoll.Add(_activeActorId);
            _turnSequence++;
            _activeActorId = actorId;
            int nextActorRound = _hasProvisionalNextRound ? _provisionalNextRoundNumber : EffectiveRoundNumber;
            _activeActorStartedRound = nextActorRound;
            _pendingNullRoundReset = false;
            _staleActorRoundPending = false;
            _activeActorSawServerActionEndTrue = false;
            _activeActorIncarnationRetired = false;
            _actorAwaitingFirstDice = true;

            _inferredActedSawServerTrue.Remove(actorId);
            _serverActedMonsterIdsThisRound.Remove(actorId);
            _provisionalInferredActedSawServerTrue.Remove(actorId);

            return new TurnBoundaryResult(boundaryAdvanced: true, roundChanged: roundChanged, shouldResetMovementState: true);
        }

        public void SeedInitialServerActionEnd(long monsterId, bool serverActionEnd, int currentRound)
        {
            if (monsterId == 0) return;
            // Reject regressing round samples on initial seeding as well.
            if (currentRound >= 0 && _lastObservedRound >= 0 && currentRound < _lastObservedRound)
            {
                return;
            }

            bool laggingRoundDuringProvisional =
                _hasProvisionalNextRound && currentRound >= 0 && currentRound < _provisionalNextRoundNumber;

            int roundKey = currentRound >= 0 ? currentRound : EffectiveRoundNumber;
            if (monsterId == EffectiveActiveActorId)
            {
                FreezeForConfirmedMonsterInActiveRound(monsterId);
                int activeRoundKey = _activeActorStartedRound >= 0 ? _activeActorStartedRound : roundKey;
                _serverActionEndHistory[monsterId] = (serverActionEnd, activeRoundKey, false);
                _activeActorSawServerActionEndTrue = serverActionEnd;
                return;
            }

            if (laggingRoundDuringProvisional)
            {
                // Record raw baseline on the lagging round without miscrediting provisional next-round acted set!
                _serverActionEndHistory[monsterId] = (serverActionEnd, currentRound, false);
                return;
            }

            _serverActionEndHistory[monsterId] = (serverActionEnd, roundKey, false);
            if (serverActionEnd)
            {
                MarkActedThisRound(monsterId);
                FreezeMonsterPhase();
            }
        }

        public void RemoveDeadMonster(long monsterId)
        {
            if (monsterId == 0) return;
            if (monsterId == _activeActorId)
            {
                _activeActorIncarnationRetired = true;
                _activeActorSawServerActionEndTrue = false;
                _actorAwaitingFirstDice = false;
            }
            _inferredActedSawServerTrue.Remove(monsterId);
            _serverActedMonsterIdsThisRound.Remove(monsterId);
            _provisionalInferredActedSawServerTrue.Remove(monsterId);
            _serverActionEndHistory.Remove(monsterId);
            _completedPlayerTurns.Remove(monsterId);
            if (PendingRollActorId == monsterId) PendingRollActorId = 0;
            _lastActedTurnSeqByMonster.Remove(monsterId);
            _provisionalLastActedTurnSeqByMonster.Remove(monsterId);
            _tailAppendOrderByMonster.Remove(monsterId);
            _deferredToNextRoundMonsters.Remove(monsterId);
            _explicitBaseCohortMonsters.Remove(monsterId);
            _provisionalTailAppendOrderByMonster.Remove(monsterId);
            _provisionalDeferredToNextRoundMonsters.Remove(monsterId);
            _provisionalExplicitBaseCohortMonsters.Remove(monsterId);
        }

        private void ClearActedSetsForNewRound(bool preservePlayerTurns = false)
        {
            if (!preservePlayerTurns)
            {
                _completedPlayerTurns.Clear();
                PendingRollActorId = 0;
                _awaitingPlayerSnapshotPoll = false;
            }
            _inferredActedSawServerTrue.Clear();
            _serverActedMonsterIdsThisRound.Clear();
            _lastActedTurnSeqByMonster.Clear();
            _monsterPhaseFrozen = false;
            _nextTailAppendOrder = 0;
            _tailAppendOrderByMonster.Clear();
            _deferredToNextRoundMonsters.Clear();
            _explicitBaseCohortMonsters.Clear();
        }

        private void PromoteProvisionalRound(int acceptedRound)
        {
            ClearActedSetsForNewRound(preservePlayerTurns: _hasProvisionalNextRound && acceptedRound == _provisionalNextRoundNumber);
            if (acceptedRound == _provisionalNextRoundNumber)
            {
                foreach (var kv in _provisionalInferredActedSawServerTrue)
                {
                    _inferredActedSawServerTrue[kv.Key] = kv.Value;
                }
                foreach (var kv in _provisionalLastActedTurnSeqByMonster)
                {
                    _lastActedTurnSeqByMonster[kv.Key] = kv.Value;
                }
                _monsterPhaseFrozen = _provisionalMonsterPhaseFrozen;
                _nextTailAppendOrder = _provisionalNextTailAppendOrder;
                foreach (var kv in _provisionalTailAppendOrderByMonster)
                {
                    _tailAppendOrderByMonster[kv.Key] = kv.Value;
                }
                foreach (long id in _provisionalDeferredToNextRoundMonsters)
                {
                    _deferredToNextRoundMonsters.Add(id);
                }
                foreach (long id in _provisionalExplicitBaseCohortMonsters)
                {
                    _explicitBaseCohortMonsters.Add(id);
                }
                if (_activeActorProvisionalNextRound)
                {
                    _activeActorStartedRound = acceptedRound;
                    _staleActorRoundPending = false;
                }
            }
            _provisionalInferredActedSawServerTrue.Clear();
            _provisionalLastActedTurnSeqByMonster.Clear();
            _provisionalMonsterPhaseFrozen = false;
            _provisionalNextTailAppendOrder = 0;
            _provisionalTailAppendOrderByMonster.Clear();
            _provisionalDeferredToNextRoundMonsters.Clear();
            _provisionalExplicitBaseCohortMonsters.Clear();
            _hasProvisionalNextRound = false;
            _provisionalNextRoundNumber = -1;
            _activeActorProvisionalNextRound = false;
        }

        public TurnBoundaryResult Observe(
            bool hasCurrentActor,
            long curActorId,
            int curRound,
            int latestDiceEpoch,
            long latestDiceOwnerId,
            Func<long, bool> isAliveMonster,
            Func<long, bool> isHeroUnit,
            bool isEarlierRoundPriorityThanPrevious = false)
        {
            int ownedRolls = 0;
            if (hasCurrentActor &&
                latestDiceEpoch != _lastConsumedDiceEpoch &&
                latestDiceOwnerId > 0 &&
                latestDiceOwnerId == curActorId)
            {
                ownedRolls = 1;
            }
            var res = ObserveWithOwnedRolls(
                hasCurrentActor,
                curActorId,
                curRound,
                ownedRolls,
                isAliveMonster,
                isHeroUnit,
                isEarlierRoundPriorityThanPrevious);
            if (!res.SampleRejected && ownedRolls > 0)
            {
                _lastConsumedDiceEpoch = latestDiceEpoch;
            }
            return res;
        }

        public TurnBoundaryResult ObserveWithOwnedRolls(
            bool hasCurrentActor,
            long curActorId,
            int curRound,
            int ownedNewRollsForActor,
            Func<long, bool> isAliveMonster,
            Func<long, bool> isHeroUnit,
            bool isEarlierRoundPriorityThanPrevious = false)
        {
            // Reject regressing round numbers within the same match completely so a stale sample
            // like (8, A) after accepted (9, B) can never roll the actor backwards or consume rolls.
            if (curRound >= 0 && _lastObservedRound >= 0 && curRound < _lastObservedRound)
            {
                return new TurnBoundaryResult(
                    boundaryAdvanced: false,
                    roundChanged: false,
                    shouldResetMovementState: false,
                    sampleRejected: true);
            }

            int acceptedRound = curRound;
            bool roundChanged = acceptedRound >= 0 && _lastObservedRound >= 0 && acceptedRound > _lastObservedRound;

            // Transient unavailable GetCurrentPlayer() while an actor was active:
            // preserve active turn within same round; promote matching provisional round cleanly,
            // or flag _pendingNullRoundReset if a genuinely new round arrived without an actor.
            if (!hasCurrentActor && _activeActorId != 0)
            {
                if (roundChanged)
                {
                    if (_hasProvisionalNextRound && acceptedRound == _provisionalNextRoundNumber)
                    {
                        PromoteProvisionalRound(acceptedRound);
                        _lastObservedRound = acceptedRound;
                    }
                    else
                    {
                        PromoteProvisionalRound(-1);
                        _lastObservedRound = acceptedRound;
                        _pendingNullRoundReset = true;
                        _staleActorRoundPending = false;
                    }
                }
                else if (acceptedRound >= 0 && _lastObservedRound < 0)
                {
                    _lastObservedRound = acceptedRound;
                    if (_activeActorStartedRound < 0) _activeActorStartedRound = acceptedRound;
                }
                return new TurnBoundaryResult(boundaryAdvanced: false, roundChanged: roundChanged, shouldResetMovementState: false);
            }

            bool actorChanged = curActorId != _activeActorId;
            bool promotedProvisionalRound = false;

            if (roundChanged)
            {
                _lastObservedRound = acceptedRound;
                if (_hasProvisionalNextRound && acceptedRound == _provisionalNextRoundNumber)
                {
                    // Actor-before-round reconciliation: promote the provisional round and its
                    // completions BEFORE processing the incoming actor or coalescing its first roll.
                    PromoteProvisionalRound(acceptedRound);
                    promotedProvisionalRound = true;
                }
                else
                {
                    PromoteProvisionalRound(-1);
                }
            }
            else if (acceptedRound >= 0 && _lastObservedRound < 0)
            {
                _lastObservedRound = acceptedRound;
                if (_activeActorId != 0 && _activeActorStartedRound < 0)
                {
                    _activeActorStartedRound = acceptedRound;
                }
            }

            int effectiveRound = _hasProvisionalNextRound
                ? _provisionalNextRoundNumber
                : (acceptedRound >= 0 ? acceptedRound : _lastObservedRound);
            int remainingRolls = hasCurrentActor ? Math.Max(0, ownedNewRollsForActor) : 0;
            // A newer actor's roll can arrive before this poll without reopening
            // the earlier owner's completed turn or consuming the newer roll.
            bool endedAfterRoll = remainingRolls > 0 && HasEndedPendingRoll(curActorId);
            if (endedAfterRoll) _completedPlayerTurns[curActorId] = PlayerTurnEnd.Confirmed;
            if (remainingRolls > 0 && PendingRollActorId == curActorId) PendingRollActorId = 0;
            if (roundChanged || _staleActorRoundPending || _activeActorIncarnationRetired || remainingRolls > 0 || !actorChanged)
                _outgoingActorsAwaitingPoll.Clear();
            else if (_outgoingActorsAwaitingPoll.Contains(curActorId))
                return new TurnBoundaryResult(false, false, false);

            // If an active monster's identity arrived AFTER its initial 1026/poll, resolve monster-phase
            // freezing BEFORE any same-actor early returns (including coalesced first owned dice!),
            // while excluding stale previous-round actors that have not started an action in the new round.
            bool sameActorStartedBeforeCurrentRound =
                hasCurrentActor && !actorChanged && effectiveRound >= 0 &&
                _activeActorStartedRound >= 0 && _activeActorStartedRound < effectiveRound;
            bool isStaleSameActorRoundAdvance =
                (roundChanged || _staleActorRoundPending) && sameActorStartedBeforeCurrentRound && remainingRolls == 0;
            if (!isStaleSameActorRoundAdvance && !_staleActorRoundPending &&
                hasCurrentActor && !actorChanged && curActorId > 0 && curActorId == EffectiveActiveActorId &&
                (isHeroUnit == null || !isHeroUnit(curActorId)) &&
                isAliveMonster != null && isAliveMonster(curActorId))
            {
                FreezeForConfirmedMonsterInActiveRound(curActorId);
            }

            // The first valid actor poll after a reconnect binds the snapshot actor, even
            // when the old presentation still had a different actor before the snapshot.
            bool bindsSnapshot = _awaitingPlayerSnapshotPoll && hasCurrentActor && !isStaleSameActorRoundAdvance;
            if (bindsSnapshot) _awaitingPlayerSnapshotPoll = false;

            // Coalesce an actor's very first owned dice roll that arrives slightly AFTER actorChanged,
            // recovery, or provisional-round promotion. If 2+ owned rolls arrived between polls
            // (first roll + extra turn roll), consume the first here and advance on the remainder.
            if (remainingRolls > 0 && !actorChanged && _actorAwaitingFirstDice &&
                (!roundChanged || promotedProvisionalRound) &&
                !_staleActorRoundPending && !_pendingNullRoundReset)
            {
                _actorAwaitingFirstDice = false;
                remainingRolls--;
                if (remainingRolls == 0)
                {
                    return new TurnBoundaryResult(boundaryAdvanced: false, roundChanged: roundChanged, shouldResetMovementState: false);
                }
            }

            bool hasNewOwnedDice = remainingRolls > 0;

            // Round ticked while GetCurrentPlayer() STILL returns the previous round's actor (with no owned new roll
            // and NOT reconciled from provisional next-round start): keep _staleActorRoundPending latched across
            // repeated reads until actor changes or an owned roll arrives!
            if ((roundChanged || _staleActorRoundPending) && sameActorStartedBeforeCurrentRound && !hasNewOwnedDice)
            {
                _staleActorRoundPending = true;
                return new TurnBoundaryResult(boundaryAdvanced: false, roundChanged: roundChanged, shouldResetMovementState: false);
            }

            bool boundaryAdvanced = actorChanged || hasNewOwnedDice || (_pendingNullRoundReset && hasCurrentActor);
            if (!boundaryAdvanced)
            {
                return new TurnBoundaryResult(boundaryAdvanced: false, roundChanged: roundChanged, shouldResetMovementState: false);
            }

            bool outgoingWasAliveMonster = _activeActorId != 0 && !_activeActorIncarnationRetired && isAliveMonster != null && isAliveMonster(_activeActorId);
            bool incomingIsHero = hasCurrentActor && isHeroUnit != null && isHeroUnit(curActorId);
            bool incomingAlreadyActedInActiveRound = hasCurrentActor && (_hasProvisionalNextRound
                ? _provisionalInferredActedSawServerTrue.ContainsKey(curActorId)
                : (_inferredActedSawServerTrue.ContainsKey(curActorId) || _serverActedMonsterIdsThisRound.Contains(curActorId)));

            // Detect actor-before-round transition (e.g. (7,A) -> (7,B) before Room.Round ticks to 8):
            // re-entering an already-acted monster, stepping to an earlier-priority monster, or monster -> hero.
            // Never trigger when recovering from a stale previous-round actor or null-round reset (round already ticked!).
            bool looksLikeEarlyNextRound =
                !roundChanged && actorChanged && hasCurrentActor && _activeActorId != 0 &&
                !_hasProvisionalNextRound && !_staleActorRoundPending && !_pendingNullRoundReset &&
                (incomingAlreadyActedInActiveRound ||
                 (outgoingWasAliveMonster && incomingIsHero) ||
                 (outgoingWasAliveMonster && isEarlierRoundPriorityThanPrevious));

            if ((!roundChanged || promotedProvisionalRound) && actorChanged && outgoingWasAliveMonster && !_activeActorIncarnationRetired)
            {
                bool startedInActiveRound = !_staleActorRoundPending &&
                                            !_pendingNullRoundReset &&
                                            (_activeActorStartedRound < 0 || effectiveRound < 0 || _activeActorStartedRound == effectiveRound);
                if (startedInActiveRound)
                {
                    int completedTurnSeq = _turnSequence + Math.Max(1, remainingRolls);
                    if (_hasProvisionalNextRound)
                    {
                        _provisionalInferredActedSawServerTrue[_activeActorId] = _activeActorSawServerActionEndTrue;
                        _provisionalLastActedTurnSeqByMonster[_activeActorId] = completedTurnSeq;
                    }
                    else
                    {
                        _inferredActedSawServerTrue[_activeActorId] = _activeActorSawServerActionEndTrue;
                        _lastActedTurnSeqByMonster[_activeActorId] = completedTurnSeq;
                    }
                }
            }

            if (looksLikeEarlyNextRound)
            {
                if (_lastObservedRound < 0)
                {
                    ClearActedSetsForNewRound();
                }
                else
                {
                    _hasProvisionalNextRound = true;
                    _provisionalNextRoundNumber = _lastObservedRound + 1;
                    _provisionalInferredActedSawServerTrue.Clear();
                    _provisionalLastActedTurnSeqByMonster.Clear();
                    _provisionalMonsterPhaseFrozen = false;
                    _provisionalNextTailAppendOrder = 0;
                    _provisionalTailAppendOrderByMonster.Clear();
                    _provisionalDeferredToNextRoundMonsters.Clear();
                    _provisionalExplicitBaseCohortMonsters.Clear();
                    _activeActorProvisionalNextRound = true;
                }
            }
            else if (_hasProvisionalNextRound)
            {
                // Preserve provisional round membership across same-actor extra rolls and additional
                // early-round transitions until Room.Round catches up.
                _activeActorProvisionalNextRound = hasCurrentActor;
            }
            else
            {
                _activeActorProvisionalNextRound = false;
            }

            // Fallback round clear ONLY while session lacks any reliable Room.Round baseline.
            if (_lastObservedRound < 0 && (_inferredActedSawServerTrue.Count > 0 || _serverActedMonsterIdsThisRound.Count > 0) && incomingIsHero)
            {
                ClearActedSetsForNewRound();
            }

            bool incomingIsMonster = hasCurrentActor && curActorId > 0 && !incomingIsHero &&
                                     isAliveMonster != null && isAliveMonster(curActorId);
            if (incomingIsMonster)
            {
                FreezeMonsterPhase();
                if (_hasProvisionalNextRound) _provisionalDeferredToNextRoundMonsters.Remove(curActorId);
                else _deferredToNextRoundMonsters.Remove(curActorId);
            }

            if ((_activeActorId > 0 && !bindsSnapshot) || hasNewOwnedDice || looksLikeEarlyNextRound)
                BeginActorTurn(curActorId, outgoingWasAliveMonster, looksLikeEarlyNextRound);
            // A later 1040 is newer than the roll that just opened this turn.
            if (endedAfterRoll) ConfirmPlayerActionEnd(curActorId);
            _outgoingActorsAwaitingPoll.Clear();
            _turnSequence += Math.Max(1, remainingRolls);
            // An interactive seek can rebuild the room without a 1113. Only the initial
            // actor binding can inherit the rebuilt roster's end flag across a turn increment.
            if (bindsSnapshot && !hasNewOwnedDice && !looksLikeEarlyNextRound)
                _playerSnapshotBindingTurnSeq = _turnSequence;
            _activeActorId = hasCurrentActor ? curActorId : 0;
            int nextActorRound = _hasProvisionalNextRound ? _provisionalNextRoundNumber : effectiveRound;
            _activeActorStartedRound = hasCurrentActor ? nextActorRound : -1;
            _pendingNullRoundReset = false;
            _staleActorRoundPending = false;
            _activeActorSawServerActionEndTrue = false;
            _activeActorIncarnationRetired = false;

            // Every confirmed turn started WITHOUT consuming a roll awaits its first owned roll.
            _actorAwaitingFirstDice = hasCurrentActor && !hasNewOwnedDice;

            if (hasCurrentActor)
            {
                _inferredActedSawServerTrue.Remove(curActorId);
                _serverActedMonsterIdsThisRound.Remove(curActorId);
                _provisionalInferredActedSawServerTrue.Remove(curActorId);
            }

            return new TurnBoundaryResult(boundaryAdvanced: true, roundChanged: roundChanged, shouldResetMovementState: true);
        }
    }
}
