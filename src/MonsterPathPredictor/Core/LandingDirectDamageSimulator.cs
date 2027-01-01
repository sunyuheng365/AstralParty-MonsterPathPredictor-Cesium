using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    internal struct DirectDamagePlayerSim : IEquatable<DirectDamagePlayerSim>
    {
        public int MinHp;
        public int MaxHp;
        public int MaxHpCap;
        public bool HasHp;
        public bool HasFiniteMaxHp;
        public int EffectiveLandId;
        public bool BornUnknown;
        public bool UnknownCurrentTile;
        public HashSet<int> FeasibleUnknownTiles;
        public bool ShieldActive;
        public bool ShieldConsumed;
        public bool ShieldPossibleUnobserved;
        public bool HasGawuAttention;
        public bool GawuAttentionUncertain;
        public int HandMin;
        public int HandMax;
        public int CrimeMin;
        public int CrimeMax;
        public bool CrimeMutated;
        public bool CanHaveProblemStudent;
        public bool MustHaveProblemStudent;
        public bool CanHaveStealth;
        public bool MustHaveStealth;
        public bool PossibleDead;
        public bool DirectDamagePossibleDead;
        public bool DirectDamageGuaranteedDead;

        public bool HasPositionUnknown => BornUnknown || UnknownCurrentTile;
        public bool CanBeAlive => MaxHp > 0;
        public bool IsGuaranteedAlive => !PossibleDead && MinHp > 0;
        public bool IsGuaranteedDead => MaxHp <= 0;

        public bool Equals(DirectDamagePlayerSim other)
            => MinHp == other.MinHp &&
               MaxHp == other.MaxHp &&
               MaxHpCap == other.MaxHpCap &&
               HasHp == other.HasHp &&
               HasFiniteMaxHp == other.HasFiniteMaxHp &&
               EffectiveLandId == other.EffectiveLandId &&
               BornUnknown == other.BornUnknown &&
               UnknownCurrentTile == other.UnknownCurrentTile &&
               LandingDirectDamageSimulator.AreOriginSetsEqual(FeasibleUnknownTiles, other.FeasibleUnknownTiles) &&
               ShieldActive == other.ShieldActive &&
               ShieldConsumed == other.ShieldConsumed &&
               ShieldPossibleUnobserved == other.ShieldPossibleUnobserved &&
               HasGawuAttention == other.HasGawuAttention &&
               GawuAttentionUncertain == other.GawuAttentionUncertain &&
               HandMin == other.HandMin &&
               HandMax == other.HandMax &&
               CrimeMin == other.CrimeMin &&
               CrimeMax == other.CrimeMax &&
               CrimeMutated == other.CrimeMutated &&
               CanHaveProblemStudent == other.CanHaveProblemStudent &&
               MustHaveProblemStudent == other.MustHaveProblemStudent &&
               CanHaveStealth == other.CanHaveStealth &&
               MustHaveStealth == other.MustHaveStealth &&
               PossibleDead == other.PossibleDead &&
               DirectDamagePossibleDead == other.DirectDamagePossibleDead &&
               DirectDamageGuaranteedDead == other.DirectDamageGuaranteedDead;

        public override bool Equals(object obj) => obj is DirectDamagePlayerSim other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = MinHp;
                h = (h * 397) ^ MaxHp;
                h = (h * 397) ^ (HasFiniteMaxHp ? 128 : 0);
                h = (h * 397) ^ EffectiveLandId;
                h = (h * 397) ^ (BornUnknown ? 1 : 0);
                h = (h * 397) ^ (UnknownCurrentTile ? 64 : 0);
                h = (h * 397) ^ (FeasibleUnknownTiles != null ? FeasibleUnknownTiles.Count : 0);
                h = (h * 397) ^ (ShieldActive ? 2 : 0);
                h = (h * 397) ^ (ShieldConsumed ? 4 : 0);
                h = (h * 397) ^ (HasGawuAttention ? 8 : 0);
                h = (h * 397) ^ (GawuAttentionUncertain ? 16 : 0);
                h = (h * 397) ^ (PossibleDead ? 32 : 0);
                h = (h * 397) ^ HandMin;
                h = (h * 397) ^ HandMax;
                h = (h * 397) ^ CrimeMin;
                h = (h * 397) ^ CrimeMax;
                h = (h * 397) ^ (CrimeMutated ? 256 : 0);
                h = (h * 397) ^ (CanHaveProblemStudent ? 512 : 0);
                h = (h * 397) ^ (MustHaveProblemStudent ? 1024 : 0);
                h = (h * 397) ^ (CanHaveStealth ? 2048 : 0);
                h = (h * 397) ^ (MustHaveStealth ? 4096 : 0);
                return h;
            }
        }
    }

    internal readonly struct EpistemicStep : IEquatable<EpistemicStep>
    {
        public readonly int ForkId;
        public readonly int ChoiceId;

        public EpistemicStep(int forkId, int choiceId)
        {
            ForkId = forkId;
            ChoiceId = choiceId;
        }

        public bool Equals(EpistemicStep other) => ForkId == other.ForkId && ChoiceId == other.ChoiceId;
        public override bool Equals(object obj) => obj is EpistemicStep other && Equals(other);
        public override int GetHashCode() => unchecked((ForkId * 397) ^ ChoiceId);
    }

    // The HP associated with the minimum subtotal can differ from the lowest
    // surviving HP. Track both damage endpoints through consecutive hits.
    internal struct DirectDamageSubtotal
    {
        public long MinLong;
        public int Min => (int)Math.Min(int.MaxValue, MinLong);
        public int Max;
        public int HpAtMin;
        // Retain the pre-floor HP, including overkill. Null means no
        // prior endpoint. A zero here means the hit was exactly lethal.
        public long? HpAtMax;

        // A target choice or exact post-combat HP can rule out a prior
        // endpoint. Each extra HP retained costs at least one damage, even
        // when Whetstone absorbs a point on the lower-HP path.
        public void ConstrainToHp(int minHp, int maxHp)
        {
            if (minHp > 1 && HpAtMax.HasValue && HpAtMax.Value < minHp)
            {
                if (Max < int.MaxValue)
                    Max = (int)Math.Max(Min, Max - (minHp - HpAtMax.Value));
                HpAtMax = minHp;
            }
            if (maxHp > 0 && HpAtMin > maxHp)
            {
                if (MinLong < Max)
                    MinLong = Math.Min(Max, MinLong + (HpAtMin - maxHp));
                HpAtMin = maxHp;
            }
        }
    }

    internal sealed class DirectDamageHistory
    {
        public DirectDamagePlayerSim[] Players; // [0] = actor, [1..n-1] = teammates
        // Exact post-landing HP plus any landing damage already credited, or 0 for an interval.
        public long ActorDirectDamageToZero;
        public int ActorCumMinDmg;
        public long ActorCumMinDmgLong;
        public int ActorCumMaxDmg;
        public DirectDamageSubtotal CraneDamage;
        public double ProbabilityWeight;
        public double StochasticProb = 1.0;
        public double ActorCumExpectedAttacksMin;
        public double ActorCumExpectedAttacksMax;
        public double ActorMovementHitProbMin;
        public double ActorMovementHitProbMax;
        public bool ActorMovementHitMinPos;
        public bool ActorMovementHitMaxPos;
        public bool ActorMovementHitMinExact;
        public bool ActorMovementHitMaxExact;
        public EpistemicStep[] EpistemicPath;
        public bool HasUncertainty;
        public bool HasWorldUncertainty;
        public bool HasAnyUncertainty => HasUncertainty || HasWorldUncertainty;
        public bool HitByCurrentMonster;
        public double LastStepRangedCombatLo;
        public double LastStepRangedCombatHi;
        public bool LastStepRangedCombatLoPos;
        public bool LastStepRangedCombatHiPos;
        public bool LastStepRangedCombatLoExact;
        public bool LastStepRangedCombatHiExact;
        public bool ActorAnyHit;
        public bool ActorHasUnboundedDamage;
        public bool ActorCraneAnyHit;
        public bool ActorExiled;
        // -1 unknown, -2 exact no-contact roll, otherwise the Dean's encounter tile.
        public int DeanCombatLandId = -1;
        public bool ActorCranePossibleLethal;
        public bool ActorCraneGuaranteedLethal;
        public bool ActorCombatPossible;

        public void RecordActorCombat()
        {
            ActorCombatPossible = true;
            // A fight can lower HP independently of prior Crane damage.
            CraneDamage.HpAtMin = 0;
        }

        public ulong PreStepTmDeadMask;
        public int LastUnplacedSkillMonsterIdx = -1;
        public HashSet<int> LastUnplacedSkillOrigins;

        public DirectDamageHistory Clone()
        {
            var copy = new DirectDamagePlayerSim[Players.Length];
            Array.Copy(Players, copy, Players.Length);
            return new DirectDamageHistory
            {
                Players = copy,
                ActorDirectDamageToZero = ActorDirectDamageToZero,
                ActorCumMinDmg = ActorCumMinDmg,
                ActorCumMinDmgLong = ActorCumMinDmgLong,
                ActorCumMaxDmg = ActorCumMaxDmg,
                CraneDamage = CraneDamage,
                ProbabilityWeight = ProbabilityWeight,
                StochasticProb = StochasticProb,
                ActorCumExpectedAttacksMin = ActorCumExpectedAttacksMin,
                ActorCumExpectedAttacksMax = ActorCumExpectedAttacksMax,
                ActorMovementHitProbMin = ActorMovementHitProbMin,
                ActorMovementHitProbMax = ActorMovementHitProbMax,
                ActorMovementHitMinPos = ActorMovementHitMinPos,
                ActorMovementHitMaxPos = ActorMovementHitMaxPos,
                ActorMovementHitMinExact = ActorMovementHitMinExact,
                ActorMovementHitMaxExact = ActorMovementHitMaxExact,
                EpistemicPath = EpistemicPath,
                HasUncertainty = HasUncertainty,
                HasWorldUncertainty = HasWorldUncertainty,
                HitByCurrentMonster = HitByCurrentMonster,
                LastStepRangedCombatLo = LastStepRangedCombatLo,
                LastStepRangedCombatHi = LastStepRangedCombatHi,
                LastStepRangedCombatLoPos = LastStepRangedCombatLoPos,
                LastStepRangedCombatHiPos = LastStepRangedCombatHiPos,
                LastStepRangedCombatLoExact = LastStepRangedCombatLoExact,
                LastStepRangedCombatHiExact = LastStepRangedCombatHiExact,
                ActorAnyHit = ActorAnyHit,
                ActorHasUnboundedDamage = ActorHasUnboundedDamage,
                ActorCraneAnyHit = ActorCraneAnyHit,
                ActorExiled = ActorExiled,
                DeanCombatLandId = DeanCombatLandId,
                ActorCranePossibleLethal = ActorCranePossibleLethal,
                ActorCraneGuaranteedLethal = ActorCraneGuaranteedLethal,
                ActorCombatPossible = ActorCombatPossible,
                PreStepTmDeadMask = PreStepTmDeadMask,
                LastUnplacedSkillMonsterIdx = LastUnplacedSkillMonsterIdx,
                LastUnplacedSkillOrigins = LastUnplacedSkillOrigins
            };
        }
    }

    internal sealed class DirectDamagePerMonsterAccum
    {
        public MonsterState Monster;
        public string DisplayName;
        public int SkillId;
        public int MinDist = int.MaxValue;
        public int MinDmgWhenHit = int.MaxValue;
        public long MinDmgWhenHitLong = long.MaxValue;
        public int MaxDmgWhenHit;
        public double HitProbMass;
        public double TotalWeightMass;
        public double MinStochasticHitProb = 1.0;
        public double MaxStochasticHitProb;
        public bool HasStochasticSample;
        public bool HasWorldHitBounds;
        public double WorldHitProbMin;
        public double WorldHitProbMax;
        public bool WorldHitAllExact;
        public bool AnyHit;
        public bool AnyHitFromUncertainHistory;
        public bool AnyMiss;
        public bool AnyUncertain;
        public bool HasUnresolvedUpperBound;
        public bool IsPassThrough;
        public bool AppliesAttentionMark;
        public bool IsUnconditionalLowHpGawu;
        public bool TeleportsToBorn;
        public bool AnyNonTeleportLeaf;
        public string ConditionNote = string.Empty;
    }

    internal sealed class DirectDamageSimulationContext
    {
        public const int MaxFrontierHistories = 64;

        public BoardGraph Board;
        public TrackedPlayer[] PlayerMeta; // [0] = actor, [1..n-1] = tracked teammates
        public int Difficulty;
        public int MapId;
        public IReadOnlyList<int> KnownBornTiles;
        public List<DirectDamageHistory> Frontier = new List<DirectDamageHistory>(8);
        public Dictionary<int, DirectDamagePerMonsterAccum> ByMonsterIdx = new Dictionary<int, DirectDamagePerMonsterAccum>(8);
        public bool FrontierOverflowUnresolved;
        public int ActorBrewHealApplied;
        public int ActorMaxLandingHeal;
        public int InitialActorMinHp;
        public bool HasBloodLossLanding;
        public bool LandingTileHpChangeUncertain;
        public string LandingTileHpChangeNote;
        public int NextEpistemicForkId;
        public bool HasUnexpandedUnknownHpInterval;
    }

    internal readonly struct RangedCombatStepBounds
    {
        public readonly bool HasThreat;
        public readonly double MinProb;
        public readonly double MaxProb;
        public readonly bool MinPos;
        public readonly bool MaxPos;
        public readonly bool MinExact;
        public readonly bool MaxExact;
        public readonly string ActionLabel;

        public RangedCombatStepBounds(
            bool hasThreat,
            double minProb,
            double maxProb,
            bool minPos,
            bool maxPos,
            bool minExact,
            bool maxExact,
            string actionLabel)
        {
            HasThreat = hasThreat;
            MinProb = minProb < 0.0 ? 0.0 : (minProb > 1.0 ? 1.0 : minProb);
            MaxProb = maxProb < MinProb ? MinProb : (maxProb > 1.0 ? 1.0 : maxProb);
            MinPos = minPos || MinProb > 0.0;
            MaxPos = maxPos || MaxProb > 0.0;
            MinExact = minExact && MinProb >= 1.0 - 1e-12;
            MaxExact = maxExact && MaxProb >= 1.0 - 1e-12;
            ActionLabel = actionLabel ?? string.Empty;
        }
    }

    internal readonly struct DirectDamageStepFeedback
    {
        public readonly ulong GuaranteedKoTeammateMask;
        public readonly ulong PossibleKoTeammateMask;
        public readonly IReadOnlyList<ulong> FeasibleDirectKoMasks;
        public readonly bool HasAnyUncertainty;
        public readonly bool ActorGuaranteedDead;
        public readonly bool ActorPossibleDead;
        public readonly double ActorMinAliveProbability;
        public readonly double ActorMaxAliveProbability;
        public readonly double ActorMinAliveGivenActorCombat;
        public readonly double ActorMinAliveAndHadCombatProbability;
        public readonly int PreStepActorMaxHp;
        public readonly bool PreStepActorHasHp;
        public readonly bool PreStepActorMayHaveShield;
        public readonly IReadOnlyDictionary<int, (int MaxHp, bool MayHaveShield)> PreStepActorBoundsByLand;
        public readonly RangedCombatStepBounds PreMoveRangedCombat;

        public DirectDamageStepFeedback(
            ulong guaranteedKoMask,
            ulong possibleKoMask,
            bool hasAnyUncertainty,
            bool actorGuaranteedDead = false,
            bool actorPossibleDead = false,
            IReadOnlyList<ulong> feasibleDirectKoMasks = null,
            int preStepActorMaxHp = -1,
            bool preStepActorHasHp = false,
            bool preStepActorMayHaveShield = true,
            IReadOnlyDictionary<int, (int MaxHp, bool MayHaveShield)> preStepActorBoundsByLand = null,
            double actorMinAliveProbability = -1.0,
            double actorMaxAliveProbability = -1.0,
            double actorMinAliveGivenActorCombat = -1.0,
            double actorMinAliveAndHadCombatProbability = 0.0,
            RangedCombatStepBounds preMoveRangedCombat = default)
        {
            GuaranteedKoTeammateMask = guaranteedKoMask;
            PossibleKoTeammateMask = possibleKoMask;
            FeasibleDirectKoMasks = feasibleDirectKoMasks;
            HasAnyUncertainty = hasAnyUncertainty;
            ActorGuaranteedDead = actorGuaranteedDead;
            ActorPossibleDead = actorPossibleDead;
            ActorMinAliveProbability = actorMinAliveProbability >= 0.0
                ? Math.Max(0.0, Math.Min(1.0, actorMinAliveProbability))
                : (actorGuaranteedDead || actorPossibleDead ? 0.0 : 1.0);
            ActorMaxAliveProbability = actorMaxAliveProbability >= 0.0
                ? Math.Max(ActorMinAliveProbability, Math.Min(1.0, actorMaxAliveProbability))
                : (actorGuaranteedDead ? 0.0 : 1.0);
            ActorMinAliveGivenActorCombat = actorMinAliveGivenActorCombat >= 0.0
                ? Math.Max(0.0, Math.Min(1.0, actorMinAliveGivenActorCombat))
                : ActorMinAliveProbability;
            ActorMinAliveAndHadCombatProbability = Math.Max(0.0, Math.Min(1.0, actorMinAliveAndHadCombatProbability));
            PreStepActorMaxHp = preStepActorMaxHp;
            PreStepActorHasHp = preStepActorHasHp;
            PreStepActorMayHaveShield = preStepActorMayHaveShield;
            PreStepActorBoundsByLand = preStepActorBoundsByLand;
            PreMoveRangedCombat = preMoveRangedCombat;
        }
    }

    internal sealed class DirectDamageSimulationResult
    {
        public List<LandingDirectDamageEntry> Entries = new List<LandingDirectDamageEntry>();
        public int TotalMinDamage;
        public long TotalMinDamageLong;
        public int TotalMaxDamage;
        public bool HasAnyDirectDamage;
        public bool HasCertainDirectDamage;
        public bool HasUncertainDirectDamage;
        public bool LethalRisk;
        public bool LethalCertain;
        public bool HasUnresolved;
        public int ActorBrewHealApplied;
        public int ActorMaxLandingHeal;
        public bool ActorExileCertain;
        public bool HasCraneHit;
        public bool CraneWillTeleport;
        public bool CranePossibleTeleport;
        public int CraneHitMinDamage;
        public long CraneHitMinDamageLong;
        public int CraneHitMaxDamage;
        public bool CraneLethalRisk;
        public bool CraneLethalCertain;
    }
}
