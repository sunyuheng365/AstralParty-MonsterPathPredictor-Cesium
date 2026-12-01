using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MonsterPathPredictor.Core
{
    /// <summary>
    /// Evaluates each selectable landing tile during the local player's post-dice move selection phase
    /// against all unacted living combat-initiating monsters, using lightweight exact first-contact
    /// evaluation from <see cref="MonsterPathEngine.ComputeFirstContactForLanding"/> and verified
    /// dice/buff step distributions from <see cref="MonsterDiceModel"/>.
    /// </summary>
    public static class LandingThreatPredictor
    {
        public const int DefaultMaxDisplayEntries = 6;

        public static List<LandingTileThreatSummary> EvaluateCandidates(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            IReadOnlyList<int> candidateLandIds,
            int maxDisplayEntries = DefaultMaxDisplayEntries,
            bool threatRosterIncomplete = false)
        {
            var results = new List<LandingTileThreatSummary>();
            if (board == null || players == null || localPlayerId == 0 || candidateLandIds == null || candidateLandIds.Count == 0)
            {
                return results;
            }

            int localPlayerIdx = FindEligibleLocalPlayerIndex(players, localPlayerId);
            if (localPlayerIdx < 0)
            {
                return results;
            }

            var eligibleMonsters = CollectEligibleUpcomingMonsters(board, monsters, out bool hasConflictingDuplicates, out bool hasUnresolvedMonsterFields);
            bool unresolvedRoster = threatRosterIncomplete || hasConflictingDuplicates || hasUnresolvedMonsterFields;
            var seenCandidates = new HashSet<int>();
            for (int i = 0; i < candidateLandIds.Count; i++)
            {
                int landId = candidateLandIds[i];
                if (!board.Contains(landId) || !seenCandidates.Add(landId)) continue;
                var summary = EvaluateSingleCandidateInternal(
                    board,
                    eligibleMonsters,
                    players,
                    localPlayerIdx,
                    localPlayerId,
                    landId,
                    maxDisplayEntries,
                    unresolvedRoster);
                results.Add(summary);
            }

            return results;
        }

        public static LandingTileThreatSummary EvaluateCandidate(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            int candidateLandId,
            int maxDisplayEntries = DefaultMaxDisplayEntries,
            bool threatRosterIncomplete = false)
        {
            var list = EvaluateCandidates(
                board, monsters, players, localPlayerId, new[] { candidateLandId }, maxDisplayEntries, threatRosterIncomplete);
            return list.Count > 0 ? list[0] : null;
        }

        private static int FindEligibleLocalPlayerIndex(IReadOnlyList<TrackedPlayer> players, long localPlayerId)
        {
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p == null || p.PlayerId != localPlayerId) continue;
                if (!p.IsAlive || p.IsConfirmedAbsent || p.IsPresenceQuarantined) return -1;
                return i;
            }
            return -1;
        }

        private readonly struct EligibleMonsterEval
        {
            public readonly MonsterState EvalState;
            public readonly MonsterStepDistribution Distribution;
            public readonly string DisplayName;

            public EligibleMonsterEval(MonsterState evalState, MonsterStepDistribution distribution, string displayName)
            {
                EvalState = evalState;
                Distribution = distribution;
                DisplayName = displayName;
            }
        }

        private static List<EligibleMonsterEval> CollectEligibleUpcomingMonsters(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            out bool hasConflictingDuplicates,
            out bool hasUnresolvedMonsterFields)
        {
            hasConflictingDuplicates = false;
            hasUnresolvedMonsterFields = false;
            var list = new List<EligibleMonsterEval>();
            if (monsters == null || monsters.Count == 0) return list;

            var uniqueById = new Dictionary<long, MonsterState>(monsters.Count);
            var conflictingIds = new HashSet<long>();
            var orderedIds = new List<long>(monsters.Count);

            for (int i = 0; i < monsters.Count; i++)
            {
                var m = monsters[i];
                if (m == null) continue;
                long id = m.MonsterId;
                if (id != 0)
                {
                    if (conflictingIds.Contains(id)) continue;
                    if (uniqueById.TryGetValue(id, out var prev))
                    {
                        if (!AreSemanticallyEquivalentMonsters(prev, m))
                        {
                            conflictingIds.Add(id);
                            uniqueById.Remove(id);
                            hasConflictingDuplicates = true;
                        }
                        continue;
                    }
                    uniqueById[id] = m;
                    orderedIds.Add(id);
                }
                else
                {
                    TryAddEligibleMonster(board, m, list, ref hasUnresolvedMonsterFields);
                }
            }

            for (int i = 0; i < orderedIds.Count; i++)
            {
                long id = orderedIds[i];
                if (uniqueById.TryGetValue(id, out var m))
                {
                    TryAddEligibleMonster(board, m, list, ref hasUnresolvedMonsterFields);
                }
            }

            list.Sort(CompareMonsterActionOrder);
            return list;
        }

        private static void TryAddEligibleMonster(
            BoardGraph board,
            MonsterState m,
            List<EligibleMonsterEval> list,
            ref bool hasUnresolvedMonsterFields)
        {
            if (m == null) return;
            if (m.HasHp && m.Hp <= 0) return;
            // Upcoming-turn evaluator: reject monsters currently executing or already finished this round (D1-M1).
            if (m.IsCurrentlyActing || m.HasActedThisRound) return;

            // D3-H6 / D4-H8 / D5-M4: Check HasUnresolvedCombatState BEFORE off-board and immovability filters,
            // using the SAME aggressive/non-passive eligibility rule as Snapshot roster completeness!
            if (m.HasUnresolvedCombatState && m.IsNormalAggressive && !MonsterDiceModel.IsNonMovementCombatHero(m.HeroId) && !m.IsThief)
            {
                hasUnresolvedMonsterFields = true;
            }

            if (m.CurrentLandId < 0 || !board.Contains(m.CurrentLandId)) return;

            if (m.IsDormantSleeping) return;
            if (!m.InitiatesMovementCombat) return;
            if (!MonsterDiceModel.CanInitiateMovementCombat(m.HeroId, m.IsNormalAggressive, m.IsThief, m.DiceMode)) return;

            var dist = MonsterDiceModel.GetDistribution(m);
            if (!dist.CanMove) return;

            string displayName = !string.IsNullOrEmpty(m.DisplayName)
                ? m.DisplayName
                : (!string.IsNullOrEmpty(m.Name) ? m.Name : ("怪物#" + m.MonsterId));

            var evalState = CloneForUpcomingTurn(m, displayName);
            list.Add(new EligibleMonsterEval(evalState, dist, displayName));
        }

        private static bool AreSemanticallyEquivalentMonsters(MonsterState a, MonsterState b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            bool aAlive = !a.HasHp || a.Hp > 0;
            bool bAlive = !b.HasHp || b.Hp > 0;
            string nameA = !string.IsNullOrEmpty(a.DisplayName) ? a.DisplayName : (a.Name ?? string.Empty);
            string nameB = !string.IsNullOrEmpty(b.DisplayName) ? b.DisplayName : (b.Name ?? string.Empty);
            if (!string.Equals(nameA, nameB, StringComparison.Ordinal) ||
                a.HeroId != b.HeroId ||
                aAlive != bAlive ||
                a.IsNormalAggressive != b.IsNormalAggressive ||
                a.IsThief != b.IsThief ||
                a.InitiatesMovementCombat != b.InitiatesMovementCombat ||
                a.IsDormantSleeping != b.IsDormantSleeping ||
                a.HasUnresolvedCombatState != b.HasUnresolvedCombatState ||
                a.ActionOrderRank != b.ActionOrderRank ||
                a.ActionWeight != b.ActionWeight ||
                a.SpawnSequence != b.SpawnSequence ||
                a.IsCurrentlyActing != b.IsCurrentlyActing ||
                a.HasActedThisRound != b.HasActedThisRound ||
                a.CurrentLandId != b.CurrentLandId ||
                a.FromLandId != b.FromLandId ||
                a.JustSpawnedOnFork != b.JustSpawnedOnFork ||
                a.IsTaunted != b.IsTaunted ||
                a.TauntTargetPlayerId != b.TauntTargetPlayerId ||
                a.RequiresCrimeTarget != b.RequiresCrimeTarget ||
                a.ChasesProblemStudent != b.ChasesProblemStudent ||
                a.ChasesMandarinDuckMark != b.ChasesMandarinDuckMark ||
                a.BossTargetPlayerId != b.BossTargetPlayerId ||
                a.BossLockInferenceReady != b.BossLockInferenceReady ||
                a.SkillMoveKind != b.SkillMoveKind ||
                a.SkillMovePushDirectionLandId != b.SkillMovePushDirectionLandId ||
                a.SkillMovePushFromLandId != b.SkillMovePushFromLandId ||
                a.ExtraAddMovePoint != b.ExtraAddMovePoint ||
                a.ExtraMinusMovePoint != b.ExtraMinusMovePoint ||
                a.DiceMode != b.DiceMode)
            {
                return false;
            }
            var af = a.FrontNodeIds ?? Array.Empty<int>();
            var bf = b.FrontNodeIds ?? Array.Empty<int>();
            if (af.Length != bf.Length) return false;
            for (int i = 0; i < af.Length; i++)
            {
                if (af[i] != bf[i]) return false;
            }
            return true;
        }

        private static int CompareMonsterActionOrder(EligibleMonsterEval a, EligibleMonsterEval b)
        {
            int rankA = a.EvalState.ActionOrderRank > 0 ? a.EvalState.ActionOrderRank : int.MaxValue;
            int rankB = b.EvalState.ActionOrderRank > 0 ? b.EvalState.ActionOrderRank : int.MaxValue;
            int cmp = rankA.CompareTo(rankB);
            if (cmp != 0) return cmp;
            return MonsterActionOrder.CompareBaseRoundPriority(a.EvalState, b.EvalState);
        }

        private static MonsterState CloneForUpcomingTurn(MonsterState src, string displayName)
        {
            return new MonsterState
            {
                MonsterId = src.MonsterId,
                Name = src.Name ?? string.Empty,
                DisplayName = displayName,
                HeroId = src.HeroId,
                Hp = src.Hp,
                MaxHp = src.MaxHp,
                HasHp = src.HasHp,
                IsNormalAggressive = true,
                IsThief = false,
                InitiatesMovementCombat = true,
                IsDormantSleeping = src.IsDormantSleeping,
                HasUnresolvedCombatState = src.HasUnresolvedCombatState,
                ActionWeight = src.ActionWeight,
                SpawnSequence = src.SpawnSequence,
                NameOrdinal = src.NameOrdinal,
                NameGroupDisambiguated = src.NameGroupDisambiguated,
                ActionOrderRank = src.ActionOrderRank,
                IsCurrentlyActing = false,
                HasActedThisRound = false,
                CurrentLandId = src.CurrentLandId,
                FromLandId = src.FromLandId,
                FrontNodeIds = src.FrontNodeIds ?? Array.Empty<int>(),
                CanStep = 0,
                IsCurrentlyMovingMidTurn = false,
                HasStartedMovingThisTurn = false,
                // Preserve live boss-lock readiness gate instead of forcing premature U-turn inference (D1-M2).
                BossLockInferenceReady = src.BossLockInferenceReady,
                TurnStartLandId = src.CurrentLandId,
                JustFoughtOnCurrentFork = false,
                HasLaunchedFightThisTurn = false,
                JustSpawnedOnFork = src.JustSpawnedOnFork,
                IsTaunted = src.IsTaunted,
                TauntTargetPlayerId = src.TauntTargetPlayerId,
                RequiresCrimeTarget = src.RequiresCrimeTarget,
                ChasesProblemStudent = src.ChasesProblemStudent,
                ChasesMandarinDuckMark = src.ChasesMandarinDuckMark,
                BossTargetPlayerId = src.BossTargetPlayerId,
                BossTargetClearedThisTurn = false,
                SkillMoveKind = src.SkillMoveKind,
                SkillMovePushDirectionLandId = src.SkillMovePushDirectionLandId,
                SkillMovePushFromLandId = src.SkillMovePushFromLandId,
                ExtraAddMovePoint = src.ExtraAddMovePoint,
                ExtraMinusMovePoint = src.ExtraMinusMovePoint,
                DiceMode = src.DiceMode
            };
        }

        private static LandingTileThreatSummary EvaluateSingleCandidateInternal(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            IReadOnlyList<TrackedPlayer> players,
            int localPlayerIdx,
            long localPlayerId,
            int candidateLandId,
            int maxDisplayEntries,
            bool unresolvedRoster)
        {
            var origSelf = players[localPlayerIdx];
            if (!origSelf.CanBeAttacked || eligibleMonsters.Count == 0)
            {
                string stealthNote = (!origSelf.CanBeAttacked && eligibleMonsters.Count > 0)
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
                    hasUnresolvedThreats: unresolvedRoster,
                    isConditionalOnCurrentStatus: !string.IsNullOrEmpty(stealthNote),
                    qualificationNote: stealthNote,
                    formattedCardText: string.Empty);
                return WithFormattedCard(emptySummary, maxDisplayEntries);
            }

            var hypotheticalPlayers = new List<TrackedPlayer>(players.Count);
            var trackedTeammates = new List<TrackedPlayer>(4);
            var teammateBitById = new Dictionary<long, int>(4);
            for (int i = 0; i < players.Count; i++)
            {
                var p = i == localPlayerIdx
                    ? ClonePlayerAtLand(origSelf, candidateLandId, isAliveOverride: true)
                    : players[i];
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
            {
                teammateBitById[trackedTeammates[ti].PlayerId] = ti;
            }

            ulong fullAliveMask = trackedTeammates.Count == 0 ? 0UL : ((1UL << trackedTeammates.Count) - 1UL);
            // Track reachable pre-action survivor bitmasks across tracked monsters, plus cached first-contact
            // evaluations reused by the exact branch-mass backward DP (D3-H7 / D6-H8 / D6-M1).
            var reachableMasks = new HashSet<ulong> { fullAliveMask };
            var playersByMaskCache = new Dictionary<ulong, List<TrackedPlayer>> { [fullAliveMask] = hypotheticalPlayers };
            var evalCache = new Dictionary<(int MonsterIdx, ulong Mask), FirstContactEvaluation>(eligibleMonsters.Count * 4);
            // Hot-path Opt #3: Defer per-monster survivor-mask snapshot copies unless local has 0 crime AND a crime-restricted monster exists.
            bool needCrimeQualification = origSelf != null && origSelf.CrimeNum <= 0 && HasAnyCrimeRestrictedMonster(eligibleMonsters);
            var preActionMasksByMonster = needCrimeQualification ? new List<HashSet<ulong>>(eligibleMonsters.Count) : null;

            FirstContactEvaluation GetOrEvaluate(int monsterIdx, ulong mask)
            {
                var key = (monsterIdx, mask);
                if (evalCache.TryGetValue(key, out var cached)) return cached;
                if (!playersByMaskCache.TryGetValue(mask, out var maskPlayers))
                {
                    maskPlayers = BuildPlayersForSurvivorMask(hypotheticalPlayers, trackedTeammates, mask);
                    playersByMaskCache[mask] = maskPlayers;
                }
                var mItem = eligibleMonsters[monsterIdx];
                var computed = MonsterPathEngine.ComputeFirstContactForLanding(
                    board,
                    mItem.EvalState,
                    maskPlayers,
                    localPlayerId,
                    candidateLandId,
                    mItem.Distribution.MaxSteps,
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

            for (int mi = 0; mi < eligibleMonsters.Count; mi++)
            {
                var item = eligibleMonsters[mi];
                var orderedMasks = new List<ulong>(reachableMasks);
                orderedMasks.Sort((a, b) => b.CompareTo(a)); // Evaluate fullAliveMask first
                if (preActionMasksByMonster != null)
                {
                    preActionMasksByMonster.Add(new HashSet<ulong>(orderedMasks));
                }

                var nextReachable = new HashSet<ulong>(orderedMasks);
                LandingMonsterThreatEntry baselineEntry = null;
                LandingMonsterThreatEntry bestHigherEntry = null;
                ulong bestHigherMask = fullAliveMask;
                bool hasReduction = false;
                LandingMonsterThreatEntry worstReductionEntry = null;
                ulong reductionMask = fullAliveMask;

                for (int mki = 0; mki < orderedMasks.Count; mki++)
                {
                    ulong mask = orderedMasks[mki];
                    var eval = GetOrEvaluate(mi, mask);

                    if (eval.HasUnresolvedHorizon)
                    {
                        hasUnresolved = true;
                    }

                    var grouped = BuildGroupedEntry(item, eval);
                    if (mask == fullAliveMask)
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
                                bestHigherMask = mask;
                            }
                        }
                        if (IsStrictlyLowerOutcome(grouped, baselineEntry))
                        {
                            if (!hasReduction || CompareOutcomeStrength(grouped, worstReductionEntry) < 0)
                            {
                                worstReductionEntry = grouped;
                                reductionMask = mask;
                            }
                            hasReduction = true;
                        }
                    }

                    // Advance reachable survivor masks strictly along single-encounter defender groups (D2-H2/H3/D3-H7).
                    for (int gi = 0; gi < eval.EncounterDefenderGroups.Count; gi++)
                    {
                        var group = eval.EncounterDefenderGroups[gi];
                        var groupBits = new List<int>(group.Count);
                        for (int di = 0; di < group.Count; di++)
                        {
                            if (group[di] == localPlayerId) continue;
                            if (teammateBitById.TryGetValue(group[di], out int bitIdx) && ((mask & (1UL << bitIdx)) != 0UL))
                            {
                                groupBits.Add(bitIdx);
                            }
                        }
                        if (groupBits.Count == 0) continue;
                        int subsetCount = 1 << Math.Min(groupBits.Count, 10);
                        for (int sub = 1; sub < subsetCount; sub++)
                        {
                            ulong koBits = 0UL;
                            for (int bi = 0; bi < groupBits.Count && bi < 10; bi++)
                            {
                                if ((sub & (1 << bi)) != 0) koBits |= (1UL << groupBits[bi]);
                            }
                            nextReachable.Add(mask & ~koBits);
                        }
                    }
                }

                reachableMasks = nextReachable;

                if (baselineEntry != null)
                {
                    if (baselineEntry.BaselineIsExactCertain) baselineAnyCertain = true;
                    if (hasReduction)
                    {
                        anyEarlierCombatReduction = true;
                        string redWho = FormatKnockedOutTeammatesLabel(trackedTeammates, fullAliveMask, reductionMask);
                        double minP = worstReductionEntry != null ? worstReductionEntry.AttackProbability : 0.0;
                        double minLogP = worstReductionEntry != null ? worstReductionEntry.LogAttackProbability : double.NegativeInfinity;
                        bool minPos = worstReductionEntry != null && worstReductionEntry.HasPositiveSupport;
                        bool minExact = worstReductionEntry != null && worstReductionEntry.IsExactCertain;

                        baselineEntry = new LandingMonsterThreatEntry(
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
                            hasEarlierCombatReduction: true,
                            reductionConditionTeammatesLabel: redWho,
                            baselineIsExactCertain: baselineEntry.BaselineIsExactCertain,
                            minAttackLogProbabilityAcrossReachableStates: minLogP,
                            minAcrossReachableHasPositiveSupport: minPos,
                            minAcrossReachableIsExactCertain: minExact,
                            hasUnresolvedCombatState: baselineEntry.HasUnresolvedCombatState,
                            unresolvedStateNote: baselineEntry.UnresolvedStateNote);
                    }
                    else if (unresolvedRoster && baselineEntry.IsExactCertain && trackedTeammates.Count > 0)
                    {
                        // D6-H8: Verify whether this entry's exact certainty holds across all missing-roster
                        // teammate-KO completions; if an omitted earlier monster could redirect it, clear IsExactCertain.
                        bool holdsAcrossMissingRoster = trackedTeammates.Count <= 8;
                        if (holdsAcrossMissingRoster)
                        {
                            for (ulong subMask = 0UL; subMask < fullAliveMask; subMask++)
                            {
                                var subEval = GetOrEvaluate(mi, subMask);
                                var subGrouped = BuildGroupedEntry(item, subEval);
                                if (subGrouped == null || !subGrouped.IsExactCertain)
                                {
                                    holdsAcrossMissingRoster = false;
                                    break;
                                }
                            }
                        }
                        if (!holdsAcrossMissingRoster)
                        {
                            baselineEntry = new LandingMonsterThreatEntry(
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
                                minAttackProbabilityAcrossReachableStates: baselineEntry.MinAttackProbabilityAcrossReachableStates,
                                hasEarlierCombatReduction: false,
                                reductionConditionTeammatesLabel: null,
                                baselineIsExactCertain: baselineEntry.BaselineIsExactCertain,
                                minAttackLogProbabilityAcrossReachableStates: baselineEntry.MinAttackLogProbabilityAcrossReachableStates,
                                minAcrossReachableHasPositiveSupport: baselineEntry.MinAcrossReachableHasPositiveSupport,
                                minAcrossReachableIsExactCertain: false,
                                hasUnresolvedCombatState: baselineEntry.HasUnresolvedCombatState,
                                unresolvedStateNote: baselineEntry.UnresolvedStateNote);
                        }
                    }
                    entries.Add(baselineEntry);
                    if (baselineEntry.HasPositiveSupport) hasAnyPositiveSupport = true;
                    if (baselineEntry.HasEarlierStackedDefender) anyEarlierStackedDefender = true;
                    double p = Math.Max(0.0, Math.Min(1.0, baselineEntry.AttackProbability));
                    anyAttackProb += (1.0 - anyAttackProb) * p;
                }

                if (bestHigherEntry != null)
                {
                    string koWho = FormatKnockedOutTeammatesLabel(trackedTeammates, fullAliveMask, bestHigherMask);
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
                        bestHigherEntry.DistanceBreakdowns));
                }
            }

            // D6-M1 / D6-H8 / D5-M3: Exact branch-mass-preserving backward DP across tracked monsters and,
            // when threatRosterIncomplete is true, across all possible teammate-KO completions of the missing roster!
            var dpMemo = new Dictionary<(int MonsterIdx, ulong Mask), (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit)>();
            var trackedDp = entries.Count > 0
                ? EvaluateWorstCaseRemaining(0, fullAliveMask, eligibleMonsters, teammateBitById, localPlayerId, GetOrEvaluate, dpMemo)
                : (MaxSurvival: 1.0, GuaranteedHit: false, AnyPositiveHit: false);

            double maxSurvivalAcrossHistories = trackedDp.MaxSurvival;
            bool allHistoriesGuaranteedHit = entries.Count > 0 && trackedDp.GuaranteedHit;
            bool allHistoriesHavePositiveHit = entries.Count > 0 && trackedDp.AnyPositiveHit;

            if (entries.Count > 0 && unresolvedRoster && trackedTeammates.Count > 0)
            {
                if (trackedTeammates.Count <= 8)
                {
                    for (ulong subMask = 0UL; subMask < fullAliveMask; subMask++)
                    {
                        var subDp = EvaluateWorstCaseRemaining(0, subMask, eligibleMonsters, teammateBitById, localPlayerId, GetOrEvaluate, dpMemo);
                        if (subDp.MaxSurvival > maxSurvivalAcrossHistories)
                            maxSurvivalAcrossHistories = subDp.MaxSurvival;
                        allHistoriesGuaranteedHit = allHistoriesGuaranteedHit && subDp.GuaranteedHit;
                        allHistoriesHavePositiveHit = allHistoriesHavePositiveHit && subDp.AnyPositiveHit;
                    }
                }
                else
                {
                    // Synthetic >8 teammates with incomplete roster: conservatively clear certainty unless even 0 teammates guarantees hit.
                    var zeroDp = EvaluateWorstCaseRemaining(0, 0UL, eligibleMonsters, teammateBitById, localPlayerId, GetOrEvaluate, dpMemo);
                    if (!zeroDp.GuaranteedHit)
                    {
                        maxSurvivalAcrossHistories = 1.0;
                        allHistoriesGuaranteedHit = false;
                        allHistoriesHavePositiveHit = false;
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
            // Only flag HasEarlierCombatReduction when a tracked earlier monster's teammate-KO lowered the combined floor.
            double trackedMinAnyAttackProb = entries.Count == 0 ? 0.0 : Math.Max(0.0, Math.Min(1.0, 1.0 - trackedDp.MaxSurvival));
            if (!anyEarlierStackedDefender && !hasUnresolved &&
                (trackedMinAnyAttackProb < anyAttackProb - 1e-12 || (!trackedDp.AnyPositiveHit && hasAnyPositiveSupport)))
            {
                anyEarlierCombatReduction = true;
            }

            string qualificationNote = needCrimeQualification
                ? BuildExactCrimeQualificationNote(
                    board, eligibleMonsters, hypotheticalPlayers, trackedTeammates, teammateBitById,
                    playersByMaskCache, preActionMasksByMonster, fullAliveMask,
                    localPlayerIdx, localPlayerId, candidateLandId, origSelf)
                : string.Empty;
            bool isConditionalStatus = !string.IsNullOrEmpty(qualificationNote);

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
                baselineAnyAttackIsExactCertain: baselineAnyCertain);

            return WithFormattedCard(rawSummary, maxDisplayEntries);
        }

        private static bool HasAnyCrimeRestrictedMonster(List<EligibleMonsterEval> eligibleMonsters)
        {
            if (eligibleMonsters == null) return false;
            for (int i = 0; i < eligibleMonsters.Count; i++)
            {
                if (eligibleMonsters[i].EvalState.RequiresCrimeTarget) return true;
            }
            return false;
        }

        private static string BuildExactCrimeQualificationNote(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            List<TrackedPlayer> hypotheticalPlayers,
            List<TrackedPlayer> trackedTeammates,
            Dictionary<long, int> teammateBitById,
            Dictionary<ulong, List<TrackedPlayer>> playersByMaskCache,
            List<HashSet<ulong>> preActionMasksByMonster,
            ulong fullAliveMask,
            int localPlayerIdx,
            long localPlayerId,
            int candidateLandId,
            TrackedPlayer origSelf)
        {
            if (origSelf == null || origSelf.CrimeNum > 0 || eligibleMonsters.Count == 0)
                return string.Empty;

            bool anyCrimeRestricted = false;
            for (int i = 0; i < eligibleMonsters.Count; i++)
            {
                if (eligibleMonsters[i].EvalState.RequiresCrimeTarget)
                {
                    anyCrimeRestricted = true;
                    break;
                }
            }
            if (!anyCrimeRestricted) return string.Empty;

            // D4-M4: Advance crime=1 survivor masks strictly in monster action order so each Warden/Guard is
            // compared ONLY against survivor masks reachable BEFORE its own action (never reusing a post-Warden
            // mask where that same Warden already KO'd the teammate!).
            var crime1BasePlayers = new List<TrackedPlayer>(hypotheticalPlayers.Count);
            for (int pi = 0; pi < hypotheticalPlayers.Count; pi++)
            {
                if (pi == localPlayerIdx)
                {
                    var cp = ClonePlayerAtLand(origSelf, candidateLandId, isAliveOverride: true);
                    cp.CrimeNum = 1;
                    crime1BasePlayers.Add(cp);
                }
                else
                {
                    crime1BasePlayers.Add(hypotheticalPlayers[pi]);
                }
            }

            var crime1Masks = new HashSet<ulong> { fullAliveMask };
            var crime1PlayersByMask = new Dictionary<ulong, List<TrackedPlayer>> { [fullAliveMask] = crime1BasePlayers };

            for (int mi = 0; mi < eligibleMonsters.Count; mi++)
            {
                var item = eligibleMonsters[mi];
                var zeroPreMasks = mi < preActionMasksByMonster.Count ? preActionMasksByMonster[mi] : null;

                // Evaluate best hit outcome for monster mi under crime=0 across its pre-action reachable masks.
                LandingMonsterThreatEntry bestZeroBaseline = null;
                LandingMonsterThreatEntry bestZeroAny = null;
                if (zeroPreMasks != null)
                {
                    foreach (ulong zMask in zeroPreMasks)
                    {
                        if (!playersByMaskCache.TryGetValue(zMask, out var zPlayers))
                        {
                            zPlayers = BuildPlayersForSurvivorMask(hypotheticalPlayers, trackedTeammates, zMask);
                            playersByMaskCache[zMask] = zPlayers;
                        }
                        var evZ = MonsterPathEngine.ComputeFirstContactForLanding(
                            board, item.EvalState, zPlayers, localPlayerId, candidateLandId, item.Distribution.MaxSteps, collectEncounterGroups: false);
                        var gZ = BuildGroupedEntry(item, evZ);
                        if (zMask == fullAliveMask) bestZeroBaseline = gZ;
                        if (IsStrictlyHigherOutcome(gZ, bestZeroAny)) bestZeroAny = gZ;
                    }
                }

                // Evaluate crime=1 at its pre-action reachable masks and advance crime=1 survivor masks in action order.
                var nextCrime1Masks = new HashSet<ulong>();
                foreach (ulong cMask in crime1Masks)
                {
                    nextCrime1Masks.Add(cMask);
                    if (!crime1PlayersByMask.TryGetValue(cMask, out var cPlayers))
                    {
                        cPlayers = BuildPlayersForSurvivorMask(crime1BasePlayers, trackedTeammates, cMask);
                        crime1PlayersByMask[cMask] = cPlayers;
                    }
                    var evC = MonsterPathEngine.ComputeFirstContactForLanding(
                        board, item.EvalState, cPlayers, localPlayerId, candidateLandId, item.Distribution.MaxSteps, collectEncounterGroups: true);
                    var gC = BuildGroupedEntry(item, evC);

                    if (cMask == fullAliveMask && IsStrictlyHigherOutcome(gC, bestZeroBaseline))
                    {
                        return "按当前0罪证估算（若获得罪证将变危）";
                    }
                    if (IsStrictlyHigherOutcome(gC, bestZeroAny))
                    {
                        return "按当前0罪证估算（若获得罪证将变危）";
                    }

                    for (int gi = 0; gi < evC.EncounterDefenderGroups.Count; gi++)
                    {
                        var group = evC.EncounterDefenderGroups[gi];
                        var groupBits = new List<int>(group.Count);
                        for (int di = 0; di < group.Count; di++)
                        {
                            if (group[di] == localPlayerId) continue;
                            if (teammateBitById.TryGetValue(group[di], out int bitIdx) && ((cMask & (1UL << bitIdx)) != 0UL))
                                groupBits.Add(bitIdx);
                        }
                        if (groupBits.Count == 0) continue;
                        int subsetCount = 1 << Math.Min(groupBits.Count, 10);
                        for (int sub = 1; sub < subsetCount; sub++)
                        {
                            ulong koBits = 0UL;
                            for (int bi = 0; bi < groupBits.Count && bi < 10; bi++)
                            {
                                if ((sub & (1 << bi)) != 0) koBits |= (1UL << groupBits[bi]);
                            }
                            nextCrime1Masks.Add(cMask & ~koBits);
                        }
                    }
                }
                crime1Masks = nextCrime1Masks;
            }

            return string.Empty;
        }

        private static LandingMonsterThreatEntry BuildGroupedEntry(
            EligibleMonsterEval item,
            FirstContactEvaluation eval)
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
                if (hit.DistanceSteps <= 0 || hit.DistanceSteps > item.Distribution.MaxSteps)
                {
                    allReachCertain = false;
                    continue;
                }
                if (!hit.HasPositiveSupport) continue;

                double rollProb = item.Distribution.ProbabilityAtLeast(hit.DistanceSteps);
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

            bool hasUnresolvedMonsterState = item.EvalState.HasUnresolvedCombatState;
            string unresolvedNote = hasUnresolvedMonsterState
                ? (item.EvalState.HeroId == 1004 ? "休眠/苏醒待确认，按苏醒计" : "移动/状态待确认")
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
                item.Distribution.Mode,
                item.Distribution.NetModifier,
                breakdowns,
                baselineIsExactCertain: monsterPathCertain,
                hasUnresolvedCombatState: hasUnresolvedMonsterState,
                unresolvedStateNote: unresolvedNote);
        }

        private static (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit) EvaluateWorstCaseRemaining(
            int monsterIdx,
            ulong mask,
            List<EligibleMonsterEval> eligibleMonsters,
            Dictionary<long, int> teammateBitById,
            long localPlayerId,
            Func<int, ulong, FirstContactEvaluation> getOrEvaluate,
            Dictionary<(int MonsterIdx, ulong Mask), (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit)> memo)
        {
            if (monsterIdx >= eligibleMonsters.Count)
                return (1.0, false, false);

            var key = (monsterIdx, mask);
            if (memo.TryGetValue(key, out var cached))
                return cached;

            var item = eligibleMonsters[monsterIdx];
            var eval = getOrEvaluate(monsterIdx, mask);
            var grouped = BuildGroupedEntry(item, eval);
            bool monsterUnresolved = item.EvalState.HasUnresolvedCombatState;

            if (grouped != null && grouped.IsExactCertain && !monsterUnresolved && !eval.HasUnresolvedHorizon)
            {
                var exactRes = (0.0, true, true);
                memo[key] = exactRes;
                return exactRes;
            }

            var noEncounter = EvaluateWorstCaseRemaining(
                monsterIdx + 1, mask, eligibleMonsters, teammateBitById, localPlayerId, getOrEvaluate, memo);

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
                    if (st.DistanceSteps <= 0 || st.DistanceSteps > item.Distribution.MaxSteps)
                    {
                        anyShortRoll = true;
                        continue;
                    }
                    double r = item.Distribution.ProbabilityAtLeast(st.DistanceSteps);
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
                        monsterIdx + 1, mask, ego.DefenderIds, teammateBitById, localPlayerId,
                        eligibleMonsters, getOrEvaluate, memo, noEncounter);
                }

                if (ego.HasPostCapArrival && eval.HasUnresolvedHorizon)
                {
                    var pcWorst = WorstCaseAcrossDefenderGroupKOs(
                        monsterIdx + 1, mask, ego.DefenderIds, teammateBitById, localPlayerId,
                        eligibleMonsters, getOrEvaluate, memo, noEncounter);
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
            bool hasMissMass = !anyOutcomeMass ||
                               missProb > 1e-12 ||
                               anyShortRoll ||
                               eval.HasUnresolvedHorizon ||
                               (!eval.AllPathsHitTarget && totalEncounterPathMass < 1.0 - 1e-12);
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
            memo[key] = result;
            return result;
        }

        private static (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit) WorstCaseAcrossDefenderGroupKOs(
            int nextMonsterIdx,
            ulong mask,
            IReadOnlyList<long> defenderIds,
            Dictionary<long, int> teammateBitById,
            long localPlayerId,
            List<EligibleMonsterEval> eligibleMonsters,
            Func<int, ulong, FirstContactEvaluation> getOrEvaluate,
            Dictionary<(int MonsterIdx, ulong Mask), (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit)> memo,
            (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit) baseContinuation)
        {
            var worst = baseContinuation;
            var groupBits = new List<int>(defenderIds.Count);
            for (int di = 0; di < defenderIds.Count; di++)
            {
                if (defenderIds[di] == localPlayerId) continue;
                if (teammateBitById.TryGetValue(defenderIds[di], out int bitIdx) && ((mask & (1UL << bitIdx)) != 0UL))
                    groupBits.Add(bitIdx);
            }
            if (groupBits.Count == 0) return worst;
            int subsetCount = 1 << Math.Min(groupBits.Count, 10);
            for (int sub = 1; sub < subsetCount; sub++)
            {
                ulong koBits = 0UL;
                for (int bi = 0; bi < groupBits.Count && bi < 10; bi++)
                {
                    if ((sub & (1 << bi)) != 0) koBits |= (1UL << groupBits[bi]);
                }
                var subRes = EvaluateWorstCaseRemaining(
                    nextMonsterIdx, mask & ~koBits, eligibleMonsters, teammateBitById, localPlayerId, getOrEvaluate, memo);
                worst = MergeWorstCase(worst, subRes);
            }
            return worst;
        }

        private static (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit) MergeWorstCase(
            (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit) a,
            (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit) b)
        {
            return (
                Math.Max(a.MaxSurvival, b.MaxSurvival),
                a.GuaranteedHit && b.GuaranteedHit,
                a.AnyPositiveHit && b.AnyPositiveHit);
        }

        private static List<TrackedPlayer> BuildPlayersForSurvivorMask(
            List<TrackedPlayer> basePlayers,
            List<TrackedPlayer> trackedTeammates,
            ulong aliveMask)
        {
            var deadIds = new HashSet<long>();
            for (int ti = 0; ti < trackedTeammates.Count; ti++)
            {
                if ((aliveMask & (1UL << ti)) == 0UL)
                {
                    deadIds.Add(trackedTeammates[ti].PlayerId);
                }
            }
            if (deadIds.Count == 0) return basePlayers;

            var list = new List<TrackedPlayer>(basePlayers.Count);
            for (int i = 0; i < basePlayers.Count; i++)
            {
                var p = basePlayers[i];
                if (p != null && deadIds.Contains(p.PlayerId))
                    list.Add(ClonePlayerAtLand(p, p.LandId, isAliveOverride: false));
                else
                    list.Add(p);
            }
            return list;
        }

        private static string FormatKnockedOutTeammatesLabel(
            List<TrackedPlayer> trackedTeammates,
            ulong fullAliveMask,
            ulong survivorMask)
        {
            ulong koMask = fullAliveMask & ~survivorMask;
            if (koMask == 0UL) return "前序队友";
            var labels = new List<string>(trackedTeammates.Count);
            for (int ti = 0; ti < trackedTeammates.Count; ti++)
            {
                if ((koMask & (1UL << ti)) != 0UL) labels.Add(trackedTeammates[ti].SeatTag);
            }
            return labels.Count > 0 ? string.Join("/", labels) : "前序队友";
        }

        /// <summary>
        /// Exact outcome comparison preserving support, certainty, and log-space probabilities
        /// without fixed linear epsilon thresholds (D2-L3).
        /// </summary>
        private static int CompareOutcomeStrength(LandingMonsterThreatEntry a, LandingMonsterThreatEntry b)
        {
            bool aPos = a != null && a.HasPositiveSupport;
            bool bPos = b != null && b.HasPositiveSupport;
            if (aPos != bPos) return aPos ? 1 : -1;
            if (!aPos) return 0;

            if (a.IsExactCertain != b.IsExactCertain) return a.IsExactCertain ? 1 : -1;

            // Compare linear probabilities first when distinguishable, then exact log-space probabilities
            // (preserving tiny positive differences and underflowed log ordering, D2-L3).
            int cmp = a.AttackProbability.CompareTo(b.AttackProbability);
            if (cmp != 0) return cmp;
            return a.LogAttackProbability.CompareTo(b.LogAttackProbability);
        }

        private static bool IsStrictlyHigherOutcome(LandingMonsterThreatEntry candidate, LandingMonsterThreatEntry reference)
        {
            return CompareOutcomeStrength(candidate, reference) > 0;
        }

        private static bool IsStrictlyLowerOutcome(LandingMonsterThreatEntry candidate, LandingMonsterThreatEntry reference)
        {
            return CompareOutcomeStrength(candidate, reference) < 0;
        }

        private static TrackedPlayer ClonePlayerAtLand(TrackedPlayer p, int landId, bool isAliveOverride)
        {
            return new TrackedPlayer
            {
                PlayerId = p.PlayerId,
                Slot = p.Slot,
                Name = p.Name,
                LandId = landId,
                IsAlive = isAliveOverride,
                IsConfirmedAbsent = p.IsConfirmedAbsent,
                IsTargetable = p.IsTargetable,
                CanBeAttacked = p.CanBeAttacked,
                Gold = p.Gold,
                CrimeNum = p.CrimeNum,
                HasProblemStudentMark = p.HasProblemStudentMark,
                HasMandarinDuckMark = p.HasMandarinDuckMark,
                IsPresenceQuarantined = p.IsPresenceQuarantined
            };
        }

        private static int CompareThreatEntries(LandingMonsterThreatEntry a, LandingMonsterThreatEntry b)
        {
            int cmp = b.IsExactCertain.CompareTo(a.IsExactCertain);
            if (cmp != 0) return cmp;
            cmp = b.AttackProbability.CompareTo(a.AttackProbability);
            if (cmp != 0) return cmp;
            cmp = b.LogAttackProbability.CompareTo(a.LogAttackProbability);
            if (cmp != 0) return cmp;
            cmp = a.DistanceSteps.CompareTo(b.DistanceSteps);
            if (cmp != 0) return cmp;
            int rankA = a.ActionOrderRank > 0 ? a.ActionOrderRank : int.MaxValue;
            int rankB = b.ActionOrderRank > 0 ? b.ActionOrderRank : int.MaxValue;
            cmp = rankA.CompareTo(rankB);
            if (cmp != 0) return cmp;
            return a.MonsterId.CompareTo(b.MonsterId);
        }

        private static int CompareConditionalEntries(LandingConditionalThreatEntry a, LandingConditionalThreatEntry b)
        {
            int cmp = b.IsExactCertain.CompareTo(a.IsExactCertain);
            if (cmp != 0) return cmp;
            cmp = b.AttackProbability.CompareTo(a.AttackProbability);
            if (cmp != 0) return cmp;
            cmp = b.LogAttackProbability.CompareTo(a.LogAttackProbability);
            if (cmp != 0) return cmp;
            cmp = a.DistanceSteps.CompareTo(b.DistanceSteps);
            if (cmp != 0) return cmp;
            return a.MonsterId.CompareTo(b.MonsterId);
        }

        public static string FormatProbabilityPercent2(double probability)
        {
            return FormatProbabilityPercent2(probability, hasPositiveSupport: probability > 0.0, isExactCertain: probability >= 1.0);
        }

        public static string FormatProbabilityPercent2(double probability, bool hasPositiveSupport, bool isExactCertain)
        {
            if (isExactCertain) return "100.00%";
            if (double.IsNaN(probability) || probability <= 0.0)
            {
                return hasPositiveSupport ? "<0.01%" : "0.00%";
            }
            if (probability >= 1.0) return ">99.99%";

            double pct = probability * 100.0;
            double rounded = Math.Round(pct, 2, MidpointRounding.AwayFromZero);
            if (rounded <= 0.0) return "<0.01%";
            if (rounded >= 100.0) return ">99.99%";
            return rounded.ToString("0.00", CultureInfo.InvariantCulture) + "%";
        }

        private static void AppendDistanceSpec(
            int primaryDistance,
            IReadOnlyList<LandingThreatDistanceBreakdown> breakdowns,
            out string distanceText,
            out string breakdownText)
        {
            if (breakdowns != null && breakdowns.Count > 1)
            {
                var distSb = new StringBuilder(16);
                var detailSb = new StringBuilder(32);
                for (int i = 0; i < breakdowns.Count; i++)
                {
                    var bd = breakdowns[i];
                    if (i > 0)
                    {
                        distSb.Append('/');
                        detailSb.Append('/');
                    }
                    distSb.Append(bd.DistanceSteps.ToString(CultureInfo.InvariantCulture));
                    detailSb.Append(bd.DistanceSteps.ToString(CultureInfo.InvariantCulture))
                            .Append("格")
                            .Append(FormatProbabilityPercent2(bd.AttackProbability, bd.HasPositiveSupport, bd.IsExactCertain));
                }
                distanceText = distSb.ToString();
                breakdownText = "（" + detailSb + "）";
                return;
            }
            distanceText = primaryDistance.ToString(CultureInfo.InvariantCulture);
            breakdownText = string.Empty;
        }

        public static string FormatThreatLine(int index1Based, LandingMonsterThreatEntry entry)
        {
            if (entry == null) return string.Empty;
            string name = !string.IsNullOrEmpty(entry.MonsterName) ? entry.MonsterName : ("怪物#" + entry.MonsterId);
            // D3-L2: Preserve distinction between exact 100.00% and rounded near-certain (>99.99%) on reduced entries!
            string probText = FormatProbabilityPercent2(entry.AttackProbability, entry.HasPositiveSupport, entry.BaselineIsExactCertain);
            AppendDistanceSpec(entry.DistanceSteps, entry.DistanceBreakdowns, out string distText, out string breakdownText);

            string line = index1Based.ToString(CultureInfo.InvariantCulture) +
                          ".会被 " + name + " 追击 " + distText +
                          " 格后攻击，概率：" + probText + breakdownText;

            if (entry.HasUnresolvedCombatState)
            {
                string stateNote = !string.IsNullOrEmpty(entry.UnresolvedStateNote)
                    ? entry.UnresolvedStateNote
                    : "状态待确认";
                line += "（" + stateNote + "）";
            }
            if (entry.HasEarlierCombatReduction)
            {
                string who = !string.IsNullOrEmpty(entry.ReductionConditionTeammatesLabel)
                    ? entry.ReductionConditionTeammatesLabel
                    : "前序队友";
                string minText = FormatProbabilityPercent2(
                    entry.MinAttackProbabilityAcrossReachableStates,
                    hasPositiveSupport: entry.MinAcrossReachableHasPositiveSupport,
                    isExactCertain: entry.MinAcrossReachableIsExactCertain);
                line += "（若" + who + "阵亡降至" + minText + "）";
            }
            return line;
        }

        public static string FormatConditionalThreatLine(LandingConditionalThreatEntry cond)
        {
            if (cond == null) return string.Empty;
            string name = !string.IsNullOrEmpty(cond.MonsterName) ? cond.MonsterName : ("怪物#" + cond.MonsterId);
            string koWho = !string.IsNullOrEmpty(cond.BlockingTeammatesLabel) ? cond.BlockingTeammatesLabel : "前序队友";
            AppendDistanceSpec(cond.DistanceSteps, cond.DistanceBreakdowns, out string distText, out string breakdownText);
            string stackNote = cond.HasEarlierStackedDefender ? "（需怪物未被同格前序队友反杀）" : string.Empty;

            return "*若" + koWho + "阵亡，可能被 " + name + " 追击 " + distText +
                   " 格后攻击，概率：" +
                   FormatProbabilityPercent2(cond.AttackProbability, cond.HasPositiveSupport, cond.IsExactCertain) +
                   breakdownText + stackNote;
        }

        public static List<string> GetAllThreatLines(LandingTileThreatSummary summary)
        {
            var lines = new List<string>();
            if (summary == null) return lines;
            for (int i = 0; i < summary.Entries.Count; i++)
            {
                lines.Add(FormatThreatLine(i + 1, summary.Entries[i]));
            }
            for (int i = 0; i < summary.ConditionalThreats.Count; i++)
            {
                lines.Add(FormatConditionalThreatLine(summary.ConditionalThreats[i]));
            }
            return lines;
        }

        public static string FormatCardText(LandingTileThreatSummary summary, int maxDisplayEntries = DefaultMaxDisplayEntries)
        {
            if (summary == null) return "安全";
            if (summary.IsSafe)
            {
                return summary.IsConditionalOnCurrentStatus && !string.IsNullOrEmpty(summary.QualificationNote)
                    ? ("安全（" + summary.QualificationNote + "）")
                    : "安全";
            }

            var sb = new StringBuilder(128);
            bool hasLines = false;

            if (summary.Entries.Count > 0)
            {
                int limit = maxDisplayEntries <= 0 ? summary.Entries.Count : Math.Min(maxDisplayEntries, summary.Entries.Count);
                for (int i = 0; i < limit; i++)
                {
                    if (hasLines) sb.Append('\n');
                    sb.Append(FormatThreatLine(i + 1, summary.Entries[i]));
                    hasLines = true;
                }
                if (summary.Entries.Count > limit)
                {
                    sb.Append("\n...另有 ")
                      .Append((summary.Entries.Count - limit).ToString(CultureInfo.InvariantCulture))
                      .Append(" 项威胁（共 ")
                      .Append(summary.Entries.Count.ToString(CultureInfo.InvariantCulture))
                      .Append(" 项）");
                }
                if (summary.Entries.Count >= 2)
                {
                    sb.Append('\n').Append(FormatCombinedSummaryLine(summary));
                }
            }

            for (int i = 0; i < summary.ConditionalThreats.Count; i++)
            {
                if (hasLines) sb.Append('\n');
                sb.Append(FormatConditionalThreatLine(summary.ConditionalThreats[i]));
                hasLines = true;
            }

            if (summary.HasEarlierStackedDefender)
            {
                if (hasLines) sb.Append('\n');
                sb.Append("*同格含前序队友（按前序队友未反杀怪物计）");
                hasLines = true;
            }

            if (summary.HasUnresolvedThreats)
            {
                if (hasLines) sb.Append('\n');
                sb.Append(summary.Entries.Count == 0 && summary.ConditionalThreats.Count == 0
                    ? "状态待确认（存在未就绪/超程怪物）"
                    : "*存在未就绪或超程怪物，结果待确认");
                hasLines = true;
            }

            if (summary.IsConditionalOnCurrentStatus && !string.IsNullOrEmpty(summary.QualificationNote))
            {
                if (hasLines) sb.Append('\n');
                sb.Append("*").Append(summary.QualificationNote);
                hasLines = true;
            }

            return hasLines ? sb.ToString() : "安全";
        }

        /// <summary>
        /// Formats a deterministic 0-based page of all threat lines (including every direct and conditional
        /// threat) so callers and UI overlays can expose 100% of attackers without losing any entry (D1-M8).
        /// </summary>
        public static string FormatCardPage(
            LandingTileThreatSummary summary,
            int pageIndex,
            int pageSize,
            out int totalPages)
        {
            var allLines = GetAllThreatLines(summary);
            int size = Math.Max(1, pageSize);
            totalPages = allLines.Count == 0 ? 1 : ((allLines.Count + size - 1) / size);
            int clampedPage = Math.Max(0, Math.Min(totalPages - 1, pageIndex));

            if (allLines.Count == 0) return FormatCardText(summary, maxDisplayEntries: 0);

            int start = clampedPage * size;
            int end = Math.Min(allLines.Count, start + size);
            var sb = new StringBuilder(128);
            for (int i = start; i < end; i++)
            {
                if (i > start) sb.Append('\n');
                sb.Append(allLines[i]);
            }
            if (totalPages > 1)
            {
                sb.Append("\n第 ")
                  .Append((clampedPage + 1).ToString(CultureInfo.InvariantCulture))
                  .Append('/')
                  .Append(totalPages.ToString(CultureInfo.InvariantCulture))
                  .Append(" 页");
            }
            if (summary.Entries.Count >= 2)
            {
                sb.Append('\n').Append(FormatCombinedSummaryLine(summary));
            }
            if (summary.HasEarlierStackedDefender)
            {
                sb.Append("\n*同格含前序队友（按前序队友未反杀怪物计）");
            }
            if (summary.HasUnresolvedThreats)
            {
                sb.Append("\n*存在未就绪或超程怪物，结果待确认");
            }
            if (summary.IsConditionalOnCurrentStatus && !string.IsNullOrEmpty(summary.QualificationNote))
            {
                sb.Append("\n*").Append(summary.QualificationNote);
            }
            return sb.ToString();
        }

        private static string FormatCombinedSummaryLine(LandingTileThreatSummary summary)
        {
            // D6-L1: When EVERY reachable history guarantees >= 1 hit, preserve exact 100.00% and suppress
            // reduction wording (never rendering "前序队友阵亡最低降至>99.99%" on an unconditional 100% tile!).
            if (summary.IsAnyAttackExactCertain)
            {
                return "综合受击概率：" + FormatProbabilityPercent2(
                    1.0,
                    hasPositiveSupport: true,
                    isExactCertain: true);
            }

            // D5-M3: Keep full card and compact badge 100% consistent whenever earlier combat KO,
            // stacked-defender counter-kill, or unresolved attacker state lowers the reachable minimum.
            bool hasLowerBoundUncertainty =
                summary.HasEarlierCombatReduction ||
                summary.HasEarlierStackedDefender ||
                summary.HasUnresolvedThreats;
            bool hasRangeLowerBound =
                hasLowerBoundUncertainty &&
                (summary.MinAnyAttackProbability < summary.AnyAttackProbability - 1e-12 ||
                 (!summary.MinAnyAttackHasPositiveSupport && summary.HasAnyPositiveSupport) ||
                 (summary.BaselineAnyAttackIsExactCertain && !summary.IsAnyAttackExactCertain));

            if (summary.HasEarlierCombatReduction && hasRangeLowerBound)
            {
                string allAliveText = FormatProbabilityPercent2(
                    summary.AnyAttackProbability,
                    summary.HasAnyPositiveSupport,
                    summary.BaselineAnyAttackIsExactCertain);
                string minText = FormatProbabilityPercent2(
                    summary.MinAnyAttackProbability,
                    summary.MinAnyAttackHasPositiveSupport,
                    summary.IsAnyAttackExactCertain);
                return "当前全员存活综合受击：" + allAliveText + "（前序队友阵亡最低降至" + minText + "）";
            }
            if (hasRangeLowerBound)
            {
                string minText = FormatProbabilityPercent2(
                    summary.MinAnyAttackProbability,
                    summary.MinAnyAttackHasPositiveSupport,
                    summary.IsAnyAttackExactCertain);
                string maxText = FormatProbabilityPercent2(
                    summary.AnyAttackProbability,
                    summary.HasAnyPositiveSupport,
                    summary.BaselineAnyAttackIsExactCertain);
                return "综合受击概率：" + minText + "~" + maxText;
            }
            return "综合受击概率：" + FormatProbabilityPercent2(
                summary.AnyAttackProbability,
                summary.HasAnyPositiveSupport,
                summary.IsAnyAttackExactCertain);
        }

        private static LandingTileThreatSummary WithFormattedCard(LandingTileThreatSummary s, int maxDisplayEntries)
        {
            string formatted = FormatCardText(s, maxDisplayEntries);
            string full = (maxDisplayEntries <= 0 || s.Entries.Count <= maxDisplayEntries)
                ? formatted
                : FormatCardText(s, maxDisplayEntries: 0);
            return new LandingTileThreatSummary(
                s.CandidateLandId,
                s.Entries,
                s.ConditionalThreats,
                s.AnyAttackProbability,
                s.HasAnyPositiveSupport,
                s.IsAnyAttackExactCertain,
                s.HasEarlierStackedDefender,
                s.HasUnresolvedThreats,
                s.IsConditionalOnCurrentStatus,
                s.QualificationNote,
                formatted,
                s.HasEarlierCombatReduction,
                full,
                s.MinAnyAttackProbability,
                s.MinAnyAttackHasPositiveSupport,
                s.BaselineAnyAttackIsExactCertain);
        }

        /// <summary>
        /// Computes a canonical cache key covering every semantic input read by <see cref="EvaluateCandidates"/>,
        /// intentionally hashing monster HP strictly as liveness (alive vs dead) so irrelevant positive HP
        /// deltas (e.g. 9 -> 8) never trigger unnecessary replanning (Structural Opt #2).
        /// </summary>
        public static string ComputeInputSignature(
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            IReadOnlyList<int> candidateLandIds,
            int layoutGen,
            int maxDisplayEntries = DefaultMaxDisplayEntries,
            bool threatRosterIncomplete = false)
        {
            var sb = new StringBuilder(320);
            sb.Append(layoutGen).Append('|')
              .Append(localPlayerId).Append('|')
              .Append(maxDisplayEntries).Append('|')
              .Append(threatRosterIncomplete ? '1' : '0').Append('|');

            if (candidateLandIds != null)
            {
                for (int i = 0; i < candidateLandIds.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(candidateLandIds[i]);
                }
            }

            sb.Append('|');
            if (players != null)
            {
                for (int i = 0; i < players.Count; i++)
                {
                    var p = players[i];
                    if (p == null) continue;
                    sb.Append(p.PlayerId).Append(':')
                      .Append(p.Slot).Append(':')
                      .Append(p.LandId).Append(':')
                      .Append(p.IsAlive ? '1' : '0')
                      .Append(p.IsConfirmedAbsent ? '1' : '0')
                      .Append(p.IsTargetable ? '1' : '0')
                      .Append(p.CanBeAttacked ? '1' : '0')
                      .Append(p.IsPresenceQuarantined ? '1' : '0')
                      .Append(p.HasProblemStudentMark ? '1' : '0')
                      .Append(p.HasMandarinDuckMark ? '1' : '0').Append(':')
                      .Append(p.Gold).Append(':').Append(p.CrimeNum).Append(';');
                }
            }

            sb.Append('|');
            if (monsters != null)
            {
                for (int i = 0; i < monsters.Count; i++)
                {
                    var m = monsters[i];
                    if (m == null) continue;
                    string dn = !string.IsNullOrEmpty(m.DisplayName) ? m.DisplayName : (m.Name ?? string.Empty);
                    bool alive = !m.HasHp || m.Hp > 0;
                    sb.Append(m.MonsterId).Append(':')
                      .Append(dn.Length).Append(':').Append(dn).Append(':')
                      .Append(m.HeroId).Append(':')
                      .Append(alive ? '1' : '0')
                      .Append(m.IsNormalAggressive ? '1' : '0')
                      .Append(m.IsThief ? '1' : '0')
                      .Append(m.InitiatesMovementCombat ? '1' : '0')
                      .Append(m.IsDormantSleeping ? '1' : '0')
                      .Append(m.HasUnresolvedCombatState ? '1' : '0')
                      .Append(m.IsCurrentlyActing ? '1' : '0')
                      .Append(m.HasActedThisRound ? '1' : '0')
                      .Append(m.JustSpawnedOnFork ? '1' : '0')
                      .Append(m.BossLockInferenceReady ? '1' : '0')
                      .Append(m.IsTaunted ? '1' : '0').Append(':').Append(m.TauntTargetPlayerId).Append(':')
                      .Append(m.RequiresCrimeTarget ? '1' : '0')
                      .Append(m.ChasesProblemStudent ? '1' : '0')
                      .Append(m.ChasesMandarinDuckMark ? '1' : '0').Append(':')
                      .Append(m.BossTargetPlayerId).Append(':')
                      .Append(m.ActionOrderRank).Append(':').Append(m.ActionWeight).Append(':').Append(m.SpawnSequence).Append(':')
                      .Append(m.CurrentLandId).Append(':').Append(m.FromLandId).Append(':')
                      .Append((int)m.SkillMoveKind).Append(':').Append(m.SkillMovePushDirectionLandId).Append(':').Append(m.SkillMovePushFromLandId).Append(':')
                      .Append((int)m.DiceMode).Append(':').Append(m.ExtraAddMovePoint).Append(':').Append(m.ExtraMinusMovePoint).Append(':');
                    if (m.FrontNodeIds != null)
                    {
                        for (int fi = 0; fi < m.FrontNodeIds.Length; fi++) sb.Append(m.FrontNodeIds[fi]).Append(',');
                    }
                    sb.Append(';');
                }
            }
            return sb.ToString();
        }
    }
}
