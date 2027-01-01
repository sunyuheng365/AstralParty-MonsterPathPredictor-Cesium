using System;
using System.Collections.Generic;
using System.Text;

namespace MonsterPathPredictor.Core
{
    internal static partial class LandingDirectDamageSimulator
    {
        private static void CreditRangedCombatOnHistory(
            DirectDamageHistory h,
            bool guaranteedHit,
            bool possibleHit)
        {
            if (h == null || !possibleHit) return;
            h.RecordActorCombat();
            h.ActorCumExpectedAttacksMax += 1.0;
            h.ActorMovementHitProbMax = 1.0;
            h.ActorMovementHitMaxPos = true;
            h.ActorMovementHitMaxExact = true;

            h.LastStepRangedCombatHi = 1.0;
            h.LastStepRangedCombatHiPos = true;
            h.LastStepRangedCombatHiExact = true;

            if (guaranteedHit)
            {
                h.ActorCumExpectedAttacksMin += 1.0;
                h.ActorMovementHitProbMin = 1.0;
                h.ActorMovementHitMinPos = true;
                h.ActorMovementHitMinExact = true;
                h.LastStepRangedCombatLo = 1.0;
                h.LastStepRangedCombatLoPos = true;
                h.LastStepRangedCombatLoExact = true;
            }

            if (h.Players != null && h.Players.Length > 0 && h.Players[0].CanBeAlive && h.Players[0].MinHp > 1)
            {
                h.Players[0].MinHp = 1;
                h.HasUncertainty = true;
            }
        }

        internal static RangedCombatStepBounds ReduceRangedCombatStepBounds(
            IReadOnlyList<DirectDamageHistory> frontier,
            string actionLabel,
            bool conservative)
        {
            if (frontier == null || frontier.Count == 0)
                return default;

            bool anyPos = false;
            for (int i = 0; i < frontier.Count; i++)
            {
                if (frontier[i].LastStepRangedCombatHiPos || frontier[i].LastStepRangedCombatHi > 0.0)
                {
                    anyPos = true;
                    break;
                }
            }
            if (!anyPos) return default;

            if (conservative)
            {
                double minP = 1.0, maxP = 0.0;
                bool minPos = true, maxPos = false, minExact = true, maxExact = false;
                for (int i = 0; i < frontier.Count; i++)
                {
                    var h = frontier[i];
                    if (h.LastStepRangedCombatLo < minP) minP = h.LastStepRangedCombatLo;
                    if (h.LastStepRangedCombatHi > maxP) maxP = h.LastStepRangedCombatHi;
                    minPos &= h.LastStepRangedCombatLoPos;
                    maxPos |= h.LastStepRangedCombatHiPos;
                    minExact &= h.LastStepRangedCombatLoExact;
                    maxExact |= h.LastStepRangedCombatHiExact;
                }
                return new RangedCombatStepBounds(maxPos || maxP > 0.0, minP, maxP, minPos, maxPos, minExact, maxExact, actionLabel);
            }

            if (!ReduceEpistemicValueBounds(
                    frontier,
                    h => (
                        h.LastStepRangedCombatLo,
                        h.LastStepRangedCombatHi,
                        h.LastStepRangedCombatLoPos,
                        h.LastStepRangedCombatHiPos,
                        h.LastStepRangedCombatLoExact,
                        h.LastStepRangedCombatHiExact),
                    out double rMin, out double rMax, out bool rMinPos, out bool rMaxPos, out bool rMinExact, out bool rMaxExact))
            {
                return default;
            }
            return new RangedCombatStepBounds(rMaxPos || rMax > 0.0, rMin, rMax, rMinPos, rMaxPos, rMinExact, rMaxExact, actionLabel);
        }

        /// <summary>
        /// Simulates 果冻决斗者 (1077)「决斗魔弹」(107701, CD=2, Params=[6,-2,2101001]):
        /// targets the nearest living skill-targetable player within &lt;= 6 tiles (sound epistemic tie-break on equal distance),
        /// deals 2 base skill damage, and launches 1 ranged combat challenge if the victim holds 【问题学生】 (Buff 2101001).
        /// </summary>
        private static void AdvanceJellyDuelist1077(
            DirectDamageSimulationContext ctx,
            MonsterState monster,
            SkillCastCertainty castCert,
            DirectDamagePerMonsterAccum acc,
            List<DirectDamageHistory> nextFrontier,
            ref bool stepUncertain)
        {
            bool isUncCast = castCert == SkillCastCertainty.Uncertain;
            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                var h = ctx.Frontier[hi];
                acc.TotalWeightMass += h.ProbabilityWeight;

                var inRange = new List<(int Idx, int MinDist, int MaxDist, int NancyDist, bool Guaranteed)>(4);
                for (int pi = 0; pi < h.Players.Length; pi++)
                {
                    if (!h.Players[pi].CanBeAlive || !ctx.PlayerMeta[pi].IsSkillTargetable) continue;
                    EvaluateSkillRangeForPlayer(ctx.Board, monster, h.Players[pi], ctx.KnownBornTiles,
                        out bool canBe, out bool guar, out _, out int minDist, out int maxDist, out int nancyDist);
                    if (canBe) inRange.Add((pi, minDist, maxDist, nancyDist, guar));
                }

                if (inRange.Count == 0)
                {
                    var noTgt = h.Clone();
                    if (isUncCast) noTgt.HasUncertainty = true;
                    nextFrontier.Add(noTgt);
                    acc.AnyMiss = true;
                    RecordStochasticWorldProb(acc, 0.0);
                    continue;
                }

                // Sound epistemic tie-break on equal distance (valid under both ascending-slot and uniform-random server rules).
                var winners = new List<(int Idx, int MinDist, int MaxDist, int NancyDist)>(4);
                int guaranteedWinner = -1;
                bool anyGuaranteedEligible = false;
                for (int a = 0; a < inRange.Count; a++)
                {
                    var pa = inRange[a];
                    if (h.Players[pa.Idx].IsGuaranteedAlive && pa.Guaranteed) anyGuaranteedEligible = true;
                    bool blocked = false;
                    bool beatsAll = h.Players[pa.Idx].IsGuaranteedAlive && pa.Guaranteed && pa.MaxDist >= 0;
                    for (int b = 0; b < inRange.Count; b++)
                    {
                        if (a == b) continue;
                        var pb = inRange[b];
                        bool bGuar = h.Players[pb.Idx].IsGuaranteedAlive && pb.Guaranteed;
                        bool bMustBeatA = pb.MaxDist >= 0 && pa.MinDist >= 0 && pb.MaxDist < pa.MinDist;
                        bool bCanTieOrBeatA = pa.MaxDist < 0 || pb.MinDist < 0 || pb.MinDist <= pa.MaxDist;
                        if (bGuar && bMustBeatA) { blocked = true; break; }
                        if (bCanTieOrBeatA) beatsAll = false;
                    }
                    if (!blocked) winners.Add((pa.Idx, pa.MinDist, pa.MaxDist, pa.NancyDist));
                    if (beatsAll && !blocked) guaranteedWinner = pa.Idx;
                }

                bool canHaveNoHitBranch = isUncCast || !anyGuaranteedEligible;
                bool ambig = guaranteedWinner < 0 || winners.Count > 1;
                if (ambig || canHaveNoHitBranch) { stepUncertain = true; acc.AnyUncertain = true; }

                int totalChoices = winners.Count + (canHaveNoHitBranch ? 1 : 0);
                double branchWeight = totalChoices > 0 ? (h.ProbabilityWeight / totalChoices) : h.ProbabilityWeight;
                int choiceForkId = totalChoices > 1 ? ++ctx.NextEpistemicForkId : 0;
                int choiceOrd = 0;
                if (canHaveNoHitBranch)
                {
                    var noCast = h.Clone();
                    noCast.HasUncertainty = true;
                    noCast.ProbabilityWeight = branchWeight;
                    if (choiceForkId > 0) noCast.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, choiceForkId, choiceOrd++);
                    if (!isUncCast)
                    {
                        for (int a = 0; a < inRange.Count; a++)
                        {
                            var pa = inRange[a];
                            if (pa.Guaranteed && !noCast.Players[pa.Idx].IsGuaranteedAlive)
                                MarkConditionedDead(ref noCast.Players[pa.Idx], pa.Idx);
                            else if (!pa.Guaranteed && noCast.Players[pa.Idx].IsGuaranteedAlive && noCast.Players[pa.Idx].HasPositionUnknown)
                            {
                                PartitionUnknownPlayerTilesByRange(ctx, monster, noCast.Players[pa.Idx], out _, out var outTiles);
                                if (outTiles != null && outTiles.Count > 0)
                                    noCast.Players[pa.Idx].FeasibleUnknownTiles = outTiles;
                            }
                        }
                    }
                    nextFrontier.Add(noCast);
                    acc.AnyMiss = true;
                    RecordStochasticWorldProb(acc, 0.0);
                }

                for (int wi = 0; wi < winners.Count; wi++)
                {
                    var w = winners[wi];
                    var branch = h.Clone();
                    branch.ProbabilityWeight = branchWeight;
                    if (choiceForkId > 0) branch.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, choiceForkId, choiceOrd++);
                    if (isUncCast || ambig || canHaveNoHitBranch) branch.HasUncertainty = true;
                    if (!branch.Players[w.Idx].IsGuaranteedAlive && branch.Players[w.Idx].HasHp)
                    {
                        branch.Players[w.Idx].MinHp = Math.Max(1, branch.Players[w.Idx].MinHp);
                        branch.Players[w.Idx].PossibleDead = false;
                    }
                    if (branch.Players[w.Idx].HasPositionUnknown)
                    {
                        PartitionUnknownPlayerTilesByRange(ctx, monster, branch.Players[w.Idx], out var winInTiles, out _);
                        if (winInTiles != null && winInTiles.Count > 0)
                            branch.Players[w.Idx].FeasibleUnknownTiles = winInTiles;
                    }
                    // Condition unknown-position rivals to tiles not strictly closer than winner w (exact nearest-target consistency).
                    if (w.MinDist >= 0 && ctx.Board != null && monster.CurrentLandId >= 0 && ctx.Board.Contains(monster.CurrentLandId))
                    {
                        for (int oi = 0; oi < branch.Players.Length; oi++)
                        {
                            if (oi == w.Idx || !branch.Players[oi].CanBeAlive || !ctx.PlayerMeta[oi].IsSkillTargetable) continue;
                            if (!branch.Players[oi].HasPositionUnknown) continue;
                            var rivalTiles = CollectFeasiblePlayerTiles(ctx.Board, branch.Players[oi], ctx.KnownBornTiles);
                            if (rivalTiles.Count == 0) continue;
                            var kept = new HashSet<int>();
                            for (int rti = 0; rti < rivalTiles.Count; rti++)
                            {
                                int rd = LandingThreatSkillSimulator.DirectedDistance(ctx.Board, monster.CurrentLandId, rivalTiles[rti]);
                                if (rd >= w.MinDist || rd > MonsterDiceModel.DuelMissileRange)
                                    kept.Add(rivalTiles[rti]);
                            }
                            if (kept.Count > 0 && kept.Count < rivalTiles.Count)
                                branch.Players[oi].FeasibleUnknownTiles = kept;
                        }
                    }

