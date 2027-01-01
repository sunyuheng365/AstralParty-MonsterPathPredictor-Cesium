using System;
using System.Collections.Generic;
using System.Text;

namespace MonsterPathPredictor.Core
{
    public static partial class LandingThreatPredictor
    {
        private static long BinomialWithReplacementCapped(int n, int k, long cap)
        {
            if (k <= 0) return 1L;
            if (n <= 0) return 0L;
            // C(n + k - 1, k)
            long res = 1L;
            for (int i = 1; i <= k; i++)
            {
                long num = n + k - i;
                // Compute (res * num) / i carefully without overflow
                long g = GcdLong(num, i);
                long numDiv = num / g;
                long denDiv = i / g;
                long resDiv = res / denDiv;
                if (numDiv > 0L && resDiv > (cap / numDiv) + 1L)
                    return cap + 1L;
                res = resDiv * numDiv;
                if (res > cap) return cap + 1L;
            }
            return res;
        }

        private static long GcdLong(long a, long b)
        {
            while (b != 0L)
            {
                long t = a % b;
                a = b;
                b = t;
            }
            return a < 0L ? -a : a;
        }

        private static bool IsActiveBossTarget(MonsterState ms, long playerId)
        {
            return ms != null && playerId != 0L && ms.BossTargetPlayerId == playerId &&
                   (ms.ChasesProblemStudent || ms.ChasesMandarinDuckMark) &&
                   !ms.BossTargetClearedThisTurn;
        }

        private static bool IsPlayerSpecialMonsterTarget(MonsterState ms, long playerId)
        {
            return ms != null && playerId != 0L &&
                   ((ms.IsTaunted && ms.TauntTargetPlayerId == playerId) || IsActiveBossTarget(ms, playerId));
        }

        private static bool IsPlayerSpecialMonsterTarget(List<EligibleMonsterEval> eligibleMonsters, long playerId)
        {
            if (eligibleMonsters == null || playerId == 0L) return false;
            for (int i = 0; i < eligibleMonsters.Count; i++)
            {
                if (IsPlayerSpecialMonsterTarget(eligibleMonsters[i].EvalState, playerId))
                    return true;
            }
            return false;
        }

        private static bool HasAnyLonelyBoss(List<EligibleMonsterEval> eligibleMonsters)
        {
            if (eligibleMonsters == null) return false;
            for (int i = 0; i < eligibleMonsters.Count; i++)
            {
                if (eligibleMonsters[i].EvalState != null &&
                    eligibleMonsters[i].EvalState.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048)
                    return true;
            }
            return false;
        }

        private static bool HasAnyThiefMonster(List<EligibleMonsterEval> eligibleMonsters)
        {
            if (eligibleMonsters == null) return false;
            for (int i = 0; i < eligibleMonsters.Count; i++)
            {
                if (eligibleMonsters[i].EvalState != null && eligibleMonsters[i].EvalState.IsThief)
                    return true;
            }
            return false;
        }

        private static bool HasAnySpeedBuffCaster(List<EligibleMonsterEval> eligibleMonsters, int difficulty)
        {
            if (eligibleMonsters == null) return false;
            for (int i = 0; i < eligibleMonsters.Count; i++)
            {
                var ms = eligibleMonsters[i].EvalState;
                if (ms == null) continue;
                int hid = ms.HeroId;
                if (hid == MonsterDiceModel.HeroIdSwallow_1043 ||
                    hid == MonsterDiceModel.HeroIdLonelyBoss_1048 ||
                    hid == MonsterDiceModel.HeroIdPhoenix_1053 ||
                    hid == MonsterDiceModel.HeroIdOmen_1038 ||
                    hid == MonsterDiceModel.HeroIdChaos_1039)
                    return true;
            }
            return false;
        }

        private static long ComputeMaxPossibleSpeedBonusForMonster(
            List<EligibleMonsterEval> eligibleMonsters,
            int monsterIdx,
            int difficulty)
        {
            if (eligibleMonsters == null || monsterIdx < 0 || monsterIdx >= eligibleMonsters.Count)
                return 0L;
            var m = eligibleMonsters[monsterIdx].EvalState;
            if (m == null) return 0L;
            long bonus = 0L;
            bool earlierSwallow = false;
            for (int j = 0; j < monsterIdx; j++)
            {
                var em = eligibleMonsters[j].EvalState;
                if (em == null) continue;
                if (!earlierSwallow && em.HeroId == MonsterDiceModel.HeroIdSwallow_1043 &&
                    LandingThreatSkillSimulator.ResolveSwallowCastCertainty(em, difficulty) != SkillCastCertainty.WillNotCast)
                {
                    earlierSwallow = true;
                    bonus += MonsterDiceModel.SwallowHasteBonus;
                }
                else if (em.HeroId == MonsterDiceModel.HeroIdOmen_1038 || em.HeroId == MonsterDiceModel.HeroIdChaos_1039)
                {
                    bonus += 2L;
                }
            }
            if (m.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048)
                bonus += MonsterDiceModel.LonelyMoveBonus;
            if (m.HeroId == MonsterDiceModel.HeroIdPhoenix_1053)
                bonus += MonsterDiceModel.PhoenixLowHpMoveBonus;
            return bonus;
        }

        private static bool MonsterHasReachablePursuitFork(
            BoardGraph board,
            MonsterState monster,
            long maxSteps,
            int stopAtLandId = -1)
        {
            if (board == null || monster == null || !board.Contains(monster.CurrentLandId))
                return false;
            if (monster.IsThief || monster.ChasesProblemStudent || monster.ChasesMandarinDuckMark)
                return true;
            if (maxSteps <= 0L) return false;
            if (maxSteps > 64L) return true;
            int stepCap = (int)maxSteps;
            if (board.GetValidNeighbors(monster.CurrentLandId).Count >= 2)
            {
                if (monster.FromLandId < 0 || !board.Contains(monster.FromLandId) ||
                    board.GetForwardNeighbors(monster.CurrentLandId, monster.FromLandId).Count >= 2)
                    return true;
            }
            if (stepCap < 2) return false;

            var dist = new Dictionary<int, int>(32);
            var q = new Queue<int>();
            dist[monster.CurrentLandId] = 0;
            q.Enqueue(monster.CurrentLandId);
            while (q.Count > 0)
            {
                int u = q.Dequeue();
                int du = dist[u];
                if (du > stepCap - 2) continue;
                if (stopAtLandId >= 0 && u == stopAtLandId && u != monster.CurrentLandId) continue;
                var nbs = board.GetValidNeighbors(u);
                if (nbs == null) continue;
                for (int i = 0; i < nbs.Count; i++)
                {
                    int v = nbs[i];
                    if (v != stopAtLandId && board.GetForwardNeighbors(v, u).Count >= 2)
                        return true;
                    if (du + 1 <= stepCap - 2 && !dist.ContainsKey(v))
                    {
                        dist[v] = du + 1;
                        q.Enqueue(v);
                    }
                }
            }
            return false;
        }

        private static bool HasAnyReachablePursuitFork(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            TrackedPlayer actor,
            int candidateLandId,
            int difficulty,
            IReadOnlyDictionary<int, int> tileLandTypes,
            bool suppressLandTypeEffects)
        {
            if (board == null || eligibleMonsters == null) return false;
            bool isPortalCand = !suppressLandTypeEffects && tileLandTypes != null &&
                                tileLandTypes.TryGetValue(candidateLandId, out int lt) &&
                                lt == LandingEvaluationContext.LandTypePortal;
            bool hasCrane = HasAnyPossibleCraneCaster(eligibleMonsters, difficulty);
            for (int mi = 0; mi < eligibleMonsters.Count; mi++)
            {
                var item = eligibleMonsters[mi];
                var m = item.EvalState;
                if (m == null || !item.CanInitiateCombat || m.DiceMode == MonsterDiceMode.ImmovableZero) continue;
                long bonus = ComputeMaxPossibleSpeedBonusForMonster(eligibleMonsters, mi, difficulty);
                long maxSteps = item.Distribution.MaxSteps + bonus;
                if (maxSteps <= 0L) continue;
                int stopAt = (!isPortalCand && !hasCrane && actor != null && actor.CanBeAttacked &&
                              (!m.RequiresCrimeTarget || actor.CrimeNum > 0) && board.Contains(candidateLandId))
                    ? candidateLandId
                    : -1;
                if (MonsterHasReachablePursuitFork(board, m, maxSteps, stopAt))
                    return true;
            }
            return false;
        }

        private static string BuildUnplacedSymmetryKey(
            TrackedPlayer tm,
            TrackedPlayer actor,
            long localPlayerId,
            List<EligibleMonsterEval> eligibleMonsters,
            bool hasDirectDamageOrHpSensitive,
            bool hasThief,
            bool hasReachablePursuitFork)
        {
            bool earlierSeat = actor != null &&
                (tm.Slot < actor.Slot || (tm.Slot == actor.Slot && tm.PlayerId < localPlayerId));
            long specialId = IsPlayerSpecialMonsterTarget(eligibleMonsters, tm.PlayerId) ? tm.PlayerId : 0L;
            // v1.4.1 (Re-review #3): Preserve seat Slot whenever direct-damage/HP targeting, Thief gold tie-break,
            // or ANY reachable mid-walk pursuit fork tie-break can observe seat order!
            bool slotObservable =
                (hasDirectDamageOrHpSensitive && (tm.IsSkillTargetable || tm.CanBeAttacked)) ||
                (hasThief && tm.IsTargetable) ||
                (tm.IsTargetable && hasReachablePursuitFork);
            int slotKey = slotObservable ? tm.Slot : -1;
            var sb = new StringBuilder(64);
            sb.Append(tm.IsTargetable ? '1' : '0')
              .Append(tm.CanBeAttacked ? '1' : '0')
              .Append(tm.IsSkillTargetable ? '1' : '0')
              .Append(earlierSeat ? '1' : '0')
              .Append(tm.CrimeNum > 0 ? '1' : '0')
              .Append(tm.HasProblemStudentMark ? '1' : '0')
              .Append(tm.HasMandarinDuckMark ? '1' : '0')
              .Append(tm.IgnoresRoadblocks ? '1' : '0')
              .Append(tm.HasUnchallengeableStealth ? '1' : '0')
              .Append(tm.HasUnbreakableMovementImmunity ? '1' : '0')
              .Append('|').Append(specialId)
              .Append('|').Append(slotKey)
              .Append('|').Append(hasThief ? tm.Gold : 0L)
              .Append('|').Append(tm.BornLandId)
              .Append('|').Append(tm.HeroId);
            if (hasDirectDamageOrHpSensitive)
            {
                sb.Append('|').Append(tm.HasHp ? '1' : '0').Append(':').Append(tm.HasHp ? tm.Hp : -1).Append(':').Append(tm.MaxHp)
                  .Append('|').Append(tm.HasHandCardCount ? tm.HandCardCount : -1)
                  .Append('|').Append(tm.HasCompleteBuffInventory ? '1' : '0')
                  .Append(tm.HasSkillDamageInvuln ? '1' : '0')
                  .Append(tm.HasSkillDamageMinusOne ? '1' : '0')
                  .Append(tm.HasSkillDamageMinusOneConditional ? '1' : '0')
                  .Append(tm.HasSkillDamageVuln ? '1' : '0')
                  .Append(tm.HasTrueCulpritMark ? '1' : '0')
                  .Append(tm.HasMapDamageMinusTwo ? '1' : '0')
                  .Append(tm.HasWhetstoneBuff ? '1' : '0')
                  .Append(tm.HasWhetstoneActiveBuff ? '1' : '0')
                  .Append(tm.HasNancyFirewallBuff ? '1' : '0')
                  .Append(tm.HasNancyPvePassiveBuff ? '1' : '0')
                  .Append(tm.HasGawuAttentionMark ? '1' : '0')
                  .Append(tm.HasRemoldMark ? '1' : '0')
                  .Append(tm.HasModityNum ? '1' : '0')
                  .Append('|').Append(tm.HasCrimeNum ? Math.Max(0, tm.CrimeNum) : -1)
                  .Append(tm.HasRawCrimeNum ? '1' : '0')
                  .Append(tm.HasPartner306ReduceBuff ? '1' : '0')
                  .Append(':').Append(tm.MarkNum)
                  .Append(':').Append(tm.SkillDamageVulnStacks)
                  .Append(':').Append(tm.SkillDamageExtraFlatReduction);
            }
            return sb.ToString();
        }

