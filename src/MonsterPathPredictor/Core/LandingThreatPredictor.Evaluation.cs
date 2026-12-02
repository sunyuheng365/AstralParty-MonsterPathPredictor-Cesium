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
            IReadOnlyDictionary<int, TileStopFlags> tileStops)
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
                    board, eligibleMonsters, orderedForDest, candidateSpec.LandId, knownBornTiles);
                if (candidateBorns.Count > 0)
                {
                    var perDestSummaries = new List<LandingTileThreatSummary>(candidateBorns.Count);
                    for (int bi = 0; bi < candidateBorns.Count; bi++)
                    {
                        perDestSummaries.Add(EvaluateSingleCandidateWithFixedActorBorn(
                            board, eligibleMonsters, players, localPlayerIdx, localPlayerId, candidateSpec,
                            maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                            difficulty, isTeammateActor, actorDisplayLabel, tileStops, knownBornTiles,
                            actorBornOverride: candidateBorns[bi], reportActorHasBorn: false));
                    }
                    if (perDestSummaries.Count == 1)
                        return perDestSummaries[0];
                    return CombineUnknownActorBornSummaries(
                        perDestSummaries, board, orderedForDest, rawSelf, candidateSpec, candidateBorns,
                        difficulty, maxDisplayEntries, isTeammateActor, actorDisplayLabel);
                }
            }

            int? fixedBornOverride = (!selfHasKnownBorn && singletonBorn.HasValue) ? singletonBorn : null;
            bool reportHasBorn = selfHasKnownBorn || singletonBorn.HasValue;
            return EvaluateSingleCandidateWithFixedActorBorn(
                board, eligibleMonsters, players, localPlayerIdx, localPlayerId, candidateSpec,
                maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                difficulty, isTeammateActor, actorDisplayLabel, tileStops, knownBornTiles,
                actorBornOverride: fixedBornOverride, reportActorHasBorn: reportHasBorn);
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
            bool reportActorHasBorn)
        {
            int candidateLandId = candidateSpec.LandId;
            int? singletonTeammateBorn = knownBornTiles != null && knownBornTiles.Count == 1 ? (int?)knownBornTiles[0] : null;
            var origSelf = actorBornOverride.HasValue
                ? ClonePlayerAtLand(players[localPlayerIdx], players[localPlayerIdx].LandId, players[localPlayerIdx].IsAlive, actorBornOverride)
                : players[localPlayerIdx];

            var hypotheticalPlayers = new List<TrackedPlayer>(players.Count);
            var trackedTeammates = new List<TrackedPlayer>(4);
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
                if (i != localPlayerIdx && p != null && p.IsAlive && !p.IsConfirmedAbsent &&
                    !p.IsPresenceQuarantined && board.Contains(p.LandId) && trackedTeammates.Count < 10)
                {
                    trackedTeammates.Add(p);
                }
            }
            trackedTeammates.Sort((a, b) =>
            {
                int sc = a.Slot.CompareTo(b.Slot);
                return sc != 0 ? sc : a.PlayerId.CompareTo(b.PlayerId);
            });
            for (int ti = 0; ti < trackedTeammates.Count; ti++)
                teammateBitById[trackedTeammates[ti].PlayerId] = ti;

            var orderedStates = new MonsterState[eligibleMonsters.Count];
            for (int i = 0; i < eligibleMonsters.Count; i++)
                orderedStates[i] = eligibleMonsters[i].EvalState;

            ulong fullAliveMask = trackedTeammates.Count == 0 ? 0UL : ((1UL << trackedTeammates.Count) - 1UL);
            var initialState = new SkillSimulationState(fullAliveMask, 0u, 0u);

            // Even when CanBeAttacked == false (stealth), still evaluate crane (1045) skill damage & teleport!
            if (!origSelf.CanBeAttacked || eligibleMonsters.Count == 0)
            {
                LandingThreatSkillSimulator.EvaluateExactActorCraneTelemetry(
                    board, orderedStates, origSelf, candidateLandId, origSelf.BornLandId, difficulty,
                    out bool stealthCraneTp, out bool stealthCraneUncertain, out bool stealthCraneLethal, out string stealthCraneName,
                    out _, out _, out bool stealthPosUnc, out bool stealthCastUnc);
                const bool stealthCraneLethalCertain = false;
                bool stealthUnresolved = origSelf.CanBeAttacked
                    ? unresolvedRoster
                    : (hasUnplacedPossibleCrane ||
                       stealthCraneUncertain ||
                       (stealthCraneTp && !reportActorHasBorn) ||
                       (missingMonstersPossible && (difficulty < 0 || difficulty >= MonsterDiceModel.CraneTeleportMinDifficulty)));
                string stealthNote = (!origSelf.CanBeAttacked && (eligibleMonsters.Count > 0 || hasUnplacedPossibleCrane))
                    ? "按当前隐匿/免战状态估算"
                    : string.Empty;
                MonsterDiceModel.GetFeasibleCraneDamageBounds(origSelf, out int stealthMinDmg, out int stealthMaxDmg);
                string craneNote = BuildCraneTeleportNote(
                    stealthCraneTp, stealthCraneUncertain, stealthCraneLethal, stealthCraneLethalCertain,
                    stealthCraneName, actorHasBorn: reportActorHasBorn,
                    minDmgPerStrike: stealthMinDmg, maxDmgPerStrike: stealthMaxDmg,
                    hasPositionUncertainty: stealthPosUnc, hasCastGateUncertainty: stealthCastUnc);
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
                    actorDisplayLabel: actorDisplayLabel,
                    willBeTeleportedByCrane: stealthCraneTp,
                    craneTeleportUncertain: stealthCraneUncertain,
                    craneTeleportLethalRisk: stealthCraneLethal,
                    craneTeleportNote: craneNote,
                    craneTeleportLethalCertain: stealthCraneLethalCertain);
                return WithFormattedCard(emptySummary, maxDisplayEntries);
            }

            return EvaluateCombatCandidateWithSkills(
                board, eligibleMonsters, orderedStates, hypotheticalPlayers, trackedTeammates,
                teammateBitById, localPlayerIdx, localPlayerId, origSelf, candidateSpec,
                fullAliveMask, initialState, maxDisplayEntries, unresolvedRoster, missingMonstersPossible,
                hasUnplacedPossibleCrane, difficulty, isTeammateActor, actorDisplayLabel, tileStops,
                knownBornTiles, reportActorHasBorn);
        }

        private static LandingTileThreatSummary EvaluateCombatCandidateWithSkills(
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
            int maxDisplayEntries,
            bool unresolvedRoster,
            bool missingMonstersPossible,
            bool hasUnplacedPossibleCrane,
            int difficulty,
            bool isTeammateActor,
            string actorDisplayLabel,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            List<int> knownBornTiles,
            bool reportActorHasBorn)
        {
            const int MaxSimulatedStates = 64;
            int candidateLandId = candidateSpec.LandId;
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
            bool willBeTeleportedByCrane = false;
            bool craneTeleportUncertain = false;
            bool craneTeleportLethalRisk = false;
            bool craneTeleportLethalCertain = false;
            string craneCasterName = string.Empty;

            var primaryState = initialState;

            for (int mi = 0; mi < eligibleMonsters.Count; mi++)
            {
                var item = eligibleMonsters[mi];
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
                    var branches = LandingThreatSkillSimulator.EvaluatePreRollBranches(
                        board, orderedStates, mi, st, origSelf, candidateLandId,
                        trackedTeammates, hypotheticalPlayers, difficulty, orderedStatesList.Count, knownBornTiles);

                    for (int bi = 0; bi < branches.Count; bi++)
                    {
                        var br = branches[bi];
                        if (br.HasUnresolvedPreRoll) hasUnresolved = true;
                        bool isBaselineBranch = isPrimaryPreState && br.IsPrimaryBaseline;
                        string branchCause = !string.IsNullOrEmpty(br.BranchCauseLabel) ? br.BranchCauseLabel : inheritedCause;
                        if (isBaselineBranch)
                        {
                            nextPrimaryState = br.PostState;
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

                        // R2-M20 + R3-H4: Enforce bounded simulation state budget while MERGING overflow states
                        // conservatively (unioning future Swallow indices into SwallowUncertainFuture) instead of
                        // silently discarding possible future attackers!
                        if (isBaselineBranch || nextReachable.Count < MaxSimulatedStates)
                        {
                            nextReachable.Add(br.PostState);
                            if (!isBaselineBranch && !string.IsNullOrEmpty(branchCause) && !nextStateCauseMap.ContainsKey(br.PostState))
                                nextStateCauseMap[br.PostState] = branchCause;
                        }
                        else
                        {
                            hasUnresolved = true;
                            overflowMerged = hasOverflowMerged
                                ? MergeOverflowSimulationState(overflowMerged, br.PostState)
                                : br.PostState;
                            hasOverflowMerged = true;
                        }
                        if (item.IsUnplacedCombatant && br.EffectiveDistribution.CanMove)
                        {
                            hasUnresolved = true;
                        }
                        if (nextReachable.Count < MaxSimulatedStates)
                        {
                            AddCraneStruckTeammateKoStates(br.PostState, br.CraneStruckTeammateBits, trackedTeammates.Count, nextReachable);
                            if (item.IsUnplacedCombatant && br.EffectiveDistribution.CanMove)
                            {
                                // R5-H13 + R6-M1: Only branch on an unplaced combatant knocking out a teammate when
                                // its effective step distribution at rank mi can actually move and encounter that teammate!
                                for (int ti = 0; ti < trackedTeammates.Count && ti < 10 && nextReachable.Count < MaxSimulatedStates; ti++)
                                {
                                    if (CanUnplacedCombatantReachTeammate(
                                            board, item.EvalState, br.EffectiveDistribution, br.PostState,
                                            trackedTeammates[ti], ti, knownBornTiles))
                                    {
                                        nextReachable.Add(br.PostState.WithAliveMask(br.PostState.AliveTeammatesMask & ~(1UL << ti)));
                                    }
                                }
                            }
                        }

                        if (!item.CanInitiateCombat) continue;

                        LandingMonsterThreatEntry grouped = null;
                        FirstContactEvaluation eval = null;
                        LandingMonsterThreatEntry unkBornEntry = null;
                        if (br.EffectiveDistribution.CanMove)
                        {
                            if (br.PostState.IsActorTeleportDestinationUnknown && knownBornTiles.Count > 0)
                            {
                                // R4-H5: Known Born tiles restrict feasible destinations strictly to knownBornTiles
                                // (NEVER evaluate impossible pre-teleport tile br.EffectiveActorLandId!).
                                grouped = EvaluateKnownBornSetThreat(
                                    mi, item, board, br.PostState, br.EffectiveDistribution,
                                    knownBornTiles, GetOrEvaluate, out eval, origSelf, trackedTeammates, GetPlayersFor(br.PostState), localPlayerIdx, localPlayerId);
                                if (eval != null && eval.HasUnresolvedHorizon) hasUnresolved = true;
                            }
                            else
                            {
                                eval = GetOrEvaluate(mi, br.PostState, br.EffectiveDistribution, br.EffectiveActorLandId);
                                if (eval.HasUnresolvedHorizon) hasUnresolved = true;

                                bool unkTmCanAffect = CanUnknownTeammateBornInterceptEncounter(
                                    board, item, eval, br.EffectiveDistribution, br.EffectiveActorLandId,
                                    origSelf, trackedTeammates, GetPlayersFor(br.PostState), localPlayerIdx, localPlayerId,
                                    br.PostState, knownBornTiles,
                                    out bool hasTightUnkTmMin, out double tightUnkTmMinP, out double tightUnkTmMinLog, out bool tightUnkTmMinPos);
                                grouped = BuildGroupedEntry(
                                    item, eval, br.EffectiveDistribution,
                                    br.SkillProvenanceNote, br.PostState.IsActorTeleported,
                                    br.PostState.IsActorTeleportDestinationUnknown,
                                    unkTmCanAffect && !hasTightUnkTmMin);
                                if (grouped != null && unkTmCanAffect && hasTightUnkTmMin)
                                {
                                    grouped = CloneEntryWithReduction(
                                        grouped, null, tightUnkTmMinP, tightUnkTmMinLog, tightUnkTmMinPos,
                                        minExact: false, isReduction: false);
                                }

                                // R3-M1 + R4-H5: Without Born metadata, preserve feasible attackers starting at step 1!
                                if (br.PostState.IsActorTeleportDestinationUnknown)
                                {
                                    unkBornEntry = EvaluateUnknownActorBornBestThreat(
                                        mi, item, board, br.PostState, br.EffectiveDistribution,
                                        br.EffectiveActorLandId, knownBornTiles, GetPlayersFor(br.PostState),
                                        localPlayerId, GetOrEvaluate);
                                }
                            }
                        }

                        // R1-H2 + R4-L2: Assign baselineEntry FIRST before comparing unknown-Born alternatives!
                        if (isBaselineBranch)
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
                                    bestHigherState = br.PostState;
                                    bestHigherDist = br.EffectiveDistribution;
                                    bestHigherWasFromAltSkillBranch = br.PostState.AliveTeammatesMask == fullAliveMask;
                                    bool samePosAndKoAsPrimary =
                                        br.PostState.AliveTeammatesMask == nextPrimaryState.AliveTeammatesMask &&
                                        br.PostState.TeleportedPlayersBits == nextPrimaryState.TeleportedPlayersBits &&
                                        br.PostState.UnknownTeleportTeammatesBits == nextPrimaryState.UnknownTeleportTeammatesBits;
                                    string effectiveHigherCause = (samePosAndKoAsPrimary && !string.IsNullOrEmpty(inheritedCause))
                                        ? inheritedCause
                                        : (!string.IsNullOrEmpty(branchCause)
                                            ? branchCause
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
                                    reductionState = br.PostState;
                                }
                                hasReduction = true;
                            }
                        }

                        if (unkBornEntry != null && IsStrictlyHigherOutcome(unkBornEntry, baselineEntry))
                        {
                            if (bestHigherEntry == null || IsStrictlyHigherOutcome(unkBornEntry, bestHigherEntry))
                            {
                                bestHigherEntry = unkBornEntry;
                                bestHigherState = br.PostState;
                                bestHigherDist = br.EffectiveDistribution;
                                bestHigherWasFromAltSkillBranch = true;
                                bestHigherCauseLabel = "铜盏仙鹤传送落点待确认";
                            }
                        }

                        if (eval != null && nextReachable.Count < MaxSimulatedStates)
                        {
                            AddEncounterDefenderKoStates(
                                br.PostState, br.CraneStruckTeammateBits, eval.EncounterDefenderGroups,
                                teammateBitById, localPlayerId, trackedTeammates.Count, nextReachable);
                        }
                    }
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

                    if (hasReduction)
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
                        bestHigherEntry.SkillProvenanceNote));
                }
            }

            // R5-H4 + R5-M1 + R5-M2 + R6-L2: Reconcile Crane teleport, cumulative strike lethality, and exact uncertainty causes!
            LandingThreatSkillSimulator.EvaluateExactActorCraneTelemetry(
                board, orderedStates, origSelf, candidateLandId, origSelf.BornLandId, difficulty,
                out bool exactWillTp, out bool exactTpUncertain, out bool exactLethalRisk, out string exactCasterName,
                out _, out _, out bool exactPosUnc, out bool exactCastUnc);
            willBeTeleportedByCrane = exactWillTp;
            craneTeleportUncertain = exactTpUncertain;
            craneTeleportLethalRisk = exactLethalRisk;
            if (!string.IsNullOrEmpty(exactCasterName))
                craneCasterName = exactCasterName;

            return FinalizeCandidateSummary(
                board, eligibleMonsters, orderedStates, hypotheticalPlayers, trackedTeammates, teammateBitById,
                localPlayerIdx, localPlayerId, origSelf, candidateSpec, fullAliveMask, initialState,
                entries, conditionalThreats, anyAttackProb, baselineAnyCertain, hasAnyPositiveSupport,
                anyEarlierStackedDefender, anyEarlierCombatReduction, hasUnresolved, unresolvedRoster,
                missingMonstersPossible,
                willBeTeleportedByCrane, craneTeleportUncertain, craneTeleportLethalRisk, craneTeleportLethalCertain, craneCasterName,
                needCrimeQualification, preActionStatesByMonster, playersByPosKeyCache,
                difficulty, isTeammateActor, actorDisplayLabel, maxDisplayEntries, GetOrEvaluate, knownBornTiles, reportActorHasBorn,
                exactPosUnc, exactCastUnc);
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
            bool craneCastUncertain = true)
        {
            int candidateLandId = candidateSpec.LandId;
            var dpMemo = new Dictionary<(int MonsterIdx, SkillSimulationState State), (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit)>();
            int dpWorkBudget = 2048;
            bool dpBudgetExhausted = false;
            var trackedDp = entries.Count > 0
                ? EvaluateWorstCaseRemaining(
                    0, initialState, board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                    trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty,
                    getOrEvaluate, dpMemo, ref dpWorkBudget, ref dpBudgetExhausted, knownBornTiles)
                : (MaxSurvival: 1.0, GuaranteedHit: false, AnyPositiveHit: false);
            if (dpBudgetExhausted) hasUnresolved = true;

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
                                        localPlayerId, difficulty, getOrEvaluate, dpMemo, ref dpWorkBudget, ref dpBudgetExhausted, knownBornTiles);
                                    if (dpBudgetExhausted) hasUnresolved = true;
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

            string qualificationNote = needCrimeQualification
                ? BuildExactCrimeQualificationNote(
                    board, eligibleMonsters, orderedStates, hypotheticalPlayers, trackedTeammates, teammateBitById,
                    playersByPosKeyCache, preActionStatesByMonster, fullAliveMask,
                    localPlayerIdx, localPlayerId, candidateLandId, origSelf, difficulty)
                : string.Empty;
            bool isConditionalStatus = !string.IsNullOrEmpty(qualificationNote);
            MonsterDiceModel.GetFeasibleCraneDamageBounds(origSelf, out int craneMinDmg, out int craneMaxDmg);
            string craneNote = BuildCraneTeleportNote(
                willBeTeleportedByCrane, craneTeleportUncertain, craneTeleportLethalRisk, craneTeleportLethalCertain,
                craneCasterName, actorHasBorn: actorBornValid,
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
                craneTeleportLethalCertain: craneTeleportLethalCertain);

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
            IReadOnlyList<int> knownBornTiles = null)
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

            var branches = LandingThreatSkillSimulator.EvaluatePreRollBranches(
                board, orderedStates, monsterIdx, state, origSelf, candidateLandId,
                trackedTeammates, hypotheticalPlayers, difficulty, memo.Count, knownBornTiles);

            (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit) combined = (0.0, true, true);
            bool hasCombined = false;

            for (int bi = 0; bi < branches.Count; bi++)
            {
                var br = branches[bi];
                var brWorst = EvaluateSingleBranchWorstCase(
                    monsterIdx, br, board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                    trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty,
                    getOrEvaluate, memo, ref dpBudget, ref dpBudgetExhausted, knownBornTiles);
                combined = hasCombined ? MergeWorstCase(combined, brWorst) : brWorst;
                hasCombined = true;
            }

            if (!hasCombined) combined = (1.0, false, false);
            memo[key] = combined;
            return combined;
        }

        private static (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit) EvaluateSingleBranchWorstCase(
            int monsterIdx,
            TurnPreRollBranch br,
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
            IReadOnlyList<int> knownBornTiles = null)
        {
            var item = eligibleMonsters[monsterIdx];

            // Precompute continuation across all plausible crane-struck teammate KO subsets (Codex #2 & #3).
            var noEncounter = WorstCaseAcrossCraneStruckKOs(
                monsterIdx + 1, br.PostState, br.CraneStruckTeammateBits, trackedTeammates.Count,
                board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty,
                getOrEvaluate, memo, ref dpBudget, ref dpBudgetExhausted, knownBornTiles);

            if (item.IsUnplacedCombatant && br.EffectiveDistribution.CanMove)
            {
                for (int ti = 0; ti < trackedTeammates.Count && ti < 10; ti++)
                {
                    if (!CanUnplacedCombatantReachTeammate(
                            board, item.EvalState, br.EffectiveDistribution, br.PostState,
                            trackedTeammates[ti], ti, knownBornTiles))
                    {
                        continue;
                    }
                    var koDp = EvaluateWorstCaseRemaining(
                        monsterIdx + 1, br.PostState.WithAliveMask(br.PostState.AliveTeammatesMask & ~(1UL << ti)),
                        board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                        trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty,
                        getOrEvaluate, memo, ref dpBudget, ref dpBudgetExhausted, knownBornTiles);
                    if (koDp.MaxSurvival > noEncounter.MaxSurvival) noEncounter.MaxSurvival = koDp.MaxSurvival;
                    noEncounter.GuaranteedHit = noEncounter.GuaranteedHit && koDp.GuaranteedHit;
                    noEncounter.AnyPositiveHit = noEncounter.AnyPositiveHit && koDp.AnyPositiveHit;
                }
            }

            if (!item.CanInitiateCombat || !br.EffectiveDistribution.CanMove)
                return noEncounter;

            var eval = getOrEvaluate(monsterIdx, br.PostState, br.EffectiveDistribution, br.EffectiveActorLandId);
            bool unkTmCanAffect = CanUnknownTeammateBornInterceptEncounter(
                board, item, eval, br.EffectiveDistribution, br.EffectiveActorLandId,
                origSelf, trackedTeammates, hypotheticalPlayers, -1, localPlayerId,
                br.PostState, knownBornTiles,
                out bool hasTightUnkTmMin, out double tightUnkTmMinP, out _, out bool tightUnkTmMinPos);
            var grouped = BuildGroupedEntry(
                item, eval, br.EffectiveDistribution,
                br.SkillProvenanceNote, br.PostState.IsActorTeleported,
                br.PostState.IsActorTeleportDestinationUnknown,
                unkTmCanAffect && !hasTightUnkTmMin);
            // R1-H3 + R6-H2: Only lower survival bounds for unknown-Born teleported teammates when at least one
            // feasible teammate Born destination actually intercepts THIS monster's encounter with the actor!
            bool monsterUnresolved = item.EvalState.HasUnresolvedCombatState ||
                                     br.PostState.IsActorTeleportDestinationUnknown ||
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
                        monsterIdx + 1, br.PostState, br.CraneStruckTeammateBits, ego.DefenderIds,
                        teammateBitById, localPlayerId, trackedTeammates.Count,
                        board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                        trackedTeammates, hypotheticalPlayers, difficulty, getOrEvaluate, memo, noEncounter,
                        ref dpBudget, ref dpBudgetExhausted);
                }

                if (ego.HasPostCapArrival && eval.HasUnresolvedHorizon)
                {
                    var pcWorst = WorstCaseAcrossDefenderGroupKOs(
                        monsterIdx + 1, br.PostState, br.CraneStruckTeammateBits, ego.DefenderIds,
                        teammateBitById, localPlayerId, trackedTeammates.Count,
                        board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                        trackedTeammates, hypotheticalPlayers, difficulty, getOrEvaluate, memo, noEncounter,
                        ref dpBudget, ref dpBudgetExhausted);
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
            IReadOnlyList<int> knownBornTiles = null)
        {
            var worst = EvaluateWorstCaseRemaining(
                nextMonsterIdx, postState, board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty, getOrEvaluate, memo,
                ref dpBudget, ref dpBudgetExhausted, knownBornTiles);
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
                    ref dpBudget, ref dpBudgetExhausted, knownBornTiles);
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
            ref bool dpBudgetExhausted)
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
                    ref dpBudget, ref dpBudgetExhausted);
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
                evaluatesAfterCraneTeleport: baselineEntry.EvaluatesAfterCraneTeleport);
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
                evaluatesAfterCraneTeleport: evaluatesAfterCraneTeleport);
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
                if (i == actorIdx)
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

        private static List<int> CollectFeasibleActorBornDestinations(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            MonsterState[] orderedStates,
            int candidateLandId,
            List<int> knownBornTiles)
        {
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
            // R6-H1: Evaluate all active nodes up to 256 directly, and above 256 partition by exact uncapped
            // Crane-3-step & Lonely-4-step reachability signatures + combatant horizons so NO shared lethal
            // destination (e.g. tile 64 on a 65+ tile branching board) can ever be missed!
            if (allActive.Count <= 256)
                return allActive;

            var seen = new HashSet<int>();
            void AddDest(int id)
            {
                if (board.Contains(id) && seen.Add(id))
                    result.Add(id);
            }

            AddDest(candidateLandId);
            var craneReachSets = new List<HashSet<int>>();
            var lonelyReachSets = new List<HashSet<int>>();
            for (int mi = 0; mi < orderedStates.Length; mi++)
            {
                var m = orderedStates[mi];
                if (m == null || m.CurrentLandId < 0 || !board.Contains(m.CurrentLandId)) continue;
                if (m.HeroId == MonsterDiceModel.HeroIdCrane_1045)
                {
                    craneReachSets.Add(CollectDirectedNeighborhood(board, m.CurrentLandId, MonsterDiceModel.CraneTeleportRange, -1));
                }
                else if (m.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048)
                {
                    lonelyReachSets.Add(CollectDirectedNeighborhood(board, m.CurrentLandId, MonsterDiceModel.LonelySafeRadius, -1));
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

            var seenSignatures = new HashSet<string>();
            for (int i = 0; i < allActive.Count; i++)
            {
                int tid = allActive[i];
                var sigSb = new System.Text.StringBuilder(craneReachSets.Count + lonelyReachSets.Count + 2);
                for (int ci = 0; ci < craneReachSets.Count; ci++)
                    sigSb.Append(craneReachSets[ci].Contains(tid) ? '1' : '0');
                sigSb.Append('|');
                for (int li = 0; li < lonelyReachSets.Count; li++)
                    sigSb.Append(lonelyReachSets[li].Contains(tid) ? '1' : '0');
                if (seenSignatures.Add(sigSb.ToString()))
                {
                    AddDest(tid);
                }
            }
            return result;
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
            string actorDisplayLabel)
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
            int globalMinStrikes = int.MaxValue;
            int globalMaxStrikes = 0;
            bool anyLethalRisk = false;
            bool anyPosUnc = false;
            bool anyCastUnc = false;
            for (int bi = 0; bi < candidateBorns.Count; bi++)
            {
                LandingThreatSkillSimulator.EvaluateExactActorCraneTelemetry(
                    board, orderedStates, rawSelf, candidateSpec.LandId, candidateBorns[bi], difficulty,
                    out _, out _, out bool bLethal, out string bCaster, out int bMinS, out int bMaxS,
                    out bool bPosUnc, out bool bCastUnc);
                if (bMinS < globalMinStrikes) globalMinStrikes = bMinS;
                if (bMaxS > globalMaxStrikes) globalMaxStrikes = bMaxS;
                if (bLethal) anyLethalRisk = true;
                if (bPosUnc) anyPosUnc = true;
                if (bCastUnc) anyCastUnc = true;
                if (string.IsNullOrEmpty(craneCaster) && !string.IsNullOrEmpty(bCaster)) craneCaster = bCaster;
            }
            if (globalMinStrikes == int.MaxValue) globalMinStrikes = 0;

            var bestEntryByMonster = new Dictionary<long, LandingMonsterThreatEntry>();
            var entryPresentCount = new Dictionary<long, int>();
            var minEntryProbByMonster = new Dictionary<long, double>();
            var minEntryLogByMonster = new Dictionary<long, double>();
            var minEntryPosByMonster = new Dictionary<long, bool>();
            var minEntryExactByMonster = new Dictionary<long, bool>();
            var bestCondByMonster = new Dictionary<long, LandingConditionalThreatEntry>();
            var bestCondEvalByMonster = new Dictionary<long, LandingMonsterThreatEntry>();

            int n = summaries.Count;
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
                if (s.CraneTeleportLethalRisk) anyLethalRisk = true;
                if (string.IsNullOrEmpty(craneCaster) && !string.IsNullOrEmpty(s.CraneTeleportNote))
                {
                    craneCaster = ExtractCasterFromNote(s.CraneTeleportNote);
                }

                for (int ei = 0; ei < s.Entries.Count; ei++)
                {
                    var e = s.Entries[ei];
                    entryPresentCount.TryGetValue(e.MonsterId, out int cnt);
                    entryPresentCount[e.MonsterId] = cnt + 1;
                    if (!bestEntryByMonster.TryGetValue(e.MonsterId, out var prevBest) || IsStrictlyHigherOutcome(e, prevBest))
                        bestEntryByMonster[e.MonsterId] = e;
                    if (!minEntryProbByMonster.TryGetValue(e.MonsterId, out double prevMinP))
                    {
                        minEntryProbByMonster[e.MonsterId] = e.MinAttackProbabilityAcrossReachableStates;
                        minEntryLogByMonster[e.MonsterId] = e.MinAttackLogProbabilityAcrossReachableStates;
                        minEntryPosByMonster[e.MonsterId] = e.MinAcrossReachableHasPositiveSupport;
                        minEntryExactByMonster[e.MonsterId] = e.MinAcrossReachableIsExactCertain;
                    }
                    else
                    {
                        minEntryProbByMonster[e.MonsterId] = Math.Min(prevMinP, e.MinAttackProbabilityAcrossReachableStates);
                        minEntryLogByMonster[e.MonsterId] = Math.Min(minEntryLogByMonster[e.MonsterId], e.MinAttackLogProbabilityAcrossReachableStates);
                        minEntryPosByMonster[e.MonsterId] = minEntryPosByMonster[e.MonsterId] && e.MinAcrossReachableHasPositiveSupport;
                        minEntryExactByMonster[e.MonsterId] = minEntryExactByMonster[e.MonsterId] && e.MinAcrossReachableIsExactCertain;
                    }
                }

                for (int ci = 0; ci < s.ConditionalThreats.Count; ci++)
                {
                    var c = s.ConditionalThreats[ci];
                    var cAsEntry = new LandingMonsterThreatEntry(
                        c.MonsterId, c.MonsterName, c.ActionOrderRank, c.DistanceSteps,
                        1.0, c.AttackProbability, c.AttackProbability, c.LogAttackProbability,
                        c.HasPositiveSupport, c.IsExactCertain, c.HasEarlierStackedDefender,
                        MonsterDiceMode.StandardUniform1To10, 0L, c.DistanceBreakdowns);
                    if (!bestCondEvalByMonster.TryGetValue(c.MonsterId, out var prevCondEval) || IsStrictlyHigherOutcome(cAsEntry, prevCondEval))
                    {
                        bestCondEvalByMonster[c.MonsterId] = cAsEntry;
                        bestCondByMonster[c.MonsterId] = c;
                    }
                }
            }

            bool willTp = globalMinStrikes >= 1;
            bool tpUncertain = globalMaxStrikes > globalMinStrikes;
            bool anyPossibleTp = globalMaxStrikes >= 1;
            if (anyPossibleTp) anyUnresolved = true;

            var mergedEntries = new List<LandingMonsterThreatEntry>(bestEntryByMonster.Count);
            foreach (var kv in bestEntryByMonster)
            {
                long mid = kv.Key;
                var best = kv.Value;
                bool presentInAll = entryPresentCount.TryGetValue(mid, out int cnt) && cnt == n;
                double mMinP = presentInAll ? minEntryProbByMonster[mid] : 0.0;
                double mMinLog = presentInAll ? minEntryLogByMonster[mid] : double.NegativeInfinity;
                bool mMinPos = presentInAll && minEntryPosByMonster[mid];
                bool mMinExact = presentInAll && minEntryExactByMonster[mid];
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
                    evaluatesAfterCraneTeleport: best.EvaluatesAfterCraneTeleport);
                mergedEntries.Add(merged);
            }
            mergedEntries.Sort(CompareThreatEntries);

            var mergedConds = new List<LandingConditionalThreatEntry>(bestCondByMonster.Count);
            foreach (var kv in bestCondByMonster)
            {
                long mid = kv.Key;
                var condEval = bestCondEvalByMonster[mid];
                if (bestEntryByMonster.TryGetValue(mid, out var baseEntry) && !IsStrictlyHigherOutcome(condEval, baseEntry))
                    continue;
                mergedConds.Add(kv.Value);
            }
            mergedConds.Sort(CompareConditionalEntries);

            MonsterDiceModel.GetFeasibleCraneDamageBounds(rawSelf, out int minDmg, out int maxDmg);
            string craneNote = BuildCraneTeleportNote(
                willTp, tpUncertain, anyLethalRisk, false,
                craneCaster, actorHasBorn: false,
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
                craneTeleportLethalCertain: false);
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

        private static bool CanUnplacedCombatantReachTeammate(
            BoardGraph board,
            MonsterState monster,
            MonsterStepDistribution dist,
            SkillSimulationState postState,
            TrackedPlayer tm,
            int tmBitIdx,
            IReadOnlyList<int> knownBornTiles)
        {
            if (board == null || monster == null || tm == null || !dist.CanMove || dist.MaxSteps <= 0)
                return false;
            if ((postState.AliveTeammatesMask & (1UL << tmBitIdx)) == 0UL || !tm.CanBeAttacked)
                return false;
            if (monster.RequiresCrimeTarget && tm.CrimeNum <= 0)
                return false;
            if (postState.IsTeammateTeleportDestinationUnknown(tmBitIdx))
            {
                if (knownBornTiles != null && knownBornTiles.Count > 0)
                {
                    for (int i = 0; i < knownBornTiles.Count; i++)
                        if (HasAnyIncomingEdge(board, knownBornTiles[i])) return true;
                    return false;
                }
                foreach (var node in board.ActiveNodes())
                    if (HasAnyIncomingEdge(board, node.Id)) return true;
                return false;
            }
            int effLand = LandingThreatSkillSimulator.ResolvePlayerEffectiveLand(board, tm, tm.LandId, postState.IsTeammateTeleported(tmBitIdx));
            return HasAnyIncomingEdge(board, effLand);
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
