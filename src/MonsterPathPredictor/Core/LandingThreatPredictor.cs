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

            var eligibleMonsters = CollectEligibleUpcomingMonsters(board, monsters, out bool hasConflictingDuplicates);
            bool unresolvedRoster = threatRosterIncomplete || hasConflictingDuplicates;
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
            out bool hasConflictingDuplicates)
        {
            hasConflictingDuplicates = false;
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
                    TryAddEligibleMonster(board, m, list);
                }
            }

            for (int i = 0; i < orderedIds.Count; i++)
            {
                long id = orderedIds[i];
                if (uniqueById.TryGetValue(id, out var m))
                {
                    TryAddEligibleMonster(board, m, list);
                }
            }

            list.Sort(CompareMonsterActionOrder);
            return list;
        }

        private static void TryAddEligibleMonster(BoardGraph board, MonsterState m, List<EligibleMonsterEval> list)
        {
            if (m == null) return;
            if (!m.InitiatesMovementCombat) return;
            if (!MonsterDiceModel.CanInitiateMovementCombat(m.HeroId, m.IsNormalAggressive, m.IsThief, m.DiceMode)) return;
            if (m.HasHp && m.Hp <= 0) return;
            // Upcoming-turn evaluator: reject monsters currently executing or already finished this round (D1-M1).
            if (m.IsCurrentlyActing || m.HasActedThisRound) return;
            if (m.CurrentLandId < 0 || !board.Contains(m.CurrentLandId)) return;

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
            // Track reachable survivor-bitmask -> whether an attack on localPlayer is already 100% certain along every path reaching this mask.
            var reachableMasks = new Dictionary<ulong, bool> { [fullAliveMask] = false };
            var playersByMaskCache = new Dictionary<ulong, List<TrackedPlayer>> { [fullAliveMask] = hypotheticalPlayers };

            var entries = new List<LandingMonsterThreatEntry>();
            var conditionalThreats = new List<LandingConditionalThreatEntry>();
            double anyAttackProb = 0.0;
            bool hasAnyPositiveSupport = false;
            bool anyEarlierStackedDefender = false;
            bool anyEarlierCombatReduction = false;
            bool hasUnresolved = unresolvedRoster;

            for (int mi = 0; mi < eligibleMonsters.Count; mi++)
            {
                var item = eligibleMonsters[mi];
                var orderedMasks = new List<ulong>(reachableMasks.Keys);
                orderedMasks.Sort((a, b) => b.CompareTo(a)); // Evaluate fullAliveMask first

                var nextReachable = new Dictionary<ulong, bool>(orderedMasks.Count * 2);
                LandingMonsterThreatEntry baselineEntry = null;
                LandingMonsterThreatEntry bestHigherEntry = null;
                ulong bestHigherMask = fullAliveMask;
                bool hasReduction = false;
                double minProbAcrossMasks = 1.0;
                ulong reductionMask = fullAliveMask;

                for (int mki = 0; mki < orderedMasks.Count; mki++)
                {
                    ulong mask = orderedMasks[mki];
                    bool priorGuaranteed = reachableMasks[mask];
                    if (!playersByMaskCache.TryGetValue(mask, out var maskPlayers))
                    {
                        maskPlayers = BuildPlayersForSurvivorMask(hypotheticalPlayers, trackedTeammates, mask);
                        playersByMaskCache[mask] = maskPlayers;
                    }

                    var eval = MonsterPathEngine.ComputeFirstContactForLanding(
                        board,
                        item.EvalState,
                        maskPlayers,
                        localPlayerId,
                        candidateLandId,
                        item.Distribution.MaxSteps,
                        collectEncounterGroups: true);

                    if (eval.HasUnresolvedHorizon)
                    {
                        hasUnresolved = true;
                    }

                    var grouped = BuildGroupedEntry(item, eval);
                    bool hitGuaranteedHere = grouped != null && grouped.IsExactCertain;
                    bool nextGuaranteedBase = priorGuaranteed || hitGuaranteedHere;
                    MergeReachableMask(nextReachable, mask, nextGuaranteedBase);

                    if (mask == fullAliveMask)
                    {
                        baselineEntry = grouped;
                        minProbAcrossMasks = grouped != null ? grouped.AttackProbability : 0.0;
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
                            double pHere = grouped != null ? grouped.AttackProbability : 0.0;
                            if (!hasReduction || pHere < minProbAcrossMasks)
                            {
                                minProbAcrossMasks = pHere;
                                reductionMask = mask;
                            }
                            hasReduction = true;
                        }
                    }

                    // Advance reachable survivor masks strictly along single-encounter defender groups (D2-H2/H3):
                    // separate fork outcomes remain separate groups; stacked defenders on one tile can yield any non-empty KO subset.
                    for (int gi = 0; gi < eval.EncounterDefenderGroups.Count; gi++)
                    {
                        var group = eval.EncounterDefenderGroups[gi];
                        var groupBits = new List<int>(group.Count);
                        for (int di = 0; di < group.Count; di++)
                        {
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
                            ulong nextMask = mask & ~koBits;
                            MergeReachableMask(nextReachable, nextMask, nextGuaranteedBase);
                        }
                    }
                }

                reachableMasks = nextReachable;

                if (baselineEntry != null)
                {
                    if (hasReduction)
                    {
                        anyEarlierCombatReduction = true;
                        string redWho = FormatKnockedOutTeammatesLabel(trackedTeammates, fullAliveMask, reductionMask);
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
                            minAttackProbabilityAcrossReachableStates: minProbAcrossMasks,
                            hasEarlierCombatReduction: true,
                            reductionConditionTeammatesLabel: redWho);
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

            // Unconditional certainty holds ONLY when EVERY reachable earlier-combat history guarantees an attack (D2-H4).
            bool isAnyAttackExactCertain = entries.Count > 0 && !hasUnresolved && reachableMasks.Count > 0;
            if (isAnyAttackExactCertain)
            {
                foreach (var kv in reachableMasks)
                {
                    if (!kv.Value)
                    {
                        isAnyAttackExactCertain = false;
                        break;
                    }
                }
            }

            string qualificationNote = BuildExactCrimeQualificationNote(
                board, eligibleMonsters, hypotheticalPlayers, localPlayerIdx, localPlayerId, candidateLandId, origSelf, entries);
            bool isConditionalStatus = !string.IsNullOrEmpty(qualificationNote);

            entries.Sort(CompareThreatEntries);
            conditionalThreats.Sort(CompareConditionalEntries);

            if (isAnyAttackExactCertain) anyAttackProb = 1.0;
            else anyAttackProb = Math.Max(0.0, Math.Min(1.0, anyAttackProb));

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
                hasEarlierCombatReduction: anyEarlierCombatReduction);

            return WithFormattedCard(rawSummary, maxDisplayEntries);
        }

        private static string BuildExactCrimeQualificationNote(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            List<TrackedPlayer> hypotheticalPlayers,
            int localPlayerIdx,
            long localPlayerId,
            int candidateLandId,
            TrackedPlayer origSelf,
            List<LandingMonsterThreatEntry> baselineEntries)
        {
            if (origSelf == null || origSelf.CrimeNum > 0 || eligibleMonsters.Count == 0)
                return string.Empty;

            // D2-L2: Only surface a zero-crime caveat when at least one RequiresCrimeTarget monster
            // actually poses strictly higher risk if localPlayer acquires CrimeNum > 0!
            List<TrackedPlayer> crimeOnePlayers = null;
            for (int i = 0; i < eligibleMonsters.Count; i++)
            {
                var item = eligibleMonsters[i];
                if (!item.EvalState.RequiresCrimeTarget) continue;

                LandingMonsterThreatEntry baseForMonster = null;
                for (int ei = 0; ei < baselineEntries.Count; ei++)
                {
                    if (baselineEntries[ei].MonsterId == item.EvalState.MonsterId)
                    {
                        baseForMonster = baselineEntries[ei];
                        break;
                    }
                }
                if (baseForMonster != null && baseForMonster.IsExactCertain) continue;

                if (crimeOnePlayers == null)
                {
                    crimeOnePlayers = new List<TrackedPlayer>(hypotheticalPlayers.Count);
                    for (int pi = 0; pi < hypotheticalPlayers.Count; pi++)
                    {
                        if (pi == localPlayerIdx)
                        {
                            var cp = ClonePlayerAtLand(origSelf, candidateLandId, isAliveOverride: true);
                            cp.CrimeNum = 1;
                            crimeOnePlayers.Add(cp);
                        }
                        else
                        {
                            crimeOnePlayers.Add(hypotheticalPlayers[pi]);
                        }
                    }
                }

                var evalCrime = MonsterPathEngine.ComputeFirstContactForLanding(
                    board, item.EvalState, crimeOnePlayers, localPlayerId, candidateLandId, item.Distribution.MaxSteps, collectEncounterGroups: false);
                var groupedCrime = BuildGroupedEntry(item, evalCrime);
                if (IsStrictlyHigherOutcome(groupedCrime, baseForMonster))
                {
                    return "按当前0罪证估算（若获得罪证将变危）";
                }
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

            bool monsterExactCertain = allReachCertain && breakdowns.Count == eval.TargetHits.Count;
            if (monsterExactCertain)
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
                breakdowns);
        }

        private static void MergeReachableMask(Dictionary<ulong, bool> dict, ulong mask, bool guaranteed)
        {
            if (dict.TryGetValue(mask, out bool prev))
                dict[mask] = prev && guaranteed;
            else
                dict[mask] = guaranteed;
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
            bool baseExact = entry.IsExactCertain || (entry.HasEarlierCombatReduction && entry.AttackProbability >= 1.0);
            string probText = FormatProbabilityPercent2(entry.AttackProbability, entry.HasPositiveSupport, baseExact);
            AppendDistanceSpec(entry.DistanceSteps, entry.DistanceBreakdowns, out string distText, out string breakdownText);

            string line = index1Based.ToString(CultureInfo.InvariantCulture) +
                          ".会被 " + name + " 追击 " + distText +
                          " 格后攻击，概率：" + probText + breakdownText;

            if (entry.HasEarlierCombatReduction)
            {
                string who = !string.IsNullOrEmpty(entry.ReductionConditionTeammatesLabel)
                    ? entry.ReductionConditionTeammatesLabel
                    : "前序队友";
                string minText = FormatProbabilityPercent2(
                    entry.MinAttackProbabilityAcrossReachableStates,
                    hasPositiveSupport: entry.MinAttackProbabilityAcrossReachableStates > 0.0,
                    isExactCertain: false);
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
                    sb.Append("\n综合受击概率：")
                      .Append(FormatProbabilityPercent2(summary.AnyAttackProbability, summary.HasAnyPositiveSupport, summary.IsAnyAttackExactCertain));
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
                sb.Append("\n综合受击概率：")
                  .Append(FormatProbabilityPercent2(summary.AnyAttackProbability, summary.HasAnyPositiveSupport, summary.IsAnyAttackExactCertain));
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
                full);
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
