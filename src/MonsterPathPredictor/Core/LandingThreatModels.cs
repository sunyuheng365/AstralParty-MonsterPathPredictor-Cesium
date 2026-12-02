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

    public enum LandingCandidateKind
    {
        Terminal = 0,
        OptionalFillingStation = 1,
        OptionalOwnBorn = 2,
        ForcedRoadblock = 3,
        CurrentStopPrompt = 4
    }

    [Flags]
    public enum TileStopFlags
    {
        None = 0,
        OptionalFillingStation = 1,
        BornTile = 2,
        ForcedRoadblock = 4
    }

    public enum ActiveMovePromptKind
    {
        None = 0,
        Move = 1,
        StopOrContinue = 2
    }

    /// <summary>
    /// Protocol-bound active movement choice prompt captured from <c>PredictActionS2C</c> (<c>5027</c> Move / <c>5077</c> StopOrContinue).
    /// </summary>
    public readonly struct ActiveMovePrompt : IEquatable<ActiveMovePrompt>
    {
        public long ActorPlayerId { get; }
        public ActiveMovePromptKind Kind { get; }
        public long ActionSn { get; }
        public bool ForceDir { get; }
        public long EventSeq { get; }
        public int LayoutGeneration { get; }

        public bool IsActive => ActorPlayerId > 0 && Kind != ActiveMovePromptKind.None;

        public ActiveMovePrompt(
            long actorPlayerId,
            ActiveMovePromptKind kind,
            long actionSn,
            bool forceDir,
            long eventSeq,
            int layoutGeneration)
        {
            ActorPlayerId = actorPlayerId;
            Kind = kind;
            ActionSn = actionSn;
            ForceDir = forceDir;
            EventSeq = eventSeq;
            LayoutGeneration = layoutGeneration;
        }

        public bool Equals(ActiveMovePrompt other)
            => ActorPlayerId == other.ActorPlayerId &&
               Kind == other.Kind &&
               ActionSn == other.ActionSn &&
               ForceDir == other.ForceDir &&
               EventSeq == other.EventSeq &&
               LayoutGeneration == other.LayoutGeneration;

        public override bool Equals(object obj) => obj is ActiveMovePrompt other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = ActorPlayerId.GetHashCode();
                h = (h * 397) ^ (int)Kind;
                h = (h * 397) ^ ActionSn.GetHashCode();
                h = (h * 397) ^ (ForceDir ? 1 : 0);
                h = (h * 397) ^ EventSeq.GetHashCode();
                h = (h * 397) ^ LayoutGeneration;
                return h;
            }
        }
    }

    /// <summary>
    /// Identifies a selectable or intermediate special-stop landing tile along the active player's movement preview.
    /// </summary>
    public readonly struct LandingCandidateSpec : IEquatable<LandingCandidateSpec>
    {
        public int LandId { get; }
        public LandingCandidateKind Kind { get; }

        public LandingCandidateSpec(int landId, LandingCandidateKind kind = LandingCandidateKind.Terminal)
        {
            LandId = landId;
            Kind = kind;
        }

        public static string FormatTag(LandingCandidateKind kind)
        {
            switch (kind)
            {
                case LandingCandidateKind.OptionalFillingStation: return "【保障点】";
                case LandingCandidateKind.OptionalOwnBorn: return "【起始点】";
                case LandingCandidateKind.ForcedRoadblock: return "【路障强停】";
                case LandingCandidateKind.CurrentStopPrompt: return "【停留当前格】";
                default: return string.Empty;
            }
        }

        public static string FormatCompactTag(LandingCandidateKind kind)
        {
            switch (kind)
            {
                case LandingCandidateKind.OptionalFillingStation: return "保障点";
                case LandingCandidateKind.OptionalOwnBorn: return "起始点";
                case LandingCandidateKind.ForcedRoadblock: return "路障";
                case LandingCandidateKind.CurrentStopPrompt: return "停留";
                default: return string.Empty;
            }
        }

        public bool Equals(LandingCandidateSpec other) => LandId == other.LandId && Kind == other.Kind;
        public override bool Equals(object obj) => obj is LandingCandidateSpec other && Equals(other);
        public override int GetHashCode() => unchecked((LandId * 397) ^ (int)Kind);
    }

    /// <summary>
    /// Optional evaluation context supplying room difficulty, teammate-actor metadata, and per-tile stop kinds.
    /// </summary>
    public sealed class LandingEvaluationContext
    {
        /// <summary>
        /// Match difficulty (<c>Room.Difficulty</c>: 0=难度1 .. 4=难度5; -1 = unknown).
        /// </summary>
        public int Difficulty { get; set; } = -1;
        public bool IsTeammateActor { get; set; }
        public string ActorDisplayLabel { get; set; } = string.Empty;
        public IReadOnlyList<LandingCandidateSpec> CandidateSpecs { get; set; }
        public IReadOnlyDictionary<int, TileStopFlags> TileStops { get; set; }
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
        public string SkillProvenanceNote { get; }
        public bool EvaluatesAfterCraneTeleport { get; }
        public IReadOnlyList<LandingThreatDistanceBreakdown> DistanceBreakdowns { get; }

        /// <summary>Binary-compatible v1.1.6 constructor forwarding overload (R2-M17).</summary>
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
            double minAttackProbabilityAcrossReachableStates,
            bool hasEarlierCombatReduction,
            string reductionConditionTeammatesLabel,
            bool baselineIsExactCertain,
            double minAttackLogProbabilityAcrossReachableStates,
            bool minAcrossReachableHasPositiveSupport,
            bool minAcrossReachableIsExactCertain,
            bool hasUnresolvedCombatState,
            string unresolvedStateNote)
            : this(
                monsterId, monsterName, actionOrderRank, distanceSteps, pathProbability, rollReachProbability,
                attackProbability, logAttackProbability, hasPositiveSupport, isExactCertain, hasEarlierStackedDefender,
                diceMode, netMoveModifier, distanceBreakdowns, minAttackProbabilityAcrossReachableStates,
                hasEarlierCombatReduction, reductionConditionTeammatesLabel, baselineIsExactCertain,
                minAttackLogProbabilityAcrossReachableStates, minAcrossReachableHasPositiveSupport,
                minAcrossReachableIsExactCertain, hasUnresolvedCombatState, unresolvedStateNote,
                skillProvenanceNote: null, evaluatesAfterCraneTeleport: false)
        {
        }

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
            string unresolvedStateNote = null,
            string skillProvenanceNote = null,
            bool evaluatesAfterCraneTeleport = false)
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
            SkillProvenanceNote = skillProvenanceNote ?? string.Empty;
            EvaluatesAfterCraneTeleport = evaluatesAfterCraneTeleport;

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
        public string SkillProvenanceNote { get; }
        public IReadOnlyList<LandingThreatDistanceBreakdown> DistanceBreakdowns { get; }

        /// <summary>Binary-compatible v1.1.6 constructor forwarding overload (R2-M17).</summary>
        public LandingConditionalThreatEntry(
            long monsterId,
            string monsterName,
            int actionOrderRank,
            int distanceSteps,
            double attackProbability,
            bool hasPositiveSupport,
            bool isExactCertain,
            string blockingTeammatesLabel,
            double logAttackProbability,
            bool hasEarlierStackedDefender,
            IReadOnlyList<LandingThreatDistanceBreakdown> distanceBreakdowns)
            : this(
                monsterId, monsterName, actionOrderRank, distanceSteps, attackProbability,
                hasPositiveSupport, isExactCertain, blockingTeammatesLabel, logAttackProbability,
                hasEarlierStackedDefender, distanceBreakdowns, skillProvenanceNote: null)
        {
        }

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
            IReadOnlyList<LandingThreatDistanceBreakdown> distanceBreakdowns = null,
            string skillProvenanceNote = null)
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
            SkillProvenanceNote = skillProvenanceNote ?? string.Empty;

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
        public LandingCandidateKind CandidateKind { get; }
        public bool IsTeammateActor { get; }
        public string ActorDisplayLabel { get; }
        public bool WillBeTeleportedByCrane { get; }
        public bool CraneTeleportUncertain { get; }
        public bool CraneTeleportLethalRisk { get; }
        public bool CraneTeleportLethalCertain { get; }
        public string CraneTeleportNote { get; }

        public bool IsSafe =>
            !HasAnyPositiveSupport &&
            !HasConditionalTeammateKoRisk &&
            !HasUnresolvedThreats &&
            !WillBeTeleportedByCrane &&
            !CraneTeleportUncertain;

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
                    if (effProb >= 0.80 || CraneTeleportLethalRisk) return LandingThreatSeverity.High;
                    if (effProb >= 0.40 || WillBeTeleportedByCrane) return LandingThreatSeverity.Medium;
                    return LandingThreatSeverity.Low;
                }
                if (CraneTeleportLethalRisk)
                {
                    // R1-M15: Preserve lethal risk elevation even when the crane cast itself is uncertain!
                    return LandingThreatSeverity.High;
                }
                if (WillBeTeleportedByCrane)
                {
                    return LandingThreatSeverity.Medium;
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
                if (HasUnresolvedThreats || CraneTeleportUncertain) return LandingThreatSeverity.Uncertain;
                return LandingThreatSeverity.Safe;
            }
        }

        /// <summary>Binary-compatible v1.1.6 constructor forwarding overload (R2-M17).</summary>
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
            bool hasEarlierCombatReduction,
            string fullCardText,
            double minAnyAttackProbability,
            bool minAnyAttackHasPositiveSupport,
            bool baselineAnyAttackIsExactCertain)
            : this(
                candidateLandId, entries, conditionalThreats, anyAttackProbability, hasAnyPositiveSupport,
                isAnyAttackExactCertain, hasEarlierStackedDefender, hasUnresolvedThreats, isConditionalOnCurrentStatus,
                qualificationNote, formattedCardText, hasEarlierCombatReduction, fullCardText, minAnyAttackProbability,
                minAnyAttackHasPositiveSupport, baselineAnyAttackIsExactCertain,
                candidateKind: LandingCandidateKind.Terminal, isTeammateActor: false, actorDisplayLabel: null,
                willBeTeleportedByCrane: false, craneTeleportUncertain: false, craneTeleportLethalRisk: false,
                craneTeleportNote: null, craneTeleportLethalCertain: false)
        {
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
            bool baselineAnyAttackIsExactCertain = false,
            LandingCandidateKind candidateKind = LandingCandidateKind.Terminal,
            bool isTeammateActor = false,
            string actorDisplayLabel = null,
            bool willBeTeleportedByCrane = false,
            bool craneTeleportUncertain = false,
            bool craneTeleportLethalRisk = false,
            string craneTeleportNote = null,
            bool craneTeleportLethalCertain = false)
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
            CandidateKind = candidateKind;
            IsTeammateActor = isTeammateActor;
            ActorDisplayLabel = actorDisplayLabel ?? string.Empty;
            WillBeTeleportedByCrane = willBeTeleportedByCrane;
            CraneTeleportUncertain = craneTeleportUncertain;
            CraneTeleportLethalRisk = craneTeleportLethalRisk;
            CraneTeleportLethalCertain = craneTeleportLethalCertain && willBeTeleportedByCrane;
            CraneTeleportNote = craneTeleportNote ?? string.Empty;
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
        private int _lastDifficulty = -1;
        private bool _lastIsTeammateActor;
        private string _lastActorDisplayLabel = string.Empty;
        private LandingCandidateSpec[] _lastCandidateSpecs = Array.Empty<LandingCandidateSpec>();
        private int[] _lastBornTileIds = Array.Empty<int>();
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
            _lastDifficulty = -1;
            _lastIsTeammateActor = false;
            _lastActorDisplayLabel = string.Empty;
            _lastCandidateSpecs = Array.Empty<LandingCandidateSpec>();
            _lastBornTileIds = Array.Empty<int>();
            _cachedResults = EmptyResult;
        }

        /// <summary>Binary-compatible v1.1.6 forwarding overload (R1-L5).</summary>
        public IReadOnlyList<LandingTileThreatSummary> GetOrCompute(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            IReadOnlyList<int> candidateLandIds,
            int layoutGen,
            int maxDisplayEntries,
            bool threatRosterIncomplete)
        {
            return GetOrCompute(
                board, monsters, players, localPlayerId, candidateLandIds, layoutGen,
                maxDisplayEntries, threatRosterIncomplete, context: null);
        }

        public IReadOnlyList<LandingTileThreatSummary> GetOrCompute(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            IReadOnlyList<int> candidateLandIds,
            int layoutGen,
            int maxDisplayEntries = LandingThreatPredictor.DefaultMaxDisplayEntries,
            bool threatRosterIncomplete = false,
            LandingEvaluationContext context = null)
        {
            var specs = ResolveCandidateSpecs(candidateLandIds, context);
            if (board == null || specs.Count == 0 || localPlayerId == 0)
            {
                Clear();
                return EmptyResult;
            }

            string sig = LandingThreatPredictor.ComputeInputSignature(
                monsters, players, localPlayerId, candidateLandIds, layoutGen, maxDisplayEntries, threatRosterIncomplete, context);
            if (ReferenceEquals(_lastBoard, board) && string.Equals(_lastSignature, sig, StringComparison.Ordinal))
            {
                return _cachedResults;
            }

            // Compute into local FIRST so an exception never publishes a new key with stale results (D1-L3).
            var computed = LandingThreatPredictor.EvaluateCandidates(
                board, monsters, players, localPlayerId, candidateLandIds, maxDisplayEntries, threatRosterIncomplete, context);
            var frozen = new ReadOnlyCollection<LandingTileThreatSummary>(computed);

            _lastBoard = board;
            _lastSignature = sig;
            _hasSemanticKey = false;
            _cachedResults = frozen;
            return _cachedResults;
        }

        /// <summary>
        /// Zero-allocation-on-hit fast path keyed by a snapshot-scoped semantic revision plus the active
        /// candidate tile specs and evaluation context. Falls back to canonical signature verification when the revision changes.
        /// </summary>
        /// <summary>Binary-compatible v1.1.6 forwarding overload (R1-L5).</summary>
        public IReadOnlyList<LandingTileThreatSummary> GetOrComputeWithRevision(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            IReadOnlyList<int> candidateLandIds,
            int layoutGen,
            long semanticRevision,
            int maxDisplayEntries,
            bool threatRosterIncomplete)
        {
            return GetOrComputeWithRevision(
                board, monsters, players, localPlayerId, candidateLandIds, layoutGen, semanticRevision,
                maxDisplayEntries, threatRosterIncomplete, context: null);
        }

        public IReadOnlyList<LandingTileThreatSummary> GetOrComputeWithRevision(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            IReadOnlyList<int> candidateLandIds,
            int layoutGen,
            long semanticRevision,
            int maxDisplayEntries = LandingThreatPredictor.DefaultMaxDisplayEntries,
            bool threatRosterIncomplete = false,
            LandingEvaluationContext context = null)
        {
            var contextSpecs = context != null && context.CandidateSpecs != null && context.CandidateSpecs.Count > 0
                ? context.CandidateSpecs
                : null;
            int candidateCount = contextSpecs != null ? contextSpecs.Count : (candidateLandIds != null ? candidateLandIds.Count : 0);
            if (board == null || candidateCount == 0 || localPlayerId == 0)
            {
                Clear();
                return EmptyResult;
            }

            int diff = context != null ? context.Difficulty : -1;
            bool isTeammate = context != null && context.IsTeammateActor;
            string actorLabel = context != null ? (context.ActorDisplayLabel ?? string.Empty) : string.Empty;
            var tileStops = context != null ? context.TileStops : null;

            // R4-M2 + R4-L5: Zero-allocation fast-path hit check covering BOTH legacy candidate IDs AND context Born tiles!
            if (_hasSemanticKey &&
                ReferenceEquals(_lastBoard, board) &&
                _lastSemanticRevision == semanticRevision &&
                _lastLocalPlayerId == localPlayerId &&
                _lastLayoutGen == layoutGen &&
                _lastMaxDisplayEntries == maxDisplayEntries &&
                _lastThreatRosterIncomplete == threatRosterIncomplete &&
                _lastDifficulty == diff &&
                _lastIsTeammateActor == isTeammate &&
                string.Equals(_lastActorDisplayLabel, actorLabel, StringComparison.Ordinal) &&
                SameCandidateSpecsOrIds(_lastCandidateSpecs, contextSpecs, candidateLandIds) &&
                SameBornTileSet(_lastBornTileIds, tileStops))
            {
                return _cachedResults;
            }

            string sig = LandingThreatPredictor.ComputeInputSignature(
                monsters, players, localPlayerId, candidateLandIds, layoutGen, maxDisplayEntries, threatRosterIncomplete, context);
            if (ReferenceEquals(_lastBoard, board) && string.Equals(_lastSignature, sig, StringComparison.Ordinal))
            {
                // Complete candidate + Born copies BEFORE mutating any cache field so an exception never publishes a partial key (D2-L1).
                var adoptedSpecs = CopyCandidateSpecsOrIds(contextSpecs, candidateLandIds);
                var adoptedBorns = ExtractSortedBornTileIds(tileStops);
                _hasSemanticKey = true;
                _lastSemanticRevision = semanticRevision;
                _lastLocalPlayerId = localPlayerId;
                _lastLayoutGen = layoutGen;
                _lastMaxDisplayEntries = maxDisplayEntries;
                _lastThreatRosterIncomplete = threatRosterIncomplete;
                _lastDifficulty = diff;
                _lastIsTeammateActor = isTeammate;
                _lastActorDisplayLabel = actorLabel;
                _lastCandidateSpecs = adoptedSpecs;
                _lastBornTileIds = adoptedBorns;
                return _cachedResults;
            }

            var computed = LandingThreatPredictor.EvaluateCandidates(
                board, monsters, players, localPlayerId, candidateLandIds, maxDisplayEntries, threatRosterIncomplete, context);
            var frozen = new ReadOnlyCollection<LandingTileThreatSummary>(computed);
            var specCopy = CopyCandidateSpecsOrIds(contextSpecs, candidateLandIds);
            var bornCopy = ExtractSortedBornTileIds(tileStops);

            _lastBoard = board;
            _lastSignature = sig;
            _hasSemanticKey = true;
            _lastSemanticRevision = semanticRevision;
            _lastLocalPlayerId = localPlayerId;
            _lastLayoutGen = layoutGen;
            _lastMaxDisplayEntries = maxDisplayEntries;
            _lastThreatRosterIncomplete = threatRosterIncomplete;
            _lastDifficulty = diff;
            _lastIsTeammateActor = isTeammate;
            _lastActorDisplayLabel = actorLabel;
            _lastCandidateSpecs = specCopy;
            _lastBornTileIds = bornCopy;
            _cachedResults = frozen;
            return _cachedResults;
        }

        private static IReadOnlyList<LandingCandidateSpec> ResolveCandidateSpecs(
            IReadOnlyList<int> candidateLandIds,
            LandingEvaluationContext context)
        {
            if (context != null && context.CandidateSpecs != null && context.CandidateSpecs.Count > 0)
                return context.CandidateSpecs;
            if (candidateLandIds == null || candidateLandIds.Count == 0)
                return Array.Empty<LandingCandidateSpec>();
            var arr = new LandingCandidateSpec[candidateLandIds.Count];
            for (int i = 0; i < candidateLandIds.Count; i++)
                arr[i] = new LandingCandidateSpec(candidateLandIds[i], LandingCandidateKind.Terminal);
            return arr;
        }

        private static bool SameCandidateSpecsOrIds(
            LandingCandidateSpec[] cached,
            IReadOnlyList<LandingCandidateSpec> contextSpecs,
            IReadOnlyList<int> candidateLandIds)
        {
            if (cached == null) return false;
            if (contextSpecs != null)
            {
                if (cached.Length != contextSpecs.Count) return false;
                for (int i = 0; i < cached.Length; i++)
                {
                    if (!cached[i].Equals(contextSpecs[i])) return false;
                }
                return true;
            }
            if (candidateLandIds == null || cached.Length != candidateLandIds.Count) return false;
            for (int i = 0; i < cached.Length; i++)
            {
                if (cached[i].Kind != LandingCandidateKind.Terminal || cached[i].LandId != candidateLandIds[i])
                    return false;
            }
            return true;
        }

        private static LandingCandidateSpec[] CopyCandidateSpecsOrIds(
            IReadOnlyList<LandingCandidateSpec> contextSpecs,
            IReadOnlyList<int> candidateLandIds)
        {
            if (contextSpecs != null)
            {
                var copy = new LandingCandidateSpec[contextSpecs.Count];
                for (int i = 0; i < contextSpecs.Count; i++) copy[i] = contextSpecs[i];
                return copy;
            }
            if (candidateLandIds == null || candidateLandIds.Count == 0)
                return Array.Empty<LandingCandidateSpec>();
            var arr = new LandingCandidateSpec[candidateLandIds.Count];
            for (int i = 0; i < candidateLandIds.Count; i++)
                arr[i] = new LandingCandidateSpec(candidateLandIds[i], LandingCandidateKind.Terminal);
            return arr;
        }

        private static bool SameBornTileSet(int[] cachedSortedBornIds, IReadOnlyDictionary<int, TileStopFlags> tileStops)
        {
            int expectedCount = cachedSortedBornIds != null ? cachedSortedBornIds.Length : 0;
            if (tileStops == null || tileStops.Count == 0)
                return expectedCount == 0;

            int matchedCount = 0;
            if (tileStops is Dictionary<int, TileStopFlags> concreteDict)
            {
                foreach (var kv in concreteDict)
                {
                    if ((kv.Value & TileStopFlags.BornTile) == 0) continue;
                    if (!ContainsSortedInt(cachedSortedBornIds, kv.Key)) return false;
                    matchedCount++;
                }
            }
            else
            {
                foreach (var kv in tileStops)
                {
                    if ((kv.Value & TileStopFlags.BornTile) == 0) continue;
                    if (!ContainsSortedInt(cachedSortedBornIds, kv.Key)) return false;
                    matchedCount++;
                }
            }
            return matchedCount == expectedCount;
        }

        private static bool ContainsSortedInt(int[] sorted, int target)
        {
            if (sorted == null || sorted.Length == 0) return false;
            int lo = 0, hi = sorted.Length - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                int v = sorted[mid];
                if (v == target) return true;
                if (v < target) lo = mid + 1;
                else hi = mid - 1;
            }
            return false;
        }

        private static int[] ExtractSortedBornTileIds(IReadOnlyDictionary<int, TileStopFlags> tileStops)
        {
            if (tileStops == null || tileStops.Count == 0) return Array.Empty<int>();
            List<int> list = null;
            if (tileStops is Dictionary<int, TileStopFlags> concreteDict)
            {
                foreach (var kv in concreteDict)
                {
                    if ((kv.Value & TileStopFlags.BornTile) == 0) continue;
                    if (list == null) list = new List<int>(4);
                    list.Add(kv.Key);
                }
            }
            else
            {
                foreach (var kv in tileStops)
                {
                    if ((kv.Value & TileStopFlags.BornTile) == 0) continue;
                    if (list == null) list = new List<int>(4);
                    list.Add(kv.Key);
                }
            }
            if (list == null || list.Count == 0) return Array.Empty<int>();
            list.Sort();
            return list.ToArray();
        }
    }
}