        /// <summary>
        /// v1.4.1 (S1–S5): Lossless tile-domain compression for pure skill-only and pure blocker-only unplaced teammates.
        /// Never collapses tiles that can differ under any active skill, aura, Nancy firewall, Lonely radius, or movement walk!
        /// </summary>
        private static List<int> BuildExactTileDomainForUnplacedTeammate(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            IReadOnlyList<TrackedPlayer> players,
            TrackedPlayer actor,
            long localPlayerId,
            int candidateLandId,
            TrackedPlayer tm,
            List<int> activeNodes,
            int difficulty,
            IReadOnlyDictionary<int, int> tileLandTypes,
            bool suppressLandTypeEffects)
        {
            if (tm == null || activeNodes == null || activeNodes.Count <= 1)
                return activeNodes;

            // v1.4.1 (Re-review #3 #1): A retained BossTargetPlayerId or Taunt target influences pursuit routing
            // even when !IsTargetable && !CanBeAttacked — NEVER compress its domain via skill-only or blocker-only rules!
            if (IsPlayerSpecialMonsterTarget(eligibleMonsters, tm.PlayerId))
                return activeNodes;

            // A challenge can turn a skill-only target into a blocker. Equidistant
            // tiles on opposite sides of the caster then have different walk outcomes.
            if (LandingDirectDamageSimulator.HasBreakableStealth(tm) &&
                !LandingDirectDamageSimulator.IsPermanentlyUnattackableInMovement(tm) &&
                (tm.HasProblemStudentMark || !tm.HasCompleteBuffInventory) && eligibleMonsters != null)
            {
                for (int i = 0; i < eligibleMonsters.Count; i++)
                {
                    var monster = eligibleMonsters[i].EvalState;
                    if (monster != null && (monster.HeroId == MonsterDiceModel.HeroIdSecurityOfficer_1018 ||
                        monster.HeroId == MonsterDiceModel.HeroIdJellyDuelist_1077))
                        return activeNodes;
                }
            }

            // Case 1: Pure skill-only teammate (cannot attract pursuit, cannot block movement, not Partner306).
            if (!tm.IsTargetable && !tm.CanBeAttacked && tm.HeroId != MonsterDiceModel.HeroIdPartner306)
            {
                bool hasPossibleCrane = HasAnyPossibleCraneCaster(eligibleMonsters, difficulty);
                bool isPortalCand = !suppressLandTypeEffects && tileLandTypes != null &&
                                    tileLandTypes.TryGetValue(candidateLandId, out int candLt) &&
                                    candLt == LandingEvaluationContext.LandTypePortal;
                // v1.4.1 (Re-review #1): Measure Partner 306 aura strictly from the actor's EFFECTIVE landing tile(s)
                // (candidateLandId, portal destinations, and Crane Born destinations), NEVER from stale actor.LandId!
                List<int> placedPartner306Lands = null;
                if (players != null)
                {
                    for (int pi = 0; pi < players.Count; pi++)
                    {
                        var other = players[pi];
                        if (other == null || other.PlayerId == tm.PlayerId || !other.IsAlive ||
                            other.IsConfirmedAbsent || other.IsPresenceQuarantined) continue;
                        if (other.HeroId != MonsterDiceModel.HeroIdPartner306) continue;
                        placedPartner306Lands ??= new List<int>(4);
                        if (other.PlayerId == localPlayerId)
                        {
                            if (isPortalCand)
                            {
                                foreach (var kv in tileLandTypes)
                                {
                                    if (kv.Value == LandingEvaluationContext.LandTypePortal &&
                                        board.Contains(kv.Key) && !placedPartner306Lands.Contains(kv.Key))
                                        placedPartner306Lands.Add(kv.Key);
                                }
                            }
                            else
                            {
                                if (!board.Contains(candidateLandId)) return activeNodes;
                                if (!placedPartner306Lands.Contains(candidateLandId)) placedPartner306Lands.Add(candidateLandId);
                            }
                            if (hasPossibleCrane && other.IsSkillTargetable)
                            {
                                if (other.BornLandId >= 0 && board.Contains(other.BornLandId))
                                {
                                    if (!placedPartner306Lands.Contains(other.BornLandId)) placedPartner306Lands.Add(other.BornLandId);
                                }
                                else
                                {
                                    return activeNodes;
                                }
                            }
                        }
                        else
                        {
                            if (!board.Contains(other.LandId)) return activeNodes;
                            if (!placedPartner306Lands.Contains(other.LandId)) placedPartner306Lands.Add(other.LandId);
                            if (hasPossibleCrane && other.IsSkillTargetable &&
                                CanAnyPossibleCraneReachTile(board, eligibleMonsters, difficulty, other.LandId))
                            {
                                if (other.BornLandId >= 0 && board.Contains(other.BornLandId))
                                {
                                    if (!placedPartner306Lands.Contains(other.BornLandId)) placedPartner306Lands.Add(other.BornLandId);
                                }
                                else
                                {
                                    return activeNodes;
                                }
                            }
                        }
                    }
                }

                // v1.4.1 (Re-review #7): Precompute forward/reverse distances ONCE per distance-observing skill or aura
                // source instead of O(N^2) per-tile ComputeShortestPathsTo! On a guard-only board, returns 1 rep in O(1)!
                bool nancyDistSensitive = tm.HasNancyFirewallBuff || tm.HasNancyPvePassiveBuff || !tm.HasCompleteBuffInventory;
                List<(int HeroId, bool ObsLonely, bool CastsSkill, Dictionary<int, int> FwdDist)> skillObservers = null;
                for (int mi = 0; mi < eligibleMonsters.Count; mi++)
                {
                    var m = eligibleMonsters[mi].EvalState;
                    if (m == null) continue;
                    if (!board.Contains(m.CurrentLandId)) return activeNodes;
                    int hid = m.HeroId;
                    bool obsLonely = hid == MonsterDiceModel.HeroIdLonelyBoss_1048;
                    bool castsSkill = hid == MonsterDiceModel.HeroIdCrane_1045
                        ? LandingThreatSkillSimulator.ResolveCraneCastCertainty(m, difficulty) != SkillCastCertainty.WillNotCast
                        : LandingDirectDamageSimulator.ResolveDirectDamageCastCertainty(m, difficulty) != SkillCastCertainty.WillNotCast;
                    if (!obsLonely && !castsSkill) continue;

                    int radius = obsLonely ? MonsterDiceModel.LonelySafeRadius : -1;
                    if (castsSkill)
                    {
                        switch (hid)
                        {
                            case MonsterDiceModel.HeroIdPinata_1040: radius = Math.Max(radius, 4); break;
                            case MonsterDiceModel.HeroIdCollectorBear_1073: radius = Math.Max(radius, MonsterDiceModel.CollectorBearRange); break;
                            case MonsterDiceModel.HeroIdJellyDuelist_1077: radius = Math.Max(radius, MonsterDiceModel.DuelMissileRange); break;
                            case MonsterDiceModel.HeroIdHalberd_1010: radius = Math.Max(radius, MonsterDiceModel.HalberdRange); break;
                            case MonsterDiceModel.HeroIdFirecracker_1016: radius = Math.Max(radius, MonsterDiceModel.FirecrackerRange); break;
                            case MonsterDiceModel.HeroIdJellyMage_1022:
                            case MonsterDiceModel.HeroIdTrendyMage_1076:
                                radius = Math.Max(radius, board.Count); break;
                            case MonsterDiceModel.HeroIdJellyArchmage_1078:
                            case MonsterDiceModel.HeroIdActingDean_1019:
                                return activeNodes;
                            case MonsterDiceModel.HeroIdDreamAzusa_1026: radius = Math.Max(radius, MonsterDiceModel.DreamDiscardRange); break;
                            case MonsterDiceModel.HeroIdLoudmouth_1031: radius = Math.Max(radius, MonsterDiceModel.LoudmouthRange); break;
                            case MonsterDiceModel.HeroIdCrane_1045: radius = Math.Max(radius, MonsterDiceModel.CraneTeleportRange); break;
                            case MonsterDiceModel.HeroIdGawuKid_1071: radius = Math.Max(radius, MonsterDiceModel.GawuRange); break;
                            case MonsterDiceModel.HeroIdToyDino_1072: radius = Math.Max(radius, MonsterDiceModel.ToyDinoRange); break;
                            case MonsterDiceModel.HeroIdPirateBoss_1004:
                            case MonsterDiceModel.HeroIdOmen_1038:
                            case MonsterDiceModel.HeroIdChaos_1039:
                                if (nancyDistSensitive)
                                    radius = Math.Max(radius, MonsterDiceModel.NancyFirewallDamageReductionMaxRange);
                                break;
                            default:
                                return activeNodes;
                        }
                        if (nancyDistSensitive && radius >= 0)
                            radius = Math.Max(radius, MonsterDiceModel.NancyFirewallDamageReductionMaxRange);
                    }
                    if (radius < 0) continue;

                    skillObservers ??= new List<(int, bool, bool, Dictionary<int, int>)>(4);
                    skillObservers.Add((hid, obsLonely, castsSkill, ComputeForwardDistancesWithin(board, m.CurrentLandId, radius)));
                }

                if ((skillObservers == null || skillObservers.Count == 0) &&
                    (placedPartner306Lands == null || placedPartner306Lands.Count == 0))
                {
                    return new List<int>(1) { activeNodes[0] };
                }

                List<(Dictionary<int, int> FwdFromP306, ShortestPathField RevToP306)> p306Maps = null;
                if (placedPartner306Lands != null && placedPartner306Lands.Count > 0)
                {
                    p306Maps = new List<(Dictionary<int, int>, ShortestPathField)>(placedPartner306Lands.Count);
                    for (int pi = 0; pi < placedPartner306Lands.Count; pi++)
                    {
                        int p306 = placedPartner306Lands[pi];
                        p306Maps.Add((
                            ComputeForwardDistancesWithin(board, p306, MonsterDiceModel.Partner306ReduceMaxRange),
                            board.ComputeShortestPathsTo(p306)));
                    }
                }

                var seenSigs = new HashSet<string>(StringComparer.Ordinal);
                var reps = new List<int>(Math.Min(activeNodes.Count, 16));
                var sb = new StringBuilder(48);
                for (int ni = 0; ni < activeNodes.Count; ni++)
                {
                    int t = activeNodes[ni];
                    sb.Clear();
                    if (skillObservers != null)
                    {
                        for (int oi = 0; oi < skillObservers.Count; oi++)
                        {
                            var obs = skillObservers[oi];
                            bool validD = obs.FwdDist.TryGetValue(t, out int d);
                            if (obs.ObsLonely)
                                sb.Append(validD && d <= MonsterDiceModel.LonelySafeRadius ? 'L' : 'l');
                            if (!obs.CastsSkill) continue;
                            int hid = obs.HeroId;
                            if (hid == MonsterDiceModel.HeroIdPinata_1040)
                            {
                                sb.Append(validD && d <= 4 ? t : -1).Append(',');
                            }
                            else if (hid == MonsterDiceModel.HeroIdCollectorBear_1073)
                            {
                                sb.Append(validD && d <= MonsterDiceModel.CollectorBearRange ? d : -1).Append(',');
                            }
                            else if (hid == MonsterDiceModel.HeroIdJellyDuelist_1077)
                            {
                                sb.Append(validD && d <= MonsterDiceModel.DuelMissileRange ? d : -1).Append(',');
                            }
                            else
                            {
                                bool inRange;
                                switch (hid)
                                {
                                    case MonsterDiceModel.HeroIdHalberd_1010: inRange = validD && d <= MonsterDiceModel.HalberdRange; break;
                                    case MonsterDiceModel.HeroIdFirecracker_1016: inRange = validD && d <= MonsterDiceModel.FirecrackerRange; break;
                                    case MonsterDiceModel.HeroIdJellyMage_1022: inRange = validD && d > MonsterDiceModel.JellyMissileMinExclusiveRange; break;
                                    case MonsterDiceModel.HeroIdTrendyMage_1076: inRange = validD && d > MonsterDiceModel.ShadowMissileMinExclusiveRange; break;
                                    case MonsterDiceModel.HeroIdDreamAzusa_1026: inRange = validD && d <= MonsterDiceModel.DreamDiscardRange; break;
                                    case MonsterDiceModel.HeroIdLoudmouth_1031: inRange = validD && d <= MonsterDiceModel.LoudmouthRange; break;
                                    case MonsterDiceModel.HeroIdCrane_1045: inRange = validD && d <= MonsterDiceModel.CraneTeleportRange; break;
                                    case MonsterDiceModel.HeroIdGawuKid_1071: inRange = validD && d <= MonsterDiceModel.GawuRange; break;
                                    case MonsterDiceModel.HeroIdToyDino_1072: inRange = validD && d <= MonsterDiceModel.ToyDinoRange; break;
                                    default: inRange = true; break;
                                }
                                sb.Append(inRange ? '1' : '0');
                                if (nancyDistSensitive)
                                    sb.Append(validD && d <= MonsterDiceModel.NancyFirewallDamageReductionMaxRange ? 'n' : 'f');
                            }
                        }
                    }
                    if (p306Maps != null)
                    {
                        for (int pi = 0; pi < p306Maps.Count; pi++)
                        {
                            var pm = p306Maps[pi];
                            bool in1 = pm.FwdFromP306.ContainsKey(t);
                            int d2 = pm.RevToP306.GetDistance(t);
                            sb.Append(in1 ? 'a' : 'b');
                            sb.Append(d2 >= 0 && d2 <= MonsterDiceModel.Partner306ReduceMaxRange ? 'a' : 'b');
                        }
                    }
                    if (seenSigs.Add(sb.ToString())) reps.Add(t);
                }
                return reps.Count > 0 ? reps : activeNodes;
            }

            // Case 2: Pure blocker-only teammate (cannot attract pursuit, cannot be targeted by skills, not Partner306).
            if (!tm.IsTargetable && tm.CanBeAttacked && !tm.IsSkillTargetable && tm.HeroId != MonsterDiceModel.HeroIdPartner306)
            {
                bool hasDdOrHp = HasAnyDirectDamageOrHpSensitiveMonster(eligibleMonsters);
                bool hasCrane = HasAnyPossibleCraneCaster(eligibleMonsters, difficulty);
                bool isPortalCand = !suppressLandTypeEffects && tileLandTypes != null &&
                                    tileLandTypes.TryGetValue(candidateLandId, out int lt) &&
                                    lt == LandingEvaluationContext.LandTypePortal;
                bool restrictToActorEllipse = !hasDdOrHp && !hasCrane && !isPortalCand && board.Contains(candidateLandId);
                bool earlierSeat = actor != null &&
                    (tm.Slot < actor.Slot || (tm.Slot == actor.Slot && tm.PlayerId < localPlayerId));

                var relevant = new HashSet<int>();
                if (earlierSeat && board.Contains(candidateLandId))
                    relevant.Add(candidateLandId);

                ShortestPathField toCandField = restrictToActorEllipse ? board.ComputeShortestPathsTo(candidateLandId) : null;
                for (int mi = 0; mi < eligibleMonsters.Count; mi++)
                {
                    var item = eligibleMonsters[mi];
                    var m = item.EvalState;
                    if (m == null) continue;
                    if (!board.Contains(m.CurrentLandId)) return activeNodes;
                    if (m.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048)
                    {
                        var lonelyZone = CollectDirectedNeighborhood(board, m.CurrentLandId, MonsterDiceModel.LonelySafeRadius, -1);
                        foreach (int t in lonelyZone) relevant.Add(t);
                    }
                    // v1.4.1 (Re-review #2): Compute effective movement envelope WITH possible speed buffs (Swallow/Lonely/Phoenix)
                    // BEFORE skipping zero-base-move monsters!
                    if (!item.CanInitiateCombat || m.DiceMode == MonsterDiceMode.ImmovableZero) continue;
                    bool isTaunt = m.IsTaunted && m.TauntTargetPlayerId == tm.PlayerId;
                    if (m.RequiresCrimeTarget && tm.CrimeNum <= 0 && !isTaunt && !CanGainCrimeBefore(eligibleMonsters, mi)) continue;

                    long speedBonus = ComputeMaxPossibleSpeedBonusForMonster(eligibleMonsters, mi, difficulty);
                    long maxSteps = item.Distribution.MaxSteps + speedBonus;
                    if (maxSteps <= 0L) continue;
                    if (maxSteps > board.Count) return activeNodes;
                    int stepCap = (int)maxSteps;

                    if (restrictToActorEllipse)
                    {
                        int dDirect = toCandField.GetDistance(m.CurrentLandId);
                        if (dDirect == int.MaxValue || dDirect > stepCap) continue;
                        var fwd = ComputeForwardDistancesWithin(board, m.CurrentLandId, stepCap);
                        foreach (var kv in fwd)
                        {
                            int dToActor = toCandField.GetDistance(kv.Key);
                            if (dToActor != int.MaxValue && kv.Value + dToActor <= stepCap)
                            {
                                if (kv.Key != candidateLandId || earlierSeat)
                                    relevant.Add(kv.Key);
                            }
                        }
                    }
                    else
                    {
                        var reachable = CollectDirectedNeighborhood(board, m.CurrentLandId, stepCap, -1);
                        foreach (int t in reachable) relevant.Add(t);
                    }
                }

                // Always keep one outside representative tile (unreachable by any monster) if one exists.
                int outsideRep = -1;
                for (int ni = activeNodes.Count - 1; ni >= 0; ni--)
                {
                    if (!relevant.Contains(activeNodes[ni]))
                    {
                        outsideRep = activeNodes[ni];
                        break;
                    }
                }
                if (outsideRep >= 0) relevant.Add(outsideRep);
                if (relevant.Count > 0 && relevant.Count < activeNodes.Count)
                {
                    var compressed = new List<int>(relevant);
                    compressed.Sort();
                    return compressed;
                }
            }

            return activeNodes;
        }

