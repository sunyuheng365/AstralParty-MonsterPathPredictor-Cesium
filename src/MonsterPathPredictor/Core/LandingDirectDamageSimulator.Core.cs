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

            int totalConfirmedHeal = brewHeal + confirmedLandHeal;
            ctx.ActorBrewHealApplied = totalConfirmedHeal;
            ctx.LandingTileHpChangeUncertain = landingHpUncertain;
            ctx.LandingTileHpChangeNote = landingHpNote;

            for (int i = 0; i < meta.Length; i++)
            {
                var p = meta[i];
                int effLand = i == 0 ? actorCandidateLandId : p.LandId;
                int hpMin = p.HasHp ? Math.Max(0, p.Hp) : 1;
                int hpMax = p.HasHp ? Math.Max(0, p.Hp) : (p.MaxHp > 0 ? p.MaxHp : int.MaxValue);
                // V13-R1-M2: Never substitute unknown MaxHp (<=0) with current Hp, or Whetstone <=50% becomes falsely inactive!
                int maxCap = p.MaxHp > 0 ? p.MaxHp : 0;
                bool posUnknown = effLand < 0 || (board != null && !board.Contains(effLand));
                bool bloodLossLethalRisk = false;
                if (i == 0 && (totalConfirmedHeal > 0 || optionalLandHeal > 0 || possibleLandDamage > 0))
                {
                    if (p.HasHp)
                    {
                        if (p.MaxHp > 0)
                        {
                            int healedMin = Math.Min(p.MaxHp, p.Hp + totalConfirmedHeal);
                            int healedMax = Math.Min(p.MaxHp, p.Hp + totalConfirmedHeal + optionalLandHeal);
                            if (possibleLandDamage > 0)
                            {
                                hpMin = Math.Max(0, healedMin - possibleLandDamage);
                                hpMax = Math.Max(0, healedMax - possibleLandDamage);
                                bloodLossLethalRisk = healedMin <= possibleLandDamage;
                            }
                            else
                            {
                                hpMin = healedMin;
                                hpMax = healedMax;
                            }
                        }
                        else
                        {
                            if (possibleLandDamage > 0)
                            {
                                hpMin = Math.Max(0, p.Hp - possibleLandDamage);
                                hpMax = Math.Max(0, p.Hp + totalConfirmedHeal + optionalLandHeal - possibleLandDamage);
                                bloodLossLethalRisk = p.Hp <= possibleLandDamage;
                            }
                            else
                            {
                                hpMin = p.Hp;
                                hpMax = p.Hp + totalConfirmedHeal + optionalLandHeal;
                            }
                        }
                    }
                    else if (p.MaxHp > 0 && totalConfirmedHeal > 0 && possibleLandDamage == 0)
                    {
                        // R3-H2 + R6-H1/H7: Living unknown-HP actor (pre-HP >= 1) on confirmed heal tile heals to >= min(MaxHp, 1 + heal)!
                        hpMin = Math.Min(p.MaxHp, 1 + totalConfirmedHeal);
                    }
                }
                initPlayers[i] = new DirectDamagePlayerSim
                {
                    MinHp = hpMin,
                    MaxHp = hpMax,
                    MaxHpCap = maxCap,
                    HasHp = p.HasHp,
                    EffectiveLandId = effLand,
                    // V13-R1-H7: Unplaced current tile is distinct from an unknown post-Crane Born tile!
                    BornUnknown = false,
                    UnknownCurrentTile = posUnknown,
                    ShieldActive = p.HasSkillDamageInvuln,
                    ShieldConsumed = false,
                    ShieldPossibleUnobserved = !p.HasCompleteBuffInventory && !p.HasSkillDamageInvuln,
                    HasGawuAttention = p.HasGawuAttentionMark,
                    GawuAttentionUncertain = !p.HasCompleteBuffInventory && !p.HasGawuAttentionMark,
                    HandMin = p.HasHandCardCount ? Math.Max(0, p.HandCardCount) : 0,
                    HandMax = p.HasHandCardCount ? Math.Max(0, p.HandCardCount) : int.MaxValue,
                    PossibleDead = (p.HasHp && hpMin <= 0) || bloodLossLethalRisk,
                    DirectDamagePossibleDead = bloodLossLethalRisk,
                    DirectDamageGuaranteedDead = bloodLossLethalRisk && hpMax <= 0
                };
            }

            ctx.InitialActorMinHp = actor.HasHp ? initPlayers[0].MinHp : 0;
            int initBloodLossDmg = ctx.HasBloodLossLanding ? LandingEvaluationContext.BloodLossTileDamageAmount : 0;
            var rootHistory = new DirectDamageHistory
            {
                Players = initPlayers,
                ActorCumMinDmg = initBloodLossDmg,
                ActorCumMaxDmg = initBloodLossDmg,
                ProbabilityWeight = 1.0,
                HasUncertainty = false,
                ActorAnyHit = initBloodLossDmg > 0
            };
            if (!TryExpandInitialFiniteHpWorlds(ctx, rootHistory))
            {
                ctx.Frontier.Add(rootHistory);
            }
            return ctx;
        }

        private const int MaxFiniteHpExpansionBudget = 24;

        /// <summary>
        /// R6-L1 / R6-H3: When unknown-HP players (or unknown-MaxHp post-heal actor) have a small finite feasible
        /// HP product (&lt;= 24), expand exact point-HP worlds so consecutive skills (Whetstone breakpoints, victim
        /// selection, and cumulative damage/KO provenance) preserve joint correlation without fabricating probabilities.
        /// </summary>
        private static bool TryExpandInitialFiniteHpWorlds(DirectDamageSimulationContext ctx, DirectDamageHistory root)
        {
            if (ctx == null || root == null || root.Players == null || root.Players.Length == 0)
                return false;

            var expandIndices = new List<int>(4);
            long totalWorlds = 1;
            for (int i = 0; i < root.Players.Length; i++)
            {
                var ps = root.Players[i];
                if (ps.MinHp < ps.MaxHp && ps.MaxHp < int.MaxValue && ps.MinHp >= 1)
                {
                    int span = ps.MaxHp - ps.MinHp + 1;
                    if (span <= 1) continue;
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
                    for (int hp = lo; hp <= hi; hp++)
                    {
                        var branch = h.Clone();
                        branch.Players[pi].MinHp = hp;
                        branch.Players[pi].MaxHp = hp;
                        branch.Players[pi].HasHp = true;
                        branch.HasUncertainty = true;
                        branch.ProbabilityWeight = worldWeight;
                        next.Add(branch);
                    }
                }
                current = next;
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

            public ExternalCombatEncounter(bool actorHit, ulong teammateMask)
            {
                ActorHit = actorHit;
                TeammateMask = teammateMask;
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

            public ExternalCombatWorld(
                int[] playerTiles,
                ExternalCombatEncounter[] encounters,
                bool actorHasKnownBornFallback = false,
                int requiredOwnSkillMonsterIdx = -1,
                HashSet<int> requiredOwnSkillOrigins = null)
            {
                PlayerTiles = playerTiles;
                Encounters = encounters;
                ActorHasKnownBornFallback = actorHasKnownBornFallback;
                RequiredOwnSkillMonsterIdx = requiredOwnSkillMonsterIdx;
                RequiredOwnSkillOrigins = requiredOwnSkillOrigins;
            }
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
            if (w.PlayerTiles == null) return true;
            int len = Math.Min(h.Players.Length, w.PlayerTiles.Length);
            for (int p = 0; p < len; p++)
            {
                int wt = w.PlayerTiles[p];
                if (wt == int.MaxValue) continue; // untracked unplaced player: alive/dead agnostic
                var ps = h.Players[p];
                if (wt == int.MinValue)
                {
                    if (ps.IsGuaranteedAlive) return false;
                    continue;
                }
                if (!ps.CanBeAlive) return false;
                if (wt >= 0)
                {
                    if (!ps.HasPositionUnknown && ps.EffectiveLandId != wt)
                        return false;
                }
                else
                {
                    if (ps.HasPositionUnknown) continue;
                    if (p == 0 && w.ActorHasKnownBornFallback && knownBornTiles != null)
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

        /// <summary>
        /// R3-H1 (Recheck #3): Applies movement-combat uncertainty ONLY from walk worlds whose FULL tracked-player
        /// position/liveness state matches each direct-damage history, AND branches per distinct tile encounter group
        /// (preserving stacked defenders who fight sequentially in the same encounter while preventing one monster
        /// from fighting two separate tiles in the same turn)!
        /// </summary>
        internal static void ApplyExternalCombatUncertainty(
            DirectDamageSimulationContext ctx,
            IReadOnlyList<ExternalCombatWorld> worlds)
        {
            if (ctx == null || worlds == null || worlds.Count == 0 || ctx.Frontier.Count == 0) return;
            List<DirectDamageHistory> branched = null;
            var matchedEncounters = new List<(bool ActorHit, ulong TmMask)>(4);
            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                var h = ctx.Frontier[hi];
                matchedEncounters.Clear();
                for (int wi = 0; wi < worlds.Count; wi++)
                {
                    var w = worlds[wi];
                    if (w.Encounters == null || w.Encounters.Length == 0) continue;
                    if (!MatchesExternalCombatWorld(h, w, ctx.KnownBornTiles)) continue;
                    for (int ei = 0; ei < w.Encounters.Length; ei++)
                    {
                        var enc = w.Encounters[ei];
                        bool effActor = enc.ActorHit && h.Players.Length > 0 && h.Players[0].CanBeAlive;
                        ulong effTm = 0UL;
                        if (enc.TeammateMask != 0UL)
                        {
                            for (int ti = 0; ti + 1 < h.Players.Length && ti < 63; ti++)
                            {
                                if ((enc.TeammateMask & (1UL << ti)) != 0UL && h.Players[1 + ti].CanBeAlive)
                                    effTm |= (1UL << ti);
                            }
                        }
                        if (!effActor && effTm == 0UL) continue;
                        var key = (effActor, effTm);
                        bool exists = false;
                        for (int mi = 0; mi < matchedEncounters.Count; mi++)
                        {
                            if (matchedEncounters[mi].ActorHit == key.effActor && matchedEncounters[mi].TmMask == key.effTm)
                            {
                                exists = true;
                                break;
                            }
                        }
                        if (!exists) matchedEncounters.Add(key);
                    }
                }

                if (matchedEncounters.Count == 0)
                {
                    branched?.Add(h);
                    continue;
                }

                // R6-H3: When movement combat can reduce the actor's surviving HP across a small finite range
                // [1..MaxHp] within the frontier budget, expand exact surviving point-HP worlds (preserving
                // ActorCombatPossible = true & HasUncertainty = true) so subsequent Whetstone / highest-HP
                // multi-skill chains preserve certain-KO provenance instead of losing correlation across intervals!
                int totalActorHpBranches = 0;
                bool canExpandActorHp = false;
                for (int mi = 0; mi < matchedEncounters.Count; mi++)
                {
                    var enc = matchedEncounters[mi];
                    if (enc.ActorHit && h.Players[0].HasHp && !h.Players[0].PossibleDead &&
                        h.Players[0].MaxHp > 1 && h.Players[0].MaxHp <= 12)
                    {
                        totalActorHpBranches += h.Players[0].MaxHp;
                        canExpandActorHp = true;
                    }
                    else
                    {
                        totalActorHpBranches += 1;
                    }
                }
                int currentOutCount = branched != null ? branched.Count : hi;
                int remainingHistories = ctx.Frontier.Count - hi - 1;
                if (canExpandActorHp &&
                    (currentOutCount + totalActorHpBranches + remainingHistories) <= MaxFiniteHpExpansionBudget)
                {
                    if (branched == null)
                    {
                        branched = new List<DirectDamageHistory>(ctx.Frontier.Count + totalActorHpBranches);
                        for (int prev = 0; prev < hi; prev++) branched.Add(ctx.Frontier[prev]);
                    }
                    double encSplitW = h.ProbabilityWeight / matchedEncounters.Count;
                    for (int mi = 0; mi < matchedEncounters.Count; mi++)
                    {
                        var enc = matchedEncounters[mi];
                        if (enc.ActorHit && h.Players[0].HasHp && !h.Players[0].PossibleDead &&
                            h.Players[0].MaxHp > 1 && h.Players[0].MaxHp <= 12)
                        {
                            int maxSurvHp = h.Players[0].MaxHp;
                            double hpW = encSplitW / maxSurvHp;
                            for (int hp = 1; hp <= maxSurvHp; hp++)
                            {
                                var eh = h.Clone();
                                eh.ProbabilityWeight = hpW;
                                eh.HasUncertainty = true;
                                eh.ActorCombatPossible = true;
                                eh.Players[0].MinHp = hp;
                                eh.Players[0].MaxHp = hp;
                                eh.Players[0].PossibleDead = false;
                                if (enc.TmMask != 0UL)
                                {
                                    for (int ti = 0; ti + 1 < eh.Players.Length && ti < 63; ti++)
                                    {
                                        if ((enc.TmMask & (1UL << ti)) == 0UL) continue;
                                        eh.Players[1 + ti].MinHp = 0;
                                        eh.Players[1 + ti].PossibleDead = true;
                                    }
                                }
                                branched.Add(eh);
                            }
                        }
                        else
                        {
                            var eh = h.Clone();
                            eh.ProbabilityWeight = encSplitW;
                            if (enc.ActorHit && eh.Players[0].MinHp > 1)
                            {
                                eh.Players[0].MinHp = 1;
                                eh.ActorCombatPossible = true;
                            }
                            if (enc.TmMask != 0UL)
                            {
                                for (int ti = 0; ti + 1 < eh.Players.Length && ti < 63; ti++)
                                {
                                    if ((enc.TmMask & (1UL << ti)) == 0UL) continue;
                                    eh.Players[1 + ti].MinHp = 0;
                                    eh.Players[1 + ti].PossibleDead = true;
                                }
                            }
                            branched.Add(eh);
                        }
                    }
                    continue;
                }

                if (matchedEncounters.Count == 1)
                {
                    var enc = matchedEncounters[0];
                    if (enc.ActorHit && h.Players[0].MinHp > 1)
                    {
                        h.Players[0].MinHp = 1;
                        h.ActorCombatPossible = true;
                    }
                    if (enc.TmMask != 0UL)
                    {
                        for (int ti = 0; ti + 1 < h.Players.Length && ti < 63; ti++)
                        {
                            if ((enc.TmMask & (1UL << ti)) == 0UL) continue;
                            h.Players[1 + ti].MinHp = 0;
                            h.Players[1 + ti].PossibleDead = true;
                        }
                    }
                    branched?.Add(h);
                    continue;
                }

                if (branched == null)
                {
                    branched = new List<DirectDamageHistory>(ctx.Frontier.Count + matchedEncounters.Count);
                    for (int prev = 0; prev < hi; prev++) branched.Add(ctx.Frontier[prev]);
                }
                double splitW = h.ProbabilityWeight / matchedEncounters.Count;
                for (int mi = 0; mi < matchedEncounters.Count; mi++)
                {
                    var enc = matchedEncounters[mi];
                    var eh = h.Clone();
                    eh.ProbabilityWeight = splitW;
                    if (enc.ActorHit && eh.Players[0].MinHp > 1)
                    {
                        eh.Players[0].MinHp = 1;
                        eh.ActorCombatPossible = true;
                    }
                    if (enc.TmMask != 0UL)
                    {
                        for (int ti = 0; ti + 1 < eh.Players.Length && ti < 63; ti++)
                        {
                            if ((enc.TmMask & (1UL << ti)) == 0UL) continue;
                            eh.Players[1 + ti].MinHp = 0;
                            eh.Players[1 + ti].PossibleDead = true;
                        }
                    }
                    branched.Add(eh);
                }
            }
            if (branched != null)
                CompressFrontier(ctx, branched);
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
                            h.ActorCombatPossible = true;
                        }
                    }
                }
                for (int ti = 0; ti + 1 < h.Players.Length && ti < 63; ti++)
                {
                    if ((possibleCombatVictimTeammateMask & (1UL << ti)) == 0UL) continue;
                    ref var ps = ref h.Players[1 + ti];
                    if (ps.CanBeAlive)
                    {
                        // Movement combat can deal arbitrary damage (including KO -> MinHp=0) while leaving MaxHp unchanged.
                        // V13-R1-H5: Mark PossibleDead even when HasHp==false so IsGuaranteedAlive never falsely returns true!
                        ps.MinHp = 0;
                        ps.PossibleDead = true;
                    }
                }
            }
        }

        /// <summary>
        /// Applies ONE skill direct-damage hit to player <paramref name="playerIdx"/> in <paramref name="ps"/>,
        /// handling 1071101 single-hit shield consumption, dynamic 5008201 &lt;50% crossing, 8000001 -2,
        /// Nancy 1201301 dist &gt; 2, 2000801 +1, 10671302 +2, and clamping (Codex #5).
        /// </summary>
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
                if (pSim.BornUnknown && !pSim.UnknownCurrentTile && ctx.KnownBornTiles != null && ctx.KnownBornTiles.Count > 0)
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
                    int d1 = LandingThreatSkillSimulator.DirectedDistance(ctx.Board, ps.EffectiveLandId, partner.EffectiveLandId);
                    int d2 = LandingThreatSkillSimulator.DirectedDistance(ctx.Board, partner.EffectiveLandId, ps.EffectiveLandId);
                    int minD = Math.Min(d1, d2);
                    if (minD >= 0 && minD <= MonsterDiceModel.Partner306ReduceMaxRange)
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
                        int d1 = LandingThreatSkillSimulator.DirectedDistance(ctx.Board, sTile, pTile);
                        int d2 = LandingThreatSkillSimulator.DirectedDistance(ctx.Board, pTile, sTile);
                        int minD = Math.Min(d1, d2);
                        if (minD >= 0 && minD <= MonsterDiceModel.Partner306ReduceMaxRange) anyIn = true;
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
            int extraPartnerReduceMax = 0)
        {
            ApplySingleHitToPlayerBounds(
                meta, ref ps, baseDamage, baseDamage, distanceSteps, mapId,
                out minDmg, out maxDmg, extraPartnerReduceMin, extraPartnerReduceMax);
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
            bool unboundedUpper = false)
        {
            if (baseDamageMax <= 0 && !unboundedUpper)
            {
                minDmg = 0;
                maxDmg = 0;
                return;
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
                return;
            }

            bool allowUnobsTc = !meta.HasCompleteBuffInventory && (mapId <= 0 || mapId == 82016);
            bool allowUnobsMapShield = !meta.HasCompleteBuffInventory && (mapId <= 0 || mapId == 82017);
            bool hasUncondMinus = meta.HasSkillDamageMinusOne &&
                                  !meta.HasWhetstoneBuff &&
                                  !meta.HasWhetstoneActiveBuff &&
                                  !meta.HasNancyFirewallBuff;
            int baseExtraFlat = meta.SkillDamageExtraFlatReduction > 0 ? meta.SkillDamageExtraFlatReduction : 0;
            int totalExtraFlatRedMin = baseExtraFlat + (extraPartnerReduceMin > 0 ? extraPartnerReduceMin : 0);
            int totalExtraFlatRedMax = baseExtraFlat + Math.Max(extraPartnerReduceMin > 0 ? extraPartnerReduceMin : 0, extraPartnerReduceMax > 0 ? extraPartnerReduceMax : 0);
            int vulnStacks = meta.SkillDamageVulnStacks > 0 ? meta.SkillDamageVulnStacks : (meta.HasSkillDamageVuln ? 1 : 0);

            // R4-M3 + R4-L1: Always pass tightened surviving HP bounds (even when HasHp == false!) so post-heal
            // floors (Gourd Drink / Immortal Brew) and winner-comparison lower bounds accurately gate Whetstone <= 50%!
            int effPreHpMin = Math.Max(1, ps.MinHp);
            int effPreHpMax = ps.MaxHp < int.MaxValue ? ps.MaxHp : 0;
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
                out maxDmg);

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
                    out maxDmg);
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
                    out lowMaxDmg);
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
                        out _);
                }
            }

            if (ps.HasHp)
            {
                int nextMin = unboundedUpper
                    ? 0
                    : (straddlesWhetstone && ps.MinHp > 0
                        ? Math.Min(effPreHpMin - lowMaxDmg, (whetThresh + 1) - maxDmg)
                        : (ps.MinHp - maxDmg));
                int nextMax = (straddlesWhetstone && effPreHpMax > whetThresh)
                    ? Math.Max(whetThresh - minDmg, effPreHpMax - highMinDmg)
                    : (ps.MaxHp - minDmg);
                ps.MinHp = nextMin > 0 ? nextMin : 0;
                ps.MaxHp = nextMax > 0 ? nextMax : 0;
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
            else if (maxDmg > 0 || unboundedUpper)
            {
                // V13-R1-H5 + R3-H2 + R4-M3: Propagate exact surviving floor (respecting Whetstone threshold split!)
                // and finite MaxHp upper bound to subsequent skills!
                int worstNextMin = unboundedUpper
                    ? 0
                    : (straddlesWhetstone
                        ? Math.Min(effPreHpMin - lowMaxDmg, (whetThresh + 1) - maxDmg)
                        : (effPreHpMin - maxDmg));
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
                if (ps.MaxHp < int.MaxValue)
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
                        dedup[j].ProbabilityWeight += cand.ProbabilityWeight;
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
            int keep = DirectDamageSimulationContext.MaxFrontierHistories - 1;
            for (int i = 0; i < keep; i++) ctx.Frontier.Add(dedup[i]);

            var folded = dedup[keep].Clone();
            folded.HasUncertainty = true;
            for (int i = keep + 1; i < dedup.Count; i++)
            {
                var o = dedup[i];
                folded.ProbabilityWeight += o.ProbabilityWeight;
                folded.ActorCumMinDmg = Math.Min(folded.ActorCumMinDmg, o.ActorCumMinDmg);
                folded.ActorCumMaxDmg = Math.Max(folded.ActorCumMaxDmg, o.ActorCumMaxDmg);
                folded.ActorCraneCumMinDmg = Math.Min(folded.ActorCraneCumMinDmg, o.ActorCraneCumMinDmg);
                folded.ActorCraneCumMaxDmg = Math.Max(folded.ActorCraneCumMaxDmg, o.ActorCraneCumMaxDmg);
                folded.ActorAnyHit |= o.ActorAnyHit;
                folded.ActorHasUnboundedDamage |= o.ActorHasUnboundedDamage;
                folded.ActorCraneAnyHit |= o.ActorCraneAnyHit;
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
                    if (dst.MaxHpCap != src.MaxHpCap) dst.MaxHpCap = 0;
                    dst.PossibleDead |= src.PossibleDead;
                    dst.DirectDamagePossibleDead |= src.DirectDamagePossibleDead;
                    dst.DirectDamageGuaranteedDead &= src.DirectDamageGuaranteedDead;
                    dst.UnknownCurrentTile |= src.UnknownCurrentTile;
                    if (!dst.UnknownCurrentTile && dst.EffectiveLandId != src.EffectiveLandId)
                        dst.UnknownCurrentTile = true;
                    dst.BornUnknown |= src.BornUnknown;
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
                }
            }
            ctx.Frontier.Add(folded);
        }

        private static bool AreHistoriesEqual(DirectDamageHistory a, DirectDamageHistory b)
        {
            if (a.ActorCumMinDmg != b.ActorCumMinDmg ||
                a.ActorCumMaxDmg != b.ActorCumMaxDmg ||
                a.ActorCraneCumMinDmg != b.ActorCraneCumMinDmg ||
                a.ActorCraneCumMaxDmg != b.ActorCraneCumMaxDmg ||
                a.ActorAnyHit != b.ActorAnyHit ||
                a.ActorHasUnboundedDamage != b.ActorHasUnboundedDamage ||
                a.ActorCraneAnyHit != b.ActorCraneAnyHit ||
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

        private static bool AreOriginSetsEqual(HashSet<int> a, HashSet<int> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Count != b.Count) return false;
            return a.SetEquals(b);
        }
    }
}