                    // The challenge observes actual post-hit HP, including the two Whetstone
                    // intervals. Only subsequent simulation uses the round's one-HP floor.
                    ref var victim = ref branch.Players[w.Idx];
                    var before = victim;
                    ResolvePartner306ReduceBounds(ctx, branch, w.Idx, out int p306Min, out int p306Max, monster);
                    ApplyHistoryHit(ctx, branch, w.Idx,
                        MonsterDiceModel.DuelMissileDamage, MonsterDiceModel.DuelMissileDamage, w.NancyDist,
                        out int minD, out int maxD, out long minDLong, p306Min, p306Max, assumeSurvivesRound: false);
                    bool canSurvive = victim.CanBeAlive;
                    bool mustSurvive = victim.IsGuaranteedAlive;
                    victim.MinHp = Math.Max(1, victim.MinHp);
                    victim.MaxHp = Math.Max(1, victim.MaxHp);
                    victim.PossibleDead = before.PossibleDead;
                    victim.DirectDamagePossibleDead = before.DirectDamagePossibleDead;
                    victim.DirectDamageGuaranteedDead = before.DirectDamageGuaranteedDead;

                    bool canRangedChallenge = ctx.PlayerMeta[w.Idx].IsSkillTargetable && canSurvive && branch.Players[w.Idx].CanHaveProblemStudent;
                    bool mustRangedChallenge = canRangedChallenge && mustSurvive && branch.Players[w.Idx].MustHaveProblemStudent;
                    if (w.Idx == 0)
                    {
                        branch.ActorAnyHit = true;
                        branch.HitByCurrentMonster = true;
                        RecordStochasticWorldProb(acc, 1.0);
                        RecordActorHitSample(acc, w.NancyDist, minD, maxD, branchWeight,
                            isUncertain: isUncCast || ambig || canHaveNoHitBranch,
                            teleportsToBorn: false, appliesAttention: false, isUncondGawu: false, isPassThrough: false,
                            fromUncertainHistory: branch.HasAnyUncertainty,
                            minDLong: minDLong);
                        if (string.IsNullOrEmpty(acc.ConditionNote))
                        {
                            acc.ConditionNote = isUncCast
                                ? GetDefaultSkillConditionNote(monster, baseUncertain: false, isUncertain: true)
                                : (ambig
                                    ? "6格内等距目标待确认(+问题学生远程挑战)"
                                    : GetDefaultSkillConditionNote(monster, baseUncertain: false, isUncertain: false));
                        }
                    }
                    else
                    {
                        acc.AnyMiss = true;
                        RecordStochasticWorldProb(acc, 0.0);
                    }

