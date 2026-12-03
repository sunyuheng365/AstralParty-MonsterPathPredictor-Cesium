using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    internal static partial class LandingDirectDamageSimulator
    {
        public static SkillCastCertainty ResolveDirectDamageCastCertainty(MonsterState m, int difficulty)
        {
            if (m == null || !MonsterDiceModel.HasModeledDirectDamageAbility(m.HeroId))
                return SkillCastCertainty.WillNotCast;
            if (m.HasHp && m.Hp <= 0)
                return SkillCastCertainty.WillNotCast;

            switch (m.HeroId)
            {
                case MonsterDiceModel.HeroIdGawuKid_1071:
                case MonsterDiceModel.HeroIdPinata_1040:
                    return SkillCastCertainty.WillCast;

                case MonsterDiceModel.HeroIdCrane_1045:
                    return LandingThreatSkillSimulator.ResolveCraneCastCertainty(m, difficulty);

                case MonsterDiceModel.HeroIdPirateBoss_1004:
                    if (m.IsDormantSleeping) return SkillCastCertainty.WillNotCast;
                    if (m.ActiveSkillCooldownKnown && m.ActiveSkillCooldownRemaining > 0) return SkillCastCertainty.WillNotCast;
                    return SkillCastCertainty.WillCast;

                case MonsterDiceModel.HeroIdOmen_1038:
                    if (difficulty == 0) return SkillCastCertainty.WillNotCast;
                    if (m.ActiveSkillCooldownKnown && m.ActiveSkillCooldownRemaining > 0) return SkillCastCertainty.WillNotCast;
                    return SkillCastCertainty.WillCast;

                case MonsterDiceModel.HeroIdDreamAzusa_1026:
                    if (m.ActiveSkillDisabledThisRound) return SkillCastCertainty.WillNotCast;
                    if (m.ActiveSkillCooldownKnown && m.ActiveSkillCooldownRemaining > 0) return SkillCastCertainty.WillNotCast;
                    return SkillCastCertainty.WillCast;

                default:
                    if (m.ActiveSkillCooldownKnown && m.ActiveSkillCooldownRemaining > 0) return SkillCastCertainty.WillNotCast;
                    return SkillCastCertainty.WillCast;
            }
        }

        private static void CapturePreStepActorBounds(
            DirectDamageSimulationContext ctx,
            out int preStepMaxHp,
            out bool preStepHasHp,
            out bool preStepMayHaveShield,
            out Dictionary<int, (int MaxHp, bool MayHaveShield)> preStepBoundsByLand)
        {
            preStepMaxHp = -1;
            preStepHasHp = false;
            preStepMayHaveShield = true;
            preStepBoundsByLand = null;
            if (ctx == null || ctx.Frontier.Count == 0 || ctx.PlayerMeta == null || ctx.PlayerMeta.Length == 0)
                return;
            var meta0 = ctx.PlayerMeta[0];
            preStepHasHp = meta0.HasHp;
            bool baseUnobservedShield = !meta0.HasCompleteBuffInventory;
            bool anyShield = baseUnobservedShield;
            int maxHp = 0;
            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                var aps = ctx.Frontier[hi].Players[0];
                int hHp = aps.HasHp ? aps.MaxHp : 0;
                bool hShield = baseUnobservedShield || aps.ShieldActive || aps.ShieldPossibleUnobserved;
                if (aps.HasHp && hHp > maxHp) maxHp = hHp;
                if (hShield) anyShield = true;
                // V13-R1-H1: Also track per-actor-tile bounds so branch-conditioned skills (e.g. Crane #1 ->
                // Loudmouth on Born 17 -> Crane #2 on 17) use the exact remaining HP for histories on tile 17!
                if (preStepHasHp && !aps.HasPositionUnknown && aps.EffectiveLandId >= 0)
                {
                    if (preStepBoundsByLand == null)
                        preStepBoundsByLand = new Dictionary<int, (int MaxHp, bool MayHaveShield)>(4);
                    if (preStepBoundsByLand.TryGetValue(aps.EffectiveLandId, out var cur))
                        preStepBoundsByLand[aps.EffectiveLandId] = (Math.Max(cur.MaxHp, hHp), cur.MayHaveShield || hShield);
                    else
                        preStepBoundsByLand[aps.EffectiveLandId] = (hHp, hShield);
                }
            }
            if (preStepHasHp) preStepMaxHp = maxHp;
            preStepMayHaveShield = anyShield;
        }

        public static DirectDamageStepFeedback AdvanceOneMonster(
            DirectDamageSimulationContext ctx,
            int monsterIdx,
            MonsterState monster,
            string displayName,
            IReadOnlyList<TrackedPlayer> allHypotheticalPlayers)
        {
            if (ctx == null || monster == null || ctx.Frontier.Count == 0)
                return default;
            // R6-M1: Clear any previous monster's transient unplaced-origin bucket before advancing the next monster!
            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                ctx.Frontier[hi].LastUnplacedSkillMonsterIdx = -1;
                ctx.Frontier[hi].LastUnplacedSkillOrigins = null;
            }
            // V13-R1-H1: Capture exact cumulative pre-step actor HP & shield bounds from ctx.Frontier BEFORE
            // advancing this monster (already reflecting landing brew heal + all earlier monsters' skills!).
            CapturePreStepActorBounds(ctx, out int preMaxHp, out bool preHasHp, out bool preMayShield, out var preBoundsByLand);
            // V13-R1-H1: Even when this monster has no direct-damage skill or will not cast,
            // return live cumulative ActorGuaranteedDead / ActorPossibleDead from ctx.Frontier without
            // re-emitting movement-combat teammate KOs that Evaluation already tracks per mutually exclusive fork!
            if (!MonsterDiceModel.HasModeledDirectDamageAbility(monster.HeroId))
                return BuildStepFeedback(ctx, stepUncertain: false, includeTeammateDirectKo: false, preMaxHp, preHasHp, preMayShield, preBoundsByLand);

            var castCert = ResolveDirectDamageCastCertainty(monster, ctx.Difficulty);
            if (castCert == SkillCastCertainty.WillNotCast)
                return BuildStepFeedback(ctx, stepUncertain: false, includeTeammateDirectKo: false, preMaxHp, preHasHp, preMayShield, preBoundsByLand);

            int preTmCount = Math.Min(Math.Max(0, ctx.PlayerMeta.Length - 1), 63);
            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                ulong preDead = 0UL;
                var fpl = ctx.Frontier[hi].Players;
                for (int ti = 0; ti < preTmCount; ti++)
                {
                    if (fpl[1 + ti].IsGuaranteedDead || fpl[1 + ti].DirectDamagePossibleDead)
                        preDead |= (1UL << ti);
                }
                ctx.Frontier[hi].PreStepTmDeadMask = preDead;
            }

            bool unplaced = monster.CurrentLandId < 0 || !ctx.Board.Contains(monster.CurrentLandId);
            bool isGlobal = monster.HeroId == MonsterDiceModel.HeroIdPirateBoss_1004 ||
                            monster.HeroId == MonsterDiceModel.HeroIdOmen_1038 ||
                            monster.HeroId == MonsterDiceModel.HeroIdChaos_1039;

            var acc = GetOrCreateAccum(ctx, monsterIdx, monster, displayName);
            var nextFrontier = new List<DirectDamageHistory>(ctx.Frontier.Count * 2);
            bool stepUncertain = castCert == SkillCastCertainty.Uncertain;

            if (unplaced && !isGlobal)
            {
                // V13-R1-H3: Evaluate ordinary skill transition across representative board placements
                // covering every feasible target-subset across the FULL roster (not just actor)!
                stepUncertain = true;
                acc.AnyUncertain = true;
                acc.ConditionNote = "位置待确认";
                var repTiles = CollectRepresentativeUnplacedTiles(ctx, monster, out bool originTruncated, out HashSet<int> omittedPinataOrigins, out List<HashSet<int>> originBuckets);
                if (repTiles.Count == 0)
                {
                    for (int hi = 0; hi < ctx.Frontier.Count; hi++)
                    {
                        var stay = ctx.Frontier[hi].Clone();
                        stay.HasUncertainty = true;
                        nextFrontier.Add(stay);
                    }
                    acc.AnyMiss = true;
                    RecordStochasticWorldProb(acc, 0.0);
                    CompressFrontier(ctx, nextFrontier);
                    return BuildStepFeedback(ctx, stepUncertain, true, preMaxHp, preHasHp, preMayShield, preBoundsByLand);
                }

                double tileScale = 1.0 / repTiles.Count;
                for (int ri = 0; ri < repTiles.Count; ri++)
                {
                    var placedMonster = CloneMonsterAtTile(monster, repTiles[ri]);
                    var repOut = new List<DirectDamageHistory>(ctx.Frontier.Count * 2);
                    bool repUnc = true;
                    DispatchPlacedSkillTransition(ctx, placedMonster, castCert, acc, allHypotheticalPlayers, repOut, ref repUnc);
                    HashSet<int> bucketOrigins = (originBuckets != null && ri < originBuckets.Count) ? originBuckets[ri] : null;
                    for (int oi = 0; oi < repOut.Count; oi++)
                    {
                        repOut[oi].HasUncertainty = true;
                        repOut[oi].ProbabilityWeight *= tileScale;
                        if (bucketOrigins != null)
                        {
                            repOut[oi].LastUnplacedSkillMonsterIdx = monsterIdx;
                            repOut[oi].LastUnplacedSkillOrigins = bucketOrigins;
                        }
                        nextFrontier.Add(repOut[oi]);
                    }
                }
                if (monster.HeroId == MonsterDiceModel.HeroIdPinata_1040 && originTruncated)
                {
                    EmitConservativePinataOverflowHits(ctx, acc, nextFrontier, omittedOrigins: omittedPinataOrigins, fixedCasterLandId: -1);
                }
                acc.AnyUncertain = true;
                CompressFrontier(ctx, nextFrontier);
                return BuildStepFeedback(ctx, stepUncertain: true, true, preMaxHp, preHasHp, preMayShield, preBoundsByLand);
            }

            DispatchPlacedSkillTransition(ctx, monster, castCert, acc, allHypotheticalPlayers, nextFrontier, ref stepUncertain);
            CompressFrontier(ctx, nextFrontier);
            return BuildStepFeedback(ctx, stepUncertain, true, preMaxHp, preHasHp, preMayShield, preBoundsByLand);
        }

        private static void DispatchPlacedSkillTransition(
            DirectDamageSimulationContext ctx,
            MonsterState monster,
            SkillCastCertainty castCert,
            DirectDamagePerMonsterAccum acc,
            IReadOnlyList<TrackedPlayer> allHypotheticalPlayers,
            List<DirectDamageHistory> nextFrontier,
            ref bool stepUncertain)
        {
            if (monster.HeroId == MonsterDiceModel.HeroIdPinata_1040)
            {
                AdvancePinata1040(ctx, monster, acc, allHypotheticalPlayers, nextFrontier, ref stepUncertain);
            }
            else if (monster.HeroId == MonsterDiceModel.HeroIdGawuKid_1071)
            {
                AdvanceGawu1071(ctx, monster, acc, nextFrontier, ref stepUncertain);
            }
            else if (monster.HeroId == MonsterDiceModel.HeroIdPirateBoss_1004 ||
                     monster.HeroId == MonsterDiceModel.HeroIdHalberd_1010 ||
                     monster.HeroId == MonsterDiceModel.HeroIdFirecracker_1016 ||
                     monster.HeroId == MonsterDiceModel.HeroIdJellyMage_1022)
            {
                AdvanceHighestHpSkill(ctx, monster, castCert, acc, nextFrontier, ref stepUncertain);
            }
            else if (monster.HeroId == MonsterDiceModel.HeroIdCollectorBear_1073)
            {
                AdvanceCollectorBear1073(ctx, monster, castCert, acc, nextFrontier, ref stepUncertain);
            }
            else
            {
                AdvanceMultiTargetSkill(ctx, monster, castCert, acc, nextFrontier, ref stepUncertain);
            }
        }

        private static MonsterState CloneMonsterAtTile(MonsterState m, int landId)
        {
            return new MonsterState
            {
                MonsterId = m.MonsterId,
                Name = m.Name,
                DisplayName = m.DisplayName,
                HeroId = m.HeroId,
                Hp = m.Hp,
                MaxHp = m.MaxHp,
                HasHp = m.HasHp,
                IsNormalAggressive = m.IsNormalAggressive,
                IsThief = m.IsThief,
                ActionWeight = m.ActionWeight,
                ActionOrderRank = m.ActionOrderRank,
                CurrentLandId = landId,
                FromLandId = -1,
                FrontNodeIds = Array.Empty<int>(),
                IsTaunted = m.IsTaunted,
                TauntTargetPlayerId = m.TauntTargetPlayerId,
                RequiresCrimeTarget = m.RequiresCrimeTarget,
                ChasesProblemStudent = m.ChasesProblemStudent,
                ChasesMandarinDuckMark = m.ChasesMandarinDuckMark,
                BossTargetPlayerId = m.BossTargetPlayerId,
                BossTargetClearedThisTurn = m.BossTargetClearedThisTurn,
                ExtraAddMovePoint = m.ExtraAddMovePoint,
                ExtraMinusMovePoint = m.ExtraMinusMovePoint,
                DiceMode = m.DiceMode,
                InitiatesMovementCombat = m.InitiatesMovementCombat,
                IsDormantSleeping = m.IsDormantSleeping,
                HasUnresolvedCombatState = m.HasUnresolvedCombatState,
                HasSwallowHasteBuff = m.HasSwallowHasteBuff,
                HasLonelyHasteBuff = m.HasLonelyHasteBuff,
                HasLonelyHasteKnown = m.HasLonelyHasteKnown,
                HasCompleteBuffInventory = m.HasCompleteBuffInventory,
                ActiveSkillCooldownRemaining = m.ActiveSkillCooldownRemaining,
                ActiveSkillCooldownKnown = m.ActiveSkillCooldownKnown,
                LiveAttack = m.LiveAttack,
                HasLiveAttack = m.HasLiveAttack,
                Has1071HighDiffPassive = m.Has1071HighDiffPassive,
                ActiveSkillDisabledThisRound = m.ActiveSkillDisabledThisRound
            };
        }

        private static List<int> CollectRepresentativeUnplacedTiles(
            DirectDamageSimulationContext ctx,
            MonsterState monster,
            out bool originTruncated,
            out HashSet<int> omittedPinataOrigins,
            out List<HashSet<int>> originBuckets)
        {
            originTruncated = false;
            omittedPinataOrigins = null;
            originBuckets = null;
            var result = new List<int>(8);
            if (ctx?.Board == null)
                return result;

            int playerCount = ctx.PlayerMeta != null ? Math.Min(ctx.PlayerMeta.Length, 8) : 0;
            bool isBear = monster.HeroId == MonsterDiceModel.HeroIdCollectorBear_1073;
            bool isPinata = monster.HeroId == MonsterDiceModel.HeroIdPinata_1040;
            bool isCrane = monster.HeroId == MonsterDiceModel.HeroIdCrane_1045;
            int actorBorn = (isCrane && ctx.PlayerMeta != null && ctx.PlayerMeta.Length > 0) ? ctx.PlayerMeta[0].BornLandId : -1;

            // V13-R1-H3: Collect distinct living player positions across ALL histories in ctx.Frontier
            // (not just Frontier[0]!), and track whether ANY living player has a hidden tile!
            var distinctPos = new List<(int Pi, int LandId)>(12);
            var posDedup = new HashSet<(int, int)>();
            bool anyLivingHiddenPlayer = false;
            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                var fp = ctx.Frontier[hi].Players;
                for (int pi = 0; pi < playerCount && pi < fp.Length; pi++)
                {
                    if (!fp[pi].CanBeAlive) continue;
                    if (fp[pi].HasPositionUnknown)
                    {
                        anyLivingHiddenPlayer = true;
                        continue;
                    }
                    int pLand = fp[pi].EffectiveLandId;
                    if (pLand >= 0 && ctx.Board.Contains(pLand) && posDedup.Add((pi, pLand)))
                        distinctPos.Add((pi, pLand));
                }
            }
            if (distinctPos.Count == 0 && !anyLivingHiddenPlayer && ctx.PlayerMeta != null)
            {
                for (int pi = 0; pi < playerCount; pi++)
                {
                    int pLand = ctx.PlayerMeta[pi].LandId;
                    if (pLand >= 0 && ctx.Board.Contains(pLand) && posDedup.Add((pi, pLand)))
                        distinctPos.Add((pi, pLand));
                }
            }

            // R2-H1 + V13-R1-H3: For unplaced Piñata, ALWAYS prioritize origins within reverse-4 of the ACTOR first
            // so actor-reaching origins are never starved by filler tiles, and track every omitted origin so any
            // budget truncation emits a conservative overflow-hit branch covering feasible omitted lethal hits!
            if (isPinata)
            {
                var actorWithin4 = new HashSet<int>();
                for (int dpi = 0; dpi < distinctPos.Count; dpi++)
                {
                    if (distinctPos[dpi].Pi != 0) continue;
                    var revField = ctx.Board.ComputeShortestPathsTo(distinctPos[dpi].LandId);
                    foreach (var node in ctx.Board.ActiveNodes())
                    {
                        int d = revField.GetDistance(node.Id);
                        if (d >= 0 && d <= 4) actorWithin4.Add(node.Id);
                    }
                }
                var orderedActorWithin = new List<int>(actorWithin4);
                orderedActorWithin.Sort();

                if (anyLivingHiddenPlayer)
                {
                    var chosen = new HashSet<int>();
                    for (int ai = 0; ai < orderedActorWithin.Count; ai++)
                    {
                        int tid = orderedActorWithin[ai];
                        if (result.Count < 24)
                        {
                            result.Add(tid);
                            chosen.Add(tid);
                        }
                        else
                        {
                            originTruncated = true;
                            ctx.FrontierOverflowUnresolved = true;
                            omittedPinataOrigins ??= new HashSet<int>();
                            omittedPinataOrigins.Add(tid);
                        }
                    }
                    foreach (var node in ctx.Board.ActiveNodes())
                    {
                        if (chosen.Contains(node.Id)) continue;
                        if (result.Count < 24)
                        {
                            result.Add(node.Id);
                            chosen.Add(node.Id);
                        }
                        else
                        {
                            originTruncated = true;
                            ctx.FrontierOverflowUnresolved = true;
                            omittedPinataOrigins ??= new HashSet<int>();
                            omittedPinataOrigins.Add(node.Id);
                        }
                    }
                    return result;
                }
                var within4 = new HashSet<int>(actorWithin4);
                for (int dpi = 0; dpi < distinctPos.Count; dpi++)
                {
                    if (distinctPos[dpi].Pi == 0) continue;
                    var revField = ctx.Board.ComputeShortestPathsTo(distinctPos[dpi].LandId);
                    foreach (var node in ctx.Board.ActiveNodes())
                    {
                        int d = revField.GetDistance(node.Id);
                        if (d >= 0 && d <= 4) within4.Add(node.Id);
                    }
                }
                int outsideMissTile = -1;
                foreach (var node in ctx.Board.ActiveNodes())
                {
                    if (!within4.Contains(node.Id))
                    {
                        outsideMissTile = node.Id;
                        break;
                    }
                }
                int hitBudget = outsideMissTile >= 0 ? 23 : 24;
                var chosenKnown = new HashSet<int>();
                for (int ai = 0; ai < orderedActorWithin.Count; ai++)
                {
                    int tid = orderedActorWithin[ai];
                    if (result.Count < hitBudget)
                    {
                        result.Add(tid);
                        chosenKnown.Add(tid);
                    }
                    else
                    {
                        originTruncated = true;
                        ctx.FrontierOverflowUnresolved = true;
                        omittedPinataOrigins ??= new HashSet<int>();
                        omittedPinataOrigins.Add(tid);
                    }
                }
                var orderedOtherWithin = new List<int>();
                foreach (int tid in within4)
                {
                    if (!actorWithin4.Contains(tid)) orderedOtherWithin.Add(tid);
                }
                orderedOtherWithin.Sort();
                for (int wi = 0; wi < orderedOtherWithin.Count; wi++)
                {
                    int tid = orderedOtherWithin[wi];
                    if (result.Count < hitBudget)
                    {
                        result.Add(tid);
                        chosenKnown.Add(tid);
                    }
                    else
                    {
                        originTruncated = true;
                        ctx.FrontierOverflowUnresolved = true;
                        omittedPinataOrigins ??= new HashSet<int>();
                        omittedPinataOrigins.Add(tid);
                    }
                }
                if (outsideMissTile >= 0) result.Add(outsideMissTile);
                return result;
            }

            var bucketIdxBySig = new Dictionary<string, int>(StringComparer.Ordinal);
            var buckets = new List<HashSet<int>>(8);
            var sb = new System.Text.StringBuilder(distinctPos.Count * 3 + 16);
            var bearOrder = isBear ? new List<(int Dist, int Slot, int Dpi)>(distinctPos.Count) : null;
            bool bucketOverflow = false;
            foreach (var node in ctx.Board.ActiveNodes())
            {
                int tile = node.Id;
                sb.Length = 0;
                if (bearOrder != null) bearOrder.Clear();
                for (int dpi = 0; dpi < distinctPos.Count; dpi++)
                {
                    int pi = distinctPos[dpi].Pi;
                    int pLand = distinctPos[dpi].LandId;
                    int d = LandingThreatSkillSimulator.DirectedDistance(ctx.Board, tile, pLand);
                    bool inR = MatchesHeroRange(monster.HeroId, d);
                    sb.Append(inR ? '1' : '0');
                    if (bearOrder != null && inR)
                    {
                        int slot = ctx.PlayerMeta != null && pi < ctx.PlayerMeta.Length ? ctx.PlayerMeta[pi].Slot : pi;
                        bearOrder.Add((d, slot, dpi));
                    }
                    bool trackNancyForPi = pi == 0 ||
                        (ctx.PlayerMeta != null && pi < ctx.PlayerMeta.Length &&
                         (ctx.PlayerMeta[pi].HasNancyFirewallBuff || ctx.PlayerMeta[pi].HasNancyPvePassiveBuff));
                    if (trackNancyForPi)
                    {
                        int pBorn = (isCrane && ctx.PlayerMeta != null && pi < ctx.PlayerMeta.Length) ? ctx.PlayerMeta[pi].BornLandId : -1;
                        int nancyDist = (isCrane && pBorn >= 0 && ctx.Board.Contains(pBorn))
                            ? LandingThreatSkillSimulator.DirectedDistance(ctx.Board, tile, pBorn)
                            : d;
                        sb.Append(nancyDist > MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange && nancyDist < int.MaxValue ? 'N' : 'n');
                    }
                }
                if (bearOrder != null)
                {
                    // V13-R1-H3: Preserve full nearest-target priority order by (Distance, SeatSlot, Dpi)
                    // so distance ties with different seat slots (e.g. Actor Slot 1 at 9 vs Tm Slot 0 at 7 from tile 8 vs 9)
                    // NEVER collapse into the same equivalence bucket!
                    bearOrder.Sort((a, b) =>
                    {
                        int c = a.Dist.CompareTo(b.Dist);
                        if (c != 0) return c;
                        c = a.Slot.CompareTo(b.Slot);
                        return c != 0 ? c : a.Dpi.CompareTo(b.Dpi);
                    });
                    sb.Append(':');
                    for (int bi = 0; bi < bearOrder.Count; bi++)
                    {
                        if (bi > 0) sb.Append(',');
                        sb.Append(bearOrder[bi].Dpi);
                    }
                }

                string sig = sb.ToString();
                if (bucketIdxBySig.TryGetValue(sig, out int bIdx))
                {
                    buckets[bIdx].Add(tile);
                }
                else if (result.Count < 24)
                {
                    bucketIdxBySig[sig] = buckets.Count;
                    result.Add(tile);
                    buckets.Add(new HashSet<int> { tile });
                }
                else
                {
                    ctx.FrontierOverflowUnresolved = true;
                    bucketOverflow = true;
                    break;
                }
            }
            if (!bucketOverflow && buckets.Count == result.Count)
            {
                originBuckets = buckets;
            }
            return result;
        }

        private static void RecordStochasticWorldProb(DirectDamagePerMonsterAccum acc, double worldHitProb)
        {
            double p = worldHitProb < 0.0 ? 0.0 : (worldHitProb > 1.0 ? 1.0 : worldHitProb);
            if (!acc.HasStochasticSample)
            {
                acc.HasStochasticSample = true;
                acc.MinStochasticHitProb = p;
                acc.MaxStochasticHitProb = p;
            }
            else
            {
                if (p < acc.MinStochasticHitProb) acc.MinStochasticHitProb = p;
                if (p > acc.MaxStochasticHitProb) acc.MaxStochasticHitProb = p;
            }
        }

        private static void AdvanceHighestHpSkill(
            DirectDamageSimulationContext ctx,
            MonsterState monster,
            SkillCastCertainty castCert,
            DirectDamagePerMonsterAccum acc,
            List<DirectDamageHistory> nextFrontier,
            ref bool stepUncertain)
        {
            ResolveBaseDamageBounds(monster, out int baseMin, out int baseMax, out bool baseUncertain, out bool unboundedUpper);
            if (baseUncertain)
            {
                stepUncertain = true;
                acc.AnyUncertain = true;
            }
            bool isUncCast = castCert == SkillCastCertainty.Uncertain;
            string condNote = GetDefaultSkillConditionNote(monster, baseUncertain, isUncCast);

            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                var h = ctx.Frontier[hi];
                acc.TotalWeightMass += h.ProbabilityWeight;

                // Collect in-range eligible players for this history
                var inRange = new List<(int Idx, int Dist, bool GuaranteedInRange)>(4);
                for (int pi = 0; pi < h.Players.Length; pi++)
                {
                    if (!h.Players[pi].CanBeAlive || !ctx.PlayerMeta[pi].IsSkillTargetable) continue;
                    EvaluateSkillRangeForPlayer(ctx.Board, monster, h.Players[pi], ctx.KnownBornTiles,
                        out bool canBeInRange, out bool guaranteedInRange, out _, out _, out _, out int dist);
                    if (canBeInRange) inRange.Add((pi, dist, guaranteedInRange));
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

                // Determine single-winner highest-HP candidates (tie: ascending Seat Slot)
                var winners = new List<(int Idx, int Dist)>(4);
                int guaranteedWinner = -1;
                bool anyGuaranteedEligible = false;
                for (int a = 0; a < inRange.Count; a++)
                {
                    var pa = inRange[a];
                    var simA = h.Players[pa.Idx];
                    if (simA.IsGuaranteedAlive && pa.GuaranteedInRange) anyGuaranteedEligible = true;
                    int slotA = ctx.PlayerMeta[pa.Idx].Slot;
                    bool blockedByStronger = false;
                    bool strictlyBeatsAll = simA.IsGuaranteedAlive && pa.GuaranteedInRange;

                    for (int b = 0; b < inRange.Count; b++)
                    {
                        if (a == b) continue;
                        var pb = inRange[b];
                        var simB = h.Players[pb.Idx];
                        int slotB = ctx.PlayerMeta[pb.Idx].Slot;
                        bool bGuaranteedValid = simB.IsGuaranteedAlive && pb.GuaranteedInRange;

                        bool bStrictlyBeatsA = simB.MinHp > simA.MaxHp ||
                            (simB.MinHp == simA.MaxHp && slotB < slotA);
                        if (bGuaranteedValid && bStrictlyBeatsA)
                        {
                            blockedByStronger = true;
                            break;
                        }

                        bool aStrictlyBeatsB = simA.MinHp > simB.MaxHp ||
                            (simA.MinHp == simB.MaxHp && slotA < slotB);
                        if (!aStrictlyBeatsB) strictlyBeatsAll = false;
                    }

                    if (!blockedByStronger) winners.Add((pa.Idx, pa.Dist));
                    if (strictlyBeatsAll && !blockedByStronger) guaranteedWinner = pa.Idx;
                }

                bool canHaveNoHitBranch = isUncCast || !anyGuaranteedEligible;
                bool ambiguousWinner = guaranteedWinner < 0 || winners.Count > 1;
                if (ambiguousWinner || canHaveNoHitBranch)
                {
                    stepUncertain = true;
                    acc.AnyUncertain = true;
                }

                int totalChoices = winners.Count + (canHaveNoHitBranch ? 1 : 0);
                double branchWeight = totalChoices > 0 ? (h.ProbabilityWeight / totalChoices) : h.ProbabilityWeight;
                if (canHaveNoHitBranch)
                {
                    var noCast = h.Clone();
                    noCast.HasUncertainty = true;
                    noCast.ProbabilityWeight = branchWeight;
                    // V13-R1-M1 + M5: When the monster WILL cast (!isUncCast), a no-target branch is ONLY reachable
                    // if every guaranteed-in-range player already died to an earlier uncertain hit (e.g. Firecracker)!
                    if (!isUncCast)
                    {
                        for (int a = 0; a < inRange.Count; a++)
                        {
                            var pa = inRange[a];
                            if (pa.GuaranteedInRange && !noCast.Players[pa.Idx].IsGuaranteedAlive)
                            {
                                MarkConditionedDead(ref noCast.Players[pa.Idx], pa.Idx);
                            }
                        }
                    }
                    nextFrontier.Add(noCast);
                    acc.AnyMiss = true;
                    RecordStochasticWorldProb(acc, 0.0);
                }

                void TightenHighestHpBranchCondition(DirectDamageHistory targetH, int winnerIdx)
                {
                    // V13-R1-M1 + M5 + R3-H2 (Recheck #2): On the winner-w branch, w is alive (MinHp >= 1) AND MUST beat
                    // every guaranteed-alive, guaranteed-in-range competitor pb != w (MinHp >= rivalMinHp, or rivalMinHp + 1
                    // when slotB < slotW) — even when w and/or pb has HasHp == false! Symmetrically, whenever w has a finite
                    // MaxHp cap, every guaranteed-in-range competitor pb != w MUST have HP <= w.MaxHp (or < w.MaxHp when slotB < slotW).
                    int slotW = ctx.PlayerMeta[winnerIdx].Slot;
                    int minReqForWinner = 1;
                    for (int b = 0; b < inRange.Count; b++)
                    {
                        var pb = inRange[b];
                        if (pb.Idx == winnerIdx || !pb.GuaranteedInRange) continue;
                        var simB = targetH.Players[pb.Idx];
                        if (!simB.IsGuaranteedAlive) continue;
                        int rivalMinHp = simB.HasHp ? simB.MinHp : Math.Max(1, simB.MinHp);
                        if (rivalMinHp <= 0) continue;
                        int slotB = ctx.PlayerMeta[pb.Idx].Slot;
                        int req = slotB < slotW ? (rivalMinHp + 1) : rivalMinHp;
                        if (req > minReqForWinner) minReqForWinner = req;
                    }
                    if (targetH.Players[winnerIdx].MinHp < minReqForWinner)
                        targetH.Players[winnerIdx].MinHp = minReqForWinner;
                    if (targetH.Players[winnerIdx].HasHp && !targetH.Players[winnerIdx].IsGuaranteedAlive)
                    {
                        targetH.Players[winnerIdx].PossibleDead = false;
                    }
                    int wMaxHp = targetH.Players[winnerIdx].MaxHp;
                    if (wMaxHp >= int.MaxValue) return;
                    for (int b = 0; b < inRange.Count; b++)
                    {
                        var pb = inRange[b];
                        if (pb.Idx == winnerIdx || !pb.GuaranteedInRange) continue;
                        int slotB = ctx.PlayerMeta[pb.Idx].Slot;
                        int capB = slotB < slotW ? (wMaxHp - 1) : wMaxHp;
                        if (capB < 0) capB = 0;
                        if (targetH.Players[pb.Idx].MaxHp > capB)
                        {
                            if (capB <= 0)
                            {
                                // R6-H3: Conditioning an earlier-seat competitor down to 0 HP (so a later-seat
                                // 1-HP rival can win highest-HP targeting) MUST preserve DirectDamageGuaranteedDead
                                // when the actor's earlier death was caused by direct damage!
                                MarkConditionedDead(ref targetH.Players[pb.Idx], pb.Idx);
                            }
                            else
                            {
                                targetH.Players[pb.Idx].MaxHp = capB;
                                if (targetH.Players[pb.Idx].MinHp > capB) targetH.Players[pb.Idx].MinHp = capB;
                            }
                        }
                    }
                }

                for (int wi = 0; wi < winners.Count; wi++)
                {
                    var w = winners[wi];
                    // V13-R1-M3: When unknown ATK (baseMin == 0, baseMax > 0 / unboundedUpper) hits a victim with active
                    // shield 1071101, live ATK 0 preserves the shield for subsequent skills while ATK >= 1 consumes it!
                    if (baseMin == 0 && (baseMax > 0 || unboundedUpper) && h.Players[w.Idx].ShieldActive)
                    {
                        double halfW = branchWeight * 0.5;
                        var zeroAtk = h.Clone();
                        zeroAtk.ProbabilityWeight = halfW;
                        zeroAtk.HasUncertainty = true;
                        TightenHighestHpBranchCondition(zeroAtk, w.Idx);
                        nextFrontier.Add(zeroAtk);
                        if (w.Idx == 0)
                        {
                            RecordStochasticWorldProb(acc, 1.0);
                            RecordActorHitSample(acc, w.Dist, 0, 0, halfW,
                                isUncertain: true,
                                teleportsToBorn: false, appliesAttention: false, isUncondGawu: false, isPassThrough: false,
                                fromUncertainHistory: true);
                            if (string.IsNullOrEmpty(acc.ConditionNote)) acc.ConditionNote = condNote;
                        }
                        else
                        {
                            acc.AnyMiss = true;
                            RecordStochasticWorldProb(acc, 0.0);
                        }

                        var posAtk = h.Clone();
                        posAtk.ProbabilityWeight = halfW;
                        posAtk.HasUncertainty = true;
                        TightenHighestHpBranchCondition(posAtk, w.Idx);
                        ResolvePartner306ReduceBounds(ctx, posAtk, w.Idx, out int p306MinS, out int p306MaxS, monster);
                        ApplySingleHitToPlayerBounds(ctx.PlayerMeta[w.Idx], ref posAtk.Players[w.Idx], 1, Math.Max(1, baseMax), w.Dist, ctx.MapId, out int sMinD, out int sMaxD, p306MinS, p306MaxS, unboundedUpper);
                        if (w.Idx == 0)
                        {
                            posAtk.ActorCumMinDmg += sMinD;
                            posAtk.ActorCumMaxDmg += sMaxD;
                            posAtk.ActorAnyHit = true;
                            RecordStochasticWorldProb(acc, 1.0);
                            RecordActorHitSample(acc, w.Dist, sMinD, sMaxD, halfW,
                                isUncertain: true,
                                teleportsToBorn: false, appliesAttention: false, isUncondGawu: false, isPassThrough: false,
                                fromUncertainHistory: true);
                        }
                        else
                        {
                            acc.AnyMiss = true;
                            RecordStochasticWorldProb(acc, 0.0);
                        }
                        nextFrontier.Add(posAtk);
                        continue;
                    }

                    var branch = h.Clone();
                    branch.ProbabilityWeight = branchWeight;
                    if (isUncCast || ambiguousWinner || baseUncertain || canHaveNoHitBranch) branch.HasUncertainty = true;
                    TightenHighestHpBranchCondition(branch, w.Idx);
                    int minD = 0, maxD = 0;
                    bool hitWasUnbounded = false;
                    if (baseMax > 0 || unboundedUpper)
                    {
                        bool preShield = branch.Players[w.Idx].ShieldActive;
                        ResolvePartner306ReduceBounds(ctx, branch, w.Idx, out int p306Min, out int p306Max, monster);
                        ApplySingleHitToPlayerBounds(ctx.PlayerMeta[w.Idx], ref branch.Players[w.Idx], baseMin, baseMax, w.Dist, ctx.MapId, out minD, out maxD, p306Min, p306Max, unboundedUpper);
                        hitWasUnbounded = unboundedUpper && !preShield;
                    }
                    if (w.Idx == 0)
                    {
                        branch.ActorCumMinDmg += minD;
                        branch.ActorCumMaxDmg += maxD;
                        branch.ActorAnyHit = true;
                        if (hitWasUnbounded)
                        {
                            branch.ActorHasUnboundedDamage = true;
                            acc.HasUnresolvedUpperBound = true;
                        }
                        RecordStochasticWorldProb(acc, 1.0);
                        RecordActorHitSample(acc, w.Dist, minD, maxD, branchWeight,
                            isUncertain: isUncCast || ambiguousWinner || baseUncertain || canHaveNoHitBranch,
                            teleportsToBorn: false, appliesAttention: false, isUncondGawu: false, isPassThrough: false,
                            fromUncertainHistory: branch.HasUncertainty);
                        if (string.IsNullOrEmpty(acc.ConditionNote)) acc.ConditionNote = condNote;
                    }
                    else
                    {
                        acc.AnyMiss = true;
                        RecordStochasticWorldProb(acc, 0.0);
                    }
                    nextFrontier.Add(branch);
                }
            }
        }

        private static void AdvanceCollectorBear1073(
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

                // R2-H4: Nearest in <=5 tiles (tie: ascending Seat Slot) via exact (MinDist..MaxDist, Slot) interval
                // dominance so e.g. seat-0 actor on Bear's tile (0,0) strictly beats any hidden later seat (>=0, slot>0)!
                var winners = new List<(int Idx, int MinDist, int MaxDist, int NancyDist)>(4);
                int guaranteedWinner = -1;
                bool anyGuaranteedEligible = false;
                for (int a = 0; a < inRange.Count; a++)
                {
                    var pa = inRange[a];
                    if (h.Players[pa.Idx].IsGuaranteedAlive && pa.Guaranteed) anyGuaranteedEligible = true;
                    int slotA = ctx.PlayerMeta[pa.Idx].Slot;
                    bool blocked = false;
                    bool beatsAll = h.Players[pa.Idx].IsGuaranteedAlive && pa.Guaranteed && pa.MaxDist >= 0;
                    for (int b = 0; b < inRange.Count; b++)
                    {
                        if (a == b) continue;
                        var pb = inRange[b];
                        int slotB = ctx.PlayerMeta[pb.Idx].Slot;
                        bool bGuar = h.Players[pb.Idx].IsGuaranteedAlive && pb.Guaranteed;
                        bool bMustBeatA = pb.MaxDist >= 0 && pa.MinDist >= 0 &&
                            (pb.MaxDist < pa.MinDist || (pb.MaxDist == pa.MinDist && slotB < slotA));
                        bool bCanBeatA = (pa.MaxDist < 0 || pb.MinDist < 0) ||
                            (pb.MinDist < pa.MaxDist || (pb.MinDist == pa.MaxDist && slotB < slotA));
                        if (bGuar && bMustBeatA) { blocked = true; break; }
                        if (bCanBeatA) beatsAll = false;
                    }
                    if (!blocked) winners.Add((pa.Idx, pa.MinDist, pa.MaxDist, pa.NancyDist));
                    if (beatsAll && !blocked) guaranteedWinner = pa.Idx;
                }

                bool canHaveNoHitBranch = isUncCast || !anyGuaranteedEligible;
                bool ambig = guaranteedWinner < 0 || winners.Count > 1;
                if (ambig || canHaveNoHitBranch) { stepUncertain = true; acc.AnyUncertain = true; }

                int totalChoices = winners.Count + (canHaveNoHitBranch ? 1 : 0);
                double branchWeight = totalChoices > 0 ? (h.ProbabilityWeight / totalChoices) : h.ProbabilityWeight;
                if (canHaveNoHitBranch)
                {
                    var noCast = h.Clone();
                    noCast.HasUncertainty = true;
                    noCast.ProbabilityWeight = branchWeight;
                    // V13-R1-M1 + M5: When the monster WILL cast (!isUncCast), a no-target branch is ONLY reachable
                    // if every guaranteed-in-range player already died to an earlier uncertain hit (e.g. Firecracker)!
                    if (!isUncCast)
                    {
                        for (int a = 0; a < inRange.Count; a++)
                        {
                            var pa = inRange[a];
                            if (pa.Guaranteed && !noCast.Players[pa.Idx].IsGuaranteedAlive)
                            {
                                MarkConditionedDead(ref noCast.Players[pa.Idx], pa.Idx);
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
                    if (isUncCast || ambig || canHaveNoHitBranch) branch.HasUncertainty = true;
                    if (!branch.Players[w.Idx].IsGuaranteedAlive && branch.Players[w.Idx].HasHp)
                    {
                        branch.Players[w.Idx].MinHp = Math.Max(1, branch.Players[w.Idx].MinHp);
                        branch.Players[w.Idx].PossibleDead = false;
                    }
                    // V13-R1-M1 + M5 + R2-H4: On the w-wins branch of Collector Bear, any guaranteed-in-range competitor
                    // pb != w that MUST beat w across all feasible placements MUST ALREADY BE DEAD!
                    if (w.MinDist >= 0)
                    {
                        int slotW = ctx.PlayerMeta[w.Idx].Slot;
                        for (int b = 0; b < inRange.Count; b++)
                        {
                            var pb = inRange[b];
                            if (pb.Idx == w.Idx || !pb.Guaranteed || pb.MaxDist < 0) continue;
                            int slotB = ctx.PlayerMeta[pb.Idx].Slot;
                            if (pb.MaxDist < w.MinDist || (pb.MaxDist == w.MinDist && slotB < slotW))
                            {
                                MarkConditionedDead(ref branch.Players[pb.Idx], pb.Idx);
                            }
                        }
                    }
                    ResolvePartner306ReduceBounds(ctx, branch, w.Idx, out int p306Min, out int p306Max, monster);
                    ApplySingleHitToPlayer(ctx.PlayerMeta[w.Idx], ref branch.Players[w.Idx],
                        MonsterDiceModel.CollectorBearDamage, w.NancyDist, ctx.MapId, out int minD, out int maxD, p306Min, p306Max);
                    // Codex #4: 1073 applies 10711103 (嘎呜的关注) independent of whether 1071101 shield zeroed HP loss!
                    branch.Players[w.Idx].HasGawuAttention = true;
                    branch.Players[w.Idx].GawuAttentionUncertain = false;

                    if (w.Idx == 0)
                    {
                        branch.ActorCumMinDmg += minD;
                        branch.ActorCumMaxDmg += maxD;
                        branch.ActorAnyHit = true;
                        RecordStochasticWorldProb(acc, 1.0);
                        RecordActorHitSample(acc, w.NancyDist, minD, maxD, branchWeight,
                            isUncertain: isUncCast || ambig || canHaveNoHitBranch,
                            teleportsToBorn: false, appliesAttention: true, isUncondGawu: false, isPassThrough: false,
                            fromUncertainHistory: branch.HasUncertainty);
                        if (string.IsNullOrEmpty(acc.ConditionNote))
                            acc.ConditionNote = isUncCast ? "冷却待确认·5格内最近+关注" : "5格内最近+挂关注";
                    }
                    else
                    {
                        acc.AnyMiss = true;
                        RecordStochasticWorldProb(acc, 0.0);
                    }
                    nextFrontier.Add(branch);
                }
            }
        }

        private static void AdvanceGawu1071(
            DirectDamageSimulationContext ctx,
            MonsterState monster,
            DirectDamagePerMonsterAccum acc,
            List<DirectDamageHistory> nextFrontier,
            ref bool stepUncertain)
        {
            // Codex #4: Confirmed 10711301 presence/absence takes precedence over difficulty inference!
            bool highDiffConfirmed = monster.Has1071HighDiffPassive;
            bool lowDiffConfirmed = !highDiffConfirmed && (monster.HasCompleteBuffInventory || ctx.Difficulty == 0 || ctx.Difficulty == 1);
            bool variantUncertain = !highDiffConfirmed && !lowDiffConfirmed;

            bool hpKnown = monster.HasHp && monster.Hp > 0 && monster.MaxHp > 0;
            bool lowHp60 = hpKnown && MonsterDiceModel.IsGawuLowHpUnconditionalActive(monster.Hp, monster.MaxHp);
            bool uncondCertain = highDiffConfirmed && lowHp60;
            bool uncondPossible = uncondCertain || (highDiffConfirmed && !hpKnown) || (variantUncertain && (lowHp60 || !hpKnown));

            if (uncondPossible && !uncondCertain)
            {
                stepUncertain = true;
                acc.AnyUncertain = true;
            }

            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                var h = ctx.Frontier[hi];
                acc.TotalWeightMass += h.ProbabilityWeight;
                bool branchBothModes = uncondPossible && !uncondCertain;
                int modeCount = branchBothModes ? 2 : 1;
                double modeWeight = h.ProbabilityWeight / modeCount;

                for (int mi = 0; mi < modeCount; mi++)
                {
                    bool useUnconditional = branchBothModes ? (mi == 1) : uncondCertain;
                    // V13-R1-H4 + M5: Branch hit/miss per uncertain player so a possible hit NEVER consumes shield or HP on the miss history!
                    var subBranches = new List<(DirectDamageHistory Hist, bool ActorHit, int ActorDist, int ActorMinD, int ActorMaxD, bool ActorUnc, bool ActorUncond)>(4);
                    var seed = h.Clone();
                    seed.ProbabilityWeight = modeWeight;
                    if (branchBothModes) seed.HasUncertainty = true;
                    subBranches.Add((seed, false, -1, 0, 0, branchBothModes, false));

                    for (int pi = 0; pi < h.Players.Length; pi++)
                    {
                        var nextSubs = new List<(DirectDamageHistory Hist, bool ActorHit, int ActorDist, int ActorMinD, int ActorMaxD, bool ActorUnc, bool ActorUncond)>(subBranches.Count * 2);
                        for (int si = 0; si < subBranches.Count; si++)
                        {
                            var sb = subBranches[si];
                            var bh = sb.Hist;
                            if (!bh.Players[pi].CanBeAlive || !ctx.PlayerMeta[pi].IsSkillTargetable)
                            {
                                nextSubs.Add(sb);
                                continue;
                            }
                            EvaluateSkillRangeForPlayer(ctx.Board, monster, bh.Players[pi], ctx.KnownBornTiles,
                                out bool canBeInRange, out bool guarInRange, out _, out _, out _, out int dist);
                            if (!canBeInRange)
                            {
                                nextSubs.Add(sb);
                                continue;
                            }

                            bool hasAttn = bh.Players[pi].HasGawuAttention;
                            bool attnUnc = !hasAttn && bh.Players[pi].GawuAttentionUncertain;
                            bool playerMayAlreadyBeDead = !bh.Players[pi].IsGuaranteedAlive;
                            bool hitsCertain = !playerMayAlreadyBeDead && guarInRange && (useUnconditional || hasAttn);
                            bool hitsPossible = hitsCertain || (canBeInRange && (useUnconditional || hasAttn || attnUnc));
                            if (!hitsPossible)
                            {
                                nextSubs.Add(sb);
                                continue;
                            }

                            bool splitThisPlayer = !hitsCertain && nextSubs.Count + (subBranches.Count - si) < 16;
                            if (!hitsCertain) stepUncertain = true;

                            if (splitThisPlayer)
                            {
                                double splitW = bh.ProbabilityWeight * 0.5;
                                // V13-R1-M1 + M5: Clone hitH BEFORE mutating missH (bh alias) so zeroing missH.MaxHp
                                // NEVER corrupts hitH into a dead/0-HP branch!
                                var hitH = bh.Clone();
                                var missH = bh;
                                missH.ProbabilityWeight = splitW;
                                missH.HasUncertainty = true;
                                if (playerMayAlreadyBeDead && guarInRange && (useUnconditional || hasAttn))
                                {
                                    MarkConditionedDead(ref missH.Players[pi], pi);
                                }
                                nextSubs.Add((missH, sb.ActorHit, sb.ActorDist, sb.ActorMinD, sb.ActorMaxD, true, sb.ActorUncond));

                                hitH.ProbabilityWeight = splitW;
                                hitH.HasUncertainty = true;
                                if (playerMayAlreadyBeDead && hitH.Players[pi].HasHp)
                                {
                                    hitH.Players[pi].MinHp = Math.Max(1, hitH.Players[pi].MinHp);
                                    hitH.Players[pi].PossibleDead = false;
                                }
                                ResolvePartner306ReduceBounds(ctx, hitH, pi, out int p306Min, out int p306Max, monster);
                                ApplySingleHitToPlayer(ctx.PlayerMeta[pi], ref hitH.Players[pi],
                                    MonsterDiceModel.GawuDamage, dist, ctx.MapId, out int minD, out int maxD, p306Min, p306Max);
                                hitH.Players[pi].HasGawuAttention = false;
                                hitH.Players[pi].GawuAttentionUncertain = false;
                                if (pi == 0)
                                {
                                    hitH.ActorCumMinDmg += minD;
                                    hitH.ActorCumMaxDmg += maxD;
                                    hitH.ActorAnyHit = true;
                                    nextSubs.Add((hitH, true, dist, minD, maxD, true, useUnconditional));
                                }
                                else
                                {
                                    nextSubs.Add((hitH, sb.ActorHit, sb.ActorDist, sb.ActorMinD, sb.ActorMaxD, true, sb.ActorUncond));
                                }
                            }
                            else
                            {
                                if (!hitsCertain)
                                {
                                    bh.HasUncertainty = true;
                                    ctx.FrontierOverflowUnresolved = true;
                                }
                                int preMaxHp = bh.Players[pi].MaxHp;
                                bool preShield = bh.Players[pi].ShieldActive;
                                ResolvePartner306ReduceBounds(ctx, bh, pi, out int p306Min, out int p306Max, monster);
                                ApplySingleHitToPlayer(ctx.PlayerMeta[pi], ref bh.Players[pi],
                                    MonsterDiceModel.GawuDamage, dist, ctx.MapId, out int minD, out int maxD, p306Min, p306Max);
                                int effMinD = hitsCertain ? minD : 0;
                                if (!hitsCertain)
                                {
                                    if (bh.Players[pi].HasHp && preMaxHp > bh.Players[pi].MaxHp) bh.Players[pi].MaxHp = preMaxHp;
                                    if (preShield) bh.Players[pi].ShieldActive = true;
                                }
                                else
                                {
                                    bh.Players[pi].HasGawuAttention = false;
                                    bh.Players[pi].GawuAttentionUncertain = false;
                                }
                                if (pi == 0)
                                {
                                    bh.ActorCumMinDmg += effMinD;
                                    bh.ActorCumMaxDmg += maxD;
                                    bh.ActorAnyHit = true;
                                    nextSubs.Add((bh, true, dist, effMinD, maxD, !hitsCertain || sb.ActorUnc, useUnconditional));
                                }
                                else
                                {
                                    nextSubs.Add((bh, sb.ActorHit, sb.ActorDist, sb.ActorMinD, sb.ActorMaxD, !hitsCertain || sb.ActorUnc, sb.ActorUncond));
                                }
                            }
                        }
                        subBranches = nextSubs;
                    }

                    for (int si = 0; si < subBranches.Count; si++)
                    {
                        var sb = subBranches[si];
                        if (sb.ActorHit)
                        {
                            RecordStochasticWorldProb(acc, 1.0);
                            RecordActorHitSample(acc, sb.ActorDist, sb.ActorMinD, sb.ActorMaxD, sb.Hist.ProbabilityWeight,
                                isUncertain: sb.ActorUnc || branchBothModes, teleportsToBorn: false, appliesAttention: false,
                                isUncondGawu: sb.ActorUncond, isPassThrough: false,
                                fromUncertainHistory: sb.Hist.HasUncertainty);
                            acc.ConditionNote = sb.ActorUncond
                                ? (branchBothModes ? "高难≤60%血待确认·5格内" : "≤60%血5格内无条件")
                                : (sb.ActorUnc ? "关注标记待确认" : "5格内带关注标记");
                        }
                        else
                        {
                            acc.AnyMiss = true;
                            RecordStochasticWorldProb(acc, 0.0);
                        }
                        nextFrontier.Add(sb.Hist);
                    }
                }
            }
        }

        private static void AdvanceMultiTargetSkill(
            DirectDamageSimulationContext ctx,
            MonsterState monster,
            SkillCastCertainty castCert,
            DirectDamagePerMonsterAccum acc,
            List<DirectDamageHistory> nextFrontier,
            ref bool stepUncertain)
        {
            bool isUncCast = castCert == SkillCastCertainty.Uncertain;
            ResolveBaseDamageBounds(monster, out int baseMin, out int baseMax, out _, out _);
            bool isCrane = monster.HeroId == MonsterDiceModel.HeroIdCrane_1045;
            bool isAzusa = monster.HeroId == MonsterDiceModel.HeroIdDreamAzusa_1026;
            bool isRemold = monster.HeroId == MonsterDiceModel.HeroIdOmen_1038 || monster.HeroId == MonsterDiceModel.HeroIdChaos_1039;

            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                var h = ctx.Frontier[hi];
                acc.TotalWeightMass += h.ProbabilityWeight;

                double castWeight = isUncCast ? (h.ProbabilityWeight * 0.5) : h.ProbabilityWeight;
                if (isUncCast)
                {
                    var noCast = h.Clone();
                    noCast.HasUncertainty = true;
                    noCast.ProbabilityWeight = castWeight;
                    nextFrontier.Add(noCast);
                    acc.AnyMiss = true;
                    acc.AnyUncertain = true;
                    RecordStochasticWorldProb(acc, 0.0);
                }

                // V13-R1-H4 + M5 + M9: Preserve BOTH miss (with tightened hand bounds + discard for Azusa!) and hit states!
                var subBranches = new List<(DirectDamageHistory Hist, bool ActorHit, int ActorDist, int ActorMinD, int ActorMaxD, bool ActorUnc)>(4);
                var seed = h.Clone();
                seed.ProbabilityWeight = castWeight;
                if (isUncCast) seed.HasUncertainty = true;
                subBranches.Add((seed, false, -1, 0, 0, isUncCast));

                for (int pi = 0; pi < h.Players.Length; pi++)
                {
                    var nextSubs = new List<(DirectDamageHistory Hist, bool ActorHit, int ActorDist, int ActorMinD, int ActorMaxD, bool ActorUnc)>(subBranches.Count * 2);
                    for (int si = 0; si < subBranches.Count; si++)
                    {
                        var sb = subBranches[si];
                        var bh = sb.Hist;
                        if (!bh.Players[pi].CanBeAlive || !ctx.PlayerMeta[pi].IsSkillTargetable)
                        {
                            nextSubs.Add(sb);
                            continue;
                        }
                        EvaluateSkillRangeForPlayer(ctx.Board, monster, bh.Players[pi], ctx.KnownBornTiles,
                            out bool canBeInRange, out bool guarInRange, out _, out _, out _, out int dist);
                        if (!canBeInRange)
                        {
                            nextSubs.Add(sb);
                            continue;
                        }

                        bool condMet = true;
                        bool playerMayAlreadyBeDead = !bh.Players[pi].IsGuaranteedAlive;
                        bool condUnc = !guarInRange || playerMayAlreadyBeDead;
                        bool azusaStraddles = false;
                        int preHandMin = bh.Players[pi].HandMin;
                        int preHandMax = bh.Players[pi].HandMax;
                        if (isAzusa)
                        {
                            if (preHandMax < MonsterDiceModel.DreamDiscardCardThreshold)
                            {
                                condMet = true;
                            }
                            else if (preHandMin >= MonsterDiceModel.DreamDiscardCardThreshold)
                            {
                                condMet = false;
                            }
                            else
                            {
                                condMet = true;
                                condUnc = true;
                                azusaStraddles = true;
                            }
                        }
                        else if (isRemold)
                        {
                            // V13-R1-M9: Gate 1038/1039 Remold strictly on HasModityNum, independent of buff inventory completeness!
                            if (ctx.PlayerMeta[pi].HasRemoldMark) condMet = true;
                            else if (!ctx.PlayerMeta[pi].HasModityNum) { condMet = true; condUnc = true; }
                            else condMet = false;
                        }

                        if (!condMet)
                        {
                            // Azusa still discards 1 card when in range with >= 4 cards (and deals 0 dmg)!
                            if (isAzusa)
                            {
                                bh.Players[pi].HandMin = Math.Max(0, preHandMin - 1);
                                if (guarInRange && preHandMax != int.MaxValue)
                                    bh.Players[pi].HandMax = Math.Max(0, preHandMax - 1);
                            }
                            nextSubs.Add(sb);
                            continue;
                        }

                        bool splitThisPlayer = condUnc && nextSubs.Count + (subBranches.Count - si) < 16;
                        if (condUnc) stepUncertain = true;

                        void ApplyMultiHit(DirectDamageHistory targetHist, bool tightenAzusaHitHand, out int outMinD, out int outMaxD)
                        {
                            if (isAzusa)
                            {
                                int hitPreMax = tightenAzusaHitHand
                                    ? Math.Min(preHandMax, MonsterDiceModel.DreamDiscardCardThreshold - 1)
                                    : preHandMax;
                                targetHist.Players[pi].HandMin = Math.Max(0, preHandMin - 1);
                                targetHist.Players[pi].HandMax = hitPreMax == int.MaxValue ? int.MaxValue : Math.Max(0, hitPreMax - 1);
                            }
                            int damageDist = dist;
                            if (isCrane)
                            {
                                int born = ctx.PlayerMeta[pi].BornLandId;
                                if (born >= 0 && ctx.Board.Contains(born))
                                {
                                    targetHist.Players[pi].EffectiveLandId = born;
                                    targetHist.Players[pi].BornUnknown = false;
                                    targetHist.Players[pi].UnknownCurrentTile = false;
                                    int postDist = LandingThreatSkillSimulator.DirectedDistance(ctx.Board, monster.CurrentLandId, born);
                                    damageDist = postDist < int.MaxValue ? postDist : -1;
                                }
                                else
                                {
                                    targetHist.Players[pi].BornUnknown = true;
                                    targetHist.Players[pi].UnknownCurrentTile = false;
                                    damageDist = ResolveUniformFeasibleNancyDistance(ctx.Board, monster.CurrentLandId, ctx.KnownBornTiles, useBornSet: true);
                                }
                            }
                            ResolvePartner306ReduceBounds(ctx, targetHist, pi, out int p306Min, out int p306Max, isCrane ? null : monster);
                            ApplySingleHitToPlayerBounds(ctx.PlayerMeta[pi], ref targetHist.Players[pi], baseMin, baseMax, damageDist, ctx.MapId, out outMinD, out outMaxD, p306Min, p306Max);
                        }

                        if (splitThisPlayer)
                        {
                            double splitW = bh.ProbabilityWeight * 0.5;
                            // V13-R1-M1 + M5: Clone hitH BEFORE mutating missH (bh alias) so zeroing missH.MaxHp
                            // NEVER corrupts hitH into a dead/0-HP branch!
                            var hitH = bh.Clone();
                            var missH = bh;
                            missH.ProbabilityWeight = splitW;
                            missH.HasUncertainty = true;
                            if (playerMayAlreadyBeDead && guarInRange && !azusaStraddles && (!isRemold || ctx.PlayerMeta[pi].HasRemoldMark))
                            {
                                // V13-R1-M1 + M5 + R5-M1: Preserve the branch where this player already died to an earlier uncertain hit
                                // (e.g. Firecracker unknown live ATK or Pirate after Guard), retaining direct-damage death provenance!
                                MarkConditionedDead(ref missH.Players[pi], pi);
                            }
                            else if (isAzusa && azusaStraddles)
                            {
                                // V13-R1-H4: On the miss branch of an in-range Azusa, pre-hand was >= 4 and discards 1 -> post-hand >= 3!
                                if (guarInRange)
                                {
                                    int missPreMin = Math.Max(preHandMin, MonsterDiceModel.DreamDiscardCardThreshold);
                                    missH.Players[pi].HandMin = Math.Max(0, missPreMin - 1);
                                    missH.Players[pi].HandMax = preHandMax == int.MaxValue ? int.MaxValue : Math.Max(0, preHandMax - 1);
                                }
                                else
                                {
                                    missH.Players[pi].HandMin = Math.Max(0, preHandMin - 1);
                                }
                            }
                            nextSubs.Add((missH, sb.ActorHit, sb.ActorDist, sb.ActorMinD, sb.ActorMaxD, true));

                            hitH.ProbabilityWeight = splitW;
                            hitH.HasUncertainty = true;
                            if (playerMayAlreadyBeDead && hitH.Players[pi].HasHp)
                            {
                                hitH.Players[pi].MinHp = Math.Max(1, hitH.Players[pi].MinHp);
                                hitH.Players[pi].PossibleDead = false;
                            }
                            ApplyMultiHit(hitH, tightenAzusaHitHand: azusaStraddles, out int minD, out int maxD);
                            if (pi == 0)
                            {
                                hitH.ActorCumMinDmg += minD;
                                hitH.ActorCumMaxDmg += maxD;
                                hitH.ActorAnyHit = true;
                                if (isCrane)
                                {
                                    hitH.ActorCraneCumMinDmg += minD;
                                    hitH.ActorCraneCumMaxDmg += maxD;
                                    hitH.ActorCraneAnyHit = true;
                                    if (hitH.Players[0].MinHp <= 0 && maxD > 0) hitH.ActorCranePossibleLethal = true;
                                    if (hitH.Players[0].IsGuaranteedDead && minD > 0) hitH.ActorCraneGuaranteedLethal = true;
                                }
                                nextSubs.Add((hitH, true, dist, minD, maxD, true));
                            }
                            else
                            {
                                nextSubs.Add((hitH, sb.ActorHit, sb.ActorDist, sb.ActorMinD, sb.ActorMaxD, true));
                            }
                        }
                        else
                        {
                            if (condUnc)
                            {
                                bh.HasUncertainty = true;
                                ctx.FrontierOverflowUnresolved = true;
                            }
                            int preMaxHp = bh.Players[pi].MaxHp;
                            bool preShield = bh.Players[pi].ShieldActive;
                            ApplyMultiHit(bh, tightenAzusaHitHand: false, out int minD, out int maxD);
                            int effMinD = condUnc ? 0 : minD;
                            if (condUnc)
                            {
                                if (bh.Players[pi].HasHp && preMaxHp > bh.Players[pi].MaxHp) bh.Players[pi].MaxHp = preMaxHp;
                                if (preShield) bh.Players[pi].ShieldActive = true;
                                if (isAzusa)
                                {
                                    bh.Players[pi].HandMin = Math.Max(0, preHandMin - 1);
                                    bh.Players[pi].HandMax = preHandMax;
                                }
                            }
                            if (pi == 0)
                            {
                                bh.ActorCumMinDmg += effMinD;
                                bh.ActorCumMaxDmg += maxD;
                                bh.ActorAnyHit = true;
                                if (isCrane)
                                {
                                    bh.ActorCraneCumMinDmg += effMinD;
                                    bh.ActorCraneCumMaxDmg += maxD;
                                    bh.ActorCraneAnyHit = true;
                                    if (bh.Players[0].MinHp <= 0 && maxD > 0) bh.ActorCranePossibleLethal = true;
                                    if (!condUnc && bh.Players[0].IsGuaranteedDead && effMinD > 0) bh.ActorCraneGuaranteedLethal = true;
                                }
                                nextSubs.Add((bh, true, dist, effMinD, maxD, isUncCast || condUnc || sb.ActorUnc));
                            }
                            else
                            {
                                nextSubs.Add((bh, sb.ActorHit, sb.ActorDist, sb.ActorMinD, sb.ActorMaxD, isUncCast || condUnc || sb.ActorUnc));
                            }
                        }
                    }
                    subBranches = nextSubs;
                }

                for (int si = 0; si < subBranches.Count; si++)
                {
                    var sb = subBranches[si];
                    if (sb.ActorHit)
                    {
                        RecordStochasticWorldProb(acc, 1.0);
                        RecordActorHitSample(acc, sb.ActorDist, sb.ActorMinD, sb.ActorMaxD, sb.Hist.ProbabilityWeight,
                            isUncertain: sb.ActorUnc, teleportsToBorn: isCrane, appliesAttention: false,
                            isUncondGawu: false, isPassThrough: false,
                            fromUncertainHistory: sb.Hist.HasUncertainty);
                        if (string.IsNullOrEmpty(acc.ConditionNote))
                            acc.ConditionNote = GetDefaultSkillConditionNote(monster, baseUncertain: false, isUncertain: sb.ActorUnc);
                    }
                    else
                    {
                        acc.AnyMiss = true;
                        RecordStochasticWorldProb(acc, 0.0);
                    }
                    nextFrontier.Add(sb.Hist);
                }
            }
        }

        private static TrackedPlayer ClonePlayerForPinataTargeting(TrackedPlayer src, int effectiveLandId, bool isAlive)
        {
            return new TrackedPlayer
            {
                PlayerId = src.PlayerId,
                Slot = src.Slot,
                HeroId = src.HeroId,
                Name = src.Name,
                LandId = effectiveLandId,
                BornLandId = src.BornLandId,
                Hp = src.Hp,
                MaxHp = src.MaxHp,
                HasHp = src.HasHp,
                IsAlive = isAlive,
                IsConfirmedAbsent = src.IsConfirmedAbsent,
                IsTargetable = src.IsTargetable,
                IsSkillTargetable = src.IsSkillTargetable,
                CanBeAttacked = src.CanBeAttacked,
                Gold = src.Gold,
                CrimeNum = src.CrimeNum,
                HasProblemStudentMark = src.HasProblemStudentMark,
                HasMandarinDuckMark = src.HasMandarinDuckMark,
                IsPresenceQuarantined = src.IsPresenceQuarantined
            };
        }

        private static void AdvancePinata1040(
            DirectDamageSimulationContext ctx,
            MonsterState monster,
            DirectDamagePerMonsterAccum acc,
            IReadOnlyList<TrackedPlayer> allHypotheticalPlayers,
            List<DirectDamageHistory> nextFrontier,
            ref bool stepUncertain)
        {
            int playerCount = ctx.PlayerMeta.Length;
            int tmCount = Math.Max(0, playerCount - 1);

            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                var h = ctx.Frontier[hi];
                acc.TotalWeightMass += h.ProbabilityWeight;

                // V13-R1-H2 + H7: Build targeting roster from THIS history's effective positions and liveness!
                // Expand BOTH uncertain survival AND unknown positions (BornUnknown with OR without marked Born tiles,
                // AND UnknownCurrentTile!) so Piñata's fork selection evaluates every feasible targeting/hit arm!
                var uncAlive = new List<int>(2);
                var unkPosPlayers = new List<(int PlayerIndex, bool IsBornUnknown)>(2);
                var unkSkillOnlyTeammates = new List<(int PlayerIndex, bool IsBornUnknown)>(3);
                for (int pi = 0; pi < playerCount; pi++)
                {
                    var ps = h.Players[pi];
                    // V13-R1-H2 + H7: Separate unknown-position players into:
                    // (a) pursuit-capable (pi == 0 or IsTargetable), expanded before ComputePassThroughForLanding because
                    //     their tile can steer Piñata's forks;
                    // (b) skill-damage-only teammates (!IsTargetable && IsSkillTargetable), who CANNOT steer Piñata's
                    //     pursuit at all — evaluate their pass-through hit subsets EXACTLY on each concrete StepTiles
                    //     route after ComputePassThroughForLanding so joint placements NEVER hit the 24-variant cap!
                    if (ps.HasPositionUnknown && ps.CanBeAlive)
                    {
                        if (pi == 0 || ctx.PlayerMeta[pi].IsTargetable)
                        {
                            stepUncertain = true;
                            unkPosPlayers.Add((pi, ps.BornUnknown && !ps.UnknownCurrentTile));
                        }
                        else if (ctx.PlayerMeta[pi].IsSkillTargetable)
                        {
                            unkSkillOnlyTeammates.Add((pi, ps.BornUnknown && !ps.UnknownCurrentTile));
                        }
                    }
                    if (!ps.HasPositionUnknown && ctx.Board.Contains(ps.EffectiveLandId) && ps.CanBeAlive && !ps.IsGuaranteedAlive)
                        uncAlive.Add(pi);
                }

                var variants = new List<DirectDamageHistory>(4);
                if (uncAlive.Count == 0)
                {
                    variants.Add(h);
                }
                else if (uncAlive.Count <= 2)
                {
                    stepUncertain = true;
                    int combCount = 1 << uncAlive.Count;
                    double vw = h.ProbabilityWeight / combCount;
                    for (int mask = 0; mask < combCount; mask++)
                    {
                        var vh = h.Clone();
                        vh.ProbabilityWeight = vw;
                        vh.HasUncertainty = true;
                        for (int bit = 0; bit < uncAlive.Count; bit++)
                        {
                            int pi = uncAlive[bit];
                            if ((mask & (1 << bit)) != 0)
                            {
                                vh.Players[pi].MinHp = Math.Max(1, vh.Players[pi].MinHp);
                                vh.Players[pi].PossibleDead = false;
                            }
                            else
                            {
                                MarkConditionedDead(ref vh.Players[pi], pi);
                            }
                        }
                        variants.Add(vh);
                    }
                }
                else
                {
                    stepUncertain = true;
                    ctx.FrontierOverflowUnresolved = true;
                    double vw = h.ProbabilityWeight * 0.5;
                    var allAliveV = h.Clone();
                    allAliveV.ProbabilityWeight = vw;
                    allAliveV.HasUncertainty = true;
                    var allDeadV = h.Clone();
                    allDeadV.ProbabilityWeight = vw;
                    allDeadV.HasUncertainty = true;
                    for (int idx = 0; idx < uncAlive.Count; idx++)
                    {
                        int pi = uncAlive[idx];
                        allAliveV.Players[pi].MinHp = Math.Max(1, allAliveV.Players[pi].MinHp);
                        allAliveV.Players[pi].PossibleDead = false;
                        MarkConditionedDead(ref allDeadV.Players[pi], pi);
                    }
                    variants.Add(allAliveV);
                    variants.Add(allDeadV);
                }

                // V13-R1-H2 + H7: Expand unknown positions (BornUnknown with or without marked Born tiles, AND UnknownCurrentTile)
                // across feasible board candidate tiles so fork guidance evaluates every feasible branch!
                bool pinataExpansionTruncated = false;
                if (unkPosPlayers.Count > 0 && ctx.Board != null)
                {
                    stepUncertain = true;
                    acc.AnyUncertain = true;
                    IReadOnlyList<int> boardFallbackCands = null;
                    bool boardFallbackTruncated = false;
                    for (int ui = 0; ui < unkPosPlayers.Count; ui++)
                    {
                        int pi = unkPosPlayers[ui].PlayerIndex;
                        bool isBornUnk = unkPosPlayers[ui].IsBornUnknown;
                        IReadOnlyList<int> cands;
                        if (isBornUnk && ctx.KnownBornTiles != null && ctx.KnownBornTiles.Count > 0)
                        {
                            cands = ctx.KnownBornTiles;
                        }
                        else
                        {
                            if (boardFallbackCands == null)
                            {
                                boardFallbackCands = CollectPinataUnknownPositionCandidates(
                                    ctx.Board, monster, h.Players[0].HasPositionUnknown ? -1 : h.Players[0].EffectiveLandId,
                                    out boardFallbackTruncated);
                            }
                            if (boardFallbackTruncated)
                            {
                                ctx.FrontierOverflowUnresolved = true;
                                pinataExpansionTruncated = true;
                            }
                            cands = boardFallbackCands;
                        }
                        if (cands == null || cands.Count == 0) continue;
                        int maxB = Math.Min(cands.Count, 12);
                        if (cands.Count > maxB)
                        {
                            ctx.FrontierOverflowUnresolved = true;
                            pinataExpansionTruncated = true;
                        }
                        // Round-robin across (bi, vi) so all candidate tiles of the current player are sampled even
                        // before hitting the 24-variant cap!
                        var expanded = new List<DirectDamageHistory>(Math.Min(24, variants.Count * maxB));
                        for (int bi = 0; bi < maxB && expanded.Count < 24; bi++)
                        {
                            for (int vi = 0; vi < variants.Count; vi++)
                            {
                                var baseV = variants[vi];
                                var bv = baseV.Clone();
                                bv.ProbabilityWeight = baseV.ProbabilityWeight / maxB;
                                bv.HasUncertainty = true;
                                bv.Players[pi].EffectiveLandId = cands[bi];
                                bv.Players[pi].BornUnknown = false;
                                bv.Players[pi].UnknownCurrentTile = false;
                                expanded.Add(bv);
                                if (expanded.Count >= 24)
                                {
                                    ctx.FrontierOverflowUnresolved = true;
                                    pinataExpansionTruncated = true;
                                    break;
                                }
                            }
                        }
                        if (variants.Count * maxB > 24)
                        {
                            ctx.FrontierOverflowUnresolved = true;
                            pinataExpansionTruncated = true;
                        }
                        if (expanded.Count > 0) variants = expanded;
                    }
                }
                if (pinataExpansionTruncated)
                {
                    // V13-R1-H2 + H7 + R2-H1: When unknown-position combinations exceed the variant cap, an unexpanded
                    // legal teammate placement can divert Piñata either away from OR toward the actor; preserve BOTH
                    // a conservative miss history (min=0) AND a conservative overflow-hit history (max/lethalRisk)!
                    var truncMiss = h.Clone();
                    truncMiss.HasUncertainty = true;
                    nextFrontier.Add(truncMiss);
                    acc.AnyMiss = true;
                    RecordStochasticWorldProb(acc, 0.0);
                    EmitConservativePinataOverflowHitForHistory(ctx, h, acc, nextFrontier, omittedOrigins: null, fixedCasterLandId: monster.CurrentLandId);
                }

                for (int vi = 0; vi < variants.Count; vi++)
                {
                    var vh = variants[vi];
                    var historyPlayers = new List<TrackedPlayer>(playerCount + 2);
                    var tmList = new TrackedPlayer[tmCount];
                    var tmLands = new int[tmCount];
                    var knownIds = new HashSet<long>();
                    for (int pi = 0; pi < playerCount; pi++)
                    {
                        var meta = ctx.PlayerMeta[pi];
                        bool alive = vh.Players[pi].CanBeAlive && meta.IsAlive && !meta.IsConfirmedAbsent;
                        int effLand = vh.Players[pi].HasPositionUnknown ? -1 : vh.Players[pi].EffectiveLandId;
                        var cloned = ClonePlayerForPinataTargeting(meta, effLand, alive);
                        historyPlayers.Add(cloned);
                        knownIds.Add(meta.PlayerId);
                        if (pi > 0)
                        {
                            tmList[pi - 1] = cloned;
                            tmLands[pi - 1] = effLand;
                        }
                    }
                    if (allHypotheticalPlayers != null)
                    {
                        for (int ei = 0; ei < allHypotheticalPlayers.Count; ei++)
                        {
                            var ep = allHypotheticalPlayers[ei];
                            if (ep != null && !knownIds.Contains(ep.PlayerId)) historyPlayers.Add(ep);
                        }
                    }

                    int actorEffLand = vh.Players[0].HasPositionUnknown ? -1 : vh.Players[0].EffectiveLandId;
                    var eval = MonsterPathEngine.ComputePassThroughForLanding(
                        ctx.Board,
                        monster,
                        historyPlayers,
                        ctx.PlayerMeta[0].PlayerId,
                        actorEffLand,
                        tmList,
                        tmLands,
                        fixedSteps: 4);

                    if (eval.JointOutcomes.Count == 0)
                    {
                        nextFrontier.Add(vh);
                        acc.AnyMiss = true;
                        RecordStochasticWorldProb(acc, 0.0);
                        continue;
                    }

                    var p306MinBuf = new int[playerCount];
                    var p306MaxBuf = new int[playerCount];
                    var hitMaskBuf = new bool[playerCount];
                    var guarAliveBuf = new bool[playerCount];
                    double worldActorHitProb = 0.0;

                    for (int oi = 0; oi < eval.JointOutcomes.Count; oi++)
                    {
                        var jo = eval.JointOutcomes[oi];
                        if (jo.Probability <= 0.0) continue;
                        var branch = vh.Clone();
                        branch.ProbabilityWeight = vh.ProbabilityWeight * jo.Probability;

                        // V13-R1-M4: Walk jo.StepTiles in exact step order (1..4) so revisited tiles apply multiple
                        // hits and Partner 306 survival is evaluated at the exact step of each player's impact!
                        int actorSumMin = 0, actorSumMax = 0, actorHits = 0;
                        var stepTiles = jo.StepTiles;
                        if (stepTiles != null && stepTiles.Length > 0)
                        {
                            for (int si = 0; si < stepTiles.Length; si++)
                            {
                                int tile = stepTiles[si];
                                bool anyHitOnTile = false;
                                for (int pi = 0; pi < playerCount; pi++)
                                {
                                    bool hit = !branch.Players[pi].HasPositionUnknown &&
                                               branch.Players[pi].EffectiveLandId == tile &&
                                               branch.Players[pi].CanBeAlive &&
                                               ctx.PlayerMeta[pi].IsSkillTargetable;
                                    hitMaskBuf[pi] = hit;
                                    if (hit)
                                    {
                                        anyHitOnTile = true;
                                        guarAliveBuf[pi] = branch.Players[pi].IsGuaranteedAlive;
                                        ResolvePartner306ReduceBounds(ctx, branch, pi, out p306MinBuf[pi], out p306MaxBuf[pi]);
                                    }
                                }
                                if (!anyHitOnTile) continue;

                                for (int pi = 0; pi < playerCount; pi++)
                                {
                                    if (!hitMaskBuf[pi]) continue;
                                    ApplySingleHitToPlayer(ctx.PlayerMeta[pi], ref branch.Players[pi],
                                        MonsterDiceModel.PinataPassDamage, 0, ctx.MapId,
                                        out int dMin, out int dMax, p306MinBuf[pi], p306MaxBuf[pi]);
                                    if (pi == 0)
                                    {
                                        actorHits++;
                                        actorSumMin += guarAliveBuf[0] ? dMin : 0;
                                        actorSumMax += dMax;
                                    }
                                }
                            }
                        }

                        if (actorHits > 0)
                        {
                            worldActorHitProb += jo.Probability;
                            branch.ActorCumMinDmg += actorSumMin;
                            branch.ActorCumMaxDmg += actorSumMax;
                            branch.ActorAnyHit = true;
                            int d = (actorEffLand >= 0 && ctx.Board.Contains(actorEffLand))
                                ? LandingThreatSkillSimulator.DirectedDistance(ctx.Board, monster.CurrentLandId, actorEffLand)
                                : -1;
                            RecordActorHitSample(acc, d < int.MaxValue ? d : -1, actorSumMin, actorSumMax, branch.ProbabilityWeight,
                                isUncertain: vh.HasUncertainty, teleportsToBorn: false, appliesAttention: false,
                                isUncondGawu: false, isPassThrough: true,
                                fromUncertainHistory: vh.HasUncertainty);
                            if (string.IsNullOrEmpty(acc.ConditionNote)) acc.ConditionNote = "固定4步经过路径";
                        }
                        else
                        {
                            acc.AnyMiss = true;
                        }

                        // V13-R1-H2 + H7: Resolve unknown-position skill-damage-only teammates directly against THIS
                        // concrete jo.StepTiles route (zero board-size combinatorial explosion, exact joint KO subsets!).
                        if (unkSkillOnlyTeammates.Count > 0 && stepTiles != null && stepTiles.Length > 0)
                        {
                            var stepTileCounts = new Dictionary<int, int>(stepTiles.Length);
                            int maxTileVisits = 1;
                            for (int sti = 0; sti < stepTiles.Length; sti++)
                            {
                                int stId = stepTiles[sti];
                                int c = stepTileCounts.TryGetValue(stId, out int prevC) ? prevC + 1 : 1;
                                stepTileCounts[stId] = c;
                                if (c > maxTileVisits) maxTileVisits = c;
                            }
                            var optionalUnkHits = new List<(int Pi, int HitCount)>(unkSkillOnlyTeammates.Count);
                            for (int uki = 0; uki < unkSkillOnlyTeammates.Count; uki++)
                            {
                                int tpi = unkSkillOnlyTeammates[uki].PlayerIndex;
                                bool isBornUnk = unkSkillOnlyTeammates[uki].IsBornUnknown;
                                if (!branch.Players[tpi].CanBeAlive) continue;
                                bool canHit = false;
                                bool mustHit = false;
                                int maxHitsForTpi = maxTileVisits;
                                int minHitsForTpi = 0;
                                if (isBornUnk && ctx.KnownBornTiles != null && ctx.KnownBornTiles.Count > 0)
                                {
                                    bool allIn = true;
                                    int bestH = 0;
                                    int worstH = int.MaxValue;
                                    for (int bi = 0; bi < ctx.KnownBornTiles.Count; bi++)
                                    {
                                        int cnt = stepTileCounts.TryGetValue(ctx.KnownBornTiles[bi], out int vc) ? vc : 0;
                                        if (cnt > 0) canHit = true;
                                        else allIn = false;
                                        if (cnt > bestH) bestH = cnt;
                                        if (cnt < worstH) worstH = cnt;
                                    }
                                    mustHit = canHit && allIn;
                                    maxHitsForTpi = bestH;
                                    minHitsForTpi = worstH == int.MaxValue ? 0 : worstH;
                                }
                                else
                                {
                                    // V13-R1-H2 + H7: Check exact visit bounds across ALL active board tiles (not just
                                    // assuming a miss exists!) — on a 4-tile cycle where Piñata visits EVERY active node,
                                    // worstH >= 1 so the teammate is GUARANTEED hit with zero impossible miss branch!
                                    bool anyNode = false;
                                    int bestH = 0;
                                    int worstH = int.MaxValue;
                                    foreach (var bNode in ctx.Board.ActiveNodes())
                                    {
                                        anyNode = true;
                                        int cnt = stepTileCounts.TryGetValue(bNode.Id, out int vc) ? vc : 0;
                                        if (cnt > 0) canHit = true;
                                        if (cnt > bestH) bestH = cnt;
                                        if (cnt < worstH) worstH = cnt;
                                    }
                                    if (!anyNode)
                                    {
                                        canHit = true;
                                        mustHit = false;
                                    }
                                    else
                                    {
                                        mustHit = canHit && worstH > 0;
                                        maxHitsForTpi = bestH;
                                        minHitsForTpi = worstH == int.MaxValue ? 0 : worstH;
                                    }
                                }
                                HashSet<int> hitRouteTiles = null;
                                if ((mustHit && minHitsForTpi > 0) || (canHit && maxHitsForTpi > 0))
                                {
                                    hitRouteTiles = new HashSet<int>();
                                    foreach (var kv in stepTileCounts)
                                    {
                                        if (kv.Value > 0) hitRouteTiles.Add(kv.Key);
                                    }
                                }
                                if (mustHit && minHitsForTpi > 0)
                                {
                                    ResolvePartner306ReduceBounds(ctx, branch, tpi, out int rMin, out int rMax, hitConditionAllowedTiles: hitRouteTiles);
                                    for (int hk = 0; hk < minHitsForTpi; hk++)
                                        ApplySingleHitToPlayer(ctx.PlayerMeta[tpi], ref branch.Players[tpi], MonsterDiceModel.PinataPassDamage, 0, ctx.MapId, out _, out _, rMin, rMax);
                                    if (maxHitsForTpi > minHitsForTpi)
                                        optionalUnkHits.Add((tpi, maxHitsForTpi - minHitsForTpi));
                                }
                                else if (canHit && maxHitsForTpi > 0)
                                {
                                    optionalUnkHits.Add((tpi, maxHitsForTpi));
                                }
                            }

                            if (optionalUnkHits.Count > 0)
                            {
                                var hitRouteTilesAll = new HashSet<int>();
                                foreach (var kv in stepTileCounts)
                                {
                                    if (kv.Value > 0) hitRouteTilesAll.Add(kv.Key);
                                }
                                stepUncertain = true;
                                acc.AnyUncertain = true;
                                int optCount = optionalUnkHits.Count;
                                if (optCount <= 3)
                                {
                                    int maskTotal = 1 << optCount;
                                    double subW = branch.ProbabilityWeight / maskTotal;
                                    for (int mask = 0; mask < maskTotal; mask++)
                                    {
                                        var subB = mask == 0 ? branch : branch.Clone();
                                        subB.ProbabilityWeight = subW;
                                        subB.HasUncertainty = true;
                                        for (int bit = 0; bit < optCount; bit++)
                                        {
                                            if ((mask & (1 << bit)) == 0) continue;
                                            int tpi = optionalUnkHits[bit].Pi;
                                            int hits = optionalUnkHits[bit].HitCount;
                                            ResolvePartner306ReduceBounds(ctx, subB, tpi, out int rMin, out int rMax, hitConditionAllowedTiles: hitRouteTilesAll);
                                            for (int hk = 0; hk < hits; hk++)
                                                ApplySingleHitToPlayer(ctx.PlayerMeta[tpi], ref subB.Players[tpi], MonsterDiceModel.PinataPassDamage, 0, ctx.MapId, out _, out _, rMin, rMax);
                                        }
                                        nextFrontier.Add(subB);
                                    }
                                }
                                else
                                {
                                    double subW = branch.ProbabilityWeight * 0.5;
                                    branch.ProbabilityWeight = subW;
                                    branch.HasUncertainty = true;
                                    nextFrontier.Add(branch);
                                    var allHitB = branch.Clone();
                                    for (int bit = 0; bit < optCount; bit++)
                                    {
                                        int tpi = optionalUnkHits[bit].Pi;
                                        int hits = optionalUnkHits[bit].HitCount;
                                        ResolvePartner306ReduceBounds(ctx, allHitB, tpi, out int rMin, out int rMax, hitConditionAllowedTiles: hitRouteTilesAll);
                                        for (int hk = 0; hk < hits; hk++)
                                            ApplySingleHitToPlayer(ctx.PlayerMeta[tpi], ref allHitB.Players[tpi], MonsterDiceModel.PinataPassDamage, 0, ctx.MapId, out _, out _, rMin, rMax);
                                    }
                                    nextFrontier.Add(allHitB);
                                }
                                continue;
                            }
                        }
                        nextFrontier.Add(branch);
                    }
                    RecordStochasticWorldProb(acc, worldActorHitProb);
                }
            }
        }

        private static void EmitConservativePinataOverflowHits(
            DirectDamageSimulationContext ctx,
            DirectDamagePerMonsterAccum acc,
            List<DirectDamageHistory> nextFrontier,
            HashSet<int> omittedOrigins,
            int fixedCasterLandId)
        {
            if (ctx == null || ctx.Frontier == null) return;
            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                EmitConservativePinataOverflowHitForHistory(ctx, ctx.Frontier[hi], acc, nextFrontier, omittedOrigins, fixedCasterLandId);
            }
        }

        private static bool CanPinataOriginAvoidActor(BoardGraph board, int originLandId, int actorLandId)
        {
            if (board == null || originLandId < 0 || !board.Contains(originLandId)) return true;
            // R2-H1: Respect Piñata's no-U-turn rule (track BackTile): entering a dead-end whose only neighbor is
            // BackTile terminates the walk immediately without hitting actorLandId (e.g. 24 -> 25 on 24 <-> 25)!
            var visited = new HashSet<(int Tile, int BackTile, int Step)>();
            var queue = new Queue<(int Tile, int BackTile, int Step)>();
            visited.Add((originLandId, -1, 0));
            queue.Enqueue((originLandId, -1, 0));
            while (queue.Count > 0)
            {
                var (tile, backTile, step) = queue.Dequeue();
                if (step >= 4) return true;
                var nbs = board.GetValidNeighbors(tile);
                if (nbs == null || nbs.Count == 0) return true;
                int forwardCount = 0;
                for (int i = 0; i < nbs.Count; i++)
                {
                    int nb = nbs[i];
                    if (nb == backTile) continue;
                    forwardCount++;
                    if (nb == actorLandId) continue;
                    var next = (nb, tile, step + 1);
                    if (visited.Add(next)) queue.Enqueue(next);
                }
                if (forwardCount == 0) return true;
            }
            return false;
        }

        private static void EmitConservativePinataOverflowHitForHistory(
            DirectDamageSimulationContext ctx,
            DirectDamageHistory h,
            DirectDamagePerMonsterAccum acc,
            List<DirectDamageHistory> nextFrontier,
            HashSet<int> omittedOrigins,
            int fixedCasterLandId)
        {
            if (ctx?.Board == null || h == null || h.Players == null || h.Players.Length == 0) return;
            if (!h.Players[0].CanBeAlive || !ctx.PlayerMeta[0].IsSkillTargetable) return;

            bool canReachActor = false;
            bool canMissActor = false;
            int minDistFromSource = -1;
            int maxPassHits = 1;
            bool actorPlaced = !h.Players[0].HasPositionUnknown && h.Players[0].EffectiveLandId >= 0 && ctx.Board.Contains(h.Players[0].EffectiveLandId);
            if (!actorPlaced)
            {
                canReachActor = true;
                canMissActor = true;
                maxPassHits = 2;
            }
            else
            {
                int aLand = h.Players[0].EffectiveLandId;
                int shortestReturn = int.MaxValue;
                var nbs = ctx.Board.GetValidNeighbors(aLand);
                for (int ni = 0; ni < nbs.Count; ni++)
                {
                    int nb = nbs[ni];
                    int back = nb == aLand ? 0 : LandingThreatSkillSimulator.DirectedDistance(ctx.Board, nb, aLand);
                    if (back < int.MaxValue && 1 + back < shortestReturn) shortestReturn = 1 + back;
                }
                if (fixedCasterLandId >= 0 && ctx.Board.Contains(fixedCasterLandId))
                {
                    int d = LandingThreatSkillSimulator.DirectedDistance(ctx.Board, fixedCasterLandId, aLand);
                    if (d >= 1 && d <= 4)
                    {
                        canReachActor = true;
                        minDistFromSource = d;
                    }
                    else if (d == 0 && shortestReturn <= 4)
                    {
                        canReachActor = true;
                        minDistFromSource = shortestReturn;
                    }
                    canMissActor = CanPinataOriginAvoidActor(ctx.Board, fixedCasterLandId, aLand);
                }
                else
                {
                    var revField = ctx.Board.ComputeShortestPathsTo(aLand);
                    if (omittedOrigins != null && omittedOrigins.Count > 0)
                    {
                        foreach (int oid in omittedOrigins)
                        {
                            int d = revField.GetDistance(oid);
                            if (d >= 1 && d <= 4)
                            {
                                canReachActor = true;
                                if (minDistFromSource < 0 || d < minDistFromSource) minDistFromSource = d;
                            }
                            else if (d == 0 && shortestReturn <= 4)
                            {
                                canReachActor = true;
                                if (minDistFromSource < 0 || shortestReturn < minDistFromSource) minDistFromSource = shortestReturn;
                            }
                            if (!canMissActor && CanPinataOriginAvoidActor(ctx.Board, oid, aLand))
                                canMissActor = true;
                        }
                    }
                    else
                    {
                        canReachActor = true;
                        canMissActor = true;
                        minDistFromSource = 1;
                    }
                }
                if (canReachActor && shortestReturn < int.MaxValue && shortestReturn > 0)
                {
                    int firstStep = minDistFromSource > 0 ? minDistFromSource : 1;
                    if (firstStep <= 4)
                        maxPassHits = 1 + ((4 - firstStep) / shortestReturn);
                }
            }
            if (canMissActor)
            {
                // R2-H1: Preserve lower damage/probability bound (0 dmg, 0% hit) when any omitted origin/path can miss!
                var ovMiss = h.Clone();
                ovMiss.HasUncertainty = true;
                acc.AnyMiss = true;
                acc.AnyUncertain = true;
                RecordStochasticWorldProb(acc, 0.0);
                nextFrontier.Add(ovMiss);
            }
            if (!canReachActor) return;

            var ovHit = h.Clone();
            ovHit.HasUncertainty = true;
            ResolvePartner306ReduceBounds(ctx, ovHit, 0, out int rMin, out int rMax);
            // R2-H1: Apply single-pass lower bound for minimum damage (an omitted origin on a 3-cycle can hit only once!)
            // while accumulating up to maxPassHits for the conservative upper bound!
            int singlePassMin = 0;
            int afterSinglePassMaxHp = ovHit.Players[0].MaxHp;
            int totalMax = 0;
            for (int hk = 0; hk < maxPassHits; hk++)
            {
                ApplySingleHitToPlayer(ctx.PlayerMeta[0], ref ovHit.Players[0], MonsterDiceModel.PinataPassDamage, 0, ctx.MapId,
                    out int hMin, out int hMax, rMin, rMax);
                if (hk == 0)
                {
                    singlePassMin = hMin;
                    afterSinglePassMaxHp = ovHit.Players[0].MaxHp;
                }
                totalMax += hMax;
            }
            // Keep MaxHp at the 1-pass upper survival bound while MinHp reflects up to maxPassHits worst-case hits!
            if (afterSinglePassMaxHp > ovHit.Players[0].MaxHp)
                ovHit.Players[0].MaxHp = afterSinglePassMaxHp;
            ovHit.ActorCumMinDmg += singlePassMin;
            ovHit.ActorCumMaxDmg += totalMax;
            ovHit.ActorAnyHit = true;
            acc.HasUnresolvedUpperBound = true;
            acc.AnyUncertain = true;
            // R2-H1: Widen maximum stochastic hit probability to 100% when an omitted origin/path can hit!
            RecordStochasticWorldProb(acc, 1.0);
            RecordActorHitSample(acc, minDistFromSource, singlePassMin, totalMax, ovHit.ProbabilityWeight,
                isUncertain: true, teleportsToBorn: false, appliesAttention: false, isUncondGawu: false,
                isPassThrough: true, fromUncertainHistory: true);
            if (string.IsNullOrEmpty(acc.ConditionNote)) acc.ConditionNote = "4步路过伤害(预算保守上界)";
            nextFrontier.Add(ovHit);
        }

        private static int ResolveUniformFeasibleNancyDistanceToVictim(BoardGraph board, int victimLandId)
        {
            if (board == null || victimLandId < 0 || !board.Contains(victimLandId)) return -1;
            var revField = board.ComputeShortestPathsTo(victimLandId);
            int minD = int.MaxValue;
            int maxD = -1;
            bool anyUnreachable = false;
            foreach (var node in board.ActiveNodes())
            {
                int d = revField.GetDistance(node.Id);
                if (d == int.MaxValue) { anyUnreachable = true; break; }
                if (d < minD) minD = d;
                if (d > maxD) maxD = d;
            }
            if (anyUnreachable || maxD < 0) return -1;
            if (maxD <= MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange) return maxD;
            if (minD > MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange) return minD;
            return -1;
        }

        private static int ResolveUniformFeasibleNancyDistance(
            BoardGraph board,
            int fromLandId,
            IReadOnlyList<int> knownBornTiles,
            bool useBornSet)
        {
            if (board == null || fromLandId < 0 || !board.Contains(fromLandId)) return -1;
            int minD = int.MaxValue;
            int maxD = -1;
            bool anyUnreachable = false;
            void CheckTile(int tid)
            {
                int d = LandingThreatSkillSimulator.DirectedDistance(board, fromLandId, tid);
                if (d == int.MaxValue) { anyUnreachable = true; return; }
                if (d < minD) minD = d;
                if (d > maxD) maxD = d;
            }
            if (useBornSet && knownBornTiles != null && knownBornTiles.Count > 0)
            {
                for (int i = 0; i < knownBornTiles.Count; i++) CheckTile(knownBornTiles[i]);
            }
            else
            {
                foreach (var node in board.ActiveNodes()) CheckTile(node.Id);
            }
            if (maxD < 0) return -1;
            if (!anyUnreachable && maxD <= MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange) return maxD;
            if (!anyUnreachable && minD > MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange) return minD;
            return -1;
        }

        private static void EvaluateSkillRangeForPlayer(
            BoardGraph board,
            MonsterState monster,
            DirectDamagePlayerSim ps,
            IReadOnlyList<int> knownBornTiles,
            out bool canBeInRange,
            out bool guaranteedInRange,
            out int exactDist,
            out int minInRangeDistOut,
            out int maxInRangeDistOut,
            out int nancyDist)
        {
            int h = monster.HeroId;
            if (h == MonsterDiceModel.HeroIdPirateBoss_1004 ||
                h == MonsterDiceModel.HeroIdOmen_1038 ||
                h == MonsterDiceModel.HeroIdChaos_1039)
            {
                bool casterPlaced = board != null && monster.CurrentLandId >= 0 && board.Contains(monster.CurrentLandId);
                bool victimPlaced = board != null && !ps.HasPositionUnknown && ps.EffectiveLandId >= 0 && board.Contains(ps.EffectiveLandId);
                if (casterPlaced && victimPlaced)
                {
                    int d = LandingThreatSkillSimulator.DirectedDistance(board, monster.CurrentLandId, ps.EffectiveLandId);
                    exactDist = d < int.MaxValue ? d : -1;
                    minInRangeDistOut = exactDist;
                    maxInRangeDistOut = exactDist;
                    nancyDist = exactDist;
                }
                else if (!casterPlaced && victimPlaced)
                {
                    // V13-R1-H7: Unplaced global caster (e.g. unplaced Pirate on line 0..2 with actor at 1)
                    // checks all feasible caster origins via reverse-BFS so uniform <=2 / >2 Nancy distance stays exact!
                    exactDist = -1;
                    minInRangeDistOut = -1;
                    maxInRangeDistOut = -1;
                    nancyDist = ResolveUniformFeasibleNancyDistanceToVictim(board, ps.EffectiveLandId);
                }
                else
                {
                    exactDist = -1;
                    minInRangeDistOut = -1;
                    maxInRangeDistOut = -1;
                    nancyDist = ResolveUniformFeasibleNancyDistance(
                        board, monster.CurrentLandId, knownBornTiles,
                        useBornSet: ps.BornUnknown && !ps.UnknownCurrentTile);
                }
                canBeInRange = true;
                guaranteedInRange = true;
                return;
            }

            // V13-R1-H7 + R2-H4: Output exactDist (unique distance only), exact [minInRangeDistOut..maxInRangeDistOut]
            // bounds for Bear (distance, seat) dominance comparison, AND uniform nancyDist strictly for Nancy >2 reduction!
            if (ps.UnknownCurrentTile || ps.BornUnknown)
            {
                exactDist = -1;
                minInRangeDistOut = -1;
                maxInRangeDistOut = -1;
                nancyDist = -1;
                bool useBornSet = ps.BornUnknown && !ps.UnknownCurrentTile && knownBornTiles != null && knownBornTiles.Count > 0;
                bool anyIn = false, allIn = true, anyTile = false;
                int minInRangeDist = int.MaxValue;
                int maxInRangeDist = -1;
                void ObserveTile(int tid)
                {
                    anyTile = true;
                    int d = LandingThreatSkillSimulator.DirectedDistance(board, monster.CurrentLandId, tid);
                    bool inR = MatchesHeroRange(h, d);
                    if (inR)
                    {
                        anyIn = true;
                        if (d < int.MaxValue)
                        {
                            if (d < minInRangeDist) minInRangeDist = d;
                            if (d > maxInRangeDist) maxInRangeDist = d;
                        }
                    }
                    else
                    {
                        allIn = false;
                    }
                }
                if (useBornSet)
                {
                    for (int i = 0; i < knownBornTiles.Count; i++) ObserveTile(knownBornTiles[i]);
                }
                else if (board != null)
                {
                    foreach (var node in board.ActiveNodes()) ObserveTile(node.Id);
                }
                if (!anyTile)
                {
                    anyIn = true;
                    allIn = false;
                }
                else if (anyIn && maxInRangeDist >= 0)
                {
                    minInRangeDistOut = minInRangeDist;
                    maxInRangeDistOut = maxInRangeDist;
                    if (minInRangeDist == maxInRangeDist) exactDist = minInRangeDist;
                    if (maxInRangeDist <= MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange)
                        nancyDist = maxInRangeDist;
                    else if (minInRangeDist > MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange)
                        nancyDist = minInRangeDist;
                }
                canBeInRange = anyIn;
                guaranteedInRange = anyIn && allIn;
                return;
            }

            int exact = LandingThreatSkillSimulator.DirectedDistance(board, monster.CurrentLandId, ps.EffectiveLandId);
            exactDist = exact < int.MaxValue ? exact : -1;
            minInRangeDistOut = exactDist;
            maxInRangeDistOut = exactDist;
            nancyDist = exactDist;
            bool ok = MatchesHeroRange(h, exact);
            canBeInRange = ok;
            guaranteedInRange = ok;
        }

        private static bool MatchesHeroRange(int heroId, int dist)
        {
            if (dist < 0 || dist == int.MaxValue) return false;
            switch (heroId)
            {
                case MonsterDiceModel.HeroIdHalberd_1010: return dist <= MonsterDiceModel.HalberdRange;
                case MonsterDiceModel.HeroIdFirecracker_1016: return dist <= MonsterDiceModel.FirecrackerRange;
                case MonsterDiceModel.HeroIdJellyMage_1022: return dist > MonsterDiceModel.JellyMissileMinExclusiveRange;
                case MonsterDiceModel.HeroIdDreamAzusa_1026: return dist <= MonsterDiceModel.DreamDiscardRange;
                case MonsterDiceModel.HeroIdLoudmouth_1031: return dist <= MonsterDiceModel.LoudmouthRange;
                case MonsterDiceModel.HeroIdCrane_1045: return dist <= MonsterDiceModel.CraneTeleportRange;
                case MonsterDiceModel.HeroIdGawuKid_1071: return dist <= MonsterDiceModel.GawuRange;
                case MonsterDiceModel.HeroIdToyDino_1072: return dist <= MonsterDiceModel.ToyDinoRange;
                case MonsterDiceModel.HeroIdCollectorBear_1073: return dist <= MonsterDiceModel.CollectorBearRange;
                default: return true;
            }
        }

        private static void ResolveBaseDamageBounds(MonsterState m, out int baseMin, out int baseMax, out bool isUncertain, out bool unboundedUpper)
        {
            isUncertain = false;
            unboundedUpper = false;
            switch (m.HeroId)
            {
                case MonsterDiceModel.HeroIdPirateBoss_1004: baseMin = baseMax = MonsterDiceModel.PirateShotDamage; return;
                case MonsterDiceModel.HeroIdHalberd_1010: baseMin = baseMax = MonsterDiceModel.HalberdDamage; return;
                case MonsterDiceModel.HeroIdFirecracker_1016:
                    if (m.HasLiveAttack && m.LiveAttack >= 0)
                    {
                        baseMin = baseMax = m.LiveAttack;
                        return;
                    }
                    // V13-R1-M3: Without live ATK, legal live ATK can be 0 (debuffed) or unboundedly high:
                    // baseMin MUST be 0 (never certain KO on 1-HP actor!), and unboundedUpper preserves lethal risk!
                    isUncertain = true;
                    unboundedUpper = true;
                    int hint = m.LiveAttack > 0 ? m.LiveAttack : 3;
                    baseMin = 0;
                    baseMax = Math.Max(hint, 1);
                    return;
                case MonsterDiceModel.HeroIdJellyMage_1022: baseMin = baseMax = MonsterDiceModel.JellyMissileDamage; return;
                case MonsterDiceModel.HeroIdDreamAzusa_1026: baseMin = baseMax = MonsterDiceModel.DreamDiscardDamage; return;
                case MonsterDiceModel.HeroIdLoudmouth_1031: baseMin = baseMax = MonsterDiceModel.LoudmouthDamage; return;
                case MonsterDiceModel.HeroIdOmen_1038:
                case MonsterDiceModel.HeroIdChaos_1039: baseMin = baseMax = MonsterDiceModel.HomunculusDrainDamage; return;
                case MonsterDiceModel.HeroIdPinata_1040: baseMin = baseMax = MonsterDiceModel.PinataPassDamage; return;
                case MonsterDiceModel.HeroIdCrane_1045: baseMin = baseMax = MonsterDiceModel.CraneTeleportDamage; return;
                case MonsterDiceModel.HeroIdGawuKid_1071: baseMin = baseMax = MonsterDiceModel.GawuDamage; return;
                case MonsterDiceModel.HeroIdToyDino_1072: baseMin = baseMax = MonsterDiceModel.ToyDinoDamage; return;
                case MonsterDiceModel.HeroIdCollectorBear_1073: baseMin = baseMax = MonsterDiceModel.CollectorBearDamage; return;
                default: baseMin = baseMax = 0; return;
            }
        }

        private static string GetDefaultSkillConditionNote(MonsterState m, bool baseUncertain, bool isUncertain)
        {
            switch (m.HeroId)
            {
                case MonsterDiceModel.HeroIdPirateBoss_1004: return isUncertain ? "苏醒/冷却待确认·全局最高血" : "全局最高血";
                case MonsterDiceModel.HeroIdHalberd_1010: return "7格内最高血+中毒";
                case MonsterDiceModel.HeroIdFirecracker_1016: return baseUncertain ? "攻击力待确认·4格内最高血" : "4格内最高血(实时攻击力)";
                case MonsterDiceModel.HeroIdJellyMage_1022: return "5格外最高血";
                case MonsterDiceModel.HeroIdDreamAzusa_1026: return isUncertain ? "5格内手牌数待确认(<4伤)" : "5格内手牌<4";
                case MonsterDiceModel.HeroIdLoudmouth_1031: return "4格内全体";
                case MonsterDiceModel.HeroIdOmen_1038: return isUncertain ? "难度/冷却/改造待确认" : "全局改造目标";
                case MonsterDiceModel.HeroIdChaos_1039: return isUncertain ? "冷却/改造待确认" : "全局改造目标";
                case MonsterDiceModel.HeroIdCrane_1045: return isUncertain ? "难度/冷却待确认·3格内传送" : "3格内传送至出生点";
                case MonsterDiceModel.HeroIdToyDino_1072: return "2格内全体";
                default: return string.Empty;
            }
        }

        private static DirectDamagePerMonsterAccum GetOrCreateAccum(
            DirectDamageSimulationContext ctx,
            int monsterIdx,
            MonsterState m,
            string displayName)
        {
            if (!ctx.ByMonsterIdx.TryGetValue(monsterIdx, out var acc))
            {
                int skillId;
                if (m.HeroId == MonsterDiceModel.HeroIdGawuKid_1071)
                {
                    // R3 carry-over #3: Share the exact 3-way variant resolution with AdvanceGawu1071 so unresolved
                    // difficulty-2 incomplete-inventory Gawu preserves unknown SkillId (0) rather than labeling 107113!
                    bool gawuHighConfirmed = m.Has1071HighDiffPassive;
                    bool gawuLowConfirmed = !gawuHighConfirmed && (m.HasCompleteBuffInventory || ctx.Difficulty == 0 || ctx.Difficulty == 1);
                    skillId = gawuHighConfirmed
                        ? MonsterDiceModel.SkillIdGawuHighDiff_107113
                        : (gawuLowConfirmed ? MonsterDiceModel.SkillIdGawuLowDiff_107111 : 0);
                }
                else
                {
                    skillId = m.HeroId == MonsterDiceModel.HeroIdPinata_1040
                        ? MonsterDiceModel.SkillIdPinataPass_104011
                        : MonsterDiceModel.GetModeledActiveSkillId(m.HeroId);
                }
                acc = new DirectDamagePerMonsterAccum
                {
                    Monster = m,
                    DisplayName = displayName,
                    SkillId = skillId
                };
                ctx.ByMonsterIdx[monsterIdx] = acc;
            }
            return acc;
        }

        private static List<int> CollectPinataUnknownPositionCandidates(BoardGraph board, MonsterState pinata, int actorLandId, out bool truncated)
        {
            truncated = false;
            var result = new List<int>(16);
            if (board == null) return result;
            var allNodes = new List<int>(32);
            foreach (var n in board.ActiveNodes()) allNodes.Add(n.Id);
            if (allNodes.Count <= 12)
            {
                return allNodes;
            }
            var seen = new HashSet<int>();
            void Add(int tid)
            {
                if (tid >= 0 && board.Contains(tid) && seen.Add(tid)) result.Add(tid);
            }
            // BFS up to 5 steps from Piñata prioritizing fork-exit arms so every distinct targeting arm is covered!
            if (pinata != null && board.Contains(pinata.CurrentLandId))
            {
                var q = new Queue<(int Tile, int Dist)>();
                var vis = new HashSet<int> { pinata.CurrentLandId };
                q.Enqueue((pinata.CurrentLandId, 0));
                while (q.Count > 0 && result.Count < 10)
                {
                    var (cur, d) = q.Dequeue();
                    if (d > 0) Add(cur);
                    if (d >= 5) continue;
                    var neighbors = board.GetValidNeighbors(cur);
                    for (int i = 0; i < neighbors.Count; i++)
                    {
                        int nb = neighbors[i];
                        if (vis.Add(nb)) q.Enqueue((nb, d + 1));
                    }
                }
            }
            if (actorLandId >= 0) Add(actorLandId);
            // Include at least one distant tile outside Piñata's immediate 4-step reach.
            int farthestTile = -1, farthestDist = -1;
            if (pinata != null && board.Contains(pinata.CurrentLandId))
            {
                for (int i = 0; i < allNodes.Count; i++)
                {
                    int d = LandingThreatSkillSimulator.DirectedDistance(board, pinata.CurrentLandId, allNodes[i]);
                    int effD = d == int.MaxValue ? 999999 : d;
                    if (effD > farthestDist && !seen.Contains(allNodes[i]))
                    {
                        farthestDist = effD;
                        farthestTile = allNodes[i];
                    }
                }
            }
            if (farthestTile >= 0) Add(farthestTile);
            for (int i = 0; i < allNodes.Count && result.Count < 12; i++) Add(allNodes[i]);
            truncated = result.Count < allNodes.Count;
            return result;
        }

        private static void RecordActorHitSample(
            DirectDamagePerMonsterAccum acc,
            int dist,
            int minD,
            int maxD,
            double probWeight,
            bool isUncertain,
            bool teleportsToBorn,
            bool appliesAttention,
            bool isUncondGawu,
            bool isPassThrough,
            bool fromUncertainHistory = false)
        {
            acc.AnyHit = true;
            if (isUncertain) acc.AnyUncertain = true;
            if (fromUncertainHistory) acc.AnyHitFromUncertainHistory = true;
            if (teleportsToBorn) acc.TeleportsToBorn = true;
            if (appliesAttention) acc.AppliesAttentionMark = true;
            if (isUncondGawu) acc.IsUnconditionalLowHpGawu = true;
            if (isPassThrough) acc.IsPassThrough = true;
            if (dist >= 0 && dist < acc.MinDist) acc.MinDist = dist;
            if (minD < acc.MinDmgWhenHit) acc.MinDmgWhenHit = minD;
            if (maxD > acc.MaxDmgWhenHit) acc.MaxDmgWhenHit = maxD;
            acc.HitProbMass += probWeight;
        }

        private static DirectDamageStepFeedback BuildStepFeedback(
            DirectDamageSimulationContext ctx,
            bool stepUncertain,
            bool includeTeammateDirectKo = true,
            int preStepActorMaxHp = -1,
            bool preStepActorHasHp = false,
            bool preStepActorMayHaveShield = true,
            IReadOnlyDictionary<int, (int MaxHp, bool MayHaveShield)> preStepActorBoundsByLand = null)
        {
            ulong guaranteedKo = 0UL;
            ulong possibleKo = 0UL;
            List<ulong> feasibleDirectKoMasks = null;
            // R4-M4: Derive actorAllDead from IsGuaranteedDead (which covers BOTH known HP AND finite MaxHp caps!)
            // so a finite-cap actor proven dead (e.g. MaxHp=3 taking 4-dmg Pirate) suppresses subsequent movement combat!
            bool actorAllDead = ctx.Frontier.Count > 0 && ctx.PlayerMeta.Length > 0 && !ctx.FrontierOverflowUnresolved;
            bool actorAnyDead = false;

            if (ctx.Frontier.Count > 0 && ctx.PlayerMeta.Length > 0)
            {
                for (int hi = 0; hi < ctx.Frontier.Count; hi++)
                {
                    var aps = ctx.Frontier[hi].Players[0];
                    if (!aps.IsGuaranteedDead) actorAllDead = false;
                    if (aps.PossibleDead || aps.MinHp <= 0) actorAnyDead = true;
                }
            }

            if (includeTeammateDirectKo && ctx.Frontier.Count > 0 && ctx.PlayerMeta.Length > 1)
            {
                int tmCount = Math.Min(ctx.PlayerMeta.Length - 1, 63);
                for (int ti = 0; ti < tmCount; ti++)
                {
                    bool allDead = true;
                    bool anyDirectDead = false;
                    for (int hi = 0; hi < ctx.Frontier.Count; hi++)
                    {
                        var ps = ctx.Frontier[hi].Players[1 + ti];
                        if (!ps.IsGuaranteedDead) allDead = false;
                        // Only feed direct-damage-caused possible KOs back into Evaluation's subset generator;
                        // movement-combat KOs (ApplyExternalCombatUncertainty) are already tracked per fork branch!
                        if (ps.DirectDamagePossibleDead) anyDirectDead = true;
                    }
                    if (allDead) guaranteedKo |= (1UL << ti);
                    if (anyDirectDead) possibleKo |= (1UL << ti);
                }

                // V13-R1-H1: Collect ONLY joint teammate KO subsets actually realized within a SINGLE surviving history
                // (never taking a Cartesian product across mutually exclusive single-target placements like unplaced Bear!).
                ulong possExtra = possibleKo & ~guaranteedKo;
                if (possExtra != 0UL)
                {
                    var maskSet = new HashSet<ulong>();
                    for (int hi = 0; hi < ctx.Frontier.Count && maskSet.Count < 16; hi++)
                    {
                        var h = ctx.Frontier[hi];
                        // V13-R1-H1: A history where the actor is ALREADY guaranteed dead cannot produce a subsequent
                        // movement attack against the living actor — never detach its blocker KO from actor death!
                        if (h.Players.Length > 0 && h.Players[0].IsGuaranteedDead) continue;
                        ulong hGuar = 0UL;
                        var hPossBits = new List<int>(4);
                        for (int ti = 0; ti < tmCount && ti < 10; ti++)
                        {
                            var ps = h.Players[1 + ti];
                            if (ps.IsGuaranteedDead) hGuar |= (1UL << ti);
                            else if (ps.DirectDamagePossibleDead) hPossBits.Add(ti);
                        }
                        int maxBits = Math.Min(hPossBits.Count, 4);
                        int subCount = 1 << maxBits;
                        for (int sub = 0; sub < subCount && maskSet.Count < 16; sub++)
                        {
                            ulong drop = hGuar;
                            for (int bi = 0; bi < maxBits; bi++)
                            {
                                if ((sub & (1 << bi)) != 0) drop |= (1UL << hPossBits[bi]);
                            }
                            ulong extraDrop = drop & ~h.PreStepTmDeadMask & ~guaranteedKo;
                            if (extraDrop != 0UL) maskSet.Add(extraDrop);
                        }
                    }
                    if (maskSet.Count > 0)
                    {
                        feasibleDirectKoMasks = new List<ulong>(maskSet);
                        feasibleDirectKoMasks.Sort();
                    }
                }
            }
            return new DirectDamageStepFeedback(
                guaranteedKo,
                possibleKo,
                stepUncertain || ctx.FrontierOverflowUnresolved,
                actorAllDead,
                actorAnyDead,
                feasibleDirectKoMasks,
                preStepActorMaxHp,
                preStepActorHasHp,
                preStepActorMayHaveShield,
                preStepActorBoundsByLand);
        }

        public static DirectDamageSimulationResult FinalizeResult(DirectDamageSimulationContext ctx)
        {
            var res = new DirectDamageSimulationResult
            {
                ActorBrewHealApplied = ctx != null ? ctx.ActorBrewHealApplied : 0,
                HasUnresolved = ctx != null && ctx.FrontierOverflowUnresolved
            };
            if (ctx == null || ctx.Frontier.Count == 0) return res;

            if (ctx.HasBloodLossLanding)
            {
                int blDmg = LandingEvaluationContext.BloodLossTileDamageAmount;
                res.Entries.Add(new LandingDirectDamageEntry(
                    monsterId: -17L,
                    monsterName: "天降横祸",
                    heroId: LandingEvaluationContext.HeroIdBloodLossTile,
                    skillId: LandingEvaluationContext.SkillIdBloodLossTile,
                    actionOrderRank: 0,
                    distanceSteps: 0,
                    minDamage: blDmg,
                    maxDamage: blDmg,
                    hitProbability: 1.0,
                    hitProbabilityMin: 1.0,
                    hitProbabilityMax: 1.0,
                    hasExactHitProbability: true,
                    hasUnresolvedUpperBound: false,
                    isCertain: true,
                    isUncertain: false));
                res.HasAnyDirectDamage = true;
                res.HasCertainDirectDamage = true;
            }

            var orderedKeys = new List<int>(ctx.ByMonsterIdx.Keys);
            orderedKeys.Sort();
            for (int ki = 0; ki < orderedKeys.Count; ki++)
            {
                var acc = ctx.ByMonsterIdx[orderedKeys[ki]];
                if (!acc.AnyHit) continue;
                int minD = acc.MinDmgWhenHit == int.MaxValue ? 0 : acc.MinDmgWhenHit;
                int maxD = acc.MaxDmgWhenHit;
                // V13-R1-M5: If an earlier epistemic branch (e.g. unknown cooldown) caused this monster to hit on
                // some histories and miss on others, report probability bounds [min, max] — NEVER an invented 0.5!
                bool epistemicSplit = acc.AnyHitFromUncertainHistory &&
                    (acc.AnyMiss || (acc.HasStochasticSample && acc.MaxStochasticHitProb - acc.MinStochasticHitProb > 1e-12));
                bool uncertain = acc.AnyUncertain || epistemicSplit || ctx.FrontierOverflowUnresolved;
                double hitProb;
                double hitProbMin;
                double hitProbMax;
                bool hasExactProb;
                if (!uncertain)
                {
                    // Purely modeled stochastic (e.g. Piñata 50/50 fork) or deterministic hit: exact point probability!
                    hitProb = acc.TotalWeightMass > 0.0
                        ? Math.Min(1.0, acc.HitProbMass / acc.TotalWeightMass)
                        : (acc.AnyHit ? 1.0 : 0.0);
                    hitProbMin = hitProb;
                    hitProbMax = hitProb;
                    hasExactProb = true;
                }
                else
                {
                    // V13-R1-M5: Epistemic uncertainty reports probability bounds [min, max] — NEVER an invented 0.5!
                    hitProbMin = acc.HasStochasticSample ? acc.MinStochasticHitProb : (acc.AnyMiss ? 0.0 : 1.0);
                    if (acc.AnyMiss) hitProbMin = 0.0;
                    hitProbMax = acc.HasStochasticSample ? acc.MaxStochasticHitProb : (acc.AnyHit ? 1.0 : 0.0);
                    if (hitProbMax < hitProbMin) hitProbMax = hitProbMin;
                    hitProb = hitProbMax;
                    hasExactProb = false;
                }
                bool certain = !uncertain && !acc.AnyMiss && hitProb >= 1.0 - 1e-12;
                int dist = acc.MinDist == int.MaxValue ? -1 : acc.MinDist;

                res.Entries.Add(new LandingDirectDamageEntry(
                    acc.Monster.MonsterId,
                    acc.DisplayName,
                    acc.Monster.HeroId,
                    acc.SkillId,
                    acc.Monster.ActionOrderRank,
                    dist,
                    minD,
                    maxD,
                    hitProb,
                    hitProbMin,
                    hitProbMax,
                    hasExactProb,
                    acc.HasUnresolvedUpperBound,
                    isCertain: certain,
                    isUncertain: uncertain,
                    isPassThrough: acc.IsPassThrough,
                    appliesAttentionMark: acc.AppliesAttentionMark,
                    isUnconditionalLowHpGawu: acc.IsUnconditionalLowHpGawu,
                    teleportsToBorn: acc.TeleportsToBorn,
                    conditionNote: acc.ConditionNote)
                {
                    SourceMonsterIndex = orderedKeys[ki]
                });

                // V13-R1-L1: Guaranteed 0-damage strikes with no teleport/attention stay informational and do not raise threat!
                bool isImpactful = maxD > 0 || acc.HasUnresolvedUpperBound || acc.AppliesAttentionMark || acc.TeleportsToBorn;
                if (isImpactful)
                {
                    res.HasAnyDirectDamage = true;
                    if (certain) res.HasCertainDirectDamage = true;
                    if (uncertain) res.HasUncertainDirectDamage = true;
                }
            }

            int totalMin = int.MaxValue;
            int totalMax = 0;
            bool anyCraneHit = false;
            bool allHistoriesCraneHit = ctx.Frontier.Count > 0;
            int craneHitMin = int.MaxValue;
            int craneHitMax = 0;
            bool anyCraneLethalRisk = false;
            bool actorHasHp = ctx.PlayerMeta.Length > 0 && ctx.PlayerMeta[0].HasHp;
            bool allHistoriesLethal = ctx.Frontier.Count > 0 && !ctx.FrontierOverflowUnresolved;
            bool allCraneLethalCertain = ctx.Frontier.Count > 0 && !ctx.FrontierOverflowUnresolved;
            bool anyHistoryLethal = false;
            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                var h = ctx.Frontier[hi];
                // V13-R1-M1 + M5 + R3-H1: By HP conservation, when NO earlier movement combat injured the actor,
                // any history whose actor MaxHp was conditioned down (e.g. actor had to already be dead for a
                // subsequent Bear/Pirate to target a teammate) MUST have absorbed >= (InitialActorMinHp - MaxHp) direct dmg.
                // Guard on !h.ActorCombatPossible so combat HP loss is NEVER reclassified as skill direct damage!
                int hpLossFloor = (actorHasHp && !h.ActorCombatPossible && ctx.InitialActorMinHp > 0 && h.Players.Length > 0 && h.Players[0].HasHp)
                    ? Math.Max(0, ctx.InitialActorMinHp - h.Players[0].MaxHp)
                    : 0;
                int effMinDmg = Math.Max(h.ActorCumMinDmg, hpLossFloor);
                if (effMinDmg < totalMin) totalMin = effMinDmg;
                if (h.ActorCumMaxDmg > totalMax) totalMax = h.ActorCumMaxDmg;
                if (h.ActorCraneAnyHit)
                {
                    anyCraneHit = true;
                    if (h.ActorCraneCumMinDmg < craneHitMin) craneHitMin = h.ActorCraneCumMinDmg;
                    if (h.ActorCraneCumMaxDmg > craneHitMax) craneHitMax = h.ActorCraneCumMaxDmg;
                }
                else
                {
                    allHistoriesCraneHit = false;
                }
                if (h.ActorCranePossibleLethal) anyCraneLethalRisk = true;
                if (!h.ActorCraneGuaranteedLethal) allCraneLethalCertain = false;
                // V13-R1-M5 + M3 + R3-H1 + R3-H2 + R4-M4: Derive LethalCertain strictly from direct-damage actor death
                // across all surviving histories (including unknown-HP actors whose finite MaxHp cap reaches 0)!
                bool deadByDirect = h.Players.Length > 0 && h.Players[0].IsGuaranteedDead &&
                                    (!h.ActorCombatPossible || h.Players[0].DirectDamageGuaranteedDead);
                if (!deadByDirect) allHistoriesLethal = false;
                if (h.Players.Length > 0 && h.Players[0].DirectDamagePossibleDead && (h.ActorCumMaxDmg > 0 || h.ActorHasUnboundedDamage))
                {
                    anyHistoryLethal = true;
                }
                if (h.ActorHasUnboundedDamage) res.HasUnresolved = true;
            }
            res.TotalMinDamage = totalMin == int.MaxValue ? 0 : totalMin;
            res.TotalMaxDamage = totalMax;
            res.LethalCertain = allHistoriesLethal && res.TotalMinDamage > 0;
            res.LethalRisk = anyHistoryLethal;
            res.HasCraneHit = anyCraneHit;
            res.CranePossibleTeleport = anyCraneHit;
            res.CraneWillTeleport = anyCraneHit && allHistoriesCraneHit && !ctx.FrontierOverflowUnresolved;
            res.CraneHitMinDamage = anyCraneHit && craneHitMin != int.MaxValue ? craneHitMin : 0;
            res.CraneHitMaxDamage = anyCraneHit ? craneHitMax : 0;
            res.CraneLethalRisk = anyCraneHit && craneHitMax > 0 && anyCraneLethalRisk;
            res.CraneLethalCertain = anyCraneHit && allCraneLethalCertain;
            if (res.HasUncertainDirectDamage) res.HasUnresolved = true;
            return res;
        }

        /// <summary>
        /// R5-M1: Condition a not-guaranteed-alive player to already-dead on a no-target/competitor-dead branch.
        /// For the evaluated actor (<c>playerIdx == 0</c>), movement combat never sets <c>PossibleDead</c> (only lowers
        /// surviving <c>MinHp</c> to 1), so if <c>DirectDamagePossibleDead</c> is set then the conditioned death was
        /// strictly caused by an earlier direct-damage skill and retains <c>DirectDamageGuaranteedDead = true</c>.
        /// </summary>
        private static void MarkConditionedDead(ref DirectDamagePlayerSim player, int playerIdx)
        {
            player.MinHp = 0;
            player.MaxHp = 0;
            player.HasHp = true;
            player.PossibleDead = true;
            if (playerIdx == 0 && player.DirectDamagePossibleDead)
                player.DirectDamageGuaranteedDead = true;
        }
    }
}