        private static Dictionary<int, int> ComputeForwardDistancesWithin(BoardGraph board, int origin, int maxSteps)
        {
            var dist = new Dictionary<int, int>(32);
            if (board == null || !board.Contains(origin) || maxSteps < 0) return dist;
            var q = new Queue<int>();
            dist[origin] = 0;
            q.Enqueue(origin);
            while (q.Count > 0)
            {
                int cur = q.Dequeue();
                int d = dist[cur];
                if (d >= maxSteps) continue;
                var nbs = board.GetValidNeighbors(cur);
                if (nbs == null) continue;
                for (int i = 0; i < nbs.Count; i++)
                {
                    int nb = nbs[i];
                    if (!dist.ContainsKey(nb))
                    {
                        dist[nb] = d + 1;
                        q.Enqueue(nb);
                    }
                }
            }
            return dist;
        }

        [ThreadStatic]
        private static bool s_insideTeammateBornSplit;

        /// <summary>
        /// v1.4.1 (S1–S5): Holds unplaced living teammates fixed at concrete board tiles OUTSIDE pursuit, skill,
        /// Crane, Piñata, and portal evaluation using exact symmetry quotients and lossless tile compression
        /// whenever the compressed quotient fits within budget (&lt;= 256, or &lt;= 64 with large unknown HPs).
        /// </summary>
        private static LandingTileThreatSummary TryEvaluateUnplacedTeammatePlacementSplitV2(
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
            int mapId,
            IReadOnlyDictionary<int, int> tileBrewHealTotals,
            IReadOnlyDictionary<int, int> tileLandTypes,
            int? overrideBrewHeal,
            bool suppressLandTypeEffects)
        {
            // The outer placement pass already priced the full Born product. Fixing a
            // single assignment inside that split must not reopen rejected enumeration.
            if (s_insideTeammateBornSplit) return null;
            if (board == null || players == null || eligibleMonsters == null || eligibleMonsters.Count == 0)
                return null;

            var unplacedIndices = new List<int>(4);
            bool anyLargeUnknownHp = false;
            bool hasLonelyBoss = HasAnyLonelyBoss(eligibleMonsters);
            for (int pi = 0; pi < players.Count; pi++)
            {
                var p = players[pi];
                if (p == null || !p.IsAlive || p.IsConfirmedAbsent || p.IsPresenceQuarantined) continue;
                if (!p.HasHp && (p.MaxHp <= 0 || p.MaxHp > 24)) anyLargeUnknownHp = true;
                if (pi == localPlayerIdx) continue;
                if (!board.Contains(p.LandId) &&
                    (p.IsTargetable || p.CanBeAttacked || p.IsSkillTargetable ||
                     p.HeroId == MonsterDiceModel.HeroIdPartner306 ||
                     IsPlayerSpecialMonsterTarget(eligibleMonsters, p.PlayerId) ||
                     hasLonelyBoss))
                {
                    unplacedIndices.Add(pi);
                }
            }
            if (unplacedIndices.Count == 0) return null;

            var activeNodes = new List<int>(64);
            foreach (var node in board.ActiveNodes()) activeNodes.Add(node.Id);
            if (activeNodes.Count == 0) return null;
            activeNodes.Sort();

            bool hasDdOrHp = HasAnyDirectDamageOrHpSensitiveMonster(eligibleMonsters);
            bool hasThief = HasAnyThiefMonster(eligibleMonsters);
            var actor = players[localPlayerIdx];
            bool hasReachablePursuitFork = HasAnyReachablePursuitFork(
                board, eligibleMonsters, actor, candidateSpec.LandId, difficulty, tileLandTypes, suppressLandTypeEffects);

            // Group isomorphic unplaced teammates so m identical teammates over n tiles enumerate C(n+m-1, m) multisets.
            var groupMap = new Dictionary<string, (List<int> Indices, List<int> Domain)>(StringComparer.Ordinal);
            var groups = new List<(List<int> Indices, List<int> Domain)>(unplacedIndices.Count);
            for (int ui = 0; ui < unplacedIndices.Count; ui++)
            {
                int pi = unplacedIndices[ui];
                var tm = players[pi];
                string symKey = BuildUnplacedSymmetryKey(tm, actor, localPlayerId, eligibleMonsters, hasDdOrHp, hasThief, hasReachablePursuitFork);
                if (!groupMap.TryGetValue(symKey, out var grp))
                {
                    var dom = BuildExactTileDomainForUnplacedTeammate(
                        board, eligibleMonsters, players, actor, localPlayerId, candidateSpec.LandId,
                        tm, activeNodes, difficulty, tileLandTypes, suppressLandTypeEffects);
                    grp = (new List<int>(2), dom);
                    groupMap[symKey] = grp;
                    groups.Add(grp);
                }
                grp.Indices.Add(pi);
            }

            long maxProduct = (anyLargeUnknownHp && hasDdOrHp) ? 64L : 256L;
            // v1.4.1 (Re-review #5 #2 + #6): Account for nested unknown-actor-Born and unknown-teammate-Born splits
            // so placement enumeration NEVER nests 256 x 256 or 136 x 64 evaluations!
            var splitKnownBorns = CollectKnownBornTiles(board, tileStops);
            long actorBornFactor = EstimateNestedActorBornFactor(
                board, eligibleMonsters, actor, candidateSpec.LandId, difficulty,
                splitKnownBorns, activeNodes.Count, tileLandTypes, suppressLandTypeEffects);
            long nestedTmBornFactor = 1L;
            bool exilePossible = CanAnyPossibleArchmage1078ExileActor(board, eligibleMonsters, includeUnplaced: true);
            if (splitKnownBorns != null && splitKnownBorns.Count > 1 && (exilePossible || HasAnyPossibleCraneCaster(eligibleMonsters, difficulty)))
            {
                for (int pi = 0; pi < players.Count; pi++)
                {
                    if (pi == localPlayerIdx) continue;
                    var tm = players[pi];
                    if (tm == null || !tm.IsAlive || tm.IsConfirmedAbsent || tm.IsPresenceQuarantined || !tm.IsSkillTargetable) continue;
                    if (tm.BornLandId >= 0 && board.Contains(tm.BornLandId)) continue;
                    if (!exilePossible && board.Contains(tm.LandId) && !CanAnyPossibleCraneReachTile(board, eligibleMonsters, difficulty, tm.LandId))
                        continue;
                    if (nestedTmBornFactor > 64L / splitKnownBorns.Count) { nestedTmBornFactor = 64L; break; }
                    nestedTmBornFactor *= splitKnownBorns.Count;
                }
            }
            long combinedNestedFactor = actorBornFactor > (maxProduct / Math.Max(1L, nestedTmBornFactor))
                ? maxProduct
                : actorBornFactor * Math.Max(1L, nestedTmBornFactor);
            maxProduct = Math.Max(1L, maxProduct / Math.Max(1L, combinedNestedFactor));
            long totalProduct = 1L;
            for (int gi = 0; gi < groups.Count; gi++)
            {
                long grpWays = BinomialWithReplacementCapped(groups[gi].Domain.Count, groups[gi].Indices.Count, maxProduct);
                if (grpWays == 0L || grpWays > maxProduct || totalProduct > (maxProduct / grpWays))
                    return null;
                totalProduct *= grpWays;
                if (totalProduct > maxProduct) return null;
            }

            var orderedStates = new MonsterState[eligibleMonsters.Count];
            for (int i = 0; i < eligibleMonsters.Count; i++) orderedStates[i] = eligibleMonsters[i].EvalState;

            var placementSummaries = new List<LandingTileThreatSummary>((int)totalProduct);
            var placedPlayers = new List<TrackedPlayer>(players.Count);
            for (int pi = 0; pi < players.Count; pi++) placedPlayers.Add(players[pi]);

            void RecurseGroup(int gIdx, int memberIdx, int startTileIdx)
            {
                if (gIdx == groups.Count)
                {
                    placementSummaries.Add(EvaluateSingleCandidateInternal(
                        board, eligibleMonsters, placedPlayers, localPlayerIdx, localPlayerId, candidateSpec,
                        maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                        difficulty, isTeammateActor, actorDisplayLabel, tileStops, mapId,
                        tileBrewHealTotals, tileLandTypes, overrideBrewHeal, suppressLandTypeEffects));
                    return;
                }
                var grp = groups[gIdx];
                if (memberIdx == grp.Indices.Count)
                {
                    RecurseGroup(gIdx + 1, 0, 0);
                    return;
                }
                int pi = grp.Indices[memberIdx];
                var origTm = players[pi];
                var dom = grp.Domain;
                for (int ti = startTileIdx; ti < dom.Count; ti++)
                {
                    placedPlayers[pi] = ClonePlayerAtLand(origTm, dom[ti], isAliveOverride: true);
                    RecurseGroup(gIdx, memberIdx + 1, ti);
                }
                placedPlayers[pi] = origTm;
            }

            RecurseGroup(0, 0, 0);
            if (placementSummaries.Count == 0) return null;
            if (placementSummaries.Count == 1) return placementSummaries[0];

            return CombineUnknownActorBornSummaries(
                placementSummaries, board, orderedStates, players[localPlayerIdx], candidateSpec, new List<int>(0),
                difficulty, maxDisplayEntries, isTeammateActor, actorDisplayLabel,
                bornSignatureBudgetExceeded: false, players, CollectKnownBornTiles(board, tileStops),
                tileStops, tileBrewHealTotals, tileLandTypes,
                isDifficultyMerge: false, mergeUnresolvedNote: "队友位置待确认", preserveActorKnownBorn: true);
        }

