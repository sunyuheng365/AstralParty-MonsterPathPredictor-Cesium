using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace MonsterPathPredictor.Core
{
    public enum LandingThreatSeverity
    {
        Safe = 0,
        Low = 1,
        Medium = 2,
        High = 3,
        Uncertain = 4
    }

    /// <summary>
    /// Immutable breakdown for one first-hit step distance of a threatening monster.
    /// </summary>
    public sealed class LandingThreatDistanceBreakdown
    {
        public int DistanceSteps { get; }
        public double PathProbability { get; }
        public double RollReachProbability { get; }
        public double AttackProbability { get; }
        public double LogAttackProbability { get; }
        public bool HasPositiveSupport { get; }
        public bool IsExactCertain { get; }

        public LandingThreatDistanceBreakdown(
            int distanceSteps,
            double pathProbability,
            double rollReachProbability,
            double attackProbability,
            double logAttackProbability,
            bool hasPositiveSupport,
            bool isExactCertain)
        {
            DistanceSteps = distanceSteps;
            PathProbability = pathProbability;
            RollReachProbability = rollReachProbability;
            AttackProbability = attackProbability;
            LogAttackProbability = logAttackProbability;
            HasPositiveSupport = hasPositiveSupport;
            IsExactCertain = isExactCertain;
        }
    }

    /// <summary>
    /// Immutable grouped threat entry for one distinct upcoming monster on a candidate landing tile.
    /// Alternative first-hit distances for the same monster are grouped into <see cref="DistanceBreakdowns"/>
    /// so one multi-distance monster never crowds out other distinct attackers.
    /// </summary>
    public sealed class LandingMonsterThreatEntry
    {
        public long MonsterId { get; }
        public string MonsterName { get; }
        public int ActionOrderRank { get; }
        /// <summary>Primary (earliest) first-hit step distance.</summary>
        public int DistanceSteps { get; }
        public double PathProbability { get; }
        public double RollReachProbability { get; }
        public double AttackProbability { get; }
        public double LogAttackProbability { get; }
        public bool HasPositiveSupport { get; }
        public bool IsExactCertain { get; }
        /// <summary>
        /// True when a living combat-eligible teammate with a lower seat slot shares this landing tile.
        /// Per 1,200-replay ground truth (899/899 sequential slot-ascending fights), the monster fights
        /// that teammate first and then attacks the local player in the same stop unless killed by counterattack.
        /// </summary>
        public bool HasEarlierStackedDefender { get; }
        /// <summary>True when the all-teammates-alive baseline hit itself is mathematically 100% (independent of earlier-combat reductions, D3-L2).</summary>
        public bool BaselineIsExactCertain { get; }
        public double MinAttackProbabilityAcrossReachableStates { get; }
        public double MinAttackLogProbabilityAcrossReachableStates { get; }
        public bool MinAcrossReachableHasPositiveSupport { get; }
        public bool MinAcrossReachableIsExactCertain { get; }
        public bool HasEarlierCombatReduction { get; }
        public string ReductionConditionTeammatesLabel { get; }
        /// <summary>True when this monster has unresolved combat-critical fields (e.g. unknown sleep/wake phase for 1004 or unreadable AddMove, D4-H8).</summary>
        public bool HasUnresolvedCombatState { get; }
        public string UnresolvedStateNote { get; }
        public MonsterDiceMode DiceMode { get; }
        public long NetMoveModifier { get; }
        public IReadOnlyList<LandingThreatDistanceBreakdown> DistanceBreakdowns { get; }

        public LandingMonsterThreatEntry(
            long monsterId,
            string monsterName,
            int actionOrderRank,
            int distanceSteps,
            double pathProbability,
            double rollReachProbability,
            double attackProbability,
            double logAttackProbability,
            bool hasPositiveSupport,
            bool isExactCertain,
            bool hasEarlierStackedDefender,
            MonsterDiceMode diceMode,
            long netMoveModifier,
            IReadOnlyList<LandingThreatDistanceBreakdown> distanceBreakdowns,
            double minAttackProbabilityAcrossReachableStates = -1.0,
            bool hasEarlierCombatReduction = false,
            string reductionConditionTeammatesLabel = null,
            bool baselineIsExactCertain = false,
            double minAttackLogProbabilityAcrossReachableStates = double.NegativeInfinity,
            bool minAcrossReachableHasPositiveSupport = false,
            bool minAcrossReachableIsExactCertain = false,
            bool hasUnresolvedCombatState = false,
            string unresolvedStateNote = null)
        {
            MonsterId = monsterId;
            MonsterName = monsterName ?? string.Empty;
            ActionOrderRank = actionOrderRank;
            DistanceSteps = distanceSteps;
            PathProbability = pathProbability;
            RollReachProbability = rollReachProbability;
            AttackProbability = attackProbability;
            LogAttackProbability = logAttackProbability;
            HasPositiveSupport = hasPositiveSupport;
            HasUnresolvedCombatState = hasUnresolvedCombatState;
            UnresolvedStateNote = unresolvedStateNote ?? string.Empty;
            BaselineIsExactCertain = baselineIsExactCertain || isExactCertain;
            IsExactCertain = isExactCertain && !hasEarlierCombatReduction && !hasEarlierStackedDefender && !hasUnresolvedCombatState;
            HasEarlierStackedDefender = hasEarlierStackedDefender;
            HasEarlierCombatReduction = hasEarlierCombatReduction;
            bool hasImplicitZeroFloor = hasEarlierStackedDefender || hasUnresolvedCombatState;
            MinAttackProbabilityAcrossReachableStates = minAttackProbabilityAcrossReachableStates >= 0.0
                ? (hasImplicitZeroFloor ? 0.0 : minAttackProbabilityAcrossReachableStates)
                : (hasImplicitZeroFloor ? 0.0 : attackProbability);
            MinAttackLogProbabilityAcrossReachableStates = minAttackProbabilityAcrossReachableStates >= 0.0
                ? (hasImplicitZeroFloor ? double.NegativeInfinity : minAttackLogProbabilityAcrossReachableStates)
                : (hasImplicitZeroFloor ? double.NegativeInfinity : logAttackProbability);
            MinAcrossReachableHasPositiveSupport = minAttackProbabilityAcrossReachableStates >= 0.0
                ? (!hasImplicitZeroFloor && minAcrossReachableHasPositiveSupport)
                : (!hasImplicitZeroFloor && hasPositiveSupport);
            MinAcrossReachableIsExactCertain = minAttackProbabilityAcrossReachableStates >= 0.0
                ? (!hasImplicitZeroFloor && minAcrossReachableIsExactCertain)
                : (!hasImplicitZeroFloor && IsExactCertain);
            ReductionConditionTeammatesLabel = reductionConditionTeammatesLabel ?? string.Empty;
            DiceMode = diceMode;
            NetMoveModifier = netMoveModifier;

            if (distanceBreakdowns == null || distanceBreakdowns.Count == 0)
            {
                DistanceBreakdowns = Array.Empty<LandingThreatDistanceBreakdown>();
            }
            else
            {
                var copy = new LandingThreatDistanceBreakdown[distanceBreakdowns.Count];
                for (int i = 0; i < distanceBreakdowns.Count; i++) copy[i] = distanceBreakdowns[i];
                DistanceBreakdowns = new ReadOnlyCollection<LandingThreatDistanceBreakdown>(copy);
            }
        }
    }

    /// <summary>
    /// Immutable conditional follow-up threat that activates or increases if an earlier-acting monster
    /// knocks out a reachable subset of teammates who would otherwise absorb or divert a later monster.
    /// Preserves full multi-distance breakdowns and stacked-defender survival conditions (D2-M3).
    /// </summary>
    public sealed class LandingConditionalThreatEntry
    {
        public long MonsterId { get; }
        public string MonsterName { get; }
        public int ActionOrderRank { get; }
        public int DistanceSteps { get; }
        public double AttackProbability { get; }
        public double LogAttackProbability { get; }
        public bool HasPositiveSupport { get; }
        public bool IsExactCertain { get; }
        public bool HasEarlierStackedDefender { get; }
        public string BlockingTeammatesLabel { get; }
        public IReadOnlyList<LandingThreatDistanceBreakdown> DistanceBreakdowns { get; }

        public LandingConditionalThreatEntry(
            long monsterId,
            string monsterName,
            int actionOrderRank,
            int distanceSteps,
            double attackProbability,
            bool hasPositiveSupport,
            bool isExactCertain,
            string blockingTeammatesLabel,
            double logAttackProbability = double.NegativeInfinity,
            bool hasEarlierStackedDefender = false,
            IReadOnlyList<LandingThreatDistanceBreakdown> distanceBreakdowns = null)
        {
            MonsterId = monsterId;
            MonsterName = monsterName ?? string.Empty;
            ActionOrderRank = actionOrderRank;
            DistanceSteps = distanceSteps;
            AttackProbability = attackProbability;
            LogAttackProbability = (!double.IsNegativeInfinity(logAttackProbability) || !hasPositiveSupport)
                ? logAttackProbability
                : (attackProbability > 0.0 ? Math.Log(attackProbability) : double.NegativeInfinity);
            HasPositiveSupport = hasPositiveSupport;
            IsExactCertain = isExactCertain;
            HasEarlierStackedDefender = hasEarlierStackedDefender;
            BlockingTeammatesLabel = blockingTeammatesLabel ?? string.Empty;

            if (distanceBreakdowns == null || distanceBreakdowns.Count == 0)
            {
                DistanceBreakdowns = Array.Empty<LandingThreatDistanceBreakdown>();
            }
            else
            {
                var copy = new LandingThreatDistanceBreakdown[distanceBreakdowns.Count];
                for (int i = 0; i < distanceBreakdowns.Count; i++) copy[i] = distanceBreakdowns[i];
                DistanceBreakdowns = new ReadOnlyCollection<LandingThreatDistanceBreakdown>(copy);
            }
        }
    }

    /// <summary>
    /// Immutable threat summary for one selectable post-dice landing tile.
    /// </summary>
    public sealed class LandingTileThreatSummary
    {
        public int CandidateLandId { get; }
        public IReadOnlyList<LandingMonsterThreatEntry> Entries { get; }
        public IReadOnlyList<LandingConditionalThreatEntry> ConditionalThreats { get; }
        public double AnyAttackProbability { get; }
        /// <summary>Minimum combined attack probability across all reachable earlier-combat survivor histories (D3-H7).</summary>
        public double MinAnyAttackProbability { get; }
        public bool MinAnyAttackHasPositiveSupport { get; }
        public bool BaselineAnyAttackIsExactCertain { get; }
        public bool HasAnyPositiveSupport { get; }
        public bool IsAnyAttackExactCertain { get; }
        public bool HasEarlierStackedDefender { get; }
        public bool HasEarlierCombatReduction { get; }
        public bool HasConditionalTeammateKoRisk => ConditionalThreats.Count > 0;
        public bool HasUnresolvedThreats { get; }
        public bool IsConditionalOnCurrentStatus { get; }
        public string QualificationNote { get; }
        public string FormattedCardText { get; }
        /// <summary>Cached unlimited-entry card text reused by the overlay renderer without reformatting per frame (Structural Opt #3).</summary>
        public string FullCardText { get; }

        public bool IsSafe => !HasAnyPositiveSupport && !HasConditionalTeammateKoRisk && !HasUnresolvedThreats;

        public LandingThreatSeverity Severity
        {
            get
            {
                if (HasAnyPositiveSupport)
                {
                    if (IsAnyAttackExactCertain) return LandingThreatSeverity.High;
                    // D3-H7 / D4-H7 / D4-H8: When earlier-combat KO, stacked-defender counter-kill, or
                    // unresolved attacker state can eliminate the hit (MinAnyAttackProbability == 0),
                    // reflect the conditional/upper-bound nature consistently across card, badge, and severity.
                    bool canDropToZero = MinAnyAttackProbability <= 0.0 && !MinAnyAttackHasPositiveSupport &&
                                         (HasEarlierCombatReduction || HasEarlierStackedDefender || HasUnresolvedThreats);
                    double effProb = canDropToZero ? AnyAttackProbability * 0.75 : AnyAttackProbability;
                    if (effProb >= 0.80) return LandingThreatSeverity.High;
                    if (effProb >= 0.40) return LandingThreatSeverity.Medium;
                    return LandingThreatSeverity.Low;
                }
                if (HasConditionalTeammateKoRisk)
                {
                    double maxCond = 0.0;
                    for (int i = 0; i < ConditionalThreats.Count; i++)
                    {
                        if (ConditionalThreats[i].AttackProbability > maxCond)
                            maxCond = ConditionalThreats[i].AttackProbability;
                    }
                    if (maxCond >= 0.80) return LandingThreatSeverity.Medium;
                    return LandingThreatSeverity.Low;
                }
                if (HasUnresolvedThreats) return LandingThreatSeverity.Uncertain;
                return LandingThreatSeverity.Safe;
            }
        }

        public LandingTileThreatSummary(
            int candidateLandId,
            IReadOnlyList<LandingMonsterThreatEntry> entries,
            IReadOnlyList<LandingConditionalThreatEntry> conditionalThreats,
            double anyAttackProbability,
            bool hasAnyPositiveSupport,
            bool isAnyAttackExactCertain,
            bool hasEarlierStackedDefender,
            bool hasUnresolvedThreats,
            bool isConditionalOnCurrentStatus,
            string qualificationNote,
            string formattedCardText,
            bool hasEarlierCombatReduction = false,
            string fullCardText = null,
            double minAnyAttackProbability = -1.0,
            bool minAnyAttackHasPositiveSupport = false,
            bool baselineAnyAttackIsExactCertain = false)
        {
            CandidateLandId = candidateLandId;

            if (entries == null || entries.Count == 0)
            {
                Entries = Array.Empty<LandingMonsterThreatEntry>();
            }
            else
            {
                var copy = new LandingMonsterThreatEntry[entries.Count];
                for (int i = 0; i < entries.Count; i++) copy[i] = entries[i];
                Entries = new ReadOnlyCollection<LandingMonsterThreatEntry>(copy);
            }

            if (conditionalThreats == null || conditionalThreats.Count == 0)
            {
                ConditionalThreats = Array.Empty<LandingConditionalThreatEntry>();
            }
            else
            {
                var copy = new LandingConditionalThreatEntry[conditionalThreats.Count];
                for (int i = 0; i < conditionalThreats.Count; i++) copy[i] = conditionalThreats[i];
                ConditionalThreats = new ReadOnlyCollection<LandingConditionalThreatEntry>(copy);
            }

            AnyAttackProbability = anyAttackProbability;
            MinAnyAttackProbability = minAnyAttackProbability >= 0.0 ? minAnyAttackProbability : anyAttackProbability;
            MinAnyAttackHasPositiveSupport = minAnyAttackProbability >= 0.0 ? minAnyAttackHasPositiveSupport : hasAnyPositiveSupport;
            BaselineAnyAttackIsExactCertain = baselineAnyAttackIsExactCertain || isAnyAttackExactCertain;
            HasAnyPositiveSupport = hasAnyPositiveSupport;
            // D5-M3: Preserve unconditional certainty computed across all reachable histories (e.g. an independently
            // certain attacker alongside an unresolved 1004 or stacked defender still guarantees >=1 hit in every history).
            IsAnyAttackExactCertain = isAnyAttackExactCertain;
            HasEarlierStackedDefender = hasEarlierStackedDefender;
            HasEarlierCombatReduction = hasEarlierCombatReduction;
            HasUnresolvedThreats = hasUnresolvedThreats;
            IsConditionalOnCurrentStatus = isConditionalOnCurrentStatus;
            QualificationNote = qualificationNote ?? string.Empty;
            FormattedCardText = formattedCardText ?? string.Empty;
            FullCardText = fullCardText ?? FormattedCardText;
        }
    }

    /// <summary>
    /// Atomic, immutable cache for landing-tile threat evaluations.
    /// Supports both a zero-allocation semantic-revision fast path (for steady <c>LateUpdate</c> frames)
    /// and canonical input-signature invalidation. Publishes cache state ONLY after evaluation succeeds.
    /// </summary>
    public sealed class LandingThreatCache
    {
        private static readonly IReadOnlyList<LandingTileThreatSummary> EmptyResult = Array.Empty<LandingTileThreatSummary>();

        private BoardGraph _lastBoard;
        private string _lastSignature;
        private bool _hasSemanticKey;
        private long _lastSemanticRevision;
        private long _lastLocalPlayerId;
        private int _lastLayoutGen;
        private int _lastMaxDisplayEntries;
        private bool _lastThreatRosterIncomplete;
        private int[] _lastCandidates = Array.Empty<int>();
        private IReadOnlyList<LandingTileThreatSummary> _cachedResults = EmptyResult;

        public void Clear()
        {
            _lastBoard = null;
            _lastSignature = null;
            _hasSemanticKey = false;
            _lastSemanticRevision = 0;
            _lastLocalPlayerId = 0;
            _lastLayoutGen = 0;
            _lastMaxDisplayEntries = 0;
            _lastThreatRosterIncomplete = false;
            _lastCandidates = Array.Empty<int>();
            _cachedResults = EmptyResult;
        }

        public IReadOnlyList<LandingTileThreatSummary> GetOrCompute(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            IReadOnlyList<int> candidateLandIds,
            int layoutGen,
            int maxDisplayEntries = LandingThreatPredictor.DefaultMaxDisplayEntries,
            bool threatRosterIncomplete = false)
        {
            if (board == null || candidateLandIds == null || candidateLandIds.Count == 0 || localPlayerId == 0)
            {
                Clear();
                return EmptyResult;
            }

            string sig = LandingThreatPredictor.ComputeInputSignature(
                monsters, players, localPlayerId, candidateLandIds, layoutGen, maxDisplayEntries, threatRosterIncomplete);
            if (ReferenceEquals(_lastBoard, board) && string.Equals(_lastSignature, sig, StringComparison.Ordinal))
            {
                return _cachedResults;
            }

            // Compute into local FIRST so an exception never publishes a new key with stale results (D1-L3).
            var computed = LandingThreatPredictor.EvaluateCandidates(
                board, monsters, players, localPlayerId, candidateLandIds, maxDisplayEntries, threatRosterIncomplete);
            var frozen = new ReadOnlyCollection<LandingTileThreatSummary>(computed);

            _lastBoard = board;
            _lastSignature = sig;
            _hasSemanticKey = false;
            _cachedResults = frozen;
            return _cachedResults;
        }

        /// <summary>
        /// Zero-allocation-on-hit fast path keyed by a snapshot-scoped semantic revision plus the active
        /// candidate tile list. Falls back to canonical signature verification when the revision changes.
        /// </summary>
        public IReadOnlyList<LandingTileThreatSummary> GetOrComputeWithRevision(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            IReadOnlyList<int> candidateLandIds,
            int layoutGen,
            long semanticRevision,
            int maxDisplayEntries = LandingThreatPredictor.DefaultMaxDisplayEntries,
            bool threatRosterIncomplete = false)
        {
            if (board == null || candidateLandIds == null || candidateLandIds.Count == 0 || localPlayerId == 0)
            {
                Clear();
                return EmptyResult;
            }

            if (_hasSemanticKey &&
                ReferenceEquals(_lastBoard, board) &&
                _lastSemanticRevision == semanticRevision &&
                _lastLocalPlayerId == localPlayerId &&
                _lastLayoutGen == layoutGen &&
                _lastMaxDisplayEntries == maxDisplayEntries &&
                _lastThreatRosterIncomplete == threatRosterIncomplete &&
                SameCandidateList(_lastCandidates, candidateLandIds))
            {
                return _cachedResults;
            }

            string sig = LandingThreatPredictor.ComputeInputSignature(
                monsters, players, localPlayerId, candidateLandIds, layoutGen, maxDisplayEntries, threatRosterIncomplete);
            if (ReferenceEquals(_lastBoard, board) && string.Equals(_lastSignature, sig, StringComparison.Ordinal))
            {
                // Complete candidate copy BEFORE mutating any cache field so an exception never publishes a partial key (D2-L1).
                var adoptedCandidates = CopyCandidates(candidateLandIds);
                _hasSemanticKey = true;
                _lastSemanticRevision = semanticRevision;
                _lastLocalPlayerId = localPlayerId;
                _lastLayoutGen = layoutGen;
                _lastMaxDisplayEntries = maxDisplayEntries;
                _lastThreatRosterIncomplete = threatRosterIncomplete;
                _lastCandidates = adoptedCandidates;
                return _cachedResults;
            }

            var computed = LandingThreatPredictor.EvaluateCandidates(
                board, monsters, players, localPlayerId, candidateLandIds, maxDisplayEntries, threatRosterIncomplete);
            var frozen = new ReadOnlyCollection<LandingTileThreatSummary>(computed);
            var candCopy = CopyCandidates(candidateLandIds);

            _lastBoard = board;
            _lastSignature = sig;
            _hasSemanticKey = true;
            _lastSemanticRevision = semanticRevision;
            _lastLocalPlayerId = localPlayerId;
            _lastLayoutGen = layoutGen;
            _lastMaxDisplayEntries = maxDisplayEntries;
            _lastThreatRosterIncomplete = threatRosterIncomplete;
            _lastCandidates = candCopy;
            _cachedResults = frozen;
            return _cachedResults;
        }

        private static bool SameCandidateList(int[] cached, IReadOnlyList<int> incoming)
        {
            if (cached == null || incoming == null || cached.Length != incoming.Count) return false;
            for (int i = 0; i < cached.Length; i++)
            {
                if (cached[i] != incoming[i]) return false;
            }
            return true;
        }

        private static int[] CopyCandidates(IReadOnlyList<int> list)
        {
            var copy = new int[list.Count];
            for (int i = 0; i < list.Count; i++) copy[i] = list[i];
            return copy;
        }
    }
}
