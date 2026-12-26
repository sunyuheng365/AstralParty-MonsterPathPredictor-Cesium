using System;
using System.Collections.Generic;
using System.Text;

namespace MonsterPathPredictor.Core
{
    /// <summary>
    /// Explicit shared monster classification matching <c>party.model.Hero.Types.MonsterType</c>
    /// (and <c>ReplayEvaluator.Score</c>): <c>None (0)</c> returns <c>null</c> (unknown) instead of
    /// assuming aggressive.
    /// </summary>
    public static class MonsterClassifier
    {
        public const int TypeNone = 0;
        public const int TypeThief = 1;
        public const int TypeBoss = 2;
        public const int TypePveBoss = 10;
        public const int TypePveMonster = 11;
        public const int TypePveEliteMonster = 12;
        public const int TypePveAllyMonster = 30;

        public static bool? TryClassifyAggressive(int monsterType)
        {
            switch (monsterType)
            {
                case TypeBoss:
                case TypePveBoss:
                case TypePveMonster:
                case TypePveEliteMonster:
                    return true;
                case TypeThief:
                case TypePveAllyMonster:
                    return false;
                default:
                    return null;
            }
        }

        public static bool? TryClassifyThief(int monsterType)
        {
            switch (monsterType)
            {
                case TypeThief:
                    return true;
                case TypeBoss:
                case TypePveBoss:
                case TypePveMonster:
                case TypePveEliteMonster:
                case TypePveAllyMonster:
                    return false;
                default:
                    return null;
            }
        }

        /// <summary>
        /// Identifies monsters with a known instant-resurrection passive on zero HP (Library 82016
        /// Phase-1 Warden 1067 passive 7809: maxHp &lt; 100 and not yet revealed into Phase 2).
        /// </summary>
        public static bool IsInstantReviveCandidate(int heroId, int maxHp, bool wardenRevealed)
        {
            return heroId == 1067 && !wardenRevealed && maxHp > 0 && maxHp < 100;
        }

        /// <summary>
        /// Single shared deadline-aware zero-HP suspension decision used by BOTH snapshot processing
        /// and <c>CheckMonsterLifecycle</c> so an expired or retired Warden never remains locked!
        /// </summary>
        public static bool IsWithinWardenReviveWindow(
            bool hasActiveMemory,
            bool alreadyRetiredCurrentIncarnation,
            bool isMarkedDisappeared,
            double suspendedSinceSec,
            int heroId,
            int maxHp,
            bool wardenRevealed,
            double nowSec,
            double graceSec = 2.0)
        {
            if (isMarkedDisappeared || alreadyRetiredCurrentIncarnation) return false;
            if (!IsInstantReviveCandidate(heroId, maxHp, wardenRevealed)) return false;
            if (hasActiveMemory && suspendedSinceSec >= 0.0)
            {
                return (nowSec - suspendedSinceSec) < graceSec;
            }
            // Only enter suspension when the monster has active memory (never reconstructing a lock after retirement!).
            return hasActiveMemory;
        }

        public static bool ShouldProtectSuspendedFromAbsence(
            bool isSuspended,
            double suspendedSinceSec,
            double nowSec,
            double graceSec = 2.0)
        {
            return isSuspended && suspendedSinceSec >= 0.0 && (nowSec - suspendedSinceSec) < graceSec;
        }
    }

    /// <summary>
    /// Formats encounter / steal badge labels including all positive-support arrival step indices
    /// (e.g. <c>⚔遇P1(第3格)</c> or <c>⚔遇P1(第3/5格)</c>).
    /// </summary>
    public static class CombatBadgeFormatter
    {
        public static string FormatEncounterLabel(PredictedCombat combat)
        {
            if (combat == null) return string.Empty;
            string prefix = combat.IsSteal ? "偷" : "⚔遇";
            string target = combat.TargetLabel ?? string.Empty;

            if (combat.StepProbabilities != null && combat.StepProbabilities.Count > 1)
            {
                var steps = new List<int>(combat.StepProbabilities.Count);
                foreach (var kv in combat.StepProbabilities)
                {
                    if (kv.Key > 0 && kv.Value > 0.0) steps.Add(kv.Key);
                }
                if (steps.Count > 1)
                {
                    steps.Sort();
                    var sb = new StringBuilder(prefix.Length + target.Length + steps.Count * 3 + 6);
                    sb.Append(prefix).Append(target).Append("(第");
                    for (int i = 0; i < steps.Count; i++)
                    {
                        if (i > 0) sb.Append('/');
                        sb.Append(steps[i]);
                    }
                    sb.Append("格)");
                    return sb.ToString();
                }
            }

            return prefix + target + "(第" + combat.StepIndex + "格)";
        }
    }

    public enum MonsterLifecycleVerdict
    {
        Alive = 0,
        QuarantinedHidden = 1,
        SuspendedReviving = 2,
        ConfirmedDead = 3,
        Indeterminate = 4,
        IdentityConflict = 5,
        PendingReplacement = 6
    }

    public enum AnimatorVisibilityState
    {
        Unknown = 0,
        Visible = 1,
        Hidden = 2
    }

    public enum UnitPresenceStatus
    {
        Present = 0,
        HiddenQuarantined = 1,
        ConfirmedAbsent = 2
    }

    public enum PresenceEventKind
    {
        Disappear = 1,
        Spawn = 2,
        FullSnapshotReset = 3
    }

    public readonly struct SequencedPresenceEvent
    {
        public long Sequence { get; }
        public PresenceEventKind Kind { get; }
        public long UnitId { get; }
        public long MatchRoomId { get; }
        public long MatchStartTime { get; }
        public int MatchGeneration { get; }
        /// <summary>
        /// Preserved across burst compaction when an earlier <see cref="PresenceEventKind.Disappear"/>
        /// occurred for <see cref="UnitId"/> before a subsequent <see cref="PresenceEventKind.Spawn"/>
        /// or <see cref="PresenceEventKind.FullSnapshotReset"/>, ensuring prior incarnation closure still executes!
        /// </summary>
        public bool ClosesPriorIncarnation { get; }
        /// <summary>
        /// Exact sequence number of the latest <see cref="PresenceEventKind.Disappear"/> that closed
        /// a prior incarnation for <see cref="UnitId"/>, so older unit mutations (buffs/HP/Place with
        /// <c>EventSeq &lt;= ClosureSeq</c>) are discarded while newer post-Spawn mutations survive.
        /// </summary>
        public long ClosureSeq { get; }
        /// <summary>
        /// Content fingerprint for <see cref="PresenceEventKind.Spawn"/> payloads so burst compaction
        /// distinguishes duplicate redelivery (preserving the original opening sequence) from a distinct
        /// replacement spawn (preserving the closure boundary between spawns).
        /// </summary>
        public long SpawnPayloadHash { get; }

        public SequencedPresenceEvent(
            long sequence,
            PresenceEventKind kind,
            long unitId,
            long matchRoomId = 0,
            long matchStartTime = 0,
            int matchGeneration = 0,
            bool closesPriorIncarnation = false,
            long closureSeq = 0,
            long spawnPayloadHash = 0)
        {
            Sequence = sequence;
            Kind = kind;
            UnitId = unitId;
            MatchRoomId = matchRoomId;
            MatchStartTime = matchStartTime;
            MatchGeneration = matchGeneration;
            ClosesPriorIncarnation = closesPriorIncarnation;
            ClosureSeq = closureSeq > 0 ? closureSeq : (kind == PresenceEventKind.Disappear || closesPriorIncarnation ? sequence : 0);
            SpawnPayloadHash = spawnPayloadHash;
        }
    }

    /// <summary>
    /// Tracks board disappearance (<c>HeroAttrEffect.Disappear</c> -> <c>BattlePlayerData.Absorb()</c>)
    /// separately from HP because <c>Absorb()</c> leaves the unit in <c>PlayerDatas</c> with positive HP,
    /// and reconciles Disappear / Spawn / FullSnapshotReset events in strict receipt sequence order.
    /// </summary>
    public sealed class UnitPresenceLedger
    {
        private readonly HashSet<long> _disappearedUnitIds = new HashSet<long>();

        public void Reset() => _disappearedUnitIds.Clear();

        public void MarkDisappeared(long unitId)
        {
            if (unitId > 0) _disappearedUnitIds.Add(unitId);
        }

        public void MarkPresent(long unitId)
        {
            if (unitId > 0) _disappearedUnitIds.Remove(unitId);
        }

        public bool IsMarkedDisappeared(long unitId)
        {
            return unitId > 0 && _disappearedUnitIds.Contains(unitId);
        }

        public int DisappearedCount => _disappearedUnitIds.Count;

        public void CopyDisappearedUnitIdsInto(List<long> target)
        {
            if (target == null || _disappearedUnitIds.Count == 0) return;
            foreach (long id in _disappearedUnitIds)
            {
                if (!target.Contains(id)) target.Add(id);
            }
        }

        public bool IsEffectivelyAbsent(long unitId, bool animatorConfirmedHidden)
        {
            return (unitId > 0 && _disappearedUnitIds.Contains(unitId)) || animatorConfirmedHidden;
        }