        private static long EstimateNestedActorBornFactor(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            TrackedPlayer actor,
            int candidateLandId,
            int difficulty,
            List<int> knownBornTiles,
            int activeBoardCount,
            IReadOnlyDictionary<int, int> tileLandTypes,
            bool suppressLandTypeEffects)
        {
            if (board == null || actor == null || !actor.IsSkillTargetable) return 1L;
            if (actor.BornLandId >= 0 && board.Contains(actor.BornLandId)) return 1L;
            if (knownBornTiles != null && knownBornTiles.Count == 1) return 1L;

            bool actorCanBeTeleported =
                CanAnyPossibleCraneReachLand(board, eligibleMonsters, difficulty, candidateLandId, includeUnplacedCranes: true) ||
                CanAnyPossibleArchmage1078ExileActor(board, eligibleMonsters, includeUnplaced: true);
            if (!actorCanBeTeleported && !suppressLandTypeEffects &&
                tileLandTypes != null &&
                tileLandTypes.TryGetValue(candidateLandId, out int candLt) &&
                candLt == LandingEvaluationContext.LandTypePortal)
            {
                foreach (var kv in tileLandTypes)
                {
                    if (kv.Value == LandingEvaluationContext.LandTypePortal && kv.Key != candidateLandId &&
                        CanAnyPossibleCraneReachLand(board, eligibleMonsters, difficulty, kv.Key, includeUnplacedCranes: true))
                    {
                        actorCanBeTeleported = true;
                        break;
                    }
                }
            }
            if (!actorCanBeTeleported) return 1L;
            return (knownBornTiles != null && knownBornTiles.Count > 0)
                ? knownBornTiles.Count
                : Math.Max(1L, Math.Min(activeBoardCount, 256));
        }

        /// <summary>
        /// v1.4.1 (S5): Fixes small known Born sets for living skill-targetable teammates who can be teleported by a
        /// possible Crane caster OUTSIDE all subsequent monster evaluations so every monster observes the same Born tile!
        /// </summary>
        private static LandingTileThreatSummary TryEvaluateUnknownTeammateBornSplit(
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
            int mapId,
            IReadOnlyDictionary<int, int> tileBrewHealTotals,
            IReadOnlyDictionary<int, int> tileLandTypes,
            int? overrideBrewHeal,
            bool suppressLandTypeEffects)
        {
            if (board == null || players == null || eligibleMonsters == null || eligibleMonsters.Count == 0)
                return null;
            bool hasPossibleCrane = HasAnyPossibleCraneCaster(eligibleMonsters, difficulty);
            bool hasPossibleArchmageExile = CanAnyPossibleArchmage1078ExileActor(board, eligibleMonsters, includeUnplaced: true);
            if (!hasPossibleCrane && !hasPossibleArchmageExile)
                return null;

            var knownBornTiles = CollectKnownBornTiles(board, tileStops);
            if (knownBornTiles == null || knownBornTiles.Count == 0)
                return null;

            var unkBornIndices = new List<int>(4);
            int unplacedSkillTmCount = 0;
            for (int pi = 0; pi < players.Count; pi++)
            {
                if (pi == localPlayerIdx) continue;
                var tm = players[pi];
                if (tm == null || !tm.IsAlive || tm.IsConfirmedAbsent || tm.IsPresenceQuarantined) continue;
                if (!tm.IsSkillTargetable) continue;
                if (!board.Contains(tm.LandId)) unplacedSkillTmCount++;
                if (tm.BornLandId >= 0 && board.Contains(tm.BornLandId)) continue;
                // Only split teammates that at least one possible Crane or 1078 Exile can actually hit!
                if (board.Contains(tm.LandId) &&
                    !hasPossibleArchmageExile &&
                    !CanAnyPossibleCraneReachTile(board, eligibleMonsters, difficulty, tm.LandId))
                    continue;
                unkBornIndices.Add(pi);
            }
            if (unkBornIndices.Count == 0) return null;

            // v1.4.1 (Re-review #6): Account for nested actor-Born enumeration AND unplaced-teammate Crane hit/miss
            // branching inside each teammate-Born assignment so combined work never explodes past 64 evaluations!
            const long MaxBornSplitProduct = 64L;
            long actorBornFactor = EstimateNestedActorBornFactor(
                board, eligibleMonsters, players[localPlayerIdx], candidateSpec.LandId, difficulty,
                knownBornTiles, board.Count, tileLandTypes, suppressLandTypeEffects);
            long craneSubsetFactor = unplacedSkillTmCount > 0 ? (1L << Math.Min(4, unplacedSkillTmCount)) : 1L;
            long combinedWork = actorBornFactor;
            if (combinedWork > MaxBornSplitProduct / craneSubsetFactor) return null;
            combinedWork *= craneSubsetFactor;

            long totalProduct = 1L;
            for (int i = 0; i < unkBornIndices.Count; i++)
            {
                if (combinedWork > MaxBornSplitProduct / knownBornTiles.Count) return null;
                combinedWork *= knownBornTiles.Count;
                totalProduct *= knownBornTiles.Count;
                if (combinedWork > MaxBornSplitProduct) return null;
            }

            var orderedStates = new MonsterState[eligibleMonsters.Count];
            for (int i = 0; i < eligibleMonsters.Count; i++) orderedStates[i] = eligibleMonsters[i].EvalState;

            var bornSummaries = new List<LandingTileThreatSummary>((int)totalProduct);
            var bornPlayers = new List<TrackedPlayer>(players.Count);
            for (int pi = 0; pi < players.Count; pi++) bornPlayers.Add(players[pi]);

            void Recurse(int depth)
            {
                if (depth == unkBornIndices.Count)
                {
                    bornSummaries.Add(EvaluateSingleCandidateInternal(
                        board, eligibleMonsters, bornPlayers, localPlayerIdx, localPlayerId, candidateSpec,
                        maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                        difficulty, isTeammateActor, actorDisplayLabel, tileStops, mapId,
                        tileBrewHealTotals, tileLandTypes, overrideBrewHeal, suppressLandTypeEffects));
                    return;
                }
                int pi = unkBornIndices[depth];
                var origTm = players[pi];
                for (int bi = 0; bi < knownBornTiles.Count; bi++)
                {
                    bornPlayers[pi] = ClonePlayerAtLand(origTm, origTm.LandId, isAliveOverride: true, bornLandOverride: knownBornTiles[bi]);
                    Recurse(depth + 1);
                }
                bornPlayers[pi] = origTm;
            }

            bool wasInside = s_insideTeammateBornSplit;
            s_insideTeammateBornSplit = true;
            try { Recurse(0); }
            finally { s_insideTeammateBornSplit = wasInside; }
            if (bornSummaries.Count == 0) return null;
            if (bornSummaries.Count == 1) return bornSummaries[0];

            return CombineUnknownActorBornSummaries(
                bornSummaries, board, orderedStates, players[localPlayerIdx], candidateSpec, new List<int>(0),
                difficulty, maxDisplayEntries, isTeammateActor, actorDisplayLabel,
                bornSignatureBudgetExceeded: false, players, knownBornTiles,
                tileStops, tileBrewHealTotals, tileLandTypes,
                isDifficultyMerge: false, mergeUnresolvedNote: "队友传送落点待确认", preserveActorKnownBorn: true);
        }

