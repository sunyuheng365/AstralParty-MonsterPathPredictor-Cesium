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
            IReadOnlyList<LandingThreatDistanceBreakdown> distanceBreakdowns)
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
            IsExactCertain = isExactCertain;
            HasEarlierStackedDefender = hasEarlierStackedDefender;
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
    /// Immutable conditional follow-up threat that activates if an earlier-acting monster knocks out
    /// a teammate who would otherwise absorb or divert a later-acting monster.
    /// </summary>
    public sealed class LandingConditionalThreatEntry
    {
        public long MonsterId { get; }
        public string MonsterName { get; }
        public int ActionOrderRank { get; }
        public int DistanceSteps { get; }
        public double AttackProbability { get; }
        public bool HasPositiveSupport { get; }
        public bool IsExactCertain { get; }
        public string BlockingTeammatesLabel { get; }

        public LandingConditionalThreatEntry(
            long monsterId,
            string monsterName,
            int actionOrderRank,
            int distanceSteps,
            double attackProbability,
            bool hasPositiveSupport,
            bool isExactCertain,
            string blockingTeammatesLabel)
        {
            MonsterId = monsterId;
            MonsterName = monsterName ?? string.Empty;
            ActionOrderRank = actionOrderRank;
            DistanceSteps = distanceSteps;
            AttackProbability = attackProbability;
            HasPositiveSupport = hasPositiveSupport;
            IsExactCertain = isExactCertain;
            BlockingTeammatesLabel = blockingTeammatesLabel ?? string.Empty;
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
        public bool HasAnyPositiveSupport { get; }
        public bool IsAnyAttackExactCertain { get; }
        public bool HasEarlierStackedDefender { get; }
        public bool HasConditionalTeammateKoRisk => ConditionalThreats.Count > 0;
        public bool HasUnresolvedThreats { get; }
        public bool IsConditionalOnCurrentStatus { get; }
        public string QualificationNote { get; }
        public string FormattedCardText { get; }

        public bool IsSafe => !HasAnyPositiveSupport && !HasConditionalTeammateKoRisk && !HasUnresolvedThreats;

        public LandingThreatSeverity Severity
        {
            get
            {
                if (HasAnyPositiveSupport)
                {
                    if (IsAnyAttackExactCertain || AnyAttackProbability >= 0.80) return LandingThreatSeverity.High;
                    if (AnyAttackProbability >= 0.40) return LandingThreatSeverity.Medium;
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
            string formattedCardText)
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
            HasAnyPositiveSupport = hasAnyPositiveSupport;
            IsAnyAttackExactCertain = isAnyAttackExactCertain;
            HasEarlierStackedDefender = hasEarlierStackedDefender;
            HasUnresolvedThreats = hasUnresolvedThreats;
            IsConditionalOnCurrentStatus = isConditionalOnCurrentStatus;
            QualificationNote = qualificationNote ?? string.Empty;
            FormattedCardText = formattedCardText ?? string.Empty;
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
                // Semantic revision bumped for an irrelevant change (e.g. HP 9->8); adopt new revision without replanning!
                _hasSemanticKey = true;
                _lastSemanticRevision = semanticRevision;
                _lastLocalPlayerId = localPlayerId;
                _lastLayoutGen = layoutGen;
                _lastMaxDisplayEntries = maxDisplayEntries;
                _lastThreatRosterIncomplete = threatRosterIncomplete;
                _lastCandidates = CopyCandidates(candidateLandIds);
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