        /// <summary>
        /// Applies cross-queue presence mutations in strict receipt sequence order so a Spawn followed by
        /// a Disappear (or a Disappear immediately after a FullSnapshotReset) is never reordered.
        /// Returns true if any FullSnapshotReset was applied.
        /// </summary>
        public bool ApplySequencedEvents(IReadOnlyList<SequencedPresenceEvent> events)
        {
            if (events == null || events.Count == 0) return false;
            var ordered = new List<SequencedPresenceEvent>(events.Count);
            for (int i = 0; i < events.Count; i++) ordered.Add(events[i]);
            ordered.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));

            bool sawReset = false;
            for (int i = 0; i < ordered.Count; i++)
            {
                var ev = ordered[i];
                switch (ev.Kind)
                {
                    case PresenceEventKind.FullSnapshotReset:
                        Reset();
                        sawReset = true;
                        break;
                    case PresenceEventKind.Spawn:
                        MarkPresent(ev.UnitId);
                        break;
                    case PresenceEventKind.Disappear:
                        MarkDisappeared(ev.UnitId);
                        break;
                }
            }
            return sawReset;
        }

        /// <summary>
        /// Losslessly compacts a bounded presence event list partitioned strictly by match identity
        /// <c>(MatchRoomId, MatchStartTime, MatchGeneration)</c> so an outgoing-room reset/spawn never
        /// overwrites an incoming-room event, AND preserves <c>ClosesPriorIncarnation</c> whenever a
        /// <see cref="PresenceEventKind.Disappear"/> preceded a later <see cref="PresenceEventKind.Spawn"/>
        /// or <see cref="PresenceEventKind.FullSnapshotReset"/>.
        /// </summary>
        public static List<SequencedPresenceEvent> CompactSequencedEvents(IReadOnlyList<SequencedPresenceEvent> events)
        {
            return CompactSequencedEvents(events, null);
        }

        /// <summary>
        /// Match-partitioned lossless presence compaction preserving exact ordering across
        /// <paramref name="barrierSequences"/> (e.g. queued protocol turn events) so compaction never
        /// folds a <c>Disappear</c> past an intervening <c>ActionStart</c>/<c>RoundStart</c>!
        /// Runtime callers with live reference evidence can retain a same-payload spawn after closure
        /// for identity reconciliation. Without that evidence the previous absence remains authoritative.
        /// </summary>
        public static List<SequencedPresenceEvent> CompactSequencedEvents(
            IReadOnlyList<SequencedPresenceEvent> events,
            IReadOnlyList<long> barrierSequences,
            bool retainAmbiguousRespawns = false)
        {
            if (events == null || events.Count == 0) return new List<SequencedPresenceEvent>();

            long[] sortedBarriers = null;
            if (barrierSequences != null && barrierSequences.Count > 0)
            {
                sortedBarriers = new long[barrierSequences.Count];
                for (int i = 0; i < barrierSequences.Count; i++) sortedBarriers[i] = barrierSequences[i];
                Array.Sort(sortedBarriers);
            }

            var partitions = new Dictionary<(long Room, long Start, int Gen), List<SequencedPresenceEvent>>();
            for (int i = 0; i < events.Count; i++)
            {
                var ev = events[i];
                var key = (ev.MatchRoomId, ev.MatchStartTime, (ev.MatchRoomId != 0 || ev.MatchStartTime != 0) ? 0 : ev.MatchGeneration);
                if (!partitions.TryGetValue(key, out var list))
                {
                    list = new List<SequencedPresenceEvent>();
                    partitions[key] = list;
                }
                list.Add(ev);
            }

            var result = new List<SequencedPresenceEvent>(events.Count);

            void CompactSegment(List<SequencedPresenceEvent> seg, int segStart, int segEnd)
            {
                if (segEnd < segStart) return;
                var latestByUnit = new Dictionary<long, SequencedPresenceEvent>();
                var closedSeq = new Dictionary<long, long>();
                Dictionary<long, HashSet<long>> retiredSpawnHashes = null;
                for (int i = segStart; i <= segEnd; i++)
                {
                    var ev = seg[i];
                    if (ev.UnitId <= 0) continue;
                    if (ev.Kind == PresenceEventKind.Disappear || ev.ClosesPriorIncarnation)
                    {
                        long cSeq = ev.ClosureSeq > 0 ? ev.ClosureSeq : ev.Sequence;
                        if (!closedSeq.TryGetValue(ev.UnitId, out long prev) || cSeq > prev)
                        {
                            closedSeq[ev.UnitId] = cSeq;
                        }
                    }

                    if (ev.Kind == PresenceEventKind.Disappear)
                    {
                        if (latestByUnit.TryGetValue(ev.UnitId, out var prevDispEv) &&
                            prevDispEv.Kind == PresenceEventKind.Spawn &&
                            prevDispEv.SpawnPayloadHash != 0)
                        {
                            if (retiredSpawnHashes == null) retiredSpawnHashes = new Dictionary<long, HashSet<long>>();
                            if (!retiredSpawnHashes.TryGetValue(ev.UnitId, out var set))
                            {
                                set = new HashSet<long>();
                                retiredSpawnHashes[ev.UnitId] = set;
                            }
                            set.Add(prevDispEv.SpawnPayloadHash);
                        }
                    }
                    else if (ev.Kind == PresenceEventKind.Spawn)
                    {
                        if (ev.SpawnPayloadHash != 0 &&
                            retiredSpawnHashes != null &&
                            retiredSpawnHashes.TryGetValue(ev.UnitId, out var rSet) &&
                            rSet.Contains(ev.SpawnPayloadHash) &&
                            !(retainAmbiguousRespawns && latestByUnit.TryGetValue(ev.UnitId, out var last) &&
                              last.Kind == PresenceEventKind.Disappear))
                        {
                            // Replay of an incarnation already closed/superseded earlier in this segment.
                            continue;
                        }
                        if (latestByUnit.TryGetValue(ev.UnitId, out var prevEv) &&
                            prevEv.Kind == PresenceEventKind.Spawn)
                        {
                            bool isDuplicateDelivery = !ev.ClosesPriorIncarnation &&
                                                       ev.SpawnPayloadHash != 0 &&
                                                       prevEv.SpawnPayloadHash == ev.SpawnPayloadHash;
                            if (isDuplicateDelivery)
                            {
                                // Preserve the ORIGINAL opening sequence so valid buffs between the first delivery
                                // and the duplicate redelivery are NEVER shifted behind a later opening sequence!
                                continue;
                            }
                            if (prevEv.SpawnPayloadHash != 0)
                            {
                                if (retiredSpawnHashes == null) retiredSpawnHashes = new Dictionary<long, HashSet<long>>();
                                if (!retiredSpawnHashes.TryGetValue(ev.UnitId, out var set))
                                {
                                    set = new HashSet<long>();
                                    retiredSpawnHashes[ev.UnitId] = set;
                                }
                                set.Add(prevEv.SpawnPayloadHash);
                            }
                            // Distinct replacement Spawn B after Spawn A without an intervening Disappear:
                            // attach a prior-incarnation closure watermark at B.Sequence - 1 so A's buffs are rejected!
                            long synthClose = Math.Max(prevEv.Sequence, ev.Sequence - 1);
                            if (!closedSeq.TryGetValue(ev.UnitId, out long prevClose) || synthClose > prevClose)
                            {
                                closedSeq[ev.UnitId] = synthClose;
                            }
                        }
                    }

                    bool closes = closedSeq.TryGetValue(ev.UnitId, out long finalCloseSeq);
                    latestByUnit[ev.UnitId] = new SequencedPresenceEvent(
                        ev.Sequence,
                        ev.Kind,
                        ev.UnitId,
                        ev.MatchRoomId,
                        ev.MatchStartTime,
                        ev.MatchGeneration,
                        closesPriorIncarnation: closes,
                        closureSeq: closes ? finalCloseSeq : 0,
                        spawnPayloadHash: ev.SpawnPayloadHash);
                }
                foreach (var kv in latestByUnit)
                {
                    result.Add(kv.Value);
                }
            }

            void CompactSpanRespectingBarriers(List<SequencedPresenceEvent> part, int startIdx, int endIdx)
            {
                if (endIdx < startIdx) return;
                if (sortedBarriers == null || sortedBarriers.Length == 0)
                {
                    CompactSegment(part, startIdx, endIdx);
                    return;
                }
                int segStart = startIdx;
                int bIdx = 0;
                while (segStart <= endIdx)
                {
                    long firstSeq = part[segStart].Sequence;
                    while (bIdx < sortedBarriers.Length && sortedBarriers[bIdx] < firstSeq) bIdx++;
                    long nextBarrier = bIdx < sortedBarriers.Length ? sortedBarriers[bIdx] : long.MaxValue;
                    int segEnd = segStart;
                    while (segEnd + 1 <= endIdx && part[segEnd + 1].Sequence <= nextBarrier) segEnd++;
                    CompactSegment(part, segStart, segEnd);
                    segStart = segEnd + 1;
                }
            }

            foreach (var part in partitions.Values)
            {
                // Preserve strict receipt order within each match partition.
                part.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));

                int lastResetIdx = -1;
                for (int i = 0; i < part.Count; i++)
                {
                    if (part[i].Kind == PresenceEventKind.FullSnapshotReset)
                    {
                        lastResetIdx = i;
                    }
                }

                if (lastResetIdx >= 0)
                {
                    var resetEv = part[lastResetIdx];
                    bool hasBarrierBeforeReset = false;
                    if (sortedBarriers != null && lastResetIdx > 0)
                    {
                        long minPreSeq = part[0].Sequence;
                        for (int bi = 0; bi < sortedBarriers.Length; bi++)
                        {
                            if (sortedBarriers[bi] > minPreSeq && sortedBarriers[bi] < resetEv.Sequence)
                            {
                                hasBarrierBeforeReset = true;
                                break;
                            }
                        }
                    }

                    if (hasBarrierBeforeReset)
                    {
                        int spanStart = 0;
                        for (int i = 0; i < lastResetIdx; i++)
                        {
                            if (part[i].Kind == PresenceEventKind.FullSnapshotReset)
                            {
                                CompactSpanRespectingBarriers(part, spanStart, i - 1);
                                result.Add(part[i]);
                                spanStart = i + 1;
                            }
                        }
                        CompactSpanRespectingBarriers(part, spanStart, lastResetIdx - 1);
                    }
                    else
                    {
                        var closedSeqBeforeReset = new Dictionary<long, long>();
                        var reopenedSpawnBeforeReset = new Dictionary<long, SequencedPresenceEvent>();
                        for (int i = 0; i < lastResetIdx; i++)
                        {
                            var ev = part[i];
                            if (ev.UnitId <= 0) continue;
                            if (ev.Kind == PresenceEventKind.Disappear || ev.ClosesPriorIncarnation)
                            {
                                long cSeq = ev.ClosureSeq > 0 ? ev.ClosureSeq : ev.Sequence;
                                if (!closedSeqBeforeReset.TryGetValue(ev.UnitId, out long prev) || cSeq > prev)
                                {
                                    closedSeqBeforeReset[ev.UnitId] = cSeq;
                                }
                                if (ev.Kind == PresenceEventKind.Disappear)
                                {
                                    reopenedSpawnBeforeReset.Remove(ev.UnitId);
                                }
                            }
                            if (ev.Kind == PresenceEventKind.Spawn)
                            {
                                reopenedSpawnBeforeReset[ev.UnitId] = ev;
                            }
                        }
                        foreach (var kv in closedSeqBeforeReset)
                        {
                            long cSeq = Math.Min(kv.Value, Math.Max(0, resetEv.Sequence - 1));
                            result.Add(new SequencedPresenceEvent(
                                cSeq,
                                PresenceEventKind.Disappear,
                                kv.Key,
                                resetEv.MatchRoomId,
                                resetEv.MatchStartTime,
                                resetEv.MatchGeneration,
                                closesPriorIncarnation: true,
                                closureSeq: kv.Value));
                        }
                        foreach (var kv in reopenedSpawnBeforeReset)
                        {
                            var spEv = kv.Value;
                            bool hadClose = closedSeqBeforeReset.TryGetValue(kv.Key, out long cSeq);
                            if (!hadClose || spEv.Sequence > cSeq)
                            {
                                long emitSeq = Math.Min(spEv.Sequence, Math.Max(0, resetEv.Sequence - 1));
                                result.Add(new SequencedPresenceEvent(
                                    emitSeq,
                                    PresenceEventKind.Spawn,
                                    spEv.UnitId,
                                    spEv.MatchRoomId,
                                    spEv.MatchStartTime,
                                    spEv.MatchGeneration,
                                    closesPriorIncarnation: false,
                                    closureSeq: 0,
                                    spawnPayloadHash: spEv.SpawnPayloadHash));
                            }
                        }
                    }
                    result.Add(resetEv);
                }

                CompactSpanRespectingBarriers(part, Math.Max(0, lastResetIdx + 1), part.Count - 1);
            }

            result.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));
            return result;
        }

        /// <summary>
        /// Shared sticky presence decision for both heroes and monsters across snapshots and live UI validation:
        /// explicit Disappear is always ConfirmedAbsent; an initially hidden unit with no confirmed visible
        /// observation (and not a fresh-spawn visibility-exempt unit) is HiddenQuarantined; once quarantined,
        /// an unreadable/Unknown animator retains HiddenQuarantined until positively observed Visible!
        /// </summary>
        public UnitPresenceStatus EvaluatePresence(
            long unitId,
            AnimatorVisibilityState visibility,
            bool hasBeenObservedVisible,
            bool wasQuarantined,
            bool isFreshSpawn = false)
        {
            if (IsMarkedDisappeared(unitId)) return UnitPresenceStatus.ConfirmedAbsent;
            if (visibility == AnimatorVisibilityState.Hidden && !hasBeenObservedVisible && !isFreshSpawn)
                return UnitPresenceStatus.HiddenQuarantined;
            // Once quarantined, NEVER release back to Present until hasBeenObservedVisible is verified on the current board!
            if (wasQuarantined && !hasBeenObservedVisible)
                return UnitPresenceStatus.HiddenQuarantined;
            return UnitPresenceStatus.Present;
        }

        public UnitPresenceStatus EvaluatePresence(
            long unitId,
            bool animatorConfirmedHidden,
            bool hasBeenObservedVisible,
            bool isFreshSpawn = false)
        {
            return EvaluatePresence(
                unitId,
                animatorConfirmedHidden ? AnimatorVisibilityState.Hidden : AnimatorVisibilityState.Visible,
                hasBeenObservedVisible,
                wasQuarantined: false,
                isFreshSpawn: isFreshSpawn);
        }

        /// <summary>
        /// True ONLY when the unit is authoritatively gone (<see cref="UnitPresenceStatus.ConfirmedAbsent"/>)
        /// and its memory should be retired (never retiring a <see cref="UnitPresenceStatus.HiddenQuarantined"/> unit!).
        /// </summary>
        public bool ShouldRetireAsAbsent(long unitId, bool animatorConfirmedHidden, bool hasBeenObservedVisible, bool isFreshSpawn = false)
        {
            return EvaluatePresence(unitId, animatorConfirmedHidden, hasBeenObservedVisible, isFreshSpawn) == UnitPresenceStatus.ConfirmedAbsent;
        }

        /// <summary>
        /// True when the unit should be excluded from the current visible projection (either ConfirmedAbsent or HiddenQuarantined).
        /// </summary>
        public bool IsExcludedFromCurrentProjection(long unitId, AnimatorVisibilityState visibility, bool hasBeenObservedVisible, bool wasQuarantined, bool isFreshSpawn = false)
        {
            return EvaluatePresence(unitId, visibility, hasBeenObservedVisible, wasQuarantined, isFreshSpawn) != UnitPresenceStatus.Present;
        }
    }

    // A fight can affect the rest of the turn, but its stop belongs to just one visit.
    internal struct EncounterLocation
    {
        private bool _recorded;
        private long _eventSeq;
        private int _turn;
        private int _layout;
        private int _move;
        private int _land;

        public void Record(int turn, long eventSeq, int layout, int move, int land, bool departed)
        {
            // Pending combat and theft receipts are reduced in separate passes.
            if (_recorded && _turn == turn && (_eventSeq > eventSeq ||
                (_eventSeq == eventSeq && (_move < 0 || eventSeq == 0)))) return;
            _recorded = true;
            _eventSeq = eventSeq;
            _turn = turn;
            _layout = layout;
            _move = departed ? -1 : move;
            _land = land;
        }

        public bool? OnCurrentLand(int turn, int layout, int move, int land)
        {
            if (!_recorded || _turn != turn) return null;
            if (_layout != layout || _move != move) return false;
            return _land >= 0 && land >= 0 ? (bool?)(_land == land) : null;
        }

        public static bool HasMovedPast(int land, int createdLand, int createdMove, int move,
            bool movedSinceLastSnapshot, long placeAtEvent, long appliedPlace)
        {
            if (placeAtEvent >= 0 && appliedPlace > placeAtEvent) return true;
            if (land < 0) return movedSinceLastSnapshot || (createdMove >= 0 && move > createdMove);
            // A receipt ahead of the visual may still be waiting for arrival on its tile.
            return createdMove >= 0 && move > createdMove && (createdLand == land || move - createdMove > 1);
        }
    }

    /// <summary>
    /// Seeds frozen <c>Hero.IsLaunchFight</c> strictly for the active action of a fresh reconnect/full snapshot
    /// so it expires at the next action boundary and never suppresses encounters on later turns.
    /// </summary>
    public struct LaunchFightTurnGuard
    {
        public int SeededSnapshotGeneration;
        public int SeededTurnSequence;
        public bool SeededValue;

        public void SeedFromFreshSnapshot(int snapshotGeneration, int currentTurnSequence, bool heroIsLaunchFight, bool isActiveActorNow)
        {
            SeededSnapshotGeneration = snapshotGeneration;
            if (isActiveActorNow && heroIsLaunchFight)
            {
                SeededTurnSequence = currentTurnSequence;
                SeededValue = true;
            }
            else
            {
                SeededTurnSequence = -1;
                SeededValue = false;
            }
        }

        public bool IsSeededLaunchFightActive(int currentTurnSequence)
        {
            return SeededValue && SeededTurnSequence >= 0 && SeededTurnSequence == currentTurnSequence;
        }
    }

    /// <summary>
    /// Raw per-unit observation snapshots used by <see cref="UnitSyncDirtyTracker"/> so visibility
    /// transitions (visible -> hidden -> hidden -> visible), same-count arrow swaps, tween next-tile
    /// transitions, and logical hero teleports with lagging visuals fire exactly one immediate sync
    /// per state change without defeating the 120 ms idle throttle.
    /// </summary>
    public readonly struct HeroSyncObservation : IEquatable<HeroSyncObservation>
    {
        public object CharacterRef { get; }
        public object HeroRef { get; }
        public object StandLandRef { get; }
        public int StandLandId { get; }
        public int ProtoNodeId { get; }
        public long PendingLogicalEventSeq { get; }
        public int PendingLogicalLandId { get; }
        public long AcknowledgedLogicalEventSeq { get; }
        public bool Alive { get; }
        public bool LivenessReadable { get; }
        public int LiveHp { get; }
        public int LiveMaxHp { get; }
        public bool LethalBlocked { get; }
        public AnimatorVisibilityState Visibility { get; }
        public bool MarkedDisappeared { get; }

        public HeroSyncObservation(
            object standLandRef,
            int standLandId,
            long pendingLogicalEventSeq,
            int pendingLogicalLandId,
            AnimatorVisibilityState visibility,
            bool markedDisappeared,
            object characterRef = null,
            int protoNodeId = -1,
            long acknowledgedLogicalEventSeq = 0,
            bool alive = true,
            object heroRef = null,
            bool livenessReadable = true, int liveHp = -1, int liveMaxHp = -1, bool lethalBlocked = false)
        {
            CharacterRef = characterRef;
            HeroRef = heroRef;
            StandLandRef = standLandRef;
            StandLandId = standLandId;
            ProtoNodeId = protoNodeId;
            PendingLogicalEventSeq = pendingLogicalEventSeq;
            PendingLogicalLandId = pendingLogicalLandId;
            AcknowledgedLogicalEventSeq = acknowledgedLogicalEventSeq;
            Alive = alive;
            LivenessReadable = livenessReadable;
            LiveHp = liveHp;
            LiveMaxHp = liveMaxHp;
            LethalBlocked = lethalBlocked;
            Visibility = visibility;
            MarkedDisappeared = markedDisappeared;
        }

        public bool Equals(HeroSyncObservation other)
        {
            return ReferenceEquals(CharacterRef, other.CharacterRef) &&
                   ReferenceEquals(HeroRef, other.HeroRef) &&
                   ReferenceEquals(StandLandRef, other.StandLandRef) &&
                   StandLandId == other.StandLandId &&
                   ProtoNodeId == other.ProtoNodeId &&
                   PendingLogicalEventSeq == other.PendingLogicalEventSeq &&
                   PendingLogicalLandId == other.PendingLogicalLandId &&
                   AcknowledgedLogicalEventSeq == other.AcknowledgedLogicalEventSeq &&
                   Alive == other.Alive &&
                   LivenessReadable == other.LivenessReadable &&
                   LiveHp == other.LiveHp && LiveMaxHp == other.LiveMaxHp &&
                   LethalBlocked == other.LethalBlocked &&
                   Visibility == other.Visibility &&
                   MarkedDisappeared == other.MarkedDisappeared;
        }

        public override bool Equals(object obj) => obj is HeroSyncObservation o && Equals(o);
        public override int GetHashCode() => (StandLandId * 397) ^ PendingLogicalLandId ^ ProtoNodeId ^ ((int)Visibility << 4);
    }

    public readonly struct MonsterSyncObservation : IEquatable<MonsterSyncObservation>
    {
        public object CharacterRef { get; }
        public object HeroRef { get; }
        public object StandLandRef { get; }
        public int RawLandId { get; }
        public int RawFromLandId { get; }
        public int RawNextStandLandId { get; }
        public int ArrowCount { get; }
        public int ArrowDirectionHash { get; }
        public int ResolvedArrowsHash { get; }
        public VisualArrowReadStatus ArrowReadStatus { get; }
        public int FirstEffectInstanceId { get; }
        public AnimatorVisibilityState Visibility { get; }
        public bool Alive { get; }
        public bool LivenessReadable { get; }
        public int LiveHp { get; }
        public int LiveMaxHp { get; }
        public bool LethalBlocked { get; }
        public bool MarkedDisappeared { get; }
        public bool IsFreshSpawn { get; }

        public MonsterSyncObservation(
            object characterRef,
            object standLandRef,
            int rawLandId,
            int rawFromLandId,
            int rawNextStandLandId,
            int arrowCount,
            int arrowDirectionHash,
            AnimatorVisibilityState visibility,
            bool alive,
            bool markedDisappeared,
            bool isFreshSpawn,
            int resolvedArrowsHash = 0,
            object heroRef = null,
            VisualArrowReadStatus arrowReadStatus = VisualArrowReadStatus.Empty,
            int firstEffectInstanceId = 0,
            bool livenessReadable = true, int liveHp = -1, int liveMaxHp = -1, bool lethalBlocked = false)
        {
            CharacterRef = characterRef;
            HeroRef = heroRef;
            StandLandRef = standLandRef;
            RawLandId = rawLandId;
            RawFromLandId = rawFromLandId;
            RawNextStandLandId = rawNextStandLandId;
            ArrowCount = arrowCount;
            ArrowDirectionHash = arrowDirectionHash;
            ResolvedArrowsHash = resolvedArrowsHash;
            ArrowReadStatus = arrowReadStatus;
            FirstEffectInstanceId = firstEffectInstanceId;
            Visibility = visibility;
            Alive = alive;
            LivenessReadable = livenessReadable;
            LiveHp = liveHp;
            LiveMaxHp = liveMaxHp;
            LethalBlocked = lethalBlocked;
            MarkedDisappeared = markedDisappeared;
            IsFreshSpawn = isFreshSpawn;
        }

        public bool Equals(MonsterSyncObservation other)
        {
            return ReferenceEquals(CharacterRef, other.CharacterRef) &&
                   ReferenceEquals(HeroRef, other.HeroRef) &&
                   ReferenceEquals(StandLandRef, other.StandLandRef) &&
                   RawLandId == other.RawLandId &&
                   RawFromLandId == other.RawFromLandId &&
                   RawNextStandLandId == other.RawNextStandLandId &&
                   ArrowCount == other.ArrowCount &&
                   ArrowDirectionHash == other.ArrowDirectionHash &&
                   ResolvedArrowsHash == other.ResolvedArrowsHash &&
                   ArrowReadStatus == other.ArrowReadStatus &&
                   FirstEffectInstanceId == other.FirstEffectInstanceId &&
                   Visibility == other.Visibility &&
                   Alive == other.Alive &&
                   LivenessReadable == other.LivenessReadable &&
                   LiveHp == other.LiveHp && LiveMaxHp == other.LiveMaxHp &&
                   LethalBlocked == other.LethalBlocked &&
                   MarkedDisappeared == other.MarkedDisappeared &&
                   IsFreshSpawn == other.IsFreshSpawn;
        }

        public override bool Equals(object obj) => obj is MonsterSyncObservation o && Equals(o);
        public override int GetHashCode() => (RawLandId * 397) ^ (RawFromLandId * 31) ^ ArrowDirectionHash ^ ResolvedArrowsHash ^ FirstEffectInstanceId ^ (ArrowCount << 16);
    }

    /// <summary>
    /// Order-independent quantized + resolved-exit arrow signature and per-roster-ID sync cache,
    /// with explicit revision, duplicate-ID, and roster-unavailability latches.
    /// </summary>
    public sealed class UnitSyncDirtyTracker
    {
        private readonly Dictionary<long, HeroSyncObservation> _heroes = new Dictionary<long, HeroSyncObservation>(8);
        private readonly Dictionary<long, MonsterSyncObservation> _monsters = new Dictionary<long, MonsterSyncObservation>(16);
        private int _capturedLayoutGen = -1;
        private long _capturedStateRevision = -1;
        private long _capturedActorId;
        private int _capturedRound = -1;
        private int _capturedTurnSeq = -1;
        private bool _hasCaptured;
        private bool _rosterUnavailable;
        private bool _hasDuplicateId;

        public bool HasCaptured => _hasCaptured;
        public int CapturedLayoutGen => _capturedLayoutGen;
        public long CapturedStateRevision => _capturedStateRevision;
        public long CapturedActorId => _capturedActorId;
        public int CapturedRound => _capturedRound;
        public int CapturedTurnSeq => _capturedTurnSeq;
        public bool RosterUnavailable => _rosterUnavailable;
        public bool HasDuplicateId => _hasDuplicateId;
        public int HeroCount => _heroes.Count;
        public int MonsterCount => _monsters.Count;

        public void Clear()
        {
            _heroes.Clear();
            _monsters.Clear();
            _capturedLayoutGen = -1;
            _capturedStateRevision = -1;
            _capturedActorId = 0;
            _capturedRound = -1;
            _capturedTurnSeq = -1;
            _hasCaptured = false;
            _rosterUnavailable = false;
            _hasDuplicateId = false;
        }

        public void BeginSnapshot(
            int layoutGen,
            long stateRevision = 0,
            bool hasDuplicateId = false,
            long acceptedActorId = 0,
            int acceptedRound = -1,
            int turnSeq = -1)
        {
            _heroes.Clear();
            _monsters.Clear();
            _capturedLayoutGen = layoutGen;
            _capturedStateRevision = stateRevision;
            _capturedActorId = acceptedActorId;
            _capturedRound = acceptedRound;
            _capturedTurnSeq = turnSeq;
            _hasCaptured = true;
            _rosterUnavailable = false;
            _hasDuplicateId = hasDuplicateId;
        }

        public void RecordUnavailableSnapshot(
            int layoutGen,
            long stateRevision = 0,
            long acceptedActorId = 0,
            int acceptedRound = -1,
            int turnSeq = -1)
        {
            _heroes.Clear();
            _monsters.Clear();
            _capturedLayoutGen = layoutGen;
            _capturedStateRevision = stateRevision;
            _capturedActorId = acceptedActorId;
            _capturedRound = acceptedRound;
            _capturedTurnSeq = turnSeq;
            _hasCaptured = true;
            _rosterUnavailable = true;
            _hasDuplicateId = false;
        }

        public bool IsTurnStateChanged(long acceptedActorId, int acceptedRound, int turnSeq)
        {
            return !_hasCaptured ||
                   _capturedActorId != acceptedActorId ||
                   _capturedRound != acceptedRound ||
                   _capturedTurnSeq != turnSeq;
        }

        public static int HashResolvedArrows(IReadOnlyList<int> resolvedIds)
        {
            if (resolvedIds == null) return -1; // distinct sentinel for ambiguous/unmatched arrows
            if (resolvedIds.Count == 0) return 0;
            unchecked
            {
                int h = 17;
                for (int i = 0; i < resolvedIds.Count; i++)
                {
                    h = (h * 31) ^ (resolvedIds[i] + 3);
                }
                return h == 0 || h == -1 ? 2 : h;
            }
        }

        public void RecordHero(long id, HeroSyncObservation obs)
        {
            if (id > 0) _heroes[id] = obs;
        }

        public void RecordMonster(long id, MonsterSyncObservation obs)
        {
            if (id > 0) _monsters[id] = obs;
        }

        public bool IsHeroChanged(long id, HeroSyncObservation current)
        {
            if (!_hasCaptured) return true;
            return !_heroes.TryGetValue(id, out var prev) || !prev.Equals(current);
        }

        public bool IsMonsterChanged(long id, MonsterSyncObservation current)
        {
            if (!_hasCaptured) return true;
            return !_monsters.TryGetValue(id, out var prev) || !prev.Equals(current);
        }

        /// <summary>
        /// Evaluates the pre-roster dirty gate used by <c>HasLiveUnitStateChanged</c>:
        /// returns <c>true</c> to trigger sync immediately, <c>false</c> to throttle/skip (e.g. repeated
        /// unavailable-roster frames with queued undrainable events), or <c>null</c> to proceed to per-unit diffs.
        /// </summary>
        public bool? EvaluatePreRosterProbe(
            int currentLayoutGen,
            long currentStateRevision,
            long acceptedActorId,
            int acceptedRound,
            int turnSeq,
            bool rosterAvailable,
            bool hasQueuedRouteMutations)
        {
            if (!_hasCaptured ||
                _capturedLayoutGen != currentLayoutGen ||
                _capturedStateRevision != currentStateRevision ||
                IsTurnStateChanged(acceptedActorId, acceptedRound, turnSeq))
            {
                return true;
            }
            if (!rosterAvailable)
            {
                // Trigger ONCE on transition to unavailable, then wait for 120ms idle retry or recovery
                // (never letting undrainable combat/steal/skill queues spin full snapshots every frame!).
                return !_rosterUnavailable;
            }
            if (_rosterUnavailable || hasQueuedRouteMutations)
            {
                return true;
            }
            return null;
        }

        public static int QuantizeDirectionToken(float fx, float fz)
        {
            int qx = (int)Math.Round(fx * 64f);
            int qz = (int)Math.Round(fz * 64f);
            unchecked
            {
                uint ux = (uint)(qx + 4096);
                uint uz = (uint)(qz + 4096);
                uint h = (ux * 0x9E3779B1u) ^ (uz * 0x85EBCA77u) ^ (ux << 16) ^ uz;
                h ^= h >> 16;
                h *= 0x85EBCA6Bu;
                h ^= h >> 13;
                h *= 0xC2B2AE35u;
                h ^= h >> 16;
                return h == 0u ? 1 : (int)h;
            }
        }

        public static int CombineDirectionSignature(int tokenSum, int tokenXor)
        {
            unchecked
            {
                uint s = (uint)tokenSum;
                uint x = (uint)tokenXor;
                uint h = (s * 0x9E3779B1u) ^ (x * 0xC2B2AE35u) ^ (x >> 13);
                h ^= h >> 16;
                return (int)h;
            }
        }
    }

    /// <summary>
    /// Client-matching HP delta computation matching shipped <c>BattleProperty.OnLifeChanged</c> IL
    /// (<c>IL_0074-009b</c> &amp; <c>IL_01d3-01ff</c>): nonzero <c>RealHp</c> wins; otherwise
    /// <c>priorHp + realChangeHp</c>, unconditionally storing <c>maxHP = reportedMaxHp</c> and
    /// clamping to <c>[0, Max(0, reportedMaxHp)]</c> (so <c>reportedMaxHp == 0</c> clamps to 0, D6-H7).
    /// </summary>
    public static class LiveHpFormula
    {
        public static int Apply(int priorHp, int priorMaxHp, int realHp, int realChangeHp, int reportedMaxHp)
        {
            _ = priorMaxHp;
            int effectiveMax = Math.Max(0, reportedMaxHp);
            long raw = realHp != 0 ? (long)realHp : ((long)priorHp + realChangeHp);
            long clamped = Math.Max(0L, raw);
            if (clamped > effectiveMax) clamped = effectiveMax;
            return (int)clamped;
        }

        /// <summary>
        /// Resolves an event HP update against either an existing event HP value or a confirmed PRE-EVENT
        /// live observation (<c>observedSeq &lt; eventOrderSeq</c>), refusing to apply a delta-only update
        /// (<c>realHp == 0</c>) against an invented or post-event baseline (preventing double-subtraction!).
        /// </summary>
        public static bool TryResolveEventHp(
            bool hasPriorEventHp,
            int priorEventHp,
            bool hasObservedBaseline,
            int observedHp,
            int observedMaxHp,
            long observedSeq,
            long eventOrderSeq,
            int priorEventMaxHp,
            int realHp,
            int realChangeHp,
            int reportedMaxHp,
            out int nextHp,
            out int nextMaxHp)
        {
            nextHp = 0;
            nextMaxHp = Math.Max(0, reportedMaxHp);

            bool hasBaseline = hasPriorEventHp;
            int baselineHp = priorEventHp;
            if (!hasBaseline && hasObservedBaseline && observedSeq < eventOrderSeq && (observedHp > 0 || observedMaxHp > 0))
            {
                baselineHp = observedHp;
                hasBaseline = true;
            }

            if (realHp <= 0 && !hasBaseline)
            {
                return false;
            }

            nextHp = Apply(baselineHp, priorEventMaxHp, realHp, realChangeHp, reportedMaxHp);
            return true;
        }

        /// <summary>
        /// Exact O(1)-space algebraic closure of arbitrary sequences of client HP updates matching
        /// <c>BattleProperty.OnLifeChanged</c>: <c>f(x) = clamp(x + Offset, MinOut, MaxOut)</c> (D5-H8 / D6-H6 / D6-H7).
        /// Tracks <see cref="HasAbsoluteReset"/> so a relative-only transform without an explicit <c>RealHp &gt; 0</c>
        /// still requires a valid pre-event baseline, guaranteeing identical results at every drain frequency!
        /// </summary>
        public struct ClampedHpTransform
        {
            public bool IsInitialized;
            public bool HasAbsoluteReset;
            public long Offset;
            public long MinOut;
            public long MaxOut;
            public int EffectiveMaxHp;
            // Every prefix is monotone in the baseline. Retain the union of baselines
            // for which some prefix hit zero, even when the final value is positive.
            private long _zeroThrough;
            public bool PassedZero(int baseline) => IsInitialized && baseline >= 0 && baseline <= _zeroThrough;

            public bool IsConstant => IsInitialized && MinOut == MaxOut;

            public void Compose(int realHp, int realChangeHp, int reportedMaxHp)
            {
                if (!IsInitialized)
                {
                    IsInitialized = true;
                    _zeroThrough = -1;
                    HasAbsoluteReset = false;
                    Offset = 0;
                    MinOut = 0;
                    MaxOut = long.MaxValue;
                    EffectiveMaxHp = 0;
                }
                int effMax = Math.Max(0, reportedMaxHp);
                EffectiveMaxHp = effMax;
                long upper = effMax;

                if (realHp != 0)
                {
                    if (realHp > 0) HasAbsoluteReset = true;
                    long v = ClampLong(realHp, 0, upper);
                    Offset = 0;
                    MinOut = v;
                    MaxOut = v;
                    if (v == 0) _zeroThrough = int.MaxValue;
                    return;
                }

                long d = realChangeHp;
                Offset = SaturatingAdd(Offset, d);
                MinOut = ClampLong(SaturatingAdd(MinOut, d), 0, upper);
                MaxOut = ClampLong(SaturatingAdd(MaxOut, d), 0, upper);
                if (MaxOut == 0) _zeroThrough = int.MaxValue;
                else if (MinOut == 0 && Offset <= 0)
                    _zeroThrough = Math.Max(_zeroThrough, Offset <= -2147483647L ? int.MaxValue : -Offset);
            }

            public int Evaluate(int priorHp, int priorMaxHp)
            {
                _ = priorMaxHp;
                if (!IsInitialized) return Math.Max(0, priorHp);
                long y = ClampLong(SaturatingAdd(priorHp, Offset), MinOut, MaxOut);
                if (y > EffectiveMaxHp) y = EffectiveMaxHp;
                if (y < 0) y = 0;
                return y > int.MaxValue ? int.MaxValue : (int)y;
            }

            private static long SaturatingAdd(long a, long b)
            {
                if (b > 0 && a > long.MaxValue - b) return long.MaxValue;
                if (b < 0 && a < long.MinValue - b) return long.MinValue;
                return a + b;
            }

            private static long ClampLong(long v, long lo, long hi)
            {
                if (v < lo) return lo;
                if (v > hi) return hi;
                return v;
            }
        }
    }

    public static class LivePresenceEvaluator
    {
        /// <summary>
        /// Shared current-observation presence decision used by both <c>EvaluateHeroPresence</c> and
        /// <c>EvaluateMonsterPresence</c>: computes current verified-tile visibility BEFORE quarantine filtering
        /// so an initially hidden quarantined unit ALWAYS recovers once visibly verified on the current board,
        /// even without a prior memory or during read-only UI checks!
        /// </summary>
        public static UnitPresenceStatus EvaluateWithCurrentObservation(
            UnitPresenceLedger ledger,
            long unitId,
            AnimatorVisibilityState animVis,
            bool hasLiveCharacter,
            bool awaitingReplacement,
            bool hasVerifiedBoardTile,
            bool previouslyObservedVisible,
            bool wasQuarantined,
            bool isFreshSpawn,
            out bool currentlyVerifiedVisible)
        {
            currentlyVerifiedVisible = animVis == AnimatorVisibilityState.Visible &&
                                       hasLiveCharacter &&
                                       !awaitingReplacement &&
                                       hasVerifiedBoardTile;
            bool observedVis = previouslyObservedVisible || currentlyVerifiedVisible;
            return ledger.EvaluatePresence(unitId, animVis, observedVis, wasQuarantined, isFreshSpawn);
        }
    }

    /// <summary>
    /// Controller unit-sync scheduling decision so startup / replacement-board waits and unavailable rosters
    /// throttle cleanly via <paramref name="nextUnitSyncSec"/> and lightweight recovery probes instead of
    /// spinning full snapshots every frame.
    /// </summary>
    public static class RuntimeSyncScheduler
    {
        public static bool ShouldRunUnitSync(
            double nowSec,
            double nextUnitSyncSec,
            bool needsUnitSync,
            bool awaitingPostLayoutSync,
            bool rosterUnavailable,
            bool liveProbeChanged)
        {
            if (needsUnitSync || liveProbeChanged) return true;
            if (nowSec >= nextUnitSyncSec) return true;
            // Even while awaiting post-layout hero confirmation or roster recovery, wait for either the
            // 120ms deadline OR a positive probe signal instead of running full snapshots every frame.
            _ = awaitingPostLayoutSync;
            _ = rosterUnavailable;
            return false;
        }
    }

    /// <summary>
    /// Tracks per-unit <c>RoomPlayer.Hero</c> reference baselines across non-conflicting roster samples,
    /// reconciling 1003 full-snapshot RPCs, delayed multi-sample inferred reconnects, and delayed explicit-spawn
    /// reference publication without double-resetting presence, while returning the EXACT unit IDs whose new
    /// references arrived so per-unit frozen fields (<c>ActionEnd</c>, <c>BossTargetId</c>, <c>IsLaunchFight</c>)
    /// are seeded strictly once per replacement reference.
    /// </summary>
    public sealed class RosterReconnectReconciler
    {
        private readonly Dictionary<long, object> _baselines = new Dictionary<long, object>(16);
        private readonly HashSet<long> _pendingRpcUnitIds = new HashSet<long>();
        private readonly HashSet<long> _pendingInferredReconnectIds = new HashSet<long>();
        private readonly Dictionary<long, object> _pendingRpcOldRef = new Dictionary<long, object>(16);
        private readonly Dictionary<long, object> _pendingSpawnOldRef = new Dictionary<long, object>(8);
        private readonly Dictionary<long, WeakReference> _recentlyRemovedRef = new Dictionary<long, WeakReference>(8);
        private bool _awaitingInitialBaselineAfterRpc;

        public void Reset(bool preserveRemovedReferences = false)
        {
            _baselines.Clear();
            _pendingRpcUnitIds.Clear();
            _pendingInferredReconnectIds.Clear();
            _pendingRpcOldRef.Clear();
            _pendingSpawnOldRef.Clear();
            if (!preserveRemovedReferences) _recentlyRemovedRef.Clear();
            _awaitingInitialBaselineAfterRpc = false;
        }

        private void PruneDeadRemovedRefs()
        {
            if (_recentlyRemovedRef.Count == 0) return;
            List<long> dead = null;
            foreach (var kv in _recentlyRemovedRef)
            {
                if (kv.Value == null || !kv.Value.IsAlive)
                {
                    if (dead == null) dead = new List<long>();
                    dead.Add(kv.Key);
                }
            }
            if (dead != null)
            {
                for (int i = 0; i < dead.Count; i++) _recentlyRemovedRef.Remove(dead[i]);
            }
        }

        public bool IsAwaitingReplacement(long unitId)
        {
            return unitId > 0 &&
                   (_pendingRpcUnitIds.Contains(unitId) ||
                    _pendingInferredReconnectIds.Contains(unitId) ||
                    _pendingRpcOldRef.ContainsKey(unitId) ||
                    _pendingSpawnOldRef.ContainsKey(unitId));
        }

        public bool HasAnyAwaitingReplacement =>
            _pendingRpcUnitIds.Count > 0 ||
            _pendingInferredReconnectIds.Count > 0 ||
            _pendingRpcOldRef.Count > 0 ||
            _pendingSpawnOldRef.Count > 0;

        public void CopyAwaitingReplacementIdsInto(List<long> target)
        {
            if (target == null) return;
            foreach (long id in _pendingRpcUnitIds) if (id > 0 && !target.Contains(id)) target.Add(id);
            foreach (long id in _pendingInferredReconnectIds) if (id > 0 && !target.Contains(id)) target.Add(id);
            foreach (long id in _pendingRpcOldRef.Keys) if (id > 0 && !target.Contains(id)) target.Add(id);
            foreach (long id in _pendingSpawnOldRef.Keys) if (id > 0 && !target.Contains(id)) target.Add(id);
        }

        public bool IsAwaitingPendingSpawnReplacement(long unitId)
        {
            return unitId > 0 && _pendingSpawnOldRef.ContainsKey(unitId);
        }

        public bool HasUnannouncedReplacement(IReadOnlyList<(long UnitId, object HeroRef)> nonConflictingUnits)
        {
            if (nonConflictingUnits == null || nonConflictingUnits.Count == 0) return false;
            for (int i = 0; i < nonConflictingUnits.Count; i++)
            {
                var item = nonConflictingUnits[i];
                if (item.UnitId <= 0 || item.HeroRef == null) continue;
                if (_pendingSpawnOldRef.ContainsKey(item.UnitId) || _pendingRpcOldRef.ContainsKey(item.UnitId)) continue;
                if (_baselines.TryGetValue(item.UnitId, out var prevRef) &&
                    prevRef != null &&
                    !ReferenceEquals(prevRef, item.HeroRef) &&
                    !_pendingRpcUnitIds.Contains(item.UnitId) &&
                    !_pendingInferredReconnectIds.Contains(item.UnitId))
                {
                    return true;
                }
            }
            return false;
        }

        public void OnUnitRemoved(long unitId)
        {
            if (unitId <= 0) return;
            PruneDeadRemovedRefs();
            if (_baselines.TryGetValue(unitId, out var oldRef) && oldRef != null)
            {
                _recentlyRemovedRef[unitId] = new WeakReference(oldRef);
            }
            else if (_pendingRpcOldRef.TryGetValue(unitId, out var pendingOld) && pendingOld != null)
            {
                _recentlyRemovedRef[unitId] = new WeakReference(pendingOld);
            }
            else if (_pendingSpawnOldRef.TryGetValue(unitId, out var spawnOld) && spawnOld != null)
            {
                _recentlyRemovedRef[unitId] = new WeakReference(spawnOld);
            }
            _baselines.Remove(unitId);
            _pendingRpcUnitIds.Remove(unitId);
            _pendingInferredReconnectIds.Remove(unitId);
            _pendingRpcOldRef.Remove(unitId);
            _pendingSpawnOldRef.Remove(unitId);
        }

        public void OnExplicitSpawn(long unitId)
        {
            if (unitId <= 0) return;
            PruneDeadRemovedRefs();
            // Retain the outgoing Hero ref (including across a Disappear -> Spawn or 1003 -> Spawn pair!)
            // so a lagging roster sample still holding the old ref cannot become the new baseline!
            if (_baselines.TryGetValue(unitId, out var oldRef) && oldRef != null)
            {
                _pendingSpawnOldRef[unitId] = oldRef;
            }
            else if (_pendingRpcOldRef.TryGetValue(unitId, out var rpcOld) && rpcOld != null)
            {
                _pendingSpawnOldRef[unitId] = rpcOld;
            }
            else if (_recentlyRemovedRef.TryGetValue(unitId, out var removedWeak) && removedWeak != null)
            {
                object removedRef = removedWeak.Target;
                if (removedRef != null)
                {
                    _pendingSpawnOldRef[unitId] = removedRef;
                }
            }
            _recentlyRemovedRef.Remove(unitId);
            _baselines.Remove(unitId);
            _pendingRpcUnitIds.Remove(unitId);
            _pendingInferredReconnectIds.Remove(unitId);
            _pendingRpcOldRef.Remove(unitId);
        }

        public bool IsRemovedReference(long unitId, object heroRef) =>
            heroRef != null && _recentlyRemovedRef.TryGetValue(unitId, out var weak) &&
            ReferenceEquals(weak.Target, heroRef);

        public void OnFullSnapshotRpcApplied(HashSet<long> snapshotUnitIds = null)
        {
            PruneDeadRemovedRefs();
            _pendingRpcUnitIds.Clear();
            _pendingInferredReconnectIds.Clear();

            // Transfer any pending pre-snapshot 1018 spawn references onto the new 1003 snapshot boundary
            // while retaining their outgoing Hero refs so they reconcile as snapshot replacements (NOT cleared spawns)!
            if (_pendingSpawnOldRef.Count > 0)
            {
                foreach (var kv in _pendingSpawnOldRef)
                {
                    if (kv.Value != null) _pendingRpcOldRef[kv.Key] = kv.Value;
                }
                _pendingSpawnOldRef.Clear();
            }

            // Carry still-live recently-removed Hero references into snapshot reconciliation so a lagging
            // pre-Disappear outgoing Hero visible after 1003 is rejected instead of triggering a spurious second reset!
            if (snapshotUnitIds != null)
            {
                // Omitted references still fence stale live objects, but must not block completeness.
                var knownIds = new HashSet<long>(_baselines.Keys);
                knownIds.UnionWith(_pendingRpcOldRef.Keys);
                foreach (long id in knownIds)
                    if (!snapshotUnitIds.Contains(id)) OnUnitRemoved(id);
            }
            if (_recentlyRemovedRef.Count > 0)
            {
                foreach (var kv in _recentlyRemovedRef)
                {
                    if (snapshotUnitIds != null && !snapshotUnitIds.Contains(kv.Key)) continue;
                    object target = kv.Value?.Target;
                    if (target != null && !_baselines.ContainsKey(kv.Key))
                    {
                        _pendingRpcOldRef[kv.Key] = target;
                    }
                }
                if (snapshotUnitIds == null) _recentlyRemovedRef.Clear();
                else foreach (long id in _pendingRpcOldRef.Keys) _recentlyRemovedRef.Remove(id);
            }

            if (_baselines.Count == 0 && _pendingRpcOldRef.Count == 0)
            {
                _awaitingInitialBaselineAfterRpc = true;
                return;
            }
            _awaitingInitialBaselineAfterRpc = false;
            foreach (long uid in _baselines.Keys)
            {
                _pendingRpcUnitIds.Add(uid);
            }
        }

        public void Reconcile(
            IReadOnlyList<(long UnitId, object HeroRef)> nonConflictingUnits,
            out bool triggerReconnectReset,
            out bool shouldReseedRoundTracker)
        {
            Reconcile(nonConflictingUnits, null, out triggerReconnectReset, out shouldReseedRoundTracker);
        }

        public void Reconcile(
            IReadOnlyList<(long UnitId, object HeroRef)> nonConflictingUnits,
            List<long> replacedUnitIdsOut,
            out bool triggerReconnectReset,
            out bool shouldReseedRoundTracker)
        {
            Reconcile(nonConflictingUnits, replacedUnitIdsOut, replacedUnitIdsOut, out triggerReconnectReset, out shouldReseedRoundTracker);
        }

        /// <summary>
        /// Reconciles non-conflicting roster <c>Hero</c> references while separating snapshot/reconnect
        /// replacements (<paramref name="snapshotReplacedUnitIdsOut"/>) from explicit 1018 spawn replacements
        /// (<paramref name="spawnReplacedUnitIdsOut"/>) so a later 1018 spawn never inherits an unrelated
        /// earlier 1003 snapshot's boundary!
        /// </summary>
        public void Reconcile(
            IReadOnlyList<(long UnitId, object HeroRef)> nonConflictingUnits,
            List<long> snapshotReplacedUnitIdsOut,
            List<long> spawnReplacedUnitIdsOut,
            out bool triggerReconnectReset,
            out bool shouldReseedRoundTracker)
        {
            triggerReconnectReset = false;
            shouldReseedRoundTracker = false;
            snapshotReplacedUnitIdsOut?.Clear();
            if (spawnReplacedUnitIdsOut != null && !ReferenceEquals(spawnReplacedUnitIdsOut, snapshotReplacedUnitIdsOut))
                spawnReplacedUnitIdsOut.Clear();
            if (nonConflictingUnits == null || nonConflictingUnits.Count == 0) return;

            bool anyObserved = false;
            var swappedThisBatch = new HashSet<long>();
            for (int i = 0; i < nonConflictingUnits.Count; i++)
            {
                var item = nonConflictingUnits[i];
                if (item.UnitId <= 0 || item.HeroRef == null) continue;
                if (IsRemovedReference(item.UnitId, item.HeroRef)) continue;
                _recentlyRemovedRef.Remove(item.UnitId);
                anyObserved = true;

                if (_pendingSpawnOldRef.TryGetValue(item.UnitId, out var outgoingRef))
                {
                    if (ReferenceEquals(outgoingRef, item.HeroRef))
                    {
                        // Lagging sample still exposes the pre-spawn Hero object -> wait without setting baseline.
                        continue;
                    }
                    // Replacement reference for explicit spawn arrived!
                    _pendingSpawnOldRef.Remove(item.UnitId);
                    _baselines[item.UnitId] = item.HeroRef;
                    swappedThisBatch.Add(item.UnitId);
                    spawnReplacedUnitIdsOut?.Add(item.UnitId);
                    continue;
                }

                if (_pendingRpcOldRef.TryGetValue(item.UnitId, out var outgoingRpcRef))
                {
                    if (ReferenceEquals(outgoingRpcRef, item.HeroRef))
                    {
                        // Lagging sample still exposes outgoing Hero object from pre-1003 removal/spawn -> wait!
                        continue;
                    }
                    _pendingRpcOldRef.Remove(item.UnitId);
                    _baselines[item.UnitId] = item.HeroRef;
                    swappedThisBatch.Add(item.UnitId);
                    snapshotReplacedUnitIdsOut?.Add(item.UnitId);
                    shouldReseedRoundTracker = true;
                    continue;
                }

                if (_baselines.TryGetValue(item.UnitId, out var prevRef) && prevRef != null && !ReferenceEquals(prevRef, item.HeroRef))
                {
                    swappedThisBatch.Add(item.UnitId);
                    snapshotReplacedUnitIdsOut?.Add(item.UnitId);
                    if (_pendingRpcUnitIds.Remove(item.UnitId))
                    {
                        shouldReseedRoundTracker = true;
                    }
                    else if (_pendingInferredReconnectIds.Remove(item.UnitId))
                    {
                        // Delayed second-sample replacement from an already-inferred reconnect -> no second reset!
                        shouldReseedRoundTracker = true;
                    }
                    else
                    {
                        triggerReconnectReset = true;
                        shouldReseedRoundTracker = true;
                    }
                }
                else if (prevRef == null)
                {
                    // A first observation has no outgoing reference to wait for.
                    swappedThisBatch.Add(item.UnitId);
                    if (_awaitingInitialBaselineAfterRpc) snapshotReplacedUnitIdsOut?.Add(item.UnitId);
                }
                _baselines[item.UnitId] = item.HeroRef;
            }

            if (anyObserved && _awaitingInitialBaselineAfterRpc)
            {
                _awaitingInitialBaselineAfterRpc = false;
                shouldReseedRoundTracker = true;
            }
            if (triggerReconnectReset)
            {
                _pendingRpcUnitIds.Clear();
                _pendingInferredReconnectIds.Clear();
                foreach (long uid in _baselines.Keys)
                {
                    if (!swappedThisBatch.Contains(uid))
                    {
                        _pendingInferredReconnectIds.Add(uid);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Tracks per-unit closed-incarnation intervals so mutations enqueued BEFORE a
    /// <see cref="PresenceEventKind.Disappear"/> OR strictly within the closed interval between
    /// <c>Disappear</c> and a later <c>Spawn</c> (including after burst compaction) are discarded,
    /// while post-Spawn mutations survive.
    /// </summary>
    public sealed class UnitIncarnationEventGate
    {
        private struct UnitGateState
        {
            public bool IsClosed;
            public long ClosedSinceSeq;
            public long LatestRejectedSeq;
        }

        private readonly Dictionary<long, UnitGateState> _stateByUnit = new Dictionary<long, UnitGateState>(16);

        public void Reset() => _stateByUnit.Clear();

        public void RecordIncarnationClosed(long unitId, long closureSeq)
        {
            if (unitId <= 0 || closureSeq <= 0) return;
            _stateByUnit.TryGetValue(unitId, out var st);
            if (!st.IsClosed)
            {
                st.IsClosed = true;
                st.ClosedSinceSeq = closureSeq;
            }
            if (closureSeq > st.LatestRejectedSeq) st.LatestRejectedSeq = closureSeq;
            _stateByUnit[unitId] = st;
        }

        public void RecordIncarnationOpened(long unitId, long spawnSeq, bool closedPriorIncarnation = false, long priorClosureSeq = 0)
        {
            if (unitId <= 0 || spawnSeq <= 0) return;
            _stateByUnit.TryGetValue(unitId, out var st);
            if (st.IsClosed || closedPriorIncarnation)
            {
                long intervalEnd = Math.Max(priorClosureSeq, spawnSeq - 1);
                if (intervalEnd > st.LatestRejectedSeq) st.LatestRejectedSeq = intervalEnd;
                st.IsClosed = false;
                st.ClosedSinceSeq = 0;
                _stateByUnit[unitId] = st;
            }
        }

        /// <summary>
        /// Reopens a unit previously closed before a full snapshot (<paramref name="snapshotResetSeq"/>) once
        /// the replacement roster reference is confirmed, preserving rejection of all pre-snapshot events while
        /// leaving any post-snapshot Disappear (<c>ClosedSinceSeq &gt; snapshotResetSeq</c>) closed!
        /// </summary>
        public void ReopenFromFullSnapshot(long unitId, long snapshotResetSeq)
        {
            if (unitId <= 0) return;
            if (!_stateByUnit.TryGetValue(unitId, out var st) || !st.IsClosed) return;
            // Honor any Disappear received AFTER the snapshot reset!
            if (snapshotResetSeq > 0 && st.ClosedSinceSeq > snapshotResetSeq) return;
            long cutoff = Math.Max(st.LatestRejectedSeq, Math.Max(st.ClosedSinceSeq, snapshotResetSeq));
            st.LatestRejectedSeq = cutoff;
            st.IsClosed = false;
            st.ClosedSinceSeq = 0;
            _stateByUnit[unitId] = st;
        }

        /// <summary>
        /// Reopens all units closed BEFORE a full snapshot (<paramref name="snapshotResetSeq"/>), converting
        /// their closure into a strict pre-snapshot rejection cutoff (<c>LatestRejectedSeq</c>) so same-frame
        /// post-snapshot events (e.g. <c>Disappear(10) -> 1003(20) -> Buff(25)</c>) survive while pre-snapshot
        /// events remain rejected and any post-snapshot Disappear stays closed!
        /// </summary>
        public void ReopenAllClosedBeforeSnapshot(long snapshotResetSeq)
        {
            if (_stateByUnit.Count == 0) return;
            List<long> toReopen = null;
            foreach (var kv in _stateByUnit)
            {
                if (!kv.Value.IsClosed) continue;
                if (snapshotResetSeq > 0 && kv.Value.ClosedSinceSeq > snapshotResetSeq) continue;
                if (toReopen == null) toReopen = new List<long>(4);
                toReopen.Add(kv.Key);
            }
            if (toReopen == null) return;
            for (int i = 0; i < toReopen.Count; i++)
            {
                ReopenFromFullSnapshot(toReopen[i], snapshotResetSeq);
            }
        }

        /// <summary>
        /// Records a non-Disappear retirement cutoff (e.g., HP death or confirmed roster departure) so old
        /// deferred effects queued before <paramref name="cutoffSeq"/> cannot kill a later same-ID respawn!
        /// </summary>
        public void RecordRetirementCutoff(long unitId, long cutoffSeq)
        {
            if (unitId <= 0 || cutoffSeq <= 0) return;
            _stateByUnit.TryGetValue(unitId, out var st);
            if (cutoffSeq > st.LatestRejectedSeq) st.LatestRejectedSeq = cutoffSeq;
            _stateByUnit[unitId] = st;
        }

        public bool IsSupersededByClosure(long unitId, long eventSeq)
        {
            if (unitId <= 0 || eventSeq <= 0) return false;
            if (!_stateByUnit.TryGetValue(unitId, out var st)) return false;
            if (eventSeq <= st.LatestRejectedSeq) return true;
            if (st.IsClosed && eventSeq >= st.ClosedSinceSeq) return true;
            return false;
        }

    }

    /// <summary>
    /// Shared active skill displacement classifier and Lingling push arrival helper used by BOTH
    /// live runtime (<c>MonsterStateTracker.SkillMovement</c>) and offline certifier (<c>ReplayEvaluator</c>).
    /// </summary>
    public static class SkillMoveClassifier
    {
        public static SkillMoveKind IdentifyActiveDisplacementSkill(int skillId)
        {
            if (skillId >= 10000)
            {
                int heroPrefix = skillId / 100;
                int sub = skillId % 100;
                if (sub >= 1 && sub <= 9)
                {
                    return IdentifyDisplacementByHeroId(heroPrefix);
                }
            }
            return SkillMoveKind.None;
        }

        public static SkillMoveKind IdentifyDisplacementByHeroId(int heroId)
        {
            if (heroId == 109) return SkillMoveKind.TrashcanPull;
            if (heroId == 128) return SkillMoveKind.LinglingPush;
            if (heroId == 306) return SkillMoveKind.ShirleyThrow;
            return SkillMoveKind.None;
        }

        /// <summary>
        /// Infers Lingling's unique forward push arrival predecessor and single-exit direction.
        /// Leaves both outputs as -1 when multiple shortest paths disagree (ambiguous diamond).
        /// </summary>
        public static void InferLinglingPushDirection(
            BoardGraph board,
            int oldLandId,
            int newLandId,
            int casterLandId,
            out int pushNextId,
            out int pushFromId)
        {
            pushNextId = -1;
            pushFromId = -1;
            if (board == null) return;
            int origin = board.Contains(oldLandId) ? oldLandId : casterLandId;
            if (!board.Contains(origin) || !board.Contains(newLandId)) return;

            if (board.TryInferForwardArrivalPredecessor(origin, newLandId, out int pred))
            {
                pushFromId = pred;
            }
            if (pushFromId >= 0)
            {
                var fwd = board.GetForwardNeighbors(newLandId, pushFromId);
                if (fwd.Count == 1) pushNextId = fwd[0];
            }
        }
    }

    /// <summary>
    /// Shared domain projection rules used by BOTH live runtime and offline ReplayCertifier
    /// so target eligibility, crime/warden/detective restrictions, and turn-start boss lock
    /// selection never drift apart.
    /// </summary>
    public static class MonsterProjectionRules
    {
        public static bool RequiresCrimeTarget(
            int monsterHeroId,
            bool wardenRevealed,
            bool anyPlayerHasTrueCulprit,
            bool detectiveHasRevealedBuff)
        {
            return (monsterHeroId == 1067 && !wardenRevealed && !anyPlayerHasTrueCulprit) ||
                   (monsterHeroId == 1068 && !detectiveHasRevealedBuff);
        }

        public static int ResolveEffectiveCrimeNum(int rawCrimeNum, int crimeBuffProgress)
        {
            return Math.Max(rawCrimeNum, crimeBuffProgress);
        }

        /// <summary>
        /// Shared turn-start boss target selector for Problem Student (1018) and Mandarin Duck (1047).
        /// Evaluates from the confirmed turn-start tile using the exact same eligibility and tie-breaking
        /// (<c>distance</c>, then <c>Slot</c>, then <c>PlayerId</c>) across Core, Live, and Replay.
        /// </summary>
        public static long TrySelectTurnStartBossTarget(
            BoardGraph board,
            int monsterHeroId,
            int turnStartLandId,
            IReadOnlyList<TrackedPlayer> players)
        {
            if (board == null || players == null) return 0L;
            if (monsterHeroId != 1018 && monsterHeroId != 1047) return 0L;
            if (!board.Contains(turnStartLandId)) return 0L;

            long bestId = 0L;
            int bestDist = int.MaxValue;
            int bestSlot = int.MaxValue;
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p == null || !p.IsAlive || !p.IsTargetable || p.IsConfirmedAbsent || p.IsPresenceQuarantined) continue;
                if (!board.Contains(p.LandId) || p.LandId == turnStartLandId) continue;
                bool hasMark = monsterHeroId == 1018 ? p.HasProblemStudentMark : p.HasMandarinDuckMark;
                if (!hasMark) continue;

                int dist = board.ComputeShortestPathsTo(p.LandId).GetDistance(turnStartLandId);
                if (dist == int.MaxValue || dist <= 0) continue;
                if (dist < bestDist ||
                    (dist == bestDist && (p.Slot < bestSlot || (p.Slot == bestSlot && p.PlayerId < bestId))))
                {
                    bestDist = dist;
                    bestSlot = p.Slot;
                    bestId = p.PlayerId;
                }
            }
            return bestId;
        }
    }
}