        /// <summary>
        /// v1.4.1 (S4 + Re-review #6): When direct-damage surviving histories strictly constrain one or more initially
        /// unplaced living teammates to a small finite tile set, evaluates monster movement ONLY across those surviving
        /// placements AND widens any remaining unconstrained unknown-position teammates inside each constrained placement!
        /// </summary>
        private static bool TryEvaluateConstrainedSurvivingMovement(
            BoardGraph board,
            int monsterIdx,
            EligibleMonsterEval item,
            MonsterStepDistribution dist,
            int effectiveActorLandId,
            TrackedPlayer origSelf,
            List<TrackedPlayer> trackedTeammates,
            List<TrackedPlayer> statePlayers,
            List<TrackedPlayer> ddTeammates,
            int localPlayerIdx,
            long localPlayerId,
            SkillSimulationState wState,
            IReadOnlyList<int> knownBornTiles,
            string skillProvenanceNote,
            Dictionary<long, List<int>> survivingConstrainedTiles,
            out LandingMonsterThreatEntry constrainedEntry,
            out FirstContactEvaluation repEval,
            out bool fbLoweredMin,
            out bool fbUpperIncomplete,
            out bool fbTruncated,
            out bool fbAffectedByUnknown,
            ref List<(int MonsterIdx, TrackedPlayer Teammate, int Tile)> fallbackLowerWitnesses)
        {
            constrainedEntry = null;
            repEval = null;
            fbLoweredMin = false;
            fbUpperIncomplete = false;
            fbTruncated = false;
            fbAffectedByUnknown = false;
            if (survivingConstrainedTiles == null || survivingConstrainedTiles.Count == 0 ||
                board == null || item.EvalState == null || ddTeammates == null || !board.Contains(effectiveActorLandId))
                return false;

            var constrainedList = new List<(int DdIdx, TrackedPlayer Tm, List<int> Tiles)>(2);
            var constrainedIds = new HashSet<long>();
            long prod = 1L;
            const long MaxConstrainedProduct = 32L;
            for (int ti = 0; ti < ddTeammates.Count; ti++)
            {
                var tm = ddTeammates[ti];
                if (tm == null || !tm.IsAlive || tm.IsConfirmedAbsent || tm.IsPresenceQuarantined) continue;
                if (board.Contains(tm.LandId)) continue;
                if (!tm.IsTargetable && !tm.CanBeAttacked && !IsPlayerSpecialMonsterTarget(item.EvalState, tm.PlayerId)) continue;
                if (survivingConstrainedTiles.TryGetValue(tm.PlayerId, out var tiles) && tiles != null && tiles.Count > 0)
                {
                    if (prod > MaxConstrainedProduct / tiles.Count) return false;
                    prod *= tiles.Count;
                    if (prod > MaxConstrainedProduct) return false;
                    constrainedList.Add((ti, tm, tiles));
                    constrainedIds.Add(tm.PlayerId);
                }
            }
            if (constrainedList.Count == 0) return false;

            bool hasUnconstrainedUnknown = false;
            int trackedCount = trackedTeammates != null ? trackedTeammates.Count : 0;
            for (int ti = 0; ti < ddTeammates.Count; ti++)
            {
                var tm = ddTeammates[ti];
                if (tm == null || constrainedIds.Contains(tm.PlayerId) || !tm.IsAlive ||
                    (tm.HasHp && tm.Hp <= 0) || tm.IsConfirmedAbsent || tm.IsPresenceQuarantined)
                    continue;
                if (!tm.IsTargetable && !tm.CanBeAttacked && !IsPlayerSpecialMonsterTarget(item.EvalState, tm.PlayerId)) continue;
                if (ti < trackedCount)
                {
                    if ((wState.AliveTeammatesMask & (1UL << ti)) == 0UL) continue;
                    if (wState.IsTeammateTeleportDestinationUnknown(ti)) { hasUnconstrainedUnknown = true; break; }
                    int eff = LandingThreatSkillSimulator.ResolvePlayerEffectiveLand(board, tm, tm.LandId, wState.IsTeammateTeleported(ti));
                    if (!board.Contains(eff)) { hasUnconstrainedUnknown = true; break; }
                }
                else if (!board.Contains(tm.LandId))
                {
                    hasUnconstrainedUnknown = true;
                    break;
                }
            }

            var baseEvalPlayers = BuildActorAlignedPlayers(statePlayers, localPlayerIdx, localPlayerId, origSelf, effectiveActorLandId);
            LandingMonsterThreatEntry best = null;
            double worstMinP = double.PositiveInfinity;
            double worstMinLog = double.PositiveInfinity;
            bool worstMinPos = true;
            bool worstMinExact = true;
            FirstContactEvaluation bestEval = null;
            bool anyLocLowered = false;
            bool anyLocUpperInc = false;
            bool anyLocTrunc = false;
            bool anyLocAffected = false;
            var localWitnesses = fallbackLowerWitnesses;

            var working = new List<TrackedPlayer>(baseEvalPlayers);
            var workingDd = new List<TrackedPlayer>(ddTeammates);
            void Recurse(int depth, List<TrackedPlayer> curPlayers)
            {
                if (depth == constrainedList.Count)
                {
                    var ev = ComputeFirstContactCached(
                        board, monsterIdx, item.EvalState, curPlayers, localPlayerId, effectiveActorLandId, dist.MaxSteps, collectEncounterGroups: true);
                    var g = BuildGroupedEntry(
                        item, ev, dist, skillProvenanceNote, wState.IsActorTeleported, wState.IsActorTeleportDestinationUnknown, false);
                    if (hasUnconstrainedUnknown)
                    {
                        g = WidenEntryForUnknownPositionTeammatesFallback(
                            board, monsterIdx, item, dist, effectiveActorLandId, origSelf,
                            trackedTeammates, workingDd, curPlayers, localPlayerIdx, localPlayerId,
                            wState, knownBornTiles, g,
                            out bool locLowered, out bool locUpperInc, out bool locTrunc, out bool locAffected,
                            ref localWitnesses);
                        anyLocLowered |= locLowered;
                        anyLocUpperInc |= locUpperInc;
                        anyLocTrunc |= locTrunc;
                        anyLocAffected |= locAffected;
                    }
                    double pMin = g != null ? g.MinAttackProbabilityAcrossReachableStates : 0.0;
                    double logMin = g != null ? g.MinAttackLogProbabilityAcrossReachableStates : double.NegativeInfinity;
                    bool posMin = g != null && g.MinAcrossReachableHasPositiveSupport;
                    bool exactMin = g != null && g.MinAcrossReachableIsExactCertain;
                    if (pMin < worstMinP) worstMinP = pMin;
                    if (logMin < worstMinLog) worstMinLog = logMin;
                    worstMinPos = worstMinPos && posMin;
                    worstMinExact = worstMinExact && exactMin;
                    if (g != null && (best == null || IsStrictlyHigherOutcome(g, best)))
                    {
                        best = g;
                        bestEval = ev;
                    }
                    else if (bestEval == null)
                    {
                        bestEval = ev;
                    }
                    return;
                }
                var (ddIdx, tm, tiles) = constrainedList[depth];
                var origDd = workingDd[ddIdx];
                for (int i = 0; i < tiles.Count; i++)
                {
                    var placedTm = ClonePlayerAtLand(tm, tiles[i], isAliveOverride: true);
                    workingDd[ddIdx] = placedTm;
                    var nextPlayers = ClonePlayersWithTeammateAt(curPlayers, tm, tiles[i]);
                    Recurse(depth + 1, nextPlayers);
                }
                workingDd[ddIdx] = origDd;
            }

            Recurse(0, working);
            fallbackLowerWitnesses = localWitnesses;
            fbLoweredMin = anyLocLowered;
            fbUpperIncomplete = anyLocUpperInc;
            fbTruncated = anyLocTrunc;
            fbAffectedByUnknown = anyLocAffected;
            repEval = bestEval;
            if (best == null)
            {
                constrainedEntry = null;
                return true;
            }
            if (double.IsPositiveInfinity(worstMinP)) worstMinP = best.MinAttackProbabilityAcrossReachableStates;
            if (double.IsPositiveInfinity(worstMinLog)) worstMinLog = best.MinAttackLogProbabilityAcrossReachableStates;
            if (worstMinP < best.MinAttackProbabilityAcrossReachableStates - 1e-12 ||
                (!worstMinPos && best.MinAcrossReachableHasPositiveSupport) ||
                (!worstMinExact && best.MinAcrossReachableIsExactCertain))
            {
                constrainedEntry = CloneEntryWithReduction(best, null, worstMinP, worstMinLog, worstMinPos, minExact: worstMinExact, isReduction: false);
            }
            else
            {
                constrainedEntry = best;
            }
            return true;
        }

        private static bool CanGainCrimeBefore(List<EligibleMonsterEval> monsters, int index)
        {
            for (int i = 0; i < index; i++)
            {
                var m = monsters[i].EvalState;
                if (m != null && m.HeroId == MonsterDiceModel.HeroIdLibraryWarden_1067 &&
                    (!m.RequiresCrimeTarget || !m.HasCompleteBuffInventory) && (!m.HasHp || m.Hp > 0))
                    return true;
            }
            return false;
        }

        private static int ComputeMinPlacedBlockerFreeSteps(
            BoardGraph board,
            MonsterState monster,
            int originLandId,
            int targetLandId,
            long maxSteps,
            List<TrackedPlayer> baseEvalPlayers,
            long localPlayerId)
        {
            if (board == null || monster == null || !board.Contains(originLandId) || !board.Contains(targetLandId) || maxSteps <= 0L)
                return int.MaxValue;
            int stepLimit = (int)Math.Min(maxSteps, int.MaxValue);
            int forcedExit = MonsterPathEngine.GetForcedFirstExit(board, monster);
            HashSet<int> blockedTiles = null;
            if (baseEvalPlayers != null)
            {
                for (int i = 0; i < baseEvalPlayers.Count; i++)
                {
                    var p = baseEvalPlayers[i];
                    if (p == null || p.PlayerId == localPlayerId || !p.IsAlive || (p.HasHp && p.Hp <= 0) ||
                        p.IsConfirmedAbsent || p.IsPresenceQuarantined)
                        continue;
                    if (p.LandId < 0 || !board.Contains(p.LandId) || p.LandId == targetLandId) continue;
                    bool isTaunt = monster.IsTaunted && monster.TauntTargetPlayerId == p.PlayerId;
                    bool crimeOk = !monster.RequiresCrimeTarget || p.CrimeNum > 0 || isTaunt;
                    if (p.CanBeAttacked && crimeOk)
                    {
                        blockedTiles ??= new HashSet<int>();
                        blockedTiles.Add(p.LandId);
                    }
                }
            }
            // Directed arrival matters after a forced departure. Revisiting the
            // start from another edge can be legal, an immediate U-turn cannot.
            var q = new Queue<(int From, int Tile, int Depth)>();
            var visited = new HashSet<(int From, int Tile)>();
            q.Enqueue((-1, originLandId, 0));
            while (q.Count > 0)
            {
                var (from, cur, depth) = q.Dequeue();
                if (depth >= stepLimit) continue;
                var nbs = board.GetValidNeighbors(cur);
                if (nbs == null) continue;
                for (int i = 0; i < nbs.Count; i++)
                {
                    int nb = nbs[i];
                    if (depth == 0 && forcedExit >= 0 && nb != forcedExit) continue;
                    if (depth > 0 && nb == from && !monster.IsTaunted &&
                        !monster.ChasesProblemStudent && !monster.ChasesMandarinDuckMark) continue;
                    if (nb == targetLandId) return depth + 1;
                    if (blockedTiles != null && blockedTiles.Contains(nb)) continue;
                    if (visited.Add((cur, nb)))
                        q.Enqueue((cur, nb, depth + 1));
                }
            }
            return int.MaxValue;
        }

        private static double ComputeMaxReachableRollProbability(
            BoardGraph board,
            MonsterState monster,
            MonsterStepDistribution dist,
            List<TrackedPlayer> baseEvalPlayers,
            long localPlayerId,
            int targetLandId,
            out int minSteps)
        {
            minSteps = int.MaxValue;
            if (board == null || monster == null || !dist.CanMove) return 0.0;
            minSteps = ComputeMinPlacedBlockerFreeSteps(
                board, monster, monster.CurrentLandId, targetLandId, dist.MaxSteps, baseEvalPlayers, localPlayerId);
            if (minSteps == int.MaxValue || (long)minSteps > dist.MaxSteps) return 0.0;
            return Math.Max(0.0, Math.Min(1.0, dist.ProbabilityAtLeast(minSteps)));
        }

