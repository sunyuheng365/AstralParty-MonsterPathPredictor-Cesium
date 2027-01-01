using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    internal static partial class LandingDirectDamageSimulator
    {
        internal static int ResolveStackedBrewHeal(
            TrackedPlayer actor,
            int landId,
            LandingCandidateKind candidateKind,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            IReadOnlyDictionary<int, int> tileBrewHealTotals)
        {
            if (actor == null || actor.IgnoresRoadblocks) return 0;
            if (tileBrewHealTotals != null && tileBrewHealTotals.TryGetValue(landId, out int explicitBrew) && explicitBrew > 0)
                return explicitBrew;
            if (tileStops != null && tileStops.TryGetValue(landId, out var flags))
            {
                int stacked = 0;
                if ((flags & TileStopFlags.ForcedGourdDrink) != 0) stacked += MonsterDiceModel.GourdDrinkHealAmount;
                if ((flags & TileStopFlags.ForcedImmortalBrew) != 0) stacked += MonsterDiceModel.ImmortalBrewHealAmount;
                if (stacked > 0) return stacked;
            }
            return LandingCandidateSpec.GetBrewHealAmount(candidateKind);
        }

        internal static bool HasBreakableStealth(TrackedPlayer p)
        {
            if (p == null || !p.IsSkillTargetable) return false;
            if (p.HasUnchallengeableStealth) return true;
            // Backward-compat for callers/tests modeling Bonnie 1270202 stealth as CanBeAttacked=false, IsSkillTargetable=true
            // without setting HasUnbreakableMovementImmunity or IgnoresRoadblocks (3050101 Float).
            return !p.CanBeAttacked && !p.HasUnbreakableMovementImmunity && !p.IgnoresRoadblocks;
        }

        internal static bool IsPermanentlyUnattackableInMovement(TrackedPlayer p)
        {
            if (p == null) return true;
            return p.HasUnbreakableMovementImmunity ||
                   (!p.CanBeAttacked && !HasBreakableStealth(p));
        }

        internal static void InspectStealthState(
            DirectDamageSimulationContext ctx,
            out bool actorStealthMayBeBroken,
            out bool actorStealthAlwaysBroken,
            out bool anyStealthMayBeBroken)
        {
            actorStealthMayBeBroken = false;
            actorStealthAlwaysBroken = false;
            anyStealthMayBeBroken = false;
            if (ctx == null || ctx.PlayerMeta == null || ctx.Frontier == null || ctx.Frontier.Count == 0)
                return;

            for (int pi = 0; pi < ctx.PlayerMeta.Length; pi++)
            {
                var meta = ctx.PlayerMeta[pi];
                if (!HasBreakableStealth(meta) || IsPermanentlyUnattackableInMovement(meta)) continue;
                bool anyAlive = false;
                bool anyBroken = false;
                bool anyIntact = false;
                for (int hi = 0; hi < ctx.Frontier.Count; hi++)
                {
                    var h = ctx.Frontier[hi];
                    if (pi >= h.Players.Length) continue;
                    var dps = h.Players[pi];
                    if (!dps.CanBeAlive) continue;
                    anyAlive = true;
                    if (!dps.MustHaveStealth) anyBroken = true;
                    if (dps.CanHaveStealth) anyIntact = true;
                }
                if (anyAlive && anyBroken)
                {
                    anyStealthMayBeBroken = true;
                    if (pi == 0)
                    {
                        actorStealthMayBeBroken = true;
                        actorStealthAlwaysBroken = !anyIntact;
                    }
                }
            }
        }

        [ThreadStatic]
        internal static bool ExactProblemStudentMarksOverride;

        public static DirectDamageSimulationContext CreateContext(
            BoardGraph board,
            TrackedPlayer actor,
            int actorCandidateLandId,
            LandingCandidateKind candidateKind,
            IReadOnlyList<TrackedPlayer> trackedTeammates,
            int difficulty,
            int mapId,
            IReadOnlyList<int> knownBornTiles,
            IReadOnlyDictionary<int, TileStopFlags> tileStops = null,
            IReadOnlyDictionary<int, int> tileBrewHealTotals = null,
            IReadOnlyDictionary<int, int> tileLandTypes = null,
            int? overrideBrewHeal = null,
            bool suppressLandTypeEffects = false)
        {
            int tmCount = trackedTeammates != null ? trackedTeammates.Count : 0;
            var meta = new TrackedPlayer[1 + tmCount];
            meta[0] = actor;
            for (int i = 0; i < tmCount; i++) meta[1 + i] = trackedTeammates[i];

            var ctx = new DirectDamageSimulationContext
            {
                Board = board,
                PlayerMeta = meta,
                Difficulty = difficulty,
                MapId = mapId,
                KnownBornTiles = knownBornTiles
            };

            var initPlayers = new DirectDamagePlayerSim[meta.Length];
            // R6-H1: Preserve ALL stacked Gourd/Brew healing on the landing tile regardless of which stop label won.
            int brewHeal = overrideBrewHeal.HasValue
                ? Math.Max(0, overrideBrewHeal.Value)
                : ResolveStackedBrewHeal(actor, actorCandidateLandId, candidateKind, tileStops, tileBrewHealTotals);

            // R6-H7: Apply confirmed ordinary landing HP effects (+2 on Heal/FillingStation/Born) and conservatively
            // widen & qualify BloodLoss (-2 / variable) or roadblock-contested ordinary heals!
            int confirmedLandHeal = 0;
            int optionalLandHeal = 0;
            int possibleLandDamage = 0;
            bool landingHpUncertain = false;
            string landingHpNote = string.Empty;
            if (!suppressLandTypeEffects)
            {
                int landType = 0;
                bool hasLandType = tileLandTypes != null && tileLandTypes.TryGetValue(actorCandidateLandId, out landType);
                bool hasRoadblockStop = actor != null && !actor.IgnoresRoadblocks &&
                    (candidateKind == LandingCandidateKind.ForcedRoadblock ||
                     candidateKind == LandingCandidateKind.ForcedReinforcedRoadblock ||
                     (tileStops != null && tileStops.TryGetValue(actorCandidateLandId, out var sf) &&
                      (sf & (TileStopFlags.ForcedRoadblock | TileStopFlags.ForcedReinforcedRoadblock)) != 0));
                bool isHealingLand =
                    (hasLandType && (landType == LandingEvaluationContext.LandTypeHeal ||
                                     landType == LandingEvaluationContext.LandTypeFillingStation ||
                                     landType == LandingEvaluationContext.LandTypeBorn)) ||
                    candidateKind == LandingCandidateKind.OptionalFillingStation ||
                    candidateKind == LandingCandidateKind.OptionalOwnBorn;
                if (isHealingLand)
                {
                    if (hasRoadblockStop)
                    {
                        optionalLandHeal = LandingEvaluationContext.OrdinaryLandingHealAmount;
                    }
                    else
                    {
                        confirmedLandHeal = LandingEvaluationContext.OrdinaryLandingHealAmount;
                    }
                }
                else if (hasLandType && landType == LandingEvaluationContext.LandTypeBloodLoss)
                {
                    possibleLandDamage = LandingEvaluationContext.BloodLossTileDamageAmount;
                    ctx.HasBloodLossLanding = true;
                }
            }

            long totalConfirmedHealLong = Math.Max(0L, (long)brewHeal) + Math.Max(0L, (long)confirmedLandHeal);
            int totalConfirmedHeal = (int)Math.Min((long)int.MaxValue, totalConfirmedHealLong);
            int totalMaxLandingHeal = (int)Math.Min((long)int.MaxValue, totalConfirmedHealLong + Math.Max(0L, (long)optionalLandHeal));
            ctx.ActorBrewHealApplied = totalConfirmedHeal;
            ctx.ActorMaxLandingHeal = totalMaxLandingHeal;
            ctx.LandingTileHpChangeUncertain = landingHpUncertain;
            ctx.LandingTileHpChangeNote = landingHpNote;

            for (int i = 0; i < meta.Length; i++)
            {
                var p = meta[i];
                int effLand = i == 0 ? actorCandidateLandId : p.LandId;
                bool initAlive = p.IsAlive && (!p.HasHp || p.Hp > 0);
                int hpMin = !initAlive ? 0 : (p.HasHp ? Math.Max(0, p.Hp) : 1);
                int hpMax = !initAlive ? 0 : (p.HasHp ? Math.Max(0, p.Hp) : (p.MaxHp > 0 ? p.MaxHp : int.MaxValue));
                // V13-R1-M2: Never substitute unknown MaxHp (<=0) with current Hp, or Whetstone <=50% becomes falsely inactive!
                int maxCap = p.MaxHp > 0 ? p.MaxHp : 0;
                bool posUnknown = effLand < 0 || (board != null && !board.Contains(effLand));
                if (i == 0 && initAlive && (totalConfirmedHeal > 0 || optionalLandHeal > 0 || possibleLandDamage > 0))
                {
                    ComputeActorLandingHpAfterEffects(
                        p, totalConfirmedHeal, optionalLandHeal, possibleLandDamage,
                        out hpMin, out hpMax, out _, out _);
                }
                bool initBreakableStealth = HasBreakableStealth(p);
                initPlayers[i] = new DirectDamagePlayerSim
                {
                    MinHp = hpMin,
                    MaxHp = hpMax,
                    MaxHpCap = maxCap,
                    HasHp = !initAlive || p.HasHp,
                    HasFiniteMaxHp = !initAlive || p.HasHp || p.MaxHp > 0,
                    EffectiveLandId = effLand,
                    // V13-R1-H7: Unplaced current tile is distinct from an unknown post-Crane Born tile!
                    BornUnknown = false,
                    UnknownCurrentTile = posUnknown,
                    FeasibleUnknownTiles = null,
                    ShieldActive = p.HasSkillDamageInvuln,
                    ShieldConsumed = false,
                    ShieldPossibleUnobserved = !p.HasCompleteBuffInventory && !p.HasSkillDamageInvuln,
                    HasGawuAttention = p.HasGawuAttentionMark,
                    GawuAttentionUncertain = !p.HasCompleteBuffInventory && !p.HasGawuAttentionMark,
                    HandMin = p.HasHandCardCount ? Math.Max(0, p.HandCardCount) : 0,
                    HandMax = p.HasHandCardCount ? Math.Max(0, p.HandCardCount) : int.MaxValue,
                    CrimeMin = p.HasCrimeNum ? Math.Max(0, p.CrimeNum) : 0,
                    CrimeMax = (p.HasCrimeNum && p.HasRawCrimeNum && p.HasCompleteBuffInventory) ? Math.Max(0, p.CrimeNum) : int.MaxValue,
                    CanHaveProblemStudent = ExactProblemStudentMarksOverride
                        ? p.HasProblemStudentMark
                        : (p.HasProblemStudentMark || !p.HasCompleteBuffInventory),
                    MustHaveProblemStudent = p.HasProblemStudentMark,
                    CanHaveStealth = initBreakableStealth,
                    MustHaveStealth = initBreakableStealth,
                    PossibleDead = !initAlive,
                    DirectDamagePossibleDead = false,
                    DirectDamageGuaranteedDead = false
                };
            }

            bool actorInitAlive = actor.IsAlive && (!actor.HasHp || actor.Hp > 0);
            if (!actorInitAlive)
            {
                ctx.HasBloodLossLanding = false;
                ctx.ActorBrewHealApplied = 0;
                ctx.ActorMaxLandingHeal = 0;
            }
            ctx.InitialActorMinHp = (actorInitAlive && actor.HasHp) ? initPlayers[0].MinHp : 0;
            int initBloodLossDmg = ctx.HasBloodLossLanding ? LandingEvaluationContext.BloodLossTileDamageAmount : 0;
            var rootHistory = new DirectDamageHistory
            {
                Players = initPlayers,
                ActorCumMinDmg = initBloodLossDmg,
                ActorCumMinDmgLong = initBloodLossDmg,
                ActorCumMaxDmg = initBloodLossDmg,
                ProbabilityWeight = 1.0,
                HasUncertainty = false,
                ActorAnyHit = initBloodLossDmg > 0
            };
            void AddInitialWorld(DirectDamageHistory world)
            {
                if (TryExpandInitialFiniteHpWorlds(ctx, world)) return;
                ctx.Frontier.Add(world);
                foreach (var player in world.Players)
                    if (!player.HasHp && player.MinHp < player.MaxHp)
                        ctx.HasUnexpandedUnknownHpInterval = true;
            }

            // A contested heal is all or nothing. Split before expanding other
            // players' HP so even an over-budget roster keeps the two endpoints.
            if (optionalLandHeal > 0 && actor.HasHp && actor.MaxHp > 0 && initPlayers[0].MinHp < initPlayers[0].MaxHp)
            {
                int fork = ++ctx.NextEpistemicForkId;
                var healed = rootHistory.Clone();
                healed.Players[0].MinHp = healed.Players[0].MaxHp;
                rootHistory.Players[0].MaxHp = rootHistory.Players[0].MinHp;
                rootHistory.ProbabilityWeight = healed.ProbabilityWeight = 0.5;
                rootHistory.HasWorldUncertainty = healed.HasWorldUncertainty = true;
                rootHistory.EpistemicPath = AppendEpistemicStep(null, fork, 0);
                healed.EpistemicPath = AppendEpistemicStep(null, fork, 1);
                AddInitialWorld(healed);
            }
            AddInitialWorld(rootHistory);
            foreach (var world in ctx.Frontier)
            {
                var initial = world.Players[0];
                if (initial.MinHp == initial.MaxHp && initial.MinHp > 0)
                    world.ActorDirectDamageToZero = (long)initial.MinHp + initBloodLossDmg;
            }
            return ctx;
        }

        /// <summary>
        /// A02: Unified landing-tile HP interval calculation shared by both empty-monster BloodLoss summaries
        /// and the full direct-damage simulator. Applies confirmed/optional healing and landing damage to BOTH
        /// known-HP and unknown-HP living intervals ([1, MaxHp] or [1, +inf)), deriving exact possible/certain lethality.
        /// </summary>
        internal static void ComputeActorLandingHpAfterEffects(
            TrackedPlayer actor,
            int confirmedHeal,
            int optionalHeal,
            int landDamage,
            out int hpMin,
            out int hpMax,
            out bool lethalRisk,
            out bool lethalCertain)
        {
            lethalRisk = false;
            lethalCertain = false;
            if (actor == null)
            {
                hpMin = 1;
                hpMax = int.MaxValue;
                return;
            }

            bool initAlive = actor.IsAlive && (!actor.HasHp || actor.Hp > 0);
            if (!initAlive)
            {
                hpMin = 0;
                hpMax = 0;
                return;
            }

            long preMin = actor.HasHp ? Math.Max(0L, (long)actor.Hp) : 1L;
            long preMax = actor.HasHp ? Math.Max(0L, (long)actor.Hp) : (actor.MaxHp > 0 ? (long)actor.MaxHp : (long)int.MaxValue);
            long confHeal = Math.Max(0L, (long)confirmedHeal);
            long optHeal = Math.Max(0L, (long)optionalHeal);
            int healedMin;
            int healedMax;
            if (actor.HasHp)
            {
                if (actor.MaxHp > 0)
                {
                    healedMin = (int)Math.Min((long)actor.MaxHp, preMin + confHeal);
                    healedMax = (int)Math.Min((long)actor.MaxHp, preMax + confHeal + optHeal);
                }
                else
                {
                    healedMin = (int)Math.Min((long)int.MaxValue, preMin);
                    healedMax = (int)Math.Min((long)int.MaxValue, preMax + confHeal + optHeal);
                }
            }
            else if (actor.MaxHp > 0)
            {
                // Living unknown-HP actor has pre-HP in [1, MaxHp]; confirmed heal raises lower bound up to MaxHp.
                healedMin = confHeal > 0L ? (int)Math.Min((long)actor.MaxHp, 1L + confHeal) : 1;
                healedMax = actor.MaxHp;
            }
            else
            {
                healedMin = 1;
                healedMax = int.MaxValue;
            }

            bool unboundedMax = !actor.HasHp && actor.MaxHp <= 0;
            if (landDamage > 0)
            {
                hpMin = Math.Max(1, healedMin - landDamage);
                hpMax = unboundedMax ? int.MaxValue : Math.Max(1, healedMax - landDamage);
                // Player KO during the monster round and lethal hints are disabled.
                lethalRisk = false;
                lethalCertain = false;
            }
            else
            {
                hpMin = healedMin;
                hpMax = healedMax;
            }
        }

        private const int MaxFiniteHpExpansionBudget = 24;
        private const int MaxCombatActorHpExactCap = 30;
        private const int MaxCombatActorHpExpansionBudget = 32;

        /// <summary>
        /// R6-L1 / R6-H3: When unknown-HP players (or unknown-MaxHp post-heal actor) have a small finite feasible
        /// HP product (&lt;= 24), expand exact point-HP worlds so consecutive skills (Whetstone breakpoints, victim
        /// selection, and cumulative damage/KO provenance) preserve joint correlation without fabricating probabilities.
        /// </summary>
        internal static EpistemicStep[] AppendEpistemicStep(EpistemicStep[] path, int forkId, int choiceId)
        {
            int len = path != null ? path.Length : 0;
            var next = new EpistemicStep[len + 1];
            if (len > 0) Array.Copy(path, next, len);
            next[len] = new EpistemicStep(forkId, choiceId);
            return next;
        }

        private static bool EpistemicPathEquals(EpistemicStep[] a, EpistemicStep[] b)
        {
            int la = a != null ? a.Length : 0;
            int lb = b != null ? b.Length : 0;
            if (la != lb) return false;
            for (int i = 0; i < la; i++)
            {
                if (!a[i].Equals(b[i])) return false;
            }
            return true;
        }

        private static bool TryExpandInitialFiniteHpWorlds(DirectDamageSimulationContext ctx, DirectDamageHistory root)
        {
            if (ctx == null || root == null || root.Players == null || root.Players.Length == 0)
                return false;

            var expandIndices = new List<int>(4);
            long totalWorlds = 1;
            for (int i = 0; i < root.Players.Length; i++)
            {
                var ps = root.Players[i];
                // A02 + Re-review #12 (#5): Include post-BloodLoss intervals starting at 0 (ps.MinHp >= 0) and track
                // finite MaxHp explicitly via HasFiniteMaxHp with 64-bit span math so MaxHp == int.MaxValue never overflows!
                if (ps.MinHp < ps.MaxHp && ps.HasFiniteMaxHp && ps.MinHp >= 0)
                {
                    long span = (long)ps.MaxHp - (long)ps.MinHp + 1L;
                    if (span <= 1L) continue;
                    if (span > MaxFiniteHpExpansionBudget)
                        return false;
                    totalWorlds *= span;
                    if (totalWorlds > MaxFiniteHpExpansionBudget)
                        return false;
                    expandIndices.Add(i);
                }
            }
            if (expandIndices.Count == 0 || totalWorlds <= 1)
                return false;

            double worldWeight = root.ProbabilityWeight / totalWorlds;
            var current = new List<DirectDamageHistory>(1) { root };
            for (int ei = 0; ei < expandIndices.Count; ei++)
            {
                int pi = expandIndices[ei];
                var next = new List<DirectDamageHistory>((int)totalWorlds);
                for (int ci = 0; ci < current.Count; ci++)
                {
                    var h = current[ci];
                    int lo = h.Players[pi].MinHp;
                    int hi = h.Players[pi].MaxHp;
                    long span = (long)hi - (long)lo + 1L;
                    for (long offset = 0L; offset < span; offset++)
                    {
                        int hp = (int)(lo + offset);
                        var branch = h.Clone();
                        branch.Players[pi].MinHp = hp;
                        branch.Players[pi].MaxHp = hp;
                        branch.Players[pi].HasHp = true;
                        branch.Players[pi].HasFiniteMaxHp = true;
                        bool deadAtStart = hp <= 0;
                        branch.Players[pi].PossibleDead = deadAtStart;
                        branch.Players[pi].DirectDamagePossibleDead = false;
                        branch.Players[pi].DirectDamageGuaranteedDead = false;
                        branch.HasWorldUncertainty = true;
                        branch.ProbabilityWeight = worldWeight;
                        branch.StochasticProb = root.StochasticProb;
                        next.Add(branch);
                    }
                }
                current = next;
            }
            int initForkId = ++ctx.NextEpistemicForkId;
            for (int ci = 0; ci < current.Count; ci++)
            {
                current[ci].EpistemicPath = AppendEpistemicStep(root.EpistemicPath, initForkId, ci);
            }
            ctx.Frontier.AddRange(current);
            return true;
        }

        /// <summary>
        /// Widens teammate and/or evaluated-actor HP bounds after an earlier monster's movement combat could strike them
        /// (Codex #3, R3-H1), preserving exact highest-HP target selection and lethal risk while keeping combat HP loss
        /// strictly separate from skill direct damage.
        /// </summary>
        public static void ApplyExternalCombatUncertainty(
            DirectDamageSimulationContext ctx,
            ulong possibleCombatVictimTeammateMask,
            bool actorPossibleCombatHit = false)
        {
            ApplyExternalCombatUncertainty(
                ctx,
                possibleCombatVictimTeammateMask,
                actorPossibleCombatLands: null,
                actorCombatAtUnknownPos: actorPossibleCombatHit,
                actorCombatAllPositions: actorPossibleCombatHit);
        }

        internal readonly struct ExternalCombatEncounter
        {
            public readonly bool ActorHit;
            public readonly ulong TeammateMask;
            public readonly double Probability;
            // The first defender, plus any other seats preceding a guaranteed actor fight.
            public readonly ulong GuaranteedTeammateMask;

            public ExternalCombatEncounter(
                bool actorHit,
                ulong teammateMask,
                double probability = -1.0,
                ulong firstTeammateMask = 0UL)
            {
                ActorHit = actorHit;
                TeammateMask = teammateMask;
                Probability = probability;
                GuaranteedTeammateMask = firstTeammateMask;
            }
        }

        internal readonly struct ExternalCombatWorld
        {
            // [0]=actor, [1..n-1]=teammates; int.MinValue=dead, int.MaxValue=untracked/wildcard, -1=unknown pos, >=0=tile
            public readonly int[] PlayerTiles;
            public readonly ExternalCombatEncounter[] Encounters;
            public readonly bool ActorHasKnownBornFallback;
            public readonly int RequiredOwnSkillMonsterIdx;
            public readonly HashSet<int> RequiredOwnSkillOrigins;
            public readonly bool RouteByMarks;
            public readonly bool HasCrimeMaskConstraint;
            public readonly bool HasRoutingMask;
            public readonly uint BreakableStealthBits;
            public readonly uint RequiredCrimePosMask;
            public readonly uint OrigCrimePosMask;
            public readonly int[] CrimeMaskDdPlayerIndices;
            public readonly bool HasExplicitActorHitBounds;
            public readonly double WorldActorMinHit;
            public readonly double WorldActorMaxHit;
            public readonly bool WorldActorMinPos;
            public readonly bool WorldActorMaxPos;
            public readonly bool WorldActorMinExact;
            public readonly bool WorldActorMaxExact;
            public readonly bool WorldHasExtraMinReduction;

            public ExternalCombatWorld(
                int[] playerTiles,
                ExternalCombatEncounter[] encounters,
                bool actorHasKnownBornFallback = false,
                int requiredOwnSkillMonsterIdx = -1,
                HashSet<int> requiredOwnSkillOrigins = null,
                bool hasCrimeMaskConstraint = false,
                uint requiredCrimePosMask = 0u,
                uint origCrimePosMask = 0u,
                int[] crimeMaskDdPlayerIndices = null,
                bool hasExplicitActorHitBounds = false,
                double worldActorMinHit = 0.0,
                double worldActorMaxHit = 0.0,
                bool worldActorMinPos = false,
                bool worldActorMaxPos = false,
                bool worldActorMinExact = false,
                bool worldActorMaxExact = false,
                bool worldHasExtraMinReduction = false,
                bool routeByMarks = false,
                bool hasRoutingMask = true,
                uint breakableStealthBits = 0u)
            {
                PlayerTiles = playerTiles;
                Encounters = encounters;
                ActorHasKnownBornFallback = actorHasKnownBornFallback;
                RequiredOwnSkillMonsterIdx = requiredOwnSkillMonsterIdx;
                RequiredOwnSkillOrigins = requiredOwnSkillOrigins;
                RouteByMarks = routeByMarks;
                HasCrimeMaskConstraint = hasCrimeMaskConstraint;
                HasRoutingMask = hasCrimeMaskConstraint && hasRoutingMask;
                BreakableStealthBits = hasCrimeMaskConstraint ? breakableStealthBits : 0u;
                RequiredCrimePosMask = requiredCrimePosMask;
                OrigCrimePosMask = origCrimePosMask;
                CrimeMaskDdPlayerIndices = crimeMaskDdPlayerIndices;
                HasExplicitActorHitBounds = hasExplicitActorHitBounds;
                WorldActorMinHit = worldActorMinHit;
                WorldActorMaxHit = worldActorMaxHit;
                WorldActorMinPos = worldActorMinPos;
                WorldActorMaxPos = worldActorMaxPos;
                WorldActorMinExact = worldActorMinExact;
                WorldActorMaxExact = worldActorMaxExact;
                WorldHasExtraMinReduction = worldHasExtraMinReduction;
            }
        }

        internal static bool MatchesWorldPlayerTiles(
            DirectDamageHistory h,
            int[] playerTiles,
            bool actorHasKnownBornFallback,
            IReadOnlyList<int> knownBornTiles)
        {
            if (playerTiles == null) return true;
            int len = Math.Min(h.Players.Length, playerTiles.Length);
            for (int p = 0; p < len; p++)
            {
                int wt = playerTiles[p];
                if (wt == int.MaxValue) continue; // untracked unplaced player: alive/dead agnostic
                var ps = h.Players[p];
                if (wt == int.MinValue)
                {
                    if (ps.IsGuaranteedAlive) return false;
                    continue;
                }
                // v1.4.0 + Re-review #11 (High #1): Forward movement assumes living teammates survive the round,
                // so a teammate KO'd in ddCtx (!ps.CanBeAlive for p > 0) must NOT reject the entire combat world
                // and suppress a guaranteed actor encounter (p == 0); teammate encounters are filtered per-teammate below!
                if (!ps.CanBeAlive)
                {
                    if (p == 0) return false;
                    continue;
                }
                if (wt >= 0)
                {
                    if (!ps.HasPositionUnknown && ps.EffectiveLandId != wt)
                        return false;
                }
                else
                {
                    if (ps.HasPositionUnknown) continue;
                    if (p == 0 && actorHasKnownBornFallback && knownBornTiles != null)
                    {
                        bool inKnown = false;
                        for (int ki = 0; ki < knownBornTiles.Count; ki++)
                        {
                            if (knownBornTiles[ki] == ps.EffectiveLandId) { inKnown = true; break; }
                        }
                        if (inKnown) continue;
                    }
                    return false;
                }
            }
            return true;
        }

        private static bool MatchesExternalCombatWorld(
            DirectDamageHistory h,
            ExternalCombatWorld w,
            IReadOnlyList<int> knownBornTiles)
        {
            // R6-M1: When this unplaced monster's own pre-walk skill ran at the same step, match ONLY
            // movement encounters derived from compatible origin sets (e.g. Jelly dist > 5 shield break
            // vs dist <= 2 movement reach can NEVER be combined on the same origin)!
            if (w.RequiredOwnSkillMonsterIdx >= 0 &&
                h.LastUnplacedSkillMonsterIdx == w.RequiredOwnSkillMonsterIdx &&
                h.LastUnplacedSkillOrigins != null &&
                w.RequiredOwnSkillOrigins != null &&
                !ReferenceEquals(h.LastUnplacedSkillOrigins, w.RequiredOwnSkillOrigins) &&
                !h.LastUnplacedSkillOrigins.Overlaps(w.RequiredOwnSkillOrigins))
            {
                return false;
            }
            if (!MatchesWorldPlayerTiles(h, w.PlayerTiles, w.ActorHasKnownBornFallback, knownBornTiles))
                return false;
            if (w.HasCrimeMaskConstraint && w.CrimeMaskDdPlayerIndices != null)
            {
                int count = w.CrimeMaskDdPlayerIndices.Length;
                for (int bit = 0; bit < count; bit++)
                {
                    int ddIdx = w.CrimeMaskDdPlayerIndices[bit];
                    if (ddIdx < 0 || ddIdx >= h.Players.Length) continue;
                    var dps = h.Players[ddIdx];
                    if (!dps.CanBeAlive) continue;
                    if ((w.BreakableStealthBits & (1u << bit)) != 0u)
                    {
                        bool wantBroken = (w.RequiredCrimePosMask & (1u << (8 + bit))) != 0u;
                        if (wantBroken ? dps.MustHaveStealth : !dps.CanHaveStealth) return false;
                    }
                    if (!w.HasRoutingMask) continue;
                    bool wantPos = (w.RequiredCrimePosMask & (1u << bit)) != 0u;
                    if (w.RouteByMarks)
                    {
                        if (wantPos ? !dps.CanHaveProblemStudent : dps.MustHaveProblemStudent) return false;
                        continue;
                    }
                    if (!dps.CrimeMutated)
                    {
                        bool origPos = (w.OrigCrimePosMask & (1u << bit)) != 0u;
                        if (wantPos != origPos) return false;
                        continue;
                    }
                    if (wantPos)
                    {
                        if (dps.CrimeMax <= 0) return false;
                    }
                    else
                    {
                        if (dps.CrimeMin > 0) return false;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// R3-H1 (Recheck #3): Applies movement-combat uncertainty ONLY from walk worlds whose FULL tracked-player
        /// position/liveness state matches each direct-damage history, AND branches per distinct tile encounter group
        /// (preserving stacked defenders who fight sequentially in the same encounter while preventing one monster
        /// from fighting two separate tiles in the same turn)!
        /// </summary>
        internal static void ApplyExternalCombatUncertainty(
            DirectDamageSimulationContext ctx,
            IReadOnlyList<ExternalCombatWorld> worlds,
            bool recordExpectedAttacks = false,
            double actorMinHitWhenAlive = 0.0,
            double actorMaxHitWhenAlive = 0.0,
            bool hasExtraMinReduction = false,
            bool expandSurvivingActorHp = true,
            int combatAttackerHeroId = 0,
            bool? actorMinHitPosOverride = null,
            bool? actorMaxHitPosOverride = null,
            bool? actorMinHitExactOverride = null,
            bool? actorMaxHitExactOverride = null)
        {
            if (ctx == null || worlds == null || worlds.Count == 0 || ctx.Frontier.Count == 0) return;
            bool baseMinPos = actorMinHitPosOverride ?? (actorMinHitWhenAlive > 0.0);
            bool baseMaxPos = actorMaxHitPosOverride ?? (actorMaxHitWhenAlive > 0.0);
            bool baseMinExact = actorMinHitExactOverride ?? (actorMinHitWhenAlive >= 1.0 - 1e-12);
            bool baseMaxExact = actorMaxHitExactOverride ?? (actorMaxHitWhenAlive >= 1.0 - 1e-12);

            List<DirectDamageHistory> branched = null;
            var matchedEncounters = new List<ExternalCombatEncounter>(4);
            var matchedAlternatives = new List<ExternalCombatWorld>(4);

            void CollectWorldEncounters(
                DirectDamageHistory hCur,
                ExternalCombatWorld wCur,
                List<ExternalCombatEncounter> dst)
            {
                if (wCur.Encounters == null || wCur.Encounters.Length == 0) return;
                for (int ei = 0; ei < wCur.Encounters.Length; ei++)
                {
                    var enc = wCur.Encounters[ei];
                    bool effActor = enc.ActorHit && hCur.Players.Length > 0 && hCur.Players[0].CanBeAlive;
                    ulong effTm = 0UL;
                    if (enc.TeammateMask != 0UL)
                    {
                        for (int ti = 0; ti + 1 < hCur.Players.Length && ti < 63; ti++)
                        {
                            if ((enc.TeammateMask & (1UL << ti)) != 0UL && hCur.Players[1 + ti].CanBeAlive)
                                effTm |= (1UL << ti);
                        }
                    }
                    if (!effActor && effTm == 0UL) continue;
                    int existIdx = -1;
                    for (int mi = 0; mi < dst.Count; mi++)
                    {
                        if (dst[mi].ActorHit == effActor &&
                            dst[mi].TeammateMask == effTm &&
                            dst[mi].GuaranteedTeammateMask == enc.GuaranteedTeammateMask)
                        {
                            existIdx = mi;
                            break;
                        }
                    }
                    if (existIdx >= 0)
                    {
                        var prev = dst[existIdx];
                        double combinedP = (prev.Probability >= 0.0 && enc.Probability >= 0.0) ? (prev.Probability + enc.Probability) : -1.0;
                        dst[existIdx] = new ExternalCombatEncounter(prev.ActorHit, prev.TeammateMask, combinedP, prev.GuaranteedTeammateMask);
                    }
                    else
                    {
                        dst.Add(new ExternalCombatEncounter(effActor, effTm, enc.Probability, enc.GuaranteedTeammateMask));
                    }
                }
            }

            void ApplyMatchedWorldEncounters(
                DirectDamageHistory hCur,
                List<ExternalCombatEncounter> encs,
                int matchedWorldCount,
                double effMinHit,
                double effMaxHit,
                bool effMinPos,
                bool effMaxPos,
                bool effMinExact,
                bool effMaxExact,
                bool effHasExtraMinRed,
                int hiIndex,
                int remainingHistories)
            {
                if (encs.Count == 0)
                {
                    branched?.Add(hCur);
                    return;
                }

                // Re-review #5 (High #2): When a single deterministic combat world supplies exact encounter
                // probabilities summing <= 1, branch the no-encounter survivor copy with exact mass (1 - sumP)
                // keeping teammate HP unmodified so a missed roll never injures a teammate!
                bool hasExactWeights = matchedWorldCount == 1;
                double sumEncProb = 0.0;
                for (int mi = 0; mi < encs.Count && hasExactWeights; mi++)
                {
                    if (encs[mi].Probability < 0.0) hasExactWeights = false;
                    else sumEncProb += encs[mi].Probability;
                }
                if (sumEncProb > 1.0 + 1e-9) hasExactWeights = false;
                double noEncProb = hasExactWeights ? Math.Max(0.0, 1.0 - sumEncProb) : 0.0;
                bool emitNoEncBranch = hasExactWeights && noEncProb > 1e-12;

                void CreditActorEncounter(DirectDamageHistory targetH, ExternalCombatEncounter contact)
                {
                    bool actorHit = contact.ActorHit;
                    double encProb = contact.Probability;
                    if (combatAttackerHeroId == MonsterDiceModel.HeroIdActingDean_1019 && hasExactWeights)
                    {
                        for (int pi = 0; pi < targetH.Players.Length; pi++)
                        {
                            if (pi == 0 ? !actorHit : (contact.GuaranteedTeammateMask & (1UL << (pi - 1))) == 0) continue;
                            var defender = targetH.Players[pi];
                            if (!defender.HasPositionUnknown && defender.IsGuaranteedAlive)
                                targetH.DeanCombatLandId = defender.EffectiveLandId;
                            break;
                        }
                    }
                    if (!recordExpectedAttacks || !actorHit) return;
                    double addMax = hasExactWeights
                        ? 1.0
                        : (encProb >= 0.0 ? Math.Max(0.0, Math.Min(1.0, encProb)) : effMaxHit);
                    double addMin = 0.0;
                    if (hCur.Players[0].IsGuaranteedAlive)
                    {
                        if (hasExactWeights)
                        {
                            addMin = !effHasExtraMinRed
                                ? 1.0
                                : (effMaxHit > 1e-15 ? Math.Max(0.0, Math.Min(1.0, effMinHit / effMaxHit)) : 0.0);
                        }
                        else
                        {
                            addMin = effMinHit;
                        }
                    }
                    targetH.ActorCumExpectedAttacksMin += addMin;
                    targetH.ActorCumExpectedAttacksMax += addMax;

                    double pMaxAdd = Math.Max(0.0, Math.Min(1.0, addMax));
                    double pMinAdd = Math.Max(0.0, Math.Min(pMaxAdd, addMin));
                    targetH.ActorMovementHitProbMax = 1.0 - (1.0 - targetH.ActorMovementHitProbMax) * (1.0 - pMaxAdd);
                    targetH.ActorMovementHitProbMin = 1.0 - (1.0 - targetH.ActorMovementHitProbMin) * (1.0 - pMinAdd);
                    if (pMaxAdd > 0.0 || (hasExactWeights ? encProb > 0.0 : effMaxPos))
                        targetH.ActorMovementHitMaxPos = true;
                    if (pMinAdd > 0.0 ||
                        (hasExactWeights && hCur.Players[0].IsGuaranteedAlive && (!effHasExtraMinRed || effMinPos)) ||
                        (!hasExactWeights && hCur.Players[0].IsGuaranteedAlive && effMinPos))
                        targetH.ActorMovementHitMinPos = true;
                    if (pMaxAdd >= 1.0 - 1e-12 && (hasExactWeights || effMaxExact))
                        targetH.ActorMovementHitMaxExact = true;
                    if (pMinAdd >= 1.0 - 1e-12 && hCur.Players[0].IsGuaranteedAlive &&
                        ((hasExactWeights && !effHasExtraMinRed) || (!hasExactWeights && effMinExact)))
                        targetH.ActorMovementHitMinExact = true;
                }

                // R6-H3 + Re-review #12 (#4) + Re-review #13 (#2): When movement combat can reduce the actor's surviving HP
                // across [1..MaxHp] and downstream direct-damage skills exist, expand ALL exact surviving integer HPs 1..MaxHp
                // up to MaxCombatActorHpExactCap (30, frontier budget <= 32). Above 30, retain the sound interval [1..MaxHp]
                // rather than an incomplete heuristic sample so reachable downstream skill hits are NEVER dropped!
                int actorExactExpandCap = (expandSurvivingActorHp && hCur.Players[0].HasHp && !hCur.Players[0].PossibleDead &&
                    hCur.Players[0].MaxHp > 1 && hCur.Players[0].MaxHp <= MaxCombatActorHpExactCap)
                    ? hCur.Players[0].MaxHp
                    : 0;
                int totalActorHpBranches = emitNoEncBranch ? 1 : 0;
                bool canExpandActorHp = false;
                for (int mi = 0; mi < encs.Count; mi++)
                {
                    var enc = encs[mi];
                    if (enc.ActorHit && actorExactExpandCap > 0)
                    {
                        totalActorHpBranches += actorExactExpandCap;
                        canExpandActorHp = true;
                    }
                    else
                    {
                        totalActorHpBranches += 1;
                    }
                }
                int currentOutCount = branched != null ? branched.Count : hiIndex;
                if (canExpandActorHp &&
                    (currentOutCount + totalActorHpBranches + remainingHistories) <= MaxCombatActorHpExpansionBudget)
                {
                    if (branched == null)
                    {
                        branched = new List<DirectDamageHistory>(ctx.Frontier.Count + totalActorHpBranches);
                        for (int prev = 0; prev < hiIndex; prev++) branched.Add(ctx.Frontier[prev]);
                    }
                    if (emitNoEncBranch)
                    {
                        var hNo = hCur.Clone();
                        hNo.ProbabilityWeight = hCur.ProbabilityWeight * noEncProb;
                        hNo.StochasticProb = hCur.StochasticProb * noEncProb;
                        if (combatAttackerHeroId == MonsterDiceModel.HeroIdActingDean_1019) hNo.DeanCombatLandId = -2;
                        branched.Add(hNo);
                    }
                    double encSplitW = hCur.ProbabilityWeight / encs.Count;
                    int encGroupForkId = (!hasExactWeights && encs.Count > 1) ? ++ctx.NextEpistemicForkId : 0;
                    for (int mi = 0; mi < encs.Count; mi++)
                    {
                        var enc = encs[mi];
                        double wThis = hasExactWeights ? (hCur.ProbabilityWeight * enc.Probability) : encSplitW;
                        double sThis = hasExactWeights ? (hCur.StochasticProb * enc.Probability) : hCur.StochasticProb;
                        if (hasExactWeights && wThis <= 1e-15) continue;
                        var basePath = encGroupForkId > 0
                            ? AppendEpistemicStep(hCur.EpistemicPath, encGroupForkId, mi)
                            : hCur.EpistemicPath;
                        bool definiteActorSteal = hasExactWeights && hCur.Players[0].IsGuaranteedAlive;
                        ulong definiteTmSteal = hasExactWeights ? enc.GuaranteedTeammateMask : 0UL;
                        if (enc.ActorHit && actorExactExpandCap > 0)
                        {
                            // Re-review #8 (Medium #2) + #12 (#4) + #13 (#2): Record all exact surviving point HPs 1..MaxHp
                            // as an epistemic fork inside the stochastic encounter branch (keeping StochasticProb = sThis).
                            int hpForkId = ++ctx.NextEpistemicForkId;
                            double hpW = wThis / actorExactExpandCap;
                            for (int hp = 1; hp <= actorExactExpandCap; hp++)
                            {
                                var eh = hCur.Clone();
                                eh.ProbabilityWeight = hpW;
                                eh.StochasticProb = sThis;
                                eh.EpistemicPath = AppendEpistemicStep(basePath, hpForkId, hp - 1);
                                eh.HasWorldUncertainty = true;
                                eh.RecordActorCombat();
                                CreditActorEncounter(eh, enc);
                                eh.Players[0].MinHp = hp;
                                eh.Players[0].MaxHp = hp;
                                eh.Players[0].HasFiniteMaxHp = true;
                                eh.Players[0].PossibleDead = false;
                                ApplyCombatCrimeMutation(ref eh.Players[0], combatAttackerHeroId, definiteActorSteal);
                                if (enc.TeammateMask != 0UL)
                                {
                                    ApplySurvivingTeammateCombatMask(eh.Players, enc.TeammateMask, combatAttackerHeroId, definiteTmSteal);
                                }
                                branched.Add(eh);
                            }
                        }
                        else
                        {
                            var eh = hCur.Clone();
                            eh.ProbabilityWeight = wThis;
                            eh.StochasticProb = sThis;
                            eh.EpistemicPath = basePath;
                            if (enc.ActorHit) eh.RecordActorCombat();
                            CreditActorEncounter(eh, enc);
                            if (enc.ActorHit)
                            {
                                if (eh.Players[0].MinHp > 1)
                                {
                                    eh.Players[0].MinHp = 1;
                                    eh.HasUncertainty = true;
                                }
                                ApplyCombatCrimeMutation(ref eh.Players[0], combatAttackerHeroId, definiteActorSteal);
                            }
                            if (enc.TeammateMask != 0UL)
                            {
                                ApplySurvivingTeammateCombatMask(eh.Players, enc.TeammateMask, combatAttackerHeroId, definiteTmSteal);
                                if (emitNoEncBranch) eh.HasUncertainty = true;
                            }
                            branched.Add(eh);
                        }
                    }
                    return;
                }

                if (encs.Count == 1 && !emitNoEncBranch)
                {
                    var enc = encs[0];
                    bool definiteActorSteal = hasExactWeights && hCur.Players[0].IsGuaranteedAlive;
                    ulong definiteTmSteal = hasExactWeights ? enc.GuaranteedTeammateMask : 0UL;
                    if (enc.ActorHit) hCur.RecordActorCombat();
                    CreditActorEncounter(hCur, enc);
                    if (enc.ActorHit)
                    {
                        if (hCur.Players[0].MinHp > 1)
                        {
                            hCur.Players[0].MinHp = 1;
                            hCur.HasUncertainty = true;
                        }
                        ApplyCombatCrimeMutation(ref hCur.Players[0], combatAttackerHeroId, definiteActorSteal);
                    }
                    if (enc.TeammateMask != 0UL)
                    {
                        ApplySurvivingTeammateCombatMask(hCur.Players, enc.TeammateMask, combatAttackerHeroId, definiteTmSteal);
                    }
                    branched?.Add(hCur);
                    return;
                }

                if (branched == null)
                {
                    branched = new List<DirectDamageHistory>(ctx.Frontier.Count + encs.Count + (emitNoEncBranch ? 1 : 0));
                    for (int prev = 0; prev < hiIndex; prev++) branched.Add(ctx.Frontier[prev]);
                }
                if (emitNoEncBranch)
                {
                    var hNo = hCur.Clone();
                    hNo.ProbabilityWeight = hCur.ProbabilityWeight * noEncProb;
                    hNo.StochasticProb = hCur.StochasticProb * noEncProb;
                    if (combatAttackerHeroId == MonsterDiceModel.HeroIdActingDean_1019) hNo.DeanCombatLandId = -2;
                    branched.Add(hNo);
                }
                double splitW = hCur.ProbabilityWeight / encs.Count;
                int multiForkId = (!hasExactWeights && encs.Count > 1) ? ++ctx.NextEpistemicForkId : 0;
                for (int mi = 0; mi < encs.Count; mi++)
                {
                    var enc = encs[mi];
                    double wThis = hasExactWeights ? (hCur.ProbabilityWeight * enc.Probability) : splitW;
                    double sThis = hasExactWeights ? (hCur.StochasticProb * enc.Probability) : hCur.StochasticProb;
                    if (hasExactWeights && wThis <= 1e-15) continue;
                    var eh = hCur.Clone();
                    eh.ProbabilityWeight = wThis;
                    eh.StochasticProb = sThis;
                    if (multiForkId > 0) eh.EpistemicPath = AppendEpistemicStep(hCur.EpistemicPath, multiForkId, mi);
                    if (enc.ActorHit) eh.RecordActorCombat();
                    CreditActorEncounter(eh, enc);
                    bool definiteActorSteal = hasExactWeights && hCur.Players[0].IsGuaranteedAlive;
                    ulong definiteTmSteal = hasExactWeights ? enc.GuaranteedTeammateMask : 0UL;
                    if (enc.ActorHit)
                    {
                        if (eh.Players[0].MinHp > 1)
                        {
                            eh.Players[0].MinHp = 1;
                            eh.HasUncertainty = true;
                        }
                        ApplyCombatCrimeMutation(ref eh.Players[0], combatAttackerHeroId, definiteActorSteal);
                    }
                    if (enc.TeammateMask != 0UL)
                    {
                        ApplySurvivingTeammateCombatMask(eh.Players, enc.TeammateMask, combatAttackerHeroId, definiteTmSteal);
                        if (emitNoEncBranch) eh.HasUncertainty = true;
                    }
                    branched.Add(eh);
                }
            }

            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                var h = ctx.Frontier[hi];
                int remainingHistories = ctx.Frontier.Count - hi - 1;
                matchedEncounters.Clear();
                matchedAlternatives.Clear();
                int matchedWorlds = 0;
                bool anyEncounter = false;
                for (int wi = 0; wi < worlds.Count; wi++)
                {
                    var w = worlds[wi];
                    if (!MatchesExternalCombatWorld(h, w, ctx.KnownBornTiles)) continue;
                    // Crime and haste alternatives each carry a complete distribution.
                    // Even a stationary outcome competes with the moving alternative.
                    bool hasEncounters = w.Encounters != null && w.Encounters.Length > 0;
                    anyEncounter |= hasEncounters;
                    if (w.HasCrimeMaskConstraint || w.HasExplicitActorHitBounds)
                    {
                        matchedAlternatives.Add(w);
                    }
                    else if (hasEncounters)
                    {
                        matchedWorlds++;
                        CollectWorldEncounters(h, w, matchedEncounters);
                    }
                }

                if (!anyEncounter)
                {
                    branched?.Add(h);
                    continue;
                }
                if (matchedAlternatives.Count > 0 && matchedWorlds == 0)
                {
                    if (matchedAlternatives.Count == 1)
                    {
                        var mw = matchedAlternatives[0];
                        CollectWorldEncounters(h, mw, matchedEncounters);
                        ApplyMatchedWorldEncounters(
                            h, matchedEncounters, matchedWorldCount: 1,
                            mw.HasExplicitActorHitBounds ? mw.WorldActorMinHit : actorMinHitWhenAlive,
                            mw.HasExplicitActorHitBounds ? mw.WorldActorMaxHit : actorMaxHitWhenAlive,
                            mw.HasExplicitActorHitBounds ? mw.WorldActorMinPos : baseMinPos,
                            mw.HasExplicitActorHitBounds ? mw.WorldActorMaxPos : baseMaxPos,
                            mw.HasExplicitActorHitBounds ? mw.WorldActorMinExact : baseMinExact,
                            mw.HasExplicitActorHitBounds ? mw.WorldActorMaxExact : baseMaxExact,
                            mw.HasExplicitActorHitBounds ? mw.WorldHasExtraMinReduction : hasExtraMinReduction,
                            hi, remainingHistories);
                    }
                    else
                    {
                        if (branched == null)
                        {
                            branched = new List<DirectDamageHistory>(ctx.Frontier.Count + matchedAlternatives.Count * 2);
                            for (int prev = 0; prev < hi; prev++) branched.Add(ctx.Frontier[prev]);
                        }
                        int alternativeForkId = ++ctx.NextEpistemicForkId;
                        double cwWeight = h.ProbabilityWeight / matchedAlternatives.Count;
                        for (int ci = 0; ci < matchedAlternatives.Count; ci++)
                        {
                            var mw = matchedAlternatives[ci];
                            var hw = h.Clone();
                            hw.ProbabilityWeight = cwWeight;
                            hw.StochasticProb = h.StochasticProb;
                            hw.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, alternativeForkId, ci);
                            hw.HasWorldUncertainty = true;
                            if (mw.CrimeMaskDdPlayerIndices != null)
                            {
                                for (int bit = 0; bit < mw.CrimeMaskDdPlayerIndices.Length; bit++)
                                {
                                    int ddIdx = mw.CrimeMaskDdPlayerIndices[bit];
                                    if (ddIdx < 0 || ddIdx >= hw.Players.Length) continue;
                                    ref var dps = ref hw.Players[ddIdx];
                                    if (!dps.CanBeAlive) continue;
                                    if ((mw.BreakableStealthBits & (1u << bit)) != 0u)
                                    {
                                        bool wantBroken = (mw.RequiredCrimePosMask & (1u << (8 + bit))) != 0u;
                                        dps.CanHaveStealth = dps.MustHaveStealth = !wantBroken;
                                    }
                                    if (!mw.HasRoutingMask) continue;
                                    bool wantPos = (mw.RequiredCrimePosMask & (1u << bit)) != 0u;
                                    if (mw.RouteByMarks)
                                    {
                                        dps.CanHaveProblemStudent = dps.MustHaveProblemStudent = wantPos;
                                        continue;
                                    }
                                    if (!dps.CrimeMutated) continue;
                                    if (wantPos)
                                    {
                                        if (dps.CrimeMin < 1) dps.CrimeMin = 1;
                                    }
                                    else
                                    {
                                        dps.CrimeMax = 0;
                                    }
                                }
                            }
                            matchedEncounters.Clear();
                            CollectWorldEncounters(hw, mw, matchedEncounters);
                            ApplyMatchedWorldEncounters(
                                hw, matchedEncounters, matchedWorldCount: 1,
                                mw.HasExplicitActorHitBounds ? mw.WorldActorMinHit : actorMinHitWhenAlive,
                                mw.HasExplicitActorHitBounds ? mw.WorldActorMaxHit : actorMaxHitWhenAlive,
                                mw.HasExplicitActorHitBounds ? mw.WorldActorMinPos : baseMinPos,
                                mw.HasExplicitActorHitBounds ? mw.WorldActorMaxPos : baseMaxPos,
                                mw.HasExplicitActorHitBounds ? mw.WorldActorMinExact : baseMinExact,
                                mw.HasExplicitActorHitBounds ? mw.WorldActorMaxExact : baseMaxExact,
                                mw.HasExplicitActorHitBounds ? mw.WorldHasExtraMinReduction : hasExtraMinReduction,
                                hi, remainingHistories);
                        }
                    }
                    continue;
                }

                for (int ci = 0; ci < matchedAlternatives.Count; ci++)
                {
                    matchedWorlds++;
                    CollectWorldEncounters(h, matchedAlternatives[ci], matchedEncounters);
                }

                ApplyMatchedWorldEncounters(
                    h, matchedEncounters, matchedWorlds,
                    actorMinHitWhenAlive, actorMaxHitWhenAlive,
                    baseMinPos, baseMaxPos, baseMinExact, baseMaxExact,
                    hasExtraMinReduction, hi, remainingHistories);
            }
            if (branched != null)
                CompressFrontier(ctx, branched);
        }

        /// <summary>
        /// v1.4.0 (A03): Apply the surviving-teammate assumption at the movement-to-skill handoff — widen a living
        /// teammate's HP lower bound down to 1 (preserving highest/lowest-HP &amp; Whetstone targeting bounds) while
        /// keeping them alive in subsequent target selection.
        /// </summary>
        private static void ApplyCombatCrimeMutation(ref DirectDamagePlayerSim ps, int attackerHeroId, bool definiteSteal = false)
        {
            if (!ps.CanBeAlive) return;
            if (attackerHeroId == MonsterDiceModel.HeroIdSinTeapot_1069)
            {
                // 106911 unconditionally steals 1 【罪证】 after an active challenge.
                // Under v1.4.0's no-combat-KO policy, counter-kill crime gains (106912/106711/106811) are excluded.
                int prevMin = ps.CrimeMin;
                int prevMax = ps.CrimeMax;
                if (ps.CrimeMin > 0) ps.CrimeMin--;
                if (definiteSteal && ps.CrimeMax > 0 && ps.CrimeMax < int.MaxValue) ps.CrimeMax--;
                if (ps.CrimeMin != prevMin || ps.CrimeMax != prevMax) ps.CrimeMutated = true;
            }
            else if (attackerHeroId == MonsterDiceModel.HeroIdSecurityOfficer_1018 && ps.CanHaveProblemStudent)
            {
                // 101811 removes 【问题学生】 (Buff 2101001) from the challenged target after combat.
                ps.MustHaveProblemStudent = false;
                if (definiteSteal) ps.CanHaveProblemStudent = false;
            }
        }

        private static void ApplySurvivingTeammateCombatMask(
            DirectDamagePlayerSim[] players,
            ulong tmMask,
            int attackerHeroId = 0,
            ulong definiteStealMask = 0UL)
        {
            if (players == null || tmMask == 0UL) return;
            for (int ti = 0; ti + 1 < players.Length && ti < 63; ti++)
            {
                if ((tmMask & (1UL << ti)) == 0UL) continue;
                ref var ps = ref players[1 + ti];
                if (ps.CanBeAlive)
                {
                    if (ps.MinHp > 1) ps.MinHp = 1;
                    ApplyCombatCrimeMutation(ref ps, attackerHeroId, (definiteStealMask & (1UL << ti)) != 0UL);
                }
            }
        }

        /// <summary>
        /// R3-H1 (Recheck): Applies surviving-actor movement combat injury ONLY to direct-damage histories whose
        /// actor tile actually matched a state where the monster had positive movement-combat support against the actor,
        /// preventing mutually exclusive pre-/post-Crane histories from bleeding combat loss into unrelated branches!
        /// </summary>
        internal static void ApplyExternalCombatUncertainty(
            DirectDamageSimulationContext ctx,
            ulong possibleCombatVictimTeammateMask,
            HashSet<int> actorPossibleCombatLands,
            bool actorCombatAtUnknownPos,
            bool actorCombatAllPositions = false)
        {
            bool anyActorCombat = actorCombatAllPositions || actorCombatAtUnknownPos ||
                (actorPossibleCombatLands != null && actorPossibleCombatLands.Count > 0);
            if (ctx == null || (possibleCombatVictimTeammateMask == 0UL && !anyActorCombat)) return;
            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                var h = ctx.Frontier[hi];
                if (anyActorCombat && h.Players.Length > 0 && h.Players[0].CanBeAlive)
                {
                    bool actorHitInHistory = actorCombatAllPositions ||
                        (h.Players[0].HasPositionUnknown
                            ? actorCombatAtUnknownPos
                            : (actorPossibleCombatLands != null && actorPossibleCombatLands.Contains(h.Players[0].EffectiveLandId)));
                    if (actorHitInHistory)
                    {
                        // R3-H1 + R4-M4: Earlier movement combat can injure a surviving evaluated actor down to 1 HP while leaving
                        // MaxHp unchanged; only mark ActorCombatPossible when combat actually lowers MinHp (so combat
                        // never masks an already-pure direct-damage KO when MinHp was already <= 1)!
                        if (h.Players[0].MinHp > 1)
                        {
                            h.Players[0].MinHp = 1;
                            h.RecordActorCombat();
                        }
                    }
                }
                ApplySurvivingTeammateCombatMask(h.Players, possibleCombatVictimTeammateMask);
            }
        }

        private static bool InPartnerRange(BoardGraph board, int a, int b)
        {
            int d = Math.Min(LandingThreatSkillSimulator.DirectedDistance(board, a, b),
                             LandingThreatSkillSimulator.DirectedDistance(board, b, a));
            return d >= 0 && d <= MonsterDiceModel.Partner306ReduceMaxRange;
        }

        internal static void ResolvePartner306ReduceBounds(
            DirectDamageSimulationContext ctx,
            DirectDamageHistory h,
            int playerIdx,
            out int minReduce,
            out int maxReduce,
            MonsterState hitConditionCaster = null,
            IReadOnlyCollection<int> hitConditionAllowedTiles = null)
        {
            minReduce = 0;
            maxReduce = 0;
            if (ctx == null || h == null || ctx.Board == null || playerIdx < 0 || playerIdx >= ctx.PlayerMeta.Length)
                return;
            var meta = ctx.PlayerMeta[playerIdx];
            if (!meta.HasPartner306ReduceBuff) return;
            var ps = h.Players[playerIdx];
            bool filterSelfByCaster = hitConditionCaster != null &&
                hitConditionCaster.CurrentLandId >= 0 &&
                ctx.Board.Contains(hitConditionCaster.CurrentLandId) &&
                hitConditionCaster.HeroId != MonsterDiceModel.HeroIdPirateBoss_1004 &&
                hitConditionCaster.HeroId != MonsterDiceModel.HeroIdOmen_1038 &&
                hitConditionCaster.HeroId != MonsterDiceModel.HeroIdChaos_1039 &&
                hitConditionCaster.HeroId != MonsterDiceModel.HeroIdPinata_1040;
            HashSet<int> allowedSelfSet = null;
            if (hitConditionAllowedTiles != null && hitConditionAllowedTiles.Count > 0)
            {
                allowedSelfSet = hitConditionAllowedTiles as HashSet<int> ?? new HashSet<int>(hitConditionAllowedTiles);
            }
            IReadOnlyList<int> CollectFeasibleTiles(DirectDamagePlayerSim pSim, bool applyCasterRange, bool applyAllowedSet)
            {
                if (!pSim.HasPositionUnknown && pSim.EffectiveLandId >= 0 && ctx.Board.Contains(pSim.EffectiveLandId))
                    return new[] { pSim.EffectiveLandId };
                IReadOnlyList<int> raw;
                if (pSim.FeasibleUnknownTiles != null && pSim.FeasibleUnknownTiles.Count > 0)
                {
                    raw = new List<int>(pSim.FeasibleUnknownTiles);
                }
                else if (pSim.BornUnknown && !pSim.UnknownCurrentTile && ctx.KnownBornTiles != null && ctx.KnownBornTiles.Count > 0)
                {
                    raw = ctx.KnownBornTiles;
                }
                else
                {
                    var all = new List<int>();
                    foreach (var n in ctx.Board.ActiveNodes()) all.Add(n.Id);
                    raw = all;
                }
                if (!applyCasterRange && !applyAllowedSet) return raw;
                // V13-R1-H2: On the HIT branch of a ranged skill or Piñata route, a hidden victim MUST occupy
                // a tile inside the caster's range / on the Piñata route — exclude off-range / off-route tiles!
                var filtered = new List<int>(raw.Count);
                for (int ri = 0; ri < raw.Count; ri++)
                {
                    int tid = raw[ri];
                    if (applyAllowedSet && !allowedSelfSet.Contains(tid)) continue;
                    if (applyCasterRange)
                    {
                        int d = LandingThreatSkillSimulator.DirectedDistance(ctx.Board, hitConditionCaster.CurrentLandId, tid);
                        if (!MatchesHeroRange(hitConditionCaster.HeroId, d)) continue;
                    }
                    filtered.Add(tid);
                }
                return filtered.Count > 0 ? filtered : raw;
            }
            IReadOnlyList<int> selfTiles = null;
            for (int ti = 0; ti < ctx.PlayerMeta.Length; ti++)
            {
                if (ti == playerIdx) continue;
                if (ctx.PlayerMeta[ti].HeroId != MonsterDiceModel.HeroIdPartner306) continue;
                var partner = h.Players[ti];
                if (!partner.CanBeAlive) continue;
                bool selfPosKnown = !ps.HasPositionUnknown && ps.EffectiveLandId >= 0 && ctx.Board.Contains(ps.EffectiveLandId);
                bool partnerPosKnown = !partner.HasPositionUnknown && partner.EffectiveLandId >= 0 && ctx.Board.Contains(partner.EffectiveLandId);
                if (selfPosKnown && partnerPosKnown)
                {
                    if (InPartnerRange(ctx.Board, ps.EffectiveLandId, partner.EffectiveLandId))
                    {
                        maxReduce = 1;
                        if (partner.IsGuaranteedAlive)
                        {
                            minReduce = 1;
                            return;
                        }
                    }
                    continue;
                }
                // V13-R1-H2: Evaluate Partner 306 range <= 4 across exact feasible tiles (never assume out-of-range
                // when every feasible tile on the board lies within reduction range, e.g. 4-tile cycles or Loudmouth/Piñata hit!).
                if (selfTiles == null) selfTiles = CollectFeasibleTiles(ps, filterSelfByCaster, allowedSelfSet != null);
                var partnerTiles = CollectFeasibleTiles(partner, false, false);
                if (selfTiles.Count == 0 || partnerTiles.Count == 0)
                {
                    maxReduce = 1;
                    continue;
                }
                bool anyIn = false, allIn = true;
                for (int si = 0; si < selfTiles.Count; si++)
                {
                    int sTile = selfTiles[si];
                    for (int pi = 0; pi < partnerTiles.Count; pi++)
                    {
                        int pTile = partnerTiles[pi];
                        if (InPartnerRange(ctx.Board, sTile, pTile)) anyIn = true;
                        else allIn = false;
                        if (anyIn && !allIn) break;
                    }
                    if (anyIn && !allIn) break;
                }
                if (anyIn) maxReduce = 1;
                if (anyIn && allIn && partner.IsGuaranteedAlive)
                {
                    minReduce = 1;
                    return;
                }
            }
        }

        internal static void ApplySingleHitToPlayer(
            TrackedPlayer meta,
            ref DirectDamagePlayerSim ps,
            int baseDamage,
            int distanceSteps,
            int mapId,
            out int minDmg,
            out int maxDmg,
            int extraPartnerReduceMin = 0,
            int extraPartnerReduceMax = 0,
            bool assumeSurvivesRound = true)
        {
            ApplySingleHitToPlayerBounds(
                meta, ref ps, baseDamage, baseDamage, distanceSteps, mapId,
                out minDmg, out maxDmg, out _, extraPartnerReduceMin, extraPartnerReduceMax,
                unboundedUpper: false, assumeSurvivesRound: assumeSurvivesRound);
        }

        internal static void ApplySingleHitToPlayer(
            TrackedPlayer meta,
            ref DirectDamagePlayerSim ps,
            int baseDamage,
            int distanceSteps,
            int mapId,
            out int minDmg,
            out int maxDmg,
            out long minDmgLong,
            int extraPartnerReduceMin = 0,
            int extraPartnerReduceMax = 0,
            bool assumeSurvivesRound = true)
        {
            ApplySingleHitToPlayerBounds(
                meta, ref ps, baseDamage, baseDamage, distanceSteps, mapId,
                out minDmg, out maxDmg, out minDmgLong, extraPartnerReduceMin, extraPartnerReduceMax,
                unboundedUpper: false, assumeSurvivesRound: assumeSurvivesRound);
        }

        internal static void ApplySingleHitToPlayerBounds(
            TrackedPlayer meta,
            ref DirectDamagePlayerSim ps,
            int baseDamageMin,
            int baseDamageMax,
            int distanceSteps,
            int mapId,
            out int minDmg,
            out int maxDmg,
            int extraPartnerReduceMin = 0,
            int extraPartnerReduceMax = 0,
            bool unboundedUpper = false,
            bool assumeSurvivesRound = true)
        {
            ApplySingleHitToPlayerBounds(
                meta, ref ps, baseDamageMin, baseDamageMax, distanceSteps, mapId,
                out minDmg, out maxDmg, out _, extraPartnerReduceMin, extraPartnerReduceMax,
                unboundedUpper: unboundedUpper, assumeSurvivesRound: assumeSurvivesRound);
        }

        internal static void ApplySingleHitToPlayerBounds(
            TrackedPlayer meta,
            ref DirectDamagePlayerSim ps,
            int baseDamageMin,
            int baseDamageMax,
            int distanceSteps,
            int mapId,
            out int minDmg,
            out int maxDmg,
            out long minDmgLong,
            int extraPartnerReduceMin = 0,
            int extraPartnerReduceMax = 0,
            bool unboundedUpper = false,
            bool assumeSurvivesRound = true)
        {
            ApplyHitWithHpEndpoints(meta, ref ps, baseDamageMin, baseDamageMax, distanceSteps, mapId,
                out minDmg, out maxDmg, out minDmgLong, extraPartnerReduceMin, extraPartnerReduceMax,
                unboundedUpper, assumeSurvivesRound);
        }

        // Accumulate each hit, including individual hits of a multi-stage skill.
        // The card still uses the per-hit range independently of the correlated total.
        private static DirectDamageSubtotal ApplyHistoryHit(
            DirectDamageSimulationContext ctx, DirectDamageHistory history, int victimIndex,
            int baseMin, int baseMax, int distance, out int minDmg, out int maxDmg, out long minDmgLong,
            int partnerMin, int partnerMax, bool unboundedUpper = false,
            bool assumeSurvivesRound = true, bool mayMiss = false,
            DirectDamageSubtotal? subtotal = null, bool isCrane = false)
        {
            ref var victim = ref history.Players[victimIndex];
            int priorMinHp = victim.MinHp;
            int priorMaxHp = victim.MaxHp;
            var endpoints = ApplyHitWithHpEndpoints(ctx.PlayerMeta[victimIndex], ref victim,
                baseMin, baseMax, distance, ctx.MapId, out minDmg, out maxDmg, out minDmgLong,
                partnerMin, partnerMax, unboundedUpper, assumeSurvivesRound);
            if (victimIndex != 0) return subtotal.GetValueOrDefault();

            long lower = history.ActorCumMinDmgLong;
            int upper = history.ActorCumMaxDmg;
            long hitMin = minDmgLong;
            int hitMax = maxDmg;
            long hpBudget = history.ActorDirectDamageToZero;
            if (hpBudget > 0 && !unboundedUpper && !history.ActorHasUnboundedDamage)
            {
                // Without combat, every HP lost so far is direct damage. Whetstone
                // changes the next hit by at most one at its half-HP threshold.
                if (!history.ActorCombatPossible)
                {
                    lower = Math.Max(lower, hpBudget - priorMaxHp);
                    hitMin = endpoints.MinAtMaxHp;
                }

                // Combat may reduce HP further, never raise it. A prior total that
                // already reached half HP cannot precede an unmitigated hit.
                if (priorMinHp > 1) upper = (int)Math.Min(upper, Math.Max(0L, hpBudget - priorMinHp));
                if (hpBudget - upper <= victim.MaxHpCap / 2) hitMax = endpoints.MaxAtMinHp;
            }
            history.ActorCumMinDmgLong = mayMiss ? lower : SaturatingAddLong(lower, hitMin);
            history.ActorCumMinDmg = (int)Math.Min(int.MaxValue, history.ActorCumMinDmgLong);
            history.ActorCumMaxDmg = SaturatingAdd(upper, hitMax);

            int threshold = victim.MaxHpCap / 2;
            int BoundedHp(int hp, int fallback) => hp == 0
                ? fallback : Math.Max(priorMinHp, Math.Min(hp, priorMaxHp));
            long floor = minDmgLong;
            int ceiling = maxDmg;
            long LeastDamage(int hp) => mayMiss ? 0L : (hp > threshold ? endpoints.MinAtMaxHp : floor);
            int MostDamage(int hp) => hp <= threshold ? endpoints.MaxAtMinHp : ceiling;
            int Remaining(int hp, long damage) => damage >= hp ? 1 : hp - (int)damage;

            // Between Cranes the smallest subtotal follows the largest intervening
            // hit and vice versa. Evaluate that hit at the HP on its own path.
            if (history.ActorCraneAnyHit)
                history.CraneDamage.ConstrainToHp(priorMinHp, priorMaxHp);
            if (!isCrane && history.ActorCraneAnyHit)
            {
                ref var crane = ref history.CraneDamage;
                int minPath = BoundedHp(crane.HpAtMin, priorMinHp);
                long maxPath = Math.Min(crane.HpAtMax ?? priorMaxHp, priorMaxHp);
                crane.HpAtMin = unboundedUpper ? 1 : Remaining(minPath, MostDamage(minPath));
                crane.HpAtMax = maxPath - LeastDamage((int)Math.Max(1L, maxPath));
            }
            if (!isCrane && !subtotal.HasValue) return default;
            var sum = isCrane ? history.CraneDamage : subtotal.Value;
            if (!isCrane) sum.ConstrainToHp(priorMinHp, priorMaxHp);
            int low = BoundedHp(sum.HpAtMin, priorMinHp);
            long high = Math.Min(sum.HpAtMax ?? priorMaxHp, priorMaxHp);
            long min = LeastDamage(low);
            int max = MostDamage((int)Math.Max(1L, high));
            sum.MinLong = SaturatingAddLong(sum.MinLong, min);
            sum.Max = SaturatingAdd(sum.Max, max);
            sum.HpAtMin = Remaining(low, min);
            sum.HpAtMax = high - max;
            if (isCrane) history.CraneDamage = sum;
            return sum;
        }

        // Whetstone can make the minimum per-hit damage occur at the lowest HP.
        // The opposite endpoints bound cumulative damage when earlier damage determined HP.
        private static (long MinAtMaxHp, int MaxAtMinHp) ApplyHitWithHpEndpoints(
            TrackedPlayer meta,
            ref DirectDamagePlayerSim ps,
            int baseDamageMin,
            int baseDamageMax,
            int distanceSteps,
            int mapId,
            out int minDmg,
            out int maxDmg,
            out long minDmgLong,
            int extraPartnerReduceMin = 0,
            int extraPartnerReduceMax = 0,
            bool unboundedUpper = false,
            bool assumeSurvivesRound = true)
        {
            minDmgLong = 0L;
            if (baseDamageMax <= 0 && !unboundedUpper)
            {
                minDmg = 0;
                maxDmg = 0;
                return default;
            }
            int effBaseMin = baseDamageMin > 0 ? baseDamageMin : 0;
            int effBaseMax = baseDamageMax >= effBaseMin ? baseDamageMax : effBaseMin;

            if (ps.ShieldActive)
            {
                // 1071101 (阿兰娜圣盾): blocks this hit completely (0 dmg) and is consumed for subsequent hits!
                ps.ShieldActive = false;
                ps.ShieldConsumed = true;
                minDmg = 0;
                maxDmg = 0;
                return default;
            }

            bool allowUnobsTc = !meta.HasCompleteBuffInventory && (mapId <= 0 || mapId == 82016);
            bool allowUnobsMapShield = !meta.HasCompleteBuffInventory && (mapId <= 0 || mapId == 82017);
            bool hasUncondMinus = meta.HasSkillDamageMinusOne &&
                                  !meta.HasWhetstoneBuff &&
                                  !meta.HasWhetstoneActiveBuff &&
                                  !meta.HasNancyFirewallBuff;
            long baseExtraFlat = meta.SkillDamageExtraFlatReduction > 0 ? meta.SkillDamageExtraFlatReduction : 0L;
            long totalExtraFlatRedMin = baseExtraFlat + (extraPartnerReduceMin > 0 ? extraPartnerReduceMin : 0L);
            long totalExtraFlatRedMax = baseExtraFlat + Math.Max(extraPartnerReduceMin > 0 ? extraPartnerReduceMin : 0L, extraPartnerReduceMax > 0 ? extraPartnerReduceMax : 0L);
            int vulnStacks = meta.SkillDamageVulnStacks > 0 ? meta.SkillDamageVulnStacks : (meta.HasSkillDamageVuln ? 1 : 0);

            // R4-M3 + R4-L1 + Re-review #12 (#5): Always pass tightened surviving HP bounds (using HasFiniteMaxHp
            // so known MaxHp == int.MaxValue is never confused with unbounded MaxHp == 0!).
            int effPreHpMin = Math.Max(1, ps.MinHp);
            int effPreHpMax = ps.HasHp ? ps.MaxHp : (ps.HasFiniteMaxHp ? ps.MaxHp : 0);
            MonsterDiceModel.GetFeasibleSkillDamageBounds(
                effBaseMin,
                hasCompleteBuffInventory: meta.HasCompleteBuffInventory,
                hasActiveShield1071101: false,
                hasMapMinusTwo8000001: meta.HasMapDamageMinusTwo,
                hasUnconditionalMinusOne: hasUncondMinus,
                hasWhetstone50082: meta.HasWhetstoneBuff,
                hasWhetstoneActive5008202: meta.HasWhetstoneActiveBuff,
                preHpMin: effPreHpMin,
                preHpMax: effPreHpMax,
                maxHp: ps.MaxHpCap,
                hasNancyFirewall1201202: meta.HasNancyFirewallBuff,
                hasNancyPassive1201301: meta.HasNancyPvePassiveBuff,
                distanceSteps: distanceSteps,
                hasVulnPlusOne2000801: meta.HasSkillDamageVuln,
                hasTrueCulpritPlusTwo10671302: meta.HasTrueCulpritMark,
                allowUnobservedTrueCulprit: allowUnobsTc,
                allowUnobservedMapMinusTwo: allowUnobsMapShield,
                extraFlatReductionMin: totalExtraFlatRedMin,
                extraFlatReductionMax: totalExtraFlatRedMax,
                vulnPlusOneStacks: vulnStacks,
                out minDmg,
                out maxDmg,
                out long rawMinDmgLong,
                hasMarkNumVulnerability: meta.MarkNum > 0);

            if (effBaseMax != effBaseMin)
            {
                MonsterDiceModel.GetFeasibleSkillDamageBounds(
                    effBaseMax,
                    hasCompleteBuffInventory: meta.HasCompleteBuffInventory,
                    hasActiveShield1071101: false,
                    hasMapMinusTwo8000001: meta.HasMapDamageMinusTwo,
                    hasUnconditionalMinusOne: hasUncondMinus,
                    hasWhetstone50082: meta.HasWhetstoneBuff,
                    hasWhetstoneActive5008202: meta.HasWhetstoneActiveBuff,
                    preHpMin: effPreHpMin,
                    preHpMax: effPreHpMax,
                    maxHp: ps.MaxHpCap,
                    hasNancyFirewall1201202: meta.HasNancyFirewallBuff,
                    hasNancyPassive1201301: meta.HasNancyPvePassiveBuff,
                    distanceSteps: distanceSteps,
                    hasVulnPlusOne2000801: meta.HasSkillDamageVuln,
                    hasTrueCulpritPlusTwo10671302: meta.HasTrueCulpritMark,
                    allowUnobservedTrueCulprit: allowUnobsTc,
                    allowUnobservedMapMinusTwo: allowUnobsMapShield,
                    extraFlatReductionMin: totalExtraFlatRedMin,
                    extraFlatReductionMax: totalExtraFlatRedMax,
                    vulnPlusOneStacks: vulnStacks,
                    out _,
                    out maxDmg,
                    out _,
                    hasMarkNumVulnerability: meta.MarkNum > 0);
            }

            bool forceZeroMin = false;
            if (ps.ShieldConsumed && !meta.HasCompleteBuffInventory)
            {
                // V13-R1-M8: An incomplete buff inventory can legally carry arbitrary stacks of 5006001 (-2 per stack)
                // alongside 5007002 (-1), Nancy (-1), Whetstone (-1), and Partner 306 (-1), so no positive damage
                // floor can be guaranteed even after a single-hit 1071101 shield has been spent!
                minDmg = 0;
                forceZeroMin = true;
            }
            else if (ps.ShieldPossibleUnobserved)
            {
                // V13-R1-M6: Folded complete-inventory histories can also carry an uncertain shield — preserve 0-dmg outcome!
                minDmg = 0;
                forceZeroMin = true;
                ps.ShieldPossibleUnobserved = false;
                ps.ShieldConsumed = true;
            }
            minDmgLong = forceZeroMin ? 0L : rawMinDmgLong;

            // R4-M3: When pre-hit HP straddles Whetstone's <=50% threshold (whetThresh = MaxHpCap / 2), evaluate
            // low [effPreHpMin..whetThresh] (Whetstone active) and high [whetThresh+1..effPreHpMax] (Whetstone inactive)
            // separately so the high-HP damage max is NEVER subtracted from the low-HP floor to fabricate a bogus KO!
            bool straddlesWhetstone = !unboundedUpper &&
                                      meta.HasWhetstoneBuff &&
                                      !meta.HasWhetstoneActiveBuff &&
                                      ps.MaxHpCap > 0 &&
                                      effPreHpMin <= (ps.MaxHpCap / 2) &&
                                      (effPreHpMax == 0 || effPreHpMax > (ps.MaxHpCap / 2));
            int whetThresh = straddlesWhetstone ? (ps.MaxHpCap / 2) : 0;
            int lowMaxDmg = maxDmg;
            int highMinDmg = minDmg;
            long highMinDmgLong = minDmgLong;
            if (straddlesWhetstone)
            {
                MonsterDiceModel.GetFeasibleSkillDamageBounds(
                    effBaseMax,
                    hasCompleteBuffInventory: meta.HasCompleteBuffInventory,
                    hasActiveShield1071101: false,
                    hasMapMinusTwo8000001: meta.HasMapDamageMinusTwo,
                    hasUnconditionalMinusOne: hasUncondMinus,
                    hasWhetstone50082: true,
                    hasWhetstoneActive5008202: true,
                    preHpMin: effPreHpMin,
                    preHpMax: whetThresh,
                    maxHp: ps.MaxHpCap,
                    hasNancyFirewall1201202: meta.HasNancyFirewallBuff,
                    hasNancyPassive1201301: meta.HasNancyPvePassiveBuff,
                    distanceSteps: distanceSteps,
                    hasVulnPlusOne2000801: meta.HasSkillDamageVuln,
                    hasTrueCulpritPlusTwo10671302: meta.HasTrueCulpritMark,
                    allowUnobservedTrueCulprit: allowUnobsTc,
                    allowUnobservedMapMinusTwo: allowUnobsMapShield,
                    extraFlatReductionMin: totalExtraFlatRedMin,
                    extraFlatReductionMax: totalExtraFlatRedMax,
                    vulnPlusOneStacks: vulnStacks,
                    out _,
                    out lowMaxDmg,
                    out _,
                    hasMarkNumVulnerability: meta.MarkNum > 0);
                if (!forceZeroMin && effPreHpMax > whetThresh)
                {
                    MonsterDiceModel.GetFeasibleSkillDamageBounds(
                        effBaseMin,
                        hasCompleteBuffInventory: meta.HasCompleteBuffInventory,
                        hasActiveShield1071101: false,
                        hasMapMinusTwo8000001: meta.HasMapDamageMinusTwo,
                        hasUnconditionalMinusOne: hasUncondMinus,
                        hasWhetstone50082: false,
                        hasWhetstoneActive5008202: false,
                        preHpMin: whetThresh + 1,
                        preHpMax: effPreHpMax,
                        maxHp: ps.MaxHpCap,
                        hasNancyFirewall1201202: meta.HasNancyFirewallBuff,
                        hasNancyPassive1201301: meta.HasNancyPvePassiveBuff,
                        distanceSteps: distanceSteps,
                        hasVulnPlusOne2000801: meta.HasSkillDamageVuln,
                        hasTrueCulpritPlusTwo10671302: meta.HasTrueCulpritMark,
                        allowUnobservedTrueCulprit: allowUnobsTc,
                        allowUnobservedMapMinusTwo: allowUnobsMapShield,
                        extraFlatReductionMin: totalExtraFlatRedMin,
                        extraFlatReductionMax: totalExtraFlatRedMax,
                        vulnPlusOneStacks: vulnStacks,
                        out highMinDmg,
                        out _,
                        out highMinDmgLong,
                        hasMarkNumVulnerability: meta.MarkNum > 0);
                }
            }

            bool keepAlive = assumeSurvivesRound && ps.CanBeAlive;
            if (ps.HasHp)
            {
                int nextMin = unboundedUpper
                    ? (keepAlive ? 1 : 0)
                    : (straddlesWhetstone && ps.MinHp > 0
                        ? Math.Min(effPreHpMin - lowMaxDmg, (whetThresh + 1) - maxDmg)
                        : (ps.MinHp - maxDmg));
                int nextMax = (straddlesWhetstone && effPreHpMax > whetThresh)
                    ? Math.Max(whetThresh - minDmg, effPreHpMax - highMinDmg)
                    : (ps.MaxHp - minDmg);
                int hpFloor = keepAlive ? 1 : 0;
                ps.MinHp = nextMin > hpFloor ? nextMin : hpFloor;
                ps.MaxHp = nextMax > hpFloor ? nextMax : hpFloor;
                if (!keepAlive)
                {
                    if (ps.MinHp <= 0)
                    {
                        ps.PossibleDead = true;
                        if (maxDmg > 0 || unboundedUpper) ps.DirectDamagePossibleDead = true;
                    }
                    if (ps.MaxHp <= 0 && minDmg > 0)
                    {
                        ps.DirectDamageGuaranteedDead = true;
                    }
                }
            }
            else if (maxDmg > 0 || unboundedUpper)
            {
                // V13-R1-H5 + R3-H2 + R4-M3 + v1.4.0: Propagate exact surviving floor (clamped >= 1 for living
                // non-actor teammates assumed to survive the round!) and finite MaxHp upper bound to subsequent skills!
                int worstNextMin = unboundedUpper
                    ? (keepAlive ? 1 : 0)
                    : (straddlesWhetstone
                        ? Math.Min(effPreHpMin - lowMaxDmg, (whetThresh + 1) - maxDmg)
                        : (effPreHpMin - maxDmg));
                if (keepAlive)
                {
                    ps.MinHp = worstNextMin > 1 ? worstNextMin : 1;
                    if (ps.HasFiniteMaxHp)
                    {
                        int nextMax = (straddlesWhetstone && effPreHpMax > whetThresh)
                            ? Math.Max(whetThresh - minDmg, effPreHpMax - highMinDmg)
                            : (ps.MaxHp - minDmg);
                        ps.MaxHp = nextMax > 1 ? nextMax : 1;
                    }
                }
                else
                {
                    if (unboundedUpper || worstNextMin <= 0)
                    {
                        ps.PossibleDead = true;
                        ps.DirectDamagePossibleDead = true;
                        ps.MinHp = 0;
                    }
                    else if (!ps.PossibleDead)
                    {
                        ps.MinHp = worstNextMin;
                    }
                    if (ps.HasFiniteMaxHp)
                    {
                        int nextMax = (straddlesWhetstone && effPreHpMax > whetThresh)
                            ? Math.Max(whetThresh - minDmg, effPreHpMax - highMinDmg)
                            : (ps.MaxHp - minDmg);
                        ps.MaxHp = nextMax > 0 ? nextMax : 0;
                        if (ps.MaxHp <= 0 && minDmg > 0)
                        {
                            ps.MinHp = 0;
                            ps.PossibleDead = true;
                            ps.DirectDamagePossibleDead = true;
                            ps.DirectDamageGuaranteedDead = true;
                        }
                    }
                }
            }
            return (highMinDmgLong, lowMaxDmg);
        }

        internal static void CompressFrontier(DirectDamageSimulationContext ctx, List<DirectDamageHistory> next)
        {
            ctx.Frontier.Clear();
            if (next == null || next.Count == 0) return;

            // 1. Exact state deduplication (merge identical player states + cumulative damage by summing prob weight).
            var dedup = new List<DirectDamageHistory>(Math.Min(next.Count, DirectDamageSimulationContext.MaxFrontierHistories));
            for (int i = 0; i < next.Count; i++)
            {
                var cand = next[i];
                if (cand.ProbabilityWeight <= 0.0) continue;
                bool merged = false;
                for (int j = 0; j < dedup.Count; j++)
                {
                    if (AreHistoriesEqual(dedup[j], cand))
                    {
                        double s0 = dedup[j].StochasticProb;
                        double s1 = cand.StochasticProb;
                        double sSum = s0 + s1;
                        if (sSum > 1e-15)
                        {
                            dedup[j].ActorCumExpectedAttacksMin =
                                (dedup[j].ActorCumExpectedAttacksMin * s0 + cand.ActorCumExpectedAttacksMin * s1) / sSum;
                            dedup[j].ActorCumExpectedAttacksMax =
                                (dedup[j].ActorCumExpectedAttacksMax * s0 + cand.ActorCumExpectedAttacksMax * s1) / sSum;
                            dedup[j].ActorMovementHitProbMin =
                                (dedup[j].ActorMovementHitProbMin * s0 + cand.ActorMovementHitProbMin * s1) / sSum;
                            dedup[j].ActorMovementHitProbMax =
                                (dedup[j].ActorMovementHitProbMax * s0 + cand.ActorMovementHitProbMax * s1) / sSum;
                        }
                        dedup[j].ActorMovementHitMinPos = (s0 > 0.0 && dedup[j].ActorMovementHitMinPos) || (s1 > 0.0 && cand.ActorMovementHitMinPos);
                        dedup[j].ActorMovementHitMaxPos = (s0 > 0.0 && dedup[j].ActorMovementHitMaxPos) || (s1 > 0.0 && cand.ActorMovementHitMaxPos);
                        dedup[j].ActorMovementHitMinExact &= cand.ActorMovementHitMinExact;
                        dedup[j].ActorMovementHitMaxExact &= cand.ActorMovementHitMaxExact;
                        dedup[j].ProbabilityWeight += cand.ProbabilityWeight;
                        dedup[j].StochasticProb += cand.StochasticProb;
                        dedup[j].HasUncertainty |= cand.HasUncertainty;
                        dedup[j].ActorAnyHit |= cand.ActorAnyHit;
                        merged = true;
                        break;
                    }
                }
                if (!merged) dedup.Add(cand);
            }

            if (dedup.Count <= DirectDamageSimulationContext.MaxFrontierHistories)
            {
                ctx.Frontier.AddRange(dedup);
                return;
            }

            // 2. Conservative bound-widening overflow fold (Codex #2): never fabricate certainty!
            ctx.FrontierOverflowUnresolved = true;
            dedup.Sort((a, b) => b.ProbabilityWeight.CompareTo(a.ProbabilityWeight));
            // Reserve one representative per joint crime/stealth/mark state before folding HP
            // histories. A shared Warden/1018/1077 event must never turn into independent bits.
            ulong CrimeSupport(DirectDamageHistory history)
            {
                ulong key = 0UL;
                for (int pi = 0; pi < history.Players.Length && pi < 8; pi++)
                {
                    var p = history.Players[pi];
                    ulong crimeState = !p.CrimeMutated ? 0UL : p.CrimeMax == 0 ? 1UL : p.CrimeMin > 0 ? 2UL : 3UL;
                    ulong stealthState = (p.CanHaveStealth ? 1UL : 0UL) | (p.MustHaveStealth ? 2UL : 0UL);
                    ulong markState = (p.CanHaveProblemStudent ? 1UL : 0UL) | (p.MustHaveProblemStudent ? 2UL : 0UL);
                    ulong state = crimeState | (stealthState << 2) | (markState << 4);
                    key |= state << (pi * 6);
                }
                return key;
            }

            var representatives = new Dictionary<ulong, DirectDamageHistory>();
            var rest = new List<DirectDamageHistory>();
            foreach (var candidate in dedup)
            {
                ulong key = CrimeSupport(candidate);
                if (representatives.ContainsKey(key) || ctx.Frontier.Count == DirectDamageSimulationContext.MaxFrontierHistories)
                {
                    rest.Add(candidate);
                    continue;
                }
                var representative = candidate.Clone();
                representatives.Add(key, representative);
                ctx.Frontier.Add(representative);
            }
            foreach (var o in rest)
            {
                ulong key = CrimeSupport(o);
                if (ctx.Frontier.Count < DirectDamageSimulationContext.MaxFrontierHistories)
                {
                    var copy = o.Clone();
                    representatives[key] = copy;
                    ctx.Frontier.Add(copy);
                    continue;
                }
                if (!representatives.TryGetValue(key, out var folded))
                    folded = ctx.Frontier[ctx.Frontier.Count - 1];
                folded.HasUncertainty = true;
                folded.ProbabilityWeight += o.ProbabilityWeight;
                folded.ActorCumExpectedAttacksMin = Math.Min(folded.ActorCumExpectedAttacksMin, o.ActorCumExpectedAttacksMin);
                folded.ActorCumExpectedAttacksMax = Math.Max(folded.ActorCumExpectedAttacksMax, o.ActorCumExpectedAttacksMax);
                folded.ActorMovementHitProbMin = Math.Min(folded.ActorMovementHitProbMin, o.ActorMovementHitProbMin);
                folded.ActorMovementHitProbMax = Math.Max(folded.ActorMovementHitProbMax, o.ActorMovementHitProbMax);
                folded.ActorMovementHitMinPos &= o.ActorMovementHitMinPos;
                folded.ActorMovementHitMaxPos |= o.ActorMovementHitMaxPos;
                folded.ActorMovementHitMinExact &= o.ActorMovementHitMinExact;
                folded.ActorMovementHitMaxExact &= o.ActorMovementHitMaxExact;
                if (folded.ActorDirectDamageToZero != o.ActorDirectDamageToZero)
                    folded.ActorDirectDamageToZero = 0;
                folded.ActorCumMinDmg = Math.Min(folded.ActorCumMinDmg, o.ActorCumMinDmg);
                folded.ActorCumMinDmgLong = Math.Min(folded.ActorCumMinDmgLong, o.ActorCumMinDmgLong);
                folded.ActorCumMaxDmg = Math.Max(folded.ActorCumMaxDmg, o.ActorCumMaxDmg);
                folded.CraneDamage.MinLong = Math.Min(folded.CraneDamage.MinLong, o.CraneDamage.MinLong);
                folded.CraneDamage.Max = Math.Max(folded.CraneDamage.Max, o.CraneDamage.Max);
                folded.CraneDamage.HpAtMin = 0;
                folded.CraneDamage.HpAtMax = null;
                folded.ActorAnyHit |= o.ActorAnyHit;
                folded.ActorHasUnboundedDamage |= o.ActorHasUnboundedDamage;
                folded.ActorCraneAnyHit |= o.ActorCraneAnyHit;
                folded.ActorExiled &= o.ActorExiled;
                if (folded.DeanCombatLandId != o.DeanCombatLandId) folded.DeanCombatLandId = -1;
                folded.ActorCranePossibleLethal |= o.ActorCranePossibleLethal;
                folded.ActorCraneGuaranteedLethal &= o.ActorCraneGuaranteedLethal;
                folded.ActorCombatPossible |= o.ActorCombatPossible;
                folded.PreStepTmDeadMask &= o.PreStepTmDeadMask;
                if (folded.LastUnplacedSkillMonsterIdx != o.LastUnplacedSkillMonsterIdx ||
                    !AreOriginSetsEqual(folded.LastUnplacedSkillOrigins, o.LastUnplacedSkillOrigins))
                {
                    folded.LastUnplacedSkillOrigins = null;
                }
                for (int pi = 0; pi < folded.Players.Length; pi++)
                {
                    ref var dst = ref folded.Players[pi];
                    var src = o.Players[pi];
                    dst.MinHp = Math.Min(dst.MinHp, src.MinHp);
                    dst.MaxHp = Math.Max(dst.MaxHp, src.MaxHp);
                    dst.HasFiniteMaxHp = dst.HasFiniteMaxHp && src.HasFiniteMaxHp;
                    if (dst.MaxHpCap != src.MaxHpCap) dst.MaxHpCap = 0;
                    dst.PossibleDead |= src.PossibleDead;
                    dst.DirectDamagePossibleDead |= src.DirectDamagePossibleDead;
                    dst.DirectDamageGuaranteedDead &= src.DirectDamageGuaranteedDead;
                    bool prevDstUnknown = dst.UnknownCurrentTile || dst.BornUnknown;
                    dst.UnknownCurrentTile |= src.UnknownCurrentTile;
                    if (!dst.UnknownCurrentTile && dst.EffectiveLandId != src.EffectiveLandId)
                        dst.UnknownCurrentTile = true;
                    dst.BornUnknown |= src.BornUnknown;
                    if (dst.FeasibleUnknownTiles != null && src.FeasibleUnknownTiles != null &&
                        prevDstUnknown && (src.UnknownCurrentTile || src.BornUnknown))
                    {
                        if (!dst.FeasibleUnknownTiles.SetEquals(src.FeasibleUnknownTiles))
                        {
                            var mergedTiles = new HashSet<int>(dst.FeasibleUnknownTiles);
                            mergedTiles.UnionWith(src.FeasibleUnknownTiles);
                            dst.FeasibleUnknownTiles = mergedTiles;
                        }
                    }
                    else
                    {
                        dst.FeasibleUnknownTiles = null;
                    }
                    // V13-R1-M6: Symmetrically fold definite vs possible shield & attention marks!
                    bool anyShield = dst.ShieldActive || dst.ShieldPossibleUnobserved || src.ShieldActive || src.ShieldPossibleUnobserved;
                    bool bothShield = dst.ShieldActive && src.ShieldActive;
                    dst.ShieldActive = bothShield;
                    dst.ShieldPossibleUnobserved = anyShield && !bothShield;
                    dst.ShieldConsumed = dst.ShieldConsumed && src.ShieldConsumed;
                    bool anyAttn = dst.HasGawuAttention || dst.GawuAttentionUncertain || src.HasGawuAttention || src.GawuAttentionUncertain;
                    bool bothAttn = dst.HasGawuAttention && src.HasGawuAttention;
                    dst.HasGawuAttention = bothAttn;
                    dst.GawuAttentionUncertain = anyAttn && !bothAttn;
                    dst.HandMin = Math.Min(dst.HandMin, src.HandMin);
                    dst.HandMax = Math.Max(dst.HandMax, src.HandMax);
                    dst.CrimeMin = Math.Min(dst.CrimeMin, src.CrimeMin);
                    dst.CrimeMax = Math.Max(dst.CrimeMax, src.CrimeMax);
                    dst.CrimeMutated |= src.CrimeMutated;
                    dst.CanHaveProblemStudent |= src.CanHaveProblemStudent;
                    dst.MustHaveProblemStudent &= src.MustHaveProblemStudent;
                    dst.CanHaveStealth |= src.CanHaveStealth;
                    dst.MustHaveStealth &= src.MustHaveStealth;
                }
            }
        }

        private static bool AreHistoriesEqual(DirectDamageHistory a, DirectDamageHistory b)
        {
            if (a.HasUncertainty != b.HasUncertainty ||
                a.HasWorldUncertainty != b.HasWorldUncertainty ||
                !EpistemicPathEquals(a.EpistemicPath, b.EpistemicPath) ||
                a.ActorDirectDamageToZero != b.ActorDirectDamageToZero ||
                a.ActorCumMinDmg != b.ActorCumMinDmg ||
                a.ActorCumMinDmgLong != b.ActorCumMinDmgLong ||
                a.ActorCumMaxDmg != b.ActorCumMaxDmg ||
                a.CraneDamage.MinLong != b.CraneDamage.MinLong ||
                a.CraneDamage.Max != b.CraneDamage.Max ||
                a.CraneDamage.HpAtMin != b.CraneDamage.HpAtMin ||
                a.CraneDamage.HpAtMax != b.CraneDamage.HpAtMax ||
                a.ActorAnyHit != b.ActorAnyHit ||
                a.ActorHasUnboundedDamage != b.ActorHasUnboundedDamage ||
                a.ActorCraneAnyHit != b.ActorCraneAnyHit ||
                a.ActorExiled != b.ActorExiled || a.DeanCombatLandId != b.DeanCombatLandId ||
                a.ActorCranePossibleLethal != b.ActorCranePossibleLethal ||
                a.ActorCraneGuaranteedLethal != b.ActorCraneGuaranteedLethal ||
                a.ActorCombatPossible != b.ActorCombatPossible ||
                a.LastUnplacedSkillMonsterIdx != b.LastUnplacedSkillMonsterIdx ||
                !AreOriginSetsEqual(a.LastUnplacedSkillOrigins, b.LastUnplacedSkillOrigins) ||
                a.Players.Length != b.Players.Length)
                return false;
            for (int i = 0; i < a.Players.Length; i++)
            {
                if (!a.Players[i].Equals(b.Players[i])) return false;
            }
            return true;
        }

        internal static bool AreOriginSetsEqual(HashSet<int> a, HashSet<int> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Count != b.Count) return false;
            return a.SetEquals(b);
        }

        /// <summary>
        /// v1.4.1 (S4): Collects the exact finite union of feasible board tiles for each initially-unplaced living
        /// teammate across all actor-surviving histories in <paramref name="ctx"/> (when the frontier did not overflow).
        /// Returns null when no unplaced teammate is strictly constrained within <paramref name="maxTilesPerTeammate"/>.
        /// </summary>
        internal static Dictionary<long, List<int>> TryCollectSurvivingUnknownTeammateTiles(
            DirectDamageSimulationContext ctx,
            int maxTilesPerTeammate = 16)
        {
            if (ctx == null || ctx.Board == null || ctx.FrontierOverflowUnresolved ||
                ctx.Frontier == null || ctx.Frontier.Count == 0 ||
                ctx.PlayerMeta == null || ctx.PlayerMeta.Length <= 1)
                return null;

            int boardCount = ctx.Board.Count;
            Dictionary<long, List<int>> result = null;
            for (int p = 1; p < ctx.PlayerMeta.Length; p++)
            {
                var meta = ctx.PlayerMeta[p];
                if (meta == null || !meta.IsAlive || meta.IsConfirmedAbsent || meta.IsPresenceQuarantined) continue;
                if (ctx.Board.Contains(meta.LandId)) continue;

                HashSet<int> unionSet = null;
                bool constrained = true;
                bool sawSurviving = false;
                for (int hi = 0; hi < ctx.Frontier.Count; hi++)
                {
                    var h = ctx.Frontier[hi];
                    if (h.Players == null || h.Players.Length <= p || !h.Players[0].CanBeAlive) continue;
                    sawSurviving = true;
                    var ps = h.Players[p];
                    if (!ps.CanBeAlive) continue;
                    if (!ps.UnknownCurrentTile && !ps.BornUnknown && ctx.Board.Contains(ps.EffectiveLandId))
                    {
                        unionSet ??= new HashSet<int>();
                        unionSet.Add(ps.EffectiveLandId);
                        if (unionSet.Count > maxTilesPerTeammate) { constrained = false; break; }
                    }
                    else if (ps.FeasibleUnknownTiles != null && ps.FeasibleUnknownTiles.Count > 0)
                    {
                        if (ps.FeasibleUnknownTiles.Count > maxTilesPerTeammate) { constrained = false; break; }
                        unionSet ??= new HashSet<int>();
                        foreach (int t in ps.FeasibleUnknownTiles)
                        {
                            if (ctx.Board.Contains(t))
                            {
                                unionSet.Add(t);
                                if (unionSet.Count > maxTilesPerTeammate) { constrained = false; break; }
                            }
                        }
                        if (!constrained) break;
                    }
                    else
                    {
                        constrained = false;
                        break;
                    }
                }

                if (constrained && sawSurviving && unionSet != null &&
                    unionSet.Count > 0 && unionSet.Count <= maxTilesPerTeammate && unionSet.Count < boardCount)
                {
                    var sorted = new List<int>(unionSet);
                    sorted.Sort();
                    result ??= new Dictionary<long, List<int>>(2);
                    result[meta.PlayerId] = sorted;
                }
            }
            return result;
        }
    }
}
