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
            return EvaluateCandidatesInternal(
                board, monsters, players, localPlayerId, candidateLandIds,
                maxDisplayEntries, threatRosterIncomplete, context, existingSession: null);
        }

        internal static EvalSessionCache CreateEvalSession(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            LandingEvaluationContext context)
        {
            if (board == null || players == null || localPlayerId == 0) return null;
            int difficulty = context != null ? context.Difficulty : -1;
            var eligibleMonsters = CollectEligibleUpcomingMonsters(
                board, monsters, difficulty, out bool hasConflictingDups, out bool hasUnresolvedFields, out _);
            return new EvalSessionCache(board, eligibleMonsters, players, localPlayerId, hasConflictingDups, hasUnresolvedFields);
        }

        internal static List<LandingTileThreatSummary> EvaluateCandidatesInternal(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            IReadOnlyList<int> candidateLandIds,
            int maxDisplayEntries,
            bool threatRosterIncomplete,
            LandingEvaluationContext context,
            EvalSessionCache existingSession)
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
            bool suppressLandingEffects = context != null && context.SuppressLandingTileEffects;
            bool preserveRosterIncompleteness = context != null && context.PreserveRosterIncompleteness;

            EvalSessionCache session;
            if (existingSession != null && ReferenceEquals(existingSession.Board, board) && existingSession.LocalPlayerId == localPlayerId)
            {
                session = existingSession;
            }
            else
            {
                var collected = CollectEligibleUpcomingMonsters(
                    board, monsters, difficulty, out bool hasConflictingDups, out bool hasUnresolvedFields, out _);
                session = new EvalSessionCache(board, collected, players, localPlayerId, hasConflictingDups, hasUnresolvedFields);
            }
            var eligibleMonsters = session.EligibleMonsters;
            // v1.4.0: Ignore off-board unplaced monsters and roster-incompleteness warning noise on landing cards.
            bool missingMonstersPossible = false;
            bool unresolvedRoster = false;
            bool hasUnplacedPossibleCrane = false;
            bool downgradeSafeToUncertain = preserveRosterIncompleteness &&
                (threatRosterIncomplete || session.HasConflictingDuplicates || session.HasUnresolvedMonsterFields);
            var tileStops = context != null ? context.TileStops : null;
            var tileLandTypes = context != null ? context.TileLandTypes : null;
            var tileBrewHealTotals = context != null ? context.TileBrewHealTotals : null;
            var seenCandidates = new HashSet<int>();
            var prevSession = s_activeEvalSession;
            s_activeEvalSession = session;
            try
            {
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
                        mapId,
                        tileBrewHealTotals,
                        tileLandTypes,
                        overrideBrewHeal: suppressLandingEffects ? 0 : (int?)null,
                        suppressLandTypeEffects: suppressLandingEffects);
                    if (downgradeSafeToUncertain)
                    {
                        summary = summary.WithUnresolvedQualification(
                            maxDisplayEntries,
                            summary.Severity == LandingThreatSeverity.Safe
                                ? "待定（怪物快照未完整）"
                                : "仅含已知状态，实际风险待确认");
                    }
                    else if (preserveRosterIncompleteness && !summary.HasUnresolvedThreats)
                    {
                        string altReason = DetectPursuitAlternativeUncertainty(
                            board, eligibleMonsters, players, localPlayerIdx, localPlayerId, spec,
                            summary, maxDisplayEntries, difficulty, isTeammateActor, actorLabel,
                            tileStops, mapId, tileBrewHealTotals, tileLandTypes, suppressLandingEffects);
                        if (!string.IsNullOrEmpty(altReason))
                        {
                            summary = summary.WithUnresolvedQualification(maxDisplayEntries, altReason);
                        }
                    }
                    results.Add(summary);
                }
            }
            finally
            {
                s_activeEvalSession = prevSession;
            }

            return results;
        }

        internal static bool IsStrictlyHigherCandidateThreat(LandingTileThreatSummary alt, LandingTileThreatSummary baseline)
        {
            if (alt == null) return false;
            if (baseline == null) return true;
            if (LandingTileThreatSummary.SeverityRank(alt.Severity) > LandingTileThreatSummary.SeverityRank(baseline.Severity))
                return true;
            if (alt.AnyAttackProbability > baseline.AnyAttackProbability + 1e-9 ||
                alt.ExpectedAttackCount > baseline.ExpectedAttackCount + 1e-9)
                return true;
            if (alt.HasAnyPositiveSupport && !baseline.HasAnyPositiveSupport)
                return true;
            if (alt.HasAnyDirectDamage && !baseline.HasAnyDirectDamage)
                return true;
            if (alt.TotalDirectDamageMax > baseline.TotalDirectDamageMax)
                return true;
            if (alt.WillBeTeleportedByCrane && !baseline.WillBeTeleportedByCrane)
                return true;
            if (alt.CraneTeleportUncertain && !baseline.CraneTeleportUncertain && !baseline.WillBeTeleportedByCrane)
                return true;
            return false;
        }

        private static bool HasValidFrontNeighbor(BoardGraph board, int curLandId, int[] frontNodeIds)
        {
            if (frontNodeIds == null || frontNodeIds.Length == 0) return false;
            for (int i = 0; i < frontNodeIds.Length; i++)
            {
                if (board.IsValidNeighbor(curLandId, frontNodeIds[i]))
                    return true;
            }
            return false;
        }

        private static List<EligibleMonsterEval> CloneEligibleListWithOverride(
            List<EligibleMonsterEval> src, int index, MonsterState replacement)
        {
            var copy = new List<EligibleMonsterEval>(src.Count);
            for (int i = 0; i < src.Count; i++)
            {
                if (i == index)
                {
                    var orig = src[i];
                    copy.Add(new EligibleMonsterEval(replacement, MonsterDiceModel.GetDistribution(replacement), orig.DisplayName, orig.CanInitiateCombat)
                        .WithSourceIndex(i));
                }
                else
                {
                    copy.Add(src[i]);
                }
            }
            return copy;
        }

        private static List<TrackedPlayer> ClonePlayersList(IReadOnlyList<TrackedPlayer> src)
        {
            var copy = new List<TrackedPlayer>(src.Count);
            for (int i = 0; i < src.Count; i++)
                copy.Add(src[i] != null ? src[i].Clone() : null);
            return copy;
        }

        private static string DetectPursuitAlternativeUncertainty(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            IReadOnlyList<TrackedPlayer> players,
            int localPlayerIdx,
            long localPlayerId,
            LandingCandidateSpec spec,
            LandingTileThreatSummary baseline,
            int maxDisplayEntries,
            int difficulty,
            bool isTeammateActor,
            string actorLabel,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            int mapId,
            IReadOnlyDictionary<int, int> tileBrewHealTotals,
            IReadOnlyDictionary<int, int> tileLandTypes,
            bool suppressLandingEffects)
        {
            if (eligibleMonsters == null || eligibleMonsters.Count == 0 || players == null || localPlayerIdx < 0 || localPlayerIdx >= players.Count)
                return null;

            bool HasUnreadableFacing(EligibleMonsterEval item)
            {
                var m = item.EvalState;
                return HasRouteDependentThreat(m.HeroId, item.CanInitiateCombat) &&
                    !board.IsValidNeighbor(m.CurrentLandId, m.FromLandId) &&
                    !HasValidFrontNeighbor(board, m.CurrentLandId, m.FrontNodeIds) &&
                    board.GetValidNeighbors(m.CurrentLandId).Count >= 2;
            }

            bool hasUnknownCdSkill = false;
            bool hasUnknownPhoenixHp = false;
            bool has1018 = false;
            bool has1047 = false;
            bool hasCrimeRestricted = false;
            bool hasUnreadableFacing = false;
            for (int i = 0; i < eligibleMonsters.Count; i++)
            {
                var m = eligibleMonsters[i].EvalState;
                if (!m.ActiveSkillCooldownKnown && m.ActiveSkillCooldownRemaining <= 0)
                {
                    if ((m.HeroId == MonsterDiceModel.HeroIdCrane_1045 && (difficulty < 0 || difficulty >= MonsterDiceModel.CraneTeleportMinDifficulty)) ||
                        (m.HeroId == MonsterDiceModel.HeroIdSwallow_1043 && difficulty != 0) ||
                        (m.HeroId == MonsterDiceModel.HeroIdJellyArchmage_1078 &&
                         (m.EnhancedMagic1078Stacks >= MonsterDiceModel.TierMagicExileMinStacks || !m.HasCompleteBuffInventory)))
                        hasUnknownCdSkill = true;
                }
                if (m.HeroId == MonsterDiceModel.HeroIdPhoenix_1053 && (!m.HasHp || m.Hp <= 0 || m.MaxHp <= 0) && !(m.HasHp && m.Hp == 1))
                    hasUnknownPhoenixHp = true;
                if (m.ChasesProblemStudent ||
                    m.HeroId == MonsterDiceModel.HeroIdSecurityOfficer_1018 ||
                    m.HeroId == MonsterDiceModel.HeroIdJellyDuelist_1077)
                    has1018 = true;
                if (m.ChasesMandarinDuckMark || m.HeroId == 1047) has1047 = true;
                if (m.RequiresCrimeTarget) hasCrimeRestricted = true;
                if (HasUnreadableFacing(eligibleMonsters[i])) hasUnreadableFacing = true;
            }

            var localP = players[localPlayerIdx];
            // Missing Float or Iron Maiden can keep a teammate from blocking even
            // when a duel or Martial Law would remove their observed stealth.
            bool CouldLoseBlock(TrackedPlayer player) =>
                !player.HasCompleteBuffInventory && (player.CanBeAttacked ||
                    (has1018 && LandingDirectDamageSimulator.HasBreakableStealth(player) &&
                     !LandingDirectDamageSimulator.IsPermanentlyUnattackableInMovement(player)));

            void AssumeMovementImmunity(TrackedPlayer player)
            {
                player.CanBeAttacked = false;
                player.HasUnbreakableMovementImmunity = true;
            }

            bool hasIncompleteTeammateBlocker = false;
            bool hasUnmarkedIncomplete1018 = has1018 && localP != null && !localP.HasProblemStudentMark && !localP.HasCompleteBuffInventory;
            bool hasUnmarkedIncomplete1047 = has1047 && localP != null && !localP.HasMandarinDuckMark && !localP.HasCompleteBuffInventory;
            var unknownCrime = new List<int>();
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p == null || !p.IsAlive || (p.HasHp && p.Hp <= 0) || p.IsConfirmedAbsent || p.IsPresenceQuarantined) continue;
                if (hasCrimeRestricted && p.CrimeNum <= 0 && (!p.HasCrimeNum || !p.HasCompleteBuffInventory))
                    unknownCrime.Add(i);
                if (i == localPlayerIdx) continue;
                if (CouldLoseBlock(p)) hasIncompleteTeammateBlocker = true;
                if (has1018 && !p.HasProblemStudentMark && !p.HasCompleteBuffInventory) hasUnmarkedIncomplete1018 = true;
                if (has1047 && !p.HasMandarinDuckMark && !p.HasCompleteBuffInventory) hasUnmarkedIncomplete1047 = true;
            }

            if (!hasUnknownCdSkill && !hasUnknownPhoenixHp && !hasIncompleteTeammateBlocker &&
                !hasUnmarkedIncomplete1018 && !hasUnmarkedIncomplete1047 && unknownCrime.Count == 0 && !hasUnreadableFacing)
            {
                return null;
            }

            bool RaisesThreat(List<EligibleMonsterEval> altMonsters, IReadOnlyList<TrackedPlayer> altPlayers)
            {
                var saved = s_activeEvalSession;
                s_activeEvalSession = null;
                try
                {
                    var alt = EvaluateSingleCandidateInternal(
                        board, altMonsters, altPlayers, localPlayerIdx, localPlayerId, spec,
                        maxDisplayEntries, unresolvedRoster: false, missingMonstersPossible: false,
                        hasUnplacedPossibleCrane: false, difficulty, isTeammateActor, actorLabel,
                        tileStops, mapId, tileBrewHealTotals, tileLandTypes,
                        overrideBrewHeal: suppressLandingEffects ? 0 : (int?)null,
                        suppressLandTypeEffects: suppressLandingEffects);
                    return IsStrictlyHigherCandidateThreat(alt, baseline);
                }
                finally
                {
                    s_activeEvalSession = saved;
                }
            }

            int factorCount = 0;
            // R6-2: Unknown Crane (1045) / Swallow (1043) cooldown — test no-cast branch (CD > 0).
            if (hasUnknownCdSkill)
            {
                factorCount++;
                List<EligibleMonsterEval> allOff = null;
                for (int i = 0; i < eligibleMonsters.Count; i++)
                {
                    var m = eligibleMonsters[i].EvalState;
                    bool isCand = !m.ActiveSkillCooldownKnown && m.ActiveSkillCooldownRemaining <= 0 &&
                        ((m.HeroId == MonsterDiceModel.HeroIdCrane_1045 && (difficulty < 0 || difficulty >= MonsterDiceModel.CraneTeleportMinDifficulty)) ||
                         (m.HeroId == MonsterDiceModel.HeroIdSwallow_1043 && difficulty != 0) ||
                         (m.HeroId == MonsterDiceModel.HeroIdJellyArchmage_1078 &&
                          (m.EnhancedMagic1078Stacks >= MonsterDiceModel.TierMagicExileMinStacks || !m.HasCompleteBuffInventory)));
                    if (!isCand) continue;
                    var altM = CloneForUpcomingTurn(m, eligibleMonsters[i].DisplayName, eligibleMonsters[i].CanInitiateCombat);
                    altM.ActiveSkillCooldownKnown = true;
                    altM.ActiveSkillCooldownRemaining = 2;
                    if (RaisesThreat(CloneEligibleListWithOverride(eligibleMonsters, i, altM), players))
                        return "待定（怪物技能冷却未知，未施法分支可能提高风险）";
                    allOff ??= new List<EligibleMonsterEval>(eligibleMonsters);
                    allOff[i] = new EligibleMonsterEval(altM, MonsterDiceModel.GetDistribution(altM), eligibleMonsters[i].DisplayName, eligibleMonsters[i].CanInitiateCombat)
                        .WithSourceIndex(i);
                }
                if (allOff != null && RaisesThreat(allOff, players))
                    return "待定（怪物技能冷却未知，未施法分支可能提高风险）";
            }

            // R6-4: Unknown Phoenix (1053) HP — test crossing-half-HP (+2 move) branch.
            if (hasUnknownPhoenixHp)
            {
                factorCount++;
                var altList = new List<EligibleMonsterEval>(eligibleMonsters);
                for (int i = 0; i < eligibleMonsters.Count; i++)
                {
                    var m = eligibleMonsters[i].EvalState;
                    if (m.HeroId != MonsterDiceModel.HeroIdPhoenix_1053 ||
                        (m.HasHp && m.Hp > 0 && m.MaxHp > 0) ||
                        (m.HasHp && m.Hp == 1)) continue;
                    var altM = CloneForUpcomingTurn(m, eligibleMonsters[i].DisplayName, eligibleMonsters[i].CanInitiateCombat);
                    altM.HasHp = true;
                    altM.MaxHp = 10;
                    altM.Hp = 6; // 6 - ceil(6/10) = 5 <= 5 -> WillPhoenixCrossHalfHpAtTurnStart == true
                    altList[i] = new EligibleMonsterEval(altM, MonsterDiceModel.GetDistribution(altM), eligibleMonsters[i].DisplayName, eligibleMonsters[i].CanInitiateCombat)
                        .WithSourceIndex(i);
                }
                if (RaisesThreat(altList, players))
                    return "待定（失控凤凰血量未知，浴火+2移速分支可能提高风险）";
            }

            // R6-3a: Incomplete teammate buff inventory cannot certify a combat blocker (could hold stealth 1270202).
            if (hasIncompleteTeammateBlocker)
            {
                factorCount++;
                var altPlayers = ClonePlayersList(players);
                for (int i = 0; i < altPlayers.Count; i++)
                {
                    var p = altPlayers[i];
                    if (p != null && i != localPlayerIdx && p.IsAlive && CouldLoseBlock(p))
                        AssumeMovementImmunity(p);
                }
                if (RaisesThreat(eligibleMonsters, altPlayers))
                    return "待定（队友状态未完整，可能无法阻挡怪物追击）";
            }

            // R6-3b: Incomplete player buff inventory cannot certify absence of 1018/1077/1047 chase or ranged-challenge marks.
            if (hasUnmarkedIncomplete1018)
            {
                factorCount++;
                int unmarkedCount = 0;
                for (int i = 0; i < players.Count; i++)
                {
                    var p = players[i];
                    if (p == null || !p.IsAlive || p.HasProblemStudentMark || p.HasCompleteBuffInventory) continue;
                    unmarkedCount++;
                    var altPlayers = ClonePlayersList(players);
                    altPlayers[i].HasProblemStudentMark = true;
                    if (RaisesThreat(eligibleMonsters, altPlayers))
                        return "待定（玩家标记状态未完整，怪物可能转向追击）";
                }
                // Extreme 101812 Martial Law depends on the total marked count across multiple players.
                if (unmarkedCount >= 2)
                {
                    var allMarkedPlayers = ClonePlayersList(players);
                    for (int i = 0; i < allMarkedPlayers.Count; i++)
                    {
                        var p = allMarkedPlayers[i];
                        if (p != null && p.IsAlive && !p.HasProblemStudentMark && !p.HasCompleteBuffInventory)
                            p.HasProblemStudentMark = true;
                    }
                    if (RaisesThreat(eligibleMonsters, allMarkedPlayers))
                        return "待定（玩家标记状态未完整，怪物可能触发追击或戒严）";
                }
            }
            if (hasUnmarkedIncomplete1047)
            {
                factorCount++;
                for (int i = 0; i < players.Count; i++)
                {
                    var p = players[i];
                    if (p == null || !p.IsAlive || p.HasMandarinDuckMark || p.HasCompleteBuffInventory) continue;
                    var altPlayers = ClonePlayersList(players);
                    altPlayers[i].HasMandarinDuckMark = true;
                    if (RaisesThreat(eligibleMonsters, altPlayers))
                        return "待定（玩家标记状态未完整，怪物可能转向追击）";
                }
            }

            // Crime affects pursuit order as well as combat. Probe each feasible subset
            // without changing tracking or blocking eligibility.
            bool FacingRaisesThreat(List<EligibleMonsterEval> roster, IReadOnlyList<TrackedPlayer> party)
            {
                if (!hasUnreadableFacing) return false;
                for (int i = 0; i < roster.Count; i++)
                {
                    var m = roster[i].EvalState;
                    if (!HasUnreadableFacing(roster[i])) continue;
                    var neighbors = board.GetValidNeighbors(m.CurrentLandId);
                    for (int ni = 0; ni < neighbors.Count; ni++)
                    {
                        var altM = CloneForUpcomingTurn(m, roster[i].DisplayName, roster[i].CanInitiateCombat);
                        altM.FrontNodeIds = new[] { neighbors[ni] };
                        if (RaisesThreat(CloneEligibleListWithOverride(roster, i, altM), party))
                            return true;
                    }
                }
                return false;
            }

            bool CrimeRaisesThreat(List<EligibleMonsterEval> roster, IReadOnlyList<TrackedPlayer> party)
            {
                if (unknownCrime.Count > 8) return true; // Beyond the routing mask budget.
                for (int mask = 1; mask < (1 << unknownCrime.Count); mask++)
                {
                    var alt = ClonePlayersList(party);
                    for (int bit = 0; bit < unknownCrime.Count; bit++)
                    {
                        if ((mask & (1 << bit)) == 0) continue;
                        var p = alt[unknownCrime[bit]];
                        p.CrimeNum = 1;
                        p.HasCrimeNum = true;
                    }
                    if (RaisesThreat(roster, alt) || FacingRaisesThreat(roster, alt)) return true;
                }
                return false;
            }

            if (CrimeRaisesThreat(eligibleMonsters, players))
                return "待定（罪证状态未完整，受限怪物可能触发追击）";
            if (FacingRaisesThreat(eligibleMonsters, players))
                return "待定（怪物朝向未读取，其他可行方向可能提高风险）";

            // Combined worst-case check when multiple epistemic unknowns co-occur.
            if (factorCount >= 2 || (factorCount > 0 && (unknownCrime.Count > 0 || hasUnreadableFacing)))
            {
                var combMonsters = new List<EligibleMonsterEval>(eligibleMonsters);
                for (int i = 0; i < eligibleMonsters.Count; i++)
                {
                    var m = eligibleMonsters[i].EvalState;
                    bool modCd = !m.ActiveSkillCooldownKnown && m.ActiveSkillCooldownRemaining <= 0 &&
                        ((m.HeroId == MonsterDiceModel.HeroIdCrane_1045 && (difficulty < 0 || difficulty >= MonsterDiceModel.CraneTeleportMinDifficulty)) ||
                         (m.HeroId == MonsterDiceModel.HeroIdSwallow_1043 && difficulty != 0) ||
                         (m.HeroId == MonsterDiceModel.HeroIdJellyArchmage_1078 &&
                          (m.EnhancedMagic1078Stacks >= MonsterDiceModel.TierMagicExileMinStacks || !m.HasCompleteBuffInventory)));
                    bool modPh = m.HeroId == MonsterDiceModel.HeroIdPhoenix_1053 && (!m.HasHp || m.Hp <= 0 || m.MaxHp <= 0) && !(m.HasHp && m.Hp == 1);
                    if (!modCd && !modPh) continue;
                    var altM = CloneForUpcomingTurn(m, eligibleMonsters[i].DisplayName, eligibleMonsters[i].CanInitiateCombat);
                    if (modCd) { altM.ActiveSkillCooldownKnown = true; altM.ActiveSkillCooldownRemaining = 2; }
                    if (modPh) { altM.HasHp = true; altM.MaxHp = 10; altM.Hp = 6; }
                    combMonsters[i] = new EligibleMonsterEval(altM, MonsterDiceModel.GetDistribution(altM), eligibleMonsters[i].DisplayName, eligibleMonsters[i].CanInitiateCombat)
                        .WithSourceIndex(i);
                }
                var combPlayers = ClonePlayersList(players);
                for (int i = 0; i < combPlayers.Count; i++)
                {
                    var p = combPlayers[i];
                    if (p == null || !p.IsAlive) continue;
                    if (i != localPlayerIdx && CouldLoseBlock(p)) AssumeMovementImmunity(p);
                    if (has1018 && !p.HasProblemStudentMark && !p.HasCompleteBuffInventory) p.HasProblemStudentMark = true;
                }
                var clp = combPlayers[localPlayerIdx];
                if (clp != null)
                {
                    if (has1047 && !clp.HasMandarinDuckMark && !clp.HasCompleteBuffInventory) clp.HasMandarinDuckMark = true;
                }
                if (RaisesThreat(combMonsters, combPlayers) || FacingRaisesThreat(combMonsters, combPlayers) ||
                    CrimeRaisesThreat(combMonsters, combPlayers))
                    return "待定（存在多项未完整战斗状态，实际风险可能偏高）";
            }

            return null;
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
                    TileStops = context.TileStops,
                    TileLandTypes = context.TileLandTypes,
                    TileBrewHealTotals = context.TileBrewHealTotals,
                    SuppressLandingTileEffects = context.SuppressLandingTileEffects,
                    PreserveRosterIncompleteness = context.PreserveRosterIncompleteness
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
                if (!p.IsAlive || p.IsConfirmedAbsent || p.IsPresenceQuarantined || (p.HasHp && p.Hp <= 0)) return -1;
                return i;
            }
            return -1;
        }

        // Piñata deals damage along its route without initiating combat.
        private static bool HasRouteDependentThreat(int heroId, bool canInitiateCombat) =>
            canInitiateCombat || heroId == MonsterDiceModel.HeroIdPinata_1040 || heroId == MonsterDiceModel.HeroIdActingDean_1019;

        internal readonly struct EligibleMonsterEval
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
                        if (!AreSemanticallyEquivalentMonsters(prev, m, compareDisplayName: false))
                        {
                            conflictingIds.Add(id);
                            uniqueById.Remove(id);
                            hasConflictingDuplicates = true;
                        }
                        else if (string.IsNullOrEmpty(prev.DisplayName) && !string.IsNullOrEmpty(m.DisplayName))
                        {
                            uniqueById[id] = m;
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

        internal static bool CanOffBoardMonsterTriggerSkillOrPassive(MonsterState st, int difficulty)
        {
            if (st == null || st.IsDormantSleeping || st.ActiveSkillDisabledThisRound) return false;
            if (st.HeroId == MonsterDiceModel.HeroIdSwallow_1043)
                return LandingThreatSkillSimulator.ResolveSwallowCastCertainty(st, difficulty) != SkillCastCertainty.WillNotCast;
            if (st.HeroId == MonsterDiceModel.HeroIdCrane_1045)
                return LandingThreatSkillSimulator.ResolveCraneCastCertainty(st, difficulty) != SkillCastCertainty.WillNotCast;
            if (st.HeroId == MonsterDiceModel.HeroIdSecurityOfficer_1018)
            {
                return st.Has1018ExtremeMartialLawPassive ||
                       difficulty >= MonsterDiceModel.MagicAcademyExtremeDifficulty ||
                       (difficulty < 0 && !st.HasCompleteBuffInventory);
            }
            if (MonsterDiceModel.HasModeledDirectDamageAbility(st.HeroId))
                return LandingDirectDamageSimulator.ResolveDirectDamageCastCertainty(st, difficulty) != SkillCastCertainty.WillNotCast;
            return MonsterDiceModel.HasUpcomingModeledActiveSkill(st.HeroId) &&
                   (!st.ActiveSkillCooldownKnown || st.ActiveSkillCooldownRemaining <= 0);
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
            // Upcoming-turn evaluator: reject monsters currently executing, already finished this round,
            // or deferred to next round as round-closing deployments (D1-M1 + frozen-queue tail lifecycle).
            if (m.IsCurrentlyActing || m.HasActedThisRound || m.DeferredToNextRound) return;

            // v1.4.0: Off-board unplaced monsters cannot act immediately in standard play; omit them from landing forecasts.
            // R6-8: Share unresolved off-board accounting with runtime tracker for pursuit evaluation (PreserveRosterIncompleteness).
            bool hasModeledSkill = MonsterDiceModel.HasUpcomingModeledActiveSkill(m.HeroId) ||
                                   MonsterDiceModel.HasModeledDirectDamageAbility(m.HeroId);
            if (m.CurrentLandId < 0 || !board.Contains(m.CurrentLandId))
            {
                bool offBoardSkillCanTrigger = CanOffBoardMonsterTriggerSkillOrPassive(m, difficulty);
                if (m.HasUnresolvedCombatState || offBoardSkillCanTrigger)
                {
                    hasUnresolvedMonsterFields = true;
                }
                return;
            }

            // R2-H1a / R3-M1 / R6-7: Propagate unresolved combat/movement/buff/haste state on living, unacted, on-board
            // monsters BEFORE dormant/combat-capability exits (catching locked 1032 & dormant 1004), while exempting
            // permanently non-attacking, skill-less monsters (e.g. 1001 thief) from partial-buff inventory downgrades.
            bool permanentlyHarmless = !hasModeledSkill && (m.IsThief || MonsterDiceModel.IsNonMovementCombatHero(m.HeroId));
            if (m.HasUnresolvedCombatState || (!permanentlyHarmless && (!m.HasCompleteBuffInventory || !m.HasLonelyHasteKnown)))
            {
                hasUnresolvedMonsterFields = true;
            }

            if (m.IsDormantSleeping) return;
            bool canCombat = m.InitiatesMovementCombat &&
                             MonsterDiceModel.CanInitiateMovementCombat(m.HeroId, m.IsNormalAggressive, m.IsThief, m.DiceMode);
            bool canCastCrimeSkill = m.HeroId == MonsterDiceModel.HeroIdLibraryWarden_1067 &&
                                     (!m.RequiresCrimeTarget || !m.HasCompleteBuffInventory);
            bool canCastMartialLaw = m.HeroId == MonsterDiceModel.HeroIdSecurityOfficer_1018 &&
                                     (m.Has1018ExtremeMartialLawPassive ||
                                      difficulty >= MonsterDiceModel.MagicAcademyExtremeDifficulty ||
                                      (difficulty < 0 && !m.HasCompleteBuffInventory));
            if (!canCombat && !hasModeledSkill && !canCastCrimeSkill && !canCastMartialLaw) return;

            var dist = MonsterDiceModel.GetDistribution(m);
            // Keep zero-step combat monsters too because an earlier 1043 (迎宾燕) or turn-start 1048/1053 passive
            // can raise their effective max steps above 0 before they roll (Codex #5)!

            string displayName = !string.IsNullOrEmpty(m.DisplayName)
                ? m.DisplayName
                : (!string.IsNullOrEmpty(m.Name) ? m.Name : LandingThreatSkillSimulator.ResolveFallbackMonsterName(m));

            var evalState = CloneForUpcomingTurn(m, displayName, canCombat);
            list.Add(new EligibleMonsterEval(evalState, dist, displayName, canCombat));
        }

        internal static bool AreSemanticallyEquivalentMonsters(MonsterState a, MonsterState b, bool compareDisplayName = true)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            bool aAlive = !a.HasHp || a.Hp > 0;
            bool bAlive = !b.HasHp || b.Hp > 0;
            bool hpSensitive = a.HeroId == MonsterDiceModel.HeroIdPhoenix_1053 ||
                               b.HeroId == MonsterDiceModel.HeroIdPhoenix_1053 ||
                               a.HeroId == MonsterDiceModel.HeroIdGawuKid_1071 ||
                               b.HeroId == MonsterDiceModel.HeroIdGawuKid_1071 ||
                               a.HeroId == MonsterDiceModel.HeroIdSecurityOfficer_1018 ||
                               b.HeroId == MonsterDiceModel.HeroIdSecurityOfficer_1018 ||
                               a.HeroId == MonsterDiceModel.HeroIdActingDean_1019 ||
                               b.HeroId == MonsterDiceModel.HeroIdActingDean_1019 ||
                               (a.HeroId == 1068 && a.RequiresCrimeTarget) ||
                               (b.HeroId == 1068 && b.RequiresCrimeTarget);
            bool phoenixHpChanged = hpSensitive &&
                                    (a.HasHp != b.HasHp || a.Hp != b.Hp || a.MaxHp != b.MaxHp);
            string nameA = !string.IsNullOrEmpty(a.DisplayName) ? a.DisplayName : (a.Name ?? string.Empty);
            string nameB = !string.IsNullOrEmpty(b.DisplayName) ? b.DisplayName : (b.Name ?? string.Empty);
            if (phoenixHpChanged ||
                (compareDisplayName && !string.Equals(nameA, nameB, StringComparison.Ordinal)) ||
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
                a.TailAppendOrder != b.TailAppendOrder ||
                a.DeferredToNextRound != b.DeferredToNextRound ||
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
                a.EnhancedMagic1078Stacks != b.EnhancedMagic1078Stacks ||
                a.Has1018ExtremeMartialLawPassive != b.Has1018ExtremeMartialLawPassive ||
                a.Has1019ExtremeCounterPassive != b.Has1019ExtremeCounterPassive ||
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
            return MonsterActionOrder.CompareActionOrder(a.EvalState, b.EvalState);
        }

        internal static MonsterState CloneMonsterForDuelSurvivalUnlock(MonsterState src)
        {
            if (src == null) return null;
            var clone = CloneForUpcomingTurn(src, src.DisplayName ?? src.Name ?? string.Empty, src.InitiatesMovementCombat);
            if (src.HeroId == 1068 && src.RequiresCrimeTarget)
            {
                clone.RequiresCrimeTarget = false;
            }
            else if (src.HeroId == MonsterDiceModel.HeroIdPhoenix_1053)
            {
                clone.ExtraAddMovePoint += MonsterDiceModel.PhoenixLowHpMoveBonus;
                int maxHp = src.MaxHp > 1 ? src.MaxHp : 10;
                clone.HasHp = true;
                clone.MaxHp = maxHp;
                clone.Hp = Math.Max(1, maxHp / 2);
            }
            else if (src.HeroId == MonsterDiceModel.HeroIdGawuKid_1071)
            {
                int maxHp = src.MaxHp > 1 ? src.MaxHp : 10;
                clone.HasHp = true;
                clone.MaxHp = maxHp;
                clone.Hp = Math.Max(1, maxHp / 2);
            }
            else if (src.HeroId == MonsterDiceModel.HeroIdSecurityOfficer_1018 ||
                     src.HeroId == MonsterDiceModel.HeroIdActingDean_1019)
            {
                int maxHp = src.MaxHp >= 3 ? src.MaxHp : 10;
                clone.HasHp = true;
                clone.MaxHp = maxHp;
                clone.Hp = 1; // Strictly < 45% and < 50% while surviving the duel.
            }
            return clone;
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
                EnhancedMagic1078Stacks = src.EnhancedMagic1078Stacks,
                Has1018ExtremeMartialLawPassive = src.Has1018ExtremeMartialLawPassive,
                Has1019ExtremeCounterPassive = src.Has1019ExtremeCounterPassive,
                ActiveSkillDisabledThisRound = src.ActiveSkillDisabledThisRound,
                ActionWeight = src.ActionWeight,
                SpawnSequence = src.SpawnSequence,
                TailAppendOrder = src.TailAppendOrder,
                DeferredToNextRound = src.DeferredToNextRound,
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
                HasCrimeNum = p.HasCrimeNum,
                HasRawCrimeNum = p.HasRawCrimeNum,
                HasProblemStudentMark = p.HasProblemStudentMark,
                HasMandarinDuckMark = p.HasMandarinDuckMark,
                MarkNum = p.MarkNum,
                HasUnchallengeableStealth = p.HasUnchallengeableStealth,
                HasUnbreakableMovementImmunity = p.HasUnbreakableMovementImmunity,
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
            string probText;
            if (!entry.IsExactCertain &&
                (entry.MinAttackProbabilityAcrossReachableStates < entry.AttackProbability - 1e-12 ||
                 entry.BaselineIsExactCertain))
            {
                string minStr = FormatProbabilityPercent2(
                    entry.MinAttackProbabilityAcrossReachableStates,
                    entry.MinAcrossReachableHasPositiveSupport,
                    entry.MinAcrossReachableIsExactCertain);
                string maxStr = FormatProbabilityPercent2(
                    entry.AttackProbability,
                    entry.HasPositiveSupport,
                    entry.BaselineIsExactCertain);
                probText = string.Equals(minStr, maxStr, StringComparison.Ordinal) ? maxStr : (minStr + "~" + maxStr);
            }
            else
            {
                probText = FormatProbabilityPercent2(
                    entry.AttackProbability,
                    entry.HasPositiveSupport,
                    entry.IsExactCertain);
            }
            if (!string.IsNullOrEmpty(entry.CustomActionLabel))
            {
                return name + " " + entry.CustomActionLabel + "：" + probText;
            }
            AppendDistanceSpec(entry.DistanceSteps, entry.DistanceBreakdowns, out string distText, out _);
            return name + " 追 " + distText + " 格：" + probText;
        }

        public static string FormatConditionalThreatLine(LandingConditionalThreatEntry cond)
        {
            if (cond == null) return string.Empty;
            string name = !string.IsNullOrEmpty(cond.MonsterName) ? cond.MonsterName : "未知怪物";
            AppendDistanceSpec(cond.DistanceSteps, cond.DistanceBreakdowns, out string distText, out _);
            return name + " 追 " + distText + " 格：" +
                   FormatProbabilityPercent2(cond.AttackProbability, cond.HasPositiveSupport, cond.IsExactCertain);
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
            string dmgStr = dd.HasUnresolvedUpperBound
                ? dd.MinDamage.ToString(CultureInfo.InvariantCulture) + "~?伤"
                : (dd.MinDamage == dd.MaxDamage
                    ? dd.MinDamage.ToString(CultureInfo.InvariantCulture) + "伤"
                    : dd.MinDamage.ToString(CultureInfo.InvariantCulture) + "~" + dd.MaxDamage.ToString(CultureInfo.InvariantCulture) + "伤");
            string probSuffix = string.Empty;
            if (dd.HasExactHitProbability)
            {
                if (dd.HitProbability < 1.0 - 1e-12)
                {
                    probSuffix = " (" + FormatProbabilityPercent2(dd.HitProbability, hasPositiveSupport: dd.HitProbability > 0.0, isExactCertain: false) + ")";
                }
            }
            else if (dd.IsUncertain || (!dd.IsCertain && dd.HitProbability < 1.0 - 1e-12))
            {
                if (dd.HitProbabilityMax - dd.HitProbabilityMin > 1e-12 &&
                    (dd.HitProbabilityMin > 1e-12 || dd.HitProbabilityMax < 1.0 - 1e-12))
                {
                    string minP = FormatProbabilityPercent2(dd.HitProbabilityMin, dd.HitProbabilityMin > 0.0, false);
                    string maxP = FormatProbabilityPercent2(dd.HitProbabilityMax, dd.HitProbabilityMax > 0.0, dd.HitProbabilityMax >= 1.0 - 1e-12);
                    probSuffix = string.Equals(minP, maxP, StringComparison.Ordinal)
                        ? " (" + maxP + ")"
                        : " (" + minP + "~" + maxP + ")";
                }
                else
                {
                    probSuffix = " (可能)";
                }
            }
            string exileTag = (dd.TeleportsToBorn && dd.HeroId != MonsterDiceModel.HeroIdCrane_1045)
                ? (dd.TeleportsToBornCertain ? " [放逐]" : " [可能放逐]")
                : string.Empty;
            return "!" + name + " 直伤 " + dmgStr + probSuffix + exileTag;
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
            // Lethal warnings are disabled (player KO during the monster round is not modeled).
            return "直伤合计：" + dmgStr;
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
            return !string.IsNullOrEmpty(summaryLine) && visibleDirectDamageLineCount >= 2;
        }

        /// <summary>
        /// Formats <see cref="LandingTileThreatSummary.CraneTeleportNote"/> for display.
        /// When <paramref name="hideDirectDamage"/> is true, keeps the Crane teleport identity and any probability/uncertainty
        /// qualifier while stripping the direct-damage phrase (e.g. "铜盏仙鹤 传送 2伤 (50.00%)" -> "铜盏仙鹤 传送 (50.00%)").
        /// </summary>
        public static string FormatCraneTeleportNoteForDisplay(string craneTeleportNote, bool hideDirectDamage)
        {
            if (string.IsNullOrEmpty(craneTeleportNote)) return string.Empty;
            if (!hideDirectDamage) return craneTeleportNote;

            const string marker = " 传送";
            int idx = craneTeleportNote.IndexOf(marker, StringComparison.Ordinal);
            if (idx < 0) return craneTeleportNote;

            int afterMarker = idx + marker.Length;
            string prefix = craneTeleportNote.Substring(0, afterMarker);
            if (afterMarker >= craneTeleportNote.Length) return prefix;

            int parenIdx = craneTeleportNote.IndexOf(" (", afterMarker, StringComparison.Ordinal);
            if (parenIdx >= 0)
            {
                return prefix + craneTeleportNote.Substring(parenIdx);
            }
            return prefix;
        }

        public static List<string> GetAllThreatLines(LandingTileThreatSummary summary)
        {
            return GetAllThreatLines(summary, hideDirectDamage: false);
        }

        public static List<string> GetAllThreatLines(LandingTileThreatSummary summary, bool hideDirectDamage)
        {
            var lines = new List<string>();
            if (summary == null) return lines;
            if (!hideDirectDamage)
            {
                var ddLines = GetDirectDamageDisplayLines(summary);
                for (int i = 0; i < ddLines.Count; i++)
                {
                    lines.Add(ddLines[i]);
                }
            }
            else
            {
                string exile = LandingBadgeFormatter.FormatExileWarning(summary);
                if (exile.Length > 0) lines.Add(exile);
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

        internal static string FormatShortActorLabel(string actorDisplayLabel)
        {
            if (string.IsNullOrEmpty(actorDisplayLabel)) return "队友";
            string trimmed = actorDisplayLabel.Trim();
            if (trimmed.Length == 0) return "队友";
            if (trimmed.Length >= 2 && (trimmed[0] == 'P' || trimmed[0] == 'p') && trimmed[1] >= '1' && trimmed[1] <= '9')
                return "P" + trimmed[1];
            return trimmed;
        }

        public static string FormatCandidateHeader(LandingTileThreatSummary summary)
        {
            if (summary == null) return string.Empty;
            string kindTag = FormatCandidateKindTag(summary.CandidateKind);
            if (summary.IsTeammateActor)
            {
                string label = FormatShortActorLabel(summary.ActorDisplayLabel);
                return string.IsNullOrEmpty(kindTag)
                    ? ("【" + label + "】")
                    : ("【" + label + " " + kindTag + "】");
            }
            return string.IsNullOrEmpty(kindTag) ? string.Empty : ("【" + kindTag + "】");
        }

        private static string FormatSafeCardText(LandingTileThreatSummary summary)
        {
            string kindTag = FormatCandidateKindTag(summary.CandidateKind);
            string baseSafe;
            if (summary.IsTeammateActor)
            {
                string label = FormatShortActorLabel(summary.ActorDisplayLabel);
                baseSafe = string.IsNullOrEmpty(kindTag)
                    ? ("【" + label + " 安全】")
                    : ("【" + label + " " + kindTag + " 安全】");
            }
            else
            {
                baseSafe = string.IsNullOrEmpty(kindTag) ? "安全" : ("【" + kindTag + "】\n安全");
            }
            return summary.IsPortalLanding ? (baseSafe + "\n传送门") : baseSafe;
        }

        public static string FormatCardText(LandingTileThreatSummary summary, int maxDisplayEntries = DefaultMaxDisplayEntries)
        {
            return FormatCardText(summary, maxDisplayEntries, hideDirectDamage: false);
        }

        public static string FormatCardText(LandingTileThreatSummary summary, int maxDisplayEntries, bool hideDirectDamage)
        {
            if (summary == null) return "安全";
            if (summary.IsSafe)
            {
                return FormatSafeCardText(summary);
            }

            string header = FormatCandidateHeader(summary);
            var sb = new StringBuilder(128);
            bool hasLines = false;
            bool hasBodyLines = false;
            if (!string.IsNullOrEmpty(header))
            {
                sb.Append(header);
                hasLines = true;
            }

            if (!string.IsNullOrEmpty(summary.CraneTeleportNote))
            {
                string craneDisplay = FormatCraneTeleportNoteForDisplay(summary.CraneTeleportNote, hideDirectDamage);
                if (!string.IsNullOrEmpty(craneDisplay))
                {
                    if (hasLines) sb.Append('\n');
                    sb.Append('!').Append(craneDisplay);
                    hasLines = true;
                    hasBodyLines = true;
                }
            }

            var ddLines = hideDirectDamage ? null : GetDirectDamageDisplayLines(summary);
            var allDetailLines = GetAllThreatLines(summary, hideDirectDamage);
            int totalDetailCount = allDetailLines.Count;
            int shownDetails = maxDisplayEntries <= 0 ? totalDetailCount : Math.Min(maxDisplayEntries, totalDetailCount);
            for (int i = 0; i < shownDetails; i++)
            {
                if (hasLines) sb.Append('\n');
                sb.Append(allDetailLines[i]);
                hasLines = true;
                hasBodyLines = true;
            }
            if (totalDetailCount > shownDetails)
            {
                sb.Append("\n...另有 ")
                  .Append((totalDetailCount - shownDetails).ToString(CultureInfo.InvariantCulture))
                  .Append(" 项（共 ")
                  .Append(totalDetailCount.ToString(CultureInfo.InvariantCulture))
                  .Append(" 项）");
                hasLines = true;
                hasBodyLines = true;
            }

            if (!hideDirectDamage)
            {
                int displayedDdCount = Math.Min(shownDetails, ddLines.Count);
                if (ShouldShowDirectDamageSummaryLine(summary, displayedDdCount, out string ddSumLine))
                {
                    if (hasLines) sb.Append('\n');
                    sb.Append(ddSumLine);
                    hasLines = true;
                    hasBodyLines = true;
                }
            }
            if (summary.Entries.Count >= 2)
            {
                if (hasLines) sb.Append('\n');
                sb.Append(FormatCombinedSummaryLine(summary));
                hasLines = true;
                hasBodyLines = true;
            }
            if (!hasBodyLines && summary.HasUnresolvedThreats)
            {
                if (hasLines) sb.Append('\n');
                sb.Append("!风险待确认");
                hasLines = true;
                hasBodyLines = true;
            }
            else if (hasBodyLines && ShowQualification(summary))
            {
                if (hasLines) sb.Append('\n');
                sb.Append('!').Append(summary.QualificationNote);
                hasLines = true;
            }
            if (!hasBodyLines && hideDirectDamage)
            {
                // Preserve tile severity rating even when direct-damage lines are hidden (never mislabel as "安全").
                if (hasLines) sb.Append('\n');
                sb.Append(OverlayTokens.SeverityGlyph(summary.Severity))
                  .Append(OverlayTokens.SeverityLabel(summary.Severity));
                hasLines = true;
                hasBodyLines = true;
            }

            if (summary.IsPortalLanding)
            {
                if (hasLines) sb.Append('\n');
                sb.Append("传送门");
                hasLines = true;
            }

            return hasLines ? sb.ToString() : FormatSafeCardText(summary);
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
            return FormatCardPage(summary, pageIndex, pageSize, out totalPages, hideDirectDamage: false);
        }

        public static string FormatCardPage(
            LandingTileThreatSummary summary,
            int pageIndex,
            int pageSize,
            out int totalPages,
            bool hideDirectDamage)
        {
            var ddLines = hideDirectDamage ? null : GetDirectDamageDisplayLines(summary);
            var allLines = GetAllThreatLines(summary, hideDirectDamage);
            int size = Math.Max(1, pageSize);
            totalPages = allLines.Count == 0 ? 1 : (((allLines.Count - 1) / size) + 1);
            int clampedPage = Math.Max(0, Math.Min(totalPages - 1, pageIndex));

            if (allLines.Count == 0) return FormatCardText(summary, maxDisplayEntries: 0, hideDirectDamage: hideDirectDamage);

            int start = clampedPage * size;
            int end = Math.Min(allLines.Count, start + size);
            var sb = new StringBuilder(128);
            bool hasLines = false;
            string header = FormatCandidateHeader(summary);
            if (!string.IsNullOrEmpty(header))
            {
                sb.Append(header);
                hasLines = true;
            }
            if (summary != null && !string.IsNullOrEmpty(summary.CraneTeleportNote))
            {
                string craneDisplay = FormatCraneTeleportNoteForDisplay(summary.CraneTeleportNote, hideDirectDamage);
                if (!string.IsNullOrEmpty(craneDisplay))
                {
                    if (hasLines) sb.Append('\n');
                    sb.Append('!').Append(craneDisplay);
                    hasLines = true;
                }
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
            if (!hideDirectDamage)
            {
                int displayedPageDdCount = Math.Max(0, Math.Min(end, ddLines.Count) - start);
                if (ShouldShowDirectDamageSummaryLine(summary, displayedPageDdCount, out string ddSumLine))
                {
                    sb.Append('\n').Append(ddSumLine);
                }
            }
            if (summary.Entries.Count >= 2)
            {
                sb.Append('\n').Append(FormatCombinedSummaryLine(summary));
            }
            if (ShowQualification(summary)) sb.Append("\n!").Append(summary.QualificationNote);
            if (summary.IsPortalLanding)
            {
                sb.Append("\n传送门");
            }
            return sb.ToString();
        }

        private static bool ShowQualification(LandingTileThreatSummary summary) =>
            !string.IsNullOrEmpty(summary.QualificationNote) &&
            !(summary.IsPortalLanding && summary.QualificationNote == "传送门") &&
            ((summary.HasUnresolvedThreats && summary.HasOtherUnresolvedThreats) || summary.IsConditionalOnCurrentStatus);

        private static string FormatCombinedSummaryLine(LandingTileThreatSummary summary)
        {
            string hitPct;
            if (!summary.IsAnyAttackExactCertain &&
                (summary.MinAnyAttackProbability < summary.AnyAttackProbability - 1e-12 ||
                 summary.BaselineAnyAttackIsExactCertain))
            {
                string minPct = FormatProbabilityPercent2(
                    summary.MinAnyAttackProbability,
                    hasPositiveSupport: summary.MinAnyAttackHasPositiveSupport,
                    isExactCertain: false);
                string maxPct = FormatProbabilityPercent2(
                    summary.AnyAttackProbability,
                    hasPositiveSupport: summary.HasAnyPositiveSupport,
                    isExactCertain: summary.BaselineAnyAttackIsExactCertain);
                hitPct = string.Equals(minPct, maxPct, StringComparison.Ordinal) ? maxPct : (minPct + "~" + maxPct);
            }
            else
            {
                hitPct = FormatProbabilityPercent2(
                    summary.AnyAttackProbability,
                    hasPositiveSupport: summary.HasAnyPositiveSupport,
                    isExactCertain: summary.IsAnyAttackExactCertain);
            }
            double expMin = summary.ExpectedAttackCountMin;
            double expMax = summary.ExpectedAttackCount;
            string expMinStr = expMin.ToString("0.00", CultureInfo.InvariantCulture);
            string expMaxStr = expMax.ToString("0.00", CultureInfo.InvariantCulture);
            string expectedStr = (expMax - expMin > 1e-9 && !string.Equals(expMinStr, expMaxStr, StringComparison.Ordinal))
                ? (expMinStr + "~" + expMaxStr)
                : expMaxStr;
            return "受击率：" + hitPct + "，次数期望：" + expectedStr;
        }

        internal static LandingTileThreatSummary WithFormattedCard(LandingTileThreatSummary s, int maxDisplayEntries)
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
                TotalDirectDamageMinLong = s.TotalDirectDamageMinLong,
                CraneJointMinDamageLong = s.CraneJointMinDamageLong,
                CraneJointCasterLabel = s.CraneJointCasterLabel,
                HasReachableUnplacedCombatant = s.HasReachableUnplacedCombatant,
                ReachableUnplacedCombatantLabel = s.ReachableUnplacedCombatantLabel,
                HasOtherUnresolvedThreats = s.HasOtherUnresolvedThreats,
                IsPortalLanding = s.IsPortalLanding,
                CraneTeleportProbability = s.CraneTeleportProbability,
                EffectiveActorMaxLandingHeal = s.EffectiveActorMaxLandingHeal,
                PortalExitSummaries = s.PortalExitSummaries,
                ActorExileCertain = s.ActorExileCertain,
                ForcedCombat = s.ForcedCombat,
                ExpectedAttackCountMinOverride = s.ExpectedAttackCountMinOverride,
                ExpectedAttackCountMaxOverride = s.ExpectedAttackCountMaxOverride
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
            return ComputeSignatureCore(
                monsters, players, localPlayerId, candidateLandIds, layoutGen,
                maxDisplayEntries, threatRosterIncomplete, context, includeCandidates: true);
        }

        internal static string ComputeSnapshotSignature(
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            int layoutGen,
            int maxDisplayEntries,
            bool threatRosterIncomplete,
            LandingEvaluationContext context)
        {
            return ComputeSignatureCore(
                monsters, players, localPlayerId, candidateLandIds: null, layoutGen,
                maxDisplayEntries, threatRosterIncomplete, context, includeCandidates: false);
        }

        private static string ComputeSignatureCore(
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            IReadOnlyList<int> candidateLandIds,
            int layoutGen,
            int maxDisplayEntries,
            bool threatRosterIncomplete,
            LandingEvaluationContext context,
            bool includeCandidates)
        {
            var sb = new StringBuilder(384);
            int difficulty = context != null ? context.Difficulty : -1;
            int mapId = context != null ? context.MapId : -1;
            bool isTeammate = context != null && context.IsTeammateActor;
            string actorLabel = context != null ? (context.ActorDisplayLabel ?? string.Empty) : string.Empty;
            bool suppressLandingEffects = context != null && context.SuppressLandingTileEffects;
            bool preserveRosterIncompleteness = context != null && context.PreserveRosterIncompleteness;

            sb.Append(layoutGen).Append('|')
              .Append(localPlayerId).Append('|')
              .Append(maxDisplayEntries).Append('|')
              .Append(threatRosterIncomplete ? '1' : '0').Append('|')
              .Append(difficulty).Append('|')
              .Append(mapId).Append('|')
              .Append(isTeammate ? '1' : '0').Append('|')
              .Append(suppressLandingEffects ? '1' : '0').Append('|')
              .Append(preserveRosterIncompleteness ? '1' : '0').Append('|')
              .Append(actorLabel.Length).Append(':').Append(actorLabel).Append('|');

            var sigTileStops = context != null ? context.TileStops : null;
            var sigBrewTotals = context != null ? context.TileBrewHealTotals : null;
            var sigLandTypes = context != null ? context.TileLandTypes : null;
            if (includeCandidates)
            {
                var specs = ResolveCandidateSpecs(candidateLandIds, context);
                for (int i = 0; i < specs.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    int lid = specs[i].LandId;
                    TileStopFlags sf = TileStopFlags.None;
                    if (sigTileStops != null) sigTileStops.TryGetValue(lid, out sf);
                    int bh = 0;
                    if (sigBrewTotals != null) sigBrewTotals.TryGetValue(lid, out bh);
                    int lt = 0;
                    if (sigLandTypes != null) sigLandTypes.TryGetValue(lid, out lt);
                    sb.Append(lid).Append(':').Append((int)specs[i].Kind);
                    if (sf != TileStopFlags.None || bh > 0 || lt > 0)
                    {
                        sb.Append(':').Append((int)sf).Append(':').Append(bh).Append(':').Append(lt);
                    }
                }
            }
            if (sigTileStops != null && sigTileStops.Count > 0)
            {
                var bornIds = new List<int>();
                foreach (var kv in sigTileStops)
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
            if (sigLandTypes != null && sigLandTypes.Count > 0)
            {
                var portalIds = new List<int>();
                foreach (var kv in sigLandTypes)
                {
                    if (kv.Value == LandingEvaluationContext.LandTypePortal) portalIds.Add(kv.Key);
                }
                if (portalIds.Count > 0)
                {
                    portalIds.Sort();
                    sb.Append("|P:");
                    for (int i = 0; i < portalIds.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        sb.Append(portalIds[i]);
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
                      .Append((p.IsAlive && (!p.HasHp || p.Hp > 0)) ? '1' : '0')
                      .Append(p.IsConfirmedAbsent ? '1' : '0')
                      .Append(p.IsTargetable ? '1' : '0')
                      .Append(p.IsSkillTargetable ? '1' : '0')
                      .Append(p.CanBeAttacked ? '1' : '0')
                      .Append(p.IsPresenceQuarantined ? '1' : '0')
                      .Append(p.HasProblemStudentMark ? '1' : '0')
                      .Append(p.HasMandarinDuckMark ? '1' : '0')
                      .Append(p.HasCrimeNum ? '1' : '0')
                      .Append(p.HasRawCrimeNum ? '1' : '0')
                      .Append(p.HasUnchallengeableStealth ? '1' : '0')
                      .Append(p.HasUnbreakableMovementImmunity ? '1' : '0').Append(':')
                      .Append(p.Gold).Append(':').Append(p.CrimeNum).Append(':').Append(p.MarkNum).Append(';');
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
                      .Append(m.DeferredToNextRound ? '1' : '0')
                      .Append(m.JustSpawnedOnFork ? '1' : '0')
                      .Append(m.BossLockInferenceReady ? '1' : '0')
                      .Append(m.IsTaunted ? '1' : '0').Append(':').Append(m.TauntTargetPlayerId).Append(':')
                      .Append(m.RequiresCrimeTarget ? '1' : '0')
                      .Append(m.ChasesProblemStudent ? '1' : '0')
                      .Append(m.ChasesMandarinDuckMark ? '1' : '0').Append(':')
                      .Append(m.BossTargetPlayerId).Append(':')
                      .Append(m.ActionOrderRank).Append(':').Append(m.ActionWeight).Append(':').Append(m.SpawnSequence).Append(':').Append(m.TailAppendOrder).Append(':')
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
                      .Append(m.Has1018ExtremeMartialLawPassive ? '1' : '0')
                      .Append(m.Has1019ExtremeCounterPassive ? '1' : '0').Append(':')
                      .Append(m.EnhancedMagic1078Stacks).Append(':')
                      .Append(m.ActiveSkillDisabledThisRound ? '1' : '0').Append(':');
                    if (m.HeroId == MonsterDiceModel.HeroIdPhoenix_1053 ||
                        m.HeroId == MonsterDiceModel.HeroIdGawuKid_1071 ||
                        m.HeroId == MonsterDiceModel.HeroIdSecurityOfficer_1018 ||
                        m.HeroId == MonsterDiceModel.HeroIdActingDean_1019 ||
                        (m.HeroId == 1068 && m.RequiresCrimeTarget))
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