        private static LandingMonsterThreatEntry CloneOrBuildConservativeUpperEntry(
            EligibleMonsterEval item,
            MonsterStepDistribution dist,
            LandingMonsterThreatEntry existing,
            int minSteps,
            double conservativeUpperProb,
            double minProb,
            double minLog,
            bool minPos,
            bool evaluatesAfterCraneTeleport,
            string unresolvedNote)
        {
            double up = Math.Max(0.0, Math.Min(1.0, conservativeUpperProb));
            double lo = Math.Max(0.0, Math.Min(up, minProb));
            double upLog = up > 0.0 ? Math.Log(up) : double.NegativeInfinity;
            double loLog = lo > 0.0 ? (double.IsNegativeInfinity(minLog) ? Math.Log(lo) : Math.Min(upLog, minLog)) : double.NegativeInfinity;
            // This is the roll ceiling at the shortest feasible distance, with
            // all path mass assigned there for the upper bound only.
            var bound = new LandingThreatDistanceBreakdown(minSteps, 1.0, up, up, upLog, up > 0.0, false);
            return new LandingMonsterThreatEntry(
                item.EvalState.MonsterId,
                item.DisplayName,
                item.EvalState.ActionOrderRank,
                distanceSteps: minSteps,
                pathProbability: 1.0,
                rollReachProbability: up,
                attackProbability: up,
                logAttackProbability: upLog,
                hasPositiveSupport: up > 0.0,
                isExactCertain: false,
                hasEarlierStackedDefender: false,
                diceMode: dist.Mode,
                netMoveModifier: dist.NetModifier,
                distanceBreakdowns: new[] { bound },
                minAttackProbabilityAcrossReachableStates: lo,
                hasEarlierCombatReduction: false,
                reductionConditionTeammatesLabel: null,
                baselineIsExactCertain: false,
                minAttackLogProbabilityAcrossReachableStates: loLog,
                minAcrossReachableHasPositiveSupport: minPos && lo > 0.0,
                minAcrossReachableIsExactCertain: false,
                hasUnresolvedCombatState: true,
                unresolvedStateNote: unresolvedNote,
                skillProvenanceNote: existing?.SkillProvenanceNote,
                evaluatesAfterCraneTeleport: evaluatesAfterCraneTeleport)
            {
                SourceMonsterIndex = item.SourceMonsterIndex,
                CustomActionLabel = existing?.CustomActionLabel
            };
        }

