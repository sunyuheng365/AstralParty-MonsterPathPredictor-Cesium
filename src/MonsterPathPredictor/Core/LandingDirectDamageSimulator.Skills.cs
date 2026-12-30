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

                case MonsterDiceModel.HeroIdActingDean_1019:
                {
                    bool extremeConfirmed = m.Has1019ExtremeCounterPassive || difficulty >= MonsterDiceModel.MagicAcademyExtremeDifficulty;
                    bool extremeInactive = !extremeConfirmed &&
                        ((difficulty >= 0 && difficulty < MonsterDiceModel.MagicAcademyExtremeDifficulty) || m.HasCompleteBuffInventory);
                    if (extremeInactive) return SkillCastCertainty.WillNotCast;
                    if (m.HasHp && m.MaxHp > 0)
                    {
                        // >=60% HP cannot cross strictly <50% even after 101911 (-10% MaxHp sugar loss).
                        if ((long)m.Hp * 10L >= (long)m.MaxHp * 6L) return SkillCastCertainty.WillNotCast;
                        // <45% HP stays <50% even after 101902 self-summon+absorb (+5% MaxHp).
                        if ((long)m.Hp * 100L < (long)m.MaxHp * 45L)
                            return extremeConfirmed ? SkillCastCertainty.WillCast : SkillCastCertainty.Uncertain;
                        return SkillCastCertainty.Uncertain;
                    }
                    return SkillCastCertainty.Uncertain;
                }

                case MonsterDiceModel.HeroIdJellyDuelist_1077:
                case MonsterDiceModel.HeroIdJellyArchmage_1078:
                    // Even a non-displacing cast can change the next highest-HP target.
                    if (!m.ActiveSkillCooldownKnown) return SkillCastCertainty.Uncertain;
                    return m.ActiveSkillCooldownRemaining > 0 ? SkillCastCertainty.WillNotCast : SkillCastCertainty.WillCast;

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
            // R6-M1: Clear any previous monster's transient unplaced-origin bucket and per-monster hit flag!
            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                var fh = ctx.Frontier[hi];
                fh.DeanCombatLandId = -1;
                fh.LastUnplacedSkillMonsterIdx = -1;
                fh.LastUnplacedSkillOrigins = null;
                fh.HitByCurrentMonster = false;
                fh.LastStepRangedCombatLo = 0.0;
                fh.LastStepRangedCombatHi = 0.0;
                fh.LastStepRangedCombatLoPos = false;
                fh.LastStepRangedCombatHiPos = false;
                fh.LastStepRangedCombatLoExact = false;
                fh.LastStepRangedCombatHiExact = false;
            }
            // V13-R1-H1: Capture exact cumulative pre-step actor HP & shield bounds from ctx.Frontier BEFORE
            // advancing this monster (already reflecting landing brew heal + all earlier monsters' skills!).
            CapturePreStepActorBounds(ctx, out int preMaxHp, out bool preHasHp, out bool preMayShield, out var preBoundsByLand);
            // V13-R1-H1: Even when this monster has no direct-damage skill or will not cast,
            // return live cumulative ActorGuaranteedDead / ActorPossibleDead from ctx.Frontier without
            // re-emitting movement-combat teammate KOs that Evaluation already tracks per mutually exclusive fork!
            if (!MonsterDiceModel.HasModeledDirectDamageAbility(monster.HeroId))
            {
                // 82016 revealed (or incomplete-buff possibly-revealed) Warden (1067) may cast 106702 「全员有罪」
                // (+1 【罪证】 to all living players, CD=3), which can lower a downstream Trendy Mage (1076) strike by 1
                // or enable downstream restricted 1068/1067 routing. Model cast vs no-cast as an all-or-nothing
                // epistemic fork so correlated players gain +1 crime together rather than independently.
                if (monster.HeroId == MonsterDiceModel.HeroIdLibraryWarden_1067 &&
                    (!monster.RequiresCrimeTarget || !monster.HasCompleteBuffInventory) &&
                    !(monster.HasHp && monster.Hp <= 0))
                {
                    int crimeForkId = ++ctx.NextEpistemicForkId;
                    var forked = new List<DirectDamageHistory>(ctx.Frontier.Count * 2);
                    for (int hi = 0; hi < ctx.Frontier.Count; hi++)
                    {
                        var hBase = ctx.Frontier[hi];
                        var hNoCast = hBase.Clone();
                        hNoCast.ProbabilityWeight = hBase.ProbabilityWeight * 0.5;
                        hNoCast.StochasticProb = hBase.StochasticProb;
                        hNoCast.EpistemicPath = AppendEpistemicStep(hBase.EpistemicPath, crimeForkId, 0);
                        hNoCast.HasWorldUncertainty = true;
                        for (int pi = 0; pi < hNoCast.Players.Length; pi++)
                        {
                            if (hNoCast.Players[pi].CanBeAlive) hNoCast.Players[pi].CrimeMutated = true;
                        }
                        forked.Add(hNoCast);

                        var hCast = hBase.Clone();
                        hCast.ProbabilityWeight = hBase.ProbabilityWeight * 0.5;
                        hCast.StochasticProb = hBase.StochasticProb;
                        hCast.EpistemicPath = AppendEpistemicStep(hBase.EpistemicPath, crimeForkId, 1);
                        hCast.HasWorldUncertainty = true;
                        for (int pi = 0; pi < hCast.Players.Length; pi++)
                        {
                            ref var fps = ref hCast.Players[pi];
                            if (!fps.CanBeAlive) continue;
                            if (fps.CrimeMin < int.MaxValue) fps.CrimeMin++;
                            if (fps.CrimeMax < int.MaxValue) fps.CrimeMax++;
                            fps.CrimeMutated = true;
                        }
                        forked.Add(hCast);
                    }
                    CompressFrontier(ctx, forked);
                }
                return BuildStepFeedback(ctx, stepUncertain: false, includeTeammateDirectKo: false, preMaxHp, preHasHp, preMayShield, preBoundsByLand);
            }

            var castCert = ResolveDirectDamageCastCertainty(monster, ctx.Difficulty);
            if (castCert == SkillCastCertainty.WillNotCast)
                return BuildStepFeedback(ctx, stepUncertain: false, includeTeammateDirectKo: false, preMaxHp, preHasHp, preMayShield, preBoundsByLand);

            // 101912 (临界反击) fires at end of 1019's turn AFTER movement; handled in AdvanceEndOfTurnDirectDamage101912.
            if (monster.HeroId == MonsterDiceModel.HeroIdActingDean_1019)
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
                int unplacedForkId = repTiles.Count > 1 ? ++ctx.NextEpistemicForkId : 0;
                EpistemicStep[][] savedPaths = null;
                if (unplacedForkId > 0)
                {
                    savedPaths = new EpistemicStep[ctx.Frontier.Count][];
                    for (int hi = 0; hi < ctx.Frontier.Count; hi++)
                        savedPaths[hi] = ctx.Frontier[hi].EpistemicPath;
                }
                for (int ri = 0; ri < repTiles.Count; ri++)
                {
                    if (unplacedForkId > 0)
                    {
                        for (int hi = 0; hi < ctx.Frontier.Count; hi++)
                            ctx.Frontier[hi].EpistemicPath = AppendEpistemicStep(savedPaths[hi], unplacedForkId, ri);
                    }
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
                if (savedPaths != null)
                {
                    for (int hi = 0; hi < ctx.Frontier.Count; hi++)
                        ctx.Frontier[hi].EpistemicPath = savedPaths[hi];
                }
                if (monster.HeroId == MonsterDiceModel.HeroIdPinata_1040 && originTruncated)
                {
                    EmitConservativePinataOverflowHits(ctx, acc, nextFrontier, omittedOrigins: omittedPinataOrigins, fixedCasterLandId: -1);
                }
                acc.AnyUncertain = true;
                var unplacedRanged = monster.HeroId == MonsterDiceModel.HeroIdJellyDuelist_1077
                    ? ReduceRangedCombatStepBounds(nextFrontier, "远程挑战", conservative: true)
                    : default;
                CompressFrontier(ctx, nextFrontier);
                return BuildStepFeedback(ctx, stepUncertain: true, true, preMaxHp, preHasHp, preMayShield, preBoundsByLand, preMoveRangedCombat: unplacedRanged);
            }

            DispatchPlacedSkillTransition(ctx, monster, castCert, acc, allHypotheticalPlayers, nextFrontier, ref stepUncertain);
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
            var placedRanged = monster.HeroId == MonsterDiceModel.HeroIdJellyDuelist_1077
                ? ReduceRangedCombatStepBounds(nextFrontier, "远程挑战", conservative: ctx.FrontierOverflowUnresolved)
                : default;
            CompressFrontier(ctx, nextFrontier);
            return BuildStepFeedback(ctx, stepUncertain, true, preMaxHp, preHasHp, preMayShield, preBoundsByLand, preMoveRangedCombat: placedRanged);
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
                     monster.HeroId == MonsterDiceModel.HeroIdJellyMage_1022 ||
                     monster.HeroId == MonsterDiceModel.HeroIdTrendyMage_1076)
            {
                AdvanceHighestHpSkill(ctx, monster, castCert, acc, nextFrontier, ref stepUncertain);
            }
            else if (monster.HeroId == MonsterDiceModel.HeroIdCollectorBear_1073)
            {
                AdvanceCollectorBear1073(ctx, monster, castCert, acc, nextFrontier, ref stepUncertain);
            }
            else if (monster.HeroId == MonsterDiceModel.HeroIdJellyDuelist_1077)
            {
                AdvanceJellyDuelist1077(ctx, monster, castCert, acc, nextFrontier, ref stepUncertain);
            }
            else if (monster.HeroId == MonsterDiceModel.HeroIdJellyArchmage_1078)
            {
                AdvanceJellyArchmage1078(ctx, monster, castCert, acc, nextFrontier, ref stepUncertain);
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
                EnhancedMagic1078Stacks = m.EnhancedMagic1078Stacks,
                Has1018ExtremeMartialLawPassive = m.Has1018ExtremeMartialLawPassive,
                Has1019ExtremeCounterPassive = m.Has1019ExtremeCounterPassive,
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
            bool isBear = monster.HeroId == MonsterDiceModel.HeroIdCollectorBear_1073 ||
                          monster.HeroId == MonsterDiceModel.HeroIdJellyDuelist_1077;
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

        // Split only the selected victim. Crime at or above the damage floor is
        // one class until a theft makes lower values distinguishable again.
        private static void EmitMageHit(
            DirectDamageSimulationContext ctx, MonsterState monster, DirectDamageHistory winner,
            int victim, int distance, bool uncertain, DirectDamagePerMonsterAccum acc,
            List<DirectDamageHistory> nextFrontier, ref bool stepUncertain)
        {
            var player = winner.Players[victim];
            int floor = MonsterDiceModel.ShadowMissileBaseDamage - MonsterDiceModel.ShadowMissileMinBaseDamage;
            int count = 1 + Math.Min(player.CrimeMax, floor) - Math.Min(player.CrimeMin, floor);
            int fork = count > 1 ? ++ctx.NextEpistemicForkId : 0;
            if (count > 1 && victim == 0)
            {
                stepUncertain = true;
                acc.AnyUncertain = true;
            }
            for (int i = 0; i < count; i++)
            {
                var branch = count == 1 ? winner : winner.Clone();
                if (count > 1)
                {
                    branch.ProbabilityWeight /= count;
                    branch.EpistemicPath = AppendEpistemicStep(winner.EpistemicPath, fork, i);
                    branch.HasWorldUncertainty = true;
                    branch.Players[victim].CrimeMin = player.CrimeMin + i;
                    if (i + 1 < count) branch.Players[victim].CrimeMax = player.CrimeMin + i;
                }
                branch.HasUncertainty |= uncertain;
                int damage = MonsterDiceModel.GetTrendyMageBaseDamage(branch.Players[victim].CrimeMin);
                ResolvePartner306ReduceBounds(ctx, branch, victim, out int rMin, out int rMax, monster);
                ApplySingleHitToPlayer(ctx.PlayerMeta[victim], ref branch.Players[victim], damage, distance, ctx.MapId,
                    out int minD, out int maxD, out long minLong, rMin, rMax, assumeSurvivesRound: true);
                if (victim == 0)
                {
                    branch.ActorCumMinDmg = SaturatingAdd(branch.ActorCumMinDmg, minD);
                    branch.ActorCumMinDmgLong = SaturatingAddLong(branch.ActorCumMinDmgLong, minLong);
                    branch.ActorCumMaxDmg = SaturatingAdd(branch.ActorCumMaxDmg, maxD);
                    branch.ActorAnyHit = branch.HitByCurrentMonster = true;
                    RecordActorHitSample(acc, distance, minD, maxD, branch.ProbabilityWeight,
                        isUncertain: uncertain || count > 1 || minD != maxD,
                        teleportsToBorn: false, appliesAttention: false, isUncondGawu: false, isPassThrough: false,
                        fromUncertainHistory: branch.HasAnyUncertainty, minDLong: minLong);
                    bool crimeUncertain = count > 1 || (player.CrimeMutated && acc.MinDmgWhenHit < acc.MaxDmgWhenHit);
                    if (string.IsNullOrEmpty(acc.ConditionNote) || crimeUncertain)
                        acc.ConditionNote = GetDefaultSkillConditionNote(monster, crimeUncertain, uncertain);
                }
                else acc.AnyMiss = true;
                nextFrontier.Add(branch);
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

                // Determine single-winner highest-HP candidates.
                // Empirically verified on 4,000 live 2026-12-08 82016 replays (9,993 hits, 1,136 HP ties):
                // Trendy Mage 1076 (107601) breaks highest-HP ties uniformly at random (1/k: 532:506 for n=2,
                // 30:31:32 for n=3, 16 flipped vs 15 same on repeated pairs), unlike 1004/1010/1016/1022 which
                // break ties by ascending Seat Slot (0 mismatches across all 4 legacy heroes).
                bool randomHpTieBreak = monster.HeroId == MonsterDiceModel.HeroIdTrendyMage_1076;
                var winners = new List<(int Idx, int Dist, bool GuaranteedInRange)>(4);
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
                            (!randomHpTieBreak && simB.MinHp == simA.MaxHp && slotB < slotA);
                        if (bGuaranteedValid && bStrictlyBeatsA)
                        {
                            blockedByStronger = true;
                            break;
                        }

                        bool aStrictlyBeatsB = simA.MinHp > simB.MaxHp ||
                            (!randomHpTieBreak && simA.MinHp == simB.MaxHp && slotA < slotB);
                        if (!aStrictlyBeatsB) strictlyBeatsAll = false;
                    }

                    if (!blockedByStronger) winners.Add((pa.Idx, pa.Dist, pa.GuaranteedInRange));
                    if (strictlyBeatsAll && !blockedByStronger) guaranteedWinner = pa.Idx;
                }

                bool canHaveNoHitBranch = isUncCast || !anyGuaranteedEligible;
                // Astra v1.4.5 R1 #5: For uniform random tie-break skills (1076), branch epistemically over
                // the EXACT feasible highest-HP tied subsets T ⊆ winners (existence of H in common alive range
                // strictly above every guaranteed-alive, guaranteed-in-range rival outside T), then split each
                // tied set T stochastically with uniform weight 1/|T| under the same EpistemicPath!
                if (randomHpTieBreak && winners.Count > 1 && winners.Count <= 6)
                {
                    int wCount = winners.Count;
                    int maxMask = (1 << wCount) - 1;
                    var feasibleSets = new List<(int Mask, int LoH, int HiH, bool HasFiniteHi, int Count, bool HasActor)>(maxMask);
                    for (int mask = 1; mask <= maxMask; mask++)
                    {
                        int loH = 1;
                        int hiH = int.MaxValue;
                        bool hasFiniteHi = false;
                        int cnt = 0;
                        bool hasActor = false;
                        for (int wi = 0; wi < wCount; wi++)
                        {
                            if ((mask & (1 << wi)) == 0) continue;
                            cnt++;
                            int pIdx = winners[wi].Idx;
                            if (pIdx == 0) hasActor = true;
                            var simW = h.Players[pIdx];
                            int wMin = Math.Max(1, simW.MinHp);
                            if (wMin > loH) loH = wMin;
                            if (simW.HasFiniteMaxHp)
                            {
                                hasFiniteHi = true;
                                if (simW.MaxHp < hiH) hiH = simW.MaxHp;
                            }
                        }
                        if (loH > hiH) continue;
                        bool feasible = true;
                        for (int b = 0; b < inRange.Count; b++)
                        {
                            var pb = inRange[b];
                            bool inSet = false;
                            for (int wi = 0; wi < wCount; wi++)
                            {
                                if ((mask & (1 << wi)) != 0 && winners[wi].Idx == pb.Idx) { inSet = true; break; }
                            }
                            if (inSet || !pb.GuaranteedInRange) continue;
                            var simB = h.Players[pb.Idx];
                            if (!simB.IsGuaranteedAlive) continue;
                            int rMin = simB.HasHp ? simB.MinHp : Math.Max(1, simB.MinHp);
                            if (rMin == int.MaxValue) { feasible = false; break; }
                            if (rMin + 1 > loH) loH = rMin + 1;
                            if (loH > hiH) { feasible = false; break; }
                        }
                        if (feasible) feasibleSets.Add((mask, loH, hiH, hasFiniteHi, cnt, hasActor));
                    }

                    if (feasibleSets.Count > 0)
                    {
                        int setChoices = feasibleSets.Count + (canHaveNoHitBranch ? 1 : 0);
                        bool hasSetAmbiguity = setChoices > 1;
                        if (hasSetAmbiguity)
                        {
                            stepUncertain = true;
                            acc.AnyUncertain = true;
                        }
                        double setWeight = h.ProbabilityWeight / setChoices;
                        int setForkId = hasSetAmbiguity ? ++ctx.NextEpistemicForkId : 0;
                        int setOrd = 0;
                        if (canHaveNoHitBranch)
                        {
                            var noCast = h.Clone();
                            noCast.HasUncertainty = true;
                            noCast.ProbabilityWeight = setWeight;
                            if (setForkId > 0) noCast.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, setForkId, setOrd++);
                            if (!isUncCast)
                            {
                                for (int a = 0; a < inRange.Count; a++)
                                {
                                    var pa = inRange[a];
                                    if (pa.GuaranteedInRange && !noCast.Players[pa.Idx].IsGuaranteedAlive)
                                        MarkConditionedDead(ref noCast.Players[pa.Idx], pa.Idx);
                                    else if (!pa.GuaranteedInRange && noCast.Players[pa.Idx].IsGuaranteedAlive && noCast.Players[pa.Idx].HasPositionUnknown)
                                    {
                                        PartitionUnknownPlayerTilesByRange(ctx, monster, noCast.Players[pa.Idx], out _, out var outTiles);
                                        if (outTiles != null && outTiles.Count > 0) noCast.Players[pa.Idx].FeasibleUnknownTiles = outTiles;
                                    }
                                }
                            }
                            nextFrontier.Add(noCast);
                            acc.AnyMiss = true;
                            RecordStochasticWorldProb(acc, 0.0);
                        }

                        for (int fsi = 0; fsi < feasibleSets.Count; fsi++)
                        {
                            var fs = feasibleSets[fsi];
                            var setPath = setForkId > 0 ? AppendEpistemicStep(h.EpistemicPath, setForkId, setOrd++) : h.EpistemicPath;
                            double memberW = setWeight / fs.Count;
                            double memberStoch = h.StochasticProb / fs.Count;
                            RecordStochasticWorldProb(acc, fs.HasActor ? (1.0 / fs.Count) : 0.0);

                            for (int wi = 0; wi < wCount; wi++)
                            {
                                if ((fs.Mask & (1 << wi)) == 0) continue;
                                var w = winners[wi];
                                var branch = h.Clone();
                                branch.ProbabilityWeight = memberW;
                                branch.StochasticProb = memberStoch;
                                branch.EpistemicPath = setPath;

                                for (int ti = 0; ti < wCount; ti++)
                                {
                                    if ((fs.Mask & (1 << ti)) == 0) continue;
                                    int tIdx = winners[ti].Idx;
                                    if (branch.Players[tIdx].HasPositionUnknown)
                                    {
                                        PartitionUnknownPlayerTilesByRange(ctx, monster, branch.Players[tIdx], out var inTiles, out _);
                                        if (inTiles != null && inTiles.Count > 0) branch.Players[tIdx].FeasibleUnknownTiles = inTiles;
                                    }
                                    if (branch.Players[tIdx].MinHp < fs.LoH) branch.Players[tIdx].MinHp = fs.LoH;
                                    if (fs.HasFiniteHi && (!branch.Players[tIdx].HasFiniteMaxHp || branch.Players[tIdx].MaxHp > fs.HiH))
                                    {
                                        branch.Players[tIdx].MaxHp = fs.HiH;
                                        branch.Players[tIdx].HasFiniteMaxHp = true;
                                    }
                                    if (branch.Players[tIdx].HasHp && !branch.Players[tIdx].IsGuaranteedAlive)
                                        branch.Players[tIdx].PossibleDead = false;
                                }
                                if (fs.HasFiniteHi)
                                {
                                    int capOther = fs.HiH - 1;
                                    for (int b = 0; b < inRange.Count; b++)
                                    {
                                        var pb = inRange[b];
                                        bool inSet = false;
                                        for (int ti = 0; ti < wCount; ti++)
                                        {
                                            if ((fs.Mask & (1 << ti)) != 0 && winners[ti].Idx == pb.Idx) { inSet = true; break; }
                                        }
                                        if (inSet) continue;
                                        var simB = branch.Players[pb.Idx];
                                        if (!pb.GuaranteedInRange)
                                        {
                                            if (simB.IsGuaranteedAlive && simB.HasPositionUnknown &&
                                                (simB.HasHp ? simB.MinHp : Math.Max(1, simB.MinHp)) >= fs.HiH)
                                            {
                                                PartitionUnknownPlayerTilesByRange(ctx, monster, simB, out _, out var outTiles);
                                                if (outTiles != null && outTiles.Count > 0) branch.Players[pb.Idx].FeasibleUnknownTiles = outTiles;
                                            }
                                            continue;
                                        }
                                        if (capOther <= 0 || (simB.PossibleDead && capOther < simB.MinHp))
                                        {
                                            MarkConditionedDead(ref branch.Players[pb.Idx], pb.Idx);
                                        }
                                        else if (!simB.HasFiniteMaxHp || simB.MaxHp > capOther)
                                        {
                                            branch.Players[pb.Idx].MaxHp = capOther;
                                            branch.Players[pb.Idx].HasFiniteMaxHp = true;
                                            if (branch.Players[pb.Idx].MinHp > capOther) branch.Players[pb.Idx].MinHp = capOther;
                                        }
                                    }
                                }

                                EmitMageHit(ctx, monster, branch, w.Idx, w.Dist,
                                    isUncCast || hasSetAmbiguity || canHaveNoHitBranch, acc, nextFrontier, ref stepUncertain);
                            }
                        }
                        continue;
                    }
                }

                bool exactUniformTie = false;
                bool actorInExactTie = false;
                if (randomHpTieBreak && !canHaveNoHitBranch && winners.Count > 1)
                {
                    int tieHp = -1;
                    bool allExactTie = true;
                    for (int wi = 0; wi < winners.Count; wi++)
                    {
                        var ww = winners[wi];
                        var simW = h.Players[ww.Idx];
                        if (!ww.GuaranteedInRange || !simW.HasHp || !simW.IsGuaranteedAlive ||
                            !simW.HasFiniteMaxHp || simW.MinHp != simW.MaxHp)
                        {
                            allExactTie = false;
                            break;
                        }
                        if (tieHp < 0) tieHp = simW.MinHp;
                        else if (simW.MinHp != tieHp) { allExactTie = false; break; }
                        if (ww.Idx == 0) actorInExactTie = true;
                    }
                    exactUniformTie = allExactTie && tieHp > 0;
                }
                bool ambiguousWinner = !exactUniformTie && (guaranteedWinner < 0 || winners.Count > 1);
                if (ambiguousWinner || canHaveNoHitBranch)
                {
                    stepUncertain = true;
                    acc.AnyUncertain = true;
                }
                if (exactUniformTie)
                {
                    RecordStochasticWorldProb(acc, actorInExactTie ? (1.0 / winners.Count) : 0.0);
                }

                int totalChoices = winners.Count + (canHaveNoHitBranch ? 1 : 0);
                double branchWeight = totalChoices > 0 ? (h.ProbabilityWeight / totalChoices) : h.ProbabilityWeight;
                int choiceForkId = (!exactUniformTie && totalChoices > 1) ? ++ctx.NextEpistemicForkId : 0;
                int choiceOrd = 0;
                if (canHaveNoHitBranch)
                {
                    var noCast = h.Clone();
                    noCast.HasUncertainty = true;
                    noCast.ProbabilityWeight = branchWeight;
                    if (choiceForkId > 0) noCast.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, choiceForkId, choiceOrd++);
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
                            else if (!pa.GuaranteedInRange && noCast.Players[pa.Idx].IsGuaranteedAlive && noCast.Players[pa.Idx].HasPositionUnknown)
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

                void TightenHighestHpBranchCondition(DirectDamageHistory targetH, int winnerIdx)
                {
                    // V13-R1-M1 + M5 + R3-H2 (Recheck #2) + Re-review #14 (High #3): On the winner-w branch, w is alive
                    // (MinHp >= 1), MUST lie in caster's range (narrowing FeasibleUnknownTiles), and MUST beat every
                    // guaranteed-alive, guaranteed-in-range competitor; any guaranteed-alive non-guaranteed-in-range
                    // competitor whose MinHp strictly beats w's MaxHp MUST lie OUT of caster's range!
                    if (targetH.Players[winnerIdx].HasPositionUnknown)
                    {
                        PartitionUnknownPlayerTilesByRange(ctx, monster, targetH.Players[winnerIdx], out var winInTiles, out _);
                        if (winInTiles != null && winInTiles.Count > 0)
                            targetH.Players[winnerIdx].FeasibleUnknownTiles = winInTiles;
                    }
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
                        int req = (!randomHpTieBreak && slotB < slotW)
                            ? (rivalMinHp < int.MaxValue ? rivalMinHp + 1 : int.MaxValue)
                            : rivalMinHp;
                        if (req > minReqForWinner) minReqForWinner = req;
                    }
                    if (targetH.Players[winnerIdx].MinHp < minReqForWinner)
                        targetH.Players[winnerIdx].MinHp = minReqForWinner;
                    if (targetH.Players[winnerIdx].HasHp && !targetH.Players[winnerIdx].IsGuaranteedAlive)
                    {
                        targetH.Players[winnerIdx].PossibleDead = false;
                    }
                    if (!targetH.Players[winnerIdx].HasFiniteMaxHp) return;
                    int wMaxHp = targetH.Players[winnerIdx].MaxHp;
                    for (int b = 0; b < inRange.Count; b++)
                    {
                        var pb = inRange[b];
                        if (pb.Idx == winnerIdx) continue;
                        int slotB = ctx.PlayerMeta[pb.Idx].Slot;
                        if (!pb.GuaranteedInRange)
                        {
                            var simB = targetH.Players[pb.Idx];
                            if (simB.IsGuaranteedAlive && simB.HasPositionUnknown)
                            {
                                int rivalMinHp = simB.HasHp ? simB.MinHp : Math.Max(1, simB.MinHp);
                                bool bStrictlyBeatsW = rivalMinHp > wMaxHp || (!randomHpTieBreak && rivalMinHp == wMaxHp && slotB < slotW);
                                if (bStrictlyBeatsW)
                                {
                                    PartitionUnknownPlayerTilesByRange(ctx, monster, simB, out _, out var outTiles);
                                    if (outTiles != null && outTiles.Count > 0)
                                        targetH.Players[pb.Idx].FeasibleUnknownTiles = outTiles;
                                }
                            }
                            continue;
                        }
                        int capB = (!randomHpTieBreak && slotB < slotW) ? (wMaxHp - 1) : wMaxHp;
                        if (capB < 0) capB = 0;
                        if (!targetH.Players[pb.Idx].HasFiniteMaxHp || targetH.Players[pb.Idx].MaxHp > capB)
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
                                targetH.Players[pb.Idx].HasFiniteMaxHp = true;
                                if (targetH.Players[pb.Idx].MinHp > capB) targetH.Players[pb.Idx].MinHp = capB;
                            }
                        }
                    }
                }

                for (int wi = 0; wi < winners.Count; wi++)
                {
                    var w = winners[wi];
                    var winPath = choiceForkId > 0
                        ? AppendEpistemicStep(h.EpistemicPath, choiceForkId, choiceOrd++)
                        : h.EpistemicPath;
                    // V13-R1-M3: When unknown ATK (baseMin == 0, baseMax > 0 / unboundedUpper) hits a victim with active
                    // shield 1071101, live ATK 0 preserves the shield for subsequent skills while ATK >= 1 consumes it!
                    if (baseMin == 0 && (baseMax > 0 || unboundedUpper) && h.Players[w.Idx].ShieldActive)
                    {
                        int atkForkId = ++ctx.NextEpistemicForkId;
                        double halfW = branchWeight * 0.5;
                        var zeroAtk = h.Clone();
                        zeroAtk.ProbabilityWeight = halfW;
                        zeroAtk.EpistemicPath = AppendEpistemicStep(winPath, atkForkId, 0);
                        zeroAtk.HasUncertainty = true;
                        TightenHighestHpBranchCondition(zeroAtk, w.Idx);
                        nextFrontier.Add(zeroAtk);
                        if (w.Idx == 0)
                        {
                            zeroAtk.HitByCurrentMonster = true;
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
                        posAtk.EpistemicPath = AppendEpistemicStep(winPath, atkForkId, 1);
                        posAtk.HasUncertainty = true;
                        TightenHighestHpBranchCondition(posAtk, w.Idx);
                        ResolvePartner306ReduceBounds(ctx, posAtk, w.Idx, out int p306MinS, out int p306MaxS, monster);
                        ApplySingleHitToPlayerBounds(ctx.PlayerMeta[w.Idx], ref posAtk.Players[w.Idx], 1, Math.Max(1, baseMax), w.Dist, ctx.MapId, out int sMinD, out int sMaxD, out long sMinDLong, p306MinS, p306MaxS, unboundedUpper, assumeSurvivesRound: true);
                        if (w.Idx == 0)
                        {
                            posAtk.ActorCumMinDmg = SaturatingAdd(posAtk.ActorCumMinDmg, sMinD);
                            posAtk.ActorCumMinDmgLong = SaturatingAddLong(posAtk.ActorCumMinDmgLong, sMinDLong);
                            posAtk.ActorCumMaxDmg = SaturatingAdd(posAtk.ActorCumMaxDmg, sMaxD);
                            posAtk.ActorAnyHit = true;
                            posAtk.HitByCurrentMonster = true;
                            RecordStochasticWorldProb(acc, 1.0);
                            RecordActorHitSample(acc, w.Dist, sMinD, sMaxD, halfW,
                                isUncertain: true,
                                teleportsToBorn: false, appliesAttention: false, isUncondGawu: false, isPassThrough: false,
                                fromUncertainHistory: true,
                                minDLong: sMinDLong);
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
                    if (exactUniformTie) branch.StochasticProb = h.StochasticProb / winners.Count;
                    branch.EpistemicPath = winPath;
                    TightenHighestHpBranchCondition(branch, w.Idx);
                    if (randomHpTieBreak)
                    {
                        if (!exactUniformTie) RecordStochasticWorldProb(acc, w.Idx == 0 ? 1.0 : 0.0);
                        EmitMageHit(ctx, monster, branch, w.Idx, w.Dist,
                            isUncCast || ambiguousWinner || canHaveNoHitBranch, acc, nextFrontier, ref stepUncertain);
                        continue;
                    }
                    int wBaseMin = baseMin;
                    int wBaseMax = baseMax;
                    bool wBaseUncertain = baseUncertain;
                    if (isUncCast || ambiguousWinner || wBaseUncertain || canHaveNoHitBranch) branch.HasUncertainty = true;
                    int minD = 0, maxD = 0;
                    long minDLong = 0L;
                    bool hitWasUnbounded = false;
                    if (wBaseMax > 0 || unboundedUpper)
                    {
                        bool preShield = branch.Players[w.Idx].ShieldActive;
                        ResolvePartner306ReduceBounds(ctx, branch, w.Idx, out int p306Min, out int p306Max, monster);
                        ApplySingleHitToPlayerBounds(ctx.PlayerMeta[w.Idx], ref branch.Players[w.Idx], wBaseMin, wBaseMax, w.Dist, ctx.MapId, out minD, out maxD, out minDLong, p306Min, p306Max, unboundedUpper, assumeSurvivesRound: true);
                        hitWasUnbounded = unboundedUpper && !preShield;
                    }
                    if (w.Idx == 0)
                    {
                        branch.ActorCumMinDmg = SaturatingAdd(branch.ActorCumMinDmg, minD);
                        branch.ActorCumMinDmgLong = SaturatingAddLong(branch.ActorCumMinDmgLong, minDLong);
                        branch.ActorCumMaxDmg = SaturatingAdd(branch.ActorCumMaxDmg, maxD);
                        branch.ActorAnyHit = true;
                        branch.HitByCurrentMonster = true;
                        if (hitWasUnbounded)
                        {
                            branch.ActorHasUnboundedDamage = true;
                            acc.HasUnresolvedUpperBound = true;
                        }
                        if (!exactUniformTie) RecordStochasticWorldProb(acc, 1.0);
                        RecordActorHitSample(acc, w.Dist, minD, maxD, branchWeight,
                            isUncertain: isUncCast || ambiguousWinner || wBaseUncertain || canHaveNoHitBranch,
                            teleportsToBorn: false, appliesAttention: false, isUncondGawu: false, isPassThrough: false,
                            fromUncertainHistory: branch.HasAnyUncertainty,
                            minDLong: minDLong);
                        if (string.IsNullOrEmpty(acc.ConditionNote)) acc.ConditionNote = condNote;
                    }
                    else
                    {
                        acc.AnyMiss = true;
                        if (!exactUniformTie) RecordStochasticWorldProb(acc, 0.0);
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
                int choiceForkId = totalChoices > 1 ? ++ctx.NextEpistemicForkId : 0;
                int choiceOrd = 0;
                if (canHaveNoHitBranch)
                {
                    var noCast = h.Clone();
                    noCast.HasUncertainty = true;
                    noCast.ProbabilityWeight = branchWeight;
                    if (choiceForkId > 0) noCast.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, choiceForkId, choiceOrd++);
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
                    // Re-review #14 (High #3): Winner w MUST lie within Bear's range (narrow FeasibleUnknownTiles),
                    // and any guaranteed-alive unknown-position competitor pb cannot occupy a tile that strictly beats w!
                    if (branch.Players[w.Idx].HasPositionUnknown)
                    {
                        PartitionUnknownPlayerTilesByRange(ctx, monster, branch.Players[w.Idx], out var winInTiles, out _);
                        if (winInTiles != null && winInTiles.Count > 0)
                            branch.Players[w.Idx].FeasibleUnknownTiles = winInTiles;
                    }
                    // V13-R1-M1 + M5 + R2-H4: On the w-wins branch of Collector Bear, any guaranteed-in-range competitor
                    // pb != w that MUST beat w across all feasible placements MUST ALREADY BE DEAD!
                    if (w.MinDist >= 0)
                    {
                        int slotW = ctx.PlayerMeta[w.Idx].Slot;
                        for (int b = 0; b < inRange.Count; b++)
                        {
                            var pb = inRange[b];
                            if (pb.Idx == w.Idx) continue;
                            int slotB = ctx.PlayerMeta[pb.Idx].Slot;
                            bool pbMustBeatW = pb.Guaranteed && pb.MaxDist >= 0 &&
                                (pb.MaxDist < w.MinDist || (pb.MaxDist == w.MinDist && slotB < slotW));
                            if (pbMustBeatW)
                            {
                                MarkConditionedDead(ref branch.Players[pb.Idx], pb.Idx);
                            }
                            else if (branch.Players[pb.Idx].IsGuaranteedAlive && branch.Players[pb.Idx].HasPositionUnknown &&
                                     ctx.Board != null && monster.CurrentLandId >= 0 && ctx.Board.Contains(monster.CurrentLandId))
                            {
                                // Re-review #15 (#1): A competitor pb is excluded from a tile ONLY when that tile strictly
                                // beats w's MINIMUM possible distance w.MinDist (never w.MaxDist!), because w can win at w.MinDist!
                                var filtered = FilterUnknownPlayerTilesNotStrictlyCloserToBear(
                                    ctx, monster.CurrentLandId, branch.Players[pb.Idx], w.MinDist, slotB, slotW);
                                if (filtered != null && filtered.Count > 0)
                                    branch.Players[pb.Idx].FeasibleUnknownTiles = filtered;
                            }
                        }
                    }
                    ResolvePartner306ReduceBounds(ctx, branch, w.Idx, out int p306Min, out int p306Max, monster);
                    ApplySingleHitToPlayer(ctx.PlayerMeta[w.Idx], ref branch.Players[w.Idx],
                        MonsterDiceModel.CollectorBearDamage, w.NancyDist, ctx.MapId, out int minD, out int maxD, out long minDLong, p306Min, p306Max, assumeSurvivesRound: true);
                    // Codex #4: 1073 applies 10711103 (嘎呜的关注) independent of whether 1071101 shield zeroed HP loss!
                    branch.Players[w.Idx].HasGawuAttention = true;
                    branch.Players[w.Idx].GawuAttentionUncertain = false;

                    if (w.Idx == 0)
                    {
                        branch.ActorCumMinDmg = SaturatingAdd(branch.ActorCumMinDmg, minD);
                        branch.ActorCumMinDmgLong = SaturatingAddLong(branch.ActorCumMinDmgLong, minDLong);
                        branch.ActorCumMaxDmg = SaturatingAdd(branch.ActorCumMaxDmg, maxD);
                        branch.ActorAnyHit = true;
                        branch.HitByCurrentMonster = true;
                        RecordStochasticWorldProb(acc, 1.0);
                        RecordActorHitSample(acc, w.NancyDist, minD, maxD, branchWeight,
                            isUncertain: isUncCast || ambig || canHaveNoHitBranch,
                            teleportsToBorn: false, appliesAttention: true, isUncondGawu: false, isPassThrough: false,
                            fromUncertainHistory: branch.HasAnyUncertainty,
                            minDLong: minDLong);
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
                int modeForkId = branchBothModes ? ++ctx.NextEpistemicForkId : 0;

                for (int mi = 0; mi < modeCount; mi++)
                {
                    bool useUnconditional = branchBothModes ? (mi == 1) : uncondCertain;
                    // V13-R1-H4 + M5: Branch hit/miss per uncertain player so a possible hit NEVER consumes shield or HP on the miss history!
                    var subBranches = new List<(DirectDamageHistory Hist, bool ActorHit, int ActorDist, int ActorMinD, int ActorMaxD, long ActorMinDLong, bool ActorUnc, bool ActorUncond)>(4);
                    var seed = h.Clone();
                    seed.ProbabilityWeight = modeWeight;
                    if (branchBothModes)
                    {
                        seed.HasUncertainty = true;
                        seed.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, modeForkId, mi);
                    }
                    subBranches.Add((seed, false, -1, 0, 0, 0L, branchBothModes, false));

                    for (int pi = 0; pi < h.Players.Length; pi++)
                    {
                        var nextSubs = new List<(DirectDamageHistory Hist, bool ActorHit, int ActorDist, int ActorMinD, int ActorMaxD, long ActorMinDLong, bool ActorUnc, bool ActorUncond)>(subBranches.Count * 2);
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
                                int pForkId = ++ctx.NextEpistemicForkId;
                                double splitW = bh.ProbabilityWeight * 0.5;
                                HashSet<int> gawuInRangeTiles = null;
                                HashSet<int> gawuOutOfRangeTiles = null;
                                if (bh.Players[pi].HasPositionUnknown && !guarInRange)
                                {
                                    PartitionUnknownPlayerTilesByRange(ctx, monster, bh.Players[pi], out gawuInRangeTiles, out gawuOutOfRangeTiles);
                                }
                                // V13-R1-M1 + M5: Clone hitH BEFORE mutating missH (bh alias) so zeroing missH.MaxHp
                                // NEVER corrupts hitH into a dead/0-HP branch!
                                var hitH = bh.Clone();
                                var missH = bh;
                                missH.ProbabilityWeight = splitW;
                                missH.EpistemicPath = AppendEpistemicStep(bh.EpistemicPath, pForkId, 0);
                                missH.HasUncertainty = true;
                                if (playerMayAlreadyBeDead && guarInRange && (useUnconditional || hasAttn))
                                {
                                    MarkConditionedDead(ref missH.Players[pi], pi);
                                }
                                else if (!playerMayAlreadyBeDead && (useUnconditional || hasAttn) &&
                                         gawuOutOfRangeTiles != null && gawuOutOfRangeTiles.Count > 0)
                                {
                                    missH.Players[pi].FeasibleUnknownTiles = gawuOutOfRangeTiles;
                                }
                                else if (!playerMayAlreadyBeDead && guarInRange && !useUnconditional && attnUnc)
                                {
                                    missH.Players[pi].GawuAttentionUncertain = false;
                                }
                                nextSubs.Add((missH, sb.ActorHit, sb.ActorDist, sb.ActorMinD, sb.ActorMaxD, sb.ActorMinDLong, true, sb.ActorUncond));

                                hitH.ProbabilityWeight = splitW;
                                hitH.EpistemicPath = AppendEpistemicStep(hitH.EpistemicPath, pForkId, 1);
                                hitH.HasUncertainty = true;
                                if (playerMayAlreadyBeDead && hitH.Players[pi].HasHp)
                                {
                                    hitH.Players[pi].MinHp = Math.Max(1, hitH.Players[pi].MinHp);
                                    hitH.Players[pi].PossibleDead = false;
                                }
                                if (gawuInRangeTiles != null && gawuInRangeTiles.Count > 0)
                                {
                                    hitH.Players[pi].FeasibleUnknownTiles = gawuInRangeTiles;
                                }
                                ResolvePartner306ReduceBounds(ctx, hitH, pi, out int p306Min, out int p306Max, monster);
                                ApplySingleHitToPlayer(ctx.PlayerMeta[pi], ref hitH.Players[pi],
                                    MonsterDiceModel.GawuDamage, dist, ctx.MapId, out int minD, out int maxD, out long minDLong, p306Min, p306Max, assumeSurvivesRound: true);
                                hitH.Players[pi].HasGawuAttention = false;
                                hitH.Players[pi].GawuAttentionUncertain = false;
                                if (pi == 0)
                                {
                                    hitH.ActorCumMinDmg = SaturatingAdd(hitH.ActorCumMinDmg, minD);
                                    hitH.ActorCumMinDmgLong = SaturatingAddLong(hitH.ActorCumMinDmgLong, minDLong);
                                    hitH.ActorCumMaxDmg = SaturatingAdd(hitH.ActorCumMaxDmg, maxD);
                                    hitH.ActorAnyHit = true;
                                    hitH.HitByCurrentMonster = true;
                                    nextSubs.Add((hitH, true, dist, minD, maxD, minDLong, true, useUnconditional));
                                }
                                else
                                {
                                    nextSubs.Add((hitH, sb.ActorHit, sb.ActorDist, sb.ActorMinD, sb.ActorMaxD, sb.ActorMinDLong, true, sb.ActorUncond));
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
                                    MonsterDiceModel.GawuDamage, dist, ctx.MapId, out int minD, out int maxD, out long minDLong, p306Min, p306Max, assumeSurvivesRound: true);
                                int effMinD = hitsCertain ? minD : 0;
                                long effMinDLong = hitsCertain ? minDLong : 0L;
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
                                    bh.ActorCumMinDmg = SaturatingAdd(bh.ActorCumMinDmg, effMinD);
                                    bh.ActorCumMinDmgLong = SaturatingAddLong(bh.ActorCumMinDmgLong, effMinDLong);
                                    bh.ActorCumMaxDmg = SaturatingAdd(bh.ActorCumMaxDmg, maxD);
                                    bh.ActorAnyHit = true;
                                    bh.HitByCurrentMonster = true;
                                    nextSubs.Add((bh, true, dist, effMinD, maxD, effMinDLong, !hitsCertain || sb.ActorUnc, useUnconditional));
                                }
                                else
                                {
                                    nextSubs.Add((bh, sb.ActorHit, sb.ActorDist, sb.ActorMinD, sb.ActorMaxD, sb.ActorMinDLong, !hitsCertain || sb.ActorUnc, sb.ActorUncond));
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
                                fromUncertainHistory: sb.Hist.HasAnyUncertainty,
                                minDLong: sb.ActorMinDLong);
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

        // Simulation index zero changes with the selected actor. No victim-order
        // packet is available here. Preserve both sides of a Partner 306 teleport
        // for each holder whose reduction can depend on that order.
        private static List<int[]> CraneVictimOrders(DirectDamageSimulationContext ctx, MonsterState crane, DirectDamageHistory history)
        {
            var seats = new List<int>();
            var partners = new List<int>();
            var holders = new List<int>();
            for (int i = 0; i < ctx.PlayerMeta.Length; i++)
            {
                var p = ctx.PlayerMeta[i];
                seats.Add(i);
                if (!p.IsSkillTargetable || !history.Players[i].CanBeAlive) continue;
                bool isPartner = p.HeroId == MonsterDiceModel.HeroIdPartner306;
                bool isHolder = p.HasPartner306ReduceBuff && !history.Players[i].ShieldActive;
                if (!isPartner && !isHolder) continue;
                EvaluateSkillRangeForPlayer(ctx.Board, crane, history.Players[i], ctx.KnownBornTiles,
                    out bool canHit, out _, out _, out _, out _, out _);
                if (!canHit) continue;
                if (isPartner) partners.Add(i);
                if (isHolder) holders.Add(i);
            }
            seats.Sort((i, j) =>
            {
                var a = ctx.PlayerMeta[i];
                var b = ctx.PlayerMeta[j];
                return a.Slot != b.Slot ? a.Slot.CompareTo(b.Slot) : a.PlayerId.CompareTo(b.PlayerId);
            });
            var orders = new List<int[]> { seats.ToArray() };
            if (partners.Count == 0 || holders.Count == 0) return orders;
            var dependencies = new HashSet<(int, int)>();
            foreach (int partner in partners)
            foreach (int holder in holders)
            {
                if (partner == holder) continue;
                // Damage is applied at the holder's Born tile. Only the partner's
                // location at that instant can depend on which victim went first.
                int tile = ctx.PlayerMeta[holder].BornLandId;
                int before = history.Players[partner].EffectiveLandId;
                int after = ctx.PlayerMeta[partner].BornLandId;
                if (history.Players[partner].IsGuaranteedAlive && !history.Players[partner].HasPositionUnknown && ctx.Board.Contains(tile) &&
                    ctx.Board.Contains(before) && ctx.Board.Contains(after) &&
                    InPartnerRange(ctx.Board, tile, before) == InPartnerRange(ctx.Board, tile, after)) continue;
                // Keep one representative per relative order of the relevant pairs.
                // To reverse this pair, move the later victim and its predecessors
                // together. A dependency on the earlier victim makes reversal impossible.
                int prior = orders.Count;
                for (int oi = 0; oi < prior; oi++)
                {
                    var order = orders[oi];
                    int a = Array.IndexOf(order, partner);
                    int b = Array.IndexOf(order, holder);
                    int first = Math.Min(a, b), last = Math.Max(a, b);
                    var move = new bool[order.Length];
                    move[last] = true;
                    for (int i = last - 1; i >= first; i--)
                    {
                        for (int j = i + 1; j <= last; j++)
                        {
                            if (!move[j] || !dependencies.Contains((order[i], order[j]))) continue;
                            move[i] = true;
                            break;
                        }
                    }
                    if (move[first]) continue;
                    if (orders.Count >= DirectDamageSimulationContext.MaxFrontierHistories)
                    {
                        ctx.FrontierOverflowUnresolved = true;
                        return orders;
                    }
                    var reversed = (int[])order.Clone();
                    int index = first;
                    for (int i = first; i <= last; i++) if (move[i]) reversed[index++] = order[i];
                    for (int i = first; i <= last; i++) if (!move[i]) reversed[index++] = order[i];
                    orders.Add(reversed);
                }
                dependencies.Add((partner, holder));
                dependencies.Add((holder, partner));
            }
            return orders;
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
                int castForkId = isUncCast ? ++ctx.NextEpistemicForkId : 0;
                if (isUncCast)
                {
                    var noCast = h.Clone();
                    noCast.HasUncertainty = true;
                    noCast.ProbabilityWeight = castWeight;
                    noCast.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, castForkId, 0);
                    nextFrontier.Add(noCast);
                    acc.AnyMiss = true;
                    acc.AnyUncertain = true;
                    RecordStochasticWorldProb(acc, 0.0);
                }

                var orders = isCrane ? CraneVictimOrders(ctx, monster, h) : null;
                int orderCount = orders?.Count ?? 1;
                var castPath = isUncCast ? AppendEpistemicStep(h.EpistemicPath, castForkId, 1) : h.EpistemicPath;
                var outcomes = ApplyOrder(h, orders?[0], castWeight / orderCount, castPath, ref stepUncertain);
                if (orderCount > 1)
                {
                    for (int oi = 1; oi < orderCount; oi++)
                        outcomes.AddRange(ApplyOrder(h, orders[oi], castWeight / orderCount, castPath, ref stepUncertain));

                    // All choices within this Crane cast are epistemic. Merge identical
                    // results before assigning paths, retaining the incoming roll mass once.
                    for (int i = 0; i < outcomes.Count; i++)
                    {
                        var candidate = outcomes[i];
                        candidate.Hist.EpistemicPath = castPath;
                        for (int j = 0; j < i; j++)
                        {
                            var prior = outcomes[j];
                            if (prior.ActorHit != candidate.ActorHit || prior.ActorMinDLong != candidate.ActorMinDLong ||
                                prior.ActorMaxD != candidate.ActorMaxD || !AreHistoriesEqual(prior.Hist, candidate.Hist)) continue;
                            prior.Hist.ProbabilityWeight += candidate.Hist.ProbabilityWeight;
                            outcomes.RemoveAt(i);
                            i--;
                            break;
                        }
                    }
                    if (outcomes.Count > 1)
                    {
                        int orderFork = ++ctx.NextEpistemicForkId;
                        for (int i = 0; i < outcomes.Count; i++)
                        {
                            outcomes[i].Hist.HasWorldUncertainty = true;
                            outcomes[i].Hist.EpistemicPath = AppendEpistemicStep(castPath, orderFork, i);
                        }
                    }
                }

                foreach (var sb in outcomes)
                {
                    if (sb.ActorHit)
                    {
                        RecordStochasticWorldProb(acc, 1.0);
                        RecordActorHitSample(acc, sb.ActorDist, sb.ActorMinD, sb.ActorMaxD, sb.Hist.ProbabilityWeight,
                            isUncertain: sb.ActorUnc, teleportsToBorn: isCrane, appliesAttention: false,
                            isUncondGawu: false, isPassThrough: false,
                            fromUncertainHistory: sb.Hist.HasAnyUncertainty,
                            minDLong: sb.ActorMinDLong);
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

            List<(DirectDamageHistory Hist, bool ActorHit, int ActorDist, int ActorMinD, int ActorMaxD, long ActorMinDLong, bool ActorUnc)>
                ApplyOrder(DirectDamageHistory h, int[] order, double weight, EpistemicStep[] castPath, ref bool uncertain)
            {
                // V13-R1-H4 + M5 + M9: Preserve BOTH miss (with tightened hand bounds + discard for Azusa!) and hit states!
                var subBranches = new List<(DirectDamageHistory Hist, bool ActorHit, int ActorDist, int ActorMinD, int ActorMaxD, long ActorMinDLong, bool ActorUnc)>(4);
                var seed = h.Clone();
                seed.ProbabilityWeight = weight;
                seed.HasUncertainty |= isUncCast;
                seed.EpistemicPath = castPath;
                subBranches.Add((seed, false, -1, 0, 0, 0L, isUncCast));

                for (int vi = 0; vi < h.Players.Length; vi++)
                {
                    int pi = isCrane ? order[vi] : vi;
                    var nextSubs = new List<(DirectDamageHistory Hist, bool ActorHit, int ActorDist, int ActorMinD, int ActorMaxD, long ActorMinDLong, bool ActorUnc)>(subBranches.Count * 2);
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
                        if (condUnc) uncertain = true;

                        void ApplyMultiHit(DirectDamageHistory targetHist, bool tightenAzusaHitHand, out int outMinD, out int outMaxD, out long outMinDLong)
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
                                targetHist.Players[pi].FeasibleUnknownTiles = null;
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
                            ApplySingleHitToPlayerBounds(ctx.PlayerMeta[pi], ref targetHist.Players[pi], baseMin, baseMax, damageDist, ctx.MapId, out outMinD, out outMaxD, out outMinDLong, p306Min, p306Max, assumeSurvivesRound: true);
                        }

                        if (splitThisPlayer)
                        {
                            int pForkId = ++ctx.NextEpistemicForkId;
                            double splitW = bh.ProbabilityWeight * 0.5;
                            // Re-review #13 (High #4): When splitting a range-uncertain unknown-position player across a
                            // placed ranged skill (e.g. Toy Dino / Loudmouth / Crane), partition their feasible tiles into
                            // exact in-range (hit) and out-of-range (miss) subsets so disjoint ranged skills cannot both hit!
                            HashSet<int> splitInRangeTiles = null;
                            HashSet<int> splitOutOfRangeTiles = null;
                            if (bh.Players[pi].HasPositionUnknown && !guarInRange &&
                                ctx.Board != null && monster.CurrentLandId >= 0 && ctx.Board.Contains(monster.CurrentLandId))
                            {
                                splitInRangeTiles = new HashSet<int>();
                                splitOutOfRangeTiles = new HashSet<int>();
                                int boundedRange = GetBoundedHeroRange(monster.HeroId);
                                var forwardDists = LandingThreatSkillSimulator.ComputeDirectedForwardDistances(
                                    ctx.Board, monster.CurrentLandId, boundedRange >= 0 ? boundedRange : int.MaxValue);
                                void PartitionRangeTile(int tid)
                                {
                                    int td = forwardDists.TryGetValue(tid, out int dVal) ? dVal : int.MaxValue;
                                    if (MatchesHeroRange(monster.HeroId, td)) splitInRangeTiles.Add(tid);
                                    else splitOutOfRangeTiles.Add(tid);
                                }
                                var curFeas = bh.Players[pi].FeasibleUnknownTiles;
                                if (curFeas != null && curFeas.Count > 0)
                                {
                                    foreach (int tid in curFeas) PartitionRangeTile(tid);
                                }
                                else if (bh.Players[pi].BornUnknown && !bh.Players[pi].UnknownCurrentTile &&
                                         ctx.KnownBornTiles != null && ctx.KnownBornTiles.Count > 0)
                                {
                                    for (int bi = 0; bi < ctx.KnownBornTiles.Count; bi++) PartitionRangeTile(ctx.KnownBornTiles[bi]);
                                }
                                else
                                {
                                    foreach (var bNode in ctx.Board.ActiveNodes()) PartitionRangeTile(bNode.Id);
                                }
                            }
                            // V13-R1-M1 + M5: Clone hitH BEFORE mutating missH (bh alias) so zeroing missH.MaxHp
                            // NEVER corrupts hitH into a dead/0-HP branch!
                            var hitH = bh.Clone();
                            var missH = bh;
                            missH.ProbabilityWeight = splitW;
                            missH.EpistemicPath = AppendEpistemicStep(bh.EpistemicPath, pForkId, 0);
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
                            else if (!playerMayAlreadyBeDead && !azusaStraddles && (!isRemold || ctx.PlayerMeta[pi].HasRemoldMark) &&
                                     splitOutOfRangeTiles != null && splitOutOfRangeTiles.Count > 0)
                            {
                                missH.Players[pi].FeasibleUnknownTiles = splitOutOfRangeTiles;
                            }
                            nextSubs.Add((missH, sb.ActorHit, sb.ActorDist, sb.ActorMinD, sb.ActorMaxD, sb.ActorMinDLong, true));

                            hitH.ProbabilityWeight = splitW;
                            hitH.EpistemicPath = AppendEpistemicStep(hitH.EpistemicPath, pForkId, 1);
                            hitH.HasUncertainty = true;
                            if (playerMayAlreadyBeDead && hitH.Players[pi].HasHp)
                            {
                                hitH.Players[pi].MinHp = Math.Max(1, hitH.Players[pi].MinHp);
                                hitH.Players[pi].PossibleDead = false;
                            }
                            if (!isCrane && splitInRangeTiles != null && splitInRangeTiles.Count > 0)
                            {
                                hitH.Players[pi].FeasibleUnknownTiles = splitInRangeTiles;
                            }
                            ApplyMultiHit(hitH, tightenAzusaHitHand: azusaStraddles, out int minD, out int maxD, out long minDLong);
                            if (pi == 0)
                            {
                                hitH.ActorCumMinDmg = SaturatingAdd(hitH.ActorCumMinDmg, minD);
                                hitH.ActorCumMinDmgLong = SaturatingAddLong(hitH.ActorCumMinDmgLong, minDLong);
                                hitH.ActorCumMaxDmg = SaturatingAdd(hitH.ActorCumMaxDmg, maxD);
                                hitH.ActorAnyHit = true;
                                hitH.HitByCurrentMonster = true;
                                if (isCrane)
                                {
                                    hitH.ActorCraneCumMinDmg = SaturatingAdd(hitH.ActorCraneCumMinDmg, minD);
                                    hitH.ActorCraneCumMinDmgLong = SaturatingAddLong(hitH.ActorCraneCumMinDmgLong, minDLong);
                                    hitH.ActorCraneCumMaxDmg = SaturatingAdd(hitH.ActorCraneCumMaxDmg, maxD);
                                    hitH.ActorCraneAnyHit = true;
                                }
                                nextSubs.Add((hitH, true, dist, minD, maxD, minDLong, true));
                            }
                            else
                            {
                                nextSubs.Add((hitH, sb.ActorHit, sb.ActorDist, sb.ActorMinD, sb.ActorMaxD, sb.ActorMinDLong, true));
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
                            ApplyMultiHit(bh, tightenAzusaHitHand: false, out int minD, out int maxD, out long minDLong);
                            int effMinD = condUnc ? 0 : minD;
                            long effMinDLong = condUnc ? 0L : minDLong;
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
                                bh.ActorCumMinDmg = SaturatingAdd(bh.ActorCumMinDmg, effMinD);
                                bh.ActorCumMinDmgLong = SaturatingAddLong(bh.ActorCumMinDmgLong, effMinDLong);
                                bh.ActorCumMaxDmg = SaturatingAdd(bh.ActorCumMaxDmg, maxD);
                                bh.ActorAnyHit = true;
                                bh.HitByCurrentMonster = true;
                                if (isCrane)
                                {
                                    bh.ActorCraneCumMinDmg = SaturatingAdd(bh.ActorCraneCumMinDmg, effMinD);
                                    bh.ActorCraneCumMinDmgLong = SaturatingAddLong(bh.ActorCraneCumMinDmgLong, effMinDLong);
                                    bh.ActorCraneCumMaxDmg = SaturatingAdd(bh.ActorCraneCumMaxDmg, maxD);
                                    bh.ActorCraneAnyHit = true;
                                }
                                nextSubs.Add((bh, true, dist, effMinD, maxD, effMinDLong, isUncCast || condUnc || sb.ActorUnc));
                            }
                            else
                            {
                                nextSubs.Add((bh, sb.ActorHit, sb.ActorDist, sb.ActorMinD, sb.ActorMaxD, sb.ActorMinDLong, isUncCast || condUnc || sb.ActorUnc));
                            }
                        }
                    }
                    subBranches = nextSubs;
                }

                return subBranches;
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

        private static bool HasFixedPinataRoute(BoardGraph board, MonsterState monster)
        {
            int from = monster.CurrentLandId;
            int tile = MonsterPathEngine.GetForcedFirstExit(board, monster);
            if (tile < 0) return false;
            for (int step = 1; step < 4; step++)
            {
                var exits = board.GetForwardNeighbors(tile, from);
                if (exits.Count == 0) return true;
                if (exits.Count > 1) return false;
                from = tile;
                tile = exits[0];
            }
            return true;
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
            bool fixedRoute = HasFixedPinataRoute(ctx.Board, monster);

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
                    // On a forced route even targetable teammates can be partitioned
                    // exactly by pass count, without enumerating their tile product.
                    if (ps.HasPositionUnknown && ps.CanBeAlive)
                    {
                        if (pi == 0 || (!fixedRoute && ctx.PlayerMeta[pi].IsTargetable))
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
                    int aliveForkId = ++ctx.NextEpistemicForkId;
                    for (int mask = 0; mask < combCount; mask++)
                    {
                        var vh = h.Clone();
                        vh.ProbabilityWeight = vw;
                        vh.StochasticProb = h.StochasticProb;
                        vh.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, aliveForkId, mask);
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
                    int aliveForkId = ++ctx.NextEpistemicForkId;
                    var allAliveV = h.Clone();
                    allAliveV.ProbabilityWeight = vw;
                    allAliveV.StochasticProb = h.StochasticProb;
                    allAliveV.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, aliveForkId, 0);
                    allAliveV.HasUncertainty = true;
                    var allDeadV = h.Clone();
                    allDeadV.ProbabilityWeight = vw;
                    allDeadV.StochasticProb = h.StochasticProb;
                    allDeadV.EpistemicPath = AppendEpistemicStep(h.EpistemicPath, aliveForkId, 1);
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
                        var narrowed = h.Players[pi].FeasibleUnknownTiles;
                        if (narrowed != null && narrowed.Count > 0)
                        {
                            var sorted = new List<int>(narrowed);
                            sorted.Sort();
                            cands = sorted;
                        }
                        else if (isBornUnk && ctx.KnownBornTiles != null && ctx.KnownBornTiles.Count > 0)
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
                        // Keep complete groups so each incoming history distributes
                        // exactly its own weight across its sampled children.
                        int maxB = Math.Min(Math.Min(cands.Count, 12), 24 / variants.Count);
                        if (cands.Count > maxB)
                        {
                            ctx.FrontierOverflowUnresolved = true;
                            pinataExpansionTruncated = true;
                        }
                        int posForkId = maxB > 1 ? ++ctx.NextEpistemicForkId : 0;
                        var expanded = new List<DirectDamageHistory>(variants.Count * maxB);
                        for (int bi = 0; bi < maxB; bi++)
                        {
                            for (int vi = 0; vi < variants.Count; vi++)
                            {
                                var baseV = variants[vi];
                                var bv = baseV.Clone();
                                bv.ProbabilityWeight = baseV.ProbabilityWeight / maxB;
                                bv.StochasticProb = baseV.StochasticProb;
                                if (posForkId > 0) bv.EpistemicPath = AppendEpistemicStep(baseV.EpistemicPath, posForkId, bi);
                                bv.HasUncertainty = true;
                                bv.Players[pi].EffectiveLandId = cands[bi];
                                bv.Players[pi].BornUnknown = false;
                                bv.Players[pi].UnknownCurrentTile = false;
                                bv.Players[pi].FeasibleUnknownTiles = null;
                                expanded.Add(bv);
                            }
                        }
                        if (expanded.Count > 0) variants = expanded;
                    }
                }
                if (pinataExpansionTruncated)
                {
                    int firstOverflow = nextFrontier.Count;
                    EmitConservativePinataOverflowHitForHistory(ctx, h, acc, nextFrontier,
                        omittedOrigins: null, fixedCasterLandId: monster.CurrentLandId);
                    if (nextFrontier.Count == firstOverflow)
                    {
                        // The actor cannot be hit, but teammate damage can still
                        // affect the next skill's highest-HP target.
                        var miss = h.Clone();
                        miss.HasUncertainty = true;
                        nextFrontier.Add(miss);
                        acc.AnyMiss = true;
                        RecordStochasticWorldProb(acc, 0.0);
                    }

                    // These are alternative possible worlds. Split bookkeeping
                    // mass without changing the stochastic probability in a world.
                    int count = nextFrontier.Count - firstOverflow;
                    int fork = ++ctx.NextEpistemicForkId;
                    foreach (var variant in variants)
                        variant.ProbabilityWeight /= count + 1;
                    for (int i = firstOverflow; i < nextFrontier.Count; i++)
                    {
                        nextFrontier[i].ProbabilityWeight = h.ProbabilityWeight / (count + 1);
                        nextFrontier[i].EpistemicPath = AppendEpistemicStep(h.EpistemicPath, fork, i - firstOverflow);
                    }
                    IncludePinataTeammateOutcomes(ctx, monster, h, nextFrontier, firstOverflow);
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

                    // Re-review #13 (Medium #5) + #12 (High #2): Fix unknown skill-only teammate equivalence classes
                    // ABOVE stochastic route branching by partitioning candidate tiles on their full cross-route
                    // visit-count vector (hits_route_0, ..., hits_route_{R-1}), so a stationary hidden teammate NEVER
                    // occupies two disjoint stochastic routes simultaneously!
                    int routeCount = eval.JointOutcomes.Count;
                    bool resolvedSkillOnlyAboveRoutes = false;
                    var preRouteWorlds = new List<(DirectDamageHistory BaseHist, List<(int Pi, int[] RouteHits, HashSet<int> Tiles)> SkillOnlyPlan)>(1);
                    if (unkSkillOnlyTeammates.Count > 0 && routeCount > 0)
                    {
                        var routeTileCounts = new Dictionary<int, int>[routeCount];
                        for (int oi = 0; oi < routeCount; oi++)
                        {
                            var st = eval.JointOutcomes[oi].StepTiles;
                            if (st != null && st.Length > 0)
                            {
                                var map = new Dictionary<int, int>(st.Length);
                                for (int sti = 0; sti < st.Length; sti++)
                                {
                                    int id = st[sti];
                                    map[id] = map.TryGetValue(id, out int pc) ? pc + 1 : 1;
                                }
                                routeTileCounts[oi] = map;
                            }
                        }

                        var detPlans = new List<(int Pi, int[] RouteHits, HashSet<int> Tiles)>(unkSkillOnlyTeammates.Count);
                        var optParts = new List<(int Pi, List<(int[] RouteHits, HashSet<int> Tiles)> Classes)>(unkSkillOnlyTeammates.Count);
                        bool anyEmptySource = false;
                        for (int uki = 0; uki < unkSkillOnlyTeammates.Count; uki++)
                        {
                            int tpi = unkSkillOnlyTeammates[uki].PlayerIndex;
                            bool isBornUnk = unkSkillOnlyTeammates[uki].IsBornUnknown;
                            var tmSim = vh.Players[tpi];
                            if (!tmSim.CanBeAlive) continue;
                            // Re-review #14 (Medium #5): Under the surviving-teammate rule, an unshielded 1-HP teammate
                            // cannot change HP or shield state from Piñata pass-through hits — collapse its hit classes
                            // immediately so 1-HP bystanders never explode the joint pre-route class product!
                            if (tpi > 0 && tmSim.HasHp && tmSim.MaxHp <= 1 && !tmSim.ShieldActive && !tmSim.ShieldPossibleUnobserved)
                                continue;

                            var classMap = new Dictionary<string, (int[] RouteHits, HashSet<int> Tiles)>();
                            var keyOrder = new List<string>(8);
                            void ObserveCrossRouteTile(int tid)
                            {
                                var vec = new int[routeCount];
                                for (int oi = 0; oi < routeCount; oi++)
                                {
                                    var rm = routeTileCounts[oi];
                                    if (rm != null && rm.TryGetValue(tid, out int vc)) vec[oi] = vc;
                                }
                                string key = string.Join(",", vec);
                                if (!classMap.TryGetValue(key, out var entry))
                                {
                                    entry = (vec, new HashSet<int>());
                                    classMap[key] = entry;
                                    keyOrder.Add(key);
                                }
                                entry.Tiles.Add(tid);
                            }

                            var curFeas = vh.Players[tpi].FeasibleUnknownTiles;
                            if (curFeas != null && curFeas.Count > 0)
                            {
                                foreach (int tid in curFeas) ObserveCrossRouteTile(tid);
                            }
                            else if (isBornUnk && ctx.KnownBornTiles != null && ctx.KnownBornTiles.Count > 0)
                            {
                                for (int bi = 0; bi < ctx.KnownBornTiles.Count; bi++) ObserveCrossRouteTile(ctx.KnownBornTiles[bi]);
                            }
                            else if (ctx.Board != null)
                            {
                                foreach (var bNode in ctx.Board.ActiveNodes()) ObserveCrossRouteTile(bNode.Id);
                            }

                            if (classMap.Count == 0)
                            {
                                anyEmptySource = true;
                                break;
                            }
                            if (classMap.Count == 1)
                            {
                                var only = classMap[keyOrder[0]];
                                detPlans.Add((tpi, only.RouteHits, only.Tiles));
                            }
                            else
                            {
                                keyOrder.Sort(StringComparer.Ordinal);
                                var list = new List<(int[] RouteHits, HashSet<int> Tiles)>(keyOrder.Count);
                                for (int ki = 0; ki < keyOrder.Count; ki++) list.Add(classMap[keyOrder[ki]]);
                                optParts.Add((tpi, list));
                            }
                        }

                        if (!anyEmptySource)
                        {
                            long totalClasses = 1L;
                            for (int pi2 = 0; pi2 < optParts.Count; pi2++)
                            {
                                totalClasses *= optParts[pi2].Classes.Count;
                                if (totalClasses > 16L) break;
                            }
                            if (totalClasses <= 16L)
                            {
                                resolvedSkillOnlyAboveRoutes = true;
                                if (optParts.Count == 0)
                                {
                                    var wHist = vh.Clone();
                                    for (int di = 0; di < detPlans.Count; di++)
                                        wHist.Players[detPlans[di].Pi].FeasibleUnknownTiles = detPlans[di].Tiles;
                                    preRouteWorlds.Add((wHist, detPlans));
                                }
                                else
                                {
                                    stepUncertain = true;
                                    acc.AnyUncertain = true;
                                    int combCount = (int)totalClasses;
                                    int classForkId = ++ctx.NextEpistemicForkId;
                                    double classW = vh.ProbabilityWeight / combCount;
                                    for (int combIdx = 0; combIdx < combCount; combIdx++)
                                    {
                                        var wHist = vh.Clone();
                                        wHist.ProbabilityWeight = classW;
                                        wHist.EpistemicPath = AppendEpistemicStep(vh.EpistemicPath, classForkId, combIdx);
                                        wHist.HasUncertainty = true;
                                        var plan = new List<(int Pi, int[] RouteHits, HashSet<int> Tiles)>(detPlans.Count + optParts.Count);
                                        for (int di = 0; di < detPlans.Count; di++)
                                        {
                                            wHist.Players[detPlans[di].Pi].FeasibleUnknownTiles = detPlans[di].Tiles;
                                            plan.Add(detPlans[di]);
                                        }
                                        int rem = combIdx;
                                        for (int opi = 0; opi < optParts.Count; opi++)
                                        {
                                            var part = optParts[opi];
                                            int cIdx = rem % part.Classes.Count;
                                            rem /= part.Classes.Count;
                                            var chosen = part.Classes[cIdx];
                                            wHist.Players[part.Pi].FeasibleUnknownTiles = chosen.Tiles;
                                            plan.Add((part.Pi, chosen.RouteHits, chosen.Tiles));
                                        }
                                        preRouteWorlds.Add((wHist, plan));
                                    }
                                }
                            }
                            else
                            {
                                // Re-review #14 (Medium #5): When joint pre-route classes exceed budget (> 16), STILL keep
                                // stationary placement choices ABOVE stochastic route weighting via coupled extremal stationary
                                // worlds (min-total-hits + max-on-each-route) and flag FrontierOverflowUnresolved so partial
                                // enumeration is never mistaken for a complete proof AND teammates never teleport across routes!
                                resolvedSkillOnlyAboveRoutes = true;
                                stepUncertain = true;
                                acc.AnyUncertain = true;
                                ctx.FrontierOverflowUnresolved = true;
                                int coupledCount = 1 + routeCount;
                                int classForkId = ++ctx.NextEpistemicForkId;
                                double classW = vh.ProbabilityWeight / coupledCount;
                                for (int wOrd = 0; wOrd < coupledCount; wOrd++)
                                {
                                    var wHist = vh.Clone();
                                    wHist.ProbabilityWeight = classW;
                                    wHist.EpistemicPath = AppendEpistemicStep(vh.EpistemicPath, classForkId, wOrd);
                                    wHist.HasUncertainty = true;
                                    var plan = new List<(int Pi, int[] RouteHits, HashSet<int> Tiles)>(detPlans.Count + optParts.Count);
                                    for (int di = 0; di < detPlans.Count; di++)
                                    {
                                        wHist.Players[detPlans[di].Pi].FeasibleUnknownTiles = detPlans[di].Tiles;
                                        plan.Add(detPlans[di]);
                                    }
                                    for (int opi = 0; opi < optParts.Count; opi++)
                                    {
                                        var part = optParts[opi];
                                        var chosen = part.Classes[0];
                                        if (wOrd == 0)
                                        {
                                            int bestSum = int.MaxValue;
                                            for (int ci = 0; ci < part.Classes.Count; ci++)
                                            {
                                                int s = 0;
                                                var rh = part.Classes[ci].RouteHits;
                                                for (int ri = 0; ri < rh.Length; ri++) s += rh[ri];
                                                if (s < bestSum) { bestSum = s; chosen = part.Classes[ci]; }
                                            }
                                        }
                                        else
                                        {
                                            int targetRoute = wOrd - 1;
                                            int bestOnRoute = -1;
                                            for (int ci = 0; ci < part.Classes.Count; ci++)
                                            {
                                                int hOnR = part.Classes[ci].RouteHits[targetRoute];
                                                if (hOnR > bestOnRoute) { bestOnRoute = hOnR; chosen = part.Classes[ci]; }
                                            }
                                        }
                                        wHist.Players[part.Pi].FeasibleUnknownTiles = chosen.Tiles;
                                        plan.Add((part.Pi, chosen.RouteHits, chosen.Tiles));
                                    }
                                    preRouteWorlds.Add((wHist, plan));
                                }
                            }
                        }
                    }
                    if (!resolvedSkillOnlyAboveRoutes)
                    {
                        preRouteWorlds.Add((vh, null));
                    }

                    for (int pwIdx = 0; pwIdx < preRouteWorlds.Count; pwIdx++)
                    {
                        var pwBase = preRouteWorlds[pwIdx].BaseHist;
                        var pwPlan = preRouteWorlds[pwIdx].SkillOnlyPlan;
                        for (int oi = 0; oi < eval.JointOutcomes.Count; oi++)
                        {
                            var jo = eval.JointOutcomes[oi];
                            if (jo.Probability <= 0.0) continue;
                            var branch = pwBase.Clone();
                            branch.ProbabilityWeight = pwBase.ProbabilityWeight * jo.Probability;
                            branch.StochasticProb = pwBase.StochasticProb * jo.Probability;

                            // V13-R1-M4: Walk jo.StepTiles in exact step order (1..4) so revisited tiles apply multiple
                            // hits and Partner 306 survival is evaluated at the exact step of each player's impact!
                            int actorSumMin = 0, actorSumMax = 0, actorHits = 0;
                            long actorSumMinLong = 0L;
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
                                            out int dMin, out int dMax, out long dMinLong, p306MinBuf[pi], p306MaxBuf[pi], assumeSurvivesRound: true);
                                        if (pi == 0)
                                        {
                                            actorHits++;
                                            actorSumMin = SaturatingAdd(actorSumMin, guarAliveBuf[0] ? dMin : 0);
                                            actorSumMinLong = SaturatingAddLong(actorSumMinLong, guarAliveBuf[0] ? dMinLong : 0L);
                                            actorSumMax = SaturatingAdd(actorSumMax, dMax);
                                        }
                                    }
                                }
                            }

                            if (actorHits > 0)
                            {
                                if (pwIdx == 0) worldActorHitProb += jo.Probability;
                                branch.ActorCumMinDmg = SaturatingAdd(branch.ActorCumMinDmg, actorSumMin);
                                branch.ActorCumMinDmgLong = SaturatingAddLong(branch.ActorCumMinDmgLong, actorSumMinLong);
                                branch.ActorCumMaxDmg = SaturatingAdd(branch.ActorCumMaxDmg, actorSumMax);
                                branch.ActorAnyHit = true;
                                branch.HitByCurrentMonster = true;
                                int d = (actorEffLand >= 0 && ctx.Board.Contains(actorEffLand))
                                    ? LandingThreatSkillSimulator.DirectedDistance(ctx.Board, monster.CurrentLandId, actorEffLand)
                                    : -1;
                                // Re-review #9 (#4): Track Piñata's own targeting/route uncertainty separately from earlier
                                // surviving-HP uncertainty (e.g. Guard@6 on 13-HP actor) so exact 50% Piñata hits stay exact!
                                bool pinataStepUnc = uncAlive.Count > 0 || unkPosPlayers.Count > 0 || pinataExpansionTruncated;
                                RecordActorHitSample(acc, d < int.MaxValue ? d : -1, actorSumMin, actorSumMax, branch.ProbabilityWeight,
                                    isUncertain: pinataStepUnc, teleportsToBorn: false, appliesAttention: false,
                                    isUncondGawu: false, isPassThrough: true,
                                    fromUncertainHistory: vh.HasUncertainty,
                                    minDLong: actorSumMinLong);
                                if (string.IsNullOrEmpty(acc.ConditionNote)) acc.ConditionNote = "固定4步经过路径";
                            }
                            else
                            {
                                acc.AnyMiss = true;
                            }

                            if (resolvedSkillOnlyAboveRoutes)
                            {
                                if (pwPlan != null)
                                {
                                    for (int pli = 0; pli < pwPlan.Count; pli++)
                                    {
                                        var pl = pwPlan[pli];
                                        int hitsOnThisRoute = pl.RouteHits[oi];
                                        if (hitsOnThisRoute > 0)
                                        {
                                            ResolvePartner306ReduceBounds(ctx, branch, pl.Pi, out int rMin, out int rMax, hitConditionAllowedTiles: pl.Tiles);
                                            for (int hk = 0; hk < hitsOnThisRoute; hk++)
                                                ApplySingleHitToPlayer(ctx.PlayerMeta[pl.Pi], ref branch.Players[pl.Pi], MonsterDiceModel.PinataPassDamage, 0, ctx.MapId, out _, out _, rMin, rMax, assumeSurvivesRound: true);
                                        }
                                    }
                                }
                                nextFrontier.Add(branch);
                                continue;
                            }

                            // Fallback when > 16 joint cross-route equivalence classes: conservative per-route min/max split!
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
                                var optionalPartitions = new List<(int Pi, List<(int Hits, HashSet<int> Tiles)> Buckets)>(unkSkillOnlyTeammates.Count);
                                for (int uki = 0; uki < unkSkillOnlyTeammates.Count; uki++)
                                {
                                    int tpi = unkSkillOnlyTeammates[uki].PlayerIndex;
                                    bool isBornUnk = unkSkillOnlyTeammates[uki].IsBornUnknown;
                                    if (!branch.Players[tpi].CanBeAlive) continue;

                                    var buckets = BuildSortedPinataHitCountBuckets(
                                        stepTileCounts,
                                        branch.Players[tpi].FeasibleUnknownTiles,
                                        isBornUnk,
                                        ctx.KnownBornTiles,
                                        ctx.Board);

                                    if (buckets.Count == 0)
                                    {
                                        var hitRouteTilesAll = new HashSet<int>();
                                        foreach (var kv in stepTileCounts)
                                        {
                                            if (kv.Value > 0) hitRouteTilesAll.Add(kv.Key);
                                        }
                                        optionalPartitions.Add((tpi, new List<(int Hits, HashSet<int> Tiles)>(2)
                                        {
                                            (0, null),
                                            (maxTileVisits, hitRouteTilesAll)
                                        }));
                                    }
                                    else if (buckets.Count == 1)
                                    {
                                        var onlyBucket = buckets[0];
                                        branch.Players[tpi].FeasibleUnknownTiles = onlyBucket.Tiles;
                                        if (onlyBucket.Hits > 0)
                                        {
                                            ResolvePartner306ReduceBounds(ctx, branch, tpi, out int rMin, out int rMax, hitConditionAllowedTiles: onlyBucket.Tiles);
                                            for (int hk = 0; hk < onlyBucket.Hits; hk++)
                                                ApplySingleHitToPlayer(ctx.PlayerMeta[tpi], ref branch.Players[tpi], MonsterDiceModel.PinataPassDamage, 0, ctx.MapId, out _, out _, rMin, rMax, assumeSurvivesRound: true);
                                        }
                                    }
                                    else
                                    {
                                        optionalPartitions.Add((tpi, buckets));
                                    }
                                }

                                if (optionalPartitions.Count > 0)
                                {
                                    stepUncertain = true;
                                    acc.AnyUncertain = true;
                                    ctx.FrontierOverflowUnresolved = true;
                                    int optCount = optionalPartitions.Count;
                                    int optForkId = ++ctx.NextEpistemicForkId;
                                    var optBasePath = branch.EpistemicPath;
                                    double subW = branch.ProbabilityWeight * 0.5;
                                    var minB = branch.Clone();
                                    minB.ProbabilityWeight = subW;
                                    minB.EpistemicPath = AppendEpistemicStep(optBasePath, optForkId, 0);
                                    minB.HasUncertainty = true;
                                    var maxB = branch.Clone();
                                    maxB.ProbabilityWeight = subW;
                                    maxB.EpistemicPath = AppendEpistemicStep(optBasePath, optForkId, 1);
                                    maxB.HasUncertainty = true;
                                    for (int opi = 0; opi < optCount; opi++)
                                    {
                                        var part = optionalPartitions[opi];
                                        var loChoice = part.Buckets[0];
                                        var hiChoice = part.Buckets[part.Buckets.Count - 1];
                                        minB.Players[part.Pi].FeasibleUnknownTiles = loChoice.Tiles;
                                        if (loChoice.Hits > 0)
                                        {
                                            ResolvePartner306ReduceBounds(ctx, minB, part.Pi, out int rMinLo, out int rMaxLo, hitConditionAllowedTiles: loChoice.Tiles);
                                            for (int hk = 0; hk < loChoice.Hits; hk++)
                                                ApplySingleHitToPlayer(ctx.PlayerMeta[part.Pi], ref minB.Players[part.Pi], MonsterDiceModel.PinataPassDamage, 0, ctx.MapId, out _, out _, rMinLo, rMaxLo, assumeSurvivesRound: true);
                                        }
                                        maxB.Players[part.Pi].FeasibleUnknownTiles = hiChoice.Tiles;
                                        if (hiChoice.Hits > 0)
                                        {
                                            ResolvePartner306ReduceBounds(ctx, maxB, part.Pi, out int rMinHi, out int rMaxHi, hitConditionAllowedTiles: hiChoice.Tiles);
                                            for (int hk = 0; hk < hiChoice.Hits; hk++)
                                                ApplySingleHitToPlayer(ctx.PlayerMeta[part.Pi], ref maxB.Players[part.Pi], MonsterDiceModel.PinataPassDamage, 0, ctx.MapId, out _, out _, rMinHi, rMaxHi, assumeSurvivesRound: true);
                                        }
                                    }
                                    nextFrontier.Add(minB);
                                    nextFrontier.Add(maxB);
                                    continue;
                                }
                            }
                            nextFrontier.Add(branch);
                        }
                    }
                    RecordStochasticWorldProb(acc, worldActorHitProb);
                }
            }
        }

        internal static List<(int Hits, HashSet<int> Tiles)> BuildSortedPinataHitCountBuckets(
            Dictionary<int, int> stepTileCounts,
            HashSet<int> existingFeasible,
            bool isBornUnk,
            IReadOnlyList<int> knownBornTiles,
            BoardGraph board)
        {
            var tilesByHitCount = new Dictionary<int, HashSet<int>>();
            void ObserveCandidateTile(int tid)
            {
                int cnt = stepTileCounts != null && stepTileCounts.TryGetValue(tid, out int vc) ? vc : 0;
                if (!tilesByHitCount.TryGetValue(cnt, out var bucketSet))
                {
                    bucketSet = new HashSet<int>();
                    tilesByHitCount[cnt] = bucketSet;
                }
                bucketSet.Add(tid);
            }

            if (existingFeasible != null && existingFeasible.Count > 0)
            {
                foreach (int tid in existingFeasible) ObserveCandidateTile(tid);
            }
            else if (isBornUnk && knownBornTiles != null && knownBornTiles.Count > 0)
            {
                for (int bi = 0; bi < knownBornTiles.Count; bi++) ObserveCandidateTile(knownBornTiles[bi]);
            }
            else if (board != null)
            {
                foreach (var bNode in board.ActiveNodes()) ObserveCandidateTile(bNode.Id);
            }

            var buckets = new List<(int Hits, HashSet<int> Tiles)>(tilesByHitCount.Count);
            foreach (var kv in tilesByHitCount)
                buckets.Add((kv.Key, kv.Value));
            if (buckets.Count > 1)
                buckets.Sort((a, b) => a.Hits.CompareTo(b.Hits));
            return buckets;
        }

        // A missed placement can consume a shield or change the next highest-HP
        // victim even when the actor is out of range. Keep discrete pass counts on
        // the overflow histories. These are bounds, not sampled probabilities.
        private static void IncludePinataTeammateOutcomes(
            DirectDamageSimulationContext ctx, MonsterState monster, DirectDamageHistory source,
            List<DirectDamageHistory> output, int start)
        {
            var visits = new Dictionary<int, int>();
            int forced = MonsterPathEngine.GetForcedFirstExit(ctx.Board, monster);
            var seen = new HashSet<(int First, int From, int Tile, int Step)>();
            void Walk(int from, int tile, int first, int step)
            {
                if (step == 4) return;
                foreach (int next in ctx.Board.GetValidNeighbors(tile))
                {
                    if (step == 0 && forced >= 0 && next != forced) continue;
                    if (next == from && !monster.IsTaunted) continue;
                    int initial = step == 0 ? next : first;
                    if (!seen.Add((initial, tile, next, step))) continue;
                    // With no self-loops a four-step walk visits a tile at most twice.
                    int count = (step > 0 && next == initial) || monster.IsTaunted ? 2 : 1;
                    if (!visits.TryGetValue(next, out int old) || old < count) visits[next] = count;
                    Walk(tile, next, initial, step + 1);
                }
            }
            Walk(-1, monster.CurrentLandId, -1, 0);
            for (int pi = 1; pi < source.Players.Length; pi++)
            {
                var ps = source.Players[pi];
                if (!ps.CanBeAlive || !ctx.PlayerMeta[pi].IsSkillTargetable) continue;
                var allowed = ps.HasPositionUnknown ? ps.FeasibleUnknownTiles : new HashSet<int> { ps.EffectiveLandId };
                var buckets = BuildSortedPinataHitCountBuckets(visits, allowed, ps.BornUnknown && !ps.UnknownCurrentTile,
                    ctx.KnownBornTiles, ctx.Board);
                var once = new HashSet<int>();
                var twice = new HashSet<int>();
                foreach (var bucket in buckets)
                {
                    if (bucket.Hits >= 1) once.UnionWith(bucket.Tiles);
                    if (bucket.Hits >= 2) twice.UnionWith(bucket.Tiles);
                }
                if (once.Count == 0) continue;
                int end = output.Count;
                int fork = ++ctx.NextEpistemicForkId;
                int maxHits = twice.Count == 0 ? 1 : 2;
                for (int i = start; i < end; i++)
                {
                    var miss = output[i];
                    var path = miss.EpistemicPath;
                    miss.ProbabilityWeight /= maxHits + 1;
                    miss.EpistemicPath = AppendEpistemicStep(path, fork, 0);
                    for (int hits = 1; hits <= maxHits; hits++)
                    {
                        var hit = miss.Clone();
                        hit.EpistemicPath = AppendEpistemicStep(path, fork, hits);
                        if (ps.HasPositionUnknown) hit.Players[pi].FeasibleUnknownTiles = hits == 1 ? once : twice;
                        ResolvePartner306ReduceBounds(ctx, hit, pi, out int rMin, out int rMax);
                        for (int pass = 0; pass < hits; pass++)
                            ApplySingleHitToPlayer(ctx.PlayerMeta[pi], ref hit.Players[pi],
                                MonsterDiceModel.PinataPassDamage, 0, ctx.MapId, out _, out _, rMin, rMax);
                        output.Add(hit);
                    }
                }
                if (output.Count - start > DirectDamageSimulationContext.MaxFrontierHistories)
                {
                    var bounded = new DirectDamageSimulationContext();
                    CompressFrontier(bounded, output.GetRange(start, output.Count - start));
                    output.RemoveRange(start, output.Count - start);
                    output.AddRange(bounded.Frontier);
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
            long singlePassMinLong = 0L;
            int afterSinglePassMaxHp = ovHit.Players[0].MaxHp;
            int totalMax = 0;
            for (int hk = 0; hk < maxPassHits; hk++)
            {
                ApplySingleHitToPlayer(ctx.PlayerMeta[0], ref ovHit.Players[0], MonsterDiceModel.PinataPassDamage, 0, ctx.MapId,
                    out int hMin, out int hMax, out long hMinLong, rMin, rMax);
                if (hk == 0)
                {
                    singlePassMin = hMin;
                    singlePassMinLong = hMinLong;
                    afterSinglePassMaxHp = ovHit.Players[0].MaxHp;
                }
                totalMax = SaturatingAdd(totalMax, hMax);
            }
            // Keep MaxHp at the 1-pass upper survival bound while MinHp reflects up to maxPassHits worst-case hits!
            if (afterSinglePassMaxHp > ovHit.Players[0].MaxHp)
                ovHit.Players[0].MaxHp = afterSinglePassMaxHp;
            ovHit.ActorCumMinDmg = SaturatingAdd(ovHit.ActorCumMinDmg, singlePassMin);
            ovHit.ActorCumMinDmgLong = SaturatingAddLong(ovHit.ActorCumMinDmgLong, singlePassMinLong);
            ovHit.ActorCumMaxDmg = SaturatingAdd(ovHit.ActorCumMaxDmg, totalMax);
            ovHit.ActorAnyHit = true;
            ovHit.HitByCurrentMonster = true;
            acc.HasUnresolvedUpperBound = true;
            acc.AnyUncertain = true;
            // R2-H1: Widen maximum stochastic hit probability to 100% when an omitted origin/path can hit!
            RecordStochasticWorldProb(acc, 1.0);
            RecordActorHitSample(acc, minDistFromSource, singlePassMin, totalMax, ovHit.ProbabilityWeight,
                isUncertain: true, teleportsToBorn: false, appliesAttention: false, isUncondGawu: false,
                isPassThrough: true, fromUncertainHistory: true, minDLong: singlePassMinLong);
            if (string.IsNullOrEmpty(acc.ConditionNote)) acc.ConditionNote = "4步路过伤害(预算保守上界)";
            nextFrontier.Add(ovHit);
        }

        private static void PartitionUnknownPlayerTilesByRange(
            DirectDamageSimulationContext ctx,
            MonsterState monster,
            DirectDamagePlayerSim ps,
            out HashSet<int> inRangeTiles,
            out HashSet<int> outOfRangeTiles)
        {
            inRangeTiles = null;
            outOfRangeTiles = null;
            if (ctx == null || ctx.Board == null || monster == null ||
                monster.CurrentLandId < 0 || !ctx.Board.Contains(monster.CurrentLandId))
                return;
            int h = monster.HeroId;
            if (h == MonsterDiceModel.HeroIdPirateBoss_1004 ||
                h == MonsterDiceModel.HeroIdOmen_1038 ||
                h == MonsterDiceModel.HeroIdChaos_1039)
                return;

            var inSet = new HashSet<int>();
            var outSet = new HashSet<int>();
            int boundedRange = GetBoundedHeroRange(h);
            var forwardDists = LandingThreatSkillSimulator.ComputeDirectedForwardDistances(
                ctx.Board, monster.CurrentLandId, boundedRange >= 0 ? boundedRange : int.MaxValue);
            void Classify(int tid)
            {
                int td = forwardDists.TryGetValue(tid, out int dVal) ? dVal : int.MaxValue;
                if (MatchesHeroRange(h, td)) inSet.Add(tid);
                else outSet.Add(tid);
            }
            if (ps.FeasibleUnknownTiles != null && ps.FeasibleUnknownTiles.Count > 0)
            {
                foreach (int tid in ps.FeasibleUnknownTiles) Classify(tid);
            }
            else if (ps.BornUnknown && !ps.UnknownCurrentTile && ctx.KnownBornTiles != null && ctx.KnownBornTiles.Count > 0)
            {
                for (int bi = 0; bi < ctx.KnownBornTiles.Count; bi++) Classify(ctx.KnownBornTiles[bi]);
            }
            else
            {
                foreach (var bNode in ctx.Board.ActiveNodes()) Classify(bNode.Id);
            }
            inRangeTiles = inSet;
            outOfRangeTiles = outSet;
        }

        private static HashSet<int> FilterUnknownPlayerTilesNotStrictlyCloserToBear(
            DirectDamageSimulationContext ctx,
            int bearLandId,
            DirectDamagePlayerSim ps,
            int winnerMinDist,
            int compSlot,
            int winnerSlot)
        {
            var kept = new HashSet<int>();
            var forwardDists = LandingThreatSkillSimulator.ComputeDirectedForwardDistances(
                ctx.Board, bearLandId, MonsterDiceModel.CollectorBearRange);
            void Check(int tid)
            {
                int d = forwardDists.TryGetValue(tid, out int dVal) ? dVal : int.MaxValue;
                bool inBearRange = MatchesHeroRange(MonsterDiceModel.HeroIdCollectorBear_1073, d);
                bool strictlyBeatsWinner = inBearRange && (d < winnerMinDist || (d == winnerMinDist && compSlot < winnerSlot));
                if (!strictlyBeatsWinner) kept.Add(tid);
            }
            if (ps.FeasibleUnknownTiles != null && ps.FeasibleUnknownTiles.Count > 0)
            {
                foreach (int tid in ps.FeasibleUnknownTiles) Check(tid);
            }
            else if (ps.BornUnknown && !ps.UnknownCurrentTile && ctx.KnownBornTiles != null && ctx.KnownBornTiles.Count > 0)
            {
                for (int bi = 0; bi < ctx.KnownBornTiles.Count; bi++) Check(ctx.KnownBornTiles[bi]);
            }
            else if (ctx.Board != null)
            {
                foreach (var bNode in ctx.Board.ActiveNodes()) Check(bNode.Id);
            }
            return kept;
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
            bool useBornSet,
            HashSet<int> feasibleUnknownTiles = null)
        {
            if (board == null || fromLandId < 0 || !board.Contains(fromLandId)) return -1;
            int minD = int.MaxValue;
            int maxD = -1;
            bool anyUnreachable = false;
            var forwardDists = LandingThreatSkillSimulator.ComputeDirectedForwardDistances(board, fromLandId);
            void CheckTile(int tid)
            {
                int d = forwardDists.TryGetValue(tid, out int dVal) ? dVal : int.MaxValue;
                if (d == int.MaxValue) { anyUnreachable = true; return; }
                if (d < minD) minD = d;
                if (d > maxD) maxD = d;
            }
            if (feasibleUnknownTiles != null && feasibleUnknownTiles.Count > 0)
            {
                foreach (int tid in feasibleUnknownTiles) CheckTile(tid);
            }
            else if (useBornSet && knownBornTiles != null && knownBornTiles.Count > 0)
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
                        useBornSet: ps.BornUnknown && !ps.UnknownCurrentTile,
                        feasibleUnknownTiles: ps.FeasibleUnknownTiles);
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
                int boundedRange = GetBoundedHeroRange(h);
                var forwardDists = LandingThreatSkillSimulator.ComputeDirectedForwardDistances(
                    board, monster.CurrentLandId, boundedRange >= 0 ? boundedRange : int.MaxValue);
                void ObserveTile(int tid)
                {
                    anyTile = true;
                    int d = forwardDists.TryGetValue(tid, out int dVal) ? dVal : int.MaxValue;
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
                if (ps.FeasibleUnknownTiles != null && ps.FeasibleUnknownTiles.Count > 0)
                {
                    foreach (int tid in ps.FeasibleUnknownTiles) ObserveTile(tid);
                }
                else if (useBornSet)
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

        private static int GetBoundedHeroRange(int heroId)
        {
            switch (heroId)
            {
                case MonsterDiceModel.HeroIdHalberd_1010: return MonsterDiceModel.HalberdRange;
                case MonsterDiceModel.HeroIdFirecracker_1016: return MonsterDiceModel.FirecrackerRange;
                case MonsterDiceModel.HeroIdDreamAzusa_1026: return MonsterDiceModel.DreamDiscardRange;
                case MonsterDiceModel.HeroIdLoudmouth_1031: return MonsterDiceModel.LoudmouthRange;
                case MonsterDiceModel.HeroIdCrane_1045: return MonsterDiceModel.CraneTeleportRange;
                case MonsterDiceModel.HeroIdGawuKid_1071: return MonsterDiceModel.GawuRange;
                case MonsterDiceModel.HeroIdToyDino_1072: return MonsterDiceModel.ToyDinoRange;
                case MonsterDiceModel.HeroIdCollectorBear_1073: return MonsterDiceModel.CollectorBearRange;
                case MonsterDiceModel.HeroIdJellyDuelist_1077: return MonsterDiceModel.DuelMissileRange;
                default: return -1;
            }
        }

        private static bool MatchesHeroRange(int heroId, int dist)
        {
            if (dist < 0 || dist == int.MaxValue) return false;
            switch (heroId)
            {
                case MonsterDiceModel.HeroIdHalberd_1010: return dist <= MonsterDiceModel.HalberdRange;
                case MonsterDiceModel.HeroIdFirecracker_1016: return dist <= MonsterDiceModel.FirecrackerRange;
                case MonsterDiceModel.HeroIdJellyMage_1022: return dist > MonsterDiceModel.JellyMissileMinExclusiveRange;
                case MonsterDiceModel.HeroIdTrendyMage_1076: return dist > MonsterDiceModel.ShadowMissileMinExclusiveRange;
                case MonsterDiceModel.HeroIdDreamAzusa_1026: return dist <= MonsterDiceModel.DreamDiscardRange;
                case MonsterDiceModel.HeroIdLoudmouth_1031: return dist <= MonsterDiceModel.LoudmouthRange;
                case MonsterDiceModel.HeroIdCrane_1045: return dist <= MonsterDiceModel.CraneTeleportRange;
                case MonsterDiceModel.HeroIdGawuKid_1071: return dist <= MonsterDiceModel.GawuRange;
                case MonsterDiceModel.HeroIdToyDino_1072: return dist <= MonsterDiceModel.ToyDinoRange;
                case MonsterDiceModel.HeroIdCollectorBear_1073: return dist <= MonsterDiceModel.CollectorBearRange;
                case MonsterDiceModel.HeroIdJellyDuelist_1077: return dist <= MonsterDiceModel.DuelMissileRange;
                case MonsterDiceModel.HeroIdJellyArchmage_1078: return dist > MonsterDiceModel.TierMagicMinExclusiveRange;
                case MonsterDiceModel.HeroIdActingDean_1019: return dist > MonsterDiceModel.CriticalCounterMinExclusiveRange;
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
                case MonsterDiceModel.HeroIdTrendyMage_1076:
                    // Per-victim 【罪证】 reduction resolves inside AdvanceHighestHpSkill from CrimeMin/CrimeMax.
                    baseMin = MonsterDiceModel.ShadowMissileMinBaseDamage;
                    baseMax = MonsterDiceModel.ShadowMissileBaseDamage;
                    return;
                case MonsterDiceModel.HeroIdDreamAzusa_1026: baseMin = baseMax = MonsterDiceModel.DreamDiscardDamage; return;
                case MonsterDiceModel.HeroIdLoudmouth_1031: baseMin = baseMax = MonsterDiceModel.LoudmouthDamage; return;
                case MonsterDiceModel.HeroIdOmen_1038:
                case MonsterDiceModel.HeroIdChaos_1039: baseMin = baseMax = MonsterDiceModel.HomunculusDrainDamage; return;
                case MonsterDiceModel.HeroIdPinata_1040: baseMin = baseMax = MonsterDiceModel.PinataPassDamage; return;
                case MonsterDiceModel.HeroIdCrane_1045: baseMin = baseMax = MonsterDiceModel.CraneTeleportDamage; return;
                case MonsterDiceModel.HeroIdGawuKid_1071: baseMin = baseMax = MonsterDiceModel.GawuDamage; return;
                case MonsterDiceModel.HeroIdToyDino_1072: baseMin = baseMax = MonsterDiceModel.ToyDinoDamage; return;
                case MonsterDiceModel.HeroIdCollectorBear_1073: baseMin = baseMax = MonsterDiceModel.CollectorBearDamage; return;
                case MonsterDiceModel.HeroIdJellyDuelist_1077: baseMin = baseMax = MonsterDiceModel.DuelMissileDamage; return;
                case MonsterDiceModel.HeroIdJellyArchmage_1078: baseMin = MonsterDiceModel.TierMagicSummonDamage; baseMax = MonsterDiceModel.TierMagicSummonDamage + MonsterDiceModel.TierMagicLightningDamage + MonsterDiceModel.TierMagicExileDamage; return;
                case MonsterDiceModel.HeroIdActingDean_1019: baseMin = baseMax = MonsterDiceModel.CriticalCounterDamage; return;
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
                case MonsterDiceModel.HeroIdTrendyMage_1076: return baseUncertain ? "6格外最高血(罪证待确认)" : "6格外最高血(罪证减伤)";
                case MonsterDiceModel.HeroIdDreamAzusa_1026: return isUncertain ? "5格内手牌数待确认(<4伤)" : "5格内手牌<4";
                case MonsterDiceModel.HeroIdLoudmouth_1031: return "4格内全体";
                case MonsterDiceModel.HeroIdOmen_1038: return isUncertain ? "难度/冷却/改造待确认" : "全局改造目标";
                case MonsterDiceModel.HeroIdChaos_1039: return isUncertain ? "冷却/改造待确认" : "全局改造目标";
                case MonsterDiceModel.HeroIdCrane_1045: return isUncertain ? "难度/冷却待确认·3格内传送" : "3格内传送至出生点";
                case MonsterDiceModel.HeroIdToyDino_1072: return "2格内全体";
                case MonsterDiceModel.HeroIdJellyDuelist_1077: return isUncertain ? "冷却待确认·6格内最近+问题学生远程挑战" : "6格内最近(+问题学生远程挑战)";
                case MonsterDiceModel.HeroIdJellyArchmage_1078: return isUncertain ? "位阶魔法(强化层数/目标待确认)" : "位阶魔法";
                case MonsterDiceModel.HeroIdActingDean_1019: return isUncertain ? "临界反击(<50%回合末·位置/血量待确认)" : "临界反击(<50%回合末·5格外4格闪电链)";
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
                else if (m.HeroId == MonsterDiceModel.HeroIdActingDean_1019)
                {
                    skillId = MonsterDiceModel.SkillIdCriticalCounter_101912;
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
                var forwardDists = LandingThreatSkillSimulator.ComputeDirectedForwardDistances(board, pinata.CurrentLandId);
                for (int i = 0; i < allNodes.Count; i++)
                {
                    int d = forwardDists.TryGetValue(allNodes[i], out int dVal) ? dVal : int.MaxValue;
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
            bool fromUncertainHistory = false,
            long minDLong = -1L)
        {
            bool firstHit = !acc.AnyHit;
            acc.AnyHit = true;
            if (isUncertain) acc.AnyUncertain = true;
            if (fromUncertainHistory) acc.AnyHitFromUncertainHistory = true;
            if (teleportsToBorn) acc.TeleportsToBorn = true;
            else acc.AnyNonTeleportLeaf = true;
            if (appliesAttention) acc.AppliesAttentionMark = true;
            if (isUncondGawu) acc.IsUnconditionalLowHpGawu = true;
            if (isPassThrough) acc.IsPassThrough = true;
            if (dist >= 0 && dist < acc.MinDist) acc.MinDist = dist;
            if (firstHit || minD < acc.MinDmgWhenHit) acc.MinDmgWhenHit = minD;
            long effMinLong = minDLong >= 0L ? minDLong : (minD > 0 ? (long)minD : 0L);
            if (firstHit || effMinLong < acc.MinDmgWhenHitLong) acc.MinDmgWhenHitLong = effMinLong;
            if (maxD > acc.MaxDmgWhenHit) acc.MaxDmgWhenHit = maxD;
            acc.HitProbMass += probWeight;
        }

        private sealed class EpistemicPathComparer : IEqualityComparer<EpistemicStep[]>
        {
            public static readonly EpistemicPathComparer Instance = new EpistemicPathComparer();

            public bool Equals(EpistemicStep[] x, EpistemicStep[] y)
            {
                return EpistemicPathEquals(x, y);
            }

            public int GetHashCode(EpistemicStep[] obj)
            {
                if (obj == null || obj.Length == 0) return 0;
                unchecked
                {
                    int h = 17;
                    for (int i = 0; i < obj.Length; i++)
                    {
                        h = h * 31 + obj[i].ForkId;
                        h = h * 31 + obj[i].ChoiceId;
                    }
                    return h;
                }
            }
        }

        private readonly struct EpistemicForkKey : IEquatable<EpistemicForkKey>
        {
            public readonly EpistemicStep[] ParentPath;
            public readonly int ForkId;

            public EpistemicForkKey(EpistemicStep[] parentPath, int forkId)
            {
                ParentPath = parentPath;
                ForkId = forkId;
            }

            public bool Equals(EpistemicForkKey other)
            {
                return ForkId == other.ForkId && EpistemicPathEquals(ParentPath, other.ParentPath);
            }

            public override bool Equals(object obj) => obj is EpistemicForkKey o && Equals(o);

            public override int GetHashCode()
            {
                unchecked
                {
                    return (EpistemicPathComparer.Instance.GetHashCode(ParentPath) * 397) ^ ForkId;
                }
            }
        }

        private readonly struct EpistemicNodeAccum
        {
            public readonly double MinNum;
            public readonly double MaxNum;
            public readonly double MinDenom;
            public readonly double MaxDenom;

            public EpistemicNodeAccum(double minNum, double maxNum, double minDenom, double maxDenom)
            {
                MinNum = minNum;
                MaxNum = maxNum;
                MinDenom = minDenom;
                MaxDenom = maxDenom;
            }
        }

        /// <summary>
        /// Re-review #8 (Medium #2): Exact bottom-up credal tree reduction over interleaved stochastic outcomes
        /// (<c>StochasticProb</c>) and epistemic forks (<c>EpistemicPath</c>). Summing true stochastic siblings that
        /// share an exact <c>EpistemicPath</c> and taking min/max across choices at each epistemic fork preserves
        /// exact known route probabilities across arbitrary interleaving (e.g. Piñata -&gt; Guard -&gt; Piñata -&gt; Guard
        /// and uncertain-alive Piñata branches above the finite-HP expansion cap).
        /// </summary>
        private static int SaturatingAdd(int a, int b)
        {
            long sum = (long)a + b;
            if (sum >= int.MaxValue) return int.MaxValue;
            if (sum <= 0L) return 0;
            return (int)sum;
        }

        private static long SaturatingAddLong(long a, long b)
        {
            if (b <= 0L) return a > 0L ? a : 0L;
            long baseVal = a > 0L ? a : 0L;
            return baseVal > long.MaxValue - b ? long.MaxValue : baseVal + b;
        }

        private static void ReduceEpistemicTree(
            List<DirectDamageHistory> frontier,
            bool isHitMode,
            bool actorCombatOnly,
            out double minProb,
            out double maxProb,
            out bool allExact,
            out bool hasAnySample,
            bool jointAliveAndCombat = false,
            bool isExpectedAttacksMode = false)
        {
            minProb = isExpectedAttacksMode ? 0.0 : 1.0;
            maxProb = 0.0;
            allExact = true;
            hasAnySample = false;
            if (frontier == null || frontier.Count == 0) return;

            var emptyPath = Array.Empty<EpistemicStep>();
            var nodes = new Dictionary<EpistemicStep[], EpistemicNodeAccum>(frontier.Count, EpistemicPathComparer.Instance);
            int maxDepth = 0;

            for (int hi = 0; hi < frontier.Count; hi++)
            {
                var h = frontier[hi];
                if (!isHitMode && !isExpectedAttacksMode && actorCombatOnly && !jointAliveAndCombat && !h.ActorCombatPossible) continue;
                double s = h.StochasticProb > 0.0 ? h.StochasticProb : 0.0;
                if (s <= 0.0) continue;
                hasAnySample = true;

                double lo;
                double hiVal;
                if (isExpectedAttacksMode)
                {
                    lo = h.ActorCumExpectedAttacksMin;
                    hiVal = h.ActorCumExpectedAttacksMax;
                }
                else if (isHitMode)
                {
                    lo = h.HitByCurrentMonster ? 1.0 : 0.0;
                    hiVal = lo;
                }
                else if (jointAliveAndCombat)
                {
                    var aps = h.Players[0];
                    lo = (h.ActorCombatPossible && aps.IsGuaranteedAlive) ? 1.0 : 0.0;
                    hiVal = (h.ActorCombatPossible && !aps.IsGuaranteedDead) ? 1.0 : 0.0;
                }
                else
                {
                    var aps = h.Players[0];
                    lo = aps.IsGuaranteedAlive ? 1.0 : 0.0;
                    hiVal = !aps.IsGuaranteedDead ? 1.0 : 0.0;
                }

                var path = (h.EpistemicPath != null && h.EpistemicPath.Length > 0) ? h.EpistemicPath : emptyPath;
                if (path.Length > maxDepth) maxDepth = path.Length;
                if (nodes.TryGetValue(path, out var cur))
                {
                    nodes[path] = new EpistemicNodeAccum(
                        cur.MinNum + s * lo,
                        cur.MaxNum + s * hiVal,
                        cur.MinDenom + s,
                        cur.MaxDenom + s);
                }
                else
                {
                    nodes[path] = new EpistemicNodeAccum(s * lo, s * hiVal, s, s);
                }
            }
            if (!hasAnySample) return;

            for (int depth = maxDepth; depth >= 1; depth--)
            {
                var levelKeys = new List<EpistemicStep[]>();
                foreach (var kv in nodes)
                {
                    if (kv.Key.Length == depth) levelKeys.Add(kv.Key);
                }
                if (levelKeys.Count == 0) continue;

                var groups = new Dictionary<EpistemicForkKey, List<EpistemicNodeAccum>>(levelKeys.Count);
                for (int ki = 0; ki < levelKeys.Count; ki++)
                {
                    var path = levelKeys[ki];
                    var acc = nodes[path];
                    nodes.Remove(path);

                    EpistemicStep[] parentPath;
                    if (depth == 1)
                    {
                        parentPath = emptyPath;
                    }
                    else
                    {
                        parentPath = new EpistemicStep[depth - 1];
                        Array.Copy(path, parentPath, depth - 1);
                    }
                    var gKey = new EpistemicForkKey(parentPath, path[depth - 1].ForkId);
                    if (!groups.TryGetValue(gKey, out var list))
                    {
                        list = new List<EpistemicNodeAccum>(4);
                        groups[gKey] = list;
                    }
                    list.Add(acc);
                }

                foreach (var gkv in groups)
                {
                    var list = gkv.Value;
                    double minMinDen = double.MaxValue, maxMinDen = 0.0;
                    double minMaxDen = double.MaxValue, maxMaxDen = 0.0;
                    for (int ci = 0; ci < list.Count; ci++)
                    {
                        var c = list[ci];
                        if (c.MinDenom < minMinDen) minMinDen = c.MinDenom;
                        if (c.MinDenom > maxMinDen) maxMinDen = c.MinDenom;
                        if (c.MaxDenom < minMaxDen) minMaxDen = c.MaxDenom;
                        if (c.MaxDenom > maxMaxDen) maxMaxDen = c.MaxDenom;
                    }

                    double gMinNum;
                    double gMaxNum;
                    double gMinDen;
                    double gMaxDen;
                    bool sameDenom = (maxMinDen - minMinDen <= 1e-12) && (maxMaxDen - minMaxDen <= 1e-12);
                    if (sameDenom)
                    {
                        gMinNum = double.MaxValue;
                        gMaxNum = 0.0;
                        for (int ci = 0; ci < list.Count; ci++)
                        {
                            var c = list[ci];
                            if (c.MinNum < gMinNum) gMinNum = c.MinNum;
                            if (c.MaxNum > gMaxNum) gMaxNum = c.MaxNum;
                        }
                        gMinDen = minMinDen;
                        gMaxDen = maxMaxDen;
                    }
                    else
                    {
                        double minFrac = 1.0;
                        double maxFrac = 0.0;
                        for (int ci = 0; ci < list.Count; ci++)
                        {
                            var c = list[ci];
                            double fLo = c.MinDenom > 1e-15 ? Math.Max(0.0, Math.Min(1.0, c.MinNum / c.MinDenom)) : 0.0;
                            double fHi = c.MaxDenom > 1e-15 ? Math.Max(0.0, Math.Min(1.0, c.MaxNum / c.MaxDenom)) : 0.0;
                            if (fLo < minFrac) minFrac = fLo;
                            if (fHi > maxFrac) maxFrac = fHi;
                        }
                        gMinDen = minFrac < 1.0 - 1e-12 ? maxMinDen : minMinDen;
                        gMinNum = minFrac * gMinDen;
                        gMaxDen = maxFrac > 1e-12 ? maxMaxDen : minMaxDen;
                        gMaxNum = maxFrac * gMaxDen;
                    }

                    var pPath = gkv.Key.ParentPath;
                    if (nodes.TryGetValue(pPath, out var existing))
                    {
                        nodes[pPath] = new EpistemicNodeAccum(
                            existing.MinNum + gMinNum,
                            existing.MaxNum + gMaxNum,
                            existing.MinDenom + gMinDen,
                            existing.MaxDenom + gMaxDen);
                    }
                    else
                    {
                        nodes[pPath] = new EpistemicNodeAccum(gMinNum, gMaxNum, gMinDen, gMaxDen);
                    }
                }
            }

            if (!nodes.TryGetValue(emptyPath, out var root))
            {
                hasAnySample = false;
                return;
            }
            if (isExpectedAttacksMode)
            {
                minProb = root.MinDenom > 1e-15 ? Math.Max(0.0, root.MinNum / root.MinDenom) : 0.0;
                maxProb = root.MaxDenom > 1e-15 ? Math.Max(minProb, root.MaxNum / root.MaxDenom) : minProb;
            }
            else
            {
                minProb = root.MinDenom > 1e-15 ? Math.Max(0.0, Math.Min(1.0, root.MinNum / root.MinDenom)) : 0.0;
                maxProb = root.MaxDenom > 1e-15 ? Math.Max(minProb, Math.Min(1.0, root.MaxNum / root.MaxDenom)) : minProb;
            }
            allExact = (maxProb - minProb) <= 1e-12;
        }

        private readonly struct EpistemicBoundsAccum
        {
            public readonly double MinNum;
            public readonly double MaxNum;
            public readonly double MinDenom;
            public readonly double MaxDenom;
            public readonly bool MinPos;
            public readonly bool MaxPos;
            public readonly bool MinExact;
            public readonly bool MaxExact;

            public EpistemicBoundsAccum(
                double minNum, double maxNum, double minDenom, double maxDenom,
                bool minPos, bool maxPos, bool minExact, bool maxExact)
            {
                MinNum = minNum;
                MaxNum = maxNum;
                MinDenom = minDenom;
                MaxDenom = maxDenom;
                MinPos = minPos;
                MaxPos = maxPos;
                MinExact = minExact;
                MaxExact = maxExact;
            }
        }

        private static bool ReduceEpistemicValueBounds(
            IReadOnlyList<DirectDamageHistory> frontier,
            Func<DirectDamageHistory, (double Lo, double Hi, bool LoPos, bool HiPos, bool LoExact, bool HiExact)> leafEval,
            out double minProb,
            out double maxProb,
            out bool minPos,
            out bool maxPos,
            out bool minExact,
            out bool maxExact)
        {
            minProb = 0.0;
            maxProb = 0.0;
            minPos = false;
            maxPos = false;
            minExact = false;
            maxExact = false;
            if (frontier == null || frontier.Count == 0 || leafEval == null) return false;

            var emptyPath = Array.Empty<EpistemicStep>();
            var nodes = new Dictionary<EpistemicStep[], EpistemicBoundsAccum>(frontier.Count, EpistemicPathComparer.Instance);
            int maxDepth = 0;
            bool hasAnySample = false;

            for (int hi = 0; hi < frontier.Count; hi++)
            {
                var h = frontier[hi];
                double s = h.StochasticProb > 0.0 ? h.StochasticProb : 0.0;
                if (s <= 0.0) continue;
                hasAnySample = true;
                var leaf = leafEval(h);
                double lo = Math.Max(0.0, Math.Min(1.0, leaf.Lo));
                double hiVal = Math.Max(lo, Math.Min(1.0, leaf.Hi));

                var path = (h.EpistemicPath != null && h.EpistemicPath.Length > 0) ? h.EpistemicPath : emptyPath;
                if (path.Length > maxDepth) maxDepth = path.Length;
                if (nodes.TryGetValue(path, out var cur))
                {
                    nodes[path] = new EpistemicBoundsAccum(
                        cur.MinNum + s * lo,
                        cur.MaxNum + s * hiVal,
                        cur.MinDenom + s,
                        cur.MaxDenom + s,
                        cur.MinPos || leaf.LoPos,
                        cur.MaxPos || leaf.HiPos,
                        cur.MinExact && leaf.LoExact,
                        cur.MaxExact && leaf.HiExact);
                }
                else
                {
                    nodes[path] = new EpistemicBoundsAccum(
                        s * lo, s * hiVal, s, s,
                        leaf.LoPos, leaf.HiPos, leaf.LoExact, leaf.HiExact);
                }
            }
            if (!hasAnySample) return false;

            for (int depth = maxDepth; depth >= 1; depth--)
            {
                var levelKeys = new List<EpistemicStep[]>();
                foreach (var kv in nodes)
                {
                    if (kv.Key.Length == depth) levelKeys.Add(kv.Key);
                }
                if (levelKeys.Count == 0) continue;

                var groups = new Dictionary<EpistemicForkKey, List<EpistemicBoundsAccum>>(levelKeys.Count);
                for (int ki = 0; ki < levelKeys.Count; ki++)
                {
                    var path = levelKeys[ki];
                    var acc = nodes[path];
                    nodes.Remove(path);

                    EpistemicStep[] parentPath;
                    if (depth == 1)
                    {
                        parentPath = emptyPath;
                    }
                    else
                    {
                        parentPath = new EpistemicStep[depth - 1];
                        Array.Copy(path, parentPath, depth - 1);
                    }
                    var gKey = new EpistemicForkKey(parentPath, path[depth - 1].ForkId);
                    if (!groups.TryGetValue(gKey, out var list))
                    {
                        list = new List<EpistemicBoundsAccum>(4);
                        groups[gKey] = list;
                    }
                    list.Add(acc);
                }

                foreach (var gkv in groups)
                {
                    var list = gkv.Value;
                    double minMinDen = double.MaxValue, maxMinDen = 0.0;
                    double minMaxDen = double.MaxValue, maxMaxDen = 0.0;
                    bool gMinPos = true, gMaxPos = false, gMinExact = true, gMaxExact = false;
                    for (int ci = 0; ci < list.Count; ci++)
                    {
                        var c = list[ci];
                        if (c.MinDenom < minMinDen) minMinDen = c.MinDenom;
                        if (c.MinDenom > maxMinDen) maxMinDen = c.MinDenom;
                        if (c.MaxDenom < minMaxDen) minMaxDen = c.MaxDenom;
                        if (c.MaxDenom > maxMaxDen) maxMaxDen = c.MaxDenom;
                        gMinPos &= c.MinPos;
                        gMaxPos |= c.MaxPos;
                        gMinExact &= c.MinExact;
                        gMaxExact |= c.MaxExact;
                    }

                    double gMinNum, gMaxNum, gMinDen, gMaxDen;
                    bool sameDenom = (maxMinDen - minMinDen <= 1e-12) && (maxMaxDen - minMaxDen <= 1e-12);
                    if (sameDenom)
                    {
                        gMinNum = double.MaxValue;
                        gMaxNum = 0.0;
                        for (int ci = 0; ci < list.Count; ci++)
                        {
                            var c = list[ci];
                            if (c.MinNum < gMinNum) gMinNum = c.MinNum;
                            if (c.MaxNum > gMaxNum) gMaxNum = c.MaxNum;
                        }
                        gMinDen = minMinDen;
                        gMaxDen = maxMaxDen;
                    }
                    else
                    {
                        double minFrac = 1.0;
                        double maxFrac = 0.0;
                        for (int ci = 0; ci < list.Count; ci++)
                        {
                            var c = list[ci];
                            double fLo = c.MinDenom > 1e-15 ? Math.Max(0.0, Math.Min(1.0, c.MinNum / c.MinDenom)) : 0.0;
                            double fHi = c.MaxDenom > 1e-15 ? Math.Max(0.0, Math.Min(1.0, c.MaxNum / c.MaxDenom)) : 0.0;
                            if (fLo < minFrac) minFrac = fLo;
                            if (fHi > maxFrac) maxFrac = fHi;
                        }
                        gMinDen = minFrac < 1.0 - 1e-12 ? maxMinDen : minMinDen;
                        gMinNum = minFrac * gMinDen;
                        gMaxDen = maxFrac > 1e-12 ? maxMaxDen : minMaxDen;
                        gMaxNum = maxFrac * gMaxDen;
                    }

                    var pPath = gkv.Key.ParentPath;
                    if (nodes.TryGetValue(pPath, out var existing))
                    {
                        nodes[pPath] = new EpistemicBoundsAccum(
                            existing.MinNum + gMinNum,
                            existing.MaxNum + gMaxNum,
                            existing.MinDenom + gMinDen,
                            existing.MaxDenom + gMaxDen,
                            existing.MinPos || gMinPos,
                            existing.MaxPos || gMaxPos,
                            existing.MinExact && gMinExact,
                            existing.MaxExact && gMaxExact);
                    }
                    else
                    {
                        nodes[pPath] = new EpistemicBoundsAccum(
                            gMinNum, gMaxNum, gMinDen, gMaxDen,
                            gMinPos, gMaxPos, gMinExact, gMaxExact);
                    }
                }
            }

            if (!nodes.TryGetValue(emptyPath, out var root))
                return false;
            minProb = root.MinDenom > 1e-15 ? Math.Max(0.0, Math.Min(1.0, root.MinNum / root.MinDenom)) : 0.0;
            maxProb = root.MaxDenom > 1e-15 ? Math.Max(minProb, Math.Min(1.0, root.MaxNum / root.MaxDenom)) : minProb;
            minPos = root.MinPos || minProb > 0.0;
            maxPos = root.MaxPos || maxProb > 0.0;
            minExact = root.MinExact && minProb >= 1.0 - 1e-12;
            maxExact = root.MaxExact && maxProb >= 1.0 - 1e-12;
            return true;
        }

        internal static bool ComputeWorldGroupedAnyMovementHitBounds(
            DirectDamageSimulationContext ctx,
            out double minHitProb,
            out double maxHitProb,
            out bool minPos,
            out bool maxPos,
            out bool minExact,
            out bool maxExact)
        {
            minHitProb = 0.0;
            maxHitProb = 0.0;
            minPos = false;
            maxPos = false;
            minExact = false;
            maxExact = false;
            if (ctx == null || ctx.Frontier == null || ctx.Frontier.Count == 0 || ctx.FrontierOverflowUnresolved)
                return false;
            return ReduceEpistemicValueBounds(
                ctx.Frontier,
                h => (
                    h.ActorMovementHitProbMin,
                    h.ActorMovementHitProbMax,
                    h.ActorMovementHitMinPos,
                    h.ActorMovementHitMaxPos,
                    h.ActorMovementHitMinExact,
                    h.ActorMovementHitMaxExact),
                out minHitProb, out maxHitProb, out minPos, out maxPos, out minExact, out maxExact);
        }

        internal static bool ComputeWorldGroupedCrimeMaskBounds(
            IReadOnlyList<DirectDamageHistory> frontier,
            int[] ddIdxByBit,
            uint origCrimeMask,
            Func<uint, (double MinP, double MaxP, bool MinPos, bool MaxPos, bool MinExact, bool MaxExact)> evalMask,
            out double minProb,
            out double maxProb,
            out bool minPos,
            out bool maxPos,
            out bool minExact,
            out bool maxExact,
            out Dictionary<uint, double> exactSingleWorldMaskWeights,
            bool conservative = false,
            bool routeByMarks = false)
        {
            minProb = 0.0;
            maxProb = 0.0;
            minPos = false;
            maxPos = false;
            minExact = false;
            maxExact = false;
            exactSingleWorldMaskWeights = null;
            if (frontier == null || frontier.Count == 0 || ddIdxByBit == null || evalMask == null)
                return false;

            bool singleWorldExact = true;
            double totalExactStochastic = 0.0;
            var rawWeights = new Dictionary<uint, double>(4);

            (double Lo, double Hi, bool LoPos, bool HiPos, bool LoExact, bool HiExact) EvaluateHistory(DirectDamageHistory h)
            {
                if (h.EpistemicPath != null && h.EpistemicPath.Length > 0) singleWorldExact = false;
                uint fixedPosMask = 0u;
                int ambigCount = 0;
                int[] ambigBits = null;
                int pCount = Math.Min(ddIdxByBit.Length, 8);
                for (int bit = 0; bit < pCount; bit++)
                {
                    int ddIdx = ddIdxByBit[bit];
                    if (ddIdx < 0 || ddIdx >= h.Players.Length)
                    {
                        if ((origCrimeMask & (1u << bit)) != 0u) fixedPosMask |= (1u << bit);
                        continue;
                    }
                    var dps = h.Players[ddIdx];
                    if (!dps.CanBeAlive) continue;
                    if (!routeByMarks && !dps.CrimeMutated)
                    {
                        if ((origCrimeMask & (1u << bit)) != 0u) fixedPosMask |= (1u << bit);
                        continue;
                    }
                    bool canZ = routeByMarks ? !dps.MustHaveProblemStudent : dps.CrimeMin <= 0;
                    // Officers remove existing marks. Only the outer inventory split can add one.
                    bool canP = routeByMarks ? dps.CanHaveProblemStudent && (origCrimeMask & (1u << bit)) != 0u : dps.CrimeMax > 0;
                    if (canP && !canZ)
                    {
                        fixedPosMask |= (1u << bit);
                    }
                    else if (canP && canZ)
                    {
                        ambigBits ??= new int[8];
                        ambigBits[ambigCount++] = bit;
                    }
                }

                if (ambigCount == 0)
                {
                    var r = evalMask(fixedPosMask);
                    if (singleWorldExact && h.StochasticProb > 0.0)
                    {
                        totalExactStochastic += h.StochasticProb;
                        rawWeights[fixedPosMask] = (rawWeights.TryGetValue(fixedPosMask, out double curW) ? curW : 0.0) + h.StochasticProb;
                    }
                    return (r.MinP, r.MaxP, r.MinPos, r.MaxPos, r.MinExact, r.MaxExact);
                }

                singleWorldExact = false;
                int comb = 1 << ambigCount;
                double loP = 1.0, hiP = 0.0;
                bool loPos = true, hiPos = false, loExact = true, hiExact = false;
                for (int cm = 0; cm < comb; cm++)
                {
                    uint m = fixedPosMask;
                    for (int ai = 0; ai < ambigCount; ai++)
                        if ((cm & (1 << ai)) != 0) m |= (1u << ambigBits[ai]);
                    var r = evalMask(m);
                    if (r.MinP < loP) loP = r.MinP;
                    if (r.MaxP > hiP) hiP = r.MaxP;
                    loPos &= r.MinPos;
                    hiPos |= r.MaxPos;
                    loExact &= r.MinExact;
                    hiExact |= r.MaxExact;
                }
                return (loP, hiP, loPos, hiPos, loExact, hiExact);
            }

            // After compression stochastic weights are no longer exact. Take
            // extrema across feasible histories, never their Cartesian product.
            if (conservative)
            {
                minProb = 1.0;
                minPos = true;
                for (int i = 0; i < frontier.Count; i++)
                {
                    var r = EvaluateHistory(frontier[i]);
                    minProb = Math.Min(minProb, r.Lo);
                    maxProb = Math.Max(maxProb, r.Hi);
                    minPos &= r.LoPos;
                    maxPos |= r.HiPos;
                }
                return true;
            }
            bool ok = ReduceEpistemicValueBounds(frontier, EvaluateHistory,
                out minProb, out maxProb, out minPos, out maxPos, out minExact, out maxExact);

            if (ok && singleWorldExact && totalExactStochastic > 1e-15 && rawWeights.Count > 0)
            {
                exactSingleWorldMaskWeights = new Dictionary<uint, double>(rawWeights.Count);
                foreach (var kv in rawWeights)
                    exactSingleWorldMaskWeights[kv.Key] = kv.Value / totalExactStochastic;
            }
            return ok;
        }

        internal static bool ComputeWorldGroupedExpectedAttacksBounds(
            DirectDamageSimulationContext ctx,
            out double minExp,
            out double maxExp)
        {
            minExp = 0.0;
            maxExp = 0.0;
            if (ctx == null || ctx.Frontier == null || ctx.Frontier.Count == 0 || ctx.FrontierOverflowUnresolved)
                return false;
            ReduceEpistemicTree(ctx.Frontier, isHitMode: false, actorCombatOnly: false,
                out minExp, out maxExp, out _, out bool hasSample, jointAliveAndCombat: false, isExpectedAttacksMode: true);
            return hasSample;
        }

        private static void ComputeWorldGroupedHitBounds(
            List<DirectDamageHistory> frontier,
            out double minHitProb,
            out double maxHitProb,
            out bool allExact,
            out bool hasAnySample)
        {
            ReduceEpistemicTree(frontier, isHitMode: true, actorCombatOnly: false,
                out minHitProb, out maxHitProb, out allExact, out hasAnySample);
        }

        private static void ComputeWorldGroupedAliveBounds(
            List<DirectDamageHistory> frontier,
            bool actorCombatOnly,
            out double minAliveProb,
            out double maxAliveProb,
            out bool hasAnySample)
        {
            ReduceEpistemicTree(frontier, isHitMode: false, actorCombatOnly: actorCombatOnly,
                out minAliveProb, out maxAliveProb, out _, out hasAnySample);
        }

        internal static double ComputeMinAliveAndHadCombatProbability(DirectDamageSimulationContext ctx)
        {
            if (ctx == null || ctx.Frontier == null || ctx.Frontier.Count == 0 || ctx.PlayerMeta == null || ctx.PlayerMeta.Length == 0)
                return 0.0;
            if (ctx.FrontierOverflowUnresolved)
            {
                bool anyDead = false;
                for (int hi = 0; hi < ctx.Frontier.Count; hi++)
                {
                    var aps = ctx.Frontier[hi].Players[0];
                    if (aps.PossibleDead || aps.MinHp <= 0) { anyDead = true; break; }
                }
                if (anyDead) return 0.0;
            }
            ReduceEpistemicTree(ctx.Frontier, isHitMode: false, actorCombatOnly: false,
                out double minJoint, out _, out _, out bool hasSample, jointAliveAndCombat: true);
            return hasSample ? minJoint : 0.0;
        }

        private static DirectDamageStepFeedback BuildStepFeedback(
            DirectDamageSimulationContext ctx,
            bool stepUncertain,
            bool includeTeammateDirectKo = true,
            int preStepActorMaxHp = -1,
            bool preStepActorHasHp = false,
            bool preStepActorMayHaveShield = true,
            IReadOnlyDictionary<int, (int MaxHp, bool MayHaveShield)> preStepActorBoundsByLand = null,
            RangedCombatStepBounds preMoveRangedCombat = default)
        {
            ulong guaranteedKo = 0UL;
            ulong possibleKo = 0UL;
            List<ulong> feasibleDirectKoMasks = null;
            // R4-M4: Derive actorAllDead from IsGuaranteedDead (which covers BOTH known HP AND finite MaxHp caps!)
            // so a finite-cap actor proven dead (e.g. MaxHp=3 taking 4-dmg Pirate) suppresses subsequent movement combat!
            bool actorAllDead = ctx.Frontier.Count > 0 && ctx.PlayerMeta.Length > 0 && !ctx.FrontierOverflowUnresolved;
            bool actorAnyDead = false;
            double actorMinAliveProb = 1.0;
            double actorMaxAliveProb = 1.0;
            double actorMinAliveGivenCombat = 1.0;
            double actorMinAliveAndHadCombat = 0.0;

            if (ctx.Frontier.Count > 0 && ctx.PlayerMeta.Length > 0)
            {
                for (int hi = 0; hi < ctx.Frontier.Count; hi++)
                {
                    var aps = ctx.Frontier[hi].Players[0];
                    if (!aps.IsGuaranteedDead) actorAllDead = false;
                    if (aps.PossibleDead || aps.MinHp <= 0) actorAnyDead = true;
                }
                if (ctx.FrontierOverflowUnresolved)
                {
                    actorMinAliveProb = actorAllDead || actorAnyDead ? 0.0 : 1.0;
                    actorMaxAliveProb = actorAllDead ? 0.0 : 1.0;
                    actorMinAliveGivenCombat = actorMinAliveProb;
                    actorMinAliveAndHadCombat = 0.0;
                }
                else
                {
                    ComputeWorldGroupedAliveBounds(ctx.Frontier, actorCombatOnly: false, out double minA, out double maxA, out bool hasA);
                    actorMinAliveProb = actorAllDead ? 0.0 : (hasA ? minA : (actorAnyDead ? 0.0 : 1.0));
                    actorMaxAliveProb = actorAllDead ? 0.0 : (hasA ? maxA : 1.0);
                    ComputeWorldGroupedAliveBounds(ctx.Frontier, actorCombatOnly: true, out double minC, out _, out bool hasC);
                    actorMinAliveGivenCombat = actorAllDead ? 0.0 : (hasC ? minC : actorMinAliveProb);
                    actorMinAliveAndHadCombat = actorAllDead ? 0.0 : ComputeMinAliveAndHadCombatProbability(ctx);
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
                preStepActorBoundsByLand,
                actorMinAliveProb,
                actorMaxAliveProb,
                actorMinAliveGivenCombat,
                actorMinAliveAndHadCombat,
                preMoveRangedCombat);
        }

        public static DirectDamageSimulationResult FinalizeResult(DirectDamageSimulationContext ctx)
        {
            var res = new DirectDamageSimulationResult
            {
                ActorBrewHealApplied = ctx != null ? ctx.ActorBrewHealApplied : 0,
                ActorMaxLandingHeal = ctx != null ? ctx.ActorMaxLandingHeal : 0,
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
                int minD = acc.MinDmgWhenHit;
                int maxD = acc.MaxDmgWhenHit;
                // Re-review #7 (High #3): Derive per-monster direct-damage hit probability bounds per InitialWorldId
                // so unknown starting HP neither invents a fake averaged exact probability (e.g. 25% for {0%, 50%})
                // nor widens an identical per-world exact probability (e.g. {50%, 50%}) to 0%~100%!
                double hitProb;
                double hitProbMin;
                double hitProbMax;
                bool hasExactProb;
                bool uncertain;
                // Re-review #8 (Medium #3): Preserve per-monster world hit bounds already computed BEFORE any
                // later monster overflowed the frontier budget (ctx.FrontierOverflowUnresolved only suppresses
                // computing HasWorldHitBounds for monsters evaluated AT/AFTER the overflow)!
                if (acc.HasWorldHitBounds)
                {
                    hitProbMin = acc.WorldHitProbMin;
                    hitProbMax = acc.WorldHitProbMax;
                    bool probInterval = hitProbMax - hitProbMin > 1e-12;
                    // Re-review #9 (#4): Hit-probability exactness depends on exact world hit bounds rather than
                    // unrelated surviving-HP uncertainty (damage/condition uncertainty still keeps uncertain = true).
                    bool dmgRangeUncertain = minD != maxD || acc.HasUnresolvedUpperBound;
                    hasExactProb = acc.WorldHitAllExact && !probInterval;
                    uncertain = acc.AnyUncertain || !hasExactProb || dmgRangeUncertain;
                    hitProb = hitProbMax;
                }
                else
                {
                    bool dmgRangeUncertain = minD != maxD || acc.HasUnresolvedUpperBound;
                    bool epistemicSplit = acc.AnyHitFromUncertainHistory &&
                        (acc.AnyMiss || (acc.HasStochasticSample && acc.MaxStochasticHitProb - acc.MinStochasticHitProb > 1e-12));
                    bool probUncertain = acc.AnyUncertain || epistemicSplit || ctx.FrontierOverflowUnresolved;
                    uncertain = probUncertain || dmgRangeUncertain;
                    if (!probUncertain)
                    {
                        hitProb = acc.TotalWeightMass > 0.0
                            ? Math.Min(1.0, acc.HitProbMass / acc.TotalWeightMass)
                            : (acc.AnyHit ? 1.0 : 0.0);
                        hitProbMin = hitProb;
                        hitProbMax = hitProb;
                        hasExactProb = true;
                    }
                    else
                    {
                        hitProbMin = acc.HasStochasticSample ? acc.MinStochasticHitProb : (acc.AnyMiss ? 0.0 : 1.0);
                        if (acc.AnyMiss) hitProbMin = 0.0;
                        hitProbMax = acc.HasStochasticSample ? acc.MaxStochasticHitProb : (acc.AnyHit ? 1.0 : 0.0);
                        if (hitProbMax < hitProbMin) hitProbMax = hitProbMin;
                        hitProb = hitProbMax;
                        hasExactProb = false;
                    }
                }
                bool certainHit = !acc.AnyUncertain && hasExactProb && !acc.AnyMiss && hitProb >= 1.0 - 1e-12 && hitProbMin >= 1.0 - 1e-12;
                bool certain = !uncertain && !acc.AnyMiss && hitProb >= 1.0 - 1e-12 && hitProbMin >= 1.0 - 1e-12;
                bool teleportsCertain = acc.TeleportsToBorn && !acc.AnyNonTeleportLeaf && !acc.AnyMiss &&
                    !ctx.FrontierOverflowUnresolved && hitProbMin >= 1.0 - 1e-12;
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
                    SourceMonsterIndex = orderedKeys[ki],
                    MinDamageLong = acc.MinDmgWhenHitLong == long.MaxValue ? minD : acc.MinDmgWhenHitLong,
                    TeleportsToBornCertain = teleportsCertain
                });

                // V13-R1-L1: Guaranteed 0-damage strikes with no teleport/attention stay informational and do not raise threat!
                bool isImpactful = maxD > 0 || acc.HasUnresolvedUpperBound || acc.AppliesAttentionMark || acc.TeleportsToBorn;
                if (isImpactful)
                {
                    res.HasAnyDirectDamage = true;
                    if (certain || (certainHit && acc.TeleportsToBorn)) res.HasCertainDirectDamage = true;
                    if (uncertain) res.HasUncertainDirectDamage = true;
                }
            }

            long totalMinLong = 0L;
            bool hasTotalMinSample = false;
            int totalMax = 0;
            bool anyCraneHit = false;
            bool allHistoriesCraneHit = ctx.Frontier.Count > 0;
            long craneHitMinLong = long.MaxValue;
            int craneHitMax = 0;
            bool actorHasHp = ctx.PlayerMeta.Length > 0 && ctx.PlayerMeta[0].HasHp;
            for (int hi = 0; hi < ctx.Frontier.Count; hi++)
            {
                var h = ctx.Frontier[hi];
                // V13-R1-M1 + M5 + R3-H1: By HP conservation, when NO earlier movement combat injured the actor,
                // any history whose actor MaxHp was conditioned down MUST have absorbed >= (InitialActorMinHp - MaxHp) direct dmg.
                // Guard on !h.ActorCombatPossible so combat HP loss is NEVER reclassified as skill direct damage!
                int hpLossFloor = (actorHasHp && !h.ActorCombatPossible && ctx.InitialActorMinHp > 0 && h.Players.Length > 0 && h.Players[0].HasHp)
                    ? Math.Max(0, ctx.InitialActorMinHp - h.Players[0].MaxHp)
                    : 0;
                long effMinDmgLong = Math.Max(h.ActorCumMinDmgLong, (long)hpLossFloor);
                if (!hasTotalMinSample || effMinDmgLong < totalMinLong)
                {
                    totalMinLong = effMinDmgLong;
                    hasTotalMinSample = true;
                }
                if (h.ActorCumMaxDmg > totalMax) totalMax = h.ActorCumMaxDmg;
                if (h.ActorCraneAnyHit)
                {
                    anyCraneHit = true;
                    if (h.ActorCraneCumMinDmgLong < craneHitMinLong) craneHitMinLong = h.ActorCraneCumMinDmgLong;
                    if (h.ActorCraneCumMaxDmg > craneHitMax) craneHitMax = h.ActorCraneCumMaxDmg;
                }
                else
                {
                    allHistoriesCraneHit = false;
                }
                if (h.ActorHasUnboundedDamage) res.HasUnresolved = true;
            }
            res.TotalMinDamageLong = hasTotalMinSample ? totalMinLong : 0L;
            res.TotalMinDamage = res.TotalMinDamageLong > int.MaxValue ? int.MaxValue : (int)res.TotalMinDamageLong;
            res.TotalMaxDamage = totalMax;
            // Astra v1.4.5 R1 #4: When the completed frontier proves positive aggregate minimum damage across
            // mutually exclusive casters (e.g. 50% 1076 for 6 dmg vs 50% Pirate 1004 for 4 dmg -> TotalMin=4),
            // mark aggregate direct damage certain just like the portal merger does.
            if (res.HasAnyDirectDamage && !ctx.FrontierOverflowUnresolved && res.TotalMinDamageLong > 0L)
            {
                res.HasCertainDirectDamage = true;
            }
            // Player KO during the monster round and lethal warnings are disabled.
            res.LethalCertain = false;
            res.LethalRisk = false;
            res.HasCraneHit = anyCraneHit;
            res.CranePossibleTeleport = anyCraneHit;
            res.CraneWillTeleport = anyCraneHit && allHistoriesCraneHit && !ctx.FrontierOverflowUnresolved;
            res.CraneHitMinDamageLong = anyCraneHit ? craneHitMinLong : 0L;
            res.CraneHitMinDamage = res.CraneHitMinDamageLong > int.MaxValue ? int.MaxValue : (int)res.CraneHitMinDamageLong;
            res.CraneHitMaxDamage = anyCraneHit ? craneHitMax : 0;
            res.CraneLethalRisk = false;
            res.CraneLethalCertain = false;
            if (res.HasUncertainDirectDamage) res.HasUnresolved = true;
            return res;
        }

        /// <summary>
        /// All initially living players (both evaluated actor and teammates) are assumed to survive the monster round
        /// (HP &gt;= 1), so no living player is ever conditioned dead.
        /// </summary>
        private static void MarkConditionedDead(ref DirectDamagePlayerSim player, int playerIdx)
        {
            if (player.CanBeAlive)
            {
                player.MinHp = Math.Max(1, player.MinHp);
                player.MaxHp = Math.Max(1, player.MaxHp);
                player.PossibleDead = false;
                player.DirectDamagePossibleDead = false;
                player.DirectDamageGuaranteedDead = false;
                return;
            }
            player.MinHp = 0;
            player.MaxHp = 0;
            player.HasHp = true;
            player.PossibleDead = true;
            player.DirectDamagePossibleDead = false;
            player.DirectDamageGuaranteedDead = false;
        }
    }
}
