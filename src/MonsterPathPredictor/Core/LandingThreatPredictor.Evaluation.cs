using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    public static partial class LandingThreatPredictor
    {
        private static LandingTileThreatSummary EvaluateSingleCandidateInternal(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            IReadOnlyList<TrackedPlayer> players,
            int localPlayerIdx,
            long localPlayerId,
            LandingCandidateSpec candidateSpec,
            int maxDisplayEntries,
            bool unresolvedRoster,
            bool missingMonstersPossible,
            bool hasUnplacedPossibleCrane,
            int difficulty,
            bool isTeammateActor,
            string actorDisplayLabel,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            int mapId = -1)
        {
            List<int> knownBornTiles = CollectKnownBornTiles(board, tileStops);
            var rawSelf = players[localPlayerIdx];
            // R5-H2: Resolve a singleton Born tile immediately for actor (and any unknown-Born teammate)!
            int? singletonBorn = knownBornTiles.Count == 1 ? (int?)knownBornTiles[0] : null;
            bool selfHasKnownBorn = rawSelf.BornLandId >= 0 && board.Contains(rawSelf.BornLandId);
            if (!selfHasKnownBorn && !singletonBorn.HasValue && HasAnyPossibleCraneCaster(eligibleMonsters, difficulty))
            {
                var orderedForDest = new MonsterState[eligibleMonsters.Count];
                for (int i = 0; i < eligibleMonsters.Count; i++)
                    orderedForDest[i] = eligibleMonsters[i].EvalState;
                var candidateBorns = CollectFeasibleActorBornDestinations(
                    board, eligibleMonsters, orderedForDest, candidateSpec.LandId, knownBornTiles, rawSelf, players,
                    out bool bornSignatureBudgetExceeded);
                if (candidateBorns.Count > 0)
                {
                    var perDestSummaries = new List<LandingTileThreatSummary>(candidateBorns.Count);
                    for (int bi = 0; bi < candidateBorns.Count; bi++)
                    {
                        perDestSummaries.Add(EvaluateSingleCandidateWithFixedActorBorn(
                            board, eligibleMonsters, players, localPlayerIdx, localPlayerId, candidateSpec,
                            maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                            difficulty, isTeammateActor, actorDisplayLabel, tileStops, knownBornTiles,
                            actorBornOverride: candidateBorns[bi], reportActorHasBorn: false, mapId: mapId));
                    }
                    if (perDestSummaries.Count == 1 && !bornSignatureBudgetExceeded)
                        return perDestSummaries[0];
                    return CombineUnknownActorBornSummaries(
                        perDestSummaries, board, orderedForDest, rawSelf, candidateSpec, candidateBorns,
                        difficulty, maxDisplayEntries, isTeammateActor, actorDisplayLabel,
                        bornSignatureBudgetExceeded, players, knownBornTiles);
                }
            }

            int? fixedBornOverride = (!selfHasKnownBorn && singletonBorn.HasValue) ? singletonBorn : null;
            bool reportHasBorn = selfHasKnownBorn || singletonBorn.HasValue;
            return EvaluateSingleCandidateWithFixedActorBorn(
                board, eligibleMonsters, players, localPlayerIdx, localPlayerId, candidateSpec,
                maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                difficulty, isTeammateActor, actorDisplayLabel, tileStops, knownBornTiles,
                actorBornOverride: fixedBornOverride, reportActorHasBorn: reportHasBorn, mapId: mapId);
        }

        private static LandingTileThreatSummary EvaluateSingleCandidateWithFixedActorBorn(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            IReadOnlyList<TrackedPlayer> players,
            int localPlayerIdx,
            long localPlayerId,
            LandingCandidateSpec candidateSpec,
            int maxDisplayEntries,
            bool unresolvedRoster,
            bool missingMonstersPossible,
            bool hasUnplacedPossibleCrane,
            int difficulty,
            bool isTeammateActor,
            string actorDisplayLabel,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            List<int> knownBornTiles,
            int? actorBornOverride,
            bool reportActorHasBorn,
            int mapId = -1)
        {
            int candidateLandId = candidateSpec.LandId;
            int? singletonTeammateBorn = knownBornTiles != null && knownBornTiles.Count == 1 ? (int?)knownBornTiles[0] : null;
            var origSelf = actorBornOverride.HasValue
                ? ClonePlayerAtLand(players[localPlayerIdx], players[localPlayerIdx].LandId, players[localPlayerIdx].IsAlive, actorBornOverride)
                : players[localPlayerIdx];

            var hypotheticalPlayers = new List<TrackedPlayer>(players.Count);
            var trackedTeammates = new List<TrackedPlayer>(4);
            var unplacedDdTeammates = new List<TrackedPlayer>(4);
            var teammateBitById = new Dictionary<long, int>(4);
            for (int i = 0; i < players.Count; i++)
            {
                TrackedPlayer p;
                if (i == localPlayerIdx)
                {
                    p = ClonePlayerAtLand(origSelf, candidateLandId, isAliveOverride: true);
                }
                else
                {
                    var rawTm = players[i];
                    p = (rawTm != null && singletonTeammateBorn.HasValue && (rawTm.BornLandId < 0 || !board.Contains(rawTm.BornLandId)))
                        ? ClonePlayerAtLand(rawTm, rawTm.LandId, rawTm.IsAlive, singletonTeammateBorn)
                        : rawTm;
                }
                hypotheticalPlayers.Add(p);
                if (i != localPlayerIdx && p != null && p.IsAlive && !p.IsConfirmedAbsent && !p.IsPresenceQuarantined)
                {
                    if (board.Contains(p.LandId) && trackedTeammates.Count < 10)
                    {
                        trackedTeammates.Add(p);
                    }
                    else if (!board.Contains(p.LandId) && (p.IsSkillTargetable || p.IsTargetable || p.CanBeAttacked))
                    {
                        // V13-R1-H6 + H7: Retain unplaced living teammates for direct-damage targeting,
                        // Piñata fork expansion, AND earlier movement-combat HP widening!
                        unplacedDdTeammates.Add(p);
                    }
                }
            }
            trackedTeammates.Sort((a, b) =>
            {
                int sc = a.Slot.CompareTo(b.Slot);
                return sc != 0 ? sc : a.PlayerId.CompareTo(b.PlayerId);
            });
            unplacedDdTeammates.Sort((a, b) =>
            {
                int sc = a.Slot.CompareTo(b.Slot);
                return sc != 0 ? sc : a.PlayerId.CompareTo(b.PlayerId);
            });
            for (int ti = 0; ti < trackedTeammates.Count; ti++)
                teammateBitById[trackedTeammates[ti].PlayerId] = ti;

            var ddTeammates = new List<TrackedPlayer>(trackedTeammates.Count + unplacedDdTeammates.Count);
            ddTeammates.AddRange(trackedTeammates);
            ddTeammates.AddRange(unplacedDdTeammates);

            var orderedStates = new MonsterState[eligibleMonsters.Count];
            for (int i = 0; i < eligibleMonsters.Count; i++)
                orderedStates[i] = eligibleMonsters[i].EvalState;

            ulong fullAliveMask = trackedTeammates.Count == 0 ? 0UL : ((1UL << trackedTeammates.Count) - 1UL);
            var initialState = new SkillSimulationState(fullAliveMask, 0u, 0u);

            // V13-R1-H6: Only short-circuit when there are zero eligible monsters! A stealth actor (!CanBeAttacked)
            // runs the ordered simulation below so earlier movement combat against teammates still updates teammate HP
            // bounds for subsequent highest-HP direct-damage skills (e.g. 1002 -> 1010).
            if (eligibleMonsters.Count == 0)
            {
                bool stealthUnresolved = origSelf.CanBeAttacked
                    ? unresolvedRoster
                    : (hasUnplacedPossibleCrane ||
                       (missingMonstersPossible && (difficulty < 0 || difficulty >= MonsterDiceModel.CraneTeleportMinDifficulty)));
                string stealthNote = (!origSelf.CanBeAttacked && hasUnplacedPossibleCrane)
                    ? "按当前隐匿/免战状态估算"
                    : string.Empty;
                var emptySummary = new LandingTileThreatSummary(
                    candidateLandId,
                    Array.Empty<LandingMonsterThreatEntry>(),
                    Array.Empty<LandingConditionalThreatEntry>(),
                    anyAttackProbability: 0.0,
                    hasAnyPositiveSupport: false,
                    isAnyAttackExactCertain: false,
                    hasEarlierStackedDefender: false,
                    hasUnresolvedThreats: stealthUnresolved,
                    isConditionalOnCurrentStatus: !string.IsNullOrEmpty(stealthNote),
                    qualificationNote: stealthNote,
                    formattedCardText: string.Empty,
                    candidateKind: candidateSpec.Kind,
                    isTeammateActor: isTeammateActor,
                    actorDisplayLabel: actorDisplayLabel);
                return WithFormattedCard(emptySummary, maxDisplayEntries);
            }

            return EvaluateCombatCandidateWithSkills(
                board, eligibleMonsters, orderedStates, hypotheticalPlayers, trackedTeammates, ddTeammates,
                teammateBitById, localPlayerIdx, localPlayerId, origSelf, candidateSpec,
                fullAliveMask, initialState, maxDisplayEntries, unresolvedRoster, missingMonstersPossible,
                hasUnplacedPossibleCrane, difficulty, isTeammateActor, actorDisplayLabel, tileStops,
                knownBornTiles, reportActorHasBorn, mapId, actorStealthNoCombat: !origSelf.CanBeAttacked);
        }

        private static LandingTileThreatSummary EvaluateCombatCandidateWithSkills(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            MonsterState[] orderedStates,
            List<TrackedPlayer> hypotheticalPlayers,
            List<TrackedPlayer> trackedTeammates,
            List<TrackedPlayer> ddTeammates,
            Dictionary<long, int> teammateBitById,
            int localPlayerIdx,
            long localPlayerId,
            TrackedPlayer origSelf,
            LandingCandidateSpec candidateSpec,
            ulong fullAliveMask,
            SkillSimulationState initialState,
            int maxDisplayEntries,
            bool unresolvedRoster,
            bool missingMonstersPossible,
            bool hasUnplacedPossibleCrane,
            int difficulty,
            bool isTeammateActor,
            string actorDisplayLabel,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            List<int> knownBornTiles,
            bool reportActorHasBorn,
            int mapId = -1,
            bool actorStealthNoCombat = false)
        {
            const int MaxSimulatedStates = 64;
            int candidateLandId = candidateSpec.LandId;
            var ddCtx = LandingDirectDamageSimulator.CreateContext(
                board, origSelf, candidateLandId, candidateSpec.Kind, ddTeammates,
                difficulty, mapId, knownBornTiles);
            // V13-R1-H1: Apply landing brew heal (Gourd Drink +2 / Immortal Brew +3) to origSelf BEFORE any
            // monster pre-roll skill simulation (e.g. Crane lethality cast-pruning), since landing heals happen first!
            if (ddCtx.ActorBrewHealApplied > 0 && origSelf != null && origSelf.HasHp)
            {
                int postHealHp = origSelf.MaxHp > 0
                    ? Math.Min(origSelf.MaxHp, origSelf.Hp + ddCtx.ActorBrewHealApplied)
                    : (origSelf.Hp + ddCtx.ActorBrewHealApplied);
                origSelf = ClonePlayerAtLand(origSelf, origSelf.LandId, origSelf.IsAlive, hpOverride: postHealHp);
            }
            var ddStepsByMonster = new DirectDamageStepFeedback[eligibleMonsters.Count];
            var reachableStates = new HashSet<SkillSimulationState> { initialState };
            var stateCauseMap = new Dictionary<SkillSimulationState, string>();
            var playersByPosKeyCache = new Dictionary<(ulong Mask, uint TpBits, uint UnkTmBits), List<TrackedPlayer>>
            {
                [(fullAliveMask, 0u, 0u)] = hypotheticalPlayers
            };
            var evalCache = new Dictionary<(int MonsterIdx, ulong Mask, uint TpBits, uint UnkTmBits, long MaxSteps, int TargetLand), FirstContactEvaluation>(eligibleMonsters.Count * 4);
            bool needCrimeQualification = origSelf != null && origSelf.CrimeNum <= 0 && HasAnyCrimeRestrictedMonster(eligibleMonsters);
            var preActionStatesByMonster = needCrimeQualification ? new List<HashSet<SkillSimulationState>>(eligibleMonsters.Count) : null;

            List<TrackedPlayer> GetPlayersFor(SkillSimulationState st)
            {
                var pk = (st.AliveTeammatesMask, st.TeleportedPlayersBits, st.UnknownTeleportTeammatesBits);
                if (playersByPosKeyCache.TryGetValue(pk, out var cached)) return cached;
                var built = BuildPlayersForState(board, hypotheticalPlayers, trackedTeammates, localPlayerIdx, origSelf, candidateLandId, st);
                playersByPosKeyCache[pk] = built;
                return built;
            }

            FirstContactEvaluation GetOrEvaluate(int monsterIdx, SkillSimulationState postState, MonsterStepDistribution dist, int effectiveActorLandId)
            {
                var key = (monsterIdx, postState.AliveTeammatesMask, postState.TeleportedPlayersBits, postState.UnknownTeleportTeammatesBits, dist.MaxSteps, effectiveActorLandId);
                if (evalCache.TryGetValue(key, out var cached)) return cached;
                var mItem = eligibleMonsters[monsterIdx];
                var basePlayersForState = GetPlayersFor(postState);
                var evalPlayers = (localPlayerIdx >= 0 && localPlayerIdx < basePlayersForState.Count &&
                                   basePlayersForState[localPlayerIdx] != null &&
                                   basePlayersForState[localPlayerIdx].LandId != effectiveActorLandId)
                    ? ClonePlayersWithActorAt(basePlayersForState, localPlayerIdx, effectiveActorLandId)
                    : basePlayersForState;
                var computed = MonsterPathEngine.ComputeFirstContactForLanding(
                    board,
                    mItem.EvalState,
                    evalPlayers,
                    localPlayerId,
                    effectiveActorLandId,
                    dist.MaxSteps,
                    collectEncounterGroups: true);
                evalCache[key] = computed;
                return computed;
            }

            var entries = new List<LandingMonsterThreatEntry>();
            var conditionalThreats = new List<LandingConditionalThreatEntry>();
            double anyAttackProb = 0.0;
            bool baselineAnyCertain = false;
            bool hasAnyPositiveSupport = false;
            bool anyEarlierStackedDefender = false;
            bool anyEarlierCombatReduction = false;
            bool hasUnresolved = unresolvedRoster;
            bool hasOtherUnresolved = unresolvedRoster;
            List<string> reachableUnplacedNames = null;
            bool anyUnplacedTeammateHit = false;
            bool willBeTeleportedByCrane = false;
            bool craneTeleportUncertain = false;
            bool craneTeleportLethalRisk = false;
            bool craneTeleportLethalCertain = false;
            string craneCasterName = string.Empty;

            var primaryState = initialState;

            for (int mi = 0; mi < eligibleMonsters.Count; mi++)
            {
                var item = eligibleMonsters[mi];
                var ddStep = LandingDirectDamageSimulator.AdvanceOneMonster(
                    ddCtx, mi, item.EvalState, item.DisplayName, hypotheticalPlayers);
                ddStepsByMonster[mi] = ddStep;
                bool isPinata = item.EvalState.HeroId == MonsterDiceModel.HeroIdPinata_1040;
                ulong preWalkGuarKo = isPinata ? 0UL : ddStep.GuaranteedKoTeammateMask;
                var preWalkFeasibleKoMasks = isPinata ? null : ddStep.FeasibleDirectKoMasks;
                bool preWalkActorGuarDead = !isPinata && ddStep.ActorGuaranteedDead;
                bool preWalkActorPossDead = !isPinata && ddStep.ActorPossibleDead;
                List<LandingDirectDamageSimulator.ExternalCombatWorld> stepCombatWorlds = null;
                void RecordCombatWorldEncounters(SkillSimulationState cwState, int cwActorLand, LandingDirectDamageSimulator.ExternalCombatEncounter[] encounters, bool forceActorUnk = false, bool actorKnownBornFallback = false)
                {
                    if (encounters == null || encounters.Length == 0) return;
                    stepCombatWorlds ??= new List<LandingDirectDamageSimulator.ExternalCombatWorld>(4);
                    var tiles = BuildWorldPlayerTiles(board, trackedTeammates, ddTeammates, cwState, cwActorLand, forceActorUnk);
                    stepCombatWorlds.Add(new LandingDirectDamageSimulator.ExternalCombatWorld(tiles, encounters, actorKnownBornFallback));
                }
                var orderedStatesList = new List<SkillSimulationState>(reachableStates);
                orderedStatesList.Sort((a, b) =>
                {
                    bool ap = a.Equals(primaryState);
                    bool bp = b.Equals(primaryState);
                    if (ap != bp) return ap ? -1 : 1;
                    int cmp = b.AliveTeammatesMask.CompareTo(a.AliveTeammatesMask);
                    if (cmp != 0) return cmp;
                    cmp = a.TeleportedPlayersBits.CompareTo(b.TeleportedPlayersBits);
                    if (cmp != 0) return cmp;
                    cmp = a.UnknownTeleportTeammatesBits.CompareTo(b.UnknownTeleportTeammatesBits);
                    if (cmp != 0) return cmp;
                    cmp = SkillSimulationState.CompareArrays(a.SwallowCertainFuture, b.SwallowCertainFuture);
                    return cmp != 0 ? cmp : SkillSimulationState.CompareArrays(a.SwallowUncertainFuture, b.SwallowUncertainFuture);
                });
                if (preActionStatesByMonster != null)
                    preActionStatesByMonster.Add(new HashSet<SkillSimulationState>(orderedStatesList));

                var nextReachable = new HashSet<SkillSimulationState>();
                var nextStateCauseMap = new Dictionary<SkillSimulationState, string>();
                var nextPrimaryState = primaryState;
                bool hasOverflowMerged = false;
                SkillSimulationState overflowMerged = default;
                LandingMonsterThreatEntry baselineEntry = null;
                LandingMonsterThreatEntry bestHigherEntry = null;
                SkillSimulationState bestHigherState = primaryState;
                MonsterStepDistribution bestHigherDist = default;
                bool bestHigherWasFromAltSkillBranch = false;
                string bestHigherCauseLabel = string.Empty;
                bool hasReduction = false;
                LandingMonsterThreatEntry worstReductionEntry = null;
                SkillSimulationState reductionState = primaryState;

                for (int si = 0; si < orderedStatesList.Count; si++)
                {
                    var st = orderedStatesList[si];
                    bool isPrimaryPreState = st.Equals(primaryState);
                    string inheritedCause = stateCauseMap.TryGetValue(st, out var sc) ? sc : string.Empty;
                    int brPreHp = ddStep.PreStepActorMaxHp;
                    bool brPreShield = ddStep.PreStepActorMayHaveShield;
                    if (ddStep.PreStepActorHasHp && ddStep.PreStepActorBoundsByLand != null)
                    {
                        int stActorLand = LandingThreatSkillSimulator.ResolvePlayerEffectiveLand(board, origSelf, candidateLandId, st.IsActorTeleported);
                        if (ddStep.PreStepActorBoundsByLand.TryGetValue(stActorLand, out var lb))
                        {
                            brPreHp = lb.MaxHp;
                            brPreShield = lb.MayHaveShield;
                        }
                    }
                    var branches = LandingThreatSkillSimulator.EvaluatePreRollBranchesWithPreStepActor(
                        board, orderedStates, mi, st, origSelf, candidateLandId,
                        trackedTeammates, hypotheticalPlayers, difficulty, orderedStatesList.Count, knownBornTiles,
                        brPreHp, ddStep.PreStepActorHasHp, brPreShield);

                    for (int bi = 0; bi < branches.Count; bi++)
                    {
                        var br = branches[bi];
                        if (br.HasUnresolvedPreRoll)
                        {
                            hasUnresolved = true;
                            hasOtherUnresolved = true;
                        }
                        bool isBaselineBranch = isPrimaryPreState && br.IsPrimaryBaseline;
                        string branchCause = !string.IsNullOrEmpty(br.BranchCauseLabel) ? br.BranchCauseLabel : inheritedCause;
                        // V13-R1-H1: Apply this monster's pre-roll direct-damage guaranteed teammate KOs BEFORE evaluating its own walk!
                        var postStateAfterGuar = preWalkGuarKo != 0UL
                            ? br.PostState.WithAliveMask(br.PostState.AliveTeammatesMask & ~preWalkGuarKo)
                            : br.PostState;
                        if (isBaselineBranch)
                        {
                            nextPrimaryState = postStateAfterGuar;
                            if (br.ActorTeleportedThisTurn)
                            {
                                willBeTeleportedByCrane = true;
                                craneTeleportLethalRisk |= br.ActorTeleportLethalRisk;
                                craneTeleportLethalCertain |= br.ActorTeleportLethalCertain;
                                if (string.IsNullOrEmpty(craneCasterName)) craneCasterName = br.CraneCasterName;
                            }
                            if (br.ActorTeleportUncertainThisTurn)
                            {
                                craneTeleportUncertain = true;
                                craneTeleportLethalRisk |= br.ActorTeleportLethalRisk;
                                if (string.IsNullOrEmpty(craneCasterName)) craneCasterName = br.CraneCasterName;
                            }
                        }
                        else if (br.ActorTeleportedThisTurn || br.ActorTeleportUncertainThisTurn)
                        {
                            craneTeleportUncertain = true;
                            craneTeleportLethalRisk |= br.ActorTeleportLethalRisk;
                            if (string.IsNullOrEmpty(craneCasterName)) craneCasterName = br.CraneCasterName;
                        }
                        if (br.ActorTeleportLethalRisk)
                        {
                            craneTeleportLethalRisk = true;
                        }

                        // V13-R1-H1: If this Crane branch GUARANTEES actor death (including on known-ready WillCast
                        // after earlier Loudmouth/direct damage!), the actor cannot survive to face movement combat —
                        // do NOT forward this dead state into nextReachable or subsequent guard walk evaluation!
                        if (br.ActorTeleportLethalCertain)
                        {
                            continue;
                        }

                        // R2-M20 + R3-H4: Enforce bounded simulation state budget while MERGING overflow states
                        // conservatively (unioning future Swallow indices into SwallowUncertainFuture) instead of
                        // silently discarding possible future attackers!
                        if (isBaselineBranch || nextReachable.Count < MaxSimulatedStates)
                        {
                            nextReachable.Add(postStateAfterGuar);
                            if (!isBaselineBranch && !string.IsNullOrEmpty(branchCause) && !nextStateCauseMap.ContainsKey(postStateAfterGuar))
                                nextStateCauseMap[postStateAfterGuar] = branchCause;
                        }
                        else
                        {
                            hasUnresolved = true;
                            hasOtherUnresolved = true;
                            overflowMerged = hasOverflowMerged
                                ? MergeOverflowSimulationState(overflowMerged, postStateAfterGuar)
                                : postStateAfterGuar;
                            hasOverflowMerged = true;
                        }
                        // V13-R1-H1: Crane teammate KOs are ALREADY jointly computed with actor survival inside ddStep
                        // (preWalkGuarKo + preWalkFeasibleKoMasks); never use detached br.CraneStruckTeammateBits when
                        // direct-damage feedback is present, or a cast that kills BOTH blocker and actor fabricates a walk hit!
                        uint legacyCraneBits = ddCtx != null && item.EvalState.HeroId == MonsterDiceModel.HeroIdCrane_1045
                            ? 0u
                            : br.CraneStruckTeammateBits;
                        if (legacyCraneBits != 0u && nextReachable.Count < MaxSimulatedStates)
                        {
                            AddCraneStruckTeammateKoStates(postStateAfterGuar, legacyCraneBits, trackedTeammates.Count, nextReachable);
                        }

                        var walkVariants = new List<(SkillSimulationState State, bool IsBaseline, string Cause)>(4)
                        {
                            (postStateAfterGuar, isBaselineBranch, branchCause)
                        };
                        if (preWalkFeasibleKoMasks != null && preWalkFeasibleKoMasks.Count > 0)
                        {
                            // V13-R1-H1: Apply ONLY joint teammate KO subsets actually realized within a single
                            // surviving direct-damage history (never Cartesian products across mutually exclusive placements!).
                            var seenExtraDrops = new HashSet<ulong>();
                            for (int fki = 0; fki < preWalkFeasibleKoMasks.Count; fki++)
                            {
                                ulong dropMask = preWalkFeasibleKoMasks[fki] & postStateAfterGuar.AliveTeammatesMask & fullAliveMask;
                                if (dropMask == 0UL || !seenExtraDrops.Add(dropMask)) continue;
                                var possSt = postStateAfterGuar.WithAliveMask(postStateAfterGuar.AliveTeammatesMask & ~dropMask);
                                string possCause = "技能击倒" + FormatKnockedOutTeammatesLabel(trackedTeammates, postStateAfterGuar.AliveTeammatesMask, possSt.AliveTeammatesMask);
                                if (nextReachable.Count < MaxSimulatedStates)
                                {
                                    nextReachable.Add(possSt);
                                    if (!nextStateCauseMap.ContainsKey(possSt)) nextStateCauseMap[possSt] = possCause;
                                }
                                walkVariants.Add((possSt, false, possCause));
                            }
                        }

                        // R4-H1 + R4-H2 + R5-H1 + R5-H4 + R5 Recheck #2: Compute unified single-origin constraints
                        // (placed Swallow haste <=4, unplaced Crane victim-mask origin set, and ranged pre-walk KO skill range)
                        // so every pre-walk effect and subsequent movement share the EXACT same single origin u!
                        bool lonelyCanReachAnyOrigin = !br.IsUnplacedLonelyPerOrigin ||
                            br.LonelyNoHasteDistribution.MaxSteps >= 1 ||
                            br.LonelyWithHasteDistribution.MaxSteps > MonsterDiceModel.LonelySafeRadius;
                        List<int> placedSwallowOrigins = (item.IsUnplacedCombatant && br.GainedSwallowHaste)
                            ? CollectEarlierPlacedSwallowOrigins(board, orderedStates, mi, difficulty)
                            : null;
                        HashSet<int> baseUnplacedOrigins = null;
                        bool baseUnplacedOriginsImpossible = false;
                        if (item.IsUnplacedCombatant)
                        {
                            baseUnplacedOrigins = BuildUnplacedRequiredOrigins(
                                board, item.EvalState, br, st, trackedTeammates,
                                ownPreWalkKilledMask: 0UL, placedSwallowOrigins, out baseUnplacedOriginsImpossible);
                        }
                        ulong unplacedExtraTmMask = 0UL;
                        if ((item.CanInitiateCombat || item.IsUnplacedCombatant) &&
                            br.EffectiveDistribution.CanMove && br.EffectiveDistribution.MaxSteps >= 1 &&
                            lonelyCanReachAnyOrigin && !baseUnplacedOriginsImpossible &&
                            ddTeammates.Count > trackedTeammates.Count)
                        {
                            bool monsterHasStep = item.IsUnplacedCombatant
                                ? (baseUnplacedOrigins == null
                                    ? board.ActiveDirectedEdgeCount > 0
                                    : HasAnyOriginWithOutgoingEdge(board, baseUnplacedOrigins))
                                : (board.Contains(item.EvalState.CurrentLandId) && board.GetValidNeighbors(item.EvalState.CurrentLandId).Count > 0);
                            if (monsterHasStep)
                            {
                                for (int uti = trackedTeammates.Count; uti < ddTeammates.Count && uti < 63; uti++)
                                {
                                    var ut = ddTeammates[uti];
                                    if (ut == null || !ut.IsAlive || ut.IsConfirmedAbsent || ut.IsPresenceQuarantined || !ut.CanBeAttacked) continue;
                                    bool utTaunt = item.EvalState.IsTaunted && item.EvalState.TauntTargetPlayerId == ut.PlayerId;
                                    if (item.EvalState.RequiresCrimeTarget && ut.CrimeNum <= 0 && !utTaunt) continue;
                                    unplacedExtraTmMask |= (1UL << uti);
                                }
                            }
                        }

                        if (item.IsUnplacedCombatant && br.EffectiveDistribution.CanMove && lonelyCanReachAnyOrigin && !baseUnplacedOriginsImpossible)
                        {
                            // R5-H13 + R6-M1 + V13-R1-H6 + R3-H1 + R4-H2 + R5-H1..H4 + R5-M2 + R5 Recheck #1/#2:
                            // Verify single-origin feasibility against the real MonsterPathEngine across ALL pre-walk
                            // feasible teammate-KO states while preserving each killed teammate's pre-walk skill-range constraint!
                            for (int wvi = 0; wvi < walkVariants.Count; wvi++)
                            {
                                var uState = walkVariants[wvi].State;
                                ulong ownPreWalkKilled = st.AliveTeammatesMask & ~uState.AliveTeammatesMask;
                                HashSet<int> variantOrigins = baseUnplacedOrigins;
                                if (ownPreWalkKilled != 0UL)
                                {
                                    variantOrigins = BuildUnplacedRequiredOrigins(
                                        board, item.EvalState, br, st, trackedTeammates,
                                        ownPreWalkKilled, placedSwallowOrigins, out bool varImpossible);
                                    if (varImpossible) continue;
                                }
                                var statePlayersForUnp = GetPlayersFor(uState);
                                bool unplacedActorHit = !actorStealthNoCombat && !preWalkActorGuarDead &&
                                    CanUnplacedCombatantReachActor(
                                        board, item.EvalState, br, uState, statePlayersForUnp,
                                        origSelf, br.EffectiveActorLandId, knownBornTiles, variantOrigins);
                                if (unplacedActorHit)
                                {
                                    hasUnresolved = true;
                                    if (reachableUnplacedNames == null) reachableUnplacedNames = new List<string>(2);
                                    string unpLabel = !string.IsNullOrEmpty(item.DisplayName) ? item.DisplayName : "未落位怪物";
                                    if (!reachableUnplacedNames.Contains(unpLabel))
                                        reachableUnplacedNames.Add(unpLabel);
                                }
                                var byTile = new Dictionary<int, (bool ActorHit, ulong TmMask)>(4);
                                bool unkPosActorHit = false;
                                ulong unkPosTmMask = unplacedExtraTmMask;
                                if (unkPosTmMask != 0UL)
                                    anyUnplacedTeammateHit = true;
                                if (unplacedActorHit)
                                {
                                    if (uState.IsActorTeleportDestinationUnknown || br.EffectiveActorLandId < 0)
                                        unkPosActorHit = true;
                                    else
                                        byTile[br.EffectiveActorLandId] = (true, 0UL);
                                }
                                for (int ti = 0; ti < trackedTeammates.Count && ti < 10; ti++)
                                {
                                    if (CanUnplacedCombatantReachTeammate(
                                            board, item.EvalState, br, uState, statePlayersForUnp,
                                            trackedTeammates[ti], ti, knownBornTiles, variantOrigins, localPlayerId))
                                    {
                                        anyUnplacedTeammateHit = true;
                                        if (uState.IsTeammateTeleportDestinationUnknown(ti))
                                        {
                                            unkPosTmMask |= (1UL << ti);
                                        }
                                        else
                                        {
                                            int tLand = LandingThreatSkillSimulator.ResolvePlayerEffectiveLand(
                                                board, trackedTeammates[ti], trackedTeammates[ti].LandId, uState.IsTeammateTeleported(ti));
                                            if (tLand >= 0)
                                            {
                                                byTile.TryGetValue(tLand, out var curE);
                                                byTile[tLand] = (curE.ActorHit, curE.TmMask | (1UL << ti));
                                            }
                                            else
                                            {
                                                unkPosTmMask |= (1UL << ti);
                                            }
                                        }
                                        if (nextReachable.Count < MaxSimulatedStates)
                                            nextReachable.Add(uState.WithAliveMask(uState.AliveTeammatesMask & ~(1UL << ti)));
                                    }
                                }
                                if (byTile.Count > 0 || unkPosActorHit || unkPosTmMask != 0UL)
                                {
                                    var encList = new List<LandingDirectDamageSimulator.ExternalCombatEncounter>(byTile.Count + 2);
                                    foreach (var ekv in byTile)
                                        encList.Add(new LandingDirectDamageSimulator.ExternalCombatEncounter(ekv.Value.ActorHit || unkPosActorHit, ekv.Value.TmMask | unkPosTmMask));
                                    if (unkPosActorHit || unkPosTmMask != 0UL)
                                        encList.Add(new LandingDirectDamageSimulator.ExternalCombatEncounter(unkPosActorHit, unkPosTmMask));
                                    RecordCombatWorldEncounters(uState, br.EffectiveActorLandId, encList.ToArray());
                                }
                            }
                        }

                        if (!item.CanInitiateCombat) continue;

                        for (int wvi = 0; wvi < walkVariants.Count; wvi++)
                        {
                            var wState = walkVariants[wvi].State;
                            bool wIsBaseline = walkVariants[wvi].IsBaseline;
                            string wCause = walkVariants[wvi].Cause;

                            LandingMonsterThreatEntry grouped = null;
                            FirstContactEvaluation eval = null;
                            LandingMonsterThreatEntry unkBornEntry = null;
                            if (br.EffectiveDistribution.CanMove)
                            {
                                if (actorStealthNoCombat || preWalkActorGuarDead)
                                {
                                    // V13-R1-H6 + H1: Actor cannot be fought in movement combat (stealth or already KO'd by pre-roll skill),
                                    // yet teammates can still be fought and have their HP bounds widened for subsequent skills!
                                    if (trackedTeammates.Count > 0)
                                    {
                                        eval = GetOrEvaluate(mi, wState, br.EffectiveDistribution, br.EffectiveActorLandId);
                                    }
                                }
                                else if (wState.IsActorTeleportDestinationUnknown && knownBornTiles.Count > 0)
                                {
                                    // R4-H5: Known Born tiles restrict feasible destinations strictly to knownBornTiles
                                    // (NEVER evaluate impossible pre-teleport tile br.EffectiveActorLandId!).
                                    grouped = EvaluateKnownBornSetThreat(
                                        mi, item, board, wState, br.EffectiveDistribution,
                                        knownBornTiles, GetOrEvaluate, out eval, origSelf, trackedTeammates, GetPlayersFor(wState), localPlayerIdx, localPlayerId);
                                    if (eval != null && eval.HasUnresolvedHorizon)
                                    {
                                        hasUnresolved = true;
                                        hasOtherUnresolved = true;
                                    }
                                }
                                else
                                {
                                    eval = GetOrEvaluate(mi, wState, br.EffectiveDistribution, br.EffectiveActorLandId);
                                    if (eval.HasUnresolvedHorizon)
                                    {
                                        hasUnresolved = true;
                                        hasOtherUnresolved = true;
                                    }

                                    bool unkTmCanAffect = CanUnknownTeammateBornInterceptEncounter(
                                        board, item, eval, br.EffectiveDistribution, br.EffectiveActorLandId,
                                        origSelf, trackedTeammates, GetPlayersFor(wState), localPlayerIdx, localPlayerId,
                                        wState, knownBornTiles,
                                        out bool hasTightUnkTmMin, out double tightUnkTmMinP, out double tightUnkTmMinLog, out bool tightUnkTmMinPos);
                                    grouped = BuildGroupedEntry(
                                        item, eval, br.EffectiveDistribution,
                                        br.SkillProvenanceNote, wState.IsActorTeleported,
                                        wState.IsActorTeleportDestinationUnknown,
                                        unkTmCanAffect && !hasTightUnkTmMin);
                                    if (grouped != null && unkTmCanAffect && hasTightUnkTmMin)
                                    {
                                        grouped = CloneEntryWithReduction(
                                            grouped, null, tightUnkTmMinP, tightUnkTmMinLog, tightUnkTmMinPos,
                                            minExact: false, isReduction: false);
                                    }

                                    // R3-M1 + R4-H5: Without Born metadata, preserve feasible attackers starting at step 1!
                                    if (wState.IsActorTeleportDestinationUnknown)
                                    {
                                        unkBornEntry = EvaluateUnknownActorBornBestThreat(
                                            mi, item, board, wState, br.EffectiveDistribution,
                                            br.EffectiveActorLandId, knownBornTiles, GetPlayersFor(wState),
                                            localPlayerId, GetOrEvaluate);
                                    }
                                }
                            }

                            if (!actorStealthNoCombat && !preWalkActorGuarDead)
                            {
                                // R1-H2 + R4-L2: Assign baselineEntry FIRST before comparing unknown-Born alternatives!
                                if (wIsBaseline)
                                {
                                    baselineEntry = grouped;
                                }
                                else
                                {
                                    if (IsStrictlyHigherOutcome(grouped, baselineEntry))
                                    {
                                        if (bestHigherEntry == null || IsStrictlyHigherOutcome(grouped, bestHigherEntry))
                                        {
                                            bestHigherEntry = grouped;
                                            bestHigherState = wState;
                                            bestHigherDist = br.EffectiveDistribution;
                                            bestHigherWasFromAltSkillBranch = wState.AliveTeammatesMask == fullAliveMask;
                                            bool samePosAndKoAsPrimary =
                                                wState.AliveTeammatesMask == nextPrimaryState.AliveTeammatesMask &&
                                                wState.TeleportedPlayersBits == nextPrimaryState.TeleportedPlayersBits &&
                                                wState.UnknownTeleportTeammatesBits == nextPrimaryState.UnknownTeleportTeammatesBits;
                                            string effectiveHigherCause = (samePosAndKoAsPrimary && !string.IsNullOrEmpty(inheritedCause))
                                                ? inheritedCause
                                                : (!string.IsNullOrEmpty(wCause)
                                                    ? wCause
                                                    : (!string.IsNullOrEmpty(br.SkillProvenanceNote) ? br.SkillProvenanceNote : "前序技能或状态变化"));
                                            bestHigherCauseLabel = effectiveHigherCause;
                                        }
                                    }
                                    // R4-H1: Compare branch LOWER BOUNDS (MinAttackProbabilityAcrossReachableStates) so a branch
                                    // with an earlier stacked defender (headline 90%, min 0%) accurately lowers the entry minimum!
                                    if (CompareEntryLowerBound(grouped, baselineEntry) < 0)
                                    {
                                        if (!hasReduction || CompareEntryLowerBound(grouped, worstReductionEntry) < 0)
                                        {
                                            worstReductionEntry = grouped;
                                            reductionState = wState;
                                        }
                                        hasReduction = true;
                                    }
                                }

                                if (unkBornEntry != null && IsStrictlyHigherOutcome(unkBornEntry, baselineEntry))
                                {
                                    if (bestHigherEntry == null || IsStrictlyHigherOutcome(unkBornEntry, bestHigherEntry))
                                    {
                                        bestHigherEntry = unkBornEntry;
                                        bestHigherState = wState;
                                        bestHigherDist = br.EffectiveDistribution;
                                        bestHigherWasFromAltSkillBranch = true;
                                        bestHigherCauseLabel = "铜盏仙鹤传送落点待确认";
                                    }
                                }
                            }

                            List<LandingDirectDamageSimulator.ExternalCombatEncounter> walkEncounters = null;
                            bool anyGrpActorHit = false;
                            bool walkActorFromUnknownBorn = false;

                            if (eval != null && eval.EncounterDefenderGroups != null)
                            {
                                for (int gi = 0; gi < eval.EncounterDefenderGroups.Count; gi++)
                                {
                                    var grp = eval.EncounterDefenderGroups[gi];
                                    if (grp == null || grp.Count == 0) continue;
                                    bool grpActorHit = false;
                                    ulong grpTmMask = unplacedExtraTmMask;
                                    for (int di = 0; di < grp.Count; di++)
                                    {
                                        long dpid = grp[di];
                                        if (dpid == localPlayerId)
                                        {
                                            if (!actorStealthNoCombat && !preWalkActorGuarDead) grpActorHit = true;
                                        }
                                        else if (teammateBitById.TryGetValue(dpid, out int tbit) && tbit >= 0 && tbit < 63)
                                            grpTmMask |= (1UL << tbit);
                                    }
                                    if (grpActorHit || grpTmMask != 0UL)
                                    {
                                        if (grpActorHit) anyGrpActorHit = true;
                                        walkEncounters ??= new List<LandingDirectDamageSimulator.ExternalCombatEncounter>(eval.EncounterDefenderGroups.Count + 1);
                                        walkEncounters.Add(new LandingDirectDamageSimulator.ExternalCombatEncounter(grpActorHit, grpTmMask));
                                    }
                                }
                            }
                            if (grouped != null && grouped.HasPositiveSupport && !actorStealthNoCombat && !preWalkActorGuarDead && !anyGrpActorHit)
                            {
                                walkEncounters ??= new List<LandingDirectDamageSimulator.ExternalCombatEncounter>(2);
                                walkEncounters.Add(new LandingDirectDamageSimulator.ExternalCombatEncounter(true, unplacedExtraTmMask));
                            }
                            if (unplacedExtraTmMask != 0UL)
                            {
                                walkEncounters ??= new List<LandingDirectDamageSimulator.ExternalCombatEncounter>(1);
                                walkEncounters.Add(new LandingDirectDamageSimulator.ExternalCombatEncounter(false, unplacedExtraTmMask));
                            }
                            if (unkBornEntry != null && unkBornEntry.HasPositiveSupport && !actorStealthNoCombat && !preWalkActorGuarDead)
                            {
                                walkActorFromUnknownBorn = true;
                            }
                            if (walkEncounters != null && walkEncounters.Count > 0)
                            {
                                RecordCombatWorldEncounters(wState, br.EffectiveActorLandId, walkEncounters.ToArray());
                            }
                            if (walkActorFromUnknownBorn)
                            {
                                RecordCombatWorldEncounters(wState, br.EffectiveActorLandId,
                                    new[] { new LandingDirectDamageSimulator.ExternalCombatEncounter(true, unplacedExtraTmMask) },
                                    forceActorUnk: true, actorKnownBornFallback: knownBornTiles != null && knownBornTiles.Count > 0);
                            }

                            if (eval != null && nextReachable.Count < MaxSimulatedStates)
                            {
                                AddEncounterDefenderKoStates(
                                    wState, legacyCraneBits, eval.EncounterDefenderGroups,
                                    teammateBitById, localPlayerId, trackedTeammates.Count, nextReachable);
                            }
                        }
                    }
                }

                // Codex #1 & #3 + V13-R1-H1: Propagate Piñata post-pass-through teammate KOs (replacing guaranteed-dead
                // teammates in nextReachable) AND widen teammate HP bounds in direct-damage frontier after movement combat!
                if (isPinata && ddStep.PossibleKoTeammateMask != 0UL)
                {
                    if (ddStep.GuaranteedKoTeammateMask != 0UL)
                    {
                        nextPrimaryState = nextPrimaryState.WithAliveMask(nextPrimaryState.AliveTeammatesMask & ~ddStep.GuaranteedKoTeammateMask);
                        var replaced = new HashSet<SkillSimulationState>();
                        foreach (var stKo in nextReachable)
                            replaced.Add(stKo.WithAliveMask(stKo.AliveTeammatesMask & ~ddStep.GuaranteedKoTeammateMask));
                        nextReachable = replaced;
                    }
                    var pinataMasks = ddStep.FeasibleDirectKoMasks;
                    if (pinataMasks != null && pinataMasks.Count > 0 && nextReachable.Count < MaxSimulatedStates)
                    {
                        var koSnapshot = new List<SkillSimulationState>(nextReachable);
                        for (int ki = 0; ki < koSnapshot.Count && nextReachable.Count < MaxSimulatedStates; ki++)
                        {
                            var stKo = koSnapshot[ki];
                            for (int fki = 0; fki < pinataMasks.Count && nextReachable.Count < MaxSimulatedStates; fki++)
                            {
                                ulong dropMask = pinataMasks[fki] & stKo.AliveTeammatesMask & fullAliveMask;
                                if (dropMask != 0UL)
                                    nextReachable.Add(stKo.WithAliveMask(stKo.AliveTeammatesMask & ~dropMask));
                            }
                        }
                    }
                }
                if (stepCombatWorlds != null && stepCombatWorlds.Count > 0)
                {
                    LandingDirectDamageSimulator.ApplyExternalCombatUncertainty(ddCtx, stepCombatWorlds);
                }

                // R4-L2: Re-verify bestHigherEntry strictly beats the completed baselineEntry before emitting conditional row!
                if (bestHigherEntry != null && baselineEntry != null && !IsStrictlyHigherOutcome(bestHigherEntry, baselineEntry))
                {
                    bestHigherEntry = null;
                }

                if (hasOverflowMerged)
                {
                    nextReachable.Add(overflowMerged);
                    if (!nextStateCauseMap.ContainsKey(overflowMerged))
                        nextStateCauseMap[overflowMerged] = "前序技能或状态变化";
                }
                primaryState = nextPrimaryState;
                reachableStates = nextReachable;
                stateCauseMap = nextStateCauseMap;

                if (baselineEntry != null)
                {
                    if (baselineEntry.BaselineIsExactCertain) baselineAnyCertain = true;
                    double effectiveMinP = baselineEntry.MinAttackProbabilityAcrossReachableStates;
                    double effectiveMinLogP = baselineEntry.MinAttackLogProbabilityAcrossReachableStates;
                    bool effectiveMinPos = baselineEntry.MinAcrossReachableHasPositiveSupport;
                    bool effectiveMinExact = baselineEntry.MinAcrossReachableIsExactCertain;
                    string effectiveRedWho = null;
                    bool effectiveIsReduction = false;
                    bool minChanged = false;

                    if (preWalkActorPossDead)
                    {
                        // V13-R1-H1: If an earlier or pre-walk skill can already KO the actor on a feasible history,
                        // this monster's movement attack is NOT guaranteed across all histories (min = 0)!
                        effectiveMinP = 0.0;
                        effectiveMinLogP = double.NegativeInfinity;
                        effectiveMinPos = false;
                        effectiveMinExact = false;
                        minChanged = true;
                    }
                    else if (hasReduction)
                    {
                        bool isTeammateKoReduction = reductionState.AliveTeammatesMask != fullAliveMask;
                        if (isTeammateKoReduction) anyEarlierCombatReduction = true;
                        effectiveRedWho = isTeammateKoReduction
                            ? FormatKnockedOutTeammatesLabel(trackedTeammates, fullAliveMask, reductionState.AliveTeammatesMask)
                            : null;
                        // R4-H1: Pull worstReductionEntry's lower-bound fields (honoring stacked earlier-seat defenders)!
                        effectiveMinP = worstReductionEntry != null ? worstReductionEntry.MinAttackProbabilityAcrossReachableStates : 0.0;
                        effectiveMinLogP = worstReductionEntry != null ? worstReductionEntry.MinAttackLogProbabilityAcrossReachableStates : double.NegativeInfinity;
                        effectiveMinPos = worstReductionEntry != null && worstReductionEntry.MinAcrossReachableHasPositiveSupport;
                        effectiveMinExact = worstReductionEntry != null && worstReductionEntry.MinAcrossReachableIsExactCertain;
                        effectiveIsReduction = isTeammateKoReduction;
                        minChanged = true;
                    }

                    // R3-H1 + R4-H1 + R5-H13: Reserve omitted-earlier-caster calculations strictly for genuinely
                    // missing roster entries (missingMonstersPossible), never for known later unplaced casters!
                    bool canMissingDisplace = missingMonstersPossible;
                    if (missingMonstersPossible && baselineEntry.HasPositiveSupport &&
                        (trackedTeammates.Count > 0 || (canMissingDisplace && CanMissingRosterDisplaceAnyPlayer(board, origSelf, candidateLandId, trackedTeammates, difficulty))))
                    {
                        bool holdsAcrossMissingRoster = CheckHoldsAcrossMissingRoster(
                            mi, item, board, orderedStates, origSelf, candidateLandId,
                            trackedTeammates, hypotheticalPlayers, difficulty, canMissingDisplace, fullAliveMask,
                            effectiveMinP, effectiveMinLogP, effectiveMinPos, GetOrEvaluate, knownBornTiles,
                            out double missingMinP, out double missingMinLogP, out bool missingMinPos);
                        if (missingMinP < effectiveMinP - 1e-12 || (!missingMinPos && effectiveMinPos) || (!holdsAcrossMissingRoster && effectiveMinExact))
                        {
                            effectiveMinP = Math.Min(effectiveMinP, missingMinP);
                            effectiveMinLogP = Math.Min(effectiveMinLogP, missingMinLogP);
                            effectiveMinPos = effectiveMinPos && missingMinPos;
                            effectiveMinExact = effectiveMinExact && holdsAcrossMissingRoster;
                            minChanged = true;
                        }
                    }

                    if (minChanged)
                    {
                        baselineEntry = CloneEntryWithReduction(
                            baselineEntry, effectiveRedWho, effectiveMinP, effectiveMinLogP,
                            effectiveMinPos, effectiveMinExact, isReduction: effectiveIsReduction);
                    }
                    entries.Add(baselineEntry);
                    if (baselineEntry.HasPositiveSupport) hasAnyPositiveSupport = true;
                    if (baselineEntry.HasEarlierStackedDefender) anyEarlierStackedDefender = true;
                    double p = Math.Max(0.0, Math.Min(1.0, baselineEntry.AttackProbability));
                    anyAttackProb += (1.0 - anyAttackProb) * p;
                }

                if (bestHigherEntry != null)
                {
                    // R4-L1 + R5-L1: Counterfactual check — restore baseline player positions & interception (primaryState)
                    // while keeping bestHigherDist's haste (including across in-place actor teleports such as 15->15!):
                    // if Swallow haste alone achieves the same outcome, attribute the increase to Swallow haste!
                    if (bestHigherWasFromAltSkillBranch &&
                        !string.IsNullOrEmpty(bestHigherCauseLabel) &&
                        bestHigherCauseLabel.Contains("铜盏仙鹤") &&
                        !string.IsNullOrEmpty(bestHigherEntry.SkillProvenanceNote) &&
                        bestHigherEntry.SkillProvenanceNote.Contains("迎宾燕") &&
                        bestHigherDist.CanMove)
                    {
                        int basePosActorLand = LandingThreatSkillSimulator.ResolvePlayerEffectiveLand(
                            board, origSelf, candidateLandId, primaryState.IsActorTeleported);
                        var basePosState = new SkillSimulationState(
                            primaryState.AliveTeammatesMask, primaryState.TeleportedPlayersBits,
                            bestHigherState.SwallowCertainFuture, bestHigherState.SwallowUncertainFuture,
                            primaryState.ActorCraneStrikes, primaryState.TeammateCraneStrikeNibbles,
                            primaryState.UnknownTeleportTeammatesBits, primaryState.ActorCraneStrikesMaxRisk,
                            primaryState.ActorUnknownBornCraneTiles, primaryState.ActorUnplacedCraneStrikes);
                        var basePosEval = GetOrEvaluate(mi, basePosState, bestHigherDist, basePosActorLand);
                        bool baseUnkTmAffect = CanUnknownTeammateBornInterceptEncounter(
                            board, item, basePosEval, bestHigherDist, basePosActorLand,
                            origSelf, trackedTeammates, GetPlayersFor(basePosState), localPlayerIdx, localPlayerId,
                            basePosState, knownBornTiles, out _, out _, out _, out _);
                        var basePosGrouped = BuildGroupedEntry(
                            item, basePosEval, bestHigherDist, bestHigherEntry.SkillProvenanceNote,
                            primaryState.IsActorTeleported, primaryState.IsActorTeleportDestinationUnknown,
                            baseUnkTmAffect);
                        if (basePosGrouped != null && !IsStrictlyHigherOutcome(bestHigherEntry, basePosGrouped))
                        {
                            bestHigherCauseLabel = "迎宾燕加速触发";
                        }
                    }
                    if (bestHigherEntry.HasPositiveSupport) hasAnyPositiveSupport = true;
                    string koWho = bestHigherWasFromAltSkillBranch
                        ? (!string.IsNullOrEmpty(bestHigherCauseLabel) ? bestHigherCauseLabel : "前序技能或状态变化")
                        : FormatKnockedOutTeammatesLabel(trackedTeammates, fullAliveMask, bestHigherState.AliveTeammatesMask);
                    conditionalThreats.Add(new LandingConditionalThreatEntry(
                        bestHigherEntry.MonsterId,
                        bestHigherEntry.MonsterName,
                        bestHigherEntry.ActionOrderRank,
                        bestHigherEntry.DistanceSteps,
                        bestHigherEntry.AttackProbability,
                        bestHigherEntry.HasPositiveSupport,
                        bestHigherEntry.IsExactCertain,
                        koWho,
                        bestHigherEntry.LogAttackProbability,
                        bestHigherEntry.HasEarlierStackedDefender,
                        bestHigherEntry.DistanceBreakdowns,
                        bestHigherEntry.SkillProvenanceNote)
                    {
                        SourceMonsterIndex = bestHigherEntry.SourceMonsterIndex
                    });
                }
            }

            // R5-H4 + R5-M1 + R5-M2 + R6-L2 + V13-R1-M1: Unify Crane damage, lethality, AND teleport certainty strictly
            // from histories where Crane actually strikes the living actor (ddRes), so an actor already killed by an
            // earlier skill never gets a phantom "will teleport, damage immune" notice!
            LandingThreatSkillSimulator.EvaluateExactActorCraneTelemetry(
                board, orderedStates, origSelf, candidateLandId, origSelf.BornLandId, difficulty,
                out bool exactWillTp, out bool exactTpUncertain, out _, out string exactCasterName,
                out _, out _, out bool exactPosUnc, out bool exactCastUnc);
            var ddRes = LandingDirectDamageSimulator.FinalizeResult(ddCtx);
            if (!ddRes.CranePossibleTeleport)
            {
                willBeTeleportedByCrane = false;
                craneTeleportUncertain = false;
                craneTeleportLethalRisk = false;
                craneTeleportLethalCertain = false;
            }
            else
            {
                willBeTeleportedByCrane = exactWillTp && ddRes.CraneWillTeleport;
                craneTeleportUncertain = !willBeTeleportedByCrane && (exactTpUncertain || ddRes.CranePossibleTeleport);
                craneTeleportLethalRisk = ddRes.HasCraneHit && ddRes.CraneLethalRisk;
                craneTeleportLethalCertain = ddRes.HasCraneHit && ddRes.CraneLethalCertain;
            }
            int craneMinDmg = ddRes.HasCraneHit ? ddRes.CraneHitMinDamage : 0;
            int craneMaxDmg = ddRes.HasCraneHit ? ddRes.CraneHitMaxDamage : 0;
            if (!string.IsNullOrEmpty(exactCasterName))
                craneCasterName = exactCasterName;

            if (actorStealthNoCombat)
            {
                hasUnresolved = hasUnplacedPossibleCrane ||
                                craneTeleportUncertain ||
                                (willBeTeleportedByCrane && !reportActorHasBorn) ||
                                ddRes.HasUnresolved ||
                                (missingMonstersPossible && (difficulty < 0 || difficulty >= MonsterDiceModel.CraneTeleportMinDifficulty));
                hasOtherUnresolved = hasUnresolved;
                reachableUnplacedNames = null;
            }
            else if (anyUnplacedTeammateHit &&
                     (ddRes.HasUncertainDirectDamage || ddRes.HasUnresolved || craneTeleportUncertain || conditionalThreats.Count > 0))
            {
                // R5-M2: Retain uncertainty when a reachable unplaced teammate encounter alters a later skill or threat.
                hasUnresolved = true;
                hasOtherUnresolved = true;
            }

            bool hasReachableUnplacedCombatant = reachableUnplacedNames != null && reachableUnplacedNames.Count > 0;
            string reachableUnplacedLabel = hasReachableUnplacedCombatant ? string.Join("、", reachableUnplacedNames) : string.Empty;

            return FinalizeCandidateSummary(
                board, eligibleMonsters, orderedStates, hypotheticalPlayers, trackedTeammates, teammateBitById,
                localPlayerIdx, localPlayerId, origSelf, candidateSpec, fullAliveMask, initialState,
                entries, conditionalThreats, anyAttackProb, baselineAnyCertain, hasAnyPositiveSupport,
                anyEarlierStackedDefender, anyEarlierCombatReduction, hasUnresolved, unresolvedRoster,
                missingMonstersPossible,
                willBeTeleportedByCrane, craneTeleportUncertain, craneTeleportLethalRisk, craneTeleportLethalCertain, craneCasterName,
                needCrimeQualification, preActionStatesByMonster, playersByPosKeyCache,
                difficulty, isTeammateActor, actorDisplayLabel, maxDisplayEntries, GetOrEvaluate, knownBornTiles, reportActorHasBorn,
                exactPosUnc, exactCastUnc, ddRes, ddStepsByMonster, actorStealthNoCombat, hasUnplacedPossibleCrane, craneMinDmg, craneMaxDmg,
                hasReachableUnplacedCombatant, reachableUnplacedLabel, hasOtherUnresolved);
        }

        private static LandingTileThreatSummary FinalizeCandidateSummary(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            MonsterState[] orderedStates,
            List<TrackedPlayer> hypotheticalPlayers,
            List<TrackedPlayer> trackedTeammates,
            Dictionary<long, int> teammateBitById,
            int localPlayerIdx,
            long localPlayerId,
            TrackedPlayer origSelf,
            LandingCandidateSpec candidateSpec,
            ulong fullAliveMask,
            SkillSimulationState initialState,
            List<LandingMonsterThreatEntry> entries,
            List<LandingConditionalThreatEntry> conditionalThreats,
            double anyAttackProb,
            bool baselineAnyCertain,
            bool hasAnyPositiveSupport,
            bool anyEarlierStackedDefender,
            bool anyEarlierCombatReduction,
            bool hasUnresolved,
            bool unresolvedRoster,
            bool missingMonstersPossible,
            bool willBeTeleportedByCrane,
            bool craneTeleportUncertain,
            bool craneTeleportLethalRisk,
            bool craneTeleportLethalCertain,
            string craneCasterName,
            bool needCrimeQualification,
            List<HashSet<SkillSimulationState>> preActionStatesByMonster,
            Dictionary<(ulong Mask, uint TpBits, uint UnkTmBits), List<TrackedPlayer>> playersByPosKeyCache,
            int difficulty,
            bool isTeammateActor,
            string actorDisplayLabel,
            int maxDisplayEntries,
            Func<int, SkillSimulationState, MonsterStepDistribution, int, FirstContactEvaluation> getOrEvaluate,
            IReadOnlyList<int> knownBornTiles,
            bool reportActorHasBorn = true,
            bool cranePosUncertain = false,
            bool craneCastUncertain = true,
            DirectDamageSimulationResult ddRes = null,
            DirectDamageStepFeedback[] ddStepsByMonster = null,
            bool actorStealthNoCombat = false,
            bool hasUnplacedPossibleCrane = false,
            int craneMinDmgOverride = -1,
            int craneMaxDmgOverride = -1,
            bool hasReachableUnplacedCombatant = false,
            string reachableUnplacedCombatantLabel = null,
            bool hasOtherUnresolved = false)
        {
            int candidateLandId = candidateSpec.LandId;
            var dpMemo = new Dictionary<(int MonsterIdx, SkillSimulationState State), (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit)>();
            int dpWorkBudget = 2048;
            bool dpBudgetExhausted = false;
            var trackedDp = entries.Count > 0
                ? EvaluateWorstCaseRemaining(
                    0, initialState, board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                    trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty,
                    getOrEvaluate, dpMemo, ref dpWorkBudget, ref dpBudgetExhausted, knownBornTiles, ddStepsByMonster)
                : (MaxSurvival: 1.0, GuaranteedHit: false, AnyPositiveHit: false);
            if (dpBudgetExhausted)
            {
                hasUnresolved = true;
                hasOtherUnresolved = true;
            }

            double maxSurvivalAcrossHistories = trackedDp.MaxSurvival;
            bool allHistoriesGuaranteedHit = entries.Count > 0 && trackedDp.GuaranteedHit;
            bool allHistoriesHavePositiveHit = entries.Count > 0 && trackedDp.AnyPositiveHit;

            bool missingCranePossible = missingMonstersPossible && (difficulty < 0 || difficulty >= MonsterDiceModel.CraneTeleportMinDifficulty);
            bool actorBornValid = reportActorHasBorn && origSelf != null && origSelf.BornLandId >= 0 && board.Contains(origSelf.BornLandId);
            bool missingCraneDisplacesActor = missingCranePossible && (!actorBornValid || origSelf.BornLandId != candidateLandId);

            // R5-H13: Only genuinely missing roster entries (missingMonstersPossible) can act BEFORE rank 1!
            if (entries.Count > 0 && missingMonstersPossible && (trackedTeammates.Count > 0 || missingCraneDisplacesActor))
            {
                // R1-H4: When roster is incomplete on a crane-capable difficulty, an omitted earlier crane could
                // displace the actor (or teammates) before any known attacker rolls!
                if (missingCraneDisplacesActor && !actorBornValid)
                {
                    maxSurvivalAcrossHistories = 1.0;
                    allHistoriesGuaranteedHit = false;
                    allHistoriesHavePositiveHit = false;
                }
                else
                {
                    bool anyTeammateUnknownSpawn = false;
                    if (missingCranePossible)
                    {
                        for (int ti = 0; ti < trackedTeammates.Count; ti++)
                        {
                            if (trackedTeammates[ti].BornLandId < 0 || !board.Contains(trackedTeammates[ti].BornLandId))
                            {
                                anyTeammateUnknownSpawn = true;
                                break;
                            }
                        }
                    }

                    if (anyTeammateUnknownSpawn)
                    {
                        maxSurvivalAcrossHistories = 1.0;
                        allHistoriesGuaranteedHit = false;
                        allHistoriesHavePositiveHit = false;
                    }
                    else
                    {
                        uint actorTpBit = missingCraneDisplacesActor ? 1u : 0u;
                        if (trackedTeammates.Count <= 6)
                        {
                            for (ulong subMask = 0UL; subMask <= fullAliveMask; subMask++)
                            {
                                var tpMasks = missingCranePossible
                                    ? BuildMissingCraneTeleportMasks(board, trackedTeammates, subMask, actorTpBit)
                                    : (subMask < fullAliveMask ? new List<uint> { 0u } : null);
                                if (tpMasks == null) continue;
                                for (int tpi = 0; tpi < tpMasks.Count; tpi++)
                                {
                                    uint tpBits = tpMasks[tpi];
                                    if (subMask == fullAliveMask && tpBits == 0u) continue;
                                    var subDp = EvaluateWorstCaseRemaining(
                                        0, new SkillSimulationState(subMask, tpBits, 0UL), board, eligibleMonsters, orderedStates,
                                        origSelf, candidateLandId, trackedTeammates, hypotheticalPlayers, teammateBitById,
                                        localPlayerId, difficulty, getOrEvaluate, dpMemo, ref dpWorkBudget, ref dpBudgetExhausted, knownBornTiles, ddStepsByMonster);
                                    if (dpBudgetExhausted)
                                    {
                                        hasUnresolved = true;
                                        hasOtherUnresolved = true;
                                    }
                                    if (subDp.MaxSurvival > maxSurvivalAcrossHistories)
                                        maxSurvivalAcrossHistories = subDp.MaxSurvival;
                                    allHistoriesGuaranteedHit = allHistoriesGuaranteedHit && subDp.GuaranteedHit;
                                    allHistoriesHavePositiveHit = allHistoriesHavePositiveHit && subDp.AnyPositiveHit;
                                }
                            }
                        }
                        else
                        {
                            maxSurvivalAcrossHistories = 1.0;
                            allHistoriesGuaranteedHit = false;
                            allHistoriesHavePositiveHit = false;
                        }
                    }
                }
            }

            bool isAnyAttackExactCertain = allHistoriesGuaranteedHit;
            double minAnyAttackProb = entries.Count == 0 ? 0.0 : Math.Max(0.0, Math.Min(1.0, 1.0 - maxSurvivalAcrossHistories));
            if (isAnyAttackExactCertain)
            {
                anyAttackProb = 1.0;
                minAnyAttackProb = 1.0;
            }
            else
            {
                anyAttackProb = Math.Max(0.0, Math.Min(1.0, anyAttackProb));
            }
            double trackedMinAnyAttackProb = entries.Count == 0 ? 0.0 : Math.Max(0.0, Math.Min(1.0, 1.0 - trackedDp.MaxSurvival));
            if (!anyEarlierStackedDefender && !hasUnresolved &&
                (trackedMinAnyAttackProb < anyAttackProb - 1e-12 || (!trackedDp.AnyPositiveHit && hasAnyPositiveSupport)))
            {
                anyEarlierCombatReduction = true;
            }

            string qualificationNote = actorStealthNoCombat
                ? ((eligibleMonsters.Count > 0 || hasUnplacedPossibleCrane) ? "按当前隐匿/免战状态估算" : string.Empty)
                : (needCrimeQualification
                    ? BuildExactCrimeQualificationNote(
                        board, eligibleMonsters, orderedStates, hypotheticalPlayers, trackedTeammates, teammateBitById,
                        playersByPosKeyCache, preActionStatesByMonster, fullAliveMask,
                        localPlayerIdx, localPlayerId, candidateLandId, origSelf, difficulty)
                    : string.Empty);
            bool isConditionalStatus = !string.IsNullOrEmpty(qualificationNote);
            int craneMinDmg, craneMaxDmg;
            if (craneMinDmgOverride >= 0 && craneMaxDmgOverride >= 0)
            {
                craneMinDmg = craneMinDmgOverride;
                craneMaxDmg = craneMaxDmgOverride;
            }
            else
            {
                MonsterDiceModel.GetFeasibleCraneDamageBounds(origSelf, out craneMinDmg, out craneMaxDmg);
            }
            // R3-M2: Resolve Crane caster attribution strictly from Cranes that actually hit in ddRes.Entries:
            // name a single caster only when exactly one Crane contributes; use multi-Crane neutral label when >=2 contribute!
            string resolvedCraneCaster = craneCasterName;
            if (ddRes != null && ddRes.Entries != null)
            {
                int craneHitEntryCount = 0;
                string singleCraneName = null;
                for (int ci = 0; ci < ddRes.Entries.Count; ci++)
                {
                    if (ddRes.Entries[ci].HeroId == MonsterDiceModel.HeroIdCrane_1045)
                    {
                        craneHitEntryCount++;
                        if (craneHitEntryCount == 1) singleCraneName = ddRes.Entries[ci].MonsterName;
                    }
                }
                if (craneHitEntryCount >= 2)
                    resolvedCraneCaster = "多只铜盏仙鹤";
                else if (craneHitEntryCount == 1 && !string.IsNullOrEmpty(singleCraneName))
                    resolvedCraneCaster = singleCraneName;
            }
            string craneNote = BuildCraneTeleportNote(
                willBeTeleportedByCrane, craneTeleportUncertain, craneTeleportLethalRisk, craneTeleportLethalCertain,
                resolvedCraneCaster, actorHasBorn: actorBornValid,
                minDmgPerStrike: craneMinDmg, maxDmgPerStrike: craneMaxDmg,
                hasPositionUncertainty: cranePosUncertain, hasCastGateUncertainty: craneCastUncertain);

            entries.Sort(CompareThreatEntries);
            conditionalThreats.Sort(CompareConditionalEntries);

            var rawSummary = new LandingTileThreatSummary(
                candidateLandId,
                entries,
                conditionalThreats,
                anyAttackProb,
                hasAnyPositiveSupport,
                isAnyAttackExactCertain,
                anyEarlierStackedDefender,
                hasUnresolved,
                isConditionalStatus,
                qualificationNote,
                formattedCardText: string.Empty,
                hasEarlierCombatReduction: anyEarlierCombatReduction,
                fullCardText: null,
                minAnyAttackProbability: minAnyAttackProb,
                minAnyAttackHasPositiveSupport: allHistoriesHavePositiveHit && hasAnyPositiveSupport,
                baselineAnyAttackIsExactCertain: baselineAnyCertain,
                candidateKind: candidateSpec.Kind,
                isTeammateActor: isTeammateActor,
                actorDisplayLabel: actorDisplayLabel,
                willBeTeleportedByCrane: willBeTeleportedByCrane,
                craneTeleportUncertain: craneTeleportUncertain,
                craneTeleportLethalRisk: craneTeleportLethalRisk,
                craneTeleportNote: craneNote,
                craneTeleportLethalCertain: craneTeleportLethalCertain,
                directDamageEntries: ddRes != null ? ddRes.Entries : null,
                totalDirectDamageMin: ddRes != null ? ddRes.TotalMinDamage : 0,
                totalDirectDamageMax: ddRes != null ? ddRes.TotalMaxDamage : 0,
                hasAnyDirectDamage: ddRes != null && ddRes.HasAnyDirectDamage,
                hasCertainDirectDamage: ddRes != null && ddRes.HasCertainDirectDamage,
                hasUncertainDirectDamage: ddRes != null && ddRes.HasUncertainDirectDamage,
                directDamageLethalRisk: ddRes != null && ddRes.LethalRisk,
                directDamageLethalCertain: ddRes != null && ddRes.LethalCertain)
            {
                CraneJointMinDamage = (ddRes != null && ddRes.HasCraneHit) ? ddRes.CraneHitMinDamage : -1,
                CraneJointMaxDamage = (ddRes != null && ddRes.HasCraneHit) ? ddRes.CraneHitMaxDamage : -1,
                CraneJointCasterLabel = resolvedCraneCaster,
                HasReachableUnplacedCombatant = hasReachableUnplacedCombatant,
                ReachableUnplacedCombatantLabel = reachableUnplacedCombatantLabel,
                HasOtherUnresolvedThreats = hasOtherUnresolved
            };

            return WithFormattedCard(rawSummary, maxDisplayEntries);
        }

        private static (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit) EvaluateWorstCaseRemaining(
            int monsterIdx,
            SkillSimulationState state,
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            MonsterState[] orderedStates,
            TrackedPlayer origSelf,
            int candidateLandId,
            List<TrackedPlayer> trackedTeammates,
            List<TrackedPlayer> hypotheticalPlayers,
            Dictionary<long, int> teammateBitById,
            long localPlayerId,
            int difficulty,
            Func<int, SkillSimulationState, MonsterStepDistribution, int, FirstContactEvaluation> getOrEvaluate,
            Dictionary<(int MonsterIdx, SkillSimulationState State), (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit)> memo,
            ref int dpBudget,
            ref bool dpBudgetExhausted,
            IReadOnlyList<int> knownBornTiles = null,
            DirectDamageStepFeedback[] ddStepsByMonster = null)
        {
            if (monsterIdx >= eligibleMonsters.Count)
                return (1.0, false, false);

            var key = (monsterIdx, state);
            if (memo.TryGetValue(key, out var cached))
                return cached;

            // R3-M13: Share a strict work budget across recursive worst-case paths so disjoint Swallow/KO trees
            // stay bounded in both CPU and memory, returning conservative unresolved survival if exhausted!
            if (dpBudget <= 0)
            {
                dpBudgetExhausted = true;
                return (1.0, false, false);
            }
            dpBudget--;

            var ddStep = ddStepsByMonster != null && monsterIdx < ddStepsByMonster.Length ? ddStepsByMonster[monsterIdx] : default;
            bool isPinata = eligibleMonsters[monsterIdx].EvalState.HeroId == MonsterDiceModel.HeroIdPinata_1040;
            if (!isPinata && (ddStep.ActorGuaranteedDead || ddStep.ActorPossibleDead))
            {
                var actorDead = (1.0, false, false);
                memo[key] = actorDead;
                return actorDead;
            }
            ulong preWalkGuarKo = isPinata ? 0UL : ddStep.GuaranteedKoTeammateMask;
            var preWalkFeasibleKoMasks = isPinata ? null : ddStep.FeasibleDirectKoMasks;
            ulong trackedAliveBits = trackedTeammates.Count == 0 ? 0UL : ((1UL << trackedTeammates.Count) - 1UL);

            int dpPreHp = ddStep.PreStepActorMaxHp;
            bool dpPreShield = ddStep.PreStepActorMayHaveShield;
            if (ddStep.PreStepActorHasHp && ddStep.PreStepActorBoundsByLand != null)
            {
                int stActorLand = LandingThreatSkillSimulator.ResolvePlayerEffectiveLand(board, origSelf, candidateLandId, state.IsActorTeleported);
                if (ddStep.PreStepActorBoundsByLand.TryGetValue(stActorLand, out var lb))
                {
                    dpPreHp = lb.MaxHp;
                    dpPreShield = lb.MayHaveShield;
                }
            }
            var branches = LandingThreatSkillSimulator.EvaluatePreRollBranchesWithPreStepActor(
                board, orderedStates, monsterIdx, state, origSelf, candidateLandId,
                trackedTeammates, hypotheticalPlayers, difficulty, memo.Count, knownBornTiles,
                dpPreHp, ddStep.PreStepActorHasHp, dpPreShield);

            (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit) combined = (0.0, true, true);
            bool hasCombined = false;

            for (int bi = 0; bi < branches.Count; bi++)
            {
                var br = branches[bi];
                // V13-R1-H1: A branch where Crane guarantees actor death cannot experience subsequent movement combat!
                if (br.ActorTeleportLethalCertain)
                {
                    var deadBr = (1.0, false, false);
                    combined = hasCombined ? MergeWorstCase(combined, deadBr) : deadBr;
                    hasCombined = true;
                    continue;
                }
                var effPost = preWalkGuarKo != 0UL
                    ? br.PostState.WithAliveMask(br.PostState.AliveTeammatesMask & ~preWalkGuarKo)
                    : br.PostState;
                var brWorst = EvaluateSingleBranchWorstCase(
                    monsterIdx, br, effPost, board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                    trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty,
                    getOrEvaluate, memo, ref dpBudget, ref dpBudgetExhausted, knownBornTiles, ddStepsByMonster, state);
                combined = hasCombined ? MergeWorstCase(combined, brWorst) : brWorst;
                hasCombined = true;

                if (preWalkFeasibleKoMasks != null && preWalkFeasibleKoMasks.Count > 0)
                {
                    var seenDrops = new HashSet<ulong>();
                    for (int fki = 0; fki < preWalkFeasibleKoMasks.Count; fki++)
                    {
                        ulong dropMask = preWalkFeasibleKoMasks[fki] & effPost.AliveTeammatesMask & trackedAliveBits;
                        if (dropMask == 0UL || !seenDrops.Add(dropMask)) continue;
                        var altPost = effPost.WithAliveMask(effPost.AliveTeammatesMask & ~dropMask);
                        var altWorst = EvaluateSingleBranchWorstCase(
                            monsterIdx, br, altPost, board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                            trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty,
                            getOrEvaluate, memo, ref dpBudget, ref dpBudgetExhausted, knownBornTiles, ddStepsByMonster, state);
                        combined = MergeWorstCase(combined, altWorst);
                    }
                }
            }

            if (!hasCombined) combined = (1.0, false, false);
            memo[key] = combined;
            return combined;
        }

        private static (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit) EvaluateSingleBranchWorstCase(
            int monsterIdx,
            TurnPreRollBranch br,
            SkillSimulationState postState,
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            MonsterState[] orderedStates,
            TrackedPlayer origSelf,
            int candidateLandId,
            List<TrackedPlayer> trackedTeammates,
            List<TrackedPlayer> hypotheticalPlayers,
            Dictionary<long, int> teammateBitById,
            long localPlayerId,
            int difficulty,
            Func<int, SkillSimulationState, MonsterStepDistribution, int, FirstContactEvaluation> getOrEvaluate,
            Dictionary<(int MonsterIdx, SkillSimulationState State), (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit)> memo,
            ref int dpBudget,
            ref bool dpBudgetExhausted,
            IReadOnlyList<int> knownBornTiles = null,
            DirectDamageStepFeedback[] ddStepsByMonster = null,
            SkillSimulationState? preStepState = null)
        {
            var item = eligibleMonsters[monsterIdx];
            var ddStep = ddStepsByMonster != null && monsterIdx < ddStepsByMonster.Length ? ddStepsByMonster[monsterIdx] : default;
            bool isPinata = item.EvalState.HeroId == MonsterDiceModel.HeroIdPinata_1040;
            var contState = (isPinata && ddStep.GuaranteedKoTeammateMask != 0UL)
                ? postState.WithAliveMask(postState.AliveTeammatesMask & ~ddStep.GuaranteedKoTeammateMask)
                : postState;
            uint contExtraKoBits = (ddStepsByMonster != null && item.EvalState.HeroId == MonsterDiceModel.HeroIdCrane_1045)
                ? 0u
                : br.CraneStruckTeammateBits;

            // Precompute continuation across all plausible crane-struck & feasible Piñata teammate KO subsets (Codex #2 & #3, V13-R1-H1).
            var noEncounter = WorstCaseAcrossCraneStruckKOs(
                monsterIdx + 1, contState, contExtraKoBits, trackedTeammates.Count,
                board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty,
                getOrEvaluate, memo, ref dpBudget, ref dpBudgetExhausted, knownBornTiles, ddStepsByMonster);
            if (isPinata && ddStep.FeasibleDirectKoMasks != null && ddStep.FeasibleDirectKoMasks.Count > 0)
            {
                ulong trackedAliveBits = trackedTeammates.Count == 0 ? 0UL : ((1UL << trackedTeammates.Count) - 1UL);
                var seenPinataDrops = new HashSet<ulong>();
                for (int fki = 0; fki < ddStep.FeasibleDirectKoMasks.Count; fki++)
                {
                    ulong dropMask = ddStep.FeasibleDirectKoMasks[fki] & contState.AliveTeammatesMask & trackedAliveBits;
                    if (dropMask == 0UL || !seenPinataDrops.Add(dropMask)) continue;
                    var altCont = WorstCaseAcrossCraneStruckKOs(
                        monsterIdx + 1, contState.WithAliveMask(contState.AliveTeammatesMask & ~dropMask),
                        contExtraKoBits, trackedTeammates.Count,
                        board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                        trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty,
                        getOrEvaluate, memo, ref dpBudget, ref dpBudgetExhausted, knownBornTiles, ddStepsByMonster);
                    noEncounter = MergeWorstCase(noEncounter, altCont);
                }
            }

            bool dpLonelyCanReachAnyOrigin = !br.IsUnplacedLonelyPerOrigin ||
                br.LonelyNoHasteDistribution.MaxSteps >= 1 ||
                br.LonelyWithHasteDistribution.MaxSteps > MonsterDiceModel.LonelySafeRadius;
            if (item.IsUnplacedCombatant && br.EffectiveDistribution.CanMove && dpLonelyCanReachAnyOrigin)
            {
                List<int> dpSwallowOrigins = br.GainedSwallowHaste
                    ? CollectEarlierPlacedSwallowOrigins(board, orderedStates, monsterIdx, difficulty)
                    : null;
                var dpPreState = preStepState ?? postState;
                ulong dpOwnKilled = dpPreState.AliveTeammatesMask & ~postState.AliveTeammatesMask;
                var dpRequiredOrigins = BuildUnplacedRequiredOrigins(
                    board, item.EvalState, br, dpPreState, trackedTeammates, dpOwnKilled, dpSwallowOrigins, out bool dpOriginsImpossible);
                if (!dpOriginsImpossible)
                {
                    var dpPlayers = BuildPlayersForState(board, hypotheticalPlayers, trackedTeammates, -1, origSelf, candidateLandId, postState);
                    for (int ti = 0; ti < trackedTeammates.Count && ti < 10; ti++)
                    {
                        if (!CanUnplacedCombatantReachTeammate(
                                board, item.EvalState, br, postState, dpPlayers,
                                trackedTeammates[ti], ti, knownBornTiles, dpRequiredOrigins, localPlayerId))
                        {
                            continue;
                        }
                        var koDp = EvaluateWorstCaseRemaining(
                            monsterIdx + 1, postState.WithAliveMask(postState.AliveTeammatesMask & ~(1UL << ti)),
                            board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                            trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty,
                            getOrEvaluate, memo, ref dpBudget, ref dpBudgetExhausted, knownBornTiles, ddStepsByMonster);
                        if (koDp.MaxSurvival > noEncounter.MaxSurvival) noEncounter.MaxSurvival = koDp.MaxSurvival;
                        noEncounter.GuaranteedHit = noEncounter.GuaranteedHit && koDp.GuaranteedHit;
                        noEncounter.AnyPositiveHit = noEncounter.AnyPositiveHit && koDp.AnyPositiveHit;
                    }
                }
            }

            if (!item.CanInitiateCombat || !br.EffectiveDistribution.CanMove)
                return noEncounter;

            var eval = getOrEvaluate(monsterIdx, postState, br.EffectiveDistribution, br.EffectiveActorLandId);
            bool unkTmCanAffect = CanUnknownTeammateBornInterceptEncounter(
                board, item, eval, br.EffectiveDistribution, br.EffectiveActorLandId,
                origSelf, trackedTeammates, hypotheticalPlayers, -1, localPlayerId,
                postState, knownBornTiles,
                out bool hasTightUnkTmMin, out double tightUnkTmMinP, out _, out bool tightUnkTmMinPos);
            var grouped = BuildGroupedEntry(
                item, eval, br.EffectiveDistribution,
                br.SkillProvenanceNote, postState.IsActorTeleported,
                postState.IsActorTeleportDestinationUnknown,
                unkTmCanAffect && !hasTightUnkTmMin);
            // R1-H3 + R6-H2: Only lower survival bounds for unknown-Born teleported teammates when at least one
            // feasible teammate Born destination actually intercepts THIS monster's encounter with the actor!
            bool monsterUnresolved = item.EvalState.HasUnresolvedCombatState ||
                                     postState.IsActorTeleportDestinationUnknown ||
                                     (unkTmCanAffect && !hasTightUnkTmMin);

            if (grouped != null && grouped.IsExactCertain && !monsterUnresolved && !unkTmCanAffect && !eval.HasUnresolvedHorizon)
                return (0.0, true, true);

            double totalEncounterProb = 0.0;
            double totalEncounterPathMass = 0.0;
            double totalSurv = 0.0;
            bool allBranchesGuaranteed = true;
            bool anyBranchPositive = false;
            bool anyShortRoll = false;
            bool anyOutcomeMass = false;
            var postCapWorst = noEncounter;

            for (int gi = 0; gi < eval.EncounterGroupOutcomes.Count; gi++)
            {
                var ego = eval.EncounterGroupOutcomes[gi];
                double groupProb = 0.0;
                double groupPathMass = 0.0;
                bool groupHasPos = false;
                for (int si = 0; si < ego.StepArrivals.Count; si++)
                {
                    var st = ego.StepArrivals[si];
                    if (!st.HasPositiveSupport) continue;
                    groupPathMass += st.PathProbability;
                    if (st.DistanceSteps <= 0 || st.DistanceSteps > br.EffectiveDistribution.MaxSteps)
                    {
                        anyShortRoll = true;
                        continue;
                    }
                    double r = br.EffectiveDistribution.ProbabilityAtLeast(st.DistanceSteps);
                    if (r < 1.0) anyShortRoll = true;
                    if (r > 0.0)
                    {
                        groupProb += st.PathProbability * r;
                        groupHasPos = true;
                    }
                }

                (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit) branchWorst;
                if (ego.ContainsTarget && !ego.HasEarlierStackedDefender)
                {
                    branchWorst = (0.0, true, true);
                }
                else
                {
                    branchWorst = WorstCaseAcrossDefenderGroupKOs(
                        monsterIdx + 1, postState, contExtraKoBits, ego.DefenderIds,
                        teammateBitById, localPlayerId, trackedTeammates.Count,
                        board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                        trackedTeammates, hypotheticalPlayers, difficulty, getOrEvaluate, memo, noEncounter,
                        ref dpBudget, ref dpBudgetExhausted, knownBornTiles, ddStepsByMonster);
                }

                if (ego.HasPostCapArrival && eval.HasUnresolvedHorizon)
                {
                    var pcWorst = WorstCaseAcrossDefenderGroupKOs(
                        monsterIdx + 1, postState, contExtraKoBits, ego.DefenderIds,
                        teammateBitById, localPlayerId, trackedTeammates.Count,
                        board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                        trackedTeammates, hypotheticalPlayers, difficulty, getOrEvaluate, memo, noEncounter,
                        ref dpBudget, ref dpBudgetExhausted, knownBornTiles, ddStepsByMonster);
                    postCapWorst = MergeWorstCase(postCapWorst, pcWorst);
                }

                if (groupHasPos)
                {
                    anyOutcomeMass = true;
                    totalEncounterProb += groupProb;
                    totalEncounterPathMass += groupPathMass;
                    totalSurv += groupProb * branchWorst.MaxSurvival;
                    allBranchesGuaranteed = allBranchesGuaranteed && branchWorst.GuaranteedHit;
                    anyBranchPositive = anyBranchPositive || branchWorst.AnyPositiveHit;
                }
            }

            double missProb = Math.Max(0.0, 1.0 - totalEncounterProb);
            // Carry explicit positive miss support rather than relying solely on 1e-12 cutoff (Codex #3).
            bool hasExactPathEscape = !eval.AllPathsHitTarget && totalEncounterPathMass < 1.0;
            bool hasMissMass = !anyOutcomeMass ||
                               missProb > 0.0 ||
                               anyShortRoll ||
                               eval.HasUnresolvedHorizon ||
                               hasExactPathEscape;
            if (hasMissMass)
            {
                (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit) missWorst = eval.HasUnresolvedHorizon
                    ? (postCapWorst.MaxSurvival, false, postCapWorst.AnyPositiveHit)
                    : noEncounter;
                totalSurv += missProb * missWorst.MaxSurvival;
                allBranchesGuaranteed = allBranchesGuaranteed && missWorst.GuaranteedHit;
                anyBranchPositive = anyBranchPositive || (missProb > 0.0 && missWorst.AnyPositiveHit);
            }

            if (allBranchesGuaranteed) totalSurv = 0.0;
            else totalSurv = Math.Max(0.0, Math.Min(1.0, totalSurv));

            var result = (totalSurv, allBranchesGuaranteed, anyBranchPositive);
            if (monsterUnresolved)
            {
                result = MergeWorstCase(result, noEncounter);
            }
            else if (unkTmCanAffect && hasTightUnkTmMin)
            {
                double altSurv = Math.Max(0.0, Math.Min(1.0, (1.0 - tightUnkTmMinP) * noEncounter.MaxSurvival + tightUnkTmMinP * 0.0));
                var altRes = (MaxSurvival: altSurv, GuaranteedHit: false, AnyPositiveHit: tightUnkTmMinPos || noEncounter.AnyPositiveHit);
                result = MergeWorstCase(result, altRes);
            }
            return result;
        }

        private static (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit) WorstCaseAcrossCraneStruckKOs(
            int nextMonsterIdx,
            SkillSimulationState postState,
            uint craneStruckBits,
            int teammateCount,
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            MonsterState[] orderedStates,
            TrackedPlayer origSelf,
            int candidateLandId,
            List<TrackedPlayer> trackedTeammates,
            List<TrackedPlayer> hypotheticalPlayers,
            Dictionary<long, int> teammateBitById,
            long localPlayerId,
            int difficulty,
            Func<int, SkillSimulationState, MonsterStepDistribution, int, FirstContactEvaluation> getOrEvaluate,
            Dictionary<(int MonsterIdx, SkillSimulationState State), (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit)> memo,
            ref int dpBudget,
            ref bool dpBudgetExhausted,
            IReadOnlyList<int> knownBornTiles = null,
            DirectDamageStepFeedback[] ddStepsByMonster = null)
        {
            var worst = EvaluateWorstCaseRemaining(
                nextMonsterIdx, postState, board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty, getOrEvaluate, memo,
                ref dpBudget, ref dpBudgetExhausted, knownBornTiles, ddStepsByMonster);
            if (craneStruckBits == 0u) return worst;

            var bits = CollectActiveBits(postState.AliveTeammatesMask, craneStruckBits, teammateCount);
            if (bits.Count == 0) return worst;
            int subsetCount = 1 << Math.Min(bits.Count, 10);
            for (int sub = 1; sub < subsetCount; sub++)
            {
                ulong koMask = 0UL;
                for (int bi = 0; bi < bits.Count && bi < 10; bi++)
                    if ((sub & (1 << bi)) != 0) koMask |= (1UL << bits[bi]);
                var subRes = EvaluateWorstCaseRemaining(
                    nextMonsterIdx, postState.WithAliveMask(postState.AliveTeammatesMask & ~koMask),
                    board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                    trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty, getOrEvaluate, memo,
                    ref dpBudget, ref dpBudgetExhausted, knownBornTiles, ddStepsByMonster);
                worst = MergeWorstCase(worst, subRes);
            }
            return worst;
        }

        private static (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit) WorstCaseAcrossDefenderGroupKOs(
            int nextMonsterIdx,
            SkillSimulationState postState,
            uint craneStruckBits,
            IReadOnlyList<long> defenderIds,
            Dictionary<long, int> teammateBitById,
            long localPlayerId,
            int teammateCount,
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            MonsterState[] orderedStates,
            TrackedPlayer origSelf,
            int candidateLandId,
            List<TrackedPlayer> trackedTeammates,
            List<TrackedPlayer> hypotheticalPlayers,
            int difficulty,
            Func<int, SkillSimulationState, MonsterStepDistribution, int, FirstContactEvaluation> getOrEvaluate,
            Dictionary<(int MonsterIdx, SkillSimulationState State), (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit)> memo,
            (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit) baseContinuation,
            ref int dpBudget,
            ref bool dpBudgetExhausted,
            IReadOnlyList<int> knownBornTiles = null,
            DirectDamageStepFeedback[] ddStepsByMonster = null)
        {
            var worst = baseContinuation;
            uint combinedMaskBits = craneStruckBits;
            for (int di = 0; di < defenderIds.Count; di++)
            {
                if (defenderIds[di] == localPlayerId) continue;
                if (teammateBitById.TryGetValue(defenderIds[di], out int bitIdx) && bitIdx >= 0 && bitIdx < 31)
                    combinedMaskBits |= (1u << bitIdx);
            }
            var bits = CollectActiveBits(postState.AliveTeammatesMask, combinedMaskBits, teammateCount);
            if (bits.Count == 0) return worst;

            int subsetCount = 1 << Math.Min(bits.Count, 10);
            for (int sub = 1; sub < subsetCount; sub++)
            {
                ulong koMask = 0UL;
                for (int bi = 0; bi < bits.Count && bi < 10; bi++)
                    if ((sub & (1 << bi)) != 0) koMask |= (1UL << bits[bi]);
                var subRes = EvaluateWorstCaseRemaining(
                    nextMonsterIdx, postState.WithAliveMask(postState.AliveTeammatesMask & ~koMask),
                    board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                    trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty, getOrEvaluate, memo,
                    ref dpBudget, ref dpBudgetExhausted, knownBornTiles, ddStepsByMonster);
                worst = MergeWorstCase(worst, subRes);
            }
            return worst;
        }

        private static List<int> CollectActiveBits(ulong aliveMask, uint candidateBits, int teammateCount)
        {
            var bits = new List<int>(4);
            int limit = Math.Min(teammateCount, 10);
            for (int ti = 0; ti < limit; ti++)
            {
                if ((candidateBits & (1u << ti)) != 0u && (aliveMask & (1UL << ti)) != 0UL)
                    bits.Add(ti);
            }
            return bits;
        }

        private static void AddCraneStruckTeammateKoStates(
            SkillSimulationState postState,
            uint craneStruckBits,
            int teammateCount,
            HashSet<SkillSimulationState> targetSet)
        {
            if (craneStruckBits == 0u) return;
            var bits = CollectActiveBits(postState.AliveTeammatesMask, craneStruckBits, teammateCount);
            if (bits.Count == 0) return;
            int subsetCount = 1 << Math.Min(bits.Count, 10);
            for (int sub = 1; sub < subsetCount; sub++)
            {
                ulong koMask = 0UL;
                for (int bi = 0; bi < bits.Count && bi < 10; bi++)
                    if ((sub & (1 << bi)) != 0) koMask |= (1UL << bits[bi]);
                targetSet.Add(postState.WithAliveMask(postState.AliveTeammatesMask & ~koMask));
            }
        }

        private static void AddEncounterDefenderKoStates(
            SkillSimulationState postState,
            uint craneStruckBits,
            IReadOnlyList<IReadOnlyList<long>> defenderGroups,
            Dictionary<long, int> teammateBitById,
            long localPlayerId,
            int teammateCount,
            HashSet<SkillSimulationState> targetSet)
        {
            for (int gi = 0; gi < defenderGroups.Count; gi++)
            {
                var group = defenderGroups[gi];
                uint combined = craneStruckBits;
                for (int di = 0; di < group.Count; di++)
                {
                    if (group[di] == localPlayerId) continue;
                    if (teammateBitById.TryGetValue(group[di], out int bitIdx) && bitIdx >= 0 && bitIdx < 31)
                        combined |= (1u << bitIdx);
                }
                var bits = CollectActiveBits(postState.AliveTeammatesMask, combined, teammateCount);
                if (bits.Count == 0) continue;
                int subsetCount = 1 << Math.Min(bits.Count, 10);
                for (int sub = 1; sub < subsetCount; sub++)
                {
                    ulong koMask = 0UL;
                    for (int bi = 0; bi < bits.Count && bi < 10; bi++)
                        if ((sub & (1 << bi)) != 0) koMask |= (1UL << bits[bi]);
                    targetSet.Add(postState.WithAliveMask(postState.AliveTeammatesMask & ~koMask));
                }
            }
        }

        private static bool CanMissingRosterDisplaceAnyPlayer(
            BoardGraph board,
            TrackedPlayer origSelf,
            int candidateLandId,
            List<TrackedPlayer> trackedTeammates,
            int difficulty)
        {
            if (difficulty >= 0 && difficulty < MonsterDiceModel.CraneTeleportMinDifficulty)
                return false;
            if (origSelf == null || origSelf.BornLandId < 0 || !board.Contains(origSelf.BornLandId) || origSelf.BornLandId != candidateLandId)
                return true;
            if (trackedTeammates != null)
            {
                for (int ti = 0; ti < trackedTeammates.Count; ti++)
                {
                    var tm = trackedTeammates[ti];
                    if (tm.BornLandId < 0 || !board.Contains(tm.BornLandId) || tm.BornLandId != tm.LandId)
                        return true;
                }
            }
            return false;
        }

        private static bool CheckHoldsAcrossMissingRoster(
            int monsterIdx,
            EligibleMonsterEval item,
            BoardGraph board,
            MonsterState[] orderedStates,
            TrackedPlayer origSelf,
            int candidateLandId,
            List<TrackedPlayer> trackedTeammates,
            List<TrackedPlayer> hypotheticalPlayers,
            int difficulty,
            bool missingMonstersPossible,
            ulong fullAliveMask,
            double initialMinProb,
            double initialMinLogProb,
            bool initialMinHasPos,
            Func<int, SkillSimulationState, MonsterStepDistribution, int, FirstContactEvaluation> getOrEvaluate,
            IReadOnlyList<int> knownBornTiles,
            out double minProb,
            out double minLogProb,
            out bool minHasPos)
        {
            minProb = initialMinProb;
            minLogProb = initialMinLogProb;
            minHasPos = initialMinHasPos;
            if (trackedTeammates.Count > 8)
            {
                minProb = 0.0; minLogProb = double.NegativeInfinity; minHasPos = false;
                return false;
            }
            bool missingCranePossible = missingMonstersPossible && (difficulty < 0 || difficulty >= MonsterDiceModel.CraneTeleportMinDifficulty);
            bool actorBornValid = origSelf != null && origSelf.BornLandId >= 0 && board.Contains(origSelf.BornLandId);
            bool missingCraneDisplacesActor = missingCranePossible && (!actorBornValid || origSelf.BornLandId != candidateLandId);
            if (missingCraneDisplacesActor && !actorBornValid)
            {
                minProb = 0.0; minLogProb = double.NegativeInfinity; minHasPos = false;
                return false;
            }
            if (missingCranePossible)
            {
                for (int ti = 0; ti < trackedTeammates.Count; ti++)
                {
                    if (trackedTeammates[ti].BornLandId < 0 || !board.Contains(trackedTeammates[ti].BornLandId))
                    {
                        minProb = 0.0; minLogProb = double.NegativeInfinity; minHasPos = false;
                        return false;
                    }
                }
            }

            double curMinP = initialMinProb;
            double curMinLogP = initialMinLogProb;
            bool curMinPos = initialMinHasPos;
            bool allExact = initialMinProb >= 1.0 - 1e-12 && initialMinHasPos;

            // R3-H1 + R4-H1: Evaluate ALL feasible displacements (both exact 100% AND fractional baselines like 90%),
            // comparing each branch's LOWER BOUND (MinAttackProbabilityAcrossReachableStates, honoring stacked defenders)!
            bool ReachedZeroLowerBound(SkillSimulationState st)
            {
                var branches = LandingThreatSkillSimulator.EvaluatePreRollBranches(
                    board, orderedStates, monsterIdx, st, origSelf, candidateLandId,
                    trackedTeammates, hypotheticalPlayers, difficulty, 1, knownBornTiles);
                for (int bi = 0; bi < branches.Count; bi++)
                {
                    var br = branches[bi];
                    if (!br.EffectiveDistribution.CanMove)
                    {
                        curMinP = 0.0; curMinLogP = double.NegativeInfinity; curMinPos = false; allExact = false;
                        return true;
                    }
                    var subEval = getOrEvaluate(monsterIdx, br.PostState, br.EffectiveDistribution, br.EffectiveActorLandId);
                    var subGrouped = BuildGroupedEntry(
                        item, subEval, br.EffectiveDistribution, br.SkillProvenanceNote,
                        br.PostState.IsActorTeleported, br.PostState.IsActorTeleportDestinationUnknown,
                        br.PostState.HasAnySurvivingUnknownTeleportTeammate);
                    if (subGrouped == null)
                    {
                        curMinP = 0.0; curMinLogP = double.NegativeInfinity; curMinPos = false; allExact = false;
                        return true;
                    }
                    double subMinP = subGrouped.MinAttackProbabilityAcrossReachableStates;
                    double subMinLogP = subGrouped.MinAttackLogProbabilityAcrossReachableStates;
                    bool subMinPos = subGrouped.MinAcrossReachableHasPositiveSupport;
                    bool subMinExact = subGrouped.MinAcrossReachableIsExactCertain;
                    if (subMinP < curMinP || (!subMinPos && curMinPos) || subMinLogP < curMinLogP)
                    {
                        curMinP = Math.Min(curMinP, subMinP);
                        curMinLogP = Math.Min(curMinLogP, subMinLogP);
                        curMinPos = curMinPos && subMinPos;
                    }
                    if (!subMinExact)
                    {
                        allExact = false;
                    }
                    if (curMinP <= 0.0 && !curMinPos)
                        return true;
                }
                return false;
            }

            if (trackedTeammates.Count > 6)
            {
                minProb = 0.0; minLogProb = double.NegativeInfinity; minHasPos = false;
                return false;
            }
            uint actorTpBit = missingCraneDisplacesActor ? 1u : 0u;
            for (ulong subMask = 0UL; subMask <= fullAliveMask; subMask++)
            {
                var tpMasks = missingCranePossible
                    ? BuildMissingCraneTeleportMasks(board, trackedTeammates, subMask, actorTpBit)
                    : (subMask < fullAliveMask ? new List<uint> { 0u } : null);
                if (tpMasks == null) continue;
                for (int tpi = 0; tpi < tpMasks.Count; tpi++)
                {
                    uint tpBits = tpMasks[tpi];
                    if (subMask == fullAliveMask && tpBits == 0u) continue;
                    if (ReachedZeroLowerBound(new SkillSimulationState(subMask, tpBits, 0UL)))
                    {
                        minProb = curMinP; minLogProb = curMinLogP; minHasPos = curMinPos;
                        return false;
                    }
                }
            }
            minProb = curMinP; minLogProb = curMinLogP; minHasPos = curMinPos;
            return allExact;
        }

        private static List<int> CollectKnownBornTiles(BoardGraph board, IReadOnlyDictionary<int, TileStopFlags> tileStops)
        {
            var list = new List<int>(4);
            if (board == null || tileStops == null || tileStops.Count == 0) return list;
            foreach (var kv in tileStops)
            {
                if ((kv.Value & TileStopFlags.BornTile) != 0 && board.Contains(kv.Key))
                    list.Add(kv.Key);
            }
            list.Sort();
            return list;
        }

        private static List<TrackedPlayer> ClonePlayersWithActorAt(List<TrackedPlayer> players, int actorIdx, int newActorLandId)
        {
            var copy = new List<TrackedPlayer>(players.Count);
            for (int i = 0; i < players.Count; i++)
            {
                copy.Add(i == actorIdx && players[i] != null
                    ? ClonePlayerAtLand(players[i], newActorLandId, isAliveOverride: true)
                    : players[i]);
            }
            return copy;
        }

        private static int CompareEntryLowerBound(LandingMonsterThreatEntry a, LandingMonsterThreatEntry b)
        {
            double ap = a != null ? a.MinAttackProbabilityAcrossReachableStates : 0.0;
            double bp = b != null ? b.MinAttackProbabilityAcrossReachableStates : 0.0;
            if (Math.Abs(ap - bp) > 1e-12) return ap < bp ? -1 : 1;
            bool aPos = a != null && a.MinAcrossReachableHasPositiveSupport;
            bool bPos = b != null && b.MinAcrossReachableHasPositiveSupport;
            if (aPos != bPos) return aPos ? 1 : -1;
            double aLog = a != null ? a.MinAttackLogProbabilityAcrossReachableStates : double.NegativeInfinity;
            double bLog = b != null ? b.MinAttackLogProbabilityAcrossReachableStates : double.NegativeInfinity;
            if (Math.Abs(aLog - bLog) > 1e-9 && !(double.IsNegativeInfinity(aLog) && double.IsNegativeInfinity(bLog)))
                return aLog < bLog ? -1 : 1;
            bool aExact = a != null && a.MinAcrossReachableIsExactCertain;
            bool bExact = b != null && b.MinAcrossReachableIsExactCertain;
            if (aExact != bExact) return aExact ? 1 : -1;
            return 0;
        }

        private static SkillSimulationState MergeStealthCraneState(
            BoardGraph board,
            SkillSimulationState a,
            SkillSimulationState b,
            IReadOnlyList<int> knownBornTiles)
        {
            ushort maxCert = Math.Max(a.ActorCraneStrikes, b.ActorCraneStrikes);
            ushort maxUnp = Math.Max(a.ActorUnplacedCraneStrikes, b.ActorUnplacedCraneStrikes);
            int[] mergedTiles = SkillSimulationState.MergeSortedMultisetsMax(a.ActorUnknownBornCraneTiles, b.ActorUnknownBornCraneTiles);
            int consistentUnknown = LandingThreatSkillSimulator.ComputeMaxConsistentUnknownBornStrikes(board, mergedTiles, knownBornTiles);
            ushort maxRisk = (ushort)Math.Min(ushort.MaxValue, Math.Max(Math.Max(a.ActorCraneStrikesMaxRisk, b.ActorCraneStrikesMaxRisk), maxCert + consistentUnknown + maxUnp));
            return new SkillSimulationState(
                a.AliveTeammatesMask & b.AliveTeammatesMask,
                a.TeleportedPlayersBits | b.TeleportedPlayersBits,
                swallowCertainFuture: null,
                swallowUncertainFuture: null,
                actorCraneStrikes: maxCert,
                teammateCraneStrikeNibbles: a.TeammateCraneStrikeNibbles | b.TeammateCraneStrikeNibbles,
                unknownTeleportTeammatesBits: a.UnknownTeleportTeammatesBits | b.UnknownTeleportTeammatesBits,
                actorCraneStrikesMaxRisk: maxRisk,
                actorUnknownBornCraneTiles: mergedTiles,
                actorUnplacedCraneStrikes: maxUnp);
        }

        private static LandingMonsterThreatEntry EvaluateKnownBornSetThreat(
            int monsterIdx,
            EligibleMonsterEval item,
            BoardGraph board,
            SkillSimulationState postState,
            MonsterStepDistribution dist,
            List<int> knownBornTiles,
            Func<int, SkillSimulationState, MonsterStepDistribution, int, FirstContactEvaluation> getOrEvaluate,
            out FirstContactEvaluation bestEval,
            TrackedPlayer origSelf = null,
            List<TrackedPlayer> trackedTeammates = null,
            List<TrackedPlayer> statePlayers = null,
            int localPlayerIdx = -1,
            long localPlayerId = 0)
        {
            bestEval = null;
            if (board == null || !dist.CanMove || dist.MaxSteps <= 0 || knownBornTiles == null || knownBornTiles.Count == 0)
                return null;

            LandingMonsterThreatEntry best = null;
            double minP = double.PositiveInfinity;
            double minLogP = double.PositiveInfinity;
            bool minPos = true;
            bool minExact = true;

            for (int i = 0; i < knownBornTiles.Count; i++)
            {
                int destLand = knownBornTiles[i];
                if (!board.Contains(destLand)) continue;
                var ev = getOrEvaluate(monsterIdx, postState, dist, destLand);
                bool unkTmAffect = CanUnknownTeammateBornInterceptEncounter(
                    board, item, ev, dist, destLand, origSelf, trackedTeammates, statePlayers, localPlayerIdx, localPlayerId,
                    postState, knownBornTiles,
                    out bool hasTightMin, out double tightMinP, out double tightMinLog, out bool tightMinPos);
                var cand = BuildGroupedEntry(
                    item, ev, dist,
                    "经铜盏仙鹤传送至出生点后",
                    true,
                    true,
                    unkTmAffect && !hasTightMin);
                if (cand != null && unkTmAffect && hasTightMin)
                {
                    cand = CloneEntryWithReduction(cand, null, tightMinP, tightMinLog, tightMinPos, minExact: false, isReduction: false);
                }
                if (cand == null)
                {
                    minP = 0.0; minLogP = double.NegativeInfinity; minPos = false; minExact = false;
                }
                else
                {
                    minP = Math.Min(minP, cand.MinAttackProbabilityAcrossReachableStates);
                    minLogP = Math.Min(minLogP, cand.MinAttackLogProbabilityAcrossReachableStates);
                    minPos = minPos && cand.MinAcrossReachableHasPositiveSupport;
                    minExact = minExact && cand.MinAcrossReachableIsExactCertain;
                    if (best == null || IsStrictlyHigherOutcome(cand, best))
                    {
                        best = cand;
                        bestEval = ev;
                    }
                }
            }
            if (best != null && minP <= 1.0 &&
                (minP < best.MinAttackProbabilityAcrossReachableStates - 1e-12 || (!minPos && best.MinAcrossReachableHasPositiveSupport)))
            {
                best = CloneEntryWithReduction(best, null, minP, minLogP, minPos, minExact, isReduction: false);
            }
            return best;
        }

        private static SkillSimulationState MergeOverflowSimulationState(SkillSimulationState a, SkillSimulationState b)
        {
            int[] allSwallow = SkillSimulationState.UnionSorted(a.SwallowCertainFuture, b.SwallowCertainFuture);
            allSwallow = SkillSimulationState.UnionSorted(allSwallow, a.SwallowUncertainFuture);
            allSwallow = SkillSimulationState.UnionSorted(allSwallow, b.SwallowUncertainFuture);
            return new SkillSimulationState(
                a.AliveTeammatesMask & b.AliveTeammatesMask,
                a.TeleportedPlayersBits | b.TeleportedPlayersBits,
                swallowCertainFuture: null,
                swallowUncertainFuture: allSwallow,
                actorCraneStrikes: Math.Min(a.ActorCraneStrikes, b.ActorCraneStrikes),
                teammateCraneStrikeNibbles: a.TeammateCraneStrikeNibbles | b.TeammateCraneStrikeNibbles,
                unknownTeleportTeammatesBits: a.UnknownTeleportTeammatesBits | b.UnknownTeleportTeammatesBits,
                actorCraneStrikesMaxRisk: Math.Max(a.ActorCraneStrikesMaxRisk, b.ActorCraneStrikesMaxRisk),
                actorUnknownBornCraneTiles: SkillSimulationState.MergeSortedMultisetsMax(a.ActorUnknownBornCraneTiles, b.ActorUnknownBornCraneTiles),
                actorUnplacedCraneStrikes: Math.Max(a.ActorUnplacedCraneStrikes, b.ActorUnplacedCraneStrikes));
        }

        private static LandingMonsterThreatEntry EvaluateUnknownActorBornBestThreat(
            int monsterIdx,
            EligibleMonsterEval item,
            BoardGraph board,
            SkillSimulationState postState,
            MonsterStepDistribution dist,
            int alreadyEvaluatedActorLandId,
            List<int> knownBornTiles,
            List<TrackedPlayer> statePlayers,
            long localPlayerId,
            Func<int, SkillSimulationState, MonsterStepDistribution, int, FirstContactEvaluation> getOrEvaluate)
        {
            if (board == null || !dist.CanMove || dist.MaxSteps <= 0) return null;
            List<int> candidateDestinations = null;
            if (knownBornTiles != null && knownBornTiles.Count > 0)
            {
                candidateDestinations = knownBornTiles;
            }
            else
            {
                int start = item.EvalState.CurrentLandId;
                if (board.Contains(start))
                {
                    var nbs = board.GetValidNeighbors(start);
                    if (nbs != null && nbs.Count > 0)
                    {
                        // R4-H5 + R5-H3: Include teammate-occupied destinations so stacked-defender seat-order rules
                        // run normally when the actor has an earlier seat than a teammate occupying that tile!
                        var picks = new List<int>(8);
                        var visited = new HashSet<int> { start };
                        var q = new Queue<(int Node, int Dist)>();
                        q.Enqueue((start, 0));
                        int stepLimit = (int)Math.Min(dist.MaxSteps, 20L);
                        while (q.Count > 0 && picks.Count < 8)
                        {
                            var (cur, d) = q.Dequeue();
                            if (d >= stepLimit) continue;
                            var adj = board.GetValidNeighbors(cur);
                            if (adj == null) continue;
                            for (int ai = 0; ai < adj.Count; ai++)
                            {
                                int nxt = adj[ai];
                                if (cur == start && item.EvalState.FromLandId >= 0 && adj.Count > 1 && nxt == item.EvalState.FromLandId)
                                    continue;
                                if (!board.Contains(nxt) || !visited.Add(nxt)) continue;
                                int nd = d + 1;
                                if (nd >= 1 && nd <= stepLimit && nxt != alreadyEvaluatedActorLandId)
                                {
                                    picks.Add(nxt);
                                    if (picks.Count >= 8) break;
                                }
                                if (nd < stepLimit) q.Enqueue((nxt, nd));
                            }
                        }
                        if (picks.Count > 0) candidateDestinations = picks;
                    }
                }
            }
            if (candidateDestinations == null || candidateDestinations.Count == 0) return null;

            LandingMonsterThreatEntry best = null;
            for (int i = 0; i < candidateDestinations.Count; i++)
            {
                int destLand = candidateDestinations[i];
                if (destLand == alreadyEvaluatedActorLandId || !board.Contains(destLand)) continue;
                var ev = getOrEvaluate(monsterIdx, postState, dist, destLand);
                var cand = BuildGroupedEntry(
                    item, ev, dist,
                    "传送落点待确认",
                    true,
                    true,
                    postState.HasAnySurvivingUnknownTeleportTeammate);
                if (cand != null && (best == null || IsStrictlyHigherOutcome(cand, best)))
                {
                    best = cand;
                }
            }
            return best;
        }

        /// <summary>
        /// Enumerates feasible teleport bitmasks for an omitted earlier Crane (R2-H1): actor (if displaceable)
        /// combined with any subset of surviving teammates whose validated Born tile differs from their current tile.
        /// </summary>
        private static List<uint> BuildMissingCraneTeleportMasks(
            BoardGraph board,
            List<TrackedPlayer> trackedTeammates,
            ulong aliveMask,
            uint actorTpBit)
        {
            var displaceableBits = new List<uint>(4);
            if (actorTpBit != 0u) displaceableBits.Add(actorTpBit);
            for (int ti = 0; ti < trackedTeammates.Count && ti < 30; ti++)
            {
                if ((aliveMask & (1UL << ti)) == 0UL) continue;
                var tm = trackedTeammates[ti];
                if (tm.BornLandId >= 0 && board.Contains(tm.BornLandId) && tm.BornLandId != tm.LandId)
                {
                    displaceableBits.Add(1u << (ti + 1));
                }
            }
            int total = 1 << Math.Min(displaceableBits.Count, 8);
            var masks = new List<uint>(total);
            for (int sub = 0; sub < total; sub++)
            {
                uint m = 0u;
                for (int bi = 0; bi < displaceableBits.Count && bi < 8; bi++)
                    if ((sub & (1 << bi)) != 0) m |= displaceableBits[bi];
                masks.Add(m);
            }
            return masks;
        }

        private static LandingMonsterThreatEntry CloneEntryWithReduction(
            LandingMonsterThreatEntry baselineEntry,
            string reductionWho,
            double minP,
            double minLogP,
            bool minPos,
            bool minExact,
            bool isReduction)
        {
            return new LandingMonsterThreatEntry(
                baselineEntry.MonsterId,
                baselineEntry.MonsterName,
                baselineEntry.ActionOrderRank,
                baselineEntry.DistanceSteps,
                baselineEntry.PathProbability,
                baselineEntry.RollReachProbability,
                baselineEntry.AttackProbability,
                baselineEntry.LogAttackProbability,
                baselineEntry.HasPositiveSupport,
                isExactCertain: false,
                baselineEntry.HasEarlierStackedDefender,
                baselineEntry.DiceMode,
                baselineEntry.NetMoveModifier,
                baselineEntry.DistanceBreakdowns,
                minAttackProbabilityAcrossReachableStates: minP,
                hasEarlierCombatReduction: isReduction,
                reductionConditionTeammatesLabel: reductionWho,
                baselineIsExactCertain: baselineEntry.BaselineIsExactCertain,
                minAttackLogProbabilityAcrossReachableStates: minLogP,
                minAcrossReachableHasPositiveSupport: minPos,
                minAcrossReachableIsExactCertain: minExact,
                hasUnresolvedCombatState: baselineEntry.HasUnresolvedCombatState,
                unresolvedStateNote: baselineEntry.UnresolvedStateNote,
                skillProvenanceNote: baselineEntry.SkillProvenanceNote,
                evaluatesAfterCraneTeleport: baselineEntry.EvaluatesAfterCraneTeleport)
            {
                SourceMonsterIndex = baselineEntry.SourceMonsterIndex
            };
        }

        private static LandingMonsterThreatEntry BuildGroupedEntry(
            EligibleMonsterEval item,
            FirstContactEvaluation eval,
            MonsterStepDistribution dist,
            string skillProvenanceNote,
            bool evaluatesAfterCraneTeleport,
            bool actorPositionUnknownAfterCrane,
            bool unknownTeleportTeammatePresent = false)
        {
            if (eval == null || eval.TargetHits.Count == 0) return null;

            var breakdowns = new List<LandingThreatDistanceBreakdown>(eval.TargetHits.Count);
            double totalPathProb = 0.0;
            double totalAtkProb = 0.0;
            double logTotalAtk = double.NegativeInfinity;
            bool anyPositiveSupport = false;
            bool allReachCertain = eval.AllPathsHitTarget;
            bool hasEarlierStacked = false;
            int earliestDist = int.MaxValue;
            double earliestRoll = 0.0;

            for (int i = 0; i < eval.TargetHits.Count; i++)
            {
                var hit = eval.TargetHits[i];
                if (hit.DistanceSteps <= 0 || hit.DistanceSteps > dist.MaxSteps)
                {
                    allReachCertain = false;
                    continue;
                }
                if (!hit.HasPositiveSupport) continue;

                double rollProb = dist.ProbabilityAtLeast(hit.DistanceSteps);
                if (rollProb <= 0.0)
                {
                    allReachCertain = false;
                    continue;
                }

                bool stepExactCertain = hit.IsCertain && rollProb >= 1.0;
                double atkProb = stepExactCertain ? 1.0 : Math.Max(0.0, Math.Min(1.0, hit.PathProbability * rollProb));
                double logAtk = stepExactCertain ? 0.0 : (hit.LogPathProbability + Math.Log(rollProb));

                if (rollProb < 1.0) allReachCertain = false;
                if (hit.HasEarlierStackedDefender) hasEarlierStacked = true;
                if (hit.DistanceSteps < earliestDist)
                {
                    earliestDist = hit.DistanceSteps;
                    earliestRoll = rollProb;
                }

                anyPositiveSupport = true;
                totalPathProb = Math.Min(1.0, totalPathProb + hit.PathProbability);
                totalAtkProb = Math.Min(1.0, totalAtkProb + atkProb);
                logTotalAtk = BoardGraph.LogAddExp(logTotalAtk, logAtk);

                breakdowns.Add(new LandingThreatDistanceBreakdown(
                    hit.DistanceSteps,
                    Math.Max(0.0, Math.Min(1.0, hit.PathProbability)),
                    rollProb,
                    atkProb,
                    logAtk,
                    hasPositiveSupport: true,
                    isExactCertain: stepExactCertain));
            }

            if (!anyPositiveSupport || breakdowns.Count == 0) return null;

            bool hasUnresolvedMonsterState = item.EvalState.HasUnresolvedCombatState ||
                                             actorPositionUnknownAfterCrane ||
                                             unknownTeleportTeammatePresent;
            string unresolvedNote = hasUnresolvedMonsterState
                ? (actorPositionUnknownAfterCrane
                    ? "传送出生点待确认"
                    : (unknownTeleportTeammatePresent
                        ? "队友传送位置待确认"
                        : (item.EvalState.HeroId == 1004 ? "休眠/苏醒待确认，按苏醒计" : "移动/状态待确认")))
                : null;
            bool monsterPathCertain = allReachCertain && breakdowns.Count == eval.TargetHits.Count;
            bool monsterExactCertain = monsterPathCertain && !hasEarlierStacked && !hasUnresolvedMonsterState;
            if (monsterPathCertain)
            {
                totalAtkProb = 1.0;
                logTotalAtk = 0.0;
            }

            return new LandingMonsterThreatEntry(
                item.EvalState.MonsterId,
                item.DisplayName,
                item.EvalState.ActionOrderRank,
                earliestDist,
                totalPathProb,
                earliestRoll,
                totalAtkProb,
                logTotalAtk,
                hasPositiveSupport: true,
                isExactCertain: monsterExactCertain,
                hasEarlierStackedDefender: hasEarlierStacked,
                dist.Mode,
                dist.NetModifier,
                breakdowns,
                baselineIsExactCertain: monsterPathCertain,
                hasUnresolvedCombatState: hasUnresolvedMonsterState,
                unresolvedStateNote: unresolvedNote,
                skillProvenanceNote: skillProvenanceNote,
                evaluatesAfterCraneTeleport: evaluatesAfterCraneTeleport)
            {
                SourceMonsterIndex = item.SourceMonsterIndex
            };
        }

        private static string BuildExactCrimeQualificationNote(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            MonsterState[] orderedStates,
            List<TrackedPlayer> hypotheticalPlayers,
            List<TrackedPlayer> trackedTeammates,
            Dictionary<long, int> teammateBitById,
            Dictionary<(ulong Mask, uint TpBits, uint UnkTmBits), List<TrackedPlayer>> playersByPosKeyCache,
            List<HashSet<SkillSimulationState>> preActionStatesByMonster,
            ulong fullAliveMask,
            int localPlayerIdx,
            long localPlayerId,
            int candidateLandId,
            TrackedPlayer origSelf,
            int difficulty)
        {
            if (origSelf == null || origSelf.CrimeNum > 0 || eligibleMonsters.Count == 0)
                return string.Empty;
            if (!HasAnyCrimeRestrictedMonster(eligibleMonsters)) return string.Empty;

            var crime1Self = ClonePlayerAtLand(origSelf, candidateLandId, isAliveOverride: true);
            crime1Self.CrimeNum = 1;
            var crime1BasePlayers = new List<TrackedPlayer>(hypotheticalPlayers.Count);
            for (int pi = 0; pi < hypotheticalPlayers.Count; pi++)
                crime1BasePlayers.Add(pi == localPlayerIdx ? crime1Self : hypotheticalPlayers[pi]);

            var initialState = new SkillSimulationState(fullAliveMask, 0u, 0UL);
            var crime1States = new HashSet<SkillSimulationState> { initialState };
            var crime1PlayersCache = new Dictionary<(ulong Mask, uint TpBits, uint UnkTmBits), List<TrackedPlayer>> { [(fullAliveMask, 0u, 0u)] = crime1BasePlayers };

            for (int mi = 0; mi < eligibleMonsters.Count; mi++)
            {
                var item = eligibleMonsters[mi];
                var zeroPreStates = preActionStatesByMonster != null && mi < preActionStatesByMonster.Count ? preActionStatesByMonster[mi] : null;

                LandingMonsterThreatEntry bestZeroAny = null;
                if (zeroPreStates != null && item.CanInitiateCombat)
                {
                    foreach (var zSt in zeroPreStates)
                    {
                        var zBranches = LandingThreatSkillSimulator.EvaluatePreRollBranches(
                            board, orderedStates, mi, zSt, origSelf, candidateLandId,
                            trackedTeammates, hypotheticalPlayers, difficulty, zeroPreStates.Count);
                        for (int bi = 0; bi < zBranches.Count; bi++)
                        {
                            var zBr = zBranches[bi];
                            if (!zBr.EffectiveDistribution.CanMove) continue;
                            var pk = (zBr.PostState.AliveTeammatesMask, zBr.PostState.TeleportedPlayersBits, zBr.PostState.UnknownTeleportTeammatesBits);
                            if (!playersByPosKeyCache.TryGetValue(pk, out var zPlayers))
                            {
                                zPlayers = BuildPlayersForState(board, hypotheticalPlayers, trackedTeammates, localPlayerIdx, origSelf, candidateLandId, zBr.PostState);
                                playersByPosKeyCache[pk] = zPlayers;
                            }
                            var evZ = MonsterPathEngine.ComputeFirstContactForLanding(
                                board, item.EvalState, zPlayers, localPlayerId, zBr.EffectiveActorLandId, zBr.EffectiveDistribution.MaxSteps, collectEncounterGroups: false);
                            var gZ = BuildGroupedEntry(item, evZ, zBr.EffectiveDistribution, zBr.SkillProvenanceNote, zBr.PostState.IsActorTeleported, zBr.PostState.IsActorTeleportDestinationUnknown, zBr.PostState.HasAnySurvivingUnknownTeleportTeammate);
                            if (IsStrictlyHigherOutcome(gZ, bestZeroAny)) bestZeroAny = gZ;
                        }
                    }
                }

                var nextCrime1States = new HashSet<SkillSimulationState>();
                foreach (var cSt in crime1States)
                {
                    var cBranches = LandingThreatSkillSimulator.EvaluatePreRollBranches(
                        board, orderedStates, mi, cSt, crime1Self, candidateLandId,
                        trackedTeammates, crime1BasePlayers, difficulty, crime1States.Count);
                    for (int bi = 0; bi < cBranches.Count; bi++)
                    {
                        var cBr = cBranches[bi];
                        if (nextCrime1States.Count < 64)
                        {
                            nextCrime1States.Add(cBr.PostState);
                            AddCraneStruckTeammateKoStates(cBr.PostState, cBr.CraneStruckTeammateBits, trackedTeammates.Count, nextCrime1States);
                        }
                        if (!item.CanInitiateCombat || !cBr.EffectiveDistribution.CanMove) continue;

                        var pk = (cBr.PostState.AliveTeammatesMask, cBr.PostState.TeleportedPlayersBits, cBr.PostState.UnknownTeleportTeammatesBits);
                        if (!crime1PlayersCache.TryGetValue(pk, out var cPlayers))
                        {
                            cPlayers = BuildPlayersForState(board, crime1BasePlayers, trackedTeammates, localPlayerIdx, crime1Self, candidateLandId, cBr.PostState);
                            crime1PlayersCache[pk] = cPlayers;
                        }
                        var evC = MonsterPathEngine.ComputeFirstContactForLanding(
                            board, item.EvalState, cPlayers, localPlayerId, cBr.EffectiveActorLandId, cBr.EffectiveDistribution.MaxSteps, collectEncounterGroups: true);
                        var gC = BuildGroupedEntry(item, evC, cBr.EffectiveDistribution, cBr.SkillProvenanceNote, cBr.PostState.IsActorTeleported, cBr.PostState.IsActorTeleportDestinationUnknown, cBr.PostState.HasAnySurvivingUnknownTeleportTeammate);

                        if (IsStrictlyHigherOutcome(gC, bestZeroAny))
                            return "按当前0罪证估算（若获得罪证将变危）";

                        AddEncounterDefenderKoStates(
                            cBr.PostState, cBr.CraneStruckTeammateBits, evC.EncounterDefenderGroups,
                            teammateBitById, localPlayerId, trackedTeammates.Count, nextCrime1States);
                    }
                }
                crime1States = nextCrime1States;
            }
            return string.Empty;
        }

        private static List<TrackedPlayer> BuildPlayersForState(
            BoardGraph board,
            List<TrackedPlayer> basePlayers,
            List<TrackedPlayer> trackedTeammates,
            int actorIdx,
            TrackedPlayer actorBase,
            int actorCandidateLandId,
            SkillSimulationState state)
        {
            var teammateBitMap = new Dictionary<long, int>(trackedTeammates.Count);
            for (int ti = 0; ti < trackedTeammates.Count; ti++)
                teammateBitMap[trackedTeammates[ti].PlayerId] = ti;

            var list = new List<TrackedPlayer>(basePlayers.Count);
            for (int i = 0; i < basePlayers.Count; i++)
            {
                var p = basePlayers[i];
                if (p == null) { list.Add(null); continue; }
                if (i == actorIdx || (actorIdx < 0 && actorBase != null && p.PlayerId == actorBase.PlayerId))
                {
                    int effLand = LandingThreatSkillSimulator.ResolvePlayerEffectiveLand(board, actorBase, actorCandidateLandId, state.IsActorTeleported);
                    list.Add(effLand == p.LandId ? p : ClonePlayerAtLand(p, effLand, isAliveOverride: true));
                }
                else if (teammateBitMap.TryGetValue(p.PlayerId, out int bitIdx))
                {
                    bool alive = (state.AliveTeammatesMask & (1UL << bitIdx)) != 0UL;
                    // R2-M2: A teammate teleported by Crane to an UNKNOWN Born tile has left their original tile!
                    // Exclude them from blocking their old tile for positive-support evaluation, while
                    // HasAnySurvivingUnknownTeleportTeammate still withholds exact certainty / lowers min to 0.
                    bool displacedToUnknown = alive && state.IsTeammateTeleportDestinationUnknown(bitIdx);
                    bool effectiveAliveOnBoard = alive && !displacedToUnknown;
                    int effLand = LandingThreatSkillSimulator.ResolvePlayerEffectiveLand(board, p, p.LandId, state.IsTeammateTeleported(bitIdx));
                    list.Add((effectiveAliveOnBoard == p.IsAlive && effLand == p.LandId) ? p : ClonePlayerAtLand(p, effLand, isAliveOverride: effectiveAliveOnBoard));
                }
                else
                {
                    list.Add(p);
                }
            }
            return list;
        }

        private static bool HasAnyPossibleCraneCaster(List<EligibleMonsterEval> eligibleMonsters, int difficulty)
        {
            if (eligibleMonsters == null) return false;
            for (int i = 0; i < eligibleMonsters.Count; i++)
            {
                var m = eligibleMonsters[i].EvalState;
                if (m != null &&
                    m.HeroId == MonsterDiceModel.HeroIdCrane_1045 &&
                    LandingThreatSkillSimulator.ResolveCraneCastCertainty(m, difficulty) != SkillCastCertainty.WillNotCast)
                {
                    return true;
                }
            }
            return false;
        }

        private readonly struct CanonicalPredKey : IEquatable<CanonicalPredKey>
        {
            public readonly int[] Preds;
            public readonly int Hash;

            public CanonicalPredKey(int[] preds)
            {
                Preds = preds;
                unchecked
                {
                    int h = (int)2166136261u;
                    h = (h ^ preds.Length) * 16777619;
                    for (int i = 0; i < preds.Length; i++)
                        h = (h ^ preds[i]) * 16777619;
                    Hash = h;
                }
            }

            public bool Equals(CanonicalPredKey other)
            {
                if (Hash != other.Hash) return false;
                if (ReferenceEquals(Preds, other.Preds)) return true;
                if (Preds == null || other.Preds == null || Preds.Length != other.Preds.Length) return false;
                for (int i = 0; i < Preds.Length; i++)
                {
                    if (Preds[i] != other.Preds[i]) return false;
                }
                return true;
            }

            public override bool Equals(object obj) => obj is CanonicalPredKey other && Equals(other);
            public override int GetHashCode() => Hash;
        }

        private static List<int> CollectFeasibleActorBornDestinations(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            MonsterState[] orderedStates,
            int candidateLandId,
            List<int> knownBornTiles,
            TrackedPlayer rawSelf,
            IReadOnlyList<TrackedPlayer> players,
            out bool budgetExceeded)
        {
            budgetExceeded = false;
            var result = new List<int>();
            if (board == null) return result;
            if (knownBornTiles != null && knownBornTiles.Count > 0)
            {
                for (int i = 0; i < knownBornTiles.Count; i++)
                {
                    if (board.Contains(knownBornTiles[i]))
                        result.Add(knownBornTiles[i]);
                }
                return result;
            }

            var allActive = new List<int>();
            foreach (var node in board.ActiveNodes())
                allActive.Add(node.Id);
            // R6-H1 + V13-R1-H8: Evaluate all active nodes up to 256 directly, and above 256 partition by exact
            // reachability signatures across Crane, Lonely, ALL direct-damage casters, and modifier boundaries
            // (Nancy <=2, Partner 306 <=4) plus combatant horizons so NO lethal Born destination can ever be excluded!
            if (allActive.Count <= 256)
                return allActive;

            var seen = new HashSet<int>();
            void AddDest(int id)
            {
                if (board.Contains(id) && seen.Add(id))
                    result.Add(id);
            }

            AddDest(candidateLandId);
            var sigSets = new List<HashSet<int>>();
            bool selfHasNancy = rawSelf != null && (rawSelf.HasNancyFirewallBuff || rawSelf.HasNancyPvePassiveBuff);
            var unplacedCasters = new List<MonsterState>(4);
            for (int mi = 0; mi < orderedStates.Length; mi++)
            {
                var m = orderedStates[mi];
                if (m == null) continue;
                if (m.CurrentLandId < 0 || !board.Contains(m.CurrentLandId))
                {
                    if (MonsterDiceModel.HasModeledDirectDamageAbility(m.HeroId))
                        unplacedCasters.Add(m);
                    continue;
                }
                if (m.HeroId == MonsterDiceModel.HeroIdCrane_1045)
                {
                    sigSets.Add(CollectDirectedNeighborhood(board, m.CurrentLandId, MonsterDiceModel.CraneTeleportRange, -1));
                    if (selfHasNancy) sigSets.Add(CollectDirectedNeighborhood(board, m.CurrentLandId, MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange, -1));
                }
                else if (m.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048)
                {
                    sigSets.Add(CollectDirectedNeighborhood(board, m.CurrentLandId, MonsterDiceModel.LonelySafeRadius, -1));
                }
                else if (m.HeroId == MonsterDiceModel.HeroIdPinata_1040)
                {
                    // V13-R1-H8: Distinguish Piñata's directed forward 4-step routes from tiles behind it!
                    var forwardSet = CollectDirectedNeighborhood(board, m.CurrentLandId, 4, m.FromLandId);
                    forwardSet.Remove(m.CurrentLandId);
                    sigSets.Add(forwardSet);
                    foreach (int fid in forwardSet)
                    {
                        if (result.Count < 256) AddDest(fid);
                    }
                }
                else if (MonsterDiceModel.HasModeledDirectDamageAbility(m.HeroId))
                {
                    int skillRange = GetDirectDamageBoundaryRange(m.HeroId);
                    if (skillRange > 0)
                    {
                        if (m.HeroId == MonsterDiceModel.HeroIdCollectorBear_1073)
                        {
                            // V13-R1-H8: Collector Bear targets the NEAREST player in range <= 5, so distinguish
                            // every exact distance ring r = 0..5 to preserve nearest-player tie-breaking!
                            for (int r = 0; r <= skillRange; r++)
                                sigSets.Add(CollectDirectedNeighborhood(board, m.CurrentLandId, r, -1));
                        }
                        else if (m.HeroId == MonsterDiceModel.HeroIdJellyMage_1022)
                        {
                            // V13-R1-H8: Jelly Mage hits tiles BOTH reachable from Jelly AND strictly > 5 steps away;
                            // emit the exact reachable-beyond-5 set so unreachable tiles never collapse with >5 hit tiles!
                            var jellyHitSet = new HashSet<int>();
                            var q = new Queue<(int Tile, int Dist)>();
                            var vis = new HashSet<int> { m.CurrentLandId };
                            q.Enqueue((m.CurrentLandId, 0));
                            while (q.Count > 0)
                            {
                                var (cur, d) = q.Dequeue();
                                if (d > MonsterDiceModel.JellyMissileMinExclusiveRange) jellyHitSet.Add(cur);
                                var nbs = board.GetValidNeighbors(cur);
                                for (int ni = 0; ni < nbs.Count; ni++)
                                {
                                    int nb = nbs[ni];
                                    if (vis.Add(nb)) q.Enqueue((nb, d + 1));
                                }
                            }
                            sigSets.Add(jellyHitSet);
                        }
                        else
                        {
                            sigSets.Add(CollectDirectedNeighborhood(board, m.CurrentLandId, skillRange, -1));
                        }
                    }
                    // V13-R1-H8: Global skills (Pirate 1004, Omen 1038, Chaos 1039 -> skillRange <= 0) ALSO obey
                    // Nancy's >2 firewall/passive distance threshold! Emit the <=2 neighborhood for both ranged and global skills!
                    if (selfHasNancy && (skillRange <= 0 || skillRange > MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange))
                        sigSets.Add(CollectDirectedNeighborhood(board, m.CurrentLandId, MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange, -1));
                }
                if (eligibleMonsters[mi].CanInitiateCombat)
                {
                    int limit = (int)Math.Min(20L, Math.Max(12L, eligibleMonsters[mi].Distribution.MaxSteps + 6L));
                    var combatSet = CollectDirectedNeighborhood(board, m.CurrentLandId, limit, m.FromLandId);
                    foreach (int cid in combatSet)
                    {
                        if (result.Count < 256) AddDest(cid);
                    }
                }
            }

            if (unplacedCasters.Count > 0)
            {
                // V13-R1-H8: Unplaced direct-damage casters can be placed relative to any living teammate's tile/Born
                // (or candidateLandId / placed monster), so distinguish actor Born destinations that cross the
                // caster's range boundary relative to each anchor (e.g. unplaced Jelly > 5 from teammate Born 0)!
                var anchors = new List<int>(8);
                var anchorDedup = new HashSet<int>();
                void AddAnchor(int tid)
                {
                    if (tid >= 0 && board.Contains(tid) && anchorDedup.Add(tid)) anchors.Add(tid);
                }
                AddAnchor(candidateLandId);
                if (players != null)
                {
                    for (int pi = 0; pi < players.Count; pi++)
                    {
                        var tp = players[pi];
                        if (tp == null || !tp.IsAlive || tp.IsConfirmedAbsent || tp.IsPresenceQuarantined) continue;
                        AddAnchor(tp.LandId);
                        AddAnchor(tp.BornLandId);
                    }
                }
                for (int ui = 0; ui < unplacedCasters.Count; ui++)
                {
                    int hId = unplacedCasters[ui].HeroId;
                    int effRange = hId == MonsterDiceModel.HeroIdPinata_1040
                        ? 4
                        : (hId == MonsterDiceModel.HeroIdJellyMage_1022
                            ? MonsterDiceModel.JellyMissileMinExclusiveRange
                            : GetDirectDamageBoundaryRange(hId));
                    if (effRange <= 0) continue;
                    for (int ai = 0; ai < anchors.Count; ai++)
                    {
                        int anchor = anchors[ai];
                        if (hId == MonsterDiceModel.HeroIdCollectorBear_1073)
                        {
                            for (int r = 0; r <= effRange; r++)
                                sigSets.Add(CollectDirectedNeighborhood(board, anchor, r, -1));
                        }
                        else
                        {
                            sigSets.Add(CollectDirectedNeighborhood(board, anchor, effRange, -1));
                            var revField = board.ComputeShortestPathsTo(anchor);
                            var revSet = new HashSet<int>();
                            foreach (var node in board.ActiveNodes())
                            {
                                if (revField.GetDistance(node.Id) <= effRange) revSet.Add(node.Id);
                            }
                            sigSets.Add(revSet);
                            if (hId == MonsterDiceModel.HeroIdJellyMage_1022)
                            {
                                var beyondSet = new HashSet<int>();
                                var q = new Queue<(int Tile, int Dist)>();
                                var vis = new HashSet<int> { anchor };
                                q.Enqueue((anchor, 0));
                                while (q.Count > 0)
                                {
                                    var (cur, d) = q.Dequeue();
                                    if (d > MonsterDiceModel.JellyMissileMinExclusiveRange) beyondSet.Add(cur);
                                    var nbs = board.GetValidNeighbors(cur);
                                    for (int ni = 0; ni < nbs.Count; ni++)
                                    {
                                        int nb = nbs[ni];
                                        if (vis.Add(nb)) q.Enqueue((nb, d + 1));
                                    }
                                }
                                sigSets.Add(beyondSet);
                            }
                        }
                    }
                }

                // V13-R1-H8 + R3 (R2-H2 / R2-M7): When ANY unplaced Jelly Mage (1022) or unplaced Crane (1045) with Nancy
                // exists on a >256-node board, build reverse adjacency once and factor shared single-predecessor hubs
                // (for revAdj[b] == {p} with p != b, dist(u, b) == dist(u, p) + 1 for every u != b — 100% exact!) so
                // sparse/hub 1,025+ node boards stay exact well inside the 250,000-relaxation budget!
                bool hasUnplacedJelly = false;
                bool hasUnplacedCraneWithNancy = false;
                for (int ui = 0; ui < unplacedCasters.Count; ui++)
                {
                    int uhid = unplacedCasters[ui].HeroId;
                    if (uhid == MonsterDiceModel.HeroIdJellyMage_1022) hasUnplacedJelly = true;
                    if (selfHasNancy && uhid == MonsterDiceModel.HeroIdCrane_1045) hasUnplacedCraneWithNancy = true;
                }
                if (hasUnplacedJelly || hasUnplacedCraneWithNancy)
                {
                    // Sort allActive once so every revAdj[v] list is automatically sorted strictly ascending with zero self-loops!
                    allActive.Sort();
                    var revAdj = new Dictionary<int, List<int>>(allActive.Count);
                    for (int ni = 0; ni < allActive.Count; ni++)
                    {
                        int u = allActive[ni];
                        var nbs = board.GetValidNeighbors(u);
                        for (int k = 0; k < nbs.Count; k++)
                        {
                            int v = nbs[k];
                            if (v == u) continue; // self-loop never lies on a shortest path
                            if (!revAdj.TryGetValue(v, out var list))
                            {
                                list = new List<int>(2);
                                revAdj[v] = list;
                            }
                            if (list.Count == 0 || list[list.Count - 1] != u)
                                list.Add(u);
                        }
                    }

                    // Factor shared predecessor sets S = revAdj[tb] \ {tb} of ANY size (|S| >= 1):
                    // For EVERY u != tb, dist(u, tb) == 1 + min_{p in S} dist(u, p) == 1 + dist_multi(u, S) (100% exact!).
                    var predKeyByNode = new Dictionary<int, CanonicalPredKey>(allActive.Count);
                    var predSetUseCount = new Dictionary<CanonicalPredKey, int>(64);
                    for (int bi = 0; bi < allActive.Count; bi++)
                    {
                        int tb = allActive[bi];
                        if (revAdj.TryGetValue(tb, out var ps) && ps.Count > 0)
                        {
                            var pk = new CanonicalPredKey(ps.ToArray());
                            predKeyByNode[tb] = pk;
                            predSetUseCount.TryGetValue(pk, out int cnt);
                            predSetUseCount[pk] = cnt + 1;
                        }
                    }

                    // Process lower-in-degree nodes first so sparse/tail witnesses are never starved by dense hubs!
                    var orderedByDegree = new List<int>(allActive);
                    orderedByDegree.Sort((a, b) =>
                    {
                        int da = revAdj.TryGetValue(a, out var la) ? la.Count : 0;
                        int db = revAdj.TryGetValue(b, out var lb) ? lb.Count : 0;
                        int cmp = da.CompareTo(db);
                        return cmp != 0 ? cmp : a.CompareTo(b);
                    });

                    static void SeedMultiSourceKey(CanonicalPredKey key, HashSet<int> vis, Queue<(int Tile, int Dist)> q)
                    {
                        var arr = key.Preds;
                        for (int si = 0; si < arr.Length; si++)
                        {
                            if (vis.Add(arr[si])) q.Enqueue((arr[si], 0));
                        }
                    }

                    const int MaxJellyRevRelaxations = 250000;
                    int totalRelaxations = 0;
                    var rQueue = new Queue<(int Tile, int Dist)>();
                    var rVis = new HashSet<int>();

                    if (hasUnplacedJelly)
                    {
                        var tmAnchors = new List<int>(8);
                        var tmAnchorIdx = new Dictionary<int, int>(8);
                        int AddTmAnchor(int tid)
                        {
                            if (tid < 0 || !board.Contains(tid)) return -1;
                            if (tmAnchorIdx.TryGetValue(tid, out int ex)) return ex;
                            if (tmAnchors.Count >= 16) return -1;
                            int idx = tmAnchors.Count;
                            tmAnchors.Add(tid);
                            tmAnchorIdx[tid] = idx;
                            return idx;
                        }
                        var tmOptionMasks = new List<List<uint>>(4);
                        if (players != null)
                        {
                            for (int pi = 0; pi < players.Count; pi++)
                            {
                                var tp = players[pi];
                                if (tp == null || (rawSelf != null && tp.PlayerId == rawSelf.PlayerId) ||
                                    !tp.IsAlive || tp.IsConfirmedAbsent || tp.IsPresenceQuarantined) continue;
                                int cb = AddTmAnchor(tp.LandId);
                                int bb = AddTmAnchor(tp.BornLandId);
                                var opts = new List<uint>(3) { 0u };
                                if (cb >= 0) opts.Add(1u << cb);
                                if (bb >= 0 && bb != cb) opts.Add(1u << bb);
                                if (opts.Count > 1 && tmOptionMasks.Count < 4) tmOptionMasks.Add(opts);
                            }
                        }
                        var hitAnchorMask = new Dictionary<int, uint>(allActive.Count);
                        for (int ai = 0; ai < tmAnchors.Count; ai++)
                        {
                            uint bit = 1u << ai;
                            var rf = board.ComputeShortestPathsTo(tmAnchors[ai]);
                            for (int ni = 0; ni < allActive.Count; ni++)
                            {
                                int u = allActive[ni];
                                int d = rf.GetDistance(u);
                                if (d > MonsterDiceModel.JellyMissileMinExclusiveRange && d < int.MaxValue)
                                {
                                    hitAnchorMask.TryGetValue(u, out uint curM);
                                    hitAnchorMask[u] = curM | bit;
                                }
                            }
                        }
                        // R2-H3: Enumerate ALL jointly feasible teammate placement masks (including mixed
                        // Born_i + Curr_j combinations where Crane teleports one teammate while another stays!).
                        var checkMasks = new List<uint>(32);
                        var checkMaskDedup = new HashSet<uint>();
                        void AddCheckMask(uint msk) { if (checkMaskDedup.Add(msk)) checkMasks.Add(msk); }
                        AddCheckMask(0u); // any origin at finite dist > 5
                        uint allTmMask = tmAnchors.Count > 0 ? ((1u << tmAnchors.Count) - 1u) : 0u;
                        AddCheckMask(allTmMask);
                        void BuildMixedMasks(int ti, uint accMask)
                        {
                            if (ti >= tmOptionMasks.Count)
                            {
                                AddCheckMask(accMask);
                                return;
                            }
                            var opts = tmOptionMasks[ti];
                            for (int oi = 0; oi < opts.Count; oi++)
                                BuildMixedMasks(ti + 1, accMask | opts[oi]);
                        }
                        BuildMixedMasks(0, 0u);

                        var jellyMaskSets = new HashSet<int>[checkMasks.Count];
                        for (int ci = 0; ci < checkMasks.Count; ci++) jellyMaskSets[ci] = new HashSet<int>();
                        var foundMask = new bool[checkMasks.Count];
                        var jellyHubCache = new Dictionary<CanonicalPredKey, (byte[] Counts, int[] FirstWitness)>(16);

                        for (int bi = 0; bi < orderedByDegree.Count; bi++)
                        {
                            int targetB = orderedByDegree[bi];
                            if (!revAdj.TryGetValue(targetB, out var tbPreds) || tbPreds.Count == 0) continue;
                            if (totalRelaxations >= MaxJellyRevRelaxations)
                            {
                                budgetExceeded = true;
                                break;
                            }

                            // Exact multi-predecessor factoring (ANY |S| >= 1): dist(u, targetB) == dist_multi(u, S) + 1
                            // for every u != targetB. Record up to 2 witness origins with dist_multi(u, S) >= 5 once per S!
                            if (predKeyByNode.TryGetValue(targetB, out var pk) &&
                                predSetUseCount.TryGetValue(pk, out int pUse) && pUse >= 2)
                            {
                                if (!jellyHubCache.TryGetValue(pk, out var hubRes))
                                {
                                    var hCounts = new byte[checkMasks.Count];
                                    var hFirst = new int[checkMasks.Count];
                                    int satCount = 0;
                                    rQueue.Clear();
                                    rVis.Clear();
                                    SeedMultiSourceKey(pk, rVis, rQueue);
                                    while (rQueue.Count > 0)
                                    {
                                        var (cur, d) = rQueue.Dequeue();
                                        if (d >= MonsterDiceModel.JellyMissileMinExclusiveRange)
                                        {
                                            hitAnchorMask.TryGetValue(cur, out uint hm);
                                            for (int ci = 0; ci < checkMasks.Count; ci++)
                                            {
                                                if (hCounts[ci] < 2 && (hm & checkMasks[ci]) == 0u)
                                                {
                                                    if (hCounts[ci] == 0) hFirst[ci] = cur;
                                                    hCounts[ci]++;
                                                    if (hCounts[ci] == 2) satCount++;
                                                }
                                            }
                                            if (satCount >= checkMasks.Count) break;
                                        }
                                        if (!revAdj.TryGetValue(cur, out var hPreds)) continue;
                                        for (int pi = 0; pi < hPreds.Count; pi++)
                                        {
                                            totalRelaxations++;
                                            int pred = hPreds[pi];
                                            if (rVis.Add(pred)) rQueue.Enqueue((pred, d + 1));
                                            if (totalRelaxations >= MaxJellyRevRelaxations)
                                            {
                                                budgetExceeded = true;
                                                break;
                                            }
                                        }
                                        if (budgetExceeded) break;
                                    }
                                    if (budgetExceeded) break;
                                    hubRes = (hCounts, hFirst);
                                    jellyHubCache[pk] = hubRes;
                                }
                                for (int ci = 0; ci < checkMasks.Count; ci++)
                                {
                                    if (hubRes.Counts[ci] >= 2 || (hubRes.Counts[ci] == 1 && hubRes.FirstWitness[ci] != targetB))
                                        jellyMaskSets[ci].Add(targetB);
                                }
                                continue;
                            }

                            rQueue.Clear();
                            rVis.Clear();
                            Array.Clear(foundMask, 0, foundMask.Length);
                            int foundCount = 0;
                            rVis.Add(targetB);
                            rQueue.Enqueue((targetB, 0));
                            while (rQueue.Count > 0)
                            {
                                var (cur, d) = rQueue.Dequeue();
                                if (d > MonsterDiceModel.JellyMissileMinExclusiveRange)
                                {
                                    hitAnchorMask.TryGetValue(cur, out uint hm);
                                    for (int ci = 0; ci < checkMasks.Count; ci++)
                                    {
                                        if (!foundMask[ci] && (hm & checkMasks[ci]) == 0u)
                                        {
                                            foundMask[ci] = true;
                                            foundCount++;
                                        }
                                    }
                                    if (foundCount >= checkMasks.Count) break;
                                }
                                if (!revAdj.TryGetValue(cur, out var preds)) continue;
                                for (int pi = 0; pi < preds.Count; pi++)
                                {
                                    totalRelaxations++;
                                    int pred = preds[pi];
                                    if (rVis.Add(pred)) rQueue.Enqueue((pred, d + 1));
                                    if (totalRelaxations >= MaxJellyRevRelaxations)
                                    {
                                        budgetExceeded = true;
                                        break;
                                    }
                                }
                                if (budgetExceeded) break;
                            }
                            for (int ci = 0; ci < checkMasks.Count; ci++)
                            {
                                if (foundMask[ci]) jellyMaskSets[ci].Add(targetB);
                            }
                        }
                        for (int ci = 0; ci < checkMasks.Count; ci++)
                            sigSets.Add(jellyMaskSets[ci]);
                    }

                    // R2-M7 (R3 + Recheck): When an unplaced Crane (1045) exists and the actor holds Nancy Firewall/Passive,
                    // partition candidate Born tiles b by BOTH:
                    //   (1) First-teleport Crane origins u (dist(u, candidateLandId) <= 3): existence of dist(u, b) <= 2 vs > 2;
                    //   (2) Post-teleport Crane origins u (actor already teleported to b): existence of ANY active node u
                    //       at exact dist(u, b) == 3 (simultaneously <= 3 Crane range AND > 2 Nancy range)!
                    if (hasUnplacedCraneWithNancy && !budgetExceeded)
                    {
                        var revToCand = board.ComputeShortestPathsTo(candidateLandId);
                        var craneOrigins = new HashSet<int>();
                        var nancyLe2Set = new HashSet<int>();
                        var fQueue = new Queue<(int Tile, int Dist)>();
                        for (int ni = 0; ni < allActive.Count; ni++)
                        {
                            int u = allActive[ni];
                            if (revToCand.GetDistance(u) <= MonsterDiceModel.CraneTeleportRange)
                            {
                                craneOrigins.Add(u);
                                if (nancyLe2Set.Add(u)) fQueue.Enqueue((u, 0));
                            }
                        }
                        while (fQueue.Count > 0)
                        {
                            var (cur, d) = fQueue.Dequeue();
                            if (d >= MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange) continue;
                            var nbs = board.GetValidNeighbors(cur);
                            for (int ni = 0; ni < nbs.Count; ni++)
                            {
                                if (nancyLe2Set.Add(nbs[ni])) fQueue.Enqueue((nbs[ni], d + 1));
                            }
                        }
                        sigSets.Add(nancyLe2Set);

                        var nancyGt2Set = new HashSet<int>();
                        var nancyExactDist3Set = new HashSet<int>();
                        var nancyHubCache = new Dictionary<CanonicalPredKey, (byte Gt2Count, int Gt2First, byte D3Count, int D3First)>(16);
                        for (int bi = 0; bi < orderedByDegree.Count; bi++)
                        {
                            int targetB = orderedByDegree[bi];
                            if (!revAdj.TryGetValue(targetB, out var tbPreds) || tbPreds.Count == 0) continue;
                            if (totalRelaxations >= MaxJellyRevRelaxations)
                            {
                                budgetExceeded = true;
                                break;
                            }
                            if (predKeyByNode.TryGetValue(targetB, out var pk) &&
                                predSetUseCount.TryGetValue(pk, out int pUse) && pUse >= 2)
                            {
                                if (!nancyHubCache.TryGetValue(pk, out var hRes))
                                {
                                    byte gt2Cnt = 0, d3Cnt = 0;
                                    int gt2First = -1, d3First = -1;
                                    rQueue.Clear();
                                    rVis.Clear();
                                    SeedMultiSourceKey(pk, rVis, rQueue);
                                    while (rQueue.Count > 0)
                                    {
                                        var (cur, d) = rQueue.Dequeue();
                                        if (d == MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange && d3Cnt < 2)
                                        {
                                            if (d3Cnt == 0) d3First = cur;
                                            d3Cnt++;
                                        }
                                        if (d >= MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange && gt2Cnt < 2 && craneOrigins.Contains(cur))
                                        {
                                            if (gt2Cnt == 0) gt2First = cur;
                                            gt2Cnt++;
                                        }
                                        if (gt2Cnt >= 2 && (d > MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange || d3Cnt >= 2))
                                            break;
                                        if (!revAdj.TryGetValue(cur, out var hPreds)) continue;
                                        for (int pi = 0; pi < hPreds.Count; pi++)
                                        {
                                            totalRelaxations++;
                                            if (rVis.Add(hPreds[pi])) rQueue.Enqueue((hPreds[pi], d + 1));
                                            if (totalRelaxations >= MaxJellyRevRelaxations)
                                            {
                                                budgetExceeded = true;
                                                break;
                                            }
                                        }
                                        if (budgetExceeded) break;
                                    }
                                    if (budgetExceeded) break;
                                    hRes = (gt2Cnt, gt2First, d3Cnt, d3First);
                                    nancyHubCache[pk] = hRes;
                                }
                                if (hRes.Gt2Count >= 2 || (hRes.Gt2Count == 1 && hRes.Gt2First != targetB))
                                    nancyGt2Set.Add(targetB);
                                if (hRes.D3Count >= 2 || (hRes.D3Count == 1 && hRes.D3First != targetB))
                                    nancyExactDist3Set.Add(targetB);
                                continue;
                            }

                            bool foundGt2 = false;
                            bool foundD3 = false;
                            rQueue.Clear();
                            rVis.Clear();
                            rVis.Add(targetB);
                            rQueue.Enqueue((targetB, 0));
                            while (rQueue.Count > 0)
                            {
                                var (cur, d) = rQueue.Dequeue();
                                if (d == MonsterDiceModel.CraneTeleportRange)
                                    foundD3 = true;
                                if (d > MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange && craneOrigins.Contains(cur))
                                    foundGt2 = true;
                                if (foundGt2 && (foundD3 || d >= MonsterDiceModel.CraneTeleportRange))
                                    break;
                                if (!revAdj.TryGetValue(cur, out var preds)) continue;
                                for (int pi = 0; pi < preds.Count; pi++)
                                {
                                    totalRelaxations++;
                                    if (rVis.Add(preds[pi])) rQueue.Enqueue((preds[pi], d + 1));
                                    if (totalRelaxations >= MaxJellyRevRelaxations)
                                    {
                                        budgetExceeded = true;
                                        break;
                                    }
                                }
                                if (budgetExceeded) break;
                            }
                            if (foundGt2) nancyGt2Set.Add(targetB);
                            if (foundD3) nancyExactDist3Set.Add(targetB);
                        }
                        sigSets.Add(nancyGt2Set);
                        sigSets.Add(nancyExactDist3Set);
                    }
                }
            }

            if (rawSelf != null && players != null &&
                (rawSelf.HasPartner306ReduceBuff || rawSelf.HeroId == MonsterDiceModel.HeroIdPartner306))
            {
                void AddPartner306Neighborhood(int centerTile)
                {
                    if (!board.Contains(centerTile)) return;
                    var p306Set = CollectDirectedNeighborhood(board, centerTile, MonsterDiceModel.Partner306ReduceMaxRange, -1);
                    var revField = board.ComputeShortestPathsTo(centerTile);
                    foreach (var node in board.ActiveNodes())
                    {
                        if (revField.GetDistance(node.Id) <= MonsterDiceModel.Partner306ReduceMaxRange)
                            p306Set.Add(node.Id);
                    }
                    sigSets.Add(p306Set);
                }

                for (int pi = 0; pi < players.Count; pi++)
                {
                    var tp = players[pi];
                    if (tp == null || tp.PlayerId == rawSelf.PlayerId || !tp.IsAlive || tp.IsConfirmedAbsent || tp.IsPresenceQuarantined) continue;
                    // V13-R1-H8: Handle BOTH directions of Partner 306 proximity reduction:
                    // (a) Actor holds 3061301 -> distance to teammate Hero 306;
                    // (b) Actor IS Hero 306 -> distance to any teammate holding 3061301 (moving actor >4 away disables their -1!).
                    bool relevantPair =
                        (rawSelf.HasPartner306ReduceBuff && tp.HeroId == MonsterDiceModel.HeroIdPartner306) ||
                        (rawSelf.HeroId == MonsterDiceModel.HeroIdPartner306 && tp.HasPartner306ReduceBuff);
                    if (!relevantPair) continue;
                    if (board.Contains(tp.LandId)) AddPartner306Neighborhood(tp.LandId);
                    // V13-R1-H8: Crane can also teleport the teammate to its Born tile before later casters act!
                    if (board.Contains(tp.BornLandId) && tp.BornLandId != tp.LandId) AddPartner306Neighborhood(tp.BornLandId);
                }
            }

            var seenSignatures = new HashSet<string>();
            for (int i = 0; i < allActive.Count; i++)
            {
                int tid = allActive[i];
                var sigSb = new System.Text.StringBuilder(sigSets.Count + 2);
                for (int si = 0; si < sigSets.Count; si++)
                    sigSb.Append(sigSets[si].Contains(tid) ? '1' : '0');
                if (seenSignatures.Add(sigSb.ToString()))
                {
                    AddDest(tid);
                }
            }
            return result;
        }

        private static int GetDirectDamageBoundaryRange(int heroId)
        {
            switch (heroId)
            {
                case MonsterDiceModel.HeroIdHalberd_1010: return MonsterDiceModel.HalberdRange;
                case MonsterDiceModel.HeroIdFirecracker_1016: return MonsterDiceModel.FirecrackerRange;
                case MonsterDiceModel.HeroIdJellyMage_1022: return MonsterDiceModel.JellyMissileMinExclusiveRange;
                case MonsterDiceModel.HeroIdDreamAzusa_1026: return MonsterDiceModel.DreamDiscardRange;
                case MonsterDiceModel.HeroIdLoudmouth_1031: return MonsterDiceModel.LoudmouthRange;
                case MonsterDiceModel.HeroIdPinata_1040: return 4;
                case MonsterDiceModel.HeroIdCrane_1045: return MonsterDiceModel.CraneTeleportRange;
                case MonsterDiceModel.HeroIdGawuKid_1071: return MonsterDiceModel.GawuRange;
                case MonsterDiceModel.HeroIdToyDino_1072: return MonsterDiceModel.ToyDinoRange;
                case MonsterDiceModel.HeroIdCollectorBear_1073: return MonsterDiceModel.CollectorBearRange;
                default: return 0;
            }
        }

        /// <summary>
        /// R5-L2 / R4-L2: Cheap exact diameter proof for unplaced Jelly Mage (1022): returns false if NO ordered
        /// pair of active board nodes has finite directed distance strictly greater than <paramref name="minExclusiveDist"/>.
        /// Conservatively returns true if a huge dense graph exceeds <c>MaxEdgeVisits</c>.
        /// </summary>
        private static bool BoardHasAnyPairAtDirectedDistanceGreaterThan(BoardGraph board, int minExclusiveDist)
        {
            if (board == null || board.Count <= minExclusiveDist) return false;
            var nodeIds = new List<int>(board.Count);
            var idxById = new Dictionary<int, int>(board.Count);
            foreach (var n in board.ActiveNodes())
            {
                idxById[n.Id] = nodeIds.Count;
                nodeIds.Add(n.Id);
            }
            int vCount = nodeIds.Count;
            if (vCount <= minExclusiveDist) return false;

            var adj = new int[vCount][];
            var hasIncoming = new bool[vCount];
            int nodesWithIncoming = 0;
            for (int i = 0; i < vCount; i++)
            {
                var nbs = board.GetValidNeighbors(nodeIds[i]);
                if (nbs == null || nbs.Count == 0)
                {
                    adj[i] = Array.Empty<int>();
                    continue;
                }
                var mapped = new List<int>(nbs.Count);
                for (int k = 0; k < nbs.Count; k++)
                {
                    if (idxById.TryGetValue(nbs[k], out int toIdx))
                    {
                        mapped.Add(toIdx);
                        if (toIdx != i && !hasIncoming[toIdx])
                        {
                            hasIncoming[toIdx] = true;
                            nodesWithIncoming++;
                        }
                    }
                }
                adj[i] = mapped.ToArray();
            }
            if (nodesWithIncoming == 0) return false;

            const int MaxEdgeVisits = 2000000;
            int edgeVisits = 0;
            var stamp = new int[vCount];
            var qNode = new int[vCount];
            var qDist = new int[vCount];
            for (int start = 0; start < vCount; start++)
            {
                if (adj[start].Length == 0) continue;
                int curStamp = start + 1;
                int maxReachable = hasIncoming[start] ? nodesWithIncoming : (nodesWithIncoming + 1);
                stamp[start] = curStamp;
                qNode[0] = start;
                qDist[0] = 0;
                int head = 0, tail = 1;
                while (head < tail && tail < maxReachable)
                {
                    int cur = qNode[head];
                    int d = qDist[head];
                    head++;
                    var edges = adj[cur];
                    int nextD = d + 1;
                    for (int ei = 0; ei < edges.Length; ei++)
                    {
                        edgeVisits++;
                        if (edgeVisits > MaxEdgeVisits) return true;
                        int nxt = edges[ei];
                        if (stamp[nxt] == curStamp) continue;
                        if (nextD > minExclusiveDist) return true;
                        stamp[nxt] = curStamp;
                        qNode[tail] = nxt;
                        qDist[tail] = nextD;
                        tail++;
                        if (tail >= maxReachable) break;
                    }
                }
            }
            return false;
        }

        private static bool HasGuaranteedHigherHpRivalForGlobalPirate(
            MonsterState[] orderedStates,
            int pirateIdx,
            TrackedPlayer rawSelf,
            LandingCandidateSpec candidateSpec,
            IReadOnlyList<TrackedPlayer> players,
            int difficulty)
        {
            if (rawSelf == null || !rawSelf.HasHp || players == null || players.Count < 2 || orderedStates == null)
                return false;
            int brewHeal = !rawSelf.IgnoresRoadblocks ? LandingCandidateSpec.GetBrewHealAmount(candidateSpec.Kind) : 0;
            int actorMaxHp = rawSelf.MaxHp > 0 ? Math.Min(rawSelf.MaxHp, rawSelf.Hp + brewHeal) : (rawSelf.Hp + brewHeal);

            // Conservatively upper-bound damage any earlier monster [0..pirateIdx-1] could inflict on a rival.
            // If any earlier monster can initiate movement combat or has unbounded skill damage, bail out conservatively.
            int baseSkillBudget = 0;
            int earlierCastCount = 0;
            for (int k = 0; k < pirateIdx && k < orderedStates.Length; k++)
            {
                var m = orderedStates[k];
                if (m == null || m.IsDormantSleeping) continue;
                if (m.InitiatesMovementCombat &&
                    MonsterDiceModel.CanInitiateMovementCombat(m.HeroId, m.IsNormalAggressive, m.IsThief, m.DiceMode))
                    return false;
                if (!MonsterDiceModel.HasModeledDirectDamageAbility(m.HeroId)) continue;
                if (LandingDirectDamageSimulator.ResolveDirectDamageCastCertainty(m, difficulty) == SkillCastCertainty.WillNotCast)
                    continue;
                int maxSingle;
                switch (m.HeroId)
                {
                    case MonsterDiceModel.HeroIdCrane_1045: maxSingle = MonsterDiceModel.CraneTeleportDamage; break;
                    case MonsterDiceModel.HeroIdPirateBoss_1004: maxSingle = MonsterDiceModel.PirateShotDamage; break;
                    case MonsterDiceModel.HeroIdHalberd_1010: maxSingle = MonsterDiceModel.HalberdDamage; break;
                    case MonsterDiceModel.HeroIdFirecracker_1016:
                        if (!m.HasLiveAttack) return false;
                        maxSingle = Math.Max(0, m.LiveAttack);
                        break;
                    case MonsterDiceModel.HeroIdJellyMage_1022: maxSingle = MonsterDiceModel.JellyMissileDamage; break;
                    case MonsterDiceModel.HeroIdDreamAzusa_1026: maxSingle = MonsterDiceModel.DreamDiscardDamage; break;
                    case MonsterDiceModel.HeroIdLoudmouth_1031: maxSingle = MonsterDiceModel.LoudmouthDamage; break;
                    case MonsterDiceModel.HeroIdOmen_1038:
                    case MonsterDiceModel.HeroIdChaos_1039: maxSingle = MonsterDiceModel.HomunculusDrainDamage; break;
                    case MonsterDiceModel.HeroIdPinata_1040: maxSingle = 4 * MonsterDiceModel.PinataPassDamage; break;
                    case MonsterDiceModel.HeroIdGawuKid_1071: maxSingle = MonsterDiceModel.GawuDamage; break;
                    case MonsterDiceModel.HeroIdToyDino_1072: maxSingle = MonsterDiceModel.ToyDinoDamage; break;
                    case MonsterDiceModel.HeroIdCollectorBear_1073: maxSingle = MonsterDiceModel.CollectorBearDamage; break;
                    default: return false;
                }
                baseSkillBudget += maxSingle;
                earlierCastCount += (m.HeroId == MonsterDiceModel.HeroIdPinata_1040 ? 4 : 1);
            }

            for (int pi = 0; pi < players.Count; pi++)
            {
                var r = players[pi];
                if (r == null || r.PlayerId == rawSelf.PlayerId) continue;
                if (!r.IsAlive || r.IsConfirmedAbsent || r.IsPresenceQuarantined || !r.IsSkillTargetable) continue;
                if (!r.HasHp || !r.HasCompleteBuffInventory) continue;
                int perHitExtra = (r.SkillDamageVulnStacks > 0 ? r.SkillDamageVulnStacks : (r.HasSkillDamageVuln ? 1 : 0)) +
                                  (r.HasTrueCulpritMark ? 2 : 0);
                int rivalMinHp = r.Hp - (baseSkillBudget + earlierCastCount * perHitExtra);
                if (rivalMinHp >= 1 && (rivalMinHp > actorMaxHp || (rivalMinHp == actorMaxHp && r.Slot < rawSelf.Slot)))
                    return true;
            }
            return false;
        }

        private static LandingTileThreatSummary CombineUnknownActorBornSummaries(
            List<LandingTileThreatSummary> summaries,
            BoardGraph board,
            MonsterState[] orderedStates,
            TrackedPlayer rawSelf,
            LandingCandidateSpec candidateSpec,
            List<int> candidateBorns,
            int difficulty,
            int maxDisplayEntries,
            bool isTeammateActor,
            string actorDisplayLabel,
            bool bornSignatureBudgetExceeded = false,
            IReadOnlyList<TrackedPlayer> players = null,
            IReadOnlyList<int> knownBornTiles = null)
        {
            double maxAnyProb = 0.0;
            double minAnyProb = 1.0;
            bool anyPosSupport = false;
            bool allMinPosSupport = true;
            bool allExactCertain = true;
            bool anyBaselineExactCertain = false;
            bool anyStackedDefender = false;
            bool anyCombatReduction = false;
            bool anyUnresolved = false;
            bool anyCondStatus = false;
            string qualNote = string.Empty;
            string craneCaster = string.Empty;
            bool anyLethalRisk = false;
            bool anyPosUnc = false;
            bool anyCastUnc = false;
            for (int bi = 0; bi < candidateBorns.Count; bi++)
            {
                LandingThreatSkillSimulator.EvaluateExactActorCraneTelemetry(
                    board, orderedStates, rawSelf, candidateSpec.LandId, candidateBorns[bi], difficulty,
                    out _, out _, out _, out string bCaster, out _, out _,
                    out bool bPosUnc, out bool bCastUnc);
                if (bPosUnc) anyPosUnc = true;
                if (bCastUnc) anyCastUnc = true;
                if (string.IsNullOrEmpty(craneCaster) && !string.IsNullOrEmpty(bCaster)) craneCaster = bCaster;
            }

            // R2-M8: Key merged movement & conditional threats by stable SourceMonsterIndex across all destinations
            // so two distinct MonsterId == 0 guards with identical name/rank NEVER merge when exposed on different Born tiles!
            var bestEntryByMonster = new Dictionary<(long MonsterId, int SourceIdx, int Rank, string Name, int Occ), LandingMonsterThreatEntry>();
            var entryPresentCount = new Dictionary<(long MonsterId, int SourceIdx, int Rank, string Name, int Occ), int>();
            var minEntryProbByMonster = new Dictionary<(long MonsterId, int SourceIdx, int Rank, string Name, int Occ), double>();
            var minEntryLogByMonster = new Dictionary<(long MonsterId, int SourceIdx, int Rank, string Name, int Occ), double>();
            var minEntryPosByMonster = new Dictionary<(long MonsterId, int SourceIdx, int Rank, string Name, int Occ), bool>();
            var minEntryExactByMonster = new Dictionary<(long MonsterId, int SourceIdx, int Rank, string Name, int Occ), bool>();
            var bestCondByMonster = new Dictionary<(long MonsterId, int SourceIdx, int Rank, string Name, int Occ), LandingConditionalThreatEntry>();
            var bestCondEvalByMonster = new Dictionary<(long MonsterId, int SourceIdx, int Rank, string Name, int Occ), LandingMonsterThreatEntry>();

            int n = summaries.Count;
            bool allWillTp = n > 0;
            bool allCraneLethalCertain = n > 0;
            bool anyWillTp = false;
            bool anyTpUnc = false;
            int minDestCraneEntries = int.MaxValue;
            int maxDestCraneEntries = 0;
            for (int i = 0; i < n; i++)
            {
                var s = summaries[i];
                if (s.AnyAttackProbability > maxAnyProb) maxAnyProb = s.AnyAttackProbability;
                if (s.MinAnyAttackProbability < minAnyProb) minAnyProb = s.MinAnyAttackProbability;
                if (s.HasAnyPositiveSupport) anyPosSupport = true;
                allMinPosSupport = allMinPosSupport && s.MinAnyAttackHasPositiveSupport;
                allExactCertain = allExactCertain && s.IsAnyAttackExactCertain;
                if (s.BaselineAnyAttackIsExactCertain) anyBaselineExactCertain = true;
                if (s.HasEarlierStackedDefender) anyStackedDefender = true;
                if (s.HasEarlierCombatReduction) anyCombatReduction = true;
                if (s.HasUnresolvedThreats) anyUnresolved = true;
                if (s.IsConditionalOnCurrentStatus && string.IsNullOrEmpty(qualNote))
                {
                    anyCondStatus = true;
                    qualNote = s.QualificationNote;
                }
                if (s.WillBeTeleportedByCrane) anyWillTp = true;
                else allWillTp = false;
                if (!s.CraneTeleportLethalCertain) allCraneLethalCertain = false;
                if (s.CraneTeleportUncertain) anyTpUnc = true;
                int destCraneCnt = 0;
                for (int dci = 0; dci < s.DirectDamageEntries.Count; dci++)
                {
                    if (s.DirectDamageEntries[dci].HeroId == MonsterDiceModel.HeroIdCrane_1045) destCraneCnt++;
                }
                if (destCraneCnt < minDestCraneEntries) minDestCraneEntries = destCraneCnt;
                if (destCraneCnt > maxDestCraneEntries) maxDestCraneEntries = destCraneCnt;
                if (s.CraneTeleportLethalRisk) anyLethalRisk = true;
                if (string.IsNullOrEmpty(craneCaster) && !string.IsNullOrEmpty(s.CraneTeleportNote))
                {
                    craneCaster = ExtractCasterFromNote(s.CraneTeleportNote);
                }

                var entryOccCounts = new Dictionary<(long, int, int, string), int>(s.Entries.Count);
                for (int ei = 0; ei < s.Entries.Count; ei++)
                {
                    var e = s.Entries[ei];
                    var baseKey = (e.MonsterId, e.SourceMonsterIndex, e.ActionOrderRank, e.MonsterName ?? string.Empty);
                    entryOccCounts.TryGetValue(baseKey, out int occ);
                    entryOccCounts[baseKey] = occ + 1;
                    var eKey = (baseKey.Item1, baseKey.Item2, baseKey.Item3, baseKey.Item4, occ);
                    entryPresentCount.TryGetValue(eKey, out int cnt);
                    entryPresentCount[eKey] = cnt + 1;
                    if (!bestEntryByMonster.TryGetValue(eKey, out var prevBest) || IsStrictlyHigherOutcome(e, prevBest))
                        bestEntryByMonster[eKey] = e;
                    if (!minEntryProbByMonster.TryGetValue(eKey, out double prevMinP))
                    {
                        minEntryProbByMonster[eKey] = e.MinAttackProbabilityAcrossReachableStates;
                        minEntryLogByMonster[eKey] = e.MinAttackLogProbabilityAcrossReachableStates;
                        minEntryPosByMonster[eKey] = e.MinAcrossReachableHasPositiveSupport;
                        minEntryExactByMonster[eKey] = e.MinAcrossReachableIsExactCertain;
                    }
                    else
                    {
                        minEntryProbByMonster[eKey] = Math.Min(prevMinP, e.MinAttackProbabilityAcrossReachableStates);
                        minEntryLogByMonster[eKey] = Math.Min(minEntryLogByMonster[eKey], e.MinAttackLogProbabilityAcrossReachableStates);
                        minEntryPosByMonster[eKey] = minEntryPosByMonster[eKey] && e.MinAcrossReachableHasPositiveSupport;
                        minEntryExactByMonster[eKey] = minEntryExactByMonster[eKey] && e.MinAcrossReachableIsExactCertain;
                    }
                }

                var condOccCounts = new Dictionary<(long, int, int, string), int>(s.ConditionalThreats.Count);
                for (int ci = 0; ci < s.ConditionalThreats.Count; ci++)
                {
                    var c = s.ConditionalThreats[ci];
                    var baseKey = (c.MonsterId, c.SourceMonsterIndex, c.ActionOrderRank, c.MonsterName ?? string.Empty);
                    condOccCounts.TryGetValue(baseKey, out int occ);
                    condOccCounts[baseKey] = occ + 1;
                    var cKey = (baseKey.Item1, baseKey.Item2, baseKey.Item3, baseKey.Item4, occ);
                    var cAsEntry = new LandingMonsterThreatEntry(
                        c.MonsterId, c.MonsterName, c.ActionOrderRank, c.DistanceSteps,
                        1.0, c.AttackProbability, c.AttackProbability, c.LogAttackProbability,
                        c.HasPositiveSupport, c.IsExactCertain, c.HasEarlierStackedDefender,
                        MonsterDiceMode.StandardUniform1To10, 0L, c.DistanceBreakdowns)
                    {
                        SourceMonsterIndex = c.SourceMonsterIndex
                    };
                    if (!bestCondEvalByMonster.TryGetValue(cKey, out var prevCondEval) || IsStrictlyHigherOutcome(cAsEntry, prevCondEval))
                    {
                        bestCondEvalByMonster[cKey] = cAsEntry;
                        bestCondByMonster[cKey] = c;
                    }
                }
            }

            // V13-R1-M1: Derive merged Crane teleport certainty strictly from per-destination simulated summaries
            // (so an actor already KO'd before Crane on every destination never emits WillBeTeleportedByCrane = true,
            // while multi-Crane strike-count differences across unknown Born destinations remain uncertain!).
            if (minDestCraneEntries == int.MaxValue) minDestCraneEntries = 0;
            bool willTp = allWillTp;
            bool anyPossibleTp = anyWillTp || anyTpUnc;
            bool tpUncertain = anyPossibleTp && (!willTp || anyTpUnc || maxDestCraneEntries > minDestCraneEntries);
            if (!anyPossibleTp) anyLethalRisk = false;
            if (anyPossibleTp) anyUnresolved = true;

            var mergedEntries = new List<LandingMonsterThreatEntry>(bestEntryByMonster.Count);
            foreach (var kv in bestEntryByMonster)
            {
                var eKey = kv.Key;
                var best = kv.Value;
                bool presentInAll = entryPresentCount.TryGetValue(eKey, out int cnt) && cnt == n;
                double mMinP = presentInAll ? minEntryProbByMonster[eKey] : 0.0;
                double mMinLog = presentInAll ? minEntryLogByMonster[eKey] : double.NegativeInfinity;
                bool mMinPos = presentInAll && minEntryPosByMonster[eKey];
                bool mMinExact = presentInAll && minEntryExactByMonster[eKey];
                var merged = new LandingMonsterThreatEntry(
                    best.MonsterId, best.MonsterName, best.ActionOrderRank, best.DistanceSteps,
                    best.PathProbability, best.RollReachProbability, best.AttackProbability, best.LogAttackProbability,
                    best.HasPositiveSupport, mMinExact && best.IsExactCertain, best.HasEarlierStackedDefender,
                    best.DiceMode, best.NetMoveModifier, best.DistanceBreakdowns,
                    minAttackProbabilityAcrossReachableStates: mMinP,
                    hasEarlierCombatReduction: best.HasEarlierCombatReduction,
                    reductionConditionTeammatesLabel: best.ReductionConditionTeammatesLabel,
                    baselineIsExactCertain: best.BaselineIsExactCertain,
                    minAttackLogProbabilityAcrossReachableStates: mMinLog,
                    minAcrossReachableHasPositiveSupport: mMinPos,
                    minAcrossReachableIsExactCertain: mMinExact,
                    hasUnresolvedCombatState: best.HasUnresolvedCombatState || !presentInAll,
                    unresolvedStateNote: !presentInAll && string.IsNullOrEmpty(best.UnresolvedStateNote) ? "传送落点待确认" : best.UnresolvedStateNote,
                    skillProvenanceNote: best.SkillProvenanceNote,
                    evaluatesAfterCraneTeleport: best.EvaluatesAfterCraneTeleport)
                {
                    SourceMonsterIndex = best.SourceMonsterIndex
                };
                mergedEntries.Add(merged);
            }
            mergedEntries.Sort(CompareThreatEntries);

            var mergedConds = new List<LandingConditionalThreatEntry>(bestCondByMonster.Count);
            foreach (var kv in bestCondByMonster)
            {
                var cKey = kv.Key;
                var condEval = bestCondEvalByMonster[cKey];
                if (bestEntryByMonster.TryGetValue(cKey, out var baseEntry) && !IsStrictlyHigherOutcome(condEval, baseEntry))
                    continue;
                mergedConds.Add(kv.Value);
            }
            mergedConds.Sort(CompareConditionalEntries);

            // V13-R1-M7 + M1: Merge per-monster direct-damage bounds across ALL feasible Born destinations
            // (including 0 when a caster misses on any destination) and unify Crane damage bounds from the merged results!
            int mergedDdMin = int.MaxValue;
            int mergedDdMax = 0;
            bool mergedAnyDd = false;
            bool mergedCertainDd = true;
            bool mergedUncertainDd = false;
            bool mergedDdLethalRisk = false;
            bool mergedDdLethalCertain = true;
            int mergedCraneMinDmg = int.MaxValue;
            int mergedCraneMaxDmg = 0;
            bool anyCraneDmgSample = false;
            bool anyReachableUnplacedCombatant = false;
            bool anyOtherUnresolvedThreats = false;
            List<string> mergedUnplacedNames = null;

            // V13-R1-M7: Key merged direct-damage entries by stable occurrence (so multiple unkeyed MonsterId==0 monsters never collapse!).
            var mergedDdAccum = new Dictionary<(long MonsterId, int HeroId, int SkillId, int OccurrenceOrdinal), (
                LandingDirectDamageEntry Template,
                int MinDmg,
                int MaxDmg,
                double MinProb,
                double MaxProb,
                bool AllExactProb,
                bool AnyUnresolvedUpper,
                int MinDist,
                bool AllCertain,
                bool AnyUncertain,
                bool IsPassThrough,
                bool AppliesAttention,
                bool IsUncondGawu,
                bool TeleportsToBorn,
                int Count)>();

            for (int i = 0; i < n; i++)
            {
                var s = summaries[i];
                if (s.HasReachableUnplacedCombatant)
                {
                    anyReachableUnplacedCombatant = true;
                    if (!string.IsNullOrEmpty(s.ReachableUnplacedCombatantLabel))
                    {
                        if (mergedUnplacedNames == null) mergedUnplacedNames = new List<string>(2);
                        var parts = s.ReachableUnplacedCombatantLabel.Split('、');
                        for (int pi = 0; pi < parts.Length; pi++)
                        {
                            if (!string.IsNullOrEmpty(parts[pi]) && !mergedUnplacedNames.Contains(parts[pi]))
                                mergedUnplacedNames.Add(parts[pi]);
                        }
                    }
                }
                if (s.HasOtherUnresolvedThreats || (s.HasUnresolvedThreats && !s.HasReachableUnplacedCombatant))
                    anyOtherUnresolvedThreats = true;
                if (s.TotalDirectDamageMin < mergedDdMin) mergedDdMin = s.TotalDirectDamageMin;
                if (s.TotalDirectDamageMax > mergedDdMax) mergedDdMax = s.TotalDirectDamageMax;
                if (s.HasAnyDirectDamage) mergedAnyDd = true;
                mergedCertainDd = mergedCertainDd && s.HasCertainDirectDamage;
                if (s.HasUncertainDirectDamage) mergedUncertainDd = true;
                if (s.DirectDamageLethalRisk) mergedDdLethalRisk = true;
                mergedDdLethalCertain = mergedDdLethalCertain && s.DirectDamageLethalCertain;

                // R3-M2: Use exact joint per-history Crane damage bounds carried on each summary rather than
                // summing mutually exclusive per-entry maxima across multiple Cranes!
                bool destHasCrane = s.CraneJointMaxDamage >= 0;
                int destCraneMin = destHasCrane ? s.CraneJointMinDamage : 0;
                int destCraneMax = destHasCrane ? s.CraneJointMaxDamage : 0;
                var unkeyedOrdinals = new Dictionary<(int HeroId, int SkillId), int>(4);
                for (int di = 0; di < s.DirectDamageEntries.Count; di++)
                {
                    var dde = s.DirectDamageEntries[di];
                    if (!destHasCrane && dde.HeroId == MonsterDiceModel.HeroIdCrane_1045)
                    {
                        destHasCrane = true;
                        destCraneMin += dde.MinDamage;
                        destCraneMax += dde.MaxDamage;
                    }
                    int occOrd;
                    if (dde.SourceMonsterIndex >= 0)
                    {
                        occOrd = dde.SourceMonsterIndex;
                    }
                    else if (dde.MonsterId <= 0)
                    {
                        var uk = (dde.HeroId, dde.SkillId);
                        unkeyedOrdinals.TryGetValue(uk, out occOrd);
                        unkeyedOrdinals[uk] = occOrd + 1;
                        occOrd = -1000 - occOrd;
                    }
                    else
                    {
                        occOrd = -1;
                    }
                    var ddKey = (dde.MonsterId, dde.HeroId, dde.SkillId, occOrd);
                    if (!mergedDdAccum.TryGetValue(ddKey, out var acc))
                    {
                        mergedDdAccum[ddKey] = (
                            dde,
                            dde.MinDamage,
                            dde.MaxDamage,
                            dde.HitProbabilityMin,
                            dde.HitProbabilityMax,
                            dde.HasExactHitProbability,
                            dde.HasUnresolvedUpperBound,
                            dde.DistanceSteps >= 0 ? dde.DistanceSteps : int.MaxValue,
                            dde.IsCertain,
                            dde.IsUncertain,
                            dde.IsPassThrough,
                            dde.AppliesAttentionMark,
                            dde.IsUnconditionalLowHpGawu,
                            dde.TeleportsToBorn,
                            1);
                    }
                    else
                    {
                        int nextMin = Math.Min(acc.MinDmg, dde.MinDamage);
                        int nextMax = Math.Max(acc.MaxDmg, dde.MaxDamage);
                        double nextMinProb = Math.Min(acc.MinProb, dde.HitProbabilityMin);
                        double nextMaxProb = Math.Max(acc.MaxProb, dde.HitProbabilityMax);
                        bool nextExactProb = acc.AllExactProb && dde.HasExactHitProbability && Math.Abs(nextMaxProb - nextMinProb) <= 1e-12;
                        bool nextUnresUpper = acc.AnyUnresolvedUpper || dde.HasUnresolvedUpperBound;
                        int nextDist = dde.DistanceSteps >= 0 ? Math.Min(acc.MinDist, dde.DistanceSteps) : acc.MinDist;
                        bool nextCertain = acc.AllCertain && dde.IsCertain && nextMin == nextMax;
                        bool nextUnc = acc.AnyUncertain || dde.IsUncertain || nextMin != nextMax;
                        var bestTmpl = (dde.MaxDamage > acc.Template.MaxDamage || dde.HitProbability > acc.Template.HitProbability) ? dde : acc.Template;
                        mergedDdAccum[ddKey] = (
                            bestTmpl,
                            nextMin,
                            nextMax,
                            nextMinProb,
                            nextMaxProb,
                            nextExactProb,
                            nextUnresUpper,
                            nextDist,
                            nextCertain,
                            nextUnc,
                            acc.IsPassThrough || dde.IsPassThrough,
                            acc.AppliesAttention || dde.AppliesAttentionMark,
                            acc.IsUncondGawu || dde.IsUnconditionalLowHpGawu,
                            acc.TeleportsToBorn || dde.TeleportsToBorn,
                            acc.Count + 1);
                    }
                }
                if (destHasCrane)
                {
                    anyCraneDmgSample = true;
                    if (destCraneMin < mergedCraneMinDmg) mergedCraneMinDmg = destCraneMin;
                    if (destCraneMax > mergedCraneMaxDmg) mergedCraneMaxDmg = destCraneMax;
                }
            }
            if (mergedDdMin == int.MaxValue) mergedDdMin = 0;

            var mergedDdEntries = new List<LandingDirectDamageEntry>(mergedDdAccum.Count);
            foreach (var kv in mergedDdAccum)
            {
                var acc = kv.Value;
                bool inAll = acc.Count == n;
                int finalMin = inAll ? acc.MinDmg : 0;
                int finalMax = acc.MaxDmg;
                double finalMinProb = inAll ? acc.MinProb : 0.0;
                double finalMaxProb = acc.MaxProb;
                bool finalUnc = acc.AnyUncertain || !inAll || finalMin != finalMax;
                bool finalExactProb = inAll && acc.AllExactProb && !finalUnc;
                bool finalCertain = inAll && acc.AllCertain && !finalUnc;
                bool isImpactful = finalMax > 0 || acc.AnyUnresolvedUpper || acc.TeleportsToBorn || acc.AppliesAttention;
                if (isImpactful && finalUnc) mergedUncertainDd = true;
                int finalDist = acc.MinDist == int.MaxValue ? -1 : acc.MinDist;
                string note = !inAll && string.IsNullOrEmpty(acc.Template.ConditionNote)
                    ? "传送落点待确认"
                    : acc.Template.ConditionNote;
                mergedDdEntries.Add(new LandingDirectDamageEntry(
                    acc.Template.MonsterId, acc.Template.MonsterName, acc.Template.HeroId, acc.Template.SkillId,
                    acc.Template.ActionOrderRank, finalDist, finalMin, finalMax,
                    finalMaxProb, finalMinProb, finalMaxProb, finalExactProb, acc.AnyUnresolvedUpper,
                    isCertain: finalCertain, isUncertain: finalUnc,
                    isPassThrough: acc.IsPassThrough, appliesAttentionMark: acc.AppliesAttention,
                    isUnconditionalLowHpGawu: acc.IsUncondGawu, teleportsToBorn: acc.TeleportsToBorn,
                    conditionNote: note)
                {
                    SourceMonsterIndex = acc.Template.SourceMonsterIndex
                });
            }
            mergedDdEntries.Sort((a, b) => a.ActionOrderRank.CompareTo(b.ActionOrderRank));

            // R2-M7 + R3 (Astra Section 4 Invariant #3): Preserve exact CraneTeleportLethalCertain and
            // DirectDamageLethalCertain across all exact partitions (<= 256 nodes and hub-factored exact >256-node
            // partitions); when a genuine dense >256-node board exhausts the reverse-BFS budget, sample unanimity
            // cannot prove either KO certainty, so suppress BOTH certainty flags and widen conservatively!
            bool effCraneLethalCertain = !bornSignatureBudgetExceeded && allCraneLethalCertain;

            if (bornSignatureBudgetExceeded)
            {
                anyUnresolved = true;
                mergedUncertainDd = true;
                mergedCertainDd = false;
                mergedDdLethalCertain = false;

                // R5-L2 / R4-L2: Any monster strictly before the first castable Crane acted while the actor was
                // at the exact known pre-Crane candidate tile, so every sampled summary already evaluated it exactly!
                int firstCraneIdx = orderedStates != null ? orderedStates.Length : 0;
                if (orderedStates != null)
                {
                    for (int ci = 0; ci < orderedStates.Length; ci++)
                    {
                        var cm = orderedStates[ci];
                        if (cm != null && cm.HeroId == MonsterDiceModel.HeroIdCrane_1045 &&
                            LandingThreatSkillSimulator.ResolveCraneCastCertainty(cm, difficulty) != SkillCastCertainty.WillNotCast)
                        {
                            firstCraneIdx = ci;
                            break;
                        }
                    }
                }

                // R3 Recheck #3: On genuine dense-graph overflow, an unsampled Born destination could cross Nancy's
                // >2 threshold (reducing each post-Crane ranged/Crane strike by 1), so soften BOTH per-entry MinDamage AND mergedDdMin!
                if (rawSelf != null && (rawSelf.HasNancyFirewallBuff || rawSelf.HasNancyPvePassiveBuff))
                {
                    int nancyReductionSlots = 0;
                    for (int di = 0; di < mergedDdEntries.Count; di++)
                    {
                        var de = mergedDdEntries[di];
                        if (de.SourceMonsterIndex >= 0 && de.SourceMonsterIndex < firstCraneIdx)
                            continue;
                        if (de.MinDamage > 0 &&
                            de.HeroId != MonsterDiceModel.HeroIdPinata_1040 &&
                            de.HeroId != MonsterDiceModel.HeroIdToyDino_1072)
                        {
                            nancyReductionSlots++;
                            mergedDdEntries[di] = new LandingDirectDamageEntry(
                                de.MonsterId, de.MonsterName, de.HeroId, de.SkillId,
                                de.ActionOrderRank, de.DistanceSteps, Math.Max(0, de.MinDamage - 1), de.MaxDamage,
                                de.HitProbability, de.HitProbabilityMin, de.HitProbabilityMax, false,
                                de.HasUnresolvedUpperBound,
                                isCertain: false, isUncertain: true,
                                isPassThrough: de.IsPassThrough, appliesAttentionMark: de.AppliesAttentionMark,
                                isUnconditionalLowHpGawu: de.IsUnconditionalLowHpGawu, teleportsToBorn: de.TeleportsToBorn,
                                conditionNote: string.IsNullOrEmpty(de.ConditionNote) ? "传送落点待确认" : de.ConditionNote)
                            {
                                SourceMonsterIndex = de.SourceMonsterIndex
                            };
                        }
                    }
                    if (mergedDdMin > 0 && nancyReductionSlots > 0)
                        mergedDdMin = Math.Max(0, mergedDdMin - nancyReductionSlots);
                }

                // R2-H2 + R3 Recheck #2 + R5-L2: On genuine unfactorable dense-graph overflow, widen conservatively across
                // post-Crane castable direct-damage casters while applying cheap exact impossibility proofs (pre-Crane order,
                // graph diameter <= 5 for unplaced Jelly, known-Born range, and guaranteed higher-HP global Pirate rival)!
                if (orderedStates != null && (rawSelf == null || rawSelf.IsSkillTargetable))
                {
                    int vulnBonus = rawSelf != null
                        ? (rawSelf.SkillDamageVulnStacks > 0 ? rawSelf.SkillDamageVulnStacks : (rawSelf.HasSkillDamageVuln ? 1 : 0))
                        : 0;
                    int trueCulpritBonus = (rawSelf == null || rawSelf.HasTrueCulpritMark || !rawSelf.HasCompleteBuffInventory) ? 2 : 0;
                    bool anyWidened = false;
                    bool? boardHasPairBeyondJellyMin = null;

                    for (int oi = 0; oi < orderedStates.Length; oi++)
                    {
                        if (oi < firstCraneIdx) continue;
                        var om = orderedStates[oi];
                        if (om == null || om.HeroId == MonsterDiceModel.HeroIdCrane_1045 ||
                            !MonsterDiceModel.HasModeledDirectDamageAbility(om.HeroId))
                            continue;
                        if (LandingDirectDamageSimulator.ResolveDirectDamageCastCertainty(om, difficulty) == SkillCastCertainty.WillNotCast)
                            continue;

                        bool omPlaced = om.CurrentLandId >= 0 && board.Contains(om.CurrentLandId);
                        if (om.HeroId == MonsterDiceModel.HeroIdJellyMage_1022)
                        {
                            if (omPlaced)
                            {
                                bool anyBeyond5 = false;
                                var jq = new Queue<(int Tile, int Dist)>();
                                var jv = new HashSet<int> { om.CurrentLandId };
                                jq.Enqueue((om.CurrentLandId, 0));
                                while (jq.Count > 0)
                                {
                                    var (cur, d) = jq.Dequeue();
                                    if (d > MonsterDiceModel.JellyMissileMinExclusiveRange) { anyBeyond5 = true; break; }
                                    var jn = board.GetValidNeighbors(cur);
                                    for (int k = 0; k < jn.Count; k++)
                                        if (jv.Add(jn[k])) jq.Enqueue((jn[k], d + 1));
                                }
                                if (!anyBeyond5) continue;
                            }
                            else
                            {
                                if (!boardHasPairBeyondJellyMin.HasValue)
                                    boardHasPairBeyondJellyMin = BoardHasAnyPairAtDirectedDistanceGreaterThan(board, MonsterDiceModel.JellyMissileMinExclusiveRange);
                                if (!boardHasPairBeyondJellyMin.Value) continue;
                            }
                        }
                        else if (omPlaced && knownBornTiles != null && knownBornTiles.Count > 0 && om.HeroId != MonsterDiceModel.HeroIdPinata_1040)
                        {
                            int effRange = GetDirectDamageBoundaryRange(om.HeroId);
                            if (effRange > 0)
                            {
                                var reachSet = CollectDirectedNeighborhood(board, om.CurrentLandId, effRange, -1);
                                bool hitsAnyDest = reachSet.Contains(candidateSpec.LandId);
                                if (!hitsAnyDest)
                                {
                                    for (int bi = 0; bi < knownBornTiles.Count; bi++)
                                    {
                                        if (reachSet.Contains(knownBornTiles[bi])) { hitsAnyDest = true; break; }
                                    }
                                }
                                if (!hitsAnyDest) continue;
                            }
                        }

                        if (om.HeroId == MonsterDiceModel.HeroIdPirateBoss_1004 &&
                            HasGuaranteedHigherHpRivalForGlobalPirate(orderedStates, oi, rawSelf, candidateSpec, players, difficulty))
                            continue;

                        if ((om.HeroId == MonsterDiceModel.HeroIdOmen_1038 || om.HeroId == MonsterDiceModel.HeroIdChaos_1039) &&
                            rawSelf != null && rawSelf.HasModityNum && !rawSelf.HasRemoldMark)
                            continue;
                        if (om.HeroId == MonsterDiceModel.HeroIdDreamAzusa_1026 &&
                            rawSelf != null && rawSelf.HasHandCardCount && rawSelf.HandCardCount >= MonsterDiceModel.DreamDiscardCardThreshold)
                            continue;
                        if (om.HeroId == MonsterDiceModel.HeroIdGawuKid_1071 && rawSelf != null &&
                            rawSelf.HasCompleteBuffInventory && !rawSelf.HasGawuAttentionMark &&
                            om.HasCompleteBuffInventory && !om.Has1071HighDiffPassive && difficulty >= 0 && difficulty < 3)
                            continue;

                        int baseMax;
                        bool unresolvedUpper = false;
                        int maxHits = 1;
                        int skillId = MonsterDiceModel.GetModeledActiveSkillId(om.HeroId);
                        switch (om.HeroId)
                        {
                            case MonsterDiceModel.HeroIdPirateBoss_1004: baseMax = MonsterDiceModel.PirateShotDamage; break;
                            case MonsterDiceModel.HeroIdHalberd_1010: baseMax = MonsterDiceModel.HalberdDamage; break;
                            case MonsterDiceModel.HeroIdFirecracker_1016:
                                baseMax = om.HasLiveAttack ? Math.Max(0, om.LiveAttack) : 0;
                                unresolvedUpper = !om.HasLiveAttack;
                                break;
                            case MonsterDiceModel.HeroIdJellyMage_1022: baseMax = MonsterDiceModel.JellyMissileDamage; break;
                            case MonsterDiceModel.HeroIdDreamAzusa_1026: baseMax = MonsterDiceModel.DreamDiscardDamage; break;
                            case MonsterDiceModel.HeroIdLoudmouth_1031: baseMax = MonsterDiceModel.LoudmouthDamage; break;
                            case MonsterDiceModel.HeroIdOmen_1038:
                            case MonsterDiceModel.HeroIdChaos_1039: baseMax = MonsterDiceModel.HomunculusDrainDamage; break;
                            case MonsterDiceModel.HeroIdPinata_1040:
                                baseMax = MonsterDiceModel.PinataPassDamage;
                                maxHits = 4;
                                skillId = MonsterDiceModel.SkillIdPinataPass_104011;
                                break;
                            case MonsterDiceModel.HeroIdGawuKid_1071:
                                baseMax = MonsterDiceModel.GawuDamage;
                                skillId = (om.Has1071HighDiffPassive || difficulty >= 3)
                                    ? MonsterDiceModel.SkillIdGawuHighDiff_107113
                                    : (!om.HasCompleteBuffInventory && (difficulty < 0 || difficulty == 2)
                                        ? 0
                                        : MonsterDiceModel.SkillIdGawuLowDiff_107111);
                                break;
                            case MonsterDiceModel.HeroIdToyDino_1072: baseMax = MonsterDiceModel.ToyDinoDamage; break;
                            case MonsterDiceModel.HeroIdCollectorBear_1073: baseMax = MonsterDiceModel.CollectorBearDamage; break;
                            default: continue;
                        }

                        int perHit = baseMax > 0 ? (baseMax + vulnBonus + trueCulpritBonus) : 0;
                        int totalCasterMax = maxHits * perHit;
                        if (totalCasterMax <= 0 && !unresolvedUpper) continue;

                        int existingIdx = -1;
                        for (int di = 0; di < mergedDdEntries.Count; di++)
                        {
                            var de = mergedDdEntries[di];
                            if (de.MonsterId == om.MonsterId && de.SourceMonsterIndex == oi && de.HeroId == om.HeroId)
                            {
                                existingIdx = di;
                                break;
                            }
                        }

                        if (existingIdx >= 0)
                        {
                            var ex = mergedDdEntries[existingIdx];
                            if (totalCasterMax > ex.MaxDamage || (unresolvedUpper && !ex.HasUnresolvedUpperBound))
                            {
                                mergedDdEntries[existingIdx] = new LandingDirectDamageEntry(
                                    ex.MonsterId, ex.MonsterName, ex.HeroId, ex.SkillId,
                                    ex.ActionOrderRank, ex.DistanceSteps, 0, Math.Max(ex.MaxDamage, totalCasterMax),
                                    1.0, 0.0, 1.0, false,
                                    ex.HasUnresolvedUpperBound || unresolvedUpper,
                                    isCertain: false, isUncertain: true,
                                    isPassThrough: ex.IsPassThrough, appliesAttentionMark: ex.AppliesAttentionMark,
                                    isUnconditionalLowHpGawu: ex.IsUnconditionalLowHpGawu, teleportsToBorn: ex.TeleportsToBorn,
                                    conditionNote: string.IsNullOrEmpty(ex.ConditionNote) ? "传送落点待确认" : ex.ConditionNote)
                                {
                                    SourceMonsterIndex = ex.SourceMonsterIndex
                                };
                                anyWidened = true;
                            }
                        }
                        else
                        {
                            string mName = !string.IsNullOrEmpty(om.DisplayName) ? om.DisplayName : (om.Name ?? string.Empty);
                            mergedDdEntries.Add(new LandingDirectDamageEntry(
                                om.MonsterId, mName, om.HeroId, skillId,
                                om.ActionOrderRank, -1, 0, totalCasterMax,
                                1.0, 0.0, 1.0, false, unresolvedUpper,
                                isCertain: false, isUncertain: true,
                                isPassThrough: om.HeroId == MonsterDiceModel.HeroIdPinata_1040,
                                appliesAttentionMark: om.HeroId == MonsterDiceModel.HeroIdCollectorBear_1073,
                                isUnconditionalLowHpGawu: skillId == MonsterDiceModel.SkillIdGawuHighDiff_107113,
                                teleportsToBorn: false,
                                conditionNote: "传送落点待确认")
                            {
                                SourceMonsterIndex = oi
                            });
                            anyWidened = true;
                        }
                    }

                    if (anyWidened)
                    {
                        mergedDdEntries.Sort((a, b) => a.ActionOrderRank.CompareTo(b.ActionOrderRank));
                    }
                    // R3 Recheck #3: Unconditionally recompute aggregate upper bound across all listed sources on genuine
                    // overflow (even when every source was already present on sampled destinations, because a skipped Born
                    // destination can combine Nancy survival with later already-listed casters)!
                    if (mergedDdEntries.Count > 0)
                    {
                        int sumEntryMax = 0;
                        bool anyUnresUpper = false;
                        for (int di = 0; di < mergedDdEntries.Count; di++)
                        {
                            sumEntryMax += mergedDdEntries[di].MaxDamage;
                            if (mergedDdEntries[di].HasUnresolvedUpperBound) anyUnresUpper = true;
                        }
                        if (sumEntryMax > mergedDdMax) mergedDdMax = sumEntryMax;
                        if (sumEntryMax > 0 || anyUnresUpper) mergedAnyDd = true;
                        int brewHealOv = (rawSelf != null && !rawSelf.IgnoresRoadblocks)
                            ? LandingCandidateSpec.GetBrewHealAmount(candidateSpec.Kind)
                            : 0;
                        int effMinHpOv = rawSelf == null
                            ? 1
                            : (rawSelf.HasHp
                                ? (rawSelf.MaxHp > 0 ? Math.Min(rawSelf.MaxHp, rawSelf.Hp + brewHealOv) : rawSelf.Hp)
                                : (rawSelf.MaxHp > 0 ? Math.Min(rawSelf.MaxHp, 1 + brewHealOv) : 1));
                        if (anyUnresUpper || (mergedDdMax > 0 && mergedDdMax >= effMinHpOv))
                            mergedDdLethalRisk = true;
                    }
                }
            }
            int minDmg = anyCraneDmgSample && mergedCraneMinDmg != int.MaxValue ? mergedCraneMinDmg : 0;
            int maxDmg = anyCraneDmgSample ? mergedCraneMaxDmg : 0;
            // R3-M2: Name a single Crane caster only when exactly one Crane contributes across mergedDdEntries;
            // otherwise use neutral multi-Crane attribution so combined or mutually exclusive hits are never assigned to one caster!
            string resolvedMergedCraneCaster = craneCaster;
            int mergedCraneEntryCount = 0;
            string singleMergedCraneName = null;
            for (int mi = 0; mi < mergedDdEntries.Count; mi++)
            {
                if (mergedDdEntries[mi].HeroId == MonsterDiceModel.HeroIdCrane_1045)
                {
                    mergedCraneEntryCount++;
                    if (mergedCraneEntryCount == 1) singleMergedCraneName = mergedDdEntries[mi].MonsterName;
                }
            }
            if (mergedCraneEntryCount >= 2)
                resolvedMergedCraneCaster = "多只铜盏仙鹤";
            else if (mergedCraneEntryCount == 1 && !string.IsNullOrEmpty(singleMergedCraneName))
                resolvedMergedCraneCaster = singleMergedCraneName;

            string craneNote = BuildCraneTeleportNote(
                willTp, tpUncertain, anyLethalRisk, effCraneLethalCertain,
                resolvedMergedCraneCaster, actorHasBorn: false,
                minDmgPerStrike: minDmg, maxDmgPerStrike: maxDmg,
                hasPositionUncertainty: anyPosUnc, hasCastGateUncertainty: anyCastUnc);

            var combined = new LandingTileThreatSummary(
                candidateSpec.LandId,
                mergedEntries,
                mergedConds,
                maxAnyProb,
                anyPosSupport,
                // R6-L1: Preserve exact combined 100.00% certainty when EVERY feasible Born destination guarantees an attack!
                allExactCertain,
                anyStackedDefender,
                anyUnresolved,
                anyCondStatus,
                qualNote,
                formattedCardText: string.Empty,
                hasEarlierCombatReduction: anyCombatReduction,
                fullCardText: null,
                minAnyAttackProbability: minAnyProb,
                minAnyAttackHasPositiveSupport: allMinPosSupport && anyPosSupport,
                baselineAnyAttackIsExactCertain: anyBaselineExactCertain,
                candidateKind: candidateSpec.Kind,
                isTeammateActor: isTeammateActor,
                actorDisplayLabel: actorDisplayLabel,
                willBeTeleportedByCrane: willTp,
                craneTeleportUncertain: tpUncertain,
                craneTeleportLethalRisk: anyLethalRisk,
                craneTeleportNote: craneNote,
                craneTeleportLethalCertain: effCraneLethalCertain,
                directDamageEntries: mergedDdEntries,
                totalDirectDamageMin: mergedDdMin,
                totalDirectDamageMax: mergedDdMax,
                hasAnyDirectDamage: mergedAnyDd,
                hasCertainDirectDamage: mergedCertainDd && mergedAnyDd,
                hasUncertainDirectDamage: mergedUncertainDd,
                directDamageLethalRisk: mergedDdLethalRisk,
                directDamageLethalCertain: mergedDdLethalCertain && mergedAnyDd)
            {
                CraneJointMinDamage = anyCraneDmgSample ? minDmg : -1,
                CraneJointMaxDamage = anyCraneDmgSample ? maxDmg : -1,
                CraneJointCasterLabel = resolvedMergedCraneCaster,
                HasReachableUnplacedCombatant = anyReachableUnplacedCombatant,
                ReachableUnplacedCombatantLabel = mergedUnplacedNames != null && mergedUnplacedNames.Count > 0 ? string.Join("、", mergedUnplacedNames) : string.Empty,
                HasOtherUnresolvedThreats = anyOtherUnresolvedThreats || anyUnresolved && !anyReachableUnplacedCombatant
            };
            return WithFormattedCard(combined, maxDisplayEntries);
        }

        private static string ExtractCasterFromNote(string note)
        {
            if (string.IsNullOrEmpty(note)) return string.Empty;
            int idx = note.IndexOf("被 ", StringComparison.Ordinal);
            if (idx < 0) return string.Empty;
            int start = idx + 2;
            int end = note.IndexOf(" 技能", start, StringComparison.Ordinal);
            return end > start ? note.Substring(start, end - start) : string.Empty;
        }

        private static string BuildCraneTeleportNote(
            bool willTeleport,
            bool uncertainTeleport,
            bool lethalRisk,
            bool lethalCertain,
            string casterName,
            bool actorHasBorn,
            int minDmgPerStrike = MonsterDiceModel.CraneTeleportDamage,
            int maxDmgPerStrike = MonsterDiceModel.CraneTeleportDamage,
            bool hasPositionUncertainty = false,
            bool hasCastGateUncertainty = true)
        {
            string who = !string.IsNullOrEmpty(casterName) ? casterName : "铜盏仙鹤";
            string dmgPhrase;
            if (maxDmgPerStrike <= 0)
            {
                dmgPhrase = "技能（免伤）并传送至出生点";
            }
            else if (minDmgPerStrike >= maxDmgPerStrike)
            {
                dmgPhrase = "技能造成" + maxDmgPerStrike + "伤并传送至出生点";
            }
            else
            {
                dmgPhrase = "技能造成" + minDmgPerStrike + "~" + maxDmgPerStrike + "伤并传送至出生点";
            }
            if (willTeleport)
            {
                string destNote = actorHasBorn ? "后续受击按出生点存活计" : "出生点待确认";
                string suffix = lethalCertain
                    ? ("（低血量将被直接击倒；" + destNote + "）")
                    : (lethalRisk
                        ? ("（血量待确认/可能击倒；" + destNote + "）")
                        : ("（" + destNote + "）"));
                return "将被 " + who + " " + dmgPhrase + suffix;
            }
            if (uncertainTeleport)
            {
                // R6-L2: Name the actual uncertain input(s) (出生点 / 位置 / 冷却/难度) instead of hardcoded "冷却/难度待确认".
                var reasons = new List<string>(3);
                if (!actorHasBorn) reasons.Add("出生点");
                if (hasPositionUncertainty) reasons.Add("位置");
                if (hasCastGateUncertainty) reasons.Add("冷却/难度");
                string destNote = (reasons.Count > 0 ? string.Join("及", reasons) : "状态") + "待确认";
                string suffix = lethalRisk
                    ? ("（低血量可能直接击倒；" + destNote + "）")
                    : ("（" + destNote + "）");
                return "可能被 " + who + " " + dmgPhrase + suffix;
            }
            return string.Empty;
        }

        private static HashSet<int> CollectDirectedNeighborhood(BoardGraph board, int originLandId, int maxSteps, int step1ForbiddenBacktrackId)
        {
            var visited = new HashSet<int>();
            if (board == null || !board.Contains(originLandId)) return visited;
            visited.Add(originLandId);
            if (maxSteps <= 0) return visited;
            var q = new Queue<(int Node, int Dist)>();
            q.Enqueue((originLandId, 0));
            while (q.Count > 0)
            {
                var (cur, d) = q.Dequeue();
                if (d >= maxSteps) continue;
                var adj = board.GetValidNeighbors(cur);
                if (adj == null) continue;
                for (int i = 0; i < adj.Count; i++)
                {
                    int nxt = adj[i];
                    if (cur == originLandId && step1ForbiddenBacktrackId >= 0 && adj.Count > 1 && nxt == step1ForbiddenBacktrackId)
                        continue;
                    if (!board.Contains(nxt) || !visited.Add(nxt)) continue;
                    if (d + 1 < maxSteps) q.Enqueue((nxt, d + 1));
                }
            }
            return visited;
        }

        private static bool HasAnyIncomingEdge(BoardGraph board, int targetLandId)
        {
            if (board == null || !board.Contains(targetLandId)) return false;
            foreach (var node in board.ActiveNodes())
            {
                if (node.Id != targetLandId && board.IsValidNeighbor(node.Id, targetLandId))
                    return true;
            }
            return false;
        }

        private static int[] BuildWorldPlayerTiles(
            BoardGraph board,
            List<TrackedPlayer> trackedTeammates,
            List<TrackedPlayer> ddTeammates,
            SkillSimulationState state,
            int effectiveActorLandId,
            bool forceActorUnknown)
        {
            int trackedCount = trackedTeammates != null ? trackedTeammates.Count : 0;
            int totalTmCount = ddTeammates != null ? ddTeammates.Count : trackedCount;
            var tiles = new int[1 + totalTmCount];
            tiles[0] = (forceActorUnknown || state.IsActorTeleportDestinationUnknown || effectiveActorLandId < 0)
                ? -1
                : effectiveActorLandId;
            for (int ti = 0; ti < totalTmCount; ti++)
            {
                if (ti >= trackedCount)
                {
                    // Untracked unplaced teammates are not in SkillSimulationState.AliveTeammatesMask:
                    // mark as wildcard so their death to an earlier skill never suppresses actor combat!
                    tiles[1 + ti] = int.MaxValue;
                    continue;
                }
                if (ti < 63 && (state.AliveTeammatesMask & (1UL << ti)) == 0UL)
                {
                    tiles[1 + ti] = int.MinValue;
                    continue;
                }
                if (ti < 30 && state.IsTeammateTeleportDestinationUnknown(ti))
                {
                    tiles[1 + ti] = -1;
                    continue;
                }
                var tm = trackedTeammates[ti];
                int eff = tm != null
                    ? LandingThreatSkillSimulator.ResolvePlayerEffectiveLand(board, tm, tm.LandId, ti < 30 && state.IsTeammateTeleported(ti))
                    : -1;
                tiles[1 + ti] = (eff >= 0 && board != null && board.Contains(eff)) ? eff : -1;
            }
            return tiles;
        }

        private static List<int> CollectEarlierPlacedSwallowOrigins(
            BoardGraph board,
            MonsterState[] orderedStates,
            int monsterIdx,
            int difficulty)
        {
            if (board == null || orderedStates == null || monsterIdx <= 0)
                return new List<int>(0);
            var targetMonster = monsterIdx < orderedStates.Length ? orderedStates[monsterIdx] : null;
            var origins = new List<int>(2);
            for (int i = 0; i < monsterIdx && i < orderedStates.Length; i++)
            {
                var sw = orderedStates[i];
                if (sw == null || sw.HeroId != MonsterDiceModel.HeroIdSwallow_1043) continue;
                if (targetMonster != null && sw.MonsterId != 0 && sw.MonsterId == targetMonster.MonsterId) continue;
                if (LandingThreatSkillSimulator.ResolveSwallowCastCertainty(sw, difficulty) == SkillCastCertainty.WillNotCast)
                    continue;
                if (sw.CurrentLandId < 0 || !board.Contains(sw.CurrentLandId))
                    return null; // Unplaced earlier active Swallow could be within 4 of ANY origin!
                if (!origins.Contains(sw.CurrentLandId))
                    origins.Add(sw.CurrentLandId);
            }
            return origins;
        }

        private static HashSet<int> BuildUnplacedRequiredOrigins(
            BoardGraph board,
            MonsterState monster,
            TurnPreRollBranch br,
            SkillSimulationState preStepState,
            IReadOnlyList<TrackedPlayer> trackedTeammates,
            ulong ownPreWalkKilledMask,
            IReadOnlyList<int> placedSwallowOrigins,
            out bool impossible)
        {
            impossible = false;
            if (board == null) return null;
            HashSet<int> allowed = null;
            bool isImpossible = false;

            void IntersectWith(HashSet<int> constraint)
            {
                if (isImpossible) return;
                if (constraint == null || constraint.Count == 0)
                {
                    isImpossible = true;
                    allowed = null;
                    return;
                }
                if (allowed == null)
                {
                    allowed = new HashSet<int>(constraint);
                }
                else
                {
                    allowed.IntersectWith(constraint);
                    if (allowed.Count == 0)
                    {
                        isImpossible = true;
                        allowed = null;
                    }
                }
            }

            // 1. Placed Swallow haste requires origin u within directed distance <= 4 of at least one placed Swallow.
            if (placedSwallowOrigins != null)
            {
                if (placedSwallowOrigins.Count == 0)
                {
                    impossible = true;
                    return null;
                }
                var swallowSet = new HashSet<int>();
                for (int si = 0; si < placedSwallowOrigins.Count; si++)
                {
                    var nb = CollectDirectedNeighborhood(board, placedSwallowOrigins[si], MonsterDiceModel.SwallowHasteRange, -1);
                    foreach (int nid in nb) swallowSet.Add(nid);
                }
                IntersectWith(swallowSet);
                if (isImpossible) { impossible = true; return null; }
            }

            // 2. Unplaced Crane victim-mask branch requires origin u to be one of the exact tiles producing that mask.
            if (br.UnplacedOriginConstraint != null)
            {
                IntersectWith(br.UnplacedOriginConstraint);
                if (isImpossible) { impossible = true; return null; }
            }

            // 3. R5 Recheck #2: When an unplaced ranged caster's OWN pre-walk skill killed placed teammate(s) in
            //    ownPreWalkKilledMask (e.g. Bear 1073 killing its taunter within <= 6), origin u MUST lie within
            //    that caster's skill range of every killed placed teammate's pre-skill tile!
            if (ownPreWalkKilledMask != 0UL && monster != null && trackedTeammates != null &&
                monster.HeroId != MonsterDiceModel.HeroIdPinata_1040)
            {
                bool isJelly = monster.HeroId == MonsterDiceModel.HeroIdJellyMage_1022;
                int skillRange = isJelly ? MonsterDiceModel.JellyMissileMinExclusiveRange : GetDirectDamageBoundaryRange(monster.HeroId);
                if (skillRange > 0)
                {
                    for (int ti = 0; ti < trackedTeammates.Count && ti < 10; ti++)
                    {
                        if ((ownPreWalkKilledMask & (1UL << ti)) == 0UL) continue;
                        if (preStepState.IsTeammateTeleportDestinationUnknown(ti)) continue;
                        var tm = trackedTeammates[ti];
                        if (tm == null) continue;
                        int tmPreLand = LandingThreatSkillSimulator.ResolvePlayerEffectiveLand(
                            board, tm, tm.LandId, preStepState.IsTeammateTeleported(ti));
                        if (tmPreLand < 0 || !board.Contains(tmPreLand)) continue;
                        var tmField = board.ComputeShortestPathsTo(tmPreLand);
                        var skillOrigins = new HashSet<int>();
                        IEnumerable<int> scan = allowed != null ? (IEnumerable<int>)allowed : EnumerateActiveNodeIds(board);
                        foreach (int u in scan)
                        {
                            int d = tmField.GetDistance(u);
                            if (d == int.MaxValue) continue;
                            if (isJelly ? (d > skillRange) : (d <= skillRange))
                                skillOrigins.Add(u);
                        }
                        IntersectWith(skillOrigins);
                        if (isImpossible) { impossible = true; return null; }
                    }
                }
            }

            return allowed;
        }

        private static bool HasAnyOriginWithOutgoingEdge(BoardGraph board, HashSet<int> requiredOrigins)
        {
            if (board == null || requiredOrigins == null || requiredOrigins.Count == 0)
                return false;
            foreach (int u in requiredOrigins)
            {
                var outEdges = board.GetValidNeighbors(u);
                if (outEdges != null && outEdges.Count > 0) return true;
            }
            return false;
        }

        private static bool CanUnplacedCombatantReachActor(
            BoardGraph board,
            MonsterState monster,
            TurnPreRollBranch br,
            SkillSimulationState postState,
            IReadOnlyList<TrackedPlayer> statePlayers,
            TrackedPlayer actor,
            int effectiveActorLandId,
            IReadOnlyList<int> knownBornTiles,
            HashSet<int> requiredOrigins)
        {
            return CanUnplacedCombatantReachTargetOnSingleOrigin(
                board, monster, br, statePlayers, actor, effectiveActorLandId,
                targetTeleportUnknown: postState.IsActorTeleportDestinationUnknown,
                excludedUnknownPlayerId: 0L,
                knownBornTiles, requiredOrigins);
        }

        private static bool CanUnplacedCombatantReachTeammate(
            BoardGraph board,
            MonsterState monster,
            TurnPreRollBranch br,
            SkillSimulationState postState,
            IReadOnlyList<TrackedPlayer> statePlayers,
            TrackedPlayer tm,
            int tmBitIdx,
            IReadOnlyList<int> knownBornTiles,
            HashSet<int> requiredOrigins,
            long unknownActorPlayerId = 0L)
        {
            if (tm == null || (postState.AliveTeammatesMask & (1UL << tmBitIdx)) == 0UL)
                return false;
            bool tmUnknown = postState.IsTeammateTeleportDestinationUnknown(tmBitIdx);
            int effLand = tmUnknown
                ? -1
                : LandingThreatSkillSimulator.ResolvePlayerEffectiveLand(board, tm, tm.LandId, postState.IsTeammateTeleported(tmBitIdx));
            return CanUnplacedCombatantReachTargetOnSingleOrigin(
                board, monster, br, statePlayers, tm, effLand,
                targetTeleportUnknown: tmUnknown,
                excludedUnknownPlayerId: postState.IsActorTeleportDestinationUnknown ? unknownActorPlayerId : 0L,
                knownBornTiles, requiredOrigins);
        }

        private static bool CanUnplacedCombatantReachTargetOnSingleOrigin(
            BoardGraph board,
            MonsterState monster,
            TurnPreRollBranch br,
            IReadOnlyList<TrackedPlayer> statePlayers,
            TrackedPlayer target,
            int fixedTargetLandId,
            bool targetTeleportUnknown,
            long excludedUnknownPlayerId,
            IReadOnlyList<int> knownBornTiles,
            HashSet<int> requiredOrigins)
        {
            if (board == null || monster == null || target == null || !br.EffectiveDistribution.CanMove || br.EffectiveDistribution.MaxSteps <= 0)
                return false;
            if (!target.CanBeAttacked)
                return false;
            // R5-H2: Share the exact crime/taunt eligibility rule (MonsterPathEngine.cs:2149) for actor AND teammates.
            bool isTauntTarget = monster.IsTaunted && monster.TauntTargetPlayerId == target.PlayerId;
            if (monster.RequiresCrimeTarget && target.CrimeNum <= 0 && !isTauntTarget)
                return false;
            if (requiredOrigins != null && requiredOrigins.Count == 0)
                return false;

            var targetTiles = new List<int>(4);
            if (!targetTeleportUnknown)
            {
                if (fixedTargetLandId < 0 || !board.Contains(fixedTargetLandId) || !HasAnyIncomingEdge(board, fixedTargetLandId))
                    return false;
                targetTiles.Add(fixedTargetLandId);
            }
            else if (knownBornTiles != null && knownBornTiles.Count > 0)
            {
                for (int i = 0; i < knownBornTiles.Count; i++)
                {
                    int bt = knownBornTiles[i];
                    if (board.Contains(bt) && HasAnyIncomingEdge(board, bt) && !targetTiles.Contains(bt))
                        targetTiles.Add(bt);
                }
            }
            else
            {
                foreach (var node in board.ActiveNodes())
                    if (HasAnyIncomingEdge(board, node.Id)) targetTiles.Add(node.Id);
            }
            if (targetTiles.Count == 0)
                return false;

            bool hasOriginConstraint = requiredOrigins != null;
            bool hasLonelyConstraint = br.IsUnplacedLonelyPerOrigin;
            bool needsPathRouting = HasActiveRoutingOverrideAwayFromTarget(board, monster, statePlayers, target.PlayerId, excludedUnknownPlayerId);

            if (!hasOriginConstraint && !hasLonelyConstraint && !needsPathRouting)
                return true;

            var probe = CloneForUpcomingTurn(monster, monster.DisplayName, canInitiateCombat: true);
            probe.SkillMoveKind = SkillMoveKind.None;

            for (int ti = 0; ti < targetTiles.Count; ti++)
            {
                int targetLand = targetTiles[ti];
                var targetField = board.ComputeShortestPathsTo(targetLand);
                var evalPlayers = BuildPlayersForUnplacedTarget(statePlayers, target, targetLand, excludedUnknownPlayerId);
                List<ShortestPathField> otherPlayerFields = hasLonelyConstraint
                    ? BuildLonelyOtherPlayerFields(board, evalPlayers, targetLand)
                    : null;

                IEnumerable<int> candidateOrigins = requiredOrigins != null
                    ? (IEnumerable<int>)requiredOrigins
                    : EnumerateActiveNodeIds(board);
                int probedOrigins = 0;
                foreach (int u in candidateOrigins)
                {
                    if (!board.Contains(u)) continue;
                    int dToT = targetField.GetDistance(u);
                    var originDist = ResolveOriginDistribution(br, hasLonelyConstraint, u, dToT, otherPlayerFields);
                    if (!originDist.CanMove || originDist.MaxSteps <= 0) continue;
                    if (u != targetLand)
                    {
                        if (dToT == int.MaxValue || (long)dToT > originDist.MaxSteps) continue;
                        if (!needsPathRouting && dToT == 1 && originDist.ProbabilityAtLeast(1) > 0.0)
                            return true;
                    }
                    else if (originDist.MaxSteps < 2 && !board.IsValidNeighbor(targetLand, targetLand))
                    {
                        continue;
                    }
                    if (probedOrigins >= 256)
                    {
                        // Only fall back conservatively if >256 distinct origins lie within reach of targetLand!
                        return true;
                    }
                    probedOrigins++;
                    if (TryProbeUnplacedOrigin(board, probe, u, evalPlayers, target.PlayerId, targetLand, originDist))
                        return true;
                }
            }
            return false;
        }

        private static bool HasActiveRoutingOverrideAwayFromTarget(
            BoardGraph board,
            MonsterState monster,
            IReadOnlyList<TrackedPlayer> statePlayers,
            long targetPlayerId,
            long excludedUnknownPlayerId)
        {
            if (monster == null || statePlayers == null) return false;
            if (monster.IsTaunted && monster.TauntTargetPlayerId != 0 && monster.TauntTargetPlayerId != targetPlayerId)
            {
                for (int i = 0; i < statePlayers.Count; i++)
                {
                    var p = statePlayers[i];
                    if (p == null || p.PlayerId != monster.TauntTargetPlayerId || p.PlayerId == excludedUnknownPlayerId) continue;
                    if (p.IsAlive && !p.IsConfirmedAbsent && !p.IsPresenceQuarantined && p.IsTargetable && board.Contains(p.LandId))
                        return true;
                }
            }
            if (monster.ChasesProblemStudent || monster.ChasesMandarinDuckMark)
            {
                if (monster.BossTargetPlayerId != 0 && monster.BossTargetPlayerId != targetPlayerId)
                    return true;
                for (int i = 0; i < statePlayers.Count; i++)
                {
                    var p = statePlayers[i];
                    if (p == null || p.PlayerId == targetPlayerId || p.PlayerId == excludedUnknownPlayerId) continue;
                    if (!p.IsAlive || p.IsConfirmedAbsent || p.IsPresenceQuarantined || !board.Contains(p.LandId)) continue;
                    if ((monster.ChasesProblemStudent && p.HasProblemStudentMark) ||
                        (monster.ChasesMandarinDuckMark && p.HasMandarinDuckMark))
                        return true;
                }
            }
            return false;
        }

        private static List<TrackedPlayer> BuildPlayersForUnplacedTarget(
            IReadOnlyList<TrackedPlayer> statePlayers,
            TrackedPlayer target,
            int targetLandId,
            long excludedUnknownPlayerId)
        {
            var list = new List<TrackedPlayer>(statePlayers != null ? statePlayers.Count + 1 : 2);
            bool foundTarget = false;
            if (statePlayers != null)
            {
                for (int i = 0; i < statePlayers.Count; i++)
                {
                    var p = statePlayers[i];
                    if (p == null) continue;
                    if (p.PlayerId == target.PlayerId)
                    {
                        foundTarget = true;
                        list.Add(p.IsAlive && p.LandId == targetLandId
                            ? p
                            : ClonePlayerAtLand(p, targetLandId, isAliveOverride: true));
                    }
                    else if (excludedUnknownPlayerId != 0L && p.PlayerId == excludedUnknownPlayerId && p.IsAlive)
                    {
                        list.Add(ClonePlayerAtLand(p, p.LandId, isAliveOverride: false));
                    }
                    else
                    {
                        list.Add(p);
                    }
                }
            }
            if (!foundTarget && target != null)
                list.Add(ClonePlayerAtLand(target, targetLandId, isAliveOverride: true));
            return list;
        }

        private static List<ShortestPathField> BuildLonelyOtherPlayerFields(
            BoardGraph board,
            IReadOnlyList<TrackedPlayer> evalPlayers,
            int targetLandId)
        {
            var fields = new List<ShortestPathField>(4);
            if (board == null || evalPlayers == null) return fields;
            var seenTiles = new HashSet<int> { targetLandId };
            for (int i = 0; i < evalPlayers.Count; i++)
            {
                var p = evalPlayers[i];
                if (p == null || !p.IsAlive || p.IsConfirmedAbsent || p.IsPresenceQuarantined) continue;
                if (p.LandId < 0 || !board.Contains(p.LandId) || !seenTiles.Add(p.LandId)) continue;
                fields.Add(board.ComputeShortestPathsTo(p.LandId));
            }
            return fields;
        }

        private static IEnumerable<int> EnumerateActiveNodeIds(BoardGraph board)
        {
            foreach (var node in board.ActiveNodes())
                yield return node.Id;
        }

        private static MonsterStepDistribution ResolveOriginDistribution(
            TurnPreRollBranch br,
            bool hasLonelyConstraint,
            int originLandId,
            int distToTarget,
            List<ShortestPathField> otherPlayerFields)
        {
            if (!hasLonelyConstraint) return br.EffectiveDistribution;
            bool anyIn4 = distToTarget <= MonsterDiceModel.LonelySafeRadius;
            if (!anyIn4 && otherPlayerFields != null)
            {
                for (int i = 0; i < otherPlayerFields.Count; i++)
                {
                    if (otherPlayerFields[i].GetDistance(originLandId) <= MonsterDiceModel.LonelySafeRadius)
                    {
                        anyIn4 = true;
                        break;
                    }
                }
            }
            return anyIn4 ? br.LonelyNoHasteDistribution : br.LonelyWithHasteDistribution;
        }

        private static bool TryProbeUnplacedOrigin(
            BoardGraph board,
            MonsterState probe,
            int originLandId,
            List<TrackedPlayer> evalPlayers,
            long targetPlayerId,
            int targetLandId,
            MonsterStepDistribution originDist)
        {
            var outNeighbors = board.GetValidNeighbors(originLandId);
            if (outNeighbors == null || outNeighbors.Count == 0) return false;

            probe.CurrentLandId = originLandId;
            probe.TurnStartLandId = originLandId;
            probe.FromLandId = -1;
            probe.FrontNodeIds = Array.Empty<int>();
            var evDefault = MonsterPathEngine.ComputeFirstContactForLanding(
                board, probe, evalPlayers, targetPlayerId, targetLandId, originDist.MaxSteps, collectEncounterGroups: false);
            if (HasPositiveFirstContactHit(evDefault, originDist))
                return true;

            // On fork origins (>= 3 exits), step 1 without taunt/boss override can face any single exit arrow.
            if (outNeighbors.Count >= 3)
            {
                var singleFront = new int[1];
                probe.FrontNodeIds = singleFront;
                for (int i = 0; i < outNeighbors.Count; i++)
                {
                    singleFront[0] = outNeighbors[i];
                    var evFork = MonsterPathEngine.ComputeFirstContactForLanding(
                        board, probe, evalPlayers, targetPlayerId, targetLandId, originDist.MaxSteps, collectEncounterGroups: false);
                    if (HasPositiveFirstContactHit(evFork, originDist))
                        return true;
                }
                probe.FrontNodeIds = Array.Empty<int>();
            }
            return false;
        }

        private static bool HasPositiveFirstContactHit(FirstContactEvaluation eval, MonsterStepDistribution dist)
        {
            if (eval == null) return false;
            if (eval.HasUnresolvedHorizon) return true;
            for (int i = 0; i < eval.TargetHits.Count; i++)
            {
                var hit = eval.TargetHits[i];
                if (hit.DistanceSteps <= 0 || hit.DistanceSteps > dist.MaxSteps) continue;
                if (!hit.HasPositiveSupport) continue;
                if (dist.ProbabilityAtLeast(hit.DistanceSteps) > 0.0) return true;
            }
            return false;
        }

        private static bool CanUnknownTeammateBornInterceptEncounter(
            BoardGraph board,
            EligibleMonsterEval item,
            FirstContactEvaluation eval,
            MonsterStepDistribution dist,
            int effectiveActorLandId,
            TrackedPlayer origSelf,
            List<TrackedPlayer> trackedTeammates,
            List<TrackedPlayer> statePlayers,
            int localPlayerIdx,
            long localPlayerId,
            SkillSimulationState postState,
            IReadOnlyList<int> knownBornTiles,
            out bool hasTightMin,
            out double tightMinP,
            out double tightMinLog,
            out bool tightMinPos)
        {
            hasTightMin = false;
            tightMinP = 0.0;
            tightMinLog = double.NegativeInfinity;
            tightMinPos = false;
            if (!postState.HasAnySurvivingUnknownTeleportTeammate || board == null || item.EvalState == null ||
                eval == null || eval.TargetHits.Count == 0 || trackedTeammates == null || trackedTeammates.Count == 0)
            {
                return false;
            }

            int unknownAttackableCount = 0;
            bool anyEarlierSeat = false;
            TrackedPlayer repTm = null;
            for (int ti = 0; ti < trackedTeammates.Count && ti < 30; ti++)
            {
                if ((postState.AliveTeammatesMask & (1UL << ti)) == 0UL || !postState.IsTeammateTeleportDestinationUnknown(ti))
                    continue;
                var tm = trackedTeammates[ti];
                if (tm == null || !tm.CanBeAttacked || (item.EvalState.RequiresCrimeTarget && tm.CrimeNum <= 0))
                    continue;
                unknownAttackableCount++;
                if (repTm == null || tm.Slot < repTm.Slot || (tm.Slot == repTm.Slot && tm.PlayerId < repTm.PlayerId))
                    repTm = tm;
                if (origSelf != null && (tm.Slot < origSelf.Slot || (tm.Slot == origSelf.Slot && tm.PlayerId < origSelf.PlayerId)))
                    anyEarlierSeat = true;
            }
            if (unknownAttackableCount == 0 || repTm == null) return false;

            int maxTargetStep = eval.HasUnresolvedHorizon ? 21 : 0;
            if (!eval.HasUnresolvedHorizon)
            {
                for (int hi = 0; hi < eval.TargetHits.Count; hi++)
                {
                    var h = eval.TargetHits[hi];
                    if (h.HasPositiveSupport && h.DistanceSteps <= dist.MaxSteps && h.DistanceSteps > maxTargetStep)
                        maxTargetStep = h.DistanceSteps;
                }
            }
            if (maxTargetStep <= 0) return false;

            var candidateInterceptBorns = new List<int>(8);
            int totalFeasibleBornCount = 0;
            void ConsiderBorn(int b)
            {
                if (!board.Contains(b)) return;
                totalFeasibleBornCount++;
                if (b == effectiveActorLandId)
                {
                    if (anyEarlierSeat) candidateInterceptBorns.Add(b);
                }
                else if (maxTargetStep > 1 &&
                         LandingThreatSkillSimulator.DirectedDistance(board, item.EvalState.CurrentLandId, b) < maxTargetStep)
                {
                    candidateInterceptBorns.Add(b);
                }
            }
            if (knownBornTiles != null && knownBornTiles.Count > 0)
            {
                for (int i = 0; i < knownBornTiles.Count; i++) ConsiderBorn(knownBornTiles[i]);
            }
            else
            {
                foreach (var node in board.ActiveNodes()) ConsiderBorn(node.Id);
            }
            if (candidateInterceptBorns.Count == 0) return false;

            var baseGrouped = BuildGroupedEntry(item, eval, dist, string.Empty, false, false, false);
            if (baseGrouped == null) return false;

            var baseEvalPlayers = BuildActorAlignedPlayers(statePlayers, localPlayerIdx, localPlayerId, origSelf, effectiveActorLandId);
            if (unknownAttackableCount == 1 && candidateInterceptBorns.Count <= 32)
            {
                bool allFeasibleTried = candidateInterceptBorns.Count >= totalFeasibleBornCount;
                double minP = allFeasibleTried ? double.PositiveInfinity : baseGrouped.AttackProbability;
                double minLog = allFeasibleTried ? double.PositiveInfinity : baseGrouped.LogAttackProbability;
                bool minPos = allFeasibleTried || baseGrouped.HasPositiveSupport;
                bool anyChanged = false;
                for (int bi = 0; bi < candidateInterceptBorns.Count; bi++)
                {
                    var testPlayers = ClonePlayersWithTeammateAt(baseEvalPlayers, repTm, candidateInterceptBorns[bi]);
                    var evB = MonsterPathEngine.ComputeFirstContactForLanding(
                        board, item.EvalState, testPlayers, localPlayerId, effectiveActorLandId, dist.MaxSteps, collectEncounterGroups: false);
                    var gB = BuildGroupedEntry(item, evB, dist, string.Empty, false, false, false);
                    double pB = gB != null ? gB.MinAttackProbabilityAcrossReachableStates : 0.0;
                    double logB = gB != null ? gB.MinAttackLogProbabilityAcrossReachableStates : double.NegativeInfinity;
                    bool posB = gB != null && gB.MinAcrossReachableHasPositiveSupport;
                    if (gB == null || pB < baseGrouped.AttackProbability - 1e-12 || (baseGrouped.IsExactCertain && !gB.IsExactCertain))
                        anyChanged = true;
                    if (pB < minP) minP = pB;
                    if (logB < minLog) minLog = logB;
                    minPos = minPos && posB;
                }
                if (!anyChanged) return false;
                if (minP > 0.0 || minPos)
                {
                    hasTightMin = true;
                    tightMinP = minP;
                    tightMinLog = minLog;
                    tightMinPos = minPos;
                }
                return true;
            }

            var allBlockPlayers = new List<TrackedPlayer>(baseEvalPlayers.Count + candidateInterceptBorns.Count);
            for (int pi = 0; pi < baseEvalPlayers.Count; pi++) allBlockPlayers.Add(baseEvalPlayers[pi]);
            for (int bi = 0; bi < candidateInterceptBorns.Count; bi++)
            {
                var syn = ClonePlayerAtLand(repTm, candidateInterceptBorns[bi], isAliveOverride: true);
                syn.PlayerId = -100000L - bi;
                allBlockPlayers.Add(syn);
            }
            var evAll = MonsterPathEngine.ComputeFirstContactForLanding(
                board, item.EvalState, allBlockPlayers, localPlayerId, effectiveActorLandId, dist.MaxSteps, collectEncounterGroups: false);
            var gAll = BuildGroupedEntry(item, evAll, dist, string.Empty, false, false, false);
            double pAll = gAll != null ? gAll.MinAttackProbabilityAcrossReachableStates : 0.0;
            if (gAll != null && pAll >= baseGrouped.AttackProbability - 1e-12 && (!baseGrouped.IsExactCertain || gAll.IsExactCertain))
                return false;
            return true;
        }

        private static List<TrackedPlayer> BuildActorAlignedPlayers(
            List<TrackedPlayer> statePlayers,
            int localPlayerIdx,
            long localPlayerId,
            TrackedPlayer origSelf,
            int effectiveActorLandId)
        {
            var list = new List<TrackedPlayer>(statePlayers != null ? statePlayers.Count + 1 : 2);
            bool foundActor = false;
            if (statePlayers != null)
            {
                for (int i = 0; i < statePlayers.Count; i++)
                {
                    var p = statePlayers[i];
                    if (p != null && (i == localPlayerIdx || p.PlayerId == localPlayerId))
                    {
                        foundActor = true;
                        list.Add(p.LandId == effectiveActorLandId && p.IsAlive ? p : ClonePlayerAtLand(p, effectiveActorLandId, isAliveOverride: true));
                    }
                    else
                    {
                        list.Add(p);
                    }
                }
            }
            if (!foundActor && origSelf != null)
                list.Add(ClonePlayerAtLand(origSelf, effectiveActorLandId, isAliveOverride: true));
            return list;
        }

        private static List<TrackedPlayer> ClonePlayersWithTeammateAt(List<TrackedPlayer> basePlayers, TrackedPlayer repTm, int landId)
        {
            var list = new List<TrackedPlayer>(basePlayers.Count + 1);
            bool replaced = false;
            for (int i = 0; i < basePlayers.Count; i++)
            {
                var p = basePlayers[i];
                if (p != null && p.PlayerId == repTm.PlayerId)
                {
                    list.Add(ClonePlayerAtLand(repTm, landId, isAliveOverride: true));
                    replaced = true;
                }
                else
                {
                    list.Add(p);
                }
            }
            if (!replaced) list.Add(ClonePlayerAtLand(repTm, landId, isAliveOverride: true));
            return list;
        }
    }
}
