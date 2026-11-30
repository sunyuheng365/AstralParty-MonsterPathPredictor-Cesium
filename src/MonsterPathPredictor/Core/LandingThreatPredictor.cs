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
            if (a.HeroId != b.HeroId ||
                aAlive != bAlive ||
                a.IsNormalAggressive != b.IsNormalAggressive ||
                a.IsThief != b.IsThief ||
                a.InitiatesMovementCombat != b.InitiatesMovementCombat ||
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
            int seqA = a.EvalState.SpawnSequence > 0 ? a.EvalState.SpawnSequence : int.MaxValue;
            int seqB = b.EvalState.SpawnSequence > 0 ? b.EvalState.SpawnSequence : int.MaxValue;
            cmp = seqA.CompareTo(seqB);
            if (cmp != 0) return cmp;
            return a.EvalState.MonsterId.CompareTo(b.EvalState.MonsterId);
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
            bool hasCrimeRestrictedMonster = false;
            for (int i = 0; i < eligibleMonsters.Count; i++)
            {
                if (eligibleMonsters[i].EvalState.RequiresCrimeTarget)
                {
                    hasCrimeRestrictedMonster = true;
                    break;
                }
            }

            string qualificationNote = BuildStatusQualificationNote(origSelf, eligibleMonsters.Count > 0, hasCrimeRestrictedMonster);
            bool isConditionalStatus = !string.IsNullOrEmpty(qualificationNote);

            if (!origSelf.CanBeAttacked || eligibleMonsters.Count == 0)
            {
                var emptySummary = new LandingTileThreatSummary(
                    candidateLandId,
                    Array.Empty<LandingMonsterThreatEntry>(),
                    Array.Empty<LandingConditionalThreatEntry>(),
                    anyAttackProbability: 0.0,
                    hasAnyPositiveSupport: false,
                    isAnyAttackExactCertain: false,
                    hasEarlierStackedDefender: false,
                    hasUnresolvedThreats: unresolvedRoster,
                    isConditionalOnCurrentStatus: isConditionalStatus,
                    qualificationNote: qualificationNote,
                    formattedCardText: string.Empty);
                return WithFormattedCard(emptySummary, maxDisplayEntries);
            }

            var hypotheticalPlayers = new List<TrackedPlayer>(players.Count);
            for (int i = 0; i < players.Count; i++)
            {
                hypotheticalPlayers.Add(i == localPlayerIdx
                    ? ClonePlayerAtLand(origSelf, candidateLandId, isAliveOverride: true)
                    : players[i]);
            }

            var entries = new List<LandingMonsterThreatEntry>();
            var conditionalThreats = new List<LandingConditionalThreatEntry>();
            var earlierThreatenedTeammates = new List<long>(4);
            var earlierThreatenedSet = new HashSet<long>();

            double anyAttackProb = 0.0;
            bool hasAnyPositiveSupport = false;
            bool isAnyAttackExactCertain = false;
            bool anyEarlierStackedDefender = false;
            bool hasUnresolved = unresolvedRoster;

            for (int mi = 0; mi < eligibleMonsters.Count; mi++)
            {
                var item = eligibleMonsters[mi];
                var eval = MonsterPathEngine.ComputeFirstContactForLanding(
                    board,
                    item.EvalState,
                    hypotheticalPlayers,
                    localPlayerId,
                    candidateLandId,
                    item.Distribution.MaxSteps,
                    collectBlockingTeammates: true);

                if (eval.HasUnresolvedHorizon) hasUnresolved = true;

                double baselineMonsterProb = 0.0;
                bool baselinePositive = false;
                var grouped = BuildGroupedEntry(item, eval);
                if (grouped != null)
                {
                    entries.Add(grouped);
                    baselineMonsterProb = grouped.AttackProbability;
                    baselinePositive = grouped.HasPositiveSupport;
                    if (grouped.HasPositiveSupport) hasAnyPositiveSupport = true;
                    if (grouped.IsExactCertain) isAnyAttackExactCertain = true;
                    if (grouped.HasEarlierStackedDefender) anyEarlierStackedDefender = true;
                    // Numerically stable accumulation preserving ultra-small probabilities like 2.77e-17 (D1-M7).
                    double p = Math.Max(0.0, Math.Min(1.0, grouped.AttackProbability));
                    anyAttackProb += (1.0 - anyAttackProb) * p;
                }

                // D1-H9: If any earlier-acting monster could fight a teammate, check whether knocking out
                // any subset of those teammates unlocks or increases this later monster's attack on localPlayer.
                if (earlierThreatenedTeammates.Count > 0)
                {
                    var cond = TryFindWorstConditionalTeammateKoThreat(
                        board,
                        item,
                        hypotheticalPlayers,
                        localPlayerId,
                        candidateLandId,
                        earlierThreatenedTeammates,
                        baselineMonsterProb,
                        baselinePositive,
                        ref hasUnresolved);
                    if (cond != null)
                    {
                        conditionalThreats.Add(cond);
                    }
                }

                for (int bi = 0; bi < eval.BlockingTeammateIds.Count; bi++)
                {
                    long tid = eval.BlockingTeammateIds[bi];
                    if (tid != 0 && tid != localPlayerId && earlierThreatenedSet.Add(tid))
                    {
                        earlierThreatenedTeammates.Add(tid);
                    }
                }
            }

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
                formattedCardText: string.Empty);

            return WithFormattedCard(rawSummary, maxDisplayEntries);
        }

        private static string BuildStatusQualificationNote(
            TrackedPlayer origSelf,
            bool hasUpcomingMonsters,
            bool hasCrimeRestrictedMonster)
        {
            if (!hasUpcomingMonsters || origSelf == null) return string.Empty;
            if (!origSelf.CanBeAttacked)
                return "按当前隐匿/免战状态估算";
            if (hasCrimeRestrictedMonster && origSelf.CrimeNum <= 0)
                return "按当前0罪证状态估算（回合末若增罪证将变危）";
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

        private static LandingConditionalThreatEntry TryFindWorstConditionalTeammateKoThreat(
            BoardGraph board,
            EligibleMonsterEval item,
            List<TrackedPlayer> basePlayers,
            long localPlayerId,
            int candidateLandId,
            List<long> earlierThreatenedTeammates,
            double baselineProb,
            bool baselinePositive,
            ref bool hasUnresolved)
        {
            int n = earlierThreatenedTeammates.Count;
            // In 4-player matches n <= 3 (max 7 non-empty subsets); if synthetic test has >3, test full-KO set.
            int maskCount = n <= 3 ? ((1 << n) - 1) : 1;

            LandingMonsterThreatEntry bestEntry = null;
            int bestMask = 0;

            for (int mi = 1; mi <= maskCount; mi++)
            {
                int mask = n <= 3 ? mi : -1;
                var koPlayers = new List<TrackedPlayer>(basePlayers.Count);
                for (int pi = 0; pi < basePlayers.Count; pi++)
                {
                    var p = basePlayers[pi];
                    bool knockedOut = false;
                    if (p != null && p.PlayerId != localPlayerId)
                    {
                        if (mask < 0)
                        {
                            knockedOut = earlierThreatenedTeammates.Contains(p.PlayerId);
                        }
                        else
                        {
                            for (int bi = 0; bi < n; bi++)
                            {
                                if ((mask & (1 << bi)) != 0 && earlierThreatenedTeammates[bi] == p.PlayerId)
                                {
                                    knockedOut = true;
                                    break;
                                }
                            }
                        }
                    }
                    koPlayers.Add(knockedOut ? ClonePlayerAtLand(p, p.LandId, isAliveOverride: false) : p);
                }

                var eval = MonsterPathEngine.ComputeFirstContactForLanding(
                    board,
                    item.EvalState,
                    koPlayers,
                    localPlayerId,
                    candidateLandId,
                    item.Distribution.MaxSteps,
                    collectBlockingTeammates: false);
                if (eval.HasUnresolvedHorizon) hasUnresolved = true;

                var grouped = BuildGroupedEntry(item, eval);
                if (grouped == null || !grouped.HasPositiveSupport) continue;

                bool meaningfullyHigher = !baselinePositive ||
                    (grouped.IsExactCertain && baselineProb < 1.0) ||
                    (grouped.AttackProbability > baselineProb + 1e-12);
                if (!meaningfullyHigher) continue;

                if (bestEntry == null ||
                    grouped.AttackProbability > bestEntry.AttackProbability ||
                    (grouped.AttackProbability == bestEntry.AttackProbability && grouped.DistanceSteps < bestEntry.DistanceSteps))
                {
                    bestEntry = grouped;
                    bestMask = mask;
                }
            }

            if (bestEntry == null) return null;

            var koLabels = new List<string>(n);
            for (int bi = 0; bi < n; bi++)
            {
                if (bestMask >= 0 && (bestMask & (1 << bi)) == 0) continue;
                long tid = earlierThreatenedTeammates[bi];
                koLabels.Add(ResolvePlayerSeatLabel(basePlayers, tid));
            }
            koLabels.Sort(StringComparer.Ordinal);

            return new LandingConditionalThreatEntry(
                bestEntry.MonsterId,
                bestEntry.MonsterName,
                bestEntry.ActionOrderRank,
                bestEntry.DistanceSteps,
                bestEntry.AttackProbability,
                bestEntry.HasPositiveSupport,
                bestEntry.IsExactCertain,
                string.Join("/", koLabels));
        }

        private static string ResolvePlayerSeatLabel(List<TrackedPlayer> players, long playerId)
        {
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p != null && p.PlayerId == playerId) return p.SeatTag;
            }
            return "队友";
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
            int cmp = b.AttackProbability.CompareTo(a.AttackProbability);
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

        public static string FormatThreatLine(int index1Based, LandingMonsterThreatEntry entry)
        {
            if (entry == null) return string.Empty;
            string name = !string.IsNullOrEmpty(entry.MonsterName) ? entry.MonsterName : ("怪物#" + entry.MonsterId);
            string probText = FormatProbabilityPercent2(entry.AttackProbability, entry.HasPositiveSupport, entry.IsExactCertain);

            if (entry.DistanceBreakdowns != null && entry.DistanceBreakdowns.Count > 1)
            {
                var distSb = new StringBuilder(16);
                var detailSb = new StringBuilder(32);
                for (int i = 0; i < entry.DistanceBreakdowns.Count; i++)
                {
                    var bd = entry.DistanceBreakdowns[i];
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
                return index1Based.ToString(CultureInfo.InvariantCulture) +
                       ".会被 " + name + " 追击 " + distSb +
                       " 格后攻击，概率：" + probText +
                       "（" + detailSb + "）";
            }

            return index1Based.ToString(CultureInfo.InvariantCulture) +
                   ".会被 " + name + " 追击 " +
                   entry.DistanceSteps.ToString(CultureInfo.InvariantCulture) +
                   " 格后攻击，概率：" + probText;
        }

        public static string FormatConditionalThreatLine(LandingConditionalThreatEntry cond)
        {
            if (cond == null) return string.Empty;
            string name = !string.IsNullOrEmpty(cond.MonsterName) ? cond.MonsterName : ("怪物#" + cond.MonsterId);
            string koWho = !string.IsNullOrEmpty(cond.BlockingTeammatesLabel) ? cond.BlockingTeammatesLabel : "前序队友";
            return "*若" + koWho + "阵亡，可能被 " + name + " 追击 " +
                   cond.DistanceSteps.ToString(CultureInfo.InvariantCulture) +
                   " 格后攻击，概率：" +
                   FormatProbabilityPercent2(cond.AttackProbability, cond.HasPositiveSupport, cond.IsExactCertain);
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
            return sb.ToString();
        }

        private static LandingTileThreatSummary WithFormattedCard(LandingTileThreatSummary s, int maxDisplayEntries)
        {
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
                FormatCardText(s, maxDisplayEntries));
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
                      .Append(m.ActionOrderRank).Append(':').Append(m.SpawnSequence).Append(':')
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
