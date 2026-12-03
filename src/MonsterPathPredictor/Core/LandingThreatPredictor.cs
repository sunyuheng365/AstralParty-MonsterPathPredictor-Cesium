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
    public static partial class LandingThreatPredictor
    {
        public const int DefaultMaxDisplayEntries = 6;

        /// <summary>Binary-compatible v1.1.6 forwarding overload (R1-L5).</summary>
        public static List<LandingTileThreatSummary> EvaluateCandidates(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            IReadOnlyList<int> candidateLandIds,
            int maxDisplayEntries,
            bool threatRosterIncomplete)
        {
            return EvaluateCandidates(
                board, monsters, players, localPlayerId, candidateLandIds,
                maxDisplayEntries, threatRosterIncomplete, context: null);
        }

        public static List<LandingTileThreatSummary> EvaluateCandidates(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            IReadOnlyList<int> candidateLandIds,
            int maxDisplayEntries = DefaultMaxDisplayEntries,
            bool threatRosterIncomplete = false,
            LandingEvaluationContext context = null)
        {
            var results = new List<LandingTileThreatSummary>();
            if (board == null || players == null || localPlayerId == 0)
            {
                return results;
            }

            var specs = ResolveCandidateSpecs(candidateLandIds, context);
            if (specs.Count == 0)
            {
                return results;
            }

            int localPlayerIdx = FindEligibleLocalPlayerIndex(players, localPlayerId);
            if (localPlayerIdx < 0)
            {
                return results;
            }

            int difficulty = context != null ? context.Difficulty : -1;
            int mapId = context != null ? context.MapId : -1;
            bool isTeammateActor = context != null && context.IsTeammateActor;
            string actorLabel = context != null ? (context.ActorDisplayLabel ?? string.Empty) : string.Empty;

            var eligibleMonsters = CollectEligibleUpcomingMonsters(
                board, monsters, difficulty,
                out bool hasConflictingDuplicates,
                out bool hasUnresolvedMonsterFields,
                out bool hasUnplacedPossibleCrane);
            bool missingMonstersPossible = threatRosterIncomplete || hasConflictingDuplicates;
            bool unresolvedRoster = missingMonstersPossible || hasUnresolvedMonsterFields || hasUnplacedPossibleCrane;
            var tileStops = context != null ? context.TileStops : null;
            var seenCandidates = new HashSet<int>();
            for (int i = 0; i < specs.Count; i++)
            {
                var spec = specs[i];
                if (!board.Contains(spec.LandId) || !seenCandidates.Add(spec.LandId)) continue;
                var summary = EvaluateSingleCandidateInternal(
                    board,
                    eligibleMonsters,
                    players,
                    localPlayerIdx,
                    localPlayerId,
                    spec,
                    maxDisplayEntries,
                    unresolvedRoster,
                    missingMonstersPossible,
                    hasUnplacedPossibleCrane,
                    difficulty,
                    isTeammateActor,
                    actorLabel,
                    tileStops,
                    mapId);
                results.Add(summary);
            }

            return results;
        }

        /// <summary>Binary-compatible v1.1.6 forwarding overload (R1-L5).</summary>
        public static LandingTileThreatSummary EvaluateCandidate(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            int candidateLandId,
            int maxDisplayEntries,
            bool threatRosterIncomplete)
        {
            return EvaluateCandidate(
                board, monsters, players, localPlayerId, candidateLandId,
                maxDisplayEntries, threatRosterIncomplete, context: null);
        }

        public static LandingTileThreatSummary EvaluateCandidate(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            int candidateLandId,
            int maxDisplayEntries = DefaultMaxDisplayEntries,
            bool threatRosterIncomplete = false,
            LandingEvaluationContext context = null)
        {
            LandingEvaluationContext effectiveContext = context;
            if (context != null && context.CandidateSpecs != null && context.CandidateSpecs.Count > 0)
            {
                var matched = new LandingCandidateSpec(candidateLandId, LandingCandidateKind.Terminal);
                for (int i = 0; i < context.CandidateSpecs.Count; i++)
                {
                    if (context.CandidateSpecs[i].LandId == candidateLandId)
                    {
                        matched = context.CandidateSpecs[i];
                        break;
                    }
                }
                effectiveContext = new LandingEvaluationContext
                {
                    Difficulty = context.Difficulty,
                    MapId = context.MapId,
                    IsTeammateActor = context.IsTeammateActor,
                    ActorDisplayLabel = context.ActorDisplayLabel,
                    CandidateSpecs = new[] { matched },
                    TileStops = context.TileStops
                };
            }
            var list = EvaluateCandidates(
                board, monsters, players, localPlayerId, new[] { candidateLandId }, maxDisplayEntries, threatRosterIncomplete, effectiveContext);
            return list.Count > 0 ? list[0] : null;
        }

        private static List<LandingCandidateSpec> ResolveCandidateSpecs(
            IReadOnlyList<int> candidateLandIds,
            LandingEvaluationContext context)
        {
            var list = new List<LandingCandidateSpec>();
            if (context != null && context.CandidateSpecs != null && context.CandidateSpecs.Count > 0)
            {
                for (int i = 0; i < context.CandidateSpecs.Count; i++)
                    list.Add(context.CandidateSpecs[i]);
                return list;
            }
            if (candidateLandIds != null)
            {
                for (int i = 0; i < candidateLandIds.Count; i++)
                    list.Add(new LandingCandidateSpec(candidateLandIds[i], LandingCandidateKind.Terminal));
            }
            return list;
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
            public readonly bool CanInitiateCombat;
            public readonly bool IsUnplacedCombatant;
            public readonly int SourceMonsterIndex;

            public EligibleMonsterEval(
                MonsterState evalState,
                MonsterStepDistribution distribution,
                string displayName,
                bool canInitiateCombat,
                bool isUnplacedCombatant = false,
                int sourceMonsterIndex = -1)
            {
                EvalState = evalState;
                Distribution = distribution;
                DisplayName = displayName;
                CanInitiateCombat = canInitiateCombat;
                IsUnplacedCombatant = isUnplacedCombatant;
                SourceMonsterIndex = sourceMonsterIndex;
            }

            public EligibleMonsterEval WithSourceIndex(int idx) =>
                new EligibleMonsterEval(EvalState, Distribution, DisplayName, CanInitiateCombat, IsUnplacedCombatant, idx);
        }

        private static List<EligibleMonsterEval> CollectEligibleUpcomingMonsters(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            int difficulty,
            out bool hasConflictingDuplicates,
            out bool hasUnresolvedMonsterFields,
            out bool hasUnplacedPossibleCrane)
        {
            hasConflictingDuplicates = false;
            hasUnresolvedMonsterFields = false;
            hasUnplacedPossibleCrane = false;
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
                    TryAddEligibleMonster(board, m, difficulty, list, ref hasUnresolvedMonsterFields, ref hasUnplacedPossibleCrane);
                }
            }

            for (int i = 0; i < orderedIds.Count; i++)
            {
                long id = orderedIds[i];
                if (uniqueById.TryGetValue(id, out var m))
                {
                    TryAddEligibleMonster(board, m, difficulty, list, ref hasUnresolvedMonsterFields, ref hasUnplacedPossibleCrane);
                }
            }

            list.Sort(CompareMonsterActionOrder);
            for (int idx = 0; idx < list.Count; idx++)
                list[idx] = list[idx].WithSourceIndex(idx);
            return list;
        }

        private static void TryAddEligibleMonster(
            BoardGraph board,
            MonsterState m,
            int difficulty,
            List<EligibleMonsterEval> list,
            ref bool hasUnresolvedMonsterFields,
            ref bool hasUnplacedPossibleCrane)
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

            if (m.CurrentLandId < 0 || !board.Contains(m.CurrentLandId))
            {
                // R3-H3 + R4-H2 + R5-H13: Preserve living, unacted, non-dormant off-board monsters in eligibleMonsters
                // at their exact recorded action rank so they affect ONLY their own turn and later turns (never earlier ranks!).
                if (!m.IsDormantSleeping)
                {
                    bool canOffBoardCombat = m.InitiatesMovementCombat &&
                                             MonsterDiceModel.CanInitiateMovementCombat(m.HeroId, m.IsNormalAggressive, m.IsThief, m.DiceMode);
                    bool canOffBoardSkill = false;
                    if (m.HeroId == MonsterDiceModel.HeroIdSwallow_1043)
                    {
                        canOffBoardSkill = LandingThreatSkillSimulator.ResolveSwallowCastCertainty(m, difficulty) != SkillCastCertainty.WillNotCast;
                    }
                    else if (MonsterDiceModel.HasModeledDirectDamageAbility(m.HeroId))
                    {
                        canOffBoardSkill = LandingDirectDamageSimulator.ResolveDirectDamageCastCertainty(m, difficulty) != SkillCastCertainty.WillNotCast;
                    }
                    if (canOffBoardSkill || canOffBoardCombat)
                    {
                        var baseOffBoardDist = MonsterDiceModel.GetDistribution(m);
                        // R6-M1: Keep off-board combatants carrying their real base step distribution; only flag
                        // unresolved monster fields when the off-board unit can cast OR can move (either directly
                        // or after possible turn-start/Swallow bonuses evaluated at its action rank).
                        bool canMoveDirectlyOrViaPassive = baseOffBoardDist.CanMove ||
                            m.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048 ||
                            m.HeroId == MonsterDiceModel.HeroIdPhoenix_1053;
                        if (canOffBoardSkill || canMoveDirectlyOrViaPassive || m.DiceMode != MonsterDiceMode.ImmovableZero)
                        {
                            // R4-M4: Flag global unresolved roster only for off-board skill casters; unplaced
                            // movement-combat-only monsters (e.g. unplaced Guard) flag unresolved at their exact
                            // action rank in EvaluateCombatCandidateWithSkills ONLY if the actor can still survive!
                            if (canOffBoardSkill)
                                hasUnresolvedMonsterFields = true;
                            if (canOffBoardSkill && m.HeroId == MonsterDiceModel.HeroIdCrane_1045)
                                hasUnplacedPossibleCrane = true;
                            string offBoardName = !string.IsNullOrEmpty(m.DisplayName)
                                ? m.DisplayName
                                : (!string.IsNullOrEmpty(m.Name) ? m.Name : LandingThreatSkillSimulator.ResolveFallbackMonsterName(m));
                            var offBoardEval = CloneForUpcomingTurn(m, offBoardName, canInitiateCombat: false);
                            offBoardEval.CurrentLandId = -1;
                            list.Add(new EligibleMonsterEval(
                                offBoardEval,
                                baseOffBoardDist,
                                offBoardName,
                                canInitiateCombat: false,
                                isUnplacedCombatant: canOffBoardCombat));
                        }
                    }
                }
                return;
            }

            if (m.IsDormantSleeping) return;
            bool canCombat = m.InitiatesMovementCombat &&
                             MonsterDiceModel.CanInitiateMovementCombat(m.HeroId, m.IsNormalAggressive, m.IsThief, m.DiceMode);
            bool hasModeledSkill = MonsterDiceModel.HasUpcomingModeledActiveSkill(m.HeroId) ||
                                   MonsterDiceModel.HasModeledDirectDamageAbility(m.HeroId);
            if (!canCombat && !hasModeledSkill) return;

            var dist = MonsterDiceModel.GetDistribution(m);
            // Keep zero-step combat monsters too because an earlier 1043 (迎宾燕) or turn-start 1048/1053 passive
            // can raise their effective max steps above 0 before they roll (Codex #5)!

            string displayName = !string.IsNullOrEmpty(m.DisplayName)
                ? m.DisplayName
                : (!string.IsNullOrEmpty(m.Name) ? m.Name : LandingThreatSkillSimulator.ResolveFallbackMonsterName(m));

            var evalState = CloneForUpcomingTurn(m, displayName, canCombat);
            list.Add(new EligibleMonsterEval(evalState, dist, displayName, canCombat));
        }

        private static bool AreSemanticallyEquivalentMonsters(MonsterState a, MonsterState b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            bool aAlive = !a.HasHp || a.Hp > 0;
            bool bAlive = !b.HasHp || b.Hp > 0;
            bool hpSensitive = a.HeroId == MonsterDiceModel.HeroIdPhoenix_1053 ||
                               b.HeroId == MonsterDiceModel.HeroIdPhoenix_1053 ||
                               a.HeroId == MonsterDiceModel.HeroIdGawuKid_1071 ||
                               b.HeroId == MonsterDiceModel.HeroIdGawuKid_1071;
            bool phoenixHpChanged = hpSensitive &&
                                    (a.HasHp != b.HasHp || a.Hp != b.Hp || a.MaxHp != b.MaxHp);
            string nameA = !string.IsNullOrEmpty(a.DisplayName) ? a.DisplayName : (a.Name ?? string.Empty);
            string nameB = !string.IsNullOrEmpty(b.DisplayName) ? b.DisplayName : (b.Name ?? string.Empty);
            if (phoenixHpChanged ||
                !string.Equals(nameA, nameB, StringComparison.Ordinal) ||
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
                a.DiceMode != b.DiceMode ||
                a.HasSwallowHasteBuff != b.HasSwallowHasteBuff ||
                a.HasLonelyHasteBuff != b.HasLonelyHasteBuff ||
                a.HasLonelyHasteKnown != b.HasLonelyHasteKnown ||
                a.HasCompleteBuffInventory != b.HasCompleteBuffInventory ||
                a.ActiveSkillCooldownRemaining != b.ActiveSkillCooldownRemaining ||
                a.ActiveSkillCooldownKnown != b.ActiveSkillCooldownKnown ||
                a.HasLiveAttack != b.HasLiveAttack ||
                a.LiveAttack != b.LiveAttack ||
                a.Has1071HighDiffPassive != b.Has1071HighDiffPassive ||
                a.ActiveSkillDisabledThisRound != b.ActiveSkillDisabledThisRound)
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

        private static MonsterState CloneForUpcomingTurn(MonsterState src, string displayName, bool canInitiateCombat)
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
                IsNormalAggressive = src.IsNormalAggressive,
                IsThief = src.IsThief,
                InitiatesMovementCombat = canInitiateCombat,
                IsDormantSleeping = src.IsDormantSleeping,
                HasUnresolvedCombatState = src.HasUnresolvedCombatState,
                HasSwallowHasteBuff = src.HasSwallowHasteBuff,
                HasLonelyHasteBuff = src.HasLonelyHasteBuff,
                HasLonelyHasteKnown = src.HasLonelyHasteKnown,
                HasCompleteBuffInventory = src.HasCompleteBuffInventory,
                ActiveSkillCooldownRemaining = src.ActiveSkillCooldownRemaining,
                ActiveSkillCooldownKnown = src.ActiveSkillCooldownKnown,
                LiveAttack = src.LiveAttack,
                HasLiveAttack = src.HasLiveAttack,
                Has1071HighDiffPassive = src.Has1071HighDiffPassive,
                ActiveSkillDisabledThisRound = src.ActiveSkillDisabledThisRound,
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

        private static bool HasAnyCrimeRestrictedMonster(List<EligibleMonsterEval> eligibleMonsters)
        {
            if (eligibleMonsters == null) return false;
            for (int i = 0; i < eligibleMonsters.Count; i++)
            {
                if (eligibleMonsters[i].EvalState.RequiresCrimeTarget) return true;
            }
            return false;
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

        private static TrackedPlayer ClonePlayerAtLand(TrackedPlayer p, int landId, bool isAliveOverride, int? bornLandOverride = null, int? hpOverride = null)
        {
            return new TrackedPlayer
            {
                PlayerId = p.PlayerId,
                Slot = p.Slot,
                Name = p.Name,
                LandId = landId,
                BornLandId = bornLandOverride.HasValue ? bornLandOverride.Value : p.BornLandId,
                Hp = hpOverride.HasValue ? hpOverride.Value : p.Hp,
                MaxHp = p.MaxHp,
                HasHp = p.HasHp,
                HandCardCount = p.HandCardCount,
                HasHandCardCount = p.HasHandCardCount,
                IgnoresRoadblocks = p.IgnoresRoadblocks,
                HasCompleteBuffInventory = p.HasCompleteBuffInventory,
                HasSkillDamageInvuln = p.HasSkillDamageInvuln,
                HasSkillDamageMinusOne = p.HasSkillDamageMinusOne,
                HasSkillDamageMinusOneConditional = p.HasSkillDamageMinusOneConditional,
                HasSkillDamageVuln = p.HasSkillDamageVuln,
                HasTrueCulpritMark = p.HasTrueCulpritMark,
                HasMapDamageMinusTwo = p.HasMapDamageMinusTwo,
                HasWhetstoneBuff = p.HasWhetstoneBuff,
                HasWhetstoneActiveBuff = p.HasWhetstoneActiveBuff,
                HasNancyFirewallBuff = p.HasNancyFirewallBuff,
                HasNancyPvePassiveBuff = p.HasNancyPvePassiveBuff,
                HasGawuAttentionMark = p.HasGawuAttentionMark,
                HasRemoldMark = p.HasRemoldMark,
                HasModityNum = p.HasModityNum,
                HeroId = p.HeroId,
                SkillDamageVulnStacks = p.SkillDamageVulnStacks,
                SkillDamageExtraFlatReduction = p.SkillDamageExtraFlatReduction,
                HasPartner306ReduceBuff = p.HasPartner306ReduceBuff,
                IsAlive = isAliveOverride,
                IsConfirmedAbsent = p.IsConfirmedAbsent,
                IsTargetable = p.IsTargetable,
                IsSkillTargetable = p.IsSkillTargetable,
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
            string name = !string.IsNullOrEmpty(entry.MonsterName) ? entry.MonsterName : "未知怪物";
            // D3-L2 / R1-H2: Preserve exact 100.00% vs >99.99% AND render reachable min~max range
            // whenever an alternative skill/HP/uncertainty branch lowers the entry's minimum below baseline!
            string maxProbText = FormatProbabilityPercent2(entry.AttackProbability, entry.HasPositiveSupport, entry.BaselineIsExactCertain);
            bool hasNonKoRange =
                !entry.HasEarlierCombatReduction &&
                (entry.MinAttackProbabilityAcrossReachableStates < entry.AttackProbability - 1e-12 ||
                 (!entry.MinAcrossReachableHasPositiveSupport && entry.HasPositiveSupport) ||
                 (entry.BaselineIsExactCertain && !entry.IsExactCertain && !entry.HasEarlierStackedDefender && !entry.HasUnresolvedCombatState));
            string probText;
            if (hasNonKoRange)
            {
                string minText = FormatProbabilityPercent2(
                    entry.MinAttackProbabilityAcrossReachableStates,
                    hasPositiveSupport: entry.MinAcrossReachableHasPositiveSupport,
                    isExactCertain: entry.MinAcrossReachableIsExactCertain);
                probText = string.Equals(minText, maxProbText, StringComparison.Ordinal)
                    ? maxProbText
                    : (minText + "~" + maxProbText);
            }
            else
            {
                probText = maxProbText;
            }
            AppendDistanceSpec(entry.DistanceSteps, entry.DistanceBreakdowns, out string distText, out string breakdownText);

            string line = index1Based.ToString(CultureInfo.InvariantCulture) +
                          ".会被 " + name + " 追击 " + distText +
                          " 格后攻击，概率：" + probText + breakdownText;

            if (!string.IsNullOrEmpty(entry.SkillProvenanceNote))
            {
                line += "（" + entry.SkillProvenanceNote + "）";
            }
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
            string name = !string.IsNullOrEmpty(cond.MonsterName) ? cond.MonsterName : "未知怪物";
            string koWho = !string.IsNullOrEmpty(cond.BlockingTeammatesLabel) ? cond.BlockingTeammatesLabel : "前序队友";
            AppendDistanceSpec(cond.DistanceSteps, cond.DistanceBreakdowns, out string distText, out string breakdownText);
            string provNote = !string.IsNullOrEmpty(cond.SkillProvenanceNote)
                ? ("（" + cond.SkillProvenanceNote + "）")
                : string.Empty;
            string stackNote = cond.HasEarlierStackedDefender ? "（需怪物未被同格前序队友反杀）" : string.Empty;
            bool isSkillOrStateCondition =
                koWho.Contains("技能") || koWho.Contains("待确认") || koWho.Contains("触发") || koWho.Contains("血量") || koWho.Contains("增益") || koWho.Contains("加速") || koWho.Contains("传送");
            string prefix = isSkillOrStateCondition
                ? "*若" + koWho + "，可能被 "
                : "*若" + koWho + "阵亡，可能被 ";

            return prefix + name + " 追击 " + distText +
                   " 格后攻击，概率：" +
                   FormatProbabilityPercent2(cond.AttackProbability, cond.HasPositiveSupport, cond.IsExactCertain) +
                   breakdownText + provNote + stackNote;
        }

        public static string FormatCandidateKindTag(LandingCandidateKind kind)
        {
            switch (kind)
            {
                case LandingCandidateKind.OptionalFillingStation:
                    return "保障点";
                case LandingCandidateKind.OptionalOwnBorn:
                    return "起始点";
                case LandingCandidateKind.ForcedRoadblock:
                    return "路障";
                case LandingCandidateKind.ForcedReinforcedRoadblock:
                    return "强化路障";
                case LandingCandidateKind.ForcedGourdDrink:
                    return "葫芦饮";
                case LandingCandidateKind.ForcedImmortalBrew:
                    return "仙酿";
                case LandingCandidateKind.CurrentStopPrompt:
                    return "当前停留";
                default:
                    return string.Empty;
            }
        }

        public static string FormatDirectDamageLine(LandingDirectDamageEntry dd)
        {
            if (dd == null) return string.Empty;
            string name = !string.IsNullOrEmpty(dd.MonsterName) ? dd.MonsterName : "怪物";
            // R3-M1: When upper bound is unresolved (e.g. Firecracker without live ATK), NEVER print the display hint as a ceiling!
            string dmgStr = dd.HasUnresolvedUpperBound
                ? dd.MinDamage.ToString(CultureInfo.InvariantCulture) + "~?伤"
                : (dd.MinDamage == dd.MaxDamage
                    ? dd.MinDamage.ToString(CultureInfo.InvariantCulture) + "伤"
                    : dd.MinDamage.ToString(CultureInfo.InvariantCulture) + "~" + dd.MaxDamage.ToString(CultureInfo.InvariantCulture) + "伤");
            string verb = dd.IsPassThrough ? "经过直伤 " : "技能直伤 ";
            string probStr = dd.IsPassThrough && dd.HitProbability < 1.0 - 1e-12
                ? (" " + FormatProbabilityPercent2(dd.HitProbability, hasPositiveSupport: dd.HitProbability > 0.0, isExactCertain: dd.IsCertain))
                : string.Empty;
            string uncTag = dd.IsUncertain ? "（可能）" : string.Empty;
            string condStr = !string.IsNullOrEmpty(dd.ConditionNote) ? ("（" + dd.ConditionNote + "）") : string.Empty;
            return "!" + name + " " + verb + dmgStr + probStr + uncTag + condStr;
        }

        private static string FormatDirectDamageSummaryLine(LandingTileThreatSummary summary)
        {
            if (summary == null || !summary.HasAnyDirectDamage) return string.Empty;
            int nonCraneCount = 0;
            bool anyUnresolvedUpper = false;
            for (int i = 0; i < summary.DirectDamageEntries.Count; i++)
            {
                var de = summary.DirectDamageEntries[i];
                if (de.HeroId != MonsterDiceModel.HeroIdCrane_1045) nonCraneCount++;
                if (de.HasUnresolvedUpperBound) anyUnresolvedUpper = true;
            }
            if (nonCraneCount == 0 && !string.IsNullOrEmpty(summary.CraneTeleportNote)) return string.Empty;
            string dmgStr = anyUnresolvedUpper
                ? summary.TotalDirectDamageMin.ToString(CultureInfo.InvariantCulture) + "~?点"
                : (summary.TotalDirectDamageMin == summary.TotalDirectDamageMax
                    ? summary.TotalDirectDamageMin.ToString(CultureInfo.InvariantCulture) + "点"
                    : summary.TotalDirectDamageMin.ToString(CultureInfo.InvariantCulture) + "~" + summary.TotalDirectDamageMax.ToString(CultureInfo.InvariantCulture) + "点");
            string lethalStr = summary.DirectDamageLethalCertain
                ? "（致死!）"
                : (summary.DirectDamageLethalRisk ? "（可能致死!）" : string.Empty);
            return "技能直伤合计：" + dmgStr + lethalStr;
        }

        private static List<string> GetDirectDamageDisplayLines(LandingTileThreatSummary summary)
        {
            var ddLines = new List<string>();
            if (summary == null) return ddLines;
            for (int i = 0; i < summary.DirectDamageEntries.Count; i++)
            {
                var dd = summary.DirectDamageEntries[i];
                if (dd.HeroId == MonsterDiceModel.HeroIdCrane_1045 && !string.IsNullOrEmpty(summary.CraneTeleportNote))
                    continue;
                ddLines.Add(FormatDirectDamageLine(dd));
            }
            return ddLines;
        }

        private static bool ShouldShowDirectDamageSummaryLine(LandingTileThreatSummary summary, int visibleDirectDamageLineCount, out string summaryLine)
        {
            summaryLine = FormatDirectDamageSummaryLine(summary);
            return !string.IsNullOrEmpty(summaryLine) &&
                   (visibleDirectDamageLineCount >= 2 || summary.DirectDamageLethalRisk || summary.DirectDamageLethalCertain);
        }

        public static List<string> GetAllThreatLines(LandingTileThreatSummary summary)
        {
            var lines = new List<string>();
            if (summary == null) return lines;
            var ddLines = GetDirectDamageDisplayLines(summary);
            for (int i = 0; i < ddLines.Count; i++)
            {
                lines.Add(ddLines[i]);
            }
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

        public static string FormatCandidateHeader(LandingTileThreatSummary summary)
        {
            if (summary == null) return string.Empty;
            var sb = new StringBuilder(24);
            if (summary.IsTeammateActor)
            {
                string label = !string.IsNullOrEmpty(summary.ActorDisplayLabel) ? summary.ActorDisplayLabel : "队友";
                sb.Append("【队友 ").Append(label).Append('】');
            }
            string kindTag = FormatCandidateKindTag(summary.CandidateKind);
            if (!string.IsNullOrEmpty(kindTag))
            {
                sb.Append('【').Append(kindTag).Append('】');
            }
            return sb.ToString();
        }

        public static string FormatCardText(LandingTileThreatSummary summary, int maxDisplayEntries = DefaultMaxDisplayEntries)
        {
            if (summary == null) return "安全";
            string header = FormatCandidateHeader(summary);
            if (summary.IsSafe)
            {
                string safeText = summary.IsConditionalOnCurrentStatus && !string.IsNullOrEmpty(summary.QualificationNote)
                    ? ("安全（" + summary.QualificationNote + "）")
                    : "安全";
                return string.IsNullOrEmpty(header) ? safeText : (header + "\n" + safeText);
            }

            var sb = new StringBuilder(160);
            bool hasLines = false;
            if (!string.IsNullOrEmpty(header))
            {
                sb.Append(header);
                hasLines = true;
            }

            if (!string.IsNullOrEmpty(summary.CraneTeleportNote))
            {
                if (hasLines) sb.Append('\n');
                sb.Append('!').Append(summary.CraneTeleportNote);
                hasLines = true;
            }

            // V13-R1-L2: Apply maxDisplayEntries to the exact same unified detail list used by FormatCardPage
            // (direct-damage + movement + conditional rows together), keeping lethal/total summary footers separate!
            var ddLines = GetDirectDamageDisplayLines(summary);
            var allDetailLines = GetAllThreatLines(summary);
            int totalDetailCount = allDetailLines.Count;
            int shownDetails = maxDisplayEntries <= 0 ? totalDetailCount : Math.Min(maxDisplayEntries, totalDetailCount);
            for (int i = 0; i < shownDetails; i++)
            {
                if (hasLines) sb.Append('\n');
                sb.Append(allDetailLines[i]);
                hasLines = true;
            }
            if (totalDetailCount > shownDetails)
            {
                sb.Append("\n...另有 ")
                  .Append((totalDetailCount - shownDetails).ToString(CultureInfo.InvariantCulture))
                  .Append(" 项威胁（共 ")
                  .Append(totalDetailCount.ToString(CultureInfo.InvariantCulture))
                  .Append(" 项）");
                hasLines = true;
            }

            if (ShouldShowDirectDamageSummaryLine(summary, ddLines.Count, out string ddSumLine))
            {
                if (hasLines) sb.Append('\n');
                sb.Append(ddSumLine);
                hasLines = true;
            }
            if (summary.Entries.Count >= 2)
            {
                sb.Append('\n').Append(FormatCombinedSummaryLine(summary));
                hasLines = true;
            }

            if (summary.HasEarlierStackedDefender)
            {
                if (hasLines) sb.Append('\n');
                sb.Append("*同格含前序队友（按前序队友未反杀怪物计）");
                hasLines = true;
            }

            if (summary.HasReachableUnplacedCombatant)
            {
                if (hasLines) sb.Append('\n');
                sb.Append(FormatReachableUnplacedCombatantLine(summary));
                hasLines = true;
            }

            if (summary.HasUnresolvedThreats && (!summary.HasReachableUnplacedCombatant || summary.HasOtherUnresolvedThreats))
            {
                if (hasLines) sb.Append('\n');
                sb.Append(summary.Entries.Count == 0 && summary.ConditionalThreats.Count == 0 &&
                          string.IsNullOrEmpty(summary.CraneTeleportNote) && !summary.HasAnyDirectDamage &&
                          !summary.HasReachableUnplacedCombatant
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
            var ddLines = GetDirectDamageDisplayLines(summary);
            var allLines = GetAllThreatLines(summary);
            int size = Math.Max(1, pageSize);
            totalPages = allLines.Count == 0 ? 1 : ((allLines.Count + size - 1) / size);
            int clampedPage = Math.Max(0, Math.Min(totalPages - 1, pageIndex));

            if (allLines.Count == 0) return FormatCardText(summary, maxDisplayEntries: 0);

            int start = clampedPage * size;
            int end = Math.Min(allLines.Count, start + size);
            var sb = new StringBuilder(160);
            bool hasLines = false;
            string header = FormatCandidateHeader(summary);
            if (!string.IsNullOrEmpty(header))
            {
                sb.Append(header);
                hasLines = true;
            }
            if (summary != null && !string.IsNullOrEmpty(summary.CraneTeleportNote))
            {
                if (hasLines) sb.Append('\n');
                sb.Append('!').Append(summary.CraneTeleportNote);
                hasLines = true;
            }
            for (int i = start; i < end; i++)
            {
                if (hasLines) sb.Append('\n');
                sb.Append(allLines[i]);
                hasLines = true;
            }
            if (totalPages > 1)
            {
                sb.Append("\n第 ")
                  .Append((clampedPage + 1).ToString(CultureInfo.InvariantCulture))
                  .Append('/')
                  .Append(totalPages.ToString(CultureInfo.InvariantCulture))
                  .Append(" 页");
            }
            // V13-R1-L2: Preserve combined direct-damage total/lethality footer in paginated cards too!
            if (ShouldShowDirectDamageSummaryLine(summary, ddLines.Count, out string ddSumLine))
            {
                sb.Append('\n').Append(ddSumLine);
            }
            if (summary.Entries.Count >= 2)
            {
                sb.Append('\n').Append(FormatCombinedSummaryLine(summary));
            }
            if (summary.HasEarlierStackedDefender)
            {
                sb.Append("\n*同格含前序队友（按前序队友未反杀怪物计）");
            }
            if (summary.HasReachableUnplacedCombatant)
            {
                sb.Append('\n').Append(FormatReachableUnplacedCombatantLine(summary));
            }
            if (summary.HasUnresolvedThreats && (!summary.HasReachableUnplacedCombatant || summary.HasOtherUnresolvedThreats))
            {
                sb.Append("\n*存在未就绪或超程怪物，结果待确认");
            }
            if (summary.IsConditionalOnCurrentStatus && !string.IsNullOrEmpty(summary.QualificationNote))
            {
                sb.Append("\n*").Append(summary.QualificationNote);
            }
            return sb.ToString();
        }

        private static string FormatReachableUnplacedCombatantLine(LandingTileThreatSummary summary)
        {
            string who = !string.IsNullOrEmpty(summary.ReachableUnplacedCombatantLabel)
                ? summary.ReachableUnplacedCombatantLabel
                : "未落位怪物";
            if (summary.Entries.Count > 0)
            {
                return "!未落位可能遇战：" + who + "（位置未知，以上百分比仅含已落位怪物，实际遇战概率待确认/可能更高）";
            }
            return "!未落位可能遇战：" + who + "（位置未知，遇战概率待确认）";
        }

        private static string FormatCombinedSummaryLine(LandingTileThreatSummary summary)
        {
            string scopePrefix = summary.HasReachableUnplacedCombatant ? "已落位综合受击概率：" : "综合受击概率：";
            // D6-L1: When EVERY reachable history guarantees >= 1 hit, preserve exact 100.00% and suppress
            // reduction wording (never rendering "前序队友阵亡最低降至>99.99%" on an unconditional 100% tile!).
            if (summary.IsAnyAttackExactCertain)
            {
                return scopePrefix + FormatProbabilityPercent2(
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
                return (summary.HasReachableUnplacedCombatant ? "当前全员存活已落位综合受击：" : "当前全员存活综合受击：") +
                       allAliveText + "（前序队友阵亡最低降至" + minText + "）";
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
                return scopePrefix + minText + "~" + maxText;
            }
            return scopePrefix + FormatProbabilityPercent2(
                summary.AnyAttackProbability,
                summary.HasAnyPositiveSupport,
                summary.IsAnyAttackExactCertain);
        }

        private static LandingTileThreatSummary WithFormattedCard(LandingTileThreatSummary s, int maxDisplayEntries)
        {
            string formatted = FormatCardText(s, maxDisplayEntries);
            string full = (maxDisplayEntries <= 0 || GetAllThreatLines(s).Count <= maxDisplayEntries)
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
                s.BaselineAnyAttackIsExactCertain,
                s.CandidateKind,
                s.IsTeammateActor,
                s.ActorDisplayLabel,
                s.WillBeTeleportedByCrane,
                s.CraneTeleportUncertain,
                s.CraneTeleportLethalRisk,
                s.CraneTeleportNote,
                s.CraneTeleportLethalCertain,
                s.DirectDamageEntries,
                s.TotalDirectDamageMin,
                s.TotalDirectDamageMax,
                s.HasAnyDirectDamage,
                s.HasCertainDirectDamage,
                s.HasUncertainDirectDamage,
                s.DirectDamageLethalRisk,
                s.DirectDamageLethalCertain)
            {
                CraneJointMinDamage = s.CraneJointMinDamage,
                CraneJointMaxDamage = s.CraneJointMaxDamage,
                CraneJointCasterLabel = s.CraneJointCasterLabel,
                HasReachableUnplacedCombatant = s.HasReachableUnplacedCombatant,
                ReachableUnplacedCombatantLabel = s.ReachableUnplacedCombatantLabel,
                HasOtherUnresolvedThreats = s.HasOtherUnresolvedThreats
            };
        }

        /// <summary>Binary-compatible v1.1.6 forwarding overload (R1-L5).</summary>
        public static string ComputeInputSignature(
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            IReadOnlyList<int> candidateLandIds,
            int layoutGen,
            int maxDisplayEntries,
            bool threatRosterIncomplete)
        {
            return ComputeInputSignature(
                monsters, players, localPlayerId, candidateLandIds, layoutGen,
                maxDisplayEntries, threatRosterIncomplete, context: null);
        }

        /// <summary>
        /// Computes a canonical cache key covering every semantic input read by <see cref="EvaluateCandidates"/>,
        /// intentionally hashing irrelevant non-Phoenix positive HP deltas strictly as liveness (alive vs dead)
        /// while preserving Phoenix HP/MaxHp, cooldowns, buff presence/completeness, difficulty, spawn tiles,
        /// and actor/stop metadata (Structural Opt #2, Codex #7).
        /// </summary>
        public static string ComputeInputSignature(
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            IReadOnlyList<int> candidateLandIds,
            int layoutGen,
            int maxDisplayEntries = DefaultMaxDisplayEntries,
            bool threatRosterIncomplete = false,
            LandingEvaluationContext context = null)
        {
            var sb = new StringBuilder(384);
            int difficulty = context != null ? context.Difficulty : -1;
            int mapId = context != null ? context.MapId : -1;
            bool isTeammate = context != null && context.IsTeammateActor;
            string actorLabel = context != null ? (context.ActorDisplayLabel ?? string.Empty) : string.Empty;
            var specs = ResolveCandidateSpecs(candidateLandIds, context);

            sb.Append(layoutGen).Append('|')
              .Append(localPlayerId).Append('|')
              .Append(maxDisplayEntries).Append('|')
              .Append(threatRosterIncomplete ? '1' : '0').Append('|')
              .Append(difficulty).Append('|')
              .Append(mapId).Append('|')
              .Append(isTeammate ? '1' : '0').Append('|')
              .Append(actorLabel.Length).Append(':').Append(actorLabel).Append('|');

            for (int i = 0; i < specs.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(specs[i].LandId).Append(':').Append((int)specs[i].Kind);
            }
            if (context != null && context.TileStops != null && context.TileStops.Count > 0)
            {
                var bornIds = new List<int>();
                foreach (var kv in context.TileStops)
                {
                    if ((kv.Value & TileStopFlags.BornTile) != 0) bornIds.Add(kv.Key);
                }
                if (bornIds.Count > 0)
                {
                    bornIds.Sort();
                    sb.Append("|B:");
                    for (int i = 0; i < bornIds.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        sb.Append(bornIds[i]);
                    }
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
                      .Append(p.BornLandId).Append(':')
                      .Append(p.HasHp ? '1' : '0').Append(':')
                      .Append(p.HasHp ? p.Hp : -1).Append(':')
                      .Append(p.MaxHp).Append(':')
                      .Append(p.HasHandCardCount ? p.HandCardCount : -1).Append(':')
                      .Append(p.IgnoresRoadblocks ? '1' : '0')
                      .Append(p.HasCompleteBuffInventory ? '1' : '0')
                      .Append(p.HasSkillDamageInvuln ? '1' : '0')
                      .Append(p.HasSkillDamageMinusOne ? '1' : '0')
                      .Append(p.HasSkillDamageMinusOneConditional ? '1' : '0')
                      .Append(p.HasSkillDamageVuln ? '1' : '0')
                      .Append(p.HasTrueCulpritMark ? '1' : '0')
                      .Append(p.HasMapDamageMinusTwo ? '1' : '0')
                      .Append(p.HasWhetstoneBuff ? '1' : '0')
                      .Append(p.HasWhetstoneActiveBuff ? '1' : '0')
                      .Append(p.HasNancyFirewallBuff ? '1' : '0')
                      .Append(p.HasNancyPvePassiveBuff ? '1' : '0')
                      .Append(p.HasGawuAttentionMark ? '1' : '0')
                      .Append(p.HasRemoldMark ? '1' : '0')
                      .Append(p.HasModityNum ? '1' : '0')
                      .Append(':').Append(p.HeroId)
                      .Append(':').Append(p.SkillDamageVulnStacks)
                      .Append(':').Append(p.SkillDamageExtraFlatReduction)
                      .Append(p.HasPartner306ReduceBuff ? '1' : '0')
                      .Append(p.IsAlive ? '1' : '0')
                      .Append(p.IsConfirmedAbsent ? '1' : '0')
                      .Append(p.IsTargetable ? '1' : '0')
                      .Append(p.IsSkillTargetable ? '1' : '0')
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
                      .Append((int)m.DiceMode).Append(':').Append(m.ExtraAddMovePoint).Append(':').Append(m.ExtraMinusMovePoint).Append(':')
                      .Append(m.HasSwallowHasteBuff ? '1' : '0')
                      .Append(m.HasLonelyHasteBuff ? '1' : '0')
                      .Append(m.HasLonelyHasteKnown ? '1' : '0')
                      .Append(m.HasCompleteBuffInventory ? '1' : '0')
                      .Append(m.ActiveSkillCooldownKnown ? '1' : '0').Append(':')
                      .Append(m.ActiveSkillCooldownRemaining).Append(':')
                      .Append(m.HasLiveAttack ? '1' : '0').Append(':')
                      .Append(m.LiveAttack).Append(':')
                      .Append(m.Has1071HighDiffPassive ? '1' : '0')
                      .Append(m.ActiveSkillDisabledThisRound ? '1' : '0').Append(':');
                    if (m.HeroId == MonsterDiceModel.HeroIdPhoenix_1053 || m.HeroId == MonsterDiceModel.HeroIdGawuKid_1071)
                    {
                        sb.Append(m.HasHp ? '1' : '0').Append(':').Append(m.Hp).Append(':').Append(m.MaxHp).Append(':');
                    }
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