                    if (canRangedChallenge)
                    {
                        if (!mustRangedChallenge && victim.CanHaveStealth)
                        {
                            // The intact-stealth alternatives have different HP and mark evidence.
                            // A marked target can avoid the challenge only on a lethal missile.
                            int choices = 1 + (victim.MustHaveProblemStudent ? 0 : 1) + (mustSurvive ? 0 : 1);
                            if (nextFrontier.Count + choices <= DirectDamageSimulationContext.MaxFrontierHistories)
                            {
                                int fork = ++ctx.NextEpistemicForkId;
                                int choice = 0;
                                branch.ProbabilityWeight /= choices;
                                branch.HasUncertainty = true;
                                if (!victim.MustHaveProblemStudent)
                                {
                                    var unmarked = branch.Clone();
                                    unmarked.EpistemicPath = AppendEpistemicStep(branch.EpistemicPath, fork, choice++);
                                    unmarked.Players[w.Idx].CanHaveProblemStudent = false;
                                    nextFrontier.Add(unmarked);
                                }
                                victim.MustHaveProblemStudent = true;
                                if (!mustSurvive)
                                {
                                    var lethal = branch.Clone();
                                    lethal.EpistemicPath = AppendEpistemicStep(branch.EpistemicPath, fork, choice++);
                                    ref var floored = ref lethal.Players[w.Idx];
                                    floored.MinHp = floored.MaxHp = 1;
                                    floored.HasHp = floored.HasFiniteMaxHp = true;
                                    if (w.Idx == 0)
                                    {
                                        long lethalMin = Math.Max(branch.ActorCumMinDmgLong,
                                            SaturatingAddLong(h.ActorCumMinDmgLong, before.MinHp));
                                        if (before.HasFiniteMaxHp)
                                            branch.ActorCumMaxDmg = Math.Min(branch.ActorCumMaxDmg,
                                                SaturatingAdd(h.ActorCumMaxDmg, before.MaxHp - 1));
                                        // Earlier direct damage and remaining HP vary inversely. A lethal
                                        // missile must use up the full HP budget. After an earlier one-HP
                                        // floor, only a zero-damage missile can leave that actor standing.
                                        if (!h.ActorCombatPossible && h.ActorDirectDamageToZero > 0)
                                        {
                                            lethalMin = Math.Max(lethalMin, h.ActorDirectDamageToZero);
                                            long survivorMax = h.ActorDirectDamageToZero - 1;
                                            if (minD == 0) survivorMax = Math.Max(survivorMax, h.ActorCumMaxDmg);
                                            branch.ActorCumMaxDmg = (int)Math.Min(branch.ActorCumMaxDmg, survivorMax);
                                        }
                                        lethal.ActorCumMinDmgLong = lethalMin;
                                        lethal.ActorCumMinDmg = (int)Math.Min(int.MaxValue, lethalMin);
                                    }
                                    nextFrontier.Add(lethal);
                                }
                                branch.EpistemicPath = AppendEpistemicStep(branch.EpistemicPath, fork, choice);
                                mustRangedChallenge = true;
                            }
                            else ctx.FrontierOverflowUnresolved = true;
                        }

                        victim.MustHaveStealth = false;
                        if (mustRangedChallenge) victim.CanHaveStealth = false;
                        if (w.Idx == 0)
                            CreditRangedCombatOnHistory(branch, guaranteedHit: mustRangedChallenge, possibleHit: true);
                        else if (victim.MinHp > 1)
                        {
                            victim.MinHp = 1;
                            branch.HasUncertainty = true;
                        }
                    }
                    nextFrontier.Add(branch);
                }
            }
        }

        /// <summary>
        /// Evaluates Extreme 学院安全官 (1018) passive 「戒严」(101812, Buff 10181201, Params=[2101001,3,500,2]):
        /// at end of 1018's turn (after movement combat has already updated 【问题学生】 on each stochastic/epistemic branch),
        /// remotely challenges all 【问题学生】 holders when living marked count &gt;= 3 (or &gt;= 2 if 1018 HP &lt; 50%).
        /// </summary>
        internal static RangedCombatStepBounds EvaluateEndOfTurnMartialLaw101812(
            DirectDamageSimulationContext ctx,
            MonsterState monster,
            int difficulty,
            bool actorCanBeAttacked)
        {
            if (ctx == null || monster == null || ctx.Frontier == null || ctx.Frontier.Count == 0)
                return default;
            if (monster.HeroId != MonsterDiceModel.HeroIdSecurityOfficer_1018)
                return default;
            if (monster.HasHp && monster.Hp <= 0)
                return default;

            bool activeConfirmed = monster.Has1018ExtremeMartialLawPassive || difficulty >= MonsterDiceModel.MagicAcademyExtremeDifficulty;
            bool activeInactive = !activeConfirmed &&
                ((difficulty >= 0 && difficulty < MonsterDiceModel.MagicAcademyExtremeDifficulty) || monster.HasCompleteBuffInventory);
            if (activeInactive)
                return default;

            bool hpKnown = monster.HasHp && monster.MaxHp > 0;
            bool hpLt50 = hpKnown && MonsterDiceModel.IsBelowHalfHpStrict(monster.Hp, monster.MaxHp);
            int minThreshold = hpKnown
                ? (hpLt50 ? MonsterDiceModel.MartialLawLowHpThreshold : MonsterDiceModel.MartialLawBaseThreshold)
                : MonsterDiceModel.MartialLawLowHpThreshold;
            int maxThreshold = hpKnown
                ? minThreshold
                : MonsterDiceModel.MartialLawBaseThreshold;

            bool anyActorThreat = false;
            var nextFrontier = new List<DirectDamageHistory>(ctx.Frontier.Count * 2);
            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                var h = ctx.Frontier[hi];
                h.LastStepRangedCombatLo = 0.0;
                h.LastStepRangedCombatHi = 0.0;
                h.LastStepRangedCombatLoPos = false;
                h.LastStepRangedCombatHiPos = false;
                h.LastStepRangedCombatLoExact = false;
                h.LastStepRangedCombatHiExact = false;

                int minMarked = 0;
                int maxMarked = 0;
                for (int pi = 0; pi < h.Players.Length; pi++)
                {
                    if (!h.Players[pi].CanBeAlive) continue;
                    if (h.Players[pi].MustHaveProblemStudent) minMarked++;
                    if (h.Players[pi].CanHaveProblemStudent) maxMarked++;
                }

                bool canGlobalTrigger = maxMarked >= minThreshold;
                bool mustGlobalTrigger = activeConfirmed && minMarked >= maxThreshold;
                if (!canGlobalTrigger)
                {
                    nextFrontier.Add(h);
                    continue;
                }

                void ApplyTriggeredMartialLaw(DirectDamageHistory th, bool guaranteedGlobal, bool forceActorMarked = false)
                {
                    // Empirical 3,052-replay server truth: 101812 Martial Law bypasses Bonnie stealth (1270202,
                    // immediately stripping it!), Hannah Float (3050101), and Iron Maiden (1030101/1030201).
                    for (int pi = 1; pi < th.Players.Length; pi++)
                    {
                        if (!th.Players[pi].CanBeAlive || !th.Players[pi].CanHaveProblemStudent) continue;
                        if (ctx.PlayerMeta[pi].IsSkillTargetable)
                        {
                            if (th.Players[pi].MinHp > 1) th.Players[pi].MinHp = 1;
                            bool mustHitPi = guaranteedGlobal && th.Players[pi].MustHaveProblemStudent && th.Players[pi].IsGuaranteedAlive;
                            th.Players[pi].MustHaveProblemStudent = false;
                            if (guaranteedGlobal) th.Players[pi].CanHaveProblemStudent = false;
                            if (th.Players[pi].CanHaveStealth)
                            {
                                th.Players[pi].MustHaveStealth = false;
                                if (mustHitPi) th.Players[pi].CanHaveStealth = false;
                            }
                        }
                    }

                    if (actorCanBeAttacked && th.Players.Length > 0 && th.Players[0].CanBeAlive && th.Players[0].CanHaveProblemStudent)
                    {
                        bool mustHitActor = guaranteedGlobal && (forceActorMarked || th.Players[0].MustHaveProblemStudent) && th.Players[0].IsGuaranteedAlive;
                        CreditRangedCombatOnHistory(th, guaranteedHit: mustHitActor, possibleHit: true);
                        th.Players[0].MustHaveProblemStudent = false;
                        if (guaranteedGlobal) th.Players[0].CanHaveProblemStudent = false;
                        if (th.Players[0].CanHaveStealth)
                        {
                            th.Players[0].MustHaveStealth = false;
                            if (mustHitActor) th.Players[0].CanHaveStealth = false;
                        }
                        if (!mustHitActor) th.HasUncertainty = true;
                        anyActorThreat = true;
                    }
                }

                bool splitActorMarkOnGuaranteedTrig =
                    mustGlobalTrigger &&
                    actorCanBeAttacked &&
                    h.Players.Length > 0 &&
                    h.Players[0].CanBeAlive &&
                    h.Players[0].CanHaveStealth &&
                    h.Players[0].CanHaveProblemStudent &&
                    !h.Players[0].MustHaveProblemStudent;

                if (mustGlobalTrigger && !splitActorMarkOnGuaranteedTrig)
                {
                    ApplyTriggeredMartialLaw(h, guaranteedGlobal: true);
                    nextFrontier.Add(h);
                }
                else if (splitActorMarkOnGuaranteedTrig &&
                         nextFrontier.Count + (ctx.Frontier.Count - hi) * 2 <= DirectDamageSimulationContext.MaxFrontierHistories)
                {
                    // Martial Law triggers from teammates, while stealthed actor's 2101001 mark is uncertain:
                    // split actor-unmarked (stealth intact) vs actor-marked (challenged & stealth broken).
                    int forkId = ++ctx.NextEpistemicForkId;
                    double halfW = h.ProbabilityWeight * 0.5;

                    var noActorMark = h.Clone();
                    noActorMark.ProbabilityWeight = halfW;
                    noActorMark.HasUncertainty = true;
                    noActorMark.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, forkId, 0);
                    noActorMark.Players[0].CanHaveProblemStudent = false;
                    ApplyTriggeredMartialLaw(noActorMark, guaranteedGlobal: true);
                    nextFrontier.Add(noActorMark);

                    var yesActorMark = h.Clone();
                    yesActorMark.ProbabilityWeight = halfW;
                    yesActorMark.HasUncertainty = true;
                    yesActorMark.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, forkId, 1);
                    yesActorMark.Players[0].MustHaveProblemStudent = true;
                    ApplyTriggeredMartialLaw(yesActorMark, guaranteedGlobal: true, forceActorMarked: true);
                    nextFrontier.Add(yesActorMark);
                }
                else if (nextFrontier.Count + (ctx.Frontier.Count - hi) * 2 <= DirectDamageSimulationContext.MaxFrontierHistories)
                {
                    // Split triggered vs untriggered Martial Law worlds so downstream 1077 sees exact
                    // mark preservation when untriggered and exact 101811 removal + 1270202 stealth break when triggered!
                    int forkId = ++ctx.NextEpistemicForkId;
                    double halfW = h.ProbabilityWeight * 0.5;

                    var noTrig = h.Clone();
                    noTrig.ProbabilityWeight = halfW;
                    noTrig.HasUncertainty = true;
                    noTrig.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, forkId, 0);
                    nextFrontier.Add(noTrig);

                    var yesTrig = h.Clone();
                    yesTrig.ProbabilityWeight = halfW;
                    yesTrig.HasUncertainty = true;
                    yesTrig.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, forkId, 1);
                    ApplyTriggeredMartialLaw(yesTrig, guaranteedGlobal: true);
                    nextFrontier.Add(yesTrig);
                }
                else
                {
                    ctx.FrontierOverflowUnresolved = true;
                    ApplyTriggeredMartialLaw(h, guaranteedGlobal: false);
                    nextFrontier.Add(h);
                }
            }

            // Equal final states can have different movement vs ranged hit contributions.
            var bounds = anyActorThreat
                ? ReduceRangedCombatStepBounds(nextFrontier, "戒严·远程挑战", conservative: ctx.FrontierOverflowUnresolved)
                : default;
            CompressFrontier(ctx, nextFrontier);
            return bounds;
        }

        private struct MultiSubstepLeaf
        {
            public DirectDamageHistory Hist;
            public DirectDamageSubtotal Damage;
            public int MinActorDist;
            public bool ActorHit;
            public bool ActorHitMayMiss;
            public bool ActorExiled;
            public bool AnyUnc;
        }

        private static int ResolveCasterToVictimNancyDist(BoardGraph board, MonsterState caster, DirectDamagePlayerSim victim, IReadOnlyList<int> knownBornTiles)
        {
            if (board == null || caster == null || caster.CurrentLandId < 0 || !board.Contains(caster.CurrentLandId))
                return -1;
            if (victim.HasPositionUnknown)
            {
                return ResolveUniformFeasibleNancyDistance(
                    board, caster.CurrentLandId, knownBornTiles,
                    useBornSet: victim.BornUnknown && !victim.UnknownCurrentTile,
                    feasibleUnknownTiles: victim.FeasibleUnknownTiles);
            }
            if (victim.EffectiveLandId < 0 || !board.Contains(victim.EffectiveLandId))
                return -1;
            int d = LandingThreatSkillSimulator.DirectedDistance(board, caster.CurrentLandId, victim.EffectiveLandId);
            return d < int.MaxValue ? d : -1;
        }

        private static void EvaluateAoeMembership(
            BoardGraph board,
            DirectDamagePlayerSim center,
            DirectDamagePlayerSim victim,
            int aoeRadius,
            IReadOnlyList<int> knownBornTiles,
            out bool canBeInAoe,
            out bool guaranteedInAoe,
            out HashSet<int> hitCenters, out HashSet<int> missCenters,
            out HashSet<int> hitVictims, out HashSet<int> missVictims)
        {
            hitCenters = missCenters = hitVictims = missVictims = null;
            if (board == null)
            {
                canBeInAoe = true;
                guaranteedInAoe = false;
                return;
            }
            if (!center.HasPositionUnknown && !victim.HasPositionUnknown)
            {
                if (!board.Contains(center.EffectiveLandId) || !board.Contains(victim.EffectiveLandId))
                {
                    canBeInAoe = false;
                    guaranteedInAoe = false;
                    return;
                }
                int d = LandingThreatSkillSimulator.DirectedDistance(board, center.EffectiveLandId, victim.EffectiveLandId);
                bool hit = d >= 0 && d <= aoeRadius;
                canBeInAoe = hit;
                guaranteedInAoe = hit;
                return;
            }

            // Conservative exact check when either center or victim has unknown position.
            var centerTiles = CollectFeasiblePlayerTiles(board, center, knownBornTiles);
            var victimTiles = CollectFeasiblePlayerTiles(board, victim, knownBornTiles);
            if (centerTiles.Count == 0 || victimTiles.Count == 0)
            {
                canBeInAoe = true;
                guaranteedInAoe = false;
                return;
            }
            // Each branch keeps only tiles with at least one compatible opposite endpoint.
            if (center.HasPositionUnknown)
            {
                hitCenters = new HashSet<int>();
                missCenters = new HashSet<int>();
            }
            if (victim.HasPositionUnknown)
            {
                hitVictims = new HashSet<int>();
                missVictims = new HashSet<int>();
            }
            canBeInAoe = false;
            guaranteedInAoe = true;
            for (int ci = 0; ci < centerTiles.Count; ci++)
            {
                int origin = centerTiles[ci];
                var fwd = LandingThreatSkillSimulator.ComputeDirectedForwardDistances(board, origin, aoeRadius);
                for (int vi = 0; vi < victimTiles.Count; vi++)
                {
                    int tile = victimTiles[vi];
                    if (fwd.ContainsKey(tile))
                    {
                        canBeInAoe = true;
                        hitCenters?.Add(origin);
                        hitVictims?.Add(tile);
                    }
                    else
                    {
                        guaranteedInAoe = false;
                        missCenters?.Add(origin);
                        missVictims?.Add(tile);
                    }
                }
            }
        }

        private static List<int> CollectFeasiblePlayerTiles(BoardGraph board, DirectDamagePlayerSim ps, IReadOnlyList<int> knownBornTiles)
        {
            var tiles = new List<int>(8);
            if (board == null) return tiles;
            if (!ps.HasPositionUnknown)
            {
                if (ps.EffectiveLandId >= 0 && board.Contains(ps.EffectiveLandId))
                    tiles.Add(ps.EffectiveLandId);
                return tiles;
            }
            if (ps.FeasibleUnknownTiles != null && ps.FeasibleUnknownTiles.Count > 0)
            {
                foreach (int tid in ps.FeasibleUnknownTiles)
                    if (board.Contains(tid)) tiles.Add(tid);
                return tiles;
            }
            if (ps.BornUnknown && !ps.UnknownCurrentTile && knownBornTiles != null && knownBornTiles.Count > 0)
            {
                for (int i = 0; i < knownBornTiles.Count; i++)
                    if (board.Contains(knownBornTiles[i])) tiles.Add(knownBornTiles[i]);
                return tiles;
            }
            foreach (var n in board.ActiveNodes()) tiles.Add(n.Id);
            return tiles;
        }

        private static List<MultiSubstepLeaf> ApplyHighestHpAoeSubstep(
            DirectDamageSimulationContext ctx,
            MonsterState monster,
            List<MultiSubstepLeaf> leaves,
            int aoeRadius,
            int baseDamage,
            ref bool stepUncertain)
        {
            const int MaxSubstepLeaves = 32;
            var output = new List<MultiSubstepLeaf>(leaves.Count * 2);

            for (int li = 0; li < leaves.Count; li++)
            {
                var leaf = leaves[li];
                var h = leaf.Hist;

                var inRange = new List<(int Idx, int Dist, bool GuaranteedInRange)>(4);
                for (int pi = 0; pi < h.Players.Length; pi++)
                {
                    if (!h.Players[pi].CanBeAlive || !ctx.PlayerMeta[pi].IsSkillTargetable) continue;
                    EvaluateSkillRangeForPlayer(ctx.Board, monster, h.Players[pi], ctx.KnownBornTiles,
                        out bool canBe, out bool guar, out _, out _, out _, out int dist);
                    if (canBe) inRange.Add((pi, dist, guar));
                }

                if (inRange.Count == 0)
                {
                    output.Add(leaf);
                    continue;
                }

                // Sound epistemic tie-break on highest HP (valid under both seat-order and uniform-random tie-breaking).
                var winners = new List<(int Idx, int Dist, bool GuaranteedInRange)>(4);
                int guaranteedWinner = -1;
                bool anyGuaranteedEligible = false;
                for (int a = 0; a < inRange.Count; a++)
                {
                    var pa = inRange[a];
                    var simA = h.Players[pa.Idx];
                    if (simA.IsGuaranteedAlive && pa.GuaranteedInRange) anyGuaranteedEligible = true;
                    bool blocked = false;
                    bool strictlyBeatsAll = simA.IsGuaranteedAlive && pa.GuaranteedInRange;
                    for (int b = 0; b < inRange.Count; b++)
                    {
                        if (a == b) continue;
                        var pb = inRange[b];
                        var simB = h.Players[pb.Idx];
                        bool bGuar = simB.IsGuaranteedAlive && pb.GuaranteedInRange;
                        if (bGuar && simB.MinHp > simA.MaxHp) { blocked = true; break; }
                        if (!(simA.MinHp > simB.MaxHp)) strictlyBeatsAll = false;
                    }
                    if (!blocked) winners.Add(pa);
                    if (strictlyBeatsAll && !blocked) guaranteedWinner = pa.Idx;
                }

                bool canHaveNoTarget = !anyGuaranteedEligible;
                bool ambig = guaranteedWinner < 0 || winners.Count > 1 || canHaveNoTarget;
                if (ambig) stepUncertain = true;

                int totalChoices = winners.Count + (canHaveNoTarget ? 1 : 0);
                double wScale = totalChoices > 0 ? (1.0 / totalChoices) : 1.0;
                int forkId = totalChoices > 1 ? ++ctx.NextEpistemicForkId : 0;
                int choiceOrd = 0;

                // A missed cast rules out every eligible tile. A higher-HP non-winner
                // must also have been out of range, even on subsequent casts.
                void ConstrainSelection(DirectDamageHistory branch, int winner)
                {
                    if (winner >= 0)
                    {
                        branch.Players[winner].MinHp = Math.Max(1, branch.Players[winner].MinHp);
                        branch.Players[winner].PossibleDead = false;
                    }
                    for (int j = 0; j < inRange.Count; j++)
                    {
                        int idx = inRange[j].Idx;
                        if (idx == winner) continue;
                        ref var player = ref branch.Players[idx];
                        if (winner >= 0 && inRange[j].GuaranteedInRange)
                        {
                            // A tie is possible. A strictly higher rival would
                            // have won, including on a later tier of this cast.
                            ref var selected = ref branch.Players[winner];
                            if (player.IsGuaranteedAlive)
                                selected.MinHp = Math.Max(selected.MinHp, player.MinHp);
                            if (selected.HasFiniteMaxHp && (!player.HasFiniteMaxHp || player.MaxHp > selected.MaxHp))
                            {
                                player.MaxHp = selected.MaxHp;
                                player.HasFiniteMaxHp = true;
                            }
                            continue;
                        }
                        if (!player.HasPositionUnknown || !player.IsGuaranteedAlive ||
                            (winner >= 0 && player.MinHp <= branch.Players[winner].MaxHp)) continue;
                        PartitionUnknownPlayerTilesByRange(ctx, monster, player, out _, out var outside);
                        if (outside != null && outside.Count > 0) branch.Players[idx].FeasibleUnknownTiles = outside;
                    }
                }

                if (canHaveNoTarget)
                {
                    var noLeaf = leaf;
                    noLeaf.Hist = h.Clone();
                    ConstrainSelection(noLeaf.Hist, -1);
                    noLeaf.Hist.ProbabilityWeight *= wScale;
                    noLeaf.Hist.HasUncertainty = true;
                    if (forkId > 0) noLeaf.Hist.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, forkId, choiceOrd++);
                    noLeaf.AnyUnc = true;
                    output.Add(noLeaf);
                }

                for (int wi = 0; wi < winners.Count; wi++)
                {
                    var w = winners[wi];
                    var baseHist = h.Clone();
                    ConstrainSelection(baseHist, w.Idx);
                    var castDamage = leaf.Damage;
                    castDamage.ConstrainToHp(baseHist.Players[0].MinHp, baseHist.Players[0].MaxHp);
                    baseHist.ProbabilityWeight *= wScale;
                    if (forkId > 0) baseHist.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, forkId, choiceOrd++);
                    if (ambig) baseHist.HasUncertainty = true;
                    if (baseHist.Players[w.Idx].HasPositionUnknown)
                    {
                        PartitionUnknownPlayerTilesByRange(ctx, monster, baseHist.Players[w.Idx], out var winInTiles, out _);
                        if (winInTiles != null && winInTiles.Count > 0)
                            baseHist.Players[w.Idx].FeasibleUnknownTiles = winInTiles;
                    }

                    // Apply AoE damage to all living skill-targetable players within <= aoeRadius of primary target w.
                    var subList = new List<MultiSubstepLeaf>(2)
                    {
                        new MultiSubstepLeaf
                        {
                            Hist = baseHist,
                            Damage = castDamage,
                            MinActorDist = leaf.MinActorDist,
                            ActorHit = leaf.ActorHit,
                            ActorHitMayMiss = leaf.ActorHitMayMiss,
                            ActorExiled = leaf.ActorExiled,
                            AnyUnc = leaf.AnyUnc || ambig
                        }
                    };

                    for (int pi = 0; pi < baseHist.Players.Length; pi++)
                    {
                        if (!baseHist.Players[pi].CanBeAlive || !ctx.PlayerMeta[pi].IsSkillTargetable) continue;
                        bool canSplit = output.Count + subList.Count * 2 <= MaxSubstepLeaves;
                        var nextSubs = new List<MultiSubstepLeaf>(subList.Count);
                        for (int si = 0; si < subList.Count; si++)
                        {
                            var cur = subList[si];
                            bool canHitAoe = true, guarHitAoe = true;
                            HashSet<int> hitCenters = null, missCenters = null, hitVictims = null, missVictims = null;
                            if (pi != w.Idx)
                                EvaluateAoeMembership(ctx.Board, cur.Hist.Players[w.Idx], cur.Hist.Players[pi],
                                    aoeRadius, ctx.KnownBornTiles, out canHitAoe, out guarHitAoe,
                                    out hitCenters, out missCenters, out hitVictims, out missVictims);
                            if (!canHitAoe)
                            {
                                nextSubs.Add(cur);
                                continue;
                            }
                            bool splitVictim = !guarHitAoe && canSplit;
                            if (!guarHitAoe) stepUncertain = true;
                            int nancyDist = ResolveCasterToVictimNancyDist(ctx.Board, monster, cur.Hist.Players[pi], ctx.KnownBornTiles);
                            if (splitVictim)
                            {
                                int vFork = ++ctx.NextEpistemicForkId;
                                var missL = cur;
                                missL.Hist = cur.Hist.Clone();
                                missL.Hist.ProbabilityWeight *= 0.5;
                                missL.Hist.EpistemicPath = AppendEpistemicStep(cur.Hist.EpistemicPath, vFork, 0);
                                missL.Hist.HasUncertainty = true;
                                missL.AnyUnc = true;
                                if (missCenters != null) missL.Hist.Players[w.Idx].FeasibleUnknownTiles = missCenters;
                                if (missVictims != null) missL.Hist.Players[pi].FeasibleUnknownTiles = missVictims;
                                nextSubs.Add(missL);

                                var hitL = cur;
                                hitL.Hist = cur.Hist.Clone();
                                hitL.Hist.ProbabilityWeight *= 0.5;
                                hitL.Hist.EpistemicPath = AppendEpistemicStep(cur.Hist.EpistemicPath, vFork, 1);
                                hitL.Hist.HasUncertainty = true;
                                hitL.AnyUnc = true;
                                if (hitCenters != null) hitL.Hist.Players[w.Idx].FeasibleUnknownTiles = hitCenters;
                                if (hitVictims != null)
                                {
                                    hitL.Hist.Players[pi].FeasibleUnknownTiles = hitVictims;
                                    nancyDist = ResolveCasterToVictimNancyDist(ctx.Board, monster, hitL.Hist.Players[pi], ctx.KnownBornTiles);
                                }
                                ResolvePartner306ReduceBounds(ctx, hitL.Hist, pi, out int p306MinS, out int p306MaxS, pi == w.Idx ? monster : null);
                                hitL.Damage = ApplyHistoryHit(ctx, hitL.Hist, pi, baseDamage, baseDamage, nancyDist,
                                    out _, out _, out _, p306MinS, p306MaxS, subtotal: hitL.Damage);
                                if (pi == 0)
                                {
                                    hitL.ActorHit = true;
                                    if (nancyDist >= 0 && nancyDist < hitL.MinActorDist) hitL.MinActorDist = nancyDist;
                                }
                                nextSubs.Add(hitL);
                            }
                            else
                            {
                                var hitL = cur;
                                if (!guarHitAoe)
                                {
                                    hitL.Hist.HasUncertainty = true;
                                    hitL.AnyUnc = true;
                                    ctx.FrontierOverflowUnresolved = true;
                                }
                                ResolvePartner306ReduceBounds(ctx, hitL.Hist, pi, out int p306Min, out int p306Max, pi == w.Idx ? monster : null);
                                hitL.Damage = ApplyHistoryHit(ctx, hitL.Hist, pi, baseDamage, baseDamage, nancyDist,
                                    out _, out _, out _, p306Min, p306Max, mayMiss: !guarHitAoe, subtotal: hitL.Damage);
                                if (pi == 0)
                                {
                                    hitL.ActorHit = true;
                                    if (!guarHitAoe) hitL.ActorHitMayMiss = true;
                                    if (nancyDist >= 0 && nancyDist < hitL.MinActorDist) hitL.MinActorDist = nancyDist;
                                }
                                nextSubs.Add(hitL);
                            }
                        }
                        subList = nextSubs;
                    }

                    for (int si = 0; si < subList.Count; si++) output.Add(subList[si]);
                }
            }

            return output;
        }

        private static List<MultiSubstepLeaf> ApplyExileNearestSubstep(
            DirectDamageSimulationContext ctx,
            MonsterState monster,
            List<MultiSubstepLeaf> leaves,
            ref bool stepUncertain)
        {
            var output = new List<MultiSubstepLeaf>(leaves.Count * 2);
            var fwdFromCaster = (ctx.Board != null && monster.CurrentLandId >= 0 && ctx.Board.Contains(monster.CurrentLandId))
                ? LandingThreatSkillSimulator.ComputeDirectedForwardDistances(ctx.Board, monster.CurrentLandId)
                : null;

            for (int li = 0; li < leaves.Count; li++)
            {
                var leaf = leaves[li];
                var h = leaf.Hist;

                var reachable = new List<(int Idx, int MinDist, int MaxDist, bool Guaranteed)>(4);
                for (int pi = 0; pi < h.Players.Length; pi++)
                {
                    var ps = h.Players[pi];
                    if (!ps.CanBeAlive || !ctx.PlayerMeta[pi].IsSkillTargetable) continue;
                    if (fwdFromCaster == null)
                    {
                        reachable.Add((pi, -1, -1, false));
                        continue;
                    }
                    if (!ps.HasPositionUnknown)
                    {
                        if (fwdFromCaster.TryGetValue(ps.EffectiveLandId, out int d))
                            reachable.Add((pi, d, d, true));
                    }
                    else
                    {
                        var tiles = CollectFeasiblePlayerTiles(ctx.Board, ps, ctx.KnownBornTiles);
                        int minD = int.MaxValue, maxD = -1;
                        bool anyReach = false, allReach = tiles.Count > 0;
                        for (int ti = 0; ti < tiles.Count; ti++)
                        {
                            if (fwdFromCaster.TryGetValue(tiles[ti], out int d))
                            {
                                anyReach = true;
                                if (d < minD) minD = d;
                                if (d > maxD) maxD = d;
                            }
                            else
                            {
                                allReach = false;
                            }
                        }
                        if (anyReach) reachable.Add((pi, minD, maxD, allReach));
                    }
                }

                if (reachable.Count == 0)
                {
                    output.Add(leaf);
                    continue;
                }

                var winners = new List<(int Idx, int MinDist, int MaxDist)>(4);
                int guaranteedWinner = -1;
                bool anyGuaranteed = false;
                for (int a = 0; a < reachable.Count; a++)
                {
                    var pa = reachable[a];
                    if (h.Players[pa.Idx].IsGuaranteedAlive && pa.Guaranteed) anyGuaranteed = true;
                    bool blocked = false;
                    bool beatsAll = h.Players[pa.Idx].IsGuaranteedAlive && pa.Guaranteed && pa.MaxDist >= 0;
                    for (int b = 0; b < reachable.Count; b++)
                    {
                        if (a == b) continue;
                        var pb = reachable[b];
                        bool bGuar = h.Players[pb.Idx].IsGuaranteedAlive && pb.Guaranteed;
                        bool bMustBeatA = pb.MaxDist >= 0 && pa.MinDist >= 0 && pb.MaxDist < pa.MinDist;
                        bool bCanTieOrBeatA = pa.MaxDist < 0 || pb.MinDist < 0 || pb.MinDist <= pa.MaxDist;
                        if (bGuar && bMustBeatA) { blocked = true; break; }
                        if (bCanTieOrBeatA) beatsAll = false;
                    }
                    if (!blocked) winners.Add((pa.Idx, pa.MinDist, pa.MaxDist));
                    if (beatsAll && !blocked) guaranteedWinner = pa.Idx;
                }

                bool canNoTarget = !anyGuaranteed;
                bool ambig = guaranteedWinner < 0 || winners.Count > 1 || canNoTarget;
                if (ambig) stepUncertain = true;

                int totalChoices = winners.Count + (canNoTarget ? 1 : 0);
                double wScale = totalChoices > 0 ? (1.0 / totalChoices) : 1.0;
                int forkId = totalChoices > 1 ? ++ctx.NextEpistemicForkId : 0;
                int choiceOrd = 0;

                void ConstrainExilePositions(DirectDamageHistory branch, int winner, int winningMin)
                {
                    if (fwdFromCaster == null) return;
                    int winningMax = int.MaxValue;
                    for (int j = 0; j < reachable.Count; j++)
                    {
                        var rival = reachable[j];
                        if (rival.Idx != winner && rival.Guaranteed && h.Players[rival.Idx].IsGuaranteedAlive)
                            winningMax = Math.Min(winningMax, rival.MaxDist);
                    }
                    for (int j = 0; j < reachable.Count; j++)
                    {
                        int idx = reachable[j].Idx;
                        var p = h.Players[idx];
                        if (!p.HasPositionUnknown || (idx != winner && !p.IsGuaranteedAlive)) continue;
                        var domain = CollectFeasiblePlayerTiles(ctx.Board, p, ctx.KnownBornTiles);
                        var keep = new HashSet<int>();
                        for (int k = 0; k < domain.Count; k++)
                        {
                            bool reachableTile = fwdFromCaster.TryGetValue(domain[k], out int distance);
                            if (idx == winner ? reachableTile && distance <= winningMax :
                                !reachableTile || (winner >= 0 && distance >= winningMin)) keep.Add(domain[k]);
                        }
                        if (keep.Count > 0) branch.Players[idx].FeasibleUnknownTiles = keep;
                    }
                }

                if (canNoTarget)
                {
                    var noLeaf = leaf;
                    noLeaf.Hist = h.Clone();
                    ConstrainExilePositions(noLeaf.Hist, -1, -1);
                    noLeaf.Hist.ProbabilityWeight *= wScale;
                    noLeaf.Hist.HasUncertainty = true;
                    if (forkId > 0) noLeaf.Hist.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, forkId, choiceOrd++);
                    noLeaf.AnyUnc = true;
                    output.Add(noLeaf);
                }

                for (int wi = 0; wi < winners.Count; wi++)
                {
                    var w = winners[wi];
                    var outLeaf = leaf;
                    outLeaf.Hist = h.Clone();
                    ConstrainExilePositions(outLeaf.Hist, w.Idx, w.MinDist);
                    outLeaf.Hist.ProbabilityWeight *= wScale;
                    if (forkId > 0) outLeaf.Hist.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, forkId, choiceOrd++);
                    if (ambig)
                    {
                        outLeaf.Hist.HasUncertainty = true;
                        outLeaf.AnyUnc = true;
                    }

                    // 107801 Tier 3 (PlayExileShow IL): teleport target to BornLandId FIRST, then deal 3 damage.
                    int born = ctx.PlayerMeta[w.Idx].BornLandId;
                    // Repeated Exile returns to the same Born, including its narrowed domain.
                    if (!outLeaf.Hist.Players[w.Idx].BornUnknown || outLeaf.Hist.Players[w.Idx].UnknownCurrentTile)
                        outLeaf.Hist.Players[w.Idx].FeasibleUnknownTiles = null;
                    int damageDist;
                    if (born >= 0 && ctx.Board != null && ctx.Board.Contains(born))
                    {
                        outLeaf.Hist.Players[w.Idx].EffectiveLandId = born;
                        outLeaf.Hist.Players[w.Idx].BornUnknown = false;
                        outLeaf.Hist.Players[w.Idx].UnknownCurrentTile = false;
                        int postDist = LandingThreatSkillSimulator.DirectedDistance(ctx.Board, monster.CurrentLandId, born);
                        damageDist = postDist < int.MaxValue ? postDist : -1;
                    }
                    else
                    {
                        outLeaf.Hist.Players[w.Idx].BornUnknown = true;
                        outLeaf.Hist.Players[w.Idx].UnknownCurrentTile = false;
                        damageDist = ResolveCasterToVictimNancyDist(ctx.Board, monster, outLeaf.Hist.Players[w.Idx], ctx.KnownBornTiles);
                    }

                    ResolvePartner306ReduceBounds(ctx, outLeaf.Hist, w.Idx, out int p306Min, out int p306Max, null);
                    outLeaf.Damage = ApplyHistoryHit(ctx, outLeaf.Hist, w.Idx,
                        MonsterDiceModel.TierMagicExileDamage, MonsterDiceModel.TierMagicExileDamage, damageDist,
                        out _, out _, out _, p306Min, p306Max, subtotal: outLeaf.Damage);

                    if (w.Idx == 0)
                    {
                        outLeaf.ActorHit = true;
                        outLeaf.ActorExiled = true;
                        outLeaf.Hist.ActorExiled = true;
                        if (damageDist >= 0 && damageDist < outLeaf.MinActorDist) outLeaf.MinActorDist = damageDist;
                    }
                    output.Add(outLeaf);
                }
            }

            return output;
        }

        /// <summary>
        /// Simulates 果冻大法师 (1078)「位阶魔法」(107801, CD=1):
        /// Tier 1 (always): &gt;5 max-HP primary target -&gt; 3-tile AoE 2 dmg (summons 1023).
        /// Tier 2 (&gt;=2 stacks of Buff 10781102): &gt;5 max-HP primary target -&gt; 4-tile AoE 3 dmg.
        /// Tier 3 (&gt;=5 stacks of Buff 10781102): nearest target globally -&gt; teleport to Born + 3 dmg.
        /// </summary>
        private static void AdvanceJellyArchmage1078(
            DirectDamageSimulationContext ctx,
            MonsterState monster,
            SkillCastCertainty castCert,
            DirectDamagePerMonsterAccum acc,
            List<DirectDamageHistory> nextFrontier,
            ref bool stepUncertain)
        {
            bool isUncCast = castCert == SkillCastCertainty.Uncertain;
            int obsStacks = Math.Max(0, monster.EnhancedMagic1078Stacks);
            int[] regimes;
            if (obsStacks >= MonsterDiceModel.TierMagicExileMinStacks)
            {
                regimes = new[] { 3 };
            }
            else if (monster.HasCompleteBuffInventory)
            {
                regimes = obsStacks >= MonsterDiceModel.TierMagicLightningMinStacks
                    ? new[] { 2 }
                    : new[] { 1 };
            }
            else
            {
                regimes = obsStacks >= MonsterDiceModel.TierMagicLightningMinStacks
                    ? new[] { 2, 3 }
                    : new[] { 1, 2, 3 };
            }

            bool multiRegime = regimes.Length > 1;
            if (multiRegime)
            {
                stepUncertain = true;
                acc.AnyUncertain = true;
            }

            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                var h = ctx.Frontier[hi];
                acc.TotalWeightMass += h.ProbabilityWeight;

                int topChoices = regimes.Length + (isUncCast ? 1 : 0);
                double topW = topChoices > 0 ? (h.ProbabilityWeight / topChoices) : h.ProbabilityWeight;
                int topForkId = topChoices > 1 ? ++ctx.NextEpistemicForkId : 0;
                int topOrd = 0;

                if (isUncCast)
                {
                    var noCast = h.Clone();
                    noCast.ProbabilityWeight = topW;
                    noCast.HasUncertainty = true;
                    if (topForkId > 0) noCast.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, topForkId, topOrd++);
                    nextFrontier.Add(noCast);
                    acc.AnyMiss = true;
                    acc.AnyNonTeleportLeaf = true;
                    RecordStochasticWorldProb(acc, 0.0);
                }

                for (int ri = 0; ri < regimes.Length; ri++)
                {
                    int tier = regimes[ri];
                    var seedHist = h.Clone();
                    seedHist.ProbabilityWeight = topW;
                    if (topForkId > 0) seedHist.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, topForkId, topOrd++);
                    if (isUncCast || multiRegime) seedHist.HasUncertainty = true;

                    var curLeaves = new List<MultiSubstepLeaf>(4)
                    {
                        new MultiSubstepLeaf
                        {
                            Hist = seedHist,
                            MinActorDist = int.MaxValue,
                            AnyUnc = isUncCast || multiRegime
                        }
                    };

                    curLeaves = ApplyHighestHpAoeSubstep(ctx, monster, curLeaves,
                        MonsterDiceModel.TierMagicSummonAoeRadius, MonsterDiceModel.TierMagicSummonDamage, ref stepUncertain);
                    if (tier >= 2)
                    {
                        curLeaves = ApplyHighestHpAoeSubstep(ctx, monster, curLeaves,
                            MonsterDiceModel.TierMagicLightningAoeRadius, MonsterDiceModel.TierMagicLightningDamage, ref stepUncertain);
                    }
                    if (tier >= 3)
                    {
                        curLeaves = ApplyExileNearestSubstep(ctx, monster, curLeaves, ref stepUncertain);
                    }

                    for (int li = 0; li < curLeaves.Count; li++)
                    {
                        var leaf = curLeaves[li];
                        if (!leaf.ActorExiled) acc.AnyNonTeleportLeaf = true;
                        if (leaf.ActorHitMayMiss) acc.AnyMiss = true;
                        if (leaf.ActorHit)
                        {
                            leaf.Hist.ActorAnyHit = true;
                            leaf.Hist.HitByCurrentMonster = true;
                            RecordStochasticWorldProb(acc, 1.0);
                            int reportedDist = leaf.MinActorDist == int.MaxValue ? -1 : leaf.MinActorDist;
                            RecordActorHitSample(acc, reportedDist, leaf.Damage.Min, leaf.Damage.Max, leaf.Hist.ProbabilityWeight,
                                isUncertain: leaf.AnyUnc,
                                teleportsToBorn: leaf.ActorExiled,
                                appliesAttention: false,
                                isUncondGawu: false,
                                isPassThrough: false,
                                fromUncertainHistory: leaf.Hist.HasAnyUncertainty,
                                minDLong: leaf.Damage.MinLong);
                            if (string.IsNullOrEmpty(acc.ConditionNote))
                                acc.ConditionNote = GetDefaultSkillConditionNote(monster, baseUncertain: false, isUncertain: leaf.AnyUnc);
                        }
                        else
                        {
                            acc.AnyMiss = true;
                            RecordStochasticWorldProb(acc, 0.0);
                        }
                        nextFrontier.Add(leaf.Hist);
                    }
                }
            }
        }

        private static bool IsStepCountSupportedByDist(long steps, MonsterStepDistribution dist)
        {
            if (steps < 0L) return false;
            if (!dist.CanMove || dist.MaxSteps <= 0L) return steps == 0L;
            if (steps == 0L) return dist.MinSteps <= 0L;
            if (steps > dist.MaxSteps) return false;
            double pAtLeast = dist.ProbabilityAtLeast(steps);
            double pMore = steps < dist.MaxSteps ? dist.ProbabilityAtLeast(steps + 1L) : 0.0;
            return pAtLeast - pMore > 1e-12;
        }

        private static (bool CanStop, bool MustStop) ResolveMovementStop1019(TrackedPlayer pm, DirectDamagePlayerSim ps)
        {
            // Forced combat can strip stealth earlier this round, but permanent immunity survives.
            if (pm == null || !pm.IsAlive || pm.IsConfirmedAbsent || pm.IsPresenceQuarantined ||
                IsPermanentlyUnattackableInMovement(pm) || !ps.CanBeAlive || ps.MustHaveStealth)
                return (false, false);

            return (true, ps.IsGuaranteedAlive && !ps.CanHaveStealth && pm.HasCompleteBuffInventory);
        }

        private static string BuildHistoryPositionKey1019(DirectDamageSimulationContext ctx, DirectDamageHistory h)
        {
            var sb = new StringBuilder(64);
            sb.Append(h.DeanCombatLandId).Append('|');
            for (int pi = 0; pi < h.Players.Length; pi++)
            {
                var ps = h.Players[pi];
                sb.Append(pi).Append(':').Append(ps.CanBeAlive ? '1' : '0');
                if (ps.CanBeAlive)
                {
                    var stop = ResolveMovementStop1019(ctx.PlayerMeta[pi], ps);
                    sb.Append(ps.IsGuaranteedAlive ? 'A' : 'a');
                    sb.Append(stop.MustStop ? 'M' : stop.CanStop ? 'C' : '-');
                    if (!ps.HasPositionUnknown)
                    {
                        sb.Append('L').Append(ps.EffectiveLandId);
                    }
                    else
                    {
                        sb.Append('U');
                        var tiles = CollectFeasiblePlayerTiles(ctx.Board, ps, ctx.KnownBornTiles);
                        tiles.Sort();
                        for (int ti = 0; ti < tiles.Count; ti++) sb.Append(tiles[ti]).Append(',');
                    }
                }
                sb.Append(';');
            }
            return sb.ToString();
        }

        private static List<TrackedPlayer> BuildPlayersForFirstStep1019(
            DirectDamageSimulationContext ctx,
            DirectDamageHistory sampleHistory)
        {
            var list = new List<TrackedPlayer>(ctx.PlayerMeta.Length);
            for (int pi = 0; pi < ctx.PlayerMeta.Length; pi++)
            {
                var pm = ctx.PlayerMeta[pi];
                if (pm == null) continue;
                var ps = sampleHistory.Players[pi];
                var clone = pm.Clone();
                clone.IsAlive = ps.CanBeAlive;
                clone.CanBeAttacked = ResolveMovementStop1019(pm, ps).CanStop;
                clone.LandId = (!ps.HasPositionUnknown && ctx.Board != null && ctx.Board.Contains(ps.EffectiveLandId))
                    ? ps.EffectiveLandId
                    : -1;
                list.Add(clone);
            }
            return list;
        }

        private static string SerializeMoveLayer1019(HashSet<(int Tile, int Prev)> layer)
        {
            var arr = new List<(int Tile, int Prev)>(layer);
            arr.Sort((a, b) =>
            {
                int c = a.Tile.CompareTo(b.Tile);
                return c != 0 ? c : a.Prev.CompareTo(b.Prev);
            });
            var sb = new StringBuilder(arr.Count * 8);
            for (int i = 0; i < arr.Count; i++)
                sb.Append(arr[i].Tile).Append('>').Append(arr[i].Prev).Append(';');
            return sb.ToString();
        }

        private static List<int> CollectPostMoveRepresentativeTiles1019(
            DirectDamageSimulationContext ctx,
            MonsterState monster,
            IReadOnlyList<DirectDamageHistory> groupHistories,
            MonsterStepDistribution moveDist,
            MonsterStepDistribution? altMoveDist = null)
        {
            var result = new List<int>(8);
            if (ctx?.Board == null || monster == null || monster.CurrentLandId < 0 || !ctx.Board.Contains(monster.CurrentLandId) ||
                groupHistories == null || groupHistories.Count == 0)
                return result;

            int combatLand = groupHistories[0].DeanCombatLandId;
            if (combatLand >= 0)
            {
                result.Add(combatLand);
                return result;
            }

            bool hasAlt = altMoveDist.HasValue;
            bool canMoveBase = moveDist.CanMove && moveDist.MaxSteps > 0L;
            bool canMoveAlt = hasAlt && altMoveDist.Value.CanMove && altMoveDist.Value.MaxSteps > 0L;
            if (!canMoveBase && !canMoveAlt)
            {
                result.Add(monster.CurrentLandId);
                return result;
            }

            long maxStepsLong = Math.Max(canMoveBase ? moveDist.MaxSteps : 0L, canMoveAlt ? altMoveDist.Value.MaxSteps : 0L);

            var combatStopTiles = new HashSet<int>();
            var guaranteedCombatStopTiles = new HashSet<int>();
            if (monster.InitiatesMovementCombat && ctx.PlayerMeta != null)
            {
                // The group key fixes each player's feasible tiles and movement combat eligibility.
                for (int pi = 0; pi < ctx.PlayerMeta.Length; pi++)
                {
                    var ps = groupHistories[0].Players[pi];
                    var stop = ResolveMovementStop1019(ctx.PlayerMeta[pi], ps);
                    if (!stop.CanStop) continue;
                    if (ps.HasPositionUnknown)
                    {
                        combatStopTiles.UnionWith(CollectFeasiblePlayerTiles(ctx.Board, ps, ctx.KnownBornTiles));
                        continue;
                    }
                    if (!ctx.Board.Contains(ps.EffectiveLandId)) continue;
                    combatStopTiles.Add(ps.EffectiveLandId);
                    if (stop.MustStop) guaranteedCombatStopTiles.Add(ps.EffectiveLandId);
                }
            }

            int start = monster.CurrentLandId;
            var candidateOriginSet = new HashSet<int>();
            if (IsStepCountSupportedByDist(0L, moveDist) || (hasAlt && IsStepCountSupportedByDist(0L, altMoveDist.Value)))
            {
                candidateOriginSet.Add(start);
            }

            // Use MonsterPathEngine.DecideFirstStep semantics (taunt, spawn facing, fork priority, skill displacement).
            var firstStepPlayers = BuildPlayersForFirstStep1019(ctx, groupHistories[0]);
            var firstEdges = MonsterPathEngine.ResolveFirstStepNeighborsForDirectDamage(ctx.Board, monster, firstStepPlayers);
            bool knownRouting = true;
            for (int pi = 0; pi < groupHistories[0].Players.Length; pi++)
            {
                var ps = groupHistories[0].Players[pi];
                var pm = ctx.PlayerMeta[pi];
                if (!ps.CanBeAlive || !pm.IsTargetable) continue;
                if (!ps.IsGuaranteedAlive || ps.HasPositionUnknown) knownRouting = false;
                if (!ps.HasPositionUnknown || !monster.IsTaunted || monster.TauntTargetPlayerId != pm.PlayerId) continue;
                // Include the taunter's shortest-path exits, even the incoming edge.
                var domain = CollectFeasiblePlayerTiles(ctx.Board, ps, ctx.KnownBornTiles);
                var neighbors = ctx.Board.GetValidNeighbors(start);
                for (int ni = 0; ni < neighbors.Count; ni++)
                {
                    int nb = neighbors[ni];
                    if (firstEdges.Contains(nb)) continue;
                    for (int ti = 0; ti < domain.Count; ti++)
                    {
                        int d = LandingThreatSkillSimulator.DirectedDistance(ctx.Board, start, domain[ti]);
                        if (d <= 0 || d == int.MaxValue || LandingThreatSkillSimulator.DirectedDistance(ctx.Board, nb, domain[ti]) != d - 1) continue;
                        firstEdges.Add(nb);
                        break;
                    }
                }
            }
            if (firstEdges.Count == 0)
            {
                candidateOriginSet.Add(start);
            }

            var curLayer = new HashSet<(int Tile, int Prev)>();
            for (int fi = 0; fi < firstEdges.Count; fi++)
                curLayer.Add((firstEdges[fi], start));

            // Exact step-indexed traversal with dead-end termination (no artificial backtracking) and
            // layer-cycle detection so arbitrary high rolls (e.g. +32 on a 7-tile cycle) resolve exactly!
            int safetyStepLimit = Math.Max(64, ctx.Board.Count * 4);
            var seenLayers = new Dictionary<string, int>(32, StringComparer.Ordinal);
            var layerByStep = new List<HashSet<(int Tile, int Prev)>>(32);
            layerByStep.Add(null); // index 0 unused (steps start at 1)

            for (int step = 1; step <= maxStepsLong && curLayer.Count > 0; step++)
            {
                string layerSig = SerializeMoveLayer1019(curLayer);
                if (seenLayers.TryGetValue(layerSig, out int cycleStartStep))
                {
                    int period = step - cycleStartStep;
                    if (period > 0)
                    {
                        // Fast-forward every remaining supported step in [step .. maxStepsLong] modulo cycle period!
                        // At most ten supported totals per distribution, even with huge modifiers.
                        void AddCycleEndpoints(MonsterStepDistribution dist)
                        {
                            for (long roll = Math.Max((long)step, dist.MinSteps); roll <= dist.MaxSteps; roll++)
                            {
                                if (!IsStepCountSupportedByDist(roll, dist)) continue;
                                var layer = layerByStep[cycleStartStep + (int)((roll - cycleStartStep) % period)];
                                foreach (var pst in layer)
                                    if (combatLand != -2 || !guaranteedCombatStopTiles.Contains(pst.Tile)) candidateOriginSet.Add(pst.Tile);
                            }
                        }
                        AddCycleEndpoints(moveDist);
                        if (hasAlt) AddCycleEndpoints(altMoveDist.Value);
                        // Also any combat-stop or dead-end tiles inside the cycle were already added during [cycleStartStep .. step - 1].
                    }
                    break;
                }
                seenLayers[layerSig] = step;
                layerByStep.Add(curLayer);

                bool terminalStep = IsStepCountSupportedByDist(step, moveDist) ||
                                    (hasAlt && IsStepCountSupportedByDist(step, altMoveDist.Value));
                bool anySupportedAtOrAfter = terminalStep || step < maxStepsLong;
                HashSet<(int Tile, int Prev)> nextLayer = step < maxStepsLong ? new HashSet<(int Tile, int Prev)>() : null;
                foreach (var st in curLayer)
                {
                    // A no-contact roll can neither end on nor pass a guaranteed blocker.
                    bool mustStop = guaranteedCombatStopTiles.Contains(st.Tile);
                    if (combatLand == -2 && mustStop) continue;
                    if (terminalStep || (combatLand != -2 && combatStopTiles.Contains(st.Tile)))
                        candidateOriginSet.Add(st.Tile);
                    if (nextLayer == null || mustStop)
                        continue;
                    var nbs = ctx.Board.GetValidNeighbors(st.Tile);
                    bool exactFork = knownRouting && ctx.Board.GetForwardNeighbors(st.Tile, st.Prev).Count > 1;
                    if (exactFork)
                        nbs = MonsterPathEngine.ResolveFirstStepNeighborsForDirectDamage(ctx.Board, monster, firstStepPlayers, st.Tile, st.Prev);
                    bool addedForward = false;
                    if (nbs != null)
                    {
                        for (int ni = 0; ni < nbs.Count; ni++)
                        {
                            int nb = nbs[ni];
                            if (!exactFork && nb == st.Prev) continue;
                            nextLayer.Add((nb, st.Tile));
                            addedForward = true;
                        }
                    }
                    if (!addedForward && anySupportedAtOrAfter)
                    {
                        // Dead-end termination: MonsterPathEngine keeps the monster on the dead-end tile
                        // for all remaining steps instead of artificially bouncing backward!
                        candidateOriginSet.Add(st.Tile);
                    }
                }
                if (step >= safetyStepLimit && step < maxStepsLong && nextLayer != null && nextLayer.Count > 0)
                {
                    // Conservative widening if an enormous graph somehow exceeded safetyStepLimit without repeating.
                    var fwdAll = LandingThreatSkillSimulator.ComputeDirectedForwardDistances(ctx.Board, start);
                    foreach (var kv in fwdAll) candidateOriginSet.Add(kv.Key);
                    ctx.FrontierOverflowUnresolved = true;
                    break;
                }
                curLayer = nextLayer;
            }

            var candidateOrigins = new List<int>(candidateOriginSet);
            if (candidateOrigins.Count == 0)
            {
                result.Add(start);
                return result;
            }
            candidateOrigins.Sort();

            // Deduplicate post-move tiles by their exact >5-range, AoE-splash (for hidden teammates),
            // and Nancy >2 signature across ALL living skill-targetable players in this position group.
            var distinctKnownPos = new List<(int Pi, int LandId)>(8);
            var knownDedup = new HashSet<(int, int)>();
            var distinctUnknownPos = new List<(int Pi, List<int> Tiles)>(4);
            var unknownDedup = new HashSet<string>(StringComparer.Ordinal);
            var actorFeasibleTilesSet = new HashSet<int>();

            for (int hi = 0; hi < groupHistories.Count; hi++)
            {
                var fp = groupHistories[hi].Players;
                for (int pi = 0; pi < fp.Length; pi++)
                {
                    if (!fp[pi].CanBeAlive || !ctx.PlayerMeta[pi].IsSkillTargetable) continue;
                    if (!fp[pi].HasPositionUnknown)
                    {
                        int lid = fp[pi].EffectiveLandId;
                        if (ctx.Board.Contains(lid))
                        {
                            if (pi == 0) actorFeasibleTilesSet.Add(lid);
                            if (knownDedup.Add((pi, lid))) distinctKnownPos.Add((pi, lid));
                        }
                    }
                    else
                    {
                        var tiles = CollectFeasiblePlayerTiles(ctx.Board, fp[pi], ctx.KnownBornTiles);
                        tiles.Sort();
                        if (pi == 0)
                        {
                            for (int ti = 0; ti < tiles.Count; ti++) actorFeasibleTilesSet.Add(tiles[ti]);
                        }
                        var keySb = new StringBuilder(tiles.Count * 3 + 4);
                        keySb.Append(pi).Append(':');
                        for (int ti = 0; ti < tiles.Count; ti++) keySb.Append(tiles[ti]).Append(',');
                        if (unknownDedup.Add(keySb.ToString()))
                            distinctUnknownPos.Add((pi, tiles));
                    }
                }
            }

            var actorTilesList = new List<int>(actorFeasibleTilesSet);
            var seenSigs = new HashSet<string>(StringComparer.Ordinal);
            var sb = new StringBuilder(distinctKnownPos.Count * 2 + distinctUnknownPos.Count * 32 + 8);
            for (int ci = 0; ci < candidateOrigins.Count; ci++)
            {
                int origin = candidateOrigins[ci];
                sb.Clear();
                for (int dpi = 0; dpi < distinctKnownPos.Count; dpi++)
                {
                    int pi = distinctKnownPos[dpi].Pi;
                    int pLand = distinctKnownPos[dpi].LandId;
                    int d = LandingThreatSkillSimulator.DirectedDistance(ctx.Board, origin, pLand);
                    bool gt5 = d > MonsterDiceModel.CriticalCounterMinExclusiveRange && d < int.MaxValue;
                    sb.Append(gt5 ? '1' : '0');
                    bool trackNancy = pi == 0 ||
                        (ctx.PlayerMeta != null && pi < ctx.PlayerMeta.Length &&
                         (ctx.PlayerMeta[pi].HasNancyFirewallBuff || ctx.PlayerMeta[pi].HasNancyPvePassiveBuff));
                    if (trackNancy)
                    {
                        sb.Append(d > MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange && d < int.MaxValue ? 'N' : 'n');
                    }
                }
                for (int upi = 0; upi < distinctUnknownPos.Count; upi++)
                {
                    int pi = distinctUnknownPos[upi].Pi;
                    var tiles = distinctUnknownPos[upi].Tiles;
                    sb.Append('|');
                    bool anyGt5 = false, allGt5 = tiles.Count > 0;
                    bool anyNancy = false, allNancy = tiles.Count > 0;
                    bool anySplashActor = false, allSplashActor = tiles.Count > 0;
                    bool trackNancy = pi == 0 ||
                        (ctx.PlayerMeta != null && pi < ctx.PlayerMeta.Length &&
                         (ctx.PlayerMeta[pi].HasNancyFirewallBuff || ctx.PlayerMeta[pi].HasNancyPvePassiveBuff));
                    // Preserve complete per-tile >5 bit string regardless of board size (no 16-tile truncation).
                    sb.Append('M');
                    for (int ti = 0; ti < tiles.Count; ti++)
                    {
                        int t = tiles[ti];
                        int d = LandingThreatSkillSimulator.DirectedDistance(ctx.Board, origin, t);
                        bool gt5 = d > MonsterDiceModel.CriticalCounterMinExclusiveRange && d < int.MaxValue;
                        sb.Append(gt5 ? '1' : '0');
                        if (gt5) anyGt5 = true;
                        else allGt5 = false;
                        if (trackNancy)
                        {
                            bool ngt2 = d > MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange && d < int.MaxValue;
                            if (ngt2) anyNancy = true;
                            else allNancy = false;
                        }
                        if (pi != 0 && actorTilesList.Count > 0)
                        {
                            bool tileCanSplash = false;
                            if (gt5)
                            {
                                for (int ai = 0; ai < actorTilesList.Count; ai++)
                                {
                                    int ad = LandingThreatSkillSimulator.DirectedDistance(ctx.Board, t, actorTilesList[ai]);
                                    if (ad >= 0 && ad <= MonsterDiceModel.CriticalCounterAoeRadius)
                                    {
                                        tileCanSplash = true;
                                        break;
                                    }
                                }
                            }
                            if (tileCanSplash) anySplashActor = true;
                            else allSplashActor = false;
                        }
                    }
                    sb.Append(anyGt5 ? '1' : '0').Append(allGt5 ? '1' : '0');
                    if (trackNancy) sb.Append(anyNancy ? 'N' : 'n').Append(allNancy ? 'N' : 'n');
                    if (pi != 0) sb.Append(anySplashActor ? 'S' : 's').Append(allSplashActor ? 'S' : 's');
                }

                if (seenSigs.Add(sb.ToString())) result.Add(origin);
            }
            return result;
        }

        /// <summary>
        /// Simulates Extreme 代理院长 (1019) passive 「临界反击」(101912, Buff 10191201, Params=[500,5,4,-3]):
        /// at end of 1019's turn (after movement), if HP &lt; 50%, strikes the &gt;5 highest-HP player with a
        /// 4-tile AoE chain lightning dealing 3 base skill damage.
        /// </summary>
        internal static void AdvanceEndOfTurnDirectDamage101912(
            DirectDamageSimulationContext ctx,
            int monsterIdx,
            MonsterState monster,
            string displayName,
            MonsterStepDistribution moveDist,
            MonsterStepDistribution? altMoveDist = null)
        {
            if (ctx == null || monster == null || ctx.Frontier == null || ctx.Frontier.Count == 0)
                return;
            if (monster.HeroId != MonsterDiceModel.HeroIdActingDean_1019)
                return;

            var castCert = ResolveDirectDamageCastCertainty(monster, ctx.Difficulty);
            if (castCert == SkillCastCertainty.WillNotCast)
                return;

            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
                ctx.Frontier[hi].HitByCurrentMonster = false;

            var acc = GetOrCreateAccum(ctx, monsterIdx, monster, displayName);
            bool isPlaced = monster.CurrentLandId >= 0 && ctx.Board != null && ctx.Board.Contains(monster.CurrentLandId);
            List<int> unplacedRepTiles = isPlaced
                ? null
                : CollectRepresentativeUnplacedTiles(ctx, monster, out _, out _, out _);

            // Even at identical positions, a previous challenge may have broken stealth in only some histories.
            var posGroups = new Dictionary<string, List<DirectDamageHistory>>(4, StringComparer.Ordinal);
            var posGroupOrder = new List<string>(4);
            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                var h = ctx.Frontier[hi];
                string pk = isPlaced ? BuildHistoryPositionKey1019(ctx, h) : string.Empty;
                if (!posGroups.TryGetValue(pk, out var list))
                {
                    list = new List<DirectDamageHistory>(4);
                    posGroups[pk] = list;
                    posGroupOrder.Add(pk);
                }
                list.Add(h);
            }

            bool isUncCast = castCert == SkillCastCertainty.Uncertain;
            bool stepUncertain = isUncCast;
            var nextFrontier = new List<DirectDamageHistory>(ctx.Frontier.Count * 4);

            for (int gi = 0; gi < posGroupOrder.Count; gi++)
            {
                var groupHistories = posGroups[posGroupOrder[gi]];
                var repTiles = isPlaced
                    ? CollectPostMoveRepresentativeTiles1019(ctx, monster, groupHistories, moveDist, altMoveDist)
                    : unplacedRepTiles;
                if (repTiles == null || repTiles.Count == 0)
                {
                    for (int hi = 0; hi < groupHistories.Count; hi++)
                        nextFrontier.Add(groupHistories[hi]);
                    continue;
                }

                bool multiPostMove = repTiles.Count > 1;
                if (multiPostMove) stepUncertain = true;

                for (int hi = 0; hi < groupHistories.Count; hi++)
                {
                    var h = groupHistories[hi];
                    h.DeanCombatLandId = -1;
                    acc.TotalWeightMass += h.ProbabilityWeight;

                    int topChoices = repTiles.Count + (isUncCast ? 1 : 0);
                    double topW = topChoices > 0 ? (h.ProbabilityWeight / topChoices) : h.ProbabilityWeight;
                    int topForkId = topChoices > 1 ? ++ctx.NextEpistemicForkId : 0;
                    int topOrd = 0;

                    if (isUncCast)
                    {
                        var noCast = h.Clone();
                        noCast.ProbabilityWeight = topW;
                        noCast.HasUncertainty = true;
                        if (topForkId > 0) noCast.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, topForkId, topOrd++);
                        nextFrontier.Add(noCast);
                        acc.AnyMiss = true;
                        acc.AnyUncertain = true;
                        RecordStochasticWorldProb(acc, 0.0);
                    }

                    for (int ri = 0; ri < repTiles.Count; ri++)
                    {
                        var placed1019 = CloneMonsterAtTile(monster, repTiles[ri]);
                        var seedHist = h.Clone();
                        seedHist.ProbabilityWeight = topW;
                        if (topForkId > 0) seedHist.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, topForkId, topOrd++);
                        if (isUncCast || multiPostMove) seedHist.HasUncertainty = true;

                        var leaves = ApplyHighestHpAoeSubstep(
                            ctx, placed1019,
                            new List<MultiSubstepLeaf>(1)
                            {
                                new MultiSubstepLeaf
                                {
                                    Hist = seedHist,
                                    MinActorDist = int.MaxValue,
                                    AnyUnc = isUncCast || multiPostMove
                                }
                            },
                            MonsterDiceModel.CriticalCounterAoeRadius,
                            MonsterDiceModel.CriticalCounterDamage,
                            ref stepUncertain);

                        for (int li = 0; li < leaves.Count; li++)
                        {
                            var leaf = leaves[li];
                            if (leaf.ActorHitMayMiss) acc.AnyMiss = true;
                            if (leaf.ActorHit)
                            {
                                leaf.Hist.ActorAnyHit = true;
                                leaf.Hist.HitByCurrentMonster = true;
                                RecordStochasticWorldProb(acc, 1.0);
                                int reportedDist = leaf.MinActorDist == int.MaxValue ? -1 : leaf.MinActorDist;
                                RecordActorHitSample(acc, reportedDist, leaf.Damage.Min, leaf.Damage.Max, leaf.Hist.ProbabilityWeight,
                                    isUncertain: leaf.AnyUnc,
                                    teleportsToBorn: false,
                                    appliesAttention: false,
                                    isUncondGawu: false,
                                    isPassThrough: false,
                                    fromUncertainHistory: leaf.Hist.HasAnyUncertainty,
                                    minDLong: leaf.Damage.MinLong);
                                if (string.IsNullOrEmpty(acc.ConditionNote))
                                    acc.ConditionNote = GetDefaultSkillConditionNote(monster, baseUncertain: false, isUncertain: leaf.AnyUnc);
                            }
                            else
                            {
                                acc.AnyMiss = true;
                                RecordStochasticWorldProb(acc, 0.0);
                            }
                            nextFrontier.Add(leaf.Hist);
                        }
                    }
                }
            }

            if (!ctx.FrontierOverflowUnresolved)
            {
                ComputeWorldGroupedHitBounds(nextFrontier, out double wMinHit, out double wMaxHit, out bool wAllExact, out bool wHasSample);
                if (wHasSample)
                {
                    acc.HasWorldHitBounds = true;
                    acc.WorldHitProbMin = wMinHit;
                    acc.WorldHitProbMax = wMaxHit;
                    acc.WorldHitAllExact = wAllExact;
                }
            }
            CompressFrontier(ctx, nextFrontier);
        }
    }
}