        private static bool IsMonsterLockedToPlacedTarget(MonsterState ms, List<TrackedPlayer> baseEvalPlayers, BoardGraph board)
        {
            if (ms == null || baseEvalPlayers == null || board == null) return false;
            long lockId = (ms.IsTaunted && ms.TauntTargetPlayerId != 0L)
                ? ms.TauntTargetPlayerId
                : (ms.BossTargetPlayerId != 0L ? ms.BossTargetPlayerId : 0L);
            if (lockId == 0L) return false;
            for (int i = 0; i < baseEvalPlayers.Count; i++)
            {
                var p = baseEvalPlayers[i];
                if (p != null && p.PlayerId == lockId && p.IsAlive && (!p.HasHp || p.Hp > 0) &&
                    !p.IsConfirmedAbsent && !p.IsPresenceQuarantined && board.Contains(p.LandId))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// v1.4.1 (P1 + S1): Exact directed-triangle-inequality &amp; fork-shielding inert-tile bound for single-teammate
        /// fallback probing. Returns null (full board) whenever any reachable mid-walk fork could cascade to a distant tile;
        /// otherwise returns a strictly lossless active tile set outside which <paramref name="repTm"/> can neither block
        /// combat nor alter any mid-walk fork decision.
        /// </summary>
        private static HashSet<int> TryComputeExactActiveProbeZone(
            BoardGraph board,
            MonsterState monster,
            long maxSteps,
            TrackedPlayer repTm,
            bool canAttract,
            List<TrackedPlayer> baseEvalPlayers)
        {
            if (board == null || monster == null || repTm == null || !board.Contains(monster.CurrentLandId))
                return null;
            if (monster.IsThief || maxSteps <= 0L || maxSteps > 64L)
                return null;
            int stepCap = (int)maxSteps;
            bool repIsTauntOrBoss =
                (monster.IsTaunted && monster.TauntTargetPlayerId == repTm.PlayerId) ||
                (monster.BossTargetPlayerId != 0L && monster.BossTargetPlayerId == repTm.PlayerId);
            if (repIsTauntOrBoss)
                return null;
            if (!canAttract)
            {
                // Pure blocker cannot change pursuit routing; it can only stop the monster on a reachable tile <= stepCap.
                return CollectDirectedNeighborhood(board, monster.CurrentLandId, stepCap, -1);
            }
            if (monster.ChasesProblemStudent || monster.ChasesMandarinDuckMark)
                return null;

            // Enumerate all reachable mid-walk fork states (v, incoming) at depth <= stepCap - 1.
            // If zero reachable mid-walk forks exist, pursuit routing cannot depend on repTm's tile!
            var reachableBeforeLast = ComputeForwardDistancesWithin(board, monster.CurrentLandId, stepCap - 1);
            var forkStates = new List<(int ForkTile, int IncomingTile)>();
            if (board.GetValidNeighbors(monster.CurrentLandId).Count >= 2)
            {
                if (monster.FromLandId < 0 || !board.Contains(monster.FromLandId))
                {
                    if (monster.IsCurrentlyMovingMidTurn && !monster.JustFoughtOnCurrentFork)
                        return null;
                    forkStates.Add((monster.CurrentLandId, -1));
                }
                else if (board.GetForwardNeighbors(monster.CurrentLandId, monster.FromLandId).Count >= 2)
                {
                    forkStates.Add((monster.CurrentLandId, monster.FromLandId));
                }
            }
            foreach (var kv in reachableBeforeLast)
            {
                int u = kv.Key;
                if (kv.Value > stepCap - 2) continue;
                var nbrs = board.GetValidNeighbors(u);
                if (nbrs == null) continue;
                for (int ni = 0; ni < nbrs.Count; ni++)
                {
                    int v = nbrs[ni];
                    if (board.GetForwardNeighbors(v, u).Count >= 2)
                        forkStates.Add((v, u));
                }
            }
            if (forkStates.Count == 0)
            {
                return CollectDirectedNeighborhood(board, monster.CurrentLandId, stepCap, -1);
            }

            // Every reachable fork (v, inc) must be strictly shielded by an equal-or-higher-priority placed target p
            // with d(v, p) >= 1 and zero U-turn lots (unless top-target-only crime monster) so EvaluateMidWalkFork never cascades!
            var placedRefFields = new List<ShortestPathField>(4);
            if (baseEvalPlayers != null)
            {
                for (int i = 0; i < baseEvalPlayers.Count; i++)
                {
                    var p = baseEvalPlayers[i];
                    if (p == null || p.PlayerId == repTm.PlayerId || !p.IsAlive || (p.HasHp && p.Hp <= 0) ||
                        p.IsConfirmedAbsent || p.IsPresenceQuarantined || !p.IsTargetable || !board.Contains(p.LandId))
                        continue;
                    if (monster.RequiresCrimeTarget && p.CrimeNum <= 0) continue;
                    placedRefFields.Add(board.ComputeShortestPathsTo(p.LandId));
                }
            }
            if (placedRefFields.Count == 0) return null;

            int maxShieldDist = 0;
            for (int si = 0; si < forkStates.Count; si++)
            {
                int v = forkStates[si].ForkTile;
                int inc = forkStates[si].IncomingTile;
                bool incIsNeighbor = board.IsValidNeighbor(v, inc);
                int bestShieldD = int.MaxValue;
                for (int fi = 0; fi < placedRefFields.Count; fi++)
                {
                    var field = placedRefFields[fi];
                    int dv = field.GetDistance(v);
                    if (dv <= 0 || dv == int.MaxValue) continue;
                    if (!monster.RequiresCrimeTarget && incIsNeighbor && field.GetDistance(inc) == dv - 1)
                        continue;
                    if (dv < bestShieldD) bestShieldD = dv;
                }
                if (bestShieldD == int.MaxValue) return null;
                if (bestShieldD > maxShieldDist) maxShieldDist = bestShieldD;
            }
            long totalRadius = (long)stepCap + maxShieldDist;
            if (totalRadius >= board.Count) return null;
            return CollectDirectedNeighborhood(board, monster.CurrentLandId, (int)totalRadius, -1);
        }

        /// <summary>
        /// v1.4.1 (S1 + S3 BFS-depth + P1): Prioritizes (1) exact reachability ellipse {u : d(m,u) + d(u,actor) &lt;= maxSteps},
        /// (2) actor depth-3 neighborhood, (3) monster depth-3 neighborhood, and (4) remaining feasible active-zone tiles
        /// up to <paramref name="maxProbeCap"/>, accurately reporting <paramref name="truncated"/> when any potentially active
        /// tile is omitted.
        /// </summary>
        private static List<int> BuildFallbackCandidateTiles(
            BoardGraph board,
            MonsterState monster,
            TrackedPlayer repTm,
            bool canAttract,
            List<TrackedPlayer> baseEvalPlayers,
            int effectiveActorLandId,
            long maxSteps,
            bool isUnkBorn,
            IReadOnlyList<int> knownBornTiles,
            int[] missedCraneLands,
            int maxProbeCap,
            out bool truncated)
        {
            truncated = false;
            if (isUnkBorn && knownBornTiles != null && knownBornTiles.Count > 0)
            {
                var bornCands = new List<int>(knownBornTiles.Count);
                for (int bi = 0; bi < knownBornTiles.Count; bi++)
                {
                    int bt = knownBornTiles[bi];
                    if (board.Contains(bt) && !bornCands.Contains(bt)) bornCands.Add(bt);
                }
                return bornCands;
            }

            int monsterLandId = monster != null ? monster.CurrentLandId : -1;
            var exactActiveZone = !isUnkBorn
                ? TryComputeExactActiveProbeZone(board, monster, maxSteps, repTm, canAttract, baseEvalPlayers)
                : null;
            int initCap = exactActiveZone != null
                ? Math.Min(maxProbeCap, Math.Max(8, exactActiveZone.Count))
                : Math.Min(maxProbeCap, Math.Max(32, board.Count));
            var tiles = new List<int>(initCap);
            var seen = new HashSet<int>();
            bool isTruncated = false;
            bool subjectToMissedCranes = !isUnkBorn &&
                                         (repTm == null || repTm.IsSkillTargetable) &&
                                         missedCraneLands != null && missedCraneLands.Length > 0;
            HashSet<int> excludedByMissedCranes = subjectToMissedCranes
                ? LandingThreatSkillSimulator.CollectDirectedReachableWithin(
                    board, missedCraneLands, MonsterDiceModel.CraneTeleportRange)
                : null;
            bool TryAddTile(int t)
            {
                if (!board.Contains(t) || !seen.Add(t)) return false;
                if (exactActiveZone != null && !exactActiveZone.Contains(t)) return false;
                if (excludedByMissedCranes != null && excludedByMissedCranes.Contains(t))
                    return false;
                if (tiles.Count < maxProbeCap)
                {
                    tiles.Add(t);
                    return true;
                }
                isTruncated = true;
                return false;
            }

            // Priority 1: Exact reachability ellipse {u : d(m, u) + d(u, actor) <= stepCap},
            // sorted by ASCENDING distance to actor so shared bottlenecks next to the actor are NEVER starved by witness caps!
            int stepCap = (int)Math.Min(maxSteps, 64L);
            if (board.Contains(monsterLandId) && board.Contains(effectiveActorLandId) && stepCap > 0)
            {
                var toActor = board.ComputeShortestPathsTo(effectiveActorLandId);
                var fromMonster = ComputeForwardDistancesWithin(board, monsterLandId, stepCap);
                var ellipse = new List<(int DistToActor, int Tile)>(Math.Min(fromMonster.Count, 32));
                foreach (var kv in fromMonster)
                {
                    int dToActor = toActor.GetDistance(kv.Key);
                    if (dToActor != int.MaxValue && kv.Value + dToActor <= stepCap)
                        ellipse.Add((dToActor, kv.Key));
                }
                ellipse.Sort((a, b) =>
                {
                    int cmp = a.DistToActor.CompareTo(b.DistToActor);
                    return cmp != 0 ? cmp : a.Tile.CompareTo(b.Tile);
                });
                for (int i = 0; i < ellipse.Count; i++) TryAddTile(ellipse[i].Tile);
            }

            void EnqueueNeighborhood(int root, int maxDepth)
            {
                if (!board.Contains(root)) return;
                var q = new Queue<(int Tile, int Depth)>();
                var localVisited = new HashSet<int> { root };
                TryAddTile(root);
                q.Enqueue((root, 0));
                while (q.Count > 0)
                {
                    var (cur, depth) = q.Dequeue();
                    if (depth >= maxDepth) continue;
                    var nbrs = board.GetValidNeighbors(cur);
                    if (nbrs == null) continue;
                    for (int ni = 0; ni < nbrs.Count; ni++)
                    {
                        int nb = nbrs[ni];
                        if (!localVisited.Add(nb)) continue;
                        TryAddTile(nb);
                        q.Enqueue((nb, depth + 1));
                    }
                }
            }

            // Priority 2 & 3: Actor and monster neighborhoods (depth 3)
            EnqueueNeighborhood(effectiveActorLandId, maxDepth: 3);
            if (board.Contains(monsterLandId))
                EnqueueNeighborhood(monsterLandId, maxDepth: 3);

            // Priority 4: Remaining potentially active tiles (complete scan up to maxProbeCap; marks truncated if exceeded!)
            if (exactActiveZone != null)
            {
                var remaining = new List<int>(Math.Max(0, exactActiveZone.Count - seen.Count));
                foreach (int id in exactActiveZone)
                {
                    if (!seen.Contains(id)) remaining.Add(id);
                }
                remaining.Sort();
                for (int i = 0; i < remaining.Count; i++) TryAddTile(remaining[i]);
            }
            else
            {
                var remaining = new List<int>(Math.Max(0, board.Count - seen.Count));
                foreach (var node in board.ActiveNodes())
                {
                    if (!seen.Contains(node.Id)) remaining.Add(node.Id);
                }
                remaining.Sort();
                for (int i = 0; i < remaining.Count; i++) TryAddTile(remaining[i]);
            }
            truncated = isTruncated;
            return tiles;
        }

        /// <summary>
        /// v1.4.1 (S2, S3, S5): MRV-ordered bounded backtracking over concrete unplaced-teammate placements.
        /// Eliminates the 3-round greedy trap, global 48-witness starvation, single-entry multi-blocker bypass,
        /// and false 100% certainty on truncated search while computing joint survival and expected attacks
        /// on the exact same legal placement.
        /// </summary>
        private static void ApplyMultiEntryUnplacedFallbackLowerBoundV2(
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
            int candidateLandId,
            SkillSimulationState initialState,
            int difficulty,
            IReadOnlyList<int> knownBornTiles,
            DirectDamageStepFeedback[] dpDdSteps,
            List<(int MonsterIdx, TrackedPlayer Teammate, int Tile)> fallbackLowerWitnesses,
            bool anyFallbackTileOrWitnessTruncated,
            bool hasActorPreMoveLethalOrSkillBranching,
            ref double maxSurvivalAcrossHistories,
            ref bool allHistoriesGuaranteedHit,
            ref bool allHistoriesHavePositiveHit,
            ref double minExpectedAttacksWitness,
            ref bool hasExpectedAttacksWitness,
            out bool lowerSearchIncomplete)
        {
            lowerSearchIncomplete = false;
            if (fallbackLowerWitnesses == null || fallbackLowerWitnesses.Count == 0) return;
            bool hasAnyCrane = HasAnyPossibleCraneCaster(eligibleMonsters, difficulty);
            bool hasAnySpeedBuff = HasAnySpeedBuffCaster(eligibleMonsters, difficulty);

            var unplacedPool = new List<TrackedPlayer>(4);
            var poolSeenIds = new HashSet<long>();
            if (ddTeammates != null)
            {
                for (int ti = 0; ti < ddTeammates.Count; ti++)
                {
                    var tm = ddTeammates[ti];
                    if (tm == null || !tm.IsAlive || (tm.HasHp && tm.Hp <= 0) ||
                        tm.IsConfirmedAbsent || tm.IsPresenceQuarantined ||
                        board.Contains(tm.LandId) ||
                        (!tm.CanBeAttacked && !tm.IsTargetable && !IsPlayerSpecialMonsterTarget(eligibleMonsters, tm.PlayerId)))
                        continue;
                    if (poolSeenIds.Add(tm.PlayerId)) unplacedPool.Add(tm);
                }
            }
            for (int wi = 0; wi < fallbackLowerWitnesses.Count; wi++)
            {
                var tm = fallbackLowerWitnesses[wi].Teammate;
                if (tm != null && !board.Contains(tm.LandId) && poolSeenIds.Add(tm.PlayerId))
                    unplacedPool.Add(tm);
            }
            if (unplacedPool.Count == 0) return;

            var monsterWitnessTiles = new Dictionary<int, List<int>>(4);
            var allWitnessTileSet = new HashSet<int>();
            for (int wi = 0; wi < fallbackLowerWitnesses.Count; wi++)
            {
                var (mIdx, _, tile) = fallbackLowerWitnesses[wi];
                if (!board.Contains(tile)) continue;
                allWitnessTileSet.Add(tile);
                if (!monsterWitnessTiles.TryGetValue(mIdx, out var mtList))
                {
                    mtList = new List<int>(8);
                    monsterWitnessTiles[mIdx] = mtList;
                }
                if (!mtList.Contains(tile)) mtList.Add(tile);
            }
            if (allWitnessTileSet.Count == 0) return;

            bool CanTmAffectMonster(int mIdx, TrackedPlayer tm)
            {
                if (mIdx < 0 || mIdx >= eligibleMonsters.Count || tm == null) return false;
                var ms = eligibleMonsters[mIdx].EvalState;
                if (ms == null) return false;
                bool isTaunt = ms.IsTaunted && ms.TauntTargetPlayerId == tm.PlayerId;
                bool isBoss = IsActiveBossTarget(ms, tm.PlayerId);
                bool crimeOk = !ms.RequiresCrimeTarget || tm.CrimeNum > 0 || isTaunt || CanGainCrimeBefore(eligibleMonsters, mIdx);
                return isBoss || (crimeOk && (tm.CanBeAttacked || tm.IsTargetable));
            }

            bool anyForkForPool = HasAnyReachablePursuitFork(board, eligibleMonsters, origSelf, candidateLandId, difficulty, null, suppressLandTypeEffects: true);

            (bool Tar, bool Blk, bool Crime, bool PMark, bool MMark, bool Earlier, int SlotKey, long Gold, long SpecId, bool CraneTarget, int CraneBorn) GetTmClass(TrackedPlayer tm)
            {
                bool earlier = origSelf != null &&
                    (tm.Slot < origSelf.Slot || (tm.Slot == origSelf.Slot && tm.PlayerId < localPlayerId));
                long specId = IsPlayerSpecialMonsterTarget(eligibleMonsters, tm.PlayerId) ? tm.PlayerId : 0L;
                int slotKey = (tm.IsTargetable && anyForkForPool) ? tm.Slot : -1;
                bool craneTarget = hasAnyCrane && tm.IsSkillTargetable;
                int craneBorn = craneTarget ? tm.BornLandId : -1;
                return (tm.IsTargetable, tm.CanBeAttacked, tm.CrimeNum > 0,
                    tm.HasProblemStudentMark, tm.HasMandarinDuckMark, earlier, slotKey, tm.Gold, specId, craneTarget, craneBorn);
            }

            // Build MRV-ordered monster list (fewest eligible unplaced teammates first, then fewest witness tiles)
            var activeMonsters = new List<int>(monsterWitnessTiles.Keys);
            activeMonsters.Sort((a, b) =>
            {
                int eligA = 0, eligB = 0;
                for (int i = 0; i < unplacedPool.Count; i++)
                {
                    if (CanTmAffectMonster(a, unplacedPool[i])) eligA++;
                    if (CanTmAffectMonster(b, unplacedPool[i])) eligB++;
                }
                int cmp = eligA.CompareTo(eligB);
                if (cmp != 0) return cmp;
                cmp = monsterWitnessTiles[a].Count.CompareTo(monsterWitnessTiles[b].Count);
                return cmp != 0 ? cmp : a.CompareTo(b);
            });

            // Build round-robin prioritized distinct witness tiles across all MRV-ordered monsters (no monster starved!)
            var distinctWitnessTiles = new List<int>(allWitnessTileSet.Count);
            var addedTileSet = new HashSet<int>();
            int maxListLen = 0;
            foreach (var kv in monsterWitnessTiles)
                if (kv.Value.Count > maxListLen) maxListLen = kv.Value.Count;
            for (int r = 0; r < maxListLen; r++)
            {
                for (int mi = 0; mi < activeMonsters.Count; mi++)
                {
                    var list = monsterWitnessTiles[activeMonsters[mi]];
                    if (r < list.Count && addedTileSet.Add(list[r]))
                        distinctWitnessTiles.Add(list[r]);
                }
            }

            const int MaxProbeBudget = 256;
            int probesUsed = 0;
            bool probeBudgetHit = false;
            bool anyDpExhausted = false;
            bool canComputeDirectExpected = !hasAnyCrane && !hasActorPreMoveLethalOrSkillBranching;
            double curMaxSurv = maxSurvivalAcrossHistories;
            bool curGuar = allHistoriesGuaranteedHit;
            bool curPos = allHistoriesHavePositiveHit;
            double curMinExp = minExpectedAttacksWitness;
            bool curHasExp = hasExpectedAttacksWitness;

            bool IsZeroRiskReached() =>
                curMaxSurv >= 1.0 - 1e-12 && !curPos && (!curHasExp || curMinExp <= 1e-12);

            double ProbePlacements(List<(TrackedPlayer Teammate, int Tile)> placements)
            {
                if (placements == null || placements.Count == 0) return -1.0;
                if (probesUsed >= MaxProbeBudget)
                {
                    probeBudgetHit = true;
                    return -1.0;
                }
                for (int pi = 0; pi < placements.Count; pi++)
                {
                    var (tm, tile) = placements[pi];
                    if (tm.IsSkillTargetable && hasAnyCrane &&
                        (teammateBitById == null || !teammateBitById.ContainsKey(tm.PlayerId)) &&
                        CanAnyPossibleCraneReachTile(board, eligibleMonsters, difficulty, tile))
                    {
                        return -1.0;
                    }
                }
                probesUsed++;
                var probeHyp = hypotheticalPlayers;
                var probeTracked = new List<TrackedPlayer>(trackedTeammates.Count);
                for (int ti = 0; ti < trackedTeammates.Count; ti++) probeTracked.Add(trackedTeammates[ti]);
                for (int pi = 0; pi < placements.Count; pi++)
                {
                    var (tm, tile) = placements[pi];
                    probeHyp = ClonePlayersWithTeammateAt(probeHyp, tm, tile);
                    for (int ti = 0; ti < probeTracked.Count; ti++)
                    {
                        if (probeTracked[ti] != null && probeTracked[ti].PlayerId == tm.PlayerId)
                            probeTracked[ti] = ClonePlayerAtLand(tm, tile, isAliveOverride: true);
                    }
                }
                var pCache = new Dictionary<(ulong Mask, uint TpBits, uint UnkTmBits), List<TrackedPlayer>>(4);
                var eCache = new Dictionary<(int MonsterIdx, ulong Mask, uint TpBits, uint UnkTmBits, long MaxSteps, int TargetLand), FirstContactEvaluation>(eligibleMonsters.Count * 2);
                FirstContactEvaluation ProbeGetOrEval(int mIdx, SkillSimulationState st, MonsterStepDistribution dist, int effActorLand)
                {
                    var ek = (mIdx, st.AliveTeammatesMask, st.TeleportedPlayersBits, st.UnknownTeleportTeammatesBits, dist.MaxSteps, effActorLand);
                    if (eCache.TryGetValue(ek, out var cachedEv)) return cachedEv;
                    var pk = (st.AliveTeammatesMask, st.TeleportedPlayersBits, st.UnknownTeleportTeammatesBits);
                    if (!pCache.TryGetValue(pk, out var statePl))
                    {
                        statePl = BuildPlayersForState(board, probeHyp, probeTracked, localPlayerIdx, origSelf, candidateLandId, st);
                        pCache[pk] = statePl;
                    }
                    var evalPl = BuildActorAlignedPlayers(statePl, localPlayerIdx, localPlayerId, origSelf, effActorLand);
                    var ev = ComputeFirstContactCached(
                        board, mIdx, eligibleMonsters[mIdx].EvalState, evalPl, localPlayerId, effActorLand, dist.MaxSteps, collectEncounterGroups: true);
                    eCache[ek] = ev;
                    return ev;
                }
                var dpMemo = new Dictionary<(int MonsterIdx, SkillSimulationState State), (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit)>();
                int budget = 512;
                bool exhausted = false;
                var subDp = EvaluateWorstCaseRemaining(
                    0, initialState, board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                    probeTracked, probeHyp, teammateBitById, localPlayerId, difficulty,
                    ProbeGetOrEval, dpMemo, ref budget, ref exhausted, knownBornTiles, dpDdSteps);
                if (exhausted)
                {
                    anyDpExhausted = true;
                    return -1.0;
                }
                if (subDp.MaxSurvival > curMaxSurv) curMaxSurv = subDp.MaxSurvival;
                curGuar = curGuar && subDp.GuaranteedHit;
                curPos = curPos && subDp.AnyPositiveHit;

                if (subDp.MaxSurvival >= 1.0 - 1e-12 && !subDp.AnyPositiveHit)
                {
                    curMinExp = 0.0;
                    curHasExp = true;
                }
                else if (canComputeDirectExpected)
                {
                    if (!hasAnySpeedBuff)
                    {
                        double expSum = 0.0;
                        for (int mi = 0; mi < eligibleMonsters.Count; mi++)
                        {
                            var em = eligibleMonsters[mi];
                            if (!em.CanInitiateCombat || !em.Distribution.CanMove) continue;
                            var ev = ProbeGetOrEval(mi, initialState, em.Distribution, candidateLandId);
                            var g = BuildGroupedEntry(em, ev, em.Distribution, string.Empty, false, false, false);
                            if (g != null) expSum += Math.Max(0.0, Math.Min(1.0, g.MinAttackProbabilityAcrossReachableStates));
                        }
                        if (!curHasExp || expSum < curMinExp)
                        {
                            curMinExp = expSum;
                            curHasExp = true;
                        }
                    }
                    else
                    {
                        // Re-review #2 (#2): Propagate exact minimum expected attacks across speed-buff branches
                        // (Swallow/Lonely/Phoenix) on this concrete placement, reusing ProbeGetOrEval's cache!
                        var expMemo = new Dictionary<(int MonsterIdx, SkillSimulationState State), double>();
                        int expBudget = 256;
                        bool expExhausted = false;
                        double EvalMinExpRemaining(int mi, SkillSimulationState st)
                        {
                            if (mi >= eligibleMonsters.Count) return 0.0;
                            if (expBudget <= 0) { expExhausted = true; return 0.0; }
                            var ek = (mi, st);
                            if (expMemo.TryGetValue(ek, out double cachedExp)) return cachedExp;
                            expBudget--;
                            var em = eligibleMonsters[mi];
                            var ddSt = dpDdSteps != null && mi < dpDdSteps.Length ? dpDdSteps[mi] : default;
                            var branches = LandingThreatSkillSimulator.EvaluatePreRollBranchesWithPreStepActor(
                                board, orderedStates, mi, st, origSelf, candidateLandId,
                                probeTracked, probeHyp, difficulty, expMemo.Count, knownBornTiles,
                                ddSt.PreStepActorMaxHp, ddSt.PreStepActorHasHp, ddSt.PreStepActorMayHaveShield);
                            double bestMin = double.PositiveInfinity;
                            for (int bi = 0; bi < branches.Count && !expExhausted; bi++)
                            {
                                var br = branches[bi];
                                double curP = 0.0;
                                if (em.CanInitiateCombat && br.EffectiveDistribution.CanMove && !br.PostState.IsActorTeleportDestinationUnknown)
                                {
                                    var ev = ProbeGetOrEval(mi, br.PostState, br.EffectiveDistribution, br.EffectiveActorLandId);
                                    var g = BuildGroupedEntry(em, ev, br.EffectiveDistribution, string.Empty, br.PostState.IsActorTeleported, false, false);
                                    if (g != null) curP = Math.Max(0.0, Math.Min(1.0, g.MinAttackProbabilityAcrossReachableStates));
                                }
                                double sub = curP + EvalMinExpRemaining(mi + 1, br.PostState);
                                if (sub < bestMin) bestMin = sub;
                            }
                            if (double.IsPositiveInfinity(bestMin)) bestMin = 0.0;
                            expMemo[ek] = bestMin;
                            return bestMin;
                        }
                        double expVal = EvalMinExpRemaining(0, initialState);
                        if (!expExhausted && (!curHasExp || expVal < curMinExp))
                        {
                            curMinExp = expVal;
                            curHasExp = true;
                        }
                    }
                }
                return subDp.MaxSurvival;
            }

            // Phase 1: MRV monster-covering backtrack (solves multi-monster complementary assignments & crime/mark constraints in ~1-3 probes!)
            if (activeMonsters.Count >= 2 && unplacedPool.Count >= 2)
            {
                var p1Locked = new List<(TrackedPlayer Teammate, int Tile)>(unplacedPool.Count);
                var p1Used = new HashSet<long>();

                void BacktrackCover(int monPos)
                {
                    if (IsZeroRiskReached() || probeBudgetHit) return;
                    while (monPos < activeMonsters.Count)
                    {
                        int mIdx = activeMonsters[monPos];
                        bool alreadyHit = false;
                        var mTiles = monsterWitnessTiles[mIdx];
                        for (int li = 0; li < p1Locked.Count; li++)
                        {
                            if (mTiles.Contains(p1Locked[li].Tile) && CanTmAffectMonster(mIdx, p1Locked[li].Teammate))
                            {
                                alreadyHit = true;
                                break;
                            }
                        }
                        if (!alreadyHit) break;
                        monPos++;
                    }
                    if (monPos >= activeMonsters.Count || p1Locked.Count >= unplacedPool.Count)
                    {
                        if (p1Locked.Count > 0) ProbePlacements(p1Locked);
                        return;
                    }

                    int targetMon = activeMonsters[monPos];
                    var candTiles = monsterWitnessTiles[targetMon];
                    var triedClasses = new HashSet<(bool, bool, bool, bool, bool, bool, int, long, long, bool, int)>();
                    bool anyAssigned = false;
                    for (int ui = 0; ui < unplacedPool.Count && !IsZeroRiskReached() && !probeBudgetHit; ui++)
                    {
                        var tm = unplacedPool[ui];
                        if (p1Used.Contains(tm.PlayerId) || !CanTmAffectMonster(targetMon, tm)) continue;
                        if (!triedClasses.Add(GetTmClass(tm))) continue;
                        anyAssigned = true;
                        // Try up to top 3 witness tiles for this monster (prioritizing tiles that cover most uncovered monsters)
                        int tileLimit = Math.Min(candTiles.Count, 3);
                        for (int ti = 0; ti < tileLimit && !IsZeroRiskReached() && !probeBudgetHit; ti++)
                        {
                            int tile = candTiles[ti];
                            p1Locked.Add((tm, tile));
                            p1Used.Add(tm.PlayerId);
                            BacktrackCover(monPos + 1);
                            p1Used.Remove(tm.PlayerId);
                            p1Locked.RemoveAt(p1Locked.Count - 1);
                        }
                    }
                    if (!anyAssigned)
                    {
                        BacktrackCover(monPos + 1);
                    }
                }

                BacktrackCover(0);
            }

            // Phase 2: Symmetry-deduped combination backtrack over distinct witness tiles (handles single-monster
            // multi-arm diamonds like S2, partial improvements, and certifies exhaustiveness when within budget!).
            bool phase2Complete = true;
            if (!IsZeroRiskReached())
            {
                // Group unplacedPool by class so identical teammates choose non-decreasing witness tile indices.
                var classMap = new Dictionary<(bool, bool, bool, bool, bool, bool, int, long, long, bool, int), List<TrackedPlayer>>();
                var classGroups = new List<List<TrackedPlayer>>(unplacedPool.Count);
                for (int ui = 0; ui < unplacedPool.Count; ui++)
                {
                    var tm = unplacedPool[ui];
                    var cls = GetTmClass(tm);
                    if (!classMap.TryGetValue(cls, out var list))
                    {
                        list = new List<TrackedPlayer>(2);
                        classMap[cls] = list;
                        classGroups.Add(list);
                    }
                    list.Add(tm);
                }

                var p2Trial = new List<(TrackedPlayer Teammate, int Tile)>(unplacedPool.Count);
                void BacktrackCombos(int gIdx, int mIdx, int startTileIdx)
                {
                    if (IsZeroRiskReached()) return;
                    if (probeBudgetHit) { phase2Complete = false; return; }
                    if (gIdx == classGroups.Count)
                    {
                        if (p2Trial.Count > 0) ProbePlacements(p2Trial);
                        if (probeBudgetHit) phase2Complete = false;
                        return;
                    }
                    var grp = classGroups[gIdx];
                    if (mIdx == grp.Count)
                    {
                        BacktrackCombos(gIdx + 1, 0, 0);
                        return;
                    }
                    var tm = grp[mIdx];
                    for (int ti = startTileIdx; ti < distinctWitnessTiles.Count; ti++)
                    {
                        p2Trial.Add((tm, distinctWitnessTiles[ti]));
                        BacktrackCombos(gIdx, mIdx + 1, ti);
                        p2Trial.RemoveAt(p2Trial.Count - 1);
                        if (IsZeroRiskReached()) return;
                        if (probeBudgetHit) { phase2Complete = false; return; }
                    }
                }

                // Also probe single placements first when unplacedPool.Count >= 2 so budget exhaustion never misses a 1-blocker witness.
                if (unplacedPool.Count >= 2 && distinctWitnessTiles.Count > 0)
                {
                    for (int gi = 0; gi < classGroups.Count && !IsZeroRiskReached() && !probeBudgetHit; gi++)
                    {
                        var repTm = classGroups[gi][0];
                        for (int ti = 0; ti < distinctWitnessTiles.Count && !IsZeroRiskReached() && !probeBudgetHit; ti++)
                        {
                            p2Trial.Clear();
                            p2Trial.Add((repTm, distinctWitnessTiles[ti]));
                            ProbePlacements(p2Trial);
                        }
                    }
                    p2Trial.Clear();
                }

                if (!IsZeroRiskReached() && !probeBudgetHit)
                {
                    BacktrackCombos(0, 0, 0);
                }
                else if (probeBudgetHit)
                {
                    phase2Complete = false;
                }
            }

            maxSurvivalAcrossHistories = curMaxSurv;
            allHistoriesGuaranteedHit = curGuar;
            allHistoriesHavePositiveHit = curPos;
            minExpectedAttacksWitness = curMinExp;
            hasExpectedAttacksWitness = curHasExp;

            bool searchExhaustive = phase2Complete && !probeBudgetHit && !anyDpExhausted && !anyFallbackTileOrWitnessTruncated;
            if (!searchExhaustive && maxSurvivalAcrossHistories < 1.0 - 1e-12)
            {
                // Partial search failed to reach 0% -> NEVER certify universal 100% certainty!
                allHistoriesGuaranteedHit = false;
                lowerSearchIncomplete = true;
            }
        }
    }
}
