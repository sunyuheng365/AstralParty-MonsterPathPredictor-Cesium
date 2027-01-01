using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace MonsterPathPredictor.Core
{
    internal enum ForcedCombatOutcome
    {
        None, PossibleBreak, CertainBreak, PossibleBypass, CertainBypass
    }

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
        CurrentStopPrompt = 4,
        ForcedReinforcedRoadblock = 5,
        ForcedGourdDrink = 6,
        ForcedImmortalBrew = 7
    }

    [Flags]
    public enum TileStopFlags
    {
        None = 0,
        OptionalFillingStation = 1,
        BornTile = 2,
        ForcedRoadblock = 4,
        ForcedReinforcedRoadblock = 8,
        ForcedGourdDrink = 16,
        ForcedImmortalBrew = 32,
        ForcedStopAnyMask = ForcedRoadblock | ForcedReinforcedRoadblock | ForcedGourdDrink | ForcedImmortalBrew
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
                case LandingCandidateKind.ForcedReinforcedRoadblock: return "【强化路障】";
                case LandingCandidateKind.ForcedGourdDrink: return "【葫芦饮】";
                case LandingCandidateKind.ForcedImmortalBrew: return "【仙酿】";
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
                case LandingCandidateKind.ForcedReinforcedRoadblock: return "强路";
                case LandingCandidateKind.ForcedGourdDrink: return "葫芦";
                case LandingCandidateKind.ForcedImmortalBrew: return "仙酿";
                case LandingCandidateKind.CurrentStopPrompt: return "停留";
                default: return string.Empty;
            }
        }

        public static bool IsForcedStopKind(LandingCandidateKind kind)
        {
            return kind == LandingCandidateKind.ForcedRoadblock ||
                   kind == LandingCandidateKind.ForcedReinforcedRoadblock ||
                   kind == LandingCandidateKind.ForcedGourdDrink ||
                   kind == LandingCandidateKind.ForcedImmortalBrew;
        }

        public static int GetBrewHealAmount(LandingCandidateKind kind)
        {
            if (kind == LandingCandidateKind.ForcedGourdDrink) return MonsterDiceModel.GourdDrinkHealAmount;
            if (kind == LandingCandidateKind.ForcedImmortalBrew) return MonsterDiceModel.ImmortalBrewHealAmount;
            return 0;
        }

        public static LandingCandidateKind SelectHighestForcedStopKind(TileStopFlags flags)
        {
            if ((flags & TileStopFlags.ForcedReinforcedRoadblock) != 0) return LandingCandidateKind.ForcedReinforcedRoadblock;
            if ((flags & TileStopFlags.ForcedRoadblock) != 0) return LandingCandidateKind.ForcedRoadblock;
            if ((flags & TileStopFlags.ForcedImmortalBrew) != 0) return LandingCandidateKind.ForcedImmortalBrew;
            if ((flags & TileStopFlags.ForcedGourdDrink) != 0) return LandingCandidateKind.ForcedGourdDrink;
            return LandingCandidateKind.Terminal;
        }

        public bool Equals(LandingCandidateSpec other) => LandId == other.LandId && Kind == other.Kind;
        public override bool Equals(object obj) => obj is LandingCandidateSpec other && Equals(other);
        public override int GetHashCode() => unchecked((LandId * 397) ^ (int)Kind);
    }

    /// <summary>
    /// Optional evaluation context supplying room difficulty, map ID, teammate-actor metadata, and per-tile stop kinds.
    /// </summary>
    public sealed class LandingEvaluationContext
    {
        internal const int LandTypeBorn = 1;
        internal const int LandTypeFillingStation = 2;
        internal const int LandTypePortal = 3;
        internal const int LandTypeBloodLoss = 17;
        internal const int LandTypeHeal = 20;
        internal const int OrdinaryLandingHealAmount = 2;
        internal const int BloodLossTileDamageAmount = 2;
        internal const int HeroIdBloodLossTile = -17;
        internal const int SkillIdBloodLossTile = -17;

        /// <summary>
        /// Match difficulty (<c>Room.Difficulty</c>: 0=难度1 .. 4=难度5; -1 = unknown).
        /// </summary>
        public int Difficulty { get; set; } = -1;
        /// <summary>Active map ID (e.g. 82016, 82017; -1 = unknown).</summary>
        public int MapId { get; set; } = -1;
        public bool IsTeammateActor { get; set; }
        public string ActorDisplayLabel { get; set; } = string.Empty;
        public IReadOnlyList<LandingCandidateSpec> CandidateSpecs { get; set; }
        public IReadOnlyDictionary<int, TileStopFlags> TileStops { get; set; }
        /// <summary>R6-H6 / R6-H7: Optional authoritative per-tile <c>LandType</c> integer codes (1=Born, 2=FillingStation, 3=Portal, 17=BloodLoss, 20=Heal).</summary>
        internal IReadOnlyDictionary<int, int> TileLandTypes { get; set; }
        /// <summary>R6-H1: Optional exact stacked Gourd/Brew heal totals per tile (summing all stacked 1301204/+2 and 1301206/+3 buffs).</summary>
        internal IReadOnlyDictionary<int, int> TileBrewHealTotals { get; set; }
        /// <summary>v1.4.0: Suppresses landing-only tile effects (heal/portal/BloodLoss/brew) when evaluating a player's idle standing position.</summary>
        internal bool SuppressLandingTileEffects { get; set; }
        /// <summary>v1.4.4: Preserves roster-incompleteness signals to downgrade otherwise-Safe results to Uncertain (used by Assault Gate risk badges).</summary>
        internal bool PreserveRosterIncompleteness { get; set; }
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
        internal int SourceMonsterIndex { get; set; } = -1;
        /// <summary>Optional non-pursuit combat label (e.g. "远程挑战" for 107701 or "戒严·远程挑战" for 101812).</summary>
        internal string CustomActionLabel { get; set; }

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
        internal int SourceMonsterIndex { get; set; } = -1;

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
    /// Immutable direct-damage skill or pass-through hazard entry for one upcoming monster on a candidate landing tile.
    /// </summary>
    public sealed class LandingDirectDamageEntry
    {
        public long MonsterId { get; }
        public string MonsterName { get; }
        public int HeroId { get; }
        public int SkillId { get; }
        public int ActionOrderRank { get; }
        public int DistanceSteps { get; }
        public int MinDamage { get; }
        public int MaxDamage { get; }
        public double HitProbability { get; }
        public double HitProbabilityMin { get; }
        public double HitProbabilityMax { get; }
        public bool HasExactHitProbability { get; }
        public bool HasUnresolvedUpperBound { get; }
        public bool IsCertain { get; }
        public bool IsUncertain { get; }
        public bool IsPassThrough { get; }
        public bool AppliesAttentionMark { get; }
        public bool IsUnconditionalLowHpGawu { get; }
        public bool TeleportsToBorn { get; }
        public string ConditionNote { get; }

        public LandingDirectDamageEntry(
            long monsterId,
            string monsterName,
            int heroId,
            int skillId,
            int actionOrderRank,
            int distanceSteps,
            int minDamage,
            int maxDamage,
            double hitProbability,
            bool isCertain,
            bool isUncertain,
            bool isPassThrough = false,
            bool appliesAttentionMark = false,
            bool isUnconditionalLowHpGawu = false,
            bool teleportsToBorn = false,
            string conditionNote = null)
            : this(
                monsterId, monsterName, heroId, skillId, actionOrderRank, distanceSteps,
                minDamage, maxDamage, hitProbability,
                hitProbabilityMin: isUncertain ? 0.0 : hitProbability,
                hitProbabilityMax: hitProbability,
                hasExactHitProbability: !isUncertain,
                hasUnresolvedUpperBound: false,
                isCertain: isCertain,
                isUncertain: isUncertain,
                isPassThrough: isPassThrough,
                appliesAttentionMark: appliesAttentionMark,
                isUnconditionalLowHpGawu: isUnconditionalLowHpGawu,
                teleportsToBorn: teleportsToBorn,
                conditionNote: conditionNote)
        {
        }

        public LandingDirectDamageEntry(
            long monsterId,
            string monsterName,
            int heroId,
            int skillId,
            int actionOrderRank,
            int distanceSteps,
            int minDamage,
            int maxDamage,
            double hitProbability,
            double hitProbabilityMin,
            double hitProbabilityMax,
            bool hasExactHitProbability,
            bool hasUnresolvedUpperBound,
            bool isCertain,
            bool isUncertain,
            bool isPassThrough = false,
            bool appliesAttentionMark = false,
            bool isUnconditionalLowHpGawu = false,
            bool teleportsToBorn = false,
            string conditionNote = null)
        {
            MonsterId = monsterId;
            MonsterName = monsterName ?? string.Empty;
            HeroId = heroId;
            SkillId = skillId;
            ActionOrderRank = actionOrderRank;
            DistanceSteps = distanceSteps;
            MinDamage = minDamage < 0 ? 0 : minDamage;
            MaxDamage = maxDamage < MinDamage ? MinDamage : maxDamage;
            double pMin = hitProbabilityMin < 0.0 ? 0.0 : (hitProbabilityMin > 1.0 ? 1.0 : hitProbabilityMin);
            double pMax = hitProbabilityMax < pMin ? pMin : (hitProbabilityMax > 1.0 ? 1.0 : hitProbabilityMax);
            HitProbabilityMin = pMin;
            HitProbabilityMax = pMax;
            HitProbability = hitProbability < 0.0 ? 0.0 : (hitProbability > 1.0 ? 1.0 : hitProbability);
            // Re-review #10 (#3): Preserve exact hit probability when only damage is uncertain (e.g. Whetstone 1~2伤 (50.00%)).
            HasExactHitProbability = hasExactHitProbability && Math.Abs(pMax - pMin) <= 1e-12;
            HasUnresolvedUpperBound = hasUnresolvedUpperBound;
            IsCertain = isCertain && !isUncertain;
            IsUncertain = isUncertain;
            IsPassThrough = isPassThrough;
            AppliesAttentionMark = appliesAttentionMark;
            IsUnconditionalLowHpGawu = isUnconditionalLowHpGawu;
            TeleportsToBorn = teleportsToBorn;
            ConditionNote = conditionNote ?? string.Empty;
        }

        /// <summary>Internal ordered-monster index used to merge unkeyed MonsterId==0 entries cleanly across Born destinations (V13-R1-M7).</summary>
        internal int SourceMonsterIndex { get; set; } = -1;

        private long? _minDamageLong;
        /// <summary>Exact unclamped 64-bit per-hit minimum damage before 32-bit clamping (falls back to MinDamage).</summary>
        internal long MinDamageLong
        {
            get => _minDamageLong ?? MinDamage;
            set => _minDamageLong = value < 0L ? 0L : value;
        }

        private bool? _teleportsToBornCertain;
        /// <summary>True only when EVERY feasible history/exit exiles the actor to Born (independent of damage certainty).</summary>
        internal bool TeleportsToBornCertain
        {
            get => _teleportsToBornCertain ?? (TeleportsToBorn && IsCertain && !IsUncertain);
            set => _teleportsToBornCertain = TeleportsToBorn && value;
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
        public IReadOnlyList<LandingDirectDamageEntry> DirectDamageEntries { get; }
        public int TotalDirectDamageMin { get; }
        public int TotalDirectDamageMax { get; }
        public bool HasAnyDirectDamage { get; }
        public bool HasCertainDirectDamage { get; }
        public bool HasUncertainDirectDamage { get; }
        public bool DirectDamageLethalRisk { get; }
        public bool DirectDamageLethalCertain { get; }
        public double AnyAttackProbability { get; }
        /// <summary>
        /// Optional per-destination merged expected-attack bounds (A04) used when merging mutually exclusive
        /// unknown-Born destinations so expected attacks never sum mutually exclusive per-monster maxima.
        /// </summary>
        internal double? ExpectedAttackCountMinOverride { get; set; }
        internal double? ExpectedAttackCountMaxOverride { get; set; }

        private double ComputeEntriesExpectedAttackCount()
        {
            double sum = 0.0;
            for (int i = 0; i < Entries.Count; i++)
            {
                double p = Entries[i].AttackProbability;
                if (p > 0.0 && !double.IsNaN(p) && !double.IsInfinity(p)) sum += p;
            }
            return sum;
        }

        /// <summary>Minimum expected movement-combat attacks across feasible unknown-destination worlds (equals ExpectedAttackCount on fixed/weighted destinations).</summary>
        public double ExpectedAttackCountMin => ExpectedAttackCountMinOverride ?? ComputeEntriesExpectedAttackCount();

        /// <summary>v1.4.0: Expected number of movement-combat attacks on this tile (exact sum of per-monster attack probabilities by linearity of expectation; bounded by per-destination merge on unknown destinations).</summary>
        public double ExpectedAttackCount => ExpectedAttackCountMaxOverride ?? ComputeEntriesExpectedAttackCount();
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
        internal ForcedCombatOutcome ForcedCombat { get; set; }
        public string FormattedCardText { get; }
        /// <summary>Cached unlimited-entry card text reused by the overlay renderer without reformatting per frame (Structural Opt #3).</summary>
        public string FullCardText { get; }
        /// <summary>Lazy zero-alloc expanded risk/safe display text cached on this immutable summary (A17).</summary>
        internal string CachedRiskCardText;
        internal bool CachedRiskCardHasTitle;
        internal bool HasCachedRiskCard;
        internal string CachedRiskCardTextHideDd;
        internal bool CachedRiskCardHasTitleHideDd;
        internal bool HasCachedRiskCardHideDd;
        internal string CachedQuietSafeText;
        public LandingCandidateKind CandidateKind { get; }
        public bool IsTeammateActor { get; }
        public string ActorDisplayLabel { get; }
        public bool WillBeTeleportedByCrane { get; }
        public bool CraneTeleportUncertain { get; }
        public bool CraneTeleportLethalRisk { get; }
        public bool CraneTeleportLethalCertain { get; }
        public string CraneTeleportNote { get; }
        internal int CraneJointMinDamage { get; set; } = -1;
        internal int CraneJointMaxDamage { get; set; } = -1;
        internal long? TotalDirectDamageMinLong { get; set; }
        internal long? CraneJointMinDamageLong { get; set; }
        internal long EffectiveTotalDirectDamageMinLong => TotalDirectDamageMinLong ?? TotalDirectDamageMin;
        internal long EffectiveCraneJointMinDamageLong => CraneJointMinDamageLong ?? CraneJointMinDamage;
        internal string CraneJointCasterLabel { get; set; }
        internal bool HasReachableUnplacedCombatant { get; set; }
        internal string ReachableUnplacedCombatantLabel { get; set; }
        internal bool HasOtherUnresolvedThreats { get; set; }
        internal bool IsPortalLanding { get; set; }
        internal double CraneTeleportProbability { get; set; } = -1.0;
        internal bool ActorExileCertain { get; set; }
        internal int? EffectiveActorMaxLandingHeal { get; set; }
        internal IReadOnlyList<LandingTileThreatSummary> PortalExitSummaries { get; set; }

        public bool IsSafe =>
            !HasAnyPositiveSupport &&
            !HasConditionalTeammateKoRisk &&
            !HasUnresolvedThreats &&
            !WillBeTeleportedByCrane &&
            !CraneTeleportUncertain &&
            !HasAnyDirectDamage &&
            !HasUncertainDirectDamage;

        internal static int SeverityRank(LandingThreatSeverity sev)
        {
            switch (sev)
            {
                case LandingThreatSeverity.High: return 4;
                case LandingThreatSeverity.Medium: return 3;
                case LandingThreatSeverity.Low: return 2;
                case LandingThreatSeverity.Uncertain: return 1;
                default: return 0;
            }
        }

        private static LandingThreatSeverity MaxSeverity(LandingThreatSeverity a, LandingThreatSeverity b)
            => SeverityRank(a) >= SeverityRank(b) ? a : b;

        public LandingThreatSeverity Severity
        {
            get
            {
                // R3-M4: Evaluate movement-combat, direct-damage/Crane, conditional-KO, and unresolved severities
                // independently and return the maximum so adding a movement threat NEVER lowers guaranteed 4+ direct damage!
                LandingThreatSeverity best = LandingThreatSeverity.Safe;
                bool anyLethalRisk = CraneTeleportLethalRisk || DirectDamageLethalRisk;

                if (HasAnyPositiveSupport && (Entries.Count > 0 || AnyAttackProbability > 0.0))
                {
                    if (IsAnyAttackExactCertain || anyLethalRisk)
                    {
                        best = MaxSeverity(best, LandingThreatSeverity.High);
                    }
                    else
                    {
                        // D3-H7 / D4-H7 / D4-H8: When earlier-combat KO, stacked-defender counter-kill, or
                        // unresolved attacker state can eliminate the hit (MinAnyAttackProbability == 0),
                        // reflect the conditional/upper-bound nature consistently across card, badge, and severity.
                        bool canDropToZero = MinAnyAttackProbability <= 0.0 && !MinAnyAttackHasPositiveSupport &&
                                             (HasEarlierCombatReduction || HasEarlierStackedDefender || HasUnresolvedThreats);
                        double effProb = canDropToZero ? AnyAttackProbability * 0.75 : AnyAttackProbability;
                        if (effProb >= 0.80) best = MaxSeverity(best, LandingThreatSeverity.High);
                        else if (effProb >= 0.40 || HasReachableUnplacedCombatant) best = MaxSeverity(best, LandingThreatSeverity.Medium);
                        else best = MaxSeverity(best, LandingThreatSeverity.Low);
                    }
                }
                if (anyLethalRisk)
                {
                    // R1-M15: Preserve lethal risk elevation even when the cast itself is uncertain!
                    best = MaxSeverity(best, LandingThreatSeverity.High);
                }
                if (WillBeTeleportedByCrane || HasCertainDirectDamage)
                {
                    best = MaxSeverity(best, (TotalDirectDamageMax >= 4 && HasCertainDirectDamage)
                        ? LandingThreatSeverity.High
                        : LandingThreatSeverity.Medium);
                }
                else if (HasAnyDirectDamage)
                {
                    double maxDdProb = 0.0;
                    for (int i = 0; i < DirectDamageEntries.Count; i++)
                    {
                        var de = DirectDamageEntries[i];
                        if (de.MaxDamage <= 0 && !de.TeleportsToBorn && !de.AppliesAttentionMark) continue;
                        if (de.HitProbability > maxDdProb)
                            maxDdProb = de.HitProbability;
                    }
                    best = MaxSeverity(best, maxDdProb >= 0.80 ? LandingThreatSeverity.Medium : LandingThreatSeverity.Low);
                }
                if (HasConditionalTeammateKoRisk)
                {
                    double maxCond = 0.0;
                    for (int i = 0; i < ConditionalThreats.Count; i++)
                    {
                        if (ConditionalThreats[i].AttackProbability > maxCond)
                            maxCond = ConditionalThreats[i].AttackProbability;
                    }
                    best = MaxSeverity(best, (maxCond >= 0.80 || HasReachableUnplacedCombatant) ? LandingThreatSeverity.Medium : LandingThreatSeverity.Low);
                }
                if (HasUnresolvedThreats || CraneTeleportUncertain || HasUncertainDirectDamage)
                {
                    best = MaxSeverity(best, LandingThreatSeverity.Uncertain);
                }
                return best;
            }
        }

        internal LandingTileThreatSummary WithSafeDowngradedToUncertain(
            int maxDisplayEntries = LandingThreatPredictor.DefaultMaxDisplayEntries)
        {
            if (HasUnresolvedThreats || Severity != LandingThreatSeverity.Safe)
                return this;
            return WithUnresolvedQualification(maxDisplayEntries, "待定（怪物快照未完整）");
        }

        internal LandingTileThreatSummary WithUnresolvedQualification(
            int maxDisplayEntries = LandingThreatPredictor.DefaultMaxDisplayEntries,
            string reasonNote = null)
        {
            string note = !string.IsNullOrEmpty(QualificationNote)
                ? QualificationNote
                : (!string.IsNullOrEmpty(reasonNote)
                    ? reasonNote
                    : (Severity == LandingThreatSeverity.Safe ? "待定（怪物快照未完整）" : "仅含已知状态，实际风险待确认"));
            if (ForcedCombat != ForcedCombatOutcome.None && !string.IsNullOrEmpty(reasonNote) &&
                !note.Contains(reasonNote))
                note += "；" + reasonNote;
            if (HasUnresolvedThreats && HasOtherUnresolvedThreats && !string.IsNullOrEmpty(QualificationNote) &&
                note == QualificationNote)
                return this;
            bool exactCertain = IsAnyAttackExactCertain && AnyAttackProbability >= 1.0 - 1e-12;
            var copy = new LandingTileThreatSummary(
                CandidateLandId,
                Entries,
                ConditionalThreats,
                AnyAttackProbability,
                HasAnyPositiveSupport,
                exactCertain,
                HasEarlierStackedDefender,
                hasUnresolvedThreats: true,
                IsConditionalOnCurrentStatus,
                note,
                FormattedCardText,
                HasEarlierCombatReduction,
                FullCardText,
                MinAnyAttackProbability,
                MinAnyAttackHasPositiveSupport,
                BaselineAnyAttackIsExactCertain,
                CandidateKind,
                IsTeammateActor,
                ActorDisplayLabel,
                WillBeTeleportedByCrane,
                CraneTeleportUncertain,
                CraneTeleportLethalRisk,
                CraneTeleportNote,
                CraneTeleportLethalCertain,
                DirectDamageEntries,
                TotalDirectDamageMin,
                TotalDirectDamageMax,
                HasAnyDirectDamage,
                HasCertainDirectDamage,
                HasUncertainDirectDamage,
                DirectDamageLethalRisk,
                DirectDamageLethalCertain)
            {
                CraneJointMinDamage = CraneJointMinDamage,
                CraneJointMaxDamage = CraneJointMaxDamage,
                TotalDirectDamageMinLong = TotalDirectDamageMinLong,
                CraneJointMinDamageLong = CraneJointMinDamageLong,
                CraneJointCasterLabel = CraneJointCasterLabel,
                HasReachableUnplacedCombatant = HasReachableUnplacedCombatant,
                ReachableUnplacedCombatantLabel = ReachableUnplacedCombatantLabel,
                HasOtherUnresolvedThreats = true,
                IsPortalLanding = IsPortalLanding,
                CraneTeleportProbability = CraneTeleportProbability,
                EffectiveActorMaxLandingHeal = EffectiveActorMaxLandingHeal,
                PortalExitSummaries = PortalExitSummaries,
                ActorExileCertain = ActorExileCertain,
                ForcedCombat = ForcedCombat,
                ExpectedAttackCountMinOverride = ExpectedAttackCountMinOverride,
                ExpectedAttackCountMaxOverride = ExpectedAttackCountMaxOverride
            };
            return LandingThreatPredictor.WithFormattedCard(copy, maxDisplayEntries);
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

        /// <summary>Binary- and reflection-compatible v1.2.0 constructor preserving exact optional parameter defaults (Codex #11).</summary>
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
            : this(
                candidateLandId, entries, conditionalThreats, anyAttackProbability, hasAnyPositiveSupport,
                isAnyAttackExactCertain, hasEarlierStackedDefender, hasUnresolvedThreats, isConditionalOnCurrentStatus,
                qualificationNote, formattedCardText, hasEarlierCombatReduction, fullCardText, minAnyAttackProbability,
                minAnyAttackHasPositiveSupport, baselineAnyAttackIsExactCertain, candidateKind, isTeammateActor,
                actorDisplayLabel, willBeTeleportedByCrane, craneTeleportUncertain, craneTeleportLethalRisk,
                craneTeleportNote, craneTeleportLethalCertain,
                directDamageEntries: null, totalDirectDamageMin: 0, totalDirectDamageMax: 0,
                hasAnyDirectDamage: false, hasCertainDirectDamage: false, hasUncertainDirectDamage: false,
                directDamageLethalRisk: false, directDamageLethalCertain: false)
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
            bool hasEarlierCombatReduction,
            string fullCardText,
            double minAnyAttackProbability,
            bool minAnyAttackHasPositiveSupport,
            bool baselineAnyAttackIsExactCertain,
            LandingCandidateKind candidateKind,
            bool isTeammateActor,
            string actorDisplayLabel,
            bool willBeTeleportedByCrane,
            bool craneTeleportUncertain,
            bool craneTeleportLethalRisk,
            string craneTeleportNote,
            bool craneTeleportLethalCertain,
            IReadOnlyList<LandingDirectDamageEntry> directDamageEntries,
            int totalDirectDamageMin = 0,
            int totalDirectDamageMax = 0,
            bool hasAnyDirectDamage = false,
            bool hasCertainDirectDamage = false,
            bool hasUncertainDirectDamage = false,
            bool directDamageLethalRisk = false,
            bool directDamageLethalCertain = false)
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

            if (directDamageEntries == null || directDamageEntries.Count == 0)
            {
                DirectDamageEntries = Array.Empty<LandingDirectDamageEntry>();
            }
            else
            {
                var copy = new LandingDirectDamageEntry[directDamageEntries.Count];
                for (int i = 0; i < directDamageEntries.Count; i++) copy[i] = directDamageEntries[i];
                DirectDamageEntries = new ReadOnlyCollection<LandingDirectDamageEntry>(copy);
            }

            TotalDirectDamageMin = totalDirectDamageMin < 0 ? 0 : totalDirectDamageMin;
            TotalDirectDamageMax = totalDirectDamageMax < TotalDirectDamageMin ? TotalDirectDamageMin : totalDirectDamageMax;
            // V13-R1-L1: Guaranteed 0-damage informational receipts (no dmg, no teleport, no mark) must not elevate Safe tiles!
            bool anyEntryEffect = false;
            for (int i = 0; i < DirectDamageEntries.Count; i++)
            {
                var de = DirectDamageEntries[i];
                if (de.MaxDamage > 0 || de.TeleportsToBorn || de.AppliesAttentionMark)
                {
                    anyEntryEffect = true;
                    break;
                }
            }
            HasAnyDirectDamage = hasAnyDirectDamage || TotalDirectDamageMax > 0 || anyEntryEffect;
            HasCertainDirectDamage = hasCertainDirectDamage;
            HasUncertainDirectDamage = hasUncertainDirectDamage;
            // Player KO during the monster round and lethal warnings are disabled; keep constructor signature for compatibility.
            _ = directDamageLethalRisk;
            _ = directDamageLethalCertain;
            DirectDamageLethalRisk = false;
            DirectDamageLethalCertain = false;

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
            _ = craneTeleportLethalRisk;
            _ = craneTeleportLethalCertain;
            CraneTeleportLethalRisk = false;
            CraneTeleportLethalCertain = false;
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
        private int _lastMapId = -1;
        private bool _lastIsTeammateActor;
        private string _lastActorDisplayLabel = string.Empty;
        private bool _lastSuppressLandingEffects;
        private bool _lastPreserveRosterIncompleteness;
        private readonly struct CandidateLandingEffectKey : IEquatable<CandidateLandingEffectKey>
        {
            public readonly int LandId;
            public readonly TileStopFlags StopFlags;
            public readonly int BrewHealTotal;
            public readonly int LandType;

            public CandidateLandingEffectKey(int landId, TileStopFlags stopFlags, int brewHealTotal, int landType)
            {
                LandId = landId;
                StopFlags = stopFlags;
                BrewHealTotal = brewHealTotal;
                LandType = landType;
            }

            public bool Equals(CandidateLandingEffectKey other)
                => LandId == other.LandId &&
                   StopFlags == other.StopFlags &&
                   BrewHealTotal == other.BrewHealTotal &&
                   LandType == other.LandType;

            public override bool Equals(object obj) => obj is CandidateLandingEffectKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = LandId;
                    h = (h * 397) ^ (int)StopFlags;
                    h = (h * 397) ^ BrewHealTotal;
                    h = (h * 397) ^ LandType;
                    return h;
                }
            }
        }

        private readonly struct PerCandidateCacheKey : IEquatable<PerCandidateCacheKey>
        {
            public readonly LandingCandidateKind Kind;
            public readonly CandidateLandingEffectKey Effect;

            public PerCandidateCacheKey(LandingCandidateKind kind, CandidateLandingEffectKey effect)
            {
                Kind = kind;
                Effect = effect;
            }

            public bool Equals(PerCandidateCacheKey other) => Kind == other.Kind && Effect.Equals(other.Effect);
            public override bool Equals(object obj) => obj is PerCandidateCacheKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked { return ((int)Kind * 397) ^ Effect.GetHashCode(); }
            }
        }

        private const int MaxPerCandidateCacheEntries = 256;

        private LandingCandidateSpec[] _lastCandidateSpecs = Array.Empty<LandingCandidateSpec>();
        private CandidateLandingEffectKey[] _lastCandidateEffects = Array.Empty<CandidateLandingEffectKey>();
        private int[] _lastBornTileIds = Array.Empty<int>();
        private int[] _lastPortalTileIds = Array.Empty<int>();
        private string _lastSnapshotSignature;
        private Dictionary<PerCandidateCacheKey, LandingTileThreatSummary> _perCandidateCache;
        private LandingThreatPredictor.EvalSessionCache _snapshotEvalSession;
        private IReadOnlyList<LandingTileThreatSummary> _cachedResults = EmptyResult;

        public void Clear()
        {
            _lastBoard = null;
            _lastSignature = null;
            _lastSnapshotSignature = null;
            _perCandidateCache = null;
            _snapshotEvalSession = null;
            _hasSemanticKey = false;
            _lastSemanticRevision = 0;
            _lastLocalPlayerId = 0;
            _lastLayoutGen = 0;
            _lastMaxDisplayEntries = 0;
            _lastThreatRosterIncomplete = false;
            _lastDifficulty = -1;
            _lastMapId = -1;
            _lastIsTeammateActor = false;
            _lastActorDisplayLabel = string.Empty;
            _lastSuppressLandingEffects = false;
            _lastPreserveRosterIncompleteness = false;
            _lastCandidateSpecs = Array.Empty<LandingCandidateSpec>();
            _lastCandidateEffects = Array.Empty<CandidateLandingEffectKey>();
            _lastBornTileIds = Array.Empty<int>();
            _lastPortalTileIds = Array.Empty<int>();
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

            string snapSig = LandingThreatPredictor.ComputeSnapshotSignature(
                monsters, players, localPlayerId, layoutGen, maxDisplayEntries, threatRosterIncomplete, context);
            bool sameSnapshot = ReferenceEquals(_lastBoard, board) &&
                                _perCandidateCache != null &&
                                string.Equals(_lastSnapshotSignature, snapSig, StringComparison.Ordinal);

            // Compute into local FIRST so an exception never publishes a new key with stale results (D1-L3).
            var tileStops = context != null ? context.TileStops : null;
            var tileLandTypes = context != null ? context.TileLandTypes : null;
            var tileBrewHeals = context != null ? context.TileBrewHealTotals : null;
            var specCopy = CopyCandidateSpecsOrIds(
                context != null && context.CandidateSpecs != null && context.CandidateSpecs.Count > 0 ? context.CandidateSpecs : null,
                candidateLandIds);
            var effectCopy = BuildCandidateLandingEffects(specCopy, tileStops, tileBrewHeals, tileLandTypes);
            var computed = ComputeWithPerCandidateCache(
                board, monsters, players, localPlayerId, specCopy, effectCopy,
                maxDisplayEntries, threatRosterIncomplete, context,
                sameSnapshot, out var nextPerCandCache, out var nextSession);
            var frozen = new ReadOnlyCollection<LandingTileThreatSummary>(computed);

            _lastBoard = board;
            _lastSignature = sig;
            _lastSnapshotSignature = snapSig;
            _perCandidateCache = nextPerCandCache;
            _snapshotEvalSession = nextSession;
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
            int mapId = context != null ? context.MapId : -1;
            bool isTeammate = context != null && context.IsTeammateActor;
            string actorLabel = context != null ? (context.ActorDisplayLabel ?? string.Empty) : string.Empty;
            bool suppressLandingEffects = context != null && context.SuppressLandingTileEffects;
            bool preserveRosterIncompleteness = context != null && context.PreserveRosterIncompleteness;
            var tileStops = context != null ? context.TileStops : null;
            var tileLandTypes = context != null ? context.TileLandTypes : null;
            var tileBrewHeals = context != null ? context.TileBrewHealTotals : null;

            bool fastSnapshotMatch =
                _hasSemanticKey &&
                ReferenceEquals(_lastBoard, board) &&
                _lastSemanticRevision == semanticRevision &&
                _lastLocalPlayerId == localPlayerId &&
                _lastLayoutGen == layoutGen &&
                _lastMaxDisplayEntries == maxDisplayEntries &&
                _lastThreatRosterIncomplete == threatRosterIncomplete &&
                _lastDifficulty == diff &&
                _lastMapId == mapId &&
                _lastIsTeammateActor == isTeammate &&
                _lastSuppressLandingEffects == suppressLandingEffects &&
                _lastPreserveRosterIncompleteness == preserveRosterIncompleteness &&
                string.Equals(_lastActorDisplayLabel, actorLabel, StringComparison.Ordinal) &&
                SameBornTileSet(_lastBornTileIds, tileStops) &&
                SamePortalTileSet(_lastPortalTileIds, tileLandTypes);

            // R4-M2 + R4-L5 + R6-H1/H6/H7: Zero-allocation fast-path hit check covering candidate IDs, stacked
            // landing effects, Born tiles, and Portal tiles!
            if (fastSnapshotMatch &&
                SameCandidateSpecsOrIds(_lastCandidateSpecs, contextSpecs, candidateLandIds) &&
                SameCandidateLandingEffects(_lastCandidateEffects, contextSpecs, candidateLandIds, tileStops, tileBrewHeals, tileLandTypes))
            {
                return _cachedResults;
            }

            string sig = null;
            string snapSig = _lastSnapshotSignature;
            bool sameSnapshot = fastSnapshotMatch && _perCandidateCache != null;
            if (!sameSnapshot)
            {
                sig = LandingThreatPredictor.ComputeInputSignature(
                    monsters, players, localPlayerId, candidateLandIds, layoutGen, maxDisplayEntries, threatRosterIncomplete, context);
                if (ReferenceEquals(_lastBoard, board) && string.Equals(_lastSignature, sig, StringComparison.Ordinal))
                {
                    // Complete candidate + effect + Born + Portal copies BEFORE mutating any cache field (D2-L1).
                    var adoptedSpecs = CopyCandidateSpecsOrIds(contextSpecs, candidateLandIds);
                    var adoptedEffects = BuildCandidateLandingEffects(adoptedSpecs, tileStops, tileBrewHeals, tileLandTypes);
                    var adoptedBorns = ExtractSortedBornTileIds(tileStops);
                    var adoptedPortals = ExtractSortedPortalTileIds(tileLandTypes);
                    _hasSemanticKey = true;
                    _lastSemanticRevision = semanticRevision;
                    _lastLocalPlayerId = localPlayerId;
                    _lastLayoutGen = layoutGen;
                    _lastMaxDisplayEntries = maxDisplayEntries;
                    _lastThreatRosterIncomplete = threatRosterIncomplete;
                    _lastDifficulty = diff;
                    _lastMapId = mapId;
                    _lastIsTeammateActor = isTeammate;
                    _lastSuppressLandingEffects = suppressLandingEffects;
                    _lastPreserveRosterIncompleteness = preserveRosterIncompleteness;
                    _lastActorDisplayLabel = actorLabel;
                    _lastCandidateSpecs = adoptedSpecs;
                    _lastCandidateEffects = adoptedEffects;
                    _lastBornTileIds = adoptedBorns;
                    _lastPortalTileIds = adoptedPortals;
                    return _cachedResults;
                }
                snapSig = LandingThreatPredictor.ComputeSnapshotSignature(
                    monsters, players, localPlayerId, layoutGen, maxDisplayEntries, threatRosterIncomplete, context);
                sameSnapshot = ReferenceEquals(_lastBoard, board) &&
                               _perCandidateCache != null &&
                               string.Equals(_lastSnapshotSignature, snapSig, StringComparison.Ordinal);
            }

            var specCopy = CopyCandidateSpecsOrIds(contextSpecs, candidateLandIds);
            var effectCopy = BuildCandidateLandingEffects(specCopy, tileStops, tileBrewHeals, tileLandTypes);
            var computed = ComputeWithPerCandidateCache(
                board, monsters, players, localPlayerId, specCopy, effectCopy,
                maxDisplayEntries, threatRosterIncomplete, context,
                sameSnapshot, out var nextPerCandCache, out var nextSession);
            var frozen = new ReadOnlyCollection<LandingTileThreatSummary>(computed);
            var bornCopy = fastSnapshotMatch ? _lastBornTileIds : ExtractSortedBornTileIds(tileStops);
            var portalCopy = fastSnapshotMatch ? _lastPortalTileIds : ExtractSortedPortalTileIds(tileLandTypes);

            _lastBoard = board;
            _lastSignature = sig;
            _lastSnapshotSignature = snapSig;
            _perCandidateCache = nextPerCandCache;
            _snapshotEvalSession = nextSession;
            _hasSemanticKey = true;
            _lastSemanticRevision = semanticRevision;
            _lastLocalPlayerId = localPlayerId;
            _lastLayoutGen = layoutGen;
            _lastMaxDisplayEntries = maxDisplayEntries;
            _lastThreatRosterIncomplete = threatRosterIncomplete;
            _lastDifficulty = diff;
            _lastMapId = mapId;
            _lastIsTeammateActor = isTeammate;
            _lastSuppressLandingEffects = suppressLandingEffects;
            _lastPreserveRosterIncompleteness = preserveRosterIncompleteness;
            _lastActorDisplayLabel = actorLabel;
            _lastCandidateSpecs = specCopy;
            _lastCandidateEffects = effectCopy;
            _lastBornTileIds = bornCopy;
            _lastPortalTileIds = portalCopy;
            _cachedResults = frozen;
            return _cachedResults;
        }

        private List<LandingTileThreatSummary> ComputeWithPerCandidateCache(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            LandingCandidateSpec[] specCopy,
            CandidateLandingEffectKey[] effectCopy,
            int maxDisplayEntries,
            bool threatRosterIncomplete,
            LandingEvaluationContext context,
            bool reuseSnapshot,
            out Dictionary<PerCandidateCacheKey, LandingTileThreatSummary> cacheOut,
            out LandingThreatPredictor.EvalSessionCache sessionOut)
        {
            var cache = (reuseSnapshot && _perCandidateCache != null)
                ? _perCandidateCache
                : new Dictionary<PerCandidateCacheKey, LandingTileThreatSummary>(Math.Max(8, specCopy.Length * 2));
            var session = (reuseSnapshot && _snapshotEvalSession != null && ReferenceEquals(_snapshotEvalSession.Board, board) && _snapshotEvalSession.LocalPlayerId == localPlayerId)
                ? _snapshotEvalSession
                : LandingThreatPredictor.CreateEvalSession(board, monsters, players, localPlayerId, context);

            var uniqueOrder = new List<(LandingCandidateSpec Spec, PerCandidateCacheKey Key)>(specCopy.Length);
            var seenLandIds = new HashSet<int>();
            List<LandingCandidateSpec> missingSpecs = null;
            List<PerCandidateCacheKey> missingKeys = null;
            for (int i = 0; i < specCopy.Length; i++)
            {
                var spec = specCopy[i];
                if (!board.Contains(spec.LandId) || !seenLandIds.Add(spec.LandId)) continue;
                var key = new PerCandidateCacheKey(spec.Kind, effectCopy[i]);
                uniqueOrder.Add((spec, key));
                if (!cache.ContainsKey(key))
                {
                    if (missingSpecs == null)
                    {
                        missingSpecs = new List<LandingCandidateSpec>(specCopy.Length - i);
                        missingKeys = new List<PerCandidateCacheKey>(specCopy.Length - i);
                    }
                    missingSpecs.Add(spec);
                    missingKeys.Add(key);
                }
            }

            Dictionary<PerCandidateCacheKey, LandingTileThreatSummary> uncachedOverflow = null;
            if (missingSpecs != null && missingSpecs.Count > 0)
            {
                var missingIds = new int[missingSpecs.Count];
                for (int i = 0; i < missingSpecs.Count; i++) missingIds[i] = missingSpecs[i].LandId;
                LandingEvaluationContext subCtx = context == null
                    ? new LandingEvaluationContext { CandidateSpecs = missingSpecs }
                    : new LandingEvaluationContext
                    {
                        Difficulty = context.Difficulty,
                        MapId = context.MapId,
                        IsTeammateActor = context.IsTeammateActor,
                        ActorDisplayLabel = context.ActorDisplayLabel,
                        CandidateSpecs = missingSpecs,
                        TileStops = context.TileStops,
                        TileLandTypes = context.TileLandTypes,
                        TileBrewHealTotals = context.TileBrewHealTotals,
                        SuppressLandingTileEffects = context.SuppressLandingTileEffects,
                        PreserveRosterIncompleteness = context.PreserveRosterIncompleteness
                    };
                var newlyComputed = LandingThreatPredictor.EvaluateCandidatesInternal(
                    board, monsters, players, localPlayerId, missingIds,
                    maxDisplayEntries, threatRosterIncomplete, subCtx, session);
                if (newlyComputed.Count == missingSpecs.Count)
                {
                    for (int i = 0; i < newlyComputed.Count; i++)
                    {
                        if (cache.Count < MaxPerCandidateCacheEntries)
                            cache[missingKeys[i]] = newlyComputed[i];
                        else
                        {
                            uncachedOverflow ??= new Dictionary<PerCandidateCacheKey, LandingTileThreatSummary>(missingSpecs.Count);
                            uncachedOverflow[missingKeys[i]] = newlyComputed[i];
                        }
                    }
                }
                else
                {
                    // Eligible local player absent/dead -> empty result.
                    cacheOut = cache;
                    sessionOut = session;
                    return newlyComputed;
                }
            }

            var results = new List<LandingTileThreatSummary>(uniqueOrder.Count);
            for (int i = 0; i < uniqueOrder.Count; i++)
            {
                if (cache.TryGetValue(uniqueOrder[i].Key, out var item) ||
                    (uncachedOverflow != null && uncachedOverflow.TryGetValue(uniqueOrder[i].Key, out item)))
                    results.Add(item);
            }
            cacheOut = cache;
            sessionOut = session;
            return results;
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

        private static CandidateLandingEffectKey ReadCandidateEffectKey(
            int landId,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            IReadOnlyDictionary<int, int> tileBrewHeals,
            IReadOnlyDictionary<int, int> tileLandTypes)
        {
            TileStopFlags flags = TileStopFlags.None;
            if (tileStops != null) tileStops.TryGetValue(landId, out flags);
            int brewHeal = 0;
            if (tileBrewHeals != null) tileBrewHeals.TryGetValue(landId, out brewHeal);
            int landType = 0;
            if (tileLandTypes != null) tileLandTypes.TryGetValue(landId, out landType);
            return new CandidateLandingEffectKey(landId, flags, brewHeal, landType);
        }

        private static bool SameCandidateLandingEffects(
            CandidateLandingEffectKey[] cached,
            IReadOnlyList<LandingCandidateSpec> contextSpecs,
            IReadOnlyList<int> candidateLandIds,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            IReadOnlyDictionary<int, int> tileBrewHeals,
            IReadOnlyDictionary<int, int> tileLandTypes)
        {
            if (cached == null) return false;
            int count = contextSpecs != null ? contextSpecs.Count : (candidateLandIds != null ? candidateLandIds.Count : 0);
            if (cached.Length != count) return false;
            for (int i = 0; i < count; i++)
            {
                int landId = contextSpecs != null ? contextSpecs[i].LandId : candidateLandIds[i];
                if (!cached[i].Equals(ReadCandidateEffectKey(landId, tileStops, tileBrewHeals, tileLandTypes)))
                    return false;
            }
            return true;
        }

        private static CandidateLandingEffectKey[] BuildCandidateLandingEffects(
            LandingCandidateSpec[] specs,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            IReadOnlyDictionary<int, int> tileBrewHeals,
            IReadOnlyDictionary<int, int> tileLandTypes)
        {
            if (specs == null || specs.Length == 0) return Array.Empty<CandidateLandingEffectKey>();
            var arr = new CandidateLandingEffectKey[specs.Length];
            for (int i = 0; i < specs.Length; i++)
                arr[i] = ReadCandidateEffectKey(specs[i].LandId, tileStops, tileBrewHeals, tileLandTypes);
            return arr;
        }

        private static bool SamePortalTileSet(int[] cachedSortedPortalIds, IReadOnlyDictionary<int, int> tileLandTypes)
        {
            int expectedCount = cachedSortedPortalIds != null ? cachedSortedPortalIds.Length : 0;
            if (tileLandTypes == null || tileLandTypes.Count == 0)
                return expectedCount == 0;
            int matchedCount = 0;
            if (tileLandTypes is Dictionary<int, int> concreteDict)
            {
                foreach (var kv in concreteDict)
                {
                    if (kv.Value != LandingEvaluationContext.LandTypePortal) continue;
                    if (!ContainsSortedInt(cachedSortedPortalIds, kv.Key)) return false;
                    matchedCount++;
                }
            }
            else
            {
                foreach (var kv in tileLandTypes)
                {
                    if (kv.Value != LandingEvaluationContext.LandTypePortal) continue;
                    if (!ContainsSortedInt(cachedSortedPortalIds, kv.Key)) return false;
                    matchedCount++;
                }
            }
            return matchedCount == expectedCount;
        }

        private static int[] ExtractSortedPortalTileIds(IReadOnlyDictionary<int, int> tileLandTypes)
        {
            if (tileLandTypes == null || tileLandTypes.Count == 0) return Array.Empty<int>();
            List<int> list = null;
            if (tileLandTypes is Dictionary<int, int> concreteDict)
            {
                foreach (var kv in concreteDict)
                {
                    if (kv.Value != LandingEvaluationContext.LandTypePortal) continue;
                    if (list == null) list = new List<int>(4);
                    list.Add(kv.Key);
                }
            }
            else
            {
                foreach (var kv in tileLandTypes)
                {
                    if (kv.Value != LandingEvaluationContext.LandTypePortal) continue;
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
