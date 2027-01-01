using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    public static partial class LandingThreatPredictor
    {
        private static string ForcedCombatNote(ForcedCombatOutcome outcome, string fallback = "")
        {
            switch (outcome)
            {
                case ForcedCombatOutcome.CertainBreak: return "隐匿会被强制进战破除";
                case ForcedCombatOutcome.PossibleBreak: return "隐匿可能被强制进战破除";
                case ForcedCombatOutcome.CertainBypass: return "免战会被戒严/决斗魔弹强制进战";
                case ForcedCombatOutcome.PossibleBypass: return "免战可能被戒严/决斗魔弹强制进战";
                default: return fallback;
            }
        }

        private static ForcedCombatOutcome MergeForcedCombat(IReadOnlyList<LandingTileThreatSummary> summaries,
            bool incomplete = false)
        {
            bool anyBreak = false, anyBypass = false, certain = !incomplete;
            for (int i = 0; i < summaries.Count; i++)
            {
                var outcome = summaries[i].ForcedCombat;
                anyBreak |= outcome == ForcedCombatOutcome.PossibleBreak || outcome == ForcedCombatOutcome.CertainBreak;
                anyBypass |= outcome == ForcedCombatOutcome.PossibleBypass || outcome == ForcedCombatOutcome.CertainBypass;
                certain &= outcome == ForcedCombatOutcome.CertainBreak || outcome == ForcedCombatOutcome.CertainBypass;
            }
            if (anyBreak) return certain && !anyBypass ? ForcedCombatOutcome.CertainBreak : ForcedCombatOutcome.PossibleBreak;
            if (anyBypass) return certain ? ForcedCombatOutcome.CertainBypass : ForcedCombatOutcome.PossibleBypass;
            return ForcedCombatOutcome.None;
        }

        private static int[] ResolveUnknownDifficultyRegimes(List<EligibleMonsterEval> eligibleMonsters)
        {
            if (eligibleMonsters == null || eligibleMonsters.Count == 0) return null;
            bool hasSwallowOrOmen = false;
            bool hasCrane = false;
            bool hasGawuIncomplete = false;
            bool hasExtremeAcademyBossIncomplete = false;
            for (int i = 0; i < eligibleMonsters.Count; i++)
            {
                var m = eligibleMonsters[i].EvalState;
                if (m == null) continue;
                int hid = m.HeroId;
                bool knownOnCd = m.ActiveSkillCooldownKnown && m.ActiveSkillCooldownRemaining > 0;
                if (hid == MonsterDiceModel.HeroIdSwallow_1043 && !knownOnCd) hasSwallowOrOmen = true;
                else if ((hid == MonsterDiceModel.HeroIdOmen_1038 || hid == MonsterDiceModel.HeroIdChaos_1039) && !knownOnCd) hasSwallowOrOmen = true;
                else if (hid == MonsterDiceModel.HeroIdCrane_1045 && !knownOnCd) hasCrane = true;
                else if (hid == MonsterDiceModel.HeroIdGawuKid_1071 && !m.HasCompleteBuffInventory && !m.Has1071HighDiffPassive) hasGawuIncomplete = true;
                else if ((hid == MonsterDiceModel.HeroIdSecurityOfficer_1018 && !m.HasCompleteBuffInventory && !m.Has1018ExtremeMartialLawPassive) ||
                         (hid == MonsterDiceModel.HeroIdActingDean_1019 && !m.HasCompleteBuffInventory && !m.Has1019ExtremeCounterPassive))
                    hasExtremeAcademyBossIncomplete = true;
            }
            if (!hasSwallowOrOmen && !hasCrane && !hasGawuIncomplete && !hasExtremeAcademyBossIncomplete) return null;
            if (hasExtremeAcademyBossIncomplete)
            {
                if (hasGawuIncomplete) return new[] { 0, 1, 2, 3, MonsterDiceModel.MagicAcademyExtremeDifficulty };
                if (hasSwallowOrOmen && hasCrane) return new[] { 0, 1, 2, MonsterDiceModel.MagicAcademyExtremeDifficulty };
                if (hasCrane) return new[] { 0, 2, MonsterDiceModel.MagicAcademyExtremeDifficulty };
                if (hasSwallowOrOmen) return new[] { 0, 1, MonsterDiceModel.MagicAcademyExtremeDifficulty };
                return new[] { 0, MonsterDiceModel.MagicAcademyExtremeDifficulty };
            }
            if (hasGawuIncomplete) return new[] { 0, 1, 2, 3 };
            if (hasSwallowOrOmen && hasCrane) return new[] { 0, 1, 2 };
            if (hasCrane) return new[] { 0, 2 };
            return new[] { 0, 1 };
        }

        private static bool HasAnyDirectDamageOrHpSensitiveMonster(List<EligibleMonsterEval> eligibleMonsters)
        {
            if (eligibleMonsters == null) return false;
            for (int i = 0; i < eligibleMonsters.Count; i++)
            {
                var m = eligibleMonsters[i].EvalState;
                if (m == null) continue;
                if (m.HeroId == MonsterDiceModel.HeroIdCrane_1045 ||
                    MonsterDiceModel.HasModeledDirectDamageAbility(m.HeroId))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Re-review #5/#6/#7 (High #3/#1/#1): Collects exact equivalence-class critical actor starting HPs for
        /// multi-exit portal evaluation using actual post-reduction feasible damage ranges [dMin, dMax] across ANY
        /// MaxHp (including &gt; 64 or unbounded MaxHp == 0). Sets <paramref name="truncated"/> when subset-sum
        /// breakpoints exceed budget so the caller falls back cleanly to sound interval evaluation without ever
        /// dropping surviving actors!
        /// </summary>
        /// <summary>
        /// Re-review #5/#7/#8/#9: Collects exact equivalence-class critical starting HPs for an unknown-HP player
        /// (actor or teammate) using 64-bit arithmetic and actual post-reduction feasible damage outcomes across ANY
        /// MaxHp (including &gt; 64, int.MaxValue attacks, or unbounded MaxHp == 0). Sets <paramref name="truncated"/>
        /// when subset-sum breakpoints exceed budget so the caller falls back cleanly to sound interval evaluation!
        /// </summary>
        private static List<int> CollectCriticalPlayerHps(
            List<EligibleMonsterEval> eligibleMonsters,
            TrackedPlayer targetPlayer,
            IReadOnlyList<TrackedPlayer> players,
            int entranceBrewHeal,
            int maxExactCap,
            out bool truncated,
            int difficulty = -1,
            bool isTeammateSurvivingRound = false,
            int actorPlayerIdx = -1,
            bool actorHasLandingHpEffect = true,
            int actorEntranceBrewHeal = 0)
        {
            truncated = false;
            long cap = targetPlayer != null && targetPlayer.MaxHp > 0 ? targetPlayer.MaxHp : 0L;

            // v1.4.1 P1: Under the authoritative surviving-teammate rule (HP clamped >= 1 throughout the round),
            // a living teammate without Whetstone/unknown buffs can ONLY have its HP observed by highest-HP targeting skills.
            // When no highest-HP skill can cast, or when a single highest-HP skill runs before any damage/combat with known rival HPs,
            // exact equivalence-class representatives are strictly lossless and eliminate redundant 1..MaxHp expansion!
            if (isTeammateSurvivingRound &&
                targetPlayer != null &&
                targetPlayer.HasCompleteBuffInventory &&
                !targetPlayer.HasWhetstoneBuff &&
                !targetPlayer.HasWhetstoneActiveBuff &&
                eligibleMonsters != null)
            {
                bool missileCanReveal = false;
                int lastHighestHpIdx = -1;
                for (int i = 0; i < eligibleMonsters.Count; i++)
                {
                    var m = eligibleMonsters[i].EvalState;
                    if (m == null) continue;
                    if (LandingDirectDamageSimulator.ResolveDirectDamageCastCertainty(m, difficulty) == SkillCastCertainty.WillNotCast)
                        continue;
                    // A surviving missile target can become a blocker even with no HP-based targeting.
                    if (m.HeroId == MonsterDiceModel.HeroIdJellyDuelist_1077 &&
                        targetPlayer.HasProblemStudentMark && LandingDirectDamageSimulator.HasBreakableStealth(targetPlayer) &&
                        !LandingDirectDamageSimulator.IsPermanentlyUnattackableInMovement(targetPlayer))
                        missileCanReveal = true;
                    if (m.HeroId == MonsterDiceModel.HeroIdPirateBoss_1004 ||
                        m.HeroId == MonsterDiceModel.HeroIdHalberd_1010 ||
                        m.HeroId == MonsterDiceModel.HeroIdFirecracker_1016 ||
                        m.HeroId == MonsterDiceModel.HeroIdActingDean_1019 ||
                        m.HeroId == MonsterDiceModel.HeroIdJellyMage_1022 ||
                        m.HeroId == MonsterDiceModel.HeroIdTrendyMage_1076 ||
                        m.HeroId == MonsterDiceModel.HeroIdJellyArchmage_1078)
                    {
                        lastHighestHpIdx = i;
                    }
                }

                if (!missileCanReveal && lastHighestHpIdx < 0)
                {
                    int rep = cap > 0L ? (int)Math.Min(cap, (long)int.MaxValue) : 1;
                    return new List<int>(1) { rep };
                }

                bool anyActionBeforeLastHighestHp = missileCanReveal;
                for (int i = 0; i < lastHighestHpIdx; i++)
                {
                    var m = eligibleMonsters[i].EvalState;
                    if (m == null) continue;
                    if (LandingDirectDamageSimulator.ResolveDirectDamageCastCertainty(m, difficulty) != SkillCastCertainty.WillNotCast ||
                        (m.InitiatesMovementCombat && m.DiceMode != MonsterDiceMode.ImmovableZero))
                    {
                        anyActionBeforeLastHighestHp = true;
                        break;
                    }
                }

                bool allRivalsKnownHp = players != null;
                if (!anyActionBeforeLastHighestHp && allRivalsKnownHp)
                {
                    for (int pi = 0; pi < players.Count; pi++)
                    {
                        var r = players[pi];
                        if (r == null || r.PlayerId == targetPlayer.PlayerId || !r.IsAlive || r.IsConfirmedAbsent) continue;
                        if (!r.HasHp || !r.HasCompleteBuffInventory) { allRivalsKnownHp = false; break; }
                    }
                }

                if (!anyActionBeforeLastHighestHp && allRivalsKnownHp)
                {
                    var eqPts = new HashSet<int>();
                    long upperLim = cap > 0L ? Math.Min(cap, (long)int.MaxValue) : (long)int.MaxValue;
                    void AddEq(long v)
                    {
                        if (v >= 1L && v <= upperLim) eqPts.Add((int)v);
                    }
                    AddEq(1L);
                    long maxRival = 1L;
                    long effActorBrewHeal = Math.Max(0L, (long)actorEntranceBrewHeal);
                    long actorHealMargin = effActorBrewHeal + 3L;
                    for (int pi = 0; pi < players.Count; pi++)
                    {
                        var r = players[pi];
                        if (r == null || r.PlayerId == targetPlayer.PlayerId || !r.IsAlive || r.IsConfirmedAbsent) continue;
                        long rv = r.Hp;
                        if (rv <= 0L) continue;
                        bool isActorRival = actorPlayerIdx < 0 || pi == actorPlayerIdx;
                        if (!isActorRival || (!actorHasLandingHpEffect && effActorBrewHeal <= 0L))
                        {
                            // Exact rival HP at monster 0 cannot change -> only {rv-1, rv, rv+1} partition <, ==, > !
                            AddEq(rv - 1L); AddEq(rv); AddEq(rv + 1L);
                            if (rv + 1L > maxRival) maxRival = rv + 1L;
                        }
                        else
                        {
                            long rVuln = (r.SkillDamageVulnStacks > 0 ? (long)r.SkillDamageVulnStacks : (r.HasSkillDamageVuln ? 1L : 0L)) +
                                         (r.HasTrueCulpritMark ? 2L : 0L) + (r.MarkNum > 0 ? 1L : 0L);
                            long lo = rv - 3L - Math.Min(rVuln, 8L);
                            long hi = rv + actorHealMargin;
                            if (hi - lo <= 16L)
                            {
                                for (long v = lo; v <= hi; v++) AddEq(v);
                            }
                            else
                            {
                                AddEq(rv - 2L); AddEq(rv - 1L); AddEq(rv); AddEq(rv + 1L);
                                AddEq(rv + effActorBrewHeal - 1L); AddEq(rv + effActorBrewHeal); AddEq(rv + effActorBrewHeal + 1L);
                                AddEq(rv + effActorBrewHeal + 2L); AddEq(rv + effActorBrewHeal + 3L);
                            }
                            AddEq(rv - 2L - rVuln - 1L); AddEq(rv - 2L - rVuln); AddEq(rv - 2L - rVuln + 1L);
                            if (r.MaxHp > 0)
                            {
                                AddEq((long)r.MaxHp - 1L); AddEq(r.MaxHp); AddEq((long)r.MaxHp + 1L);
                                if (r.MaxHp > maxRival) maxRival = r.MaxHp;
                            }
                            if (hi > maxRival) maxRival = hi;
                        }
                    }
                    AddEq(cap > 0L ? cap : Math.Min((long)int.MaxValue, maxRival + 2L));
                    if (eqPts.Count > 0 && (cap <= 0L || eqPts.Count < cap))
                    {
                        var sortedEqPts = new List<int>(eqPts);
                        sortedEqPts.Sort();
                        return sortedEqPts;
                    }
                }
            }

            if (cap > 0L && cap <= maxExactCap)
            {
                // Finite MaxHp <= maxExactCap: evaluate EVERY starting HP 1..cap with zero sampling gaps or overflow!
                var exactAll = new List<int>((int)cap);
                for (int hp = 1; hp <= (int)cap; hp++) exactAll.Add(hp);
                return exactAll;
            }

            long flatRedMin = 0L;
            long flatRedMax = 0L;
            long vulnMax = 0L;
            if (targetPlayer != null)
            {
                bool uncondMinusOne = targetPlayer.HasSkillDamageMinusOne &&
                                      !targetPlayer.HasWhetstoneBuff &&
                                      !targetPlayer.HasWhetstoneActiveBuff &&
                                      !targetPlayer.HasNancyFirewallBuff;
                flatRedMin = Math.Max(0, targetPlayer.SkillDamageExtraFlatReduction) +
                             (targetPlayer.HasMapDamageMinusTwo ? 2L : 0L) +
                             (uncondMinusOne ? 1L : 0L);
                flatRedMax = flatRedMin +
                             (targetPlayer.HasPartner306ReduceBuff ? 1L : 0L) +
                             (targetPlayer.HasWhetstoneBuff || targetPlayer.HasWhetstoneActiveBuff ? 1L : 0L) +
                             (targetPlayer.HasNancyFirewallBuff || targetPlayer.HasNancyPvePassiveBuff ? 1L : 0L) +
                             (!targetPlayer.HasCompleteBuffInventory ? 3L : 0L);
                vulnMax = (targetPlayer.SkillDamageVulnStacks > 0 ? targetPlayer.SkillDamageVulnStacks : (targetPlayer.HasSkillDamageVuln ? 1L : 0L)) +
                          (targetPlayer.HasTrueCulpritMark || !targetPlayer.HasCompleteBuffInventory ? 2L : 0L) +
                          (targetPlayer.MarkNum > 0 ? 1L : 0L);
            }

            long exactMaxDmgSum = 0L;
            var monsterDamageChoices = new List<long[]>(8);
            bool seenMovementCombat = false;
            bool anyMovementCombatBeforeHighestHp = false;
            int earlierCrimeGainUpper = 0;
            int earlierCrimeLossUpper = 0;
            if (eligibleMonsters != null)
            {
                for (int i = 0; i < eligibleMonsters.Count; i++)
                {
                    var m = eligibleMonsters[i].EvalState;
                    if (m == null) continue;
                    if (m.HeroId == MonsterDiceModel.HeroIdLibraryWarden_1067 &&
                        (!m.RequiresCrimeTarget || !m.HasCompleteBuffInventory) &&
                        !(m.HasHp && m.Hp <= 0) &&
                        earlierCrimeGainUpper < int.MaxValue)
                    {
                        earlierCrimeGainUpper++;
                    }
                    bool canCastDirectDamage =
                        LandingDirectDamageSimulator.ResolveDirectDamageCastCertainty(m, difficulty) != SkillCastCertainty.WillNotCast;
                    if (canCastDirectDamage)
                    {
                        bool isHighestHpSkill =
                            m.HeroId == MonsterDiceModel.HeroIdPirateBoss_1004 ||
                            m.HeroId == MonsterDiceModel.HeroIdHalberd_1010 ||
                            m.HeroId == MonsterDiceModel.HeroIdFirecracker_1016 ||
                            m.HeroId == MonsterDiceModel.HeroIdActingDean_1019 ||
                            m.HeroId == MonsterDiceModel.HeroIdJellyMage_1022 ||
                            m.HeroId == MonsterDiceModel.HeroIdTrendyMage_1076 ||
                            m.HeroId == MonsterDiceModel.HeroIdJellyArchmage_1078;
                        if (isHighestHpSkill && seenMovementCombat)
                            anyMovementCombatBeforeHighestHp = true;

                        if (m.HeroId == MonsterDiceModel.HeroIdPinata_1040)
                        {
                            // Re-review #8 (High #1): Piñata can pass through the target 1, 2, 3, or 4 times, not only 4x!
                            long pMin = Math.Max(0L, MonsterDiceModel.PinataPassDamage - flatRedMax);
                            long pMax = Math.Max(0L, MonsterDiceModel.PinataPassDamage + vulnMax - flatRedMin);
                            long maxTotal = 4L * pMax;
                            if (maxTotal > 0L)
                            {
                                if (pMin == pMax)
                                {
                                    monsterDamageChoices.Add(new[] { pMax, 2L * pMax, 3L * pMax, 4L * pMax });
                                }
                                else if (maxTotal <= 24L)
                                {
                                    int cnt = (int)maxTotal;
                                    var opts = new long[cnt];
                                    for (int idx = 0; idx < cnt; idx++) opts[idx] = idx + 1L;
                                    monsterDamageChoices.Add(opts);
                                }
                                else
                                {
                                    truncated = true;
                                    return new List<int>(0);
                                }
                                exactMaxDmgSum = exactMaxDmgSum > long.MaxValue - maxTotal ? long.MaxValue : exactMaxDmgSum + maxTotal;
                            }
                        }
                        else
                        {
                            long baseDmgMin = 0L;
                            long baseDmgMax = 0L;
                            switch (m.HeroId)
                            {
                                case MonsterDiceModel.HeroIdCrane_1045: baseDmgMin = baseDmgMax = MonsterDiceModel.CraneTeleportDamage; break;
                                case MonsterDiceModel.HeroIdPirateBoss_1004: baseDmgMin = baseDmgMax = MonsterDiceModel.PirateShotDamage; break;
                                case MonsterDiceModel.HeroIdHalberd_1010: baseDmgMin = baseDmgMax = MonsterDiceModel.HalberdDamage; break;
                                case MonsterDiceModel.HeroIdFirecracker_1016:
                                    if (!m.HasLiveAttack)
                                    {
                                        // Unknown Firecracker attack has unbounded damage: cannot enumerate finite breakpoints!
                                        truncated = true;
                                        return new List<int>(0);
                                    }
                                    baseDmgMin = baseDmgMax = Math.Max(0L, (long)m.LiveAttack);
                                    break;
                                case MonsterDiceModel.HeroIdJellyMage_1022: baseDmgMin = baseDmgMax = MonsterDiceModel.JellyMissileDamage; break;
                                case MonsterDiceModel.HeroIdDreamAzusa_1026: baseDmgMin = baseDmgMax = MonsterDiceModel.DreamDiscardDamage; break;
                                case MonsterDiceModel.HeroIdLoudmouth_1031: baseDmgMin = baseDmgMax = MonsterDiceModel.LoudmouthDamage; break;
                                case MonsterDiceModel.HeroIdOmen_1038:
                                case MonsterDiceModel.HeroIdChaos_1039: baseDmgMin = baseDmgMax = MonsterDiceModel.HomunculusDrainDamage; break;
                                case MonsterDiceModel.HeroIdGawuKid_1071: baseDmgMin = baseDmgMax = MonsterDiceModel.GawuDamage; break;
                                case MonsterDiceModel.HeroIdToyDino_1072: baseDmgMin = baseDmgMax = MonsterDiceModel.ToyDinoDamage; break;
                                case MonsterDiceModel.HeroIdCollectorBear_1073: baseDmgMin = baseDmgMax = MonsterDiceModel.CollectorBearDamage; break;
                                case MonsterDiceModel.HeroIdJellyDuelist_1077: baseDmgMin = baseDmgMax = MonsterDiceModel.DuelMissileDamage; break;
                                case MonsterDiceModel.HeroIdActingDean_1019: baseDmgMin = baseDmgMax = MonsterDiceModel.CriticalCounterDamage; break;
                                case MonsterDiceModel.HeroIdJellyArchmage_1078:
                                    baseDmgMin = MonsterDiceModel.TierMagicSummonDamage;
                                    baseDmgMax = MonsterDiceModel.TierMagicSummonDamage + MonsterDiceModel.TierMagicLightningDamage + MonsterDiceModel.TierMagicExileDamage;
                                    break;
                                case MonsterDiceModel.HeroIdTrendyMage_1076:
                                    if (targetPlayer != null && targetPlayer.HasCrimeNum)
                                    {
                                        int c0 = Math.Max(0, targetPlayer.CrimeNum);
                                        int cMin = c0 > earlierCrimeLossUpper ? (c0 - earlierCrimeLossUpper) : 0;
                                        int cMax = (!targetPlayer.HasRawCrimeNum || !targetPlayer.HasCompleteBuffInventory)
                                            ? int.MaxValue
                                            : (c0 > int.MaxValue - earlierCrimeGainUpper ? int.MaxValue : c0 + earlierCrimeGainUpper);
                                        baseDmgMin = MonsterDiceModel.GetTrendyMageBaseDamage(cMax);
                                        baseDmgMax = MonsterDiceModel.GetTrendyMageBaseDamage(cMin);
                                    }
                                    else
                                    {
                                        baseDmgMin = MonsterDiceModel.ShadowMissileMinBaseDamage;
                                        baseDmgMax = MonsterDiceModel.ShadowMissileBaseDamage;
                                    }
                                    break;
                            }
                            if (baseDmgMax > 0L)
                            {
                                long dMin = Math.Max(0L, baseDmgMin - flatRedMax);
                                long dMax = Math.Max(0L, baseDmgMax + vulnMax - flatRedMin);
                                if (dMax > 0L)
                                {
                                    long loPos = Math.Max(1L, dMin);
                                    long span = dMax - loPos;
                                    if (span > 16L)
                                    {
                                        truncated = true;
                                        return new List<int>(0);
                                    }
                                    int optCount = (int)span + 1;
                                    var opts = new long[optCount];
                                    for (int idx = 0; idx < optCount; idx++) opts[idx] = loPos + idx;
                                    monsterDamageChoices.Add(opts);
                                    exactMaxDmgSum = exactMaxDmgSum > long.MaxValue - dMax ? long.MaxValue : exactMaxDmgSum + dMax;
                                }
                            }
                        }
                    }
                    if (m.InitiatesMovementCombat && m.DiceMode != MonsterDiceMode.ImmovableZero)
                    {
                        seenMovementCombat = true;
                        if (m.HeroId == MonsterDiceModel.HeroIdSinTeapot_1069 &&
                            earlierCrimeLossUpper < int.MaxValue)
                        {
                            earlierCrimeLossUpper++;
                        }
                    }
                }
            }

            const int MaxSubsetSums = 512;
            const int MaxCriticalHpSamples = 320;
            var pts = new HashSet<int>();
            bool AddPoint(long v)
            {
                if (v < 1L || v > int.MaxValue) return true;
                if (cap > 0L && v > cap) return true;
                pts.Add((int)v);
                return pts.Count <= MaxCriticalHpSamples;
            }
            bool AddRange(long lo, long hi)
            {
                long a = Math.Max(1L, lo);
                long upperLimit = cap > 0L ? Math.Min(cap, (long)int.MaxValue) : (long)int.MaxValue;
                long b = Math.Min(upperLimit, hi);
                for (long v = a; v <= b; v++)
                {
                    pts.Add((int)v);
                    if (pts.Count > MaxCriticalHpSamples) return false;
                }
                return true;
            }

            long healShift = Math.Max(0L, (long)entranceBrewHeal) + 2L;
            long maxObservedRef = exactMaxDmgSum > int.MaxValue ? (long)int.MaxValue : exactMaxDmgSum + healShift + 2L;

            var subsetSums = new HashSet<long> { 0L };
            for (int di = 0; di < monsterDamageChoices.Count; di++)
            {
                var choices = monsterDamageChoices[di];
                var snapshot = new List<long>(subsetSums);
                for (int si = 0; si < snapshot.Count; si++)
                {
                    long s = snapshot[si];
                    for (int ci = 0; ci < choices.Length; ci++)
                    {
                        long add = choices[ci];
                        long nextSum = s > long.MaxValue - add ? long.MaxValue : (s + add);
                        subsetSums.Add(nextSum);
                        if (subsetSums.Count > MaxSubsetSums)
                        {
                            truncated = true;
                            return new List<int>(0);
                        }
                    }
                }
            }

            if (exactMaxDmgSum <= 256L)
            {
                if (!AddRange(1L, exactMaxDmgSum + healShift + 2L))
                {
                    truncated = true;
                    return new List<int>(0);
                }
            }
            else
            {
                foreach (long s in subsetSums)
                {
                    if (s <= (long)int.MaxValue + healShift + 4L && !AddRange(s - healShift - 2L, s + 2L))
                    {
                        truncated = true;
                        return new List<int>(0);
                    }
                }
                if (!AddRange(1L, 16L))
                {
                    truncated = true;
                    return new List<int>(0);
                }
            }

            if (players != null && targetPlayer != null)
            {
                for (int pi = 0; pi < players.Count; pi++)
                {
                    var r = players[pi];
                    if (r == null || r.PlayerId == targetPlayer.PlayerId || !r.IsAlive || r.IsConfirmedAbsent) continue;
                    if (!r.HasHp)
                    {
                        if (r.MaxHp <= 0 || r.MaxHp > 16)
                        {
                            truncated = true;
                            return new List<int>(0);
                        }
                        foreach (long s in subsetSums)
                        {
                            if (s <= (long)int.MaxValue + healShift + 4L && !AddRange(s - healShift - 2L, s + r.MaxHp + 2L))
                            {
                                truncated = true;
                                return new List<int>(0);
                            }
                        }
                        long rRef = (long)r.MaxHp + (exactMaxDmgSum > int.MaxValue ? (long)int.MaxValue : exactMaxDmgSum) + 4L;
                        if (rRef > maxObservedRef) maxObservedRef = rRef;
                        continue;
                    }
                    long rVal = r.Hp;
                    if (rVal <= 0L) continue;
                    if (rVal <= 16L)
                    {
                        foreach (long s in subsetSums)
                        {
                            if (s <= (long)int.MaxValue + healShift + 4L && !AddRange(s - healShift - 2L, s + rVal + 2L))
                            {
                                truncated = true;
                                return new List<int>(0);
                            }
                        }
                    }
                    else if (monsterDamageChoices.Count <= 1 && !anyMovementCombatBeforeHighestHp)
                    {
                        if (!AddRange(rVal - healShift - 2L, rVal + 2L))
                        {
                            truncated = true;
                            return new List<int>(0);
                        }
                    }
                    else if (exactMaxDmgSum <= MaxCriticalHpSamples && rVal + exactMaxDmgSum + healShift + 2L <= MaxCriticalHpSamples)
                    {
                        if (!AddRange(1L, rVal + exactMaxDmgSum + healShift + 2L))
                        {
                            truncated = true;
                            return new List<int>(0);
                        }
                    }
                    else
                    {
                        truncated = true;
                        return new List<int>(0);
                    }
                    long refEnd = rVal + (exactMaxDmgSum > int.MaxValue ? (long)int.MaxValue : exactMaxDmgSum) + 4L;
                    if (refEnd > maxObservedRef) maxObservedRef = refEnd;
                }
            }
            if (targetPlayer != null && cap > 0L &&
                (targetPlayer.HasWhetstoneBuff || targetPlayer.HasWhetstoneActiveBuff || !targetPlayer.HasCompleteBuffInventory))
            {
                long half = cap / 2L;
                if (!AddRange(half - healShift - 2L, half + 2L))
                {
                    truncated = true;
                    return new List<int>(0);
                }
                foreach (long s in subsetSums)
                {
                    if (s <= (long)int.MaxValue && !AddRange(half + s - healShift - 2L, half + s + 2L))
                    {
                        truncated = true;
                        return new List<int>(0);
                    }
                }
            }
            if (cap > 0L)
            {
                if (!AddPoint(cap))
                {
                    truncated = true;
                    return new List<int>(0);
                }
            }
            else
            {
                long baseAbove = Math.Max(maxObservedRef, exactMaxDmgSum > int.MaxValue ? (long)int.MaxValue : exactMaxDmgSum);
                long addSum = exactMaxDmgSum > int.MaxValue ? 10L : exactMaxDmgSum;
                long aboveAll = Math.Min((long)int.MaxValue, baseAbove + addSum + healShift + 10L);
                if (!AddPoint(aboveAll))
                {
                    truncated = true;
                    return new List<int>(0);
                }
            }
            var sortedPts = new List<int>(pts);
            sortedPts.Sort();
            return sortedPts;
        }

        /// <summary>
        /// Re-review #13 (High #1/#3/#4 + Medium #5): Holds unplaced living teammates fixed at concrete board tiles
        /// OUTSIDE pursuit, skill, Crane, Piñata, and portal evaluation whenever the joint placement product fits
        /// within budget (&lt;= 96, or &lt;= 32 when large unknown HPs are also present), eliminating impossible
        /// cross-route teleportation and capturing pursuit attraction through untargetable actors!
        /// </summary>
        private static LandingTileThreatSummary TryEvaluateUnplacedTeammatePlacementSplit(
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

            var unplacedIndices = new List<int>(4);
            bool anyLargeUnknownHp = false;
            for (int pi = 0; pi < players.Count; pi++)
            {
                var p = players[pi];
                if (p == null || !p.IsAlive || p.IsConfirmedAbsent || p.IsPresenceQuarantined) continue;
                if (!p.HasHp && (p.MaxHp <= 0 || p.MaxHp > 24)) anyLargeUnknownHp = true;
                if (pi == localPlayerIdx) continue;
                if (!board.Contains(p.LandId) &&
                    (p.IsTargetable || p.CanBeAttacked || p.IsSkillTargetable ||
                     p.HeroId == MonsterDiceModel.HeroIdPartner306 ||
                     IsPlayerSpecialMonsterTarget(eligibleMonsters, p.PlayerId)))
                {
                    unplacedIndices.Add(pi);
                }
            }
            if (unplacedIndices.Count == 0) return null;

            var activeNodes = new List<int>(64);
            foreach (var node in board.ActiveNodes()) activeNodes.Add(node.Id);
            if (activeNodes.Count == 0) return null;
            activeNodes.Sort();

            long maxProduct = anyLargeUnknownHp ? 32L : 96L;
            long totalProduct = 1L;
            for (int ui = 0; ui < unplacedIndices.Count; ui++)
            {
                totalProduct *= activeNodes.Count;
                if (totalProduct > maxProduct) return null;
            }

            var orderedStates = new MonsterState[eligibleMonsters.Count];
            for (int i = 0; i < eligibleMonsters.Count; i++) orderedStates[i] = eligibleMonsters[i].EvalState;

            var placementSummaries = new List<LandingTileThreatSummary>((int)totalProduct);
            var placedPlayers = new List<TrackedPlayer>(players.Count);
            for (int pi = 0; pi < players.Count; pi++) placedPlayers.Add(players[pi]);

            void Recurse(int depth)
            {
                if (depth == unplacedIndices.Count)
                {
                    placementSummaries.Add(EvaluateSingleCandidateInternal(
                        board, eligibleMonsters, placedPlayers, localPlayerIdx, localPlayerId, candidateSpec,
                        maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                        difficulty, isTeammateActor, actorDisplayLabel, tileStops, mapId,
                        tileBrewHealTotals, tileLandTypes, overrideBrewHeal, suppressLandTypeEffects));
                    return;
                }
                int pi = unplacedIndices[depth];
                var origTm = players[pi];
                for (int ni = 0; ni < activeNodes.Count; ni++)
                {
                    placedPlayers[pi] = ClonePlayerAtLand(origTm, activeNodes[ni], isAliveOverride: true);
                    Recurse(depth + 1);
                }
                placedPlayers[pi] = origTm;
            }

            Recurse(0);
            if (placementSummaries.Count == 0) return null;
            if (placementSummaries.Count == 1) return placementSummaries[0];

            return CombineUnknownActorBornSummaries(
                placementSummaries, board, orderedStates, players[localPlayerIdx], candidateSpec, new List<int>(0),
                difficulty, maxDisplayEntries, isTeammateActor, actorDisplayLabel,
                bornSignatureBudgetExceeded: false, players, CollectKnownBornTiles(board, tileStops),
                tileStops, tileBrewHealTotals, tileLandTypes,
                isDifficultyMerge: false, mergeUnresolvedNote: "队友位置待确认", preserveActorKnownBorn: true);
        }

        /// <summary>
        /// Re-review #9 (#2 &amp; #3): Holds unknown starting HPs of living players (actor and/or teammates) fixed
        /// OUTSIDE portal exit averaging and OUTSIDE single-tile stochastic branching whenever the joint critical-HP
        /// product fits within budget (&lt;= 320), eliminating impossible cross-exit / cross-route HP mixing!
        /// </summary>
        private static LandingTileThreatSummary TryEvaluateJointUnknownHpSplit(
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
            bool suppressLandTypeEffects,
            int actorBrewHeal,
            bool requireOverInternalBudgetOnly)
        {
            if (players == null || eligibleMonsters == null || !HasAnyDirectDamageOrHpSensitiveMonster(eligibleMonsters))
                return null;

            var unkIndices = new List<int>(4);
            long rawUnknownProduct = 1L;
            bool anyUnboundedUnknown = false;
            for (int pi = 0; pi < players.Count; pi++)
            {
                var p = players[pi];
                if (p == null || !p.IsAlive || p.IsConfirmedAbsent || p.HasHp) continue;
                unkIndices.Add(pi);
                if (p.MaxHp <= 0)
                {
                    anyUnboundedUnknown = true;
                }
                else if (rawUnknownProduct <= 1024L)
                {
                    rawUnknownProduct *= p.MaxHp;
                }
            }
            if (unkIndices.Count == 0) return null;
            if (requireOverInternalBudgetOnly && !anyUnboundedUnknown && rawUnknownProduct <= 24L)
                return null;

            const int MaxJointCriticalHpProduct = 320;
            var perPlayerHps = new List<int>[unkIndices.Count];
            long jointProduct = 1L;
            bool actorLandingHasHpEffect = actorBrewHeal > 0;
            if (!actorLandingHasHpEffect && !suppressLandTypeEffects)
            {
                if (candidateSpec.Kind == LandingCandidateKind.OptionalFillingStation ||
                    candidateSpec.Kind == LandingCandidateKind.OptionalOwnBorn ||
                    candidateSpec.Kind == LandingCandidateKind.ForcedGourdDrink ||
                    candidateSpec.Kind == LandingCandidateKind.ForcedImmortalBrew)
                {
                    actorLandingHasHpEffect = true;
                }
                else if (tileLandTypes != null && tileLandTypes.TryGetValue(candidateSpec.LandId, out int clt) &&
                    (clt == LandingEvaluationContext.LandTypeHeal ||
                     clt == LandingEvaluationContext.LandTypeFillingStation ||
                     clt == LandingEvaluationContext.LandTypeBorn ||
                     clt == LandingEvaluationContext.LandTypeBloodLoss))
                {
                    actorLandingHasHpEffect = true;
                }
                else if (tileStops != null && tileStops.TryGetValue(candidateSpec.LandId, out var csf) &&
                    (csf & (TileStopFlags.BornTile | TileStopFlags.OptionalFillingStation |
                            TileStopFlags.ForcedGourdDrink | TileStopFlags.ForcedImmortalBrew)) != 0)
                {
                    actorLandingHasHpEffect = true;
                }
            }
            for (int ui = 0; ui < unkIndices.Count; ui++)
            {
                int pi = unkIndices[ui];
                var hps = CollectCriticalPlayerHps(
                    eligibleMonsters,
                    players[pi],
                    players,
                    pi == localPlayerIdx ? actorBrewHeal : 0,
                    maxExactCap: pi == localPlayerIdx ? 256 : 64,
                    out bool trunc,
                    difficulty: difficulty,
                    isTeammateSurvivingRound: pi != localPlayerIdx,
                    actorPlayerIdx: localPlayerIdx,
                    actorHasLandingHpEffect: actorLandingHasHpEffect,
                    actorEntranceBrewHeal: actorBrewHeal);
                if (trunc || hps.Count == 0) return null;
                jointProduct *= hps.Count;
                if (jointProduct > MaxJointCriticalHpProduct) return null;
                perPlayerHps[ui] = hps;
            }

            var orderedForHp = new MonsterState[eligibleMonsters.Count];
            for (int i = 0; i < eligibleMonsters.Count; i++)
                orderedForHp[i] = eligibleMonsters[i].EvalState;

            var perHpSummaries = new List<LandingTileThreatSummary>((int)jointProduct);
            var hpPlayers = new List<TrackedPlayer>(players.Count);
            for (int pi = 0; pi < players.Count; pi++) hpPlayers.Add(players[pi]);

            void Recurse(int depth)
            {
                if (depth == unkIndices.Count)
                {
                    perHpSummaries.Add(EvaluateSingleCandidateInternal(
                        board, eligibleMonsters, hpPlayers, localPlayerIdx, localPlayerId, candidateSpec,
                        maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                        difficulty, isTeammateActor, actorDisplayLabel, tileStops, mapId,
                        tileBrewHealTotals, tileLandTypes, overrideBrewHeal, suppressLandTypeEffects));
                    return;
                }
                int pi = unkIndices[depth];
                var origP = players[pi];
                var hps = perPlayerHps[depth];
                for (int hi = 0; hi < hps.Count; hi++)
                {
                    var fixedP = ClonePlayerAtLand(origP, origP.LandId, origP.IsAlive, hpOverride: hps[hi]);
                    fixedP.HasHp = true;
                    hpPlayers[pi] = fixedP;
                    Recurse(depth + 1);
                }
                hpPlayers[pi] = origP;
            }

            Recurse(0);
            if (perHpSummaries.Count == 0) return null;
            if (perHpSummaries.Count == 1) return perHpSummaries[0];
            return CombineUnknownActorBornSummaries(
                perHpSummaries, board, orderedForHp, players[localPlayerIdx], candidateSpec, new List<int>(0),
                difficulty, maxDisplayEntries, isTeammateActor, actorDisplayLabel,
                bornSignatureBudgetExceeded: false, players, CollectKnownBornTiles(board, tileStops),
                tileStops, tileBrewHealTotals, tileLandTypes,
                isDifficultyMerge: true, mergeUnresolvedNote: "生命值待确认",
                overrideBrewHeal: overrideBrewHeal, suppressLandTypeEffects: suppressLandTypeEffects);
        }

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
            int mapId = -1,
            IReadOnlyDictionary<int, int> tileBrewHealTotals = null,
            IReadOnlyDictionary<int, int> tileLandTypes = null,
            int? overrideBrewHeal = null,
            bool suppressLandTypeEffects = false)
        {
            // Re-review #12 (Low #6): Normalize contradictory teammate snapshots (IsAlive=true with HasHp && Hp<=0)
            // consistently to IsAlive=false so movement blocking and direct-damage liveness never disagree.
            if (players != null)
            {
                bool anyContradictoryTm = false;
                for (int pi = 0; pi < players.Count; pi++)
                {
                    if (pi == localPlayerIdx) continue;
                    var tp = players[pi];
                    if (tp != null && tp.IsAlive && tp.HasHp && tp.Hp <= 0)
                    {
                        anyContradictoryTm = true;
                        break;
                    }
                }
                if (anyContradictoryTm)
                {
                    var normalized = new List<TrackedPlayer>(players.Count);
                    for (int pi = 0; pi < players.Count; pi++)
                    {
                        var tp = players[pi];
                        if (pi != localPlayerIdx && tp != null && tp.IsAlive && tp.HasHp && tp.Hp <= 0)
                            normalized.Add(ClonePlayerAtLand(tp, tp.LandId, isAliveOverride: false));
                        else
                            normalized.Add(tp);
                    }
                    players = normalized;
                }
            }

            var rawSelf = players[localPlayerIdx];

            // Re-review #13 + v1.4.1 (S1–S5): Evaluate feasible placements of unplaced living teammates outside
            // pursuit/skill/portal branching using exact symmetry quotients & lossless tile compression.
            var unplacedTmSplit = TryEvaluateUnplacedTeammatePlacementSplitV2(
                board, eligibleMonsters, players, localPlayerIdx, localPlayerId, candidateSpec,
                maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                difficulty, isTeammateActor, actorDisplayLabel, tileStops, mapId,
                tileBrewHealTotals, tileLandTypes, overrideBrewHeal, suppressLandTypeEffects);
            if (unplacedTmSplit != null)
                return unplacedTmSplit;

            // v1.4.1 (S5): Split small known teammate Born sets once OUTSIDE all monster/portal evaluations
            // so post-Crane monsters observe a single consistent teammate Born destination!
            var unkTmBornSplit = TryEvaluateUnknownTeammateBornSplit(
                board, eligibleMonsters, players, localPlayerIdx, localPlayerId, candidateSpec,
                maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                difficulty, isTeammateActor, actorDisplayLabel, tileStops, mapId,
                tileBrewHealTotals, tileLandTypes, overrideBrewHeal, suppressLandTypeEffects);
            if (unkTmBornSplit != null)
                return unkTmBornSplit;

            // Re-review #3 (High #1 + Medium #3): When room difficulty is unknown (< 0) and any difficulty-gated
            // skill is present (Swallow, Crane, Omen/Chaos, GawuKid), evaluate each distinct concrete difficulty regime
            // separately and merge their exact summaries so neither Swallow attacks are dropped as false "安全" nor
            // mutually exclusive Crane outcomes corrupt expected-attack lower bounds!
            if (difficulty < 0)
            {
                var regimes = ResolveUnknownDifficultyRegimes(eligibleMonsters);
                if (regimes != null)
                {
                    var orderedForDiff = new MonsterState[eligibleMonsters.Count];
                    for (int i = 0; i < eligibleMonsters.Count; i++) orderedForDiff[i] = eligibleMonsters[i].EvalState;
                    var perDiff = new List<LandingTileThreatSummary>(regimes.Length);
                    for (int ri = 0; ri < regimes.Length; ri++)
                    {
                        perDiff.Add(EvaluateSingleCandidateInternal(
                            board, eligibleMonsters, players, localPlayerIdx, localPlayerId, candidateSpec,
                            maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                            regimes[ri], isTeammateActor, actorDisplayLabel, tileStops, mapId,
                            tileBrewHealTotals, tileLandTypes, overrideBrewHeal, suppressLandTypeEffects));
                    }
                    return CombineUnknownActorBornSummaries(
                        perDiff, board, orderedForDiff, rawSelf, candidateSpec, new List<int>(0),
                        difficulty: 2, maxDisplayEntries, isTeammateActor, actorDisplayLabel,
                        bornSignatureBudgetExceeded: false, players, CollectKnownBornTiles(board, tileStops),
                        tileStops, tileBrewHealTotals, tileLandTypes, isDifficultyMerge: true,
                        overrideBrewHeal: overrideBrewHeal, suppressLandTypeEffects: suppressLandTypeEffects);
                }
            }

            // R2-03: When mobile Extreme 1018 (ChasesProblemStudent + Martial Law possible) faces incomplete-inventory
            // unmarked players whose marks can cross the Martial Law threshold, branch concrete mark assignments so
            // 1018 pursuit, combat, 101811 removal, and 101812 Martial Law stay 100% consistent on every branch.
            if (!LandingDirectDamageSimulator.ExactProblemStudentMarksOverride)
            {
                var markSplitSummary = TryEvaluateIncompleteProblemStudentSplit(
                    board, eligibleMonsters, players, localPlayerIdx, localPlayerId, candidateSpec,
                    maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                    difficulty, isTeammateActor, actorDisplayLabel, tileStops, mapId,
                    tileBrewHealTotals, tileLandTypes, overrideBrewHeal, suppressLandTypeEffects);
                if (markSplitSummary != null)
                    return markSplitSummary;
            }

            // R6-H6: A landing on a Portal tile (LandType.Portal = 3) relocates the actor to another Portal tile
            // after entrance land buffs resolve. Evaluate authoritative destination portal(s) directly, and for
            // multi-portal boards combine destination risks WITHOUT inventing portal probabilities!
            if (!suppressLandTypeEffects &&
                tileLandTypes != null &&
                tileLandTypes.TryGetValue(candidateSpec.LandId, out int candLandType) &&
                candLandType == LandingEvaluationContext.LandTypePortal)
            {
                var otherPortals = new List<int>(4);
                foreach (var kv in tileLandTypes)
                {
                    if (kv.Value == LandingEvaluationContext.LandTypePortal &&
                        kv.Key != candidateSpec.LandId &&
                        board.Contains(kv.Key))
                    {
                        otherPortals.Add(kv.Key);
                    }
                }
                otherPortals.Sort();
                int entranceBrewHeal = overrideBrewHeal.HasValue
                    ? Math.Max(0, overrideBrewHeal.Value)
                    : LandingDirectDamageSimulator.ResolveStackedBrewHeal(
                        rawSelf, candidateSpec.LandId, candidateSpec.Kind, tileStops, tileBrewHealTotals);
                bool hasRoadblockOnPortal = rawSelf != null && !rawSelf.IgnoresRoadblocks &&
                    (candidateSpec.Kind == LandingCandidateKind.ForcedRoadblock ||
                     candidateSpec.Kind == LandingCandidateKind.ForcedReinforcedRoadblock ||
                     (tileStops != null && tileStops.TryGetValue(candidateSpec.LandId, out var portalStopFlags) &&
                      (portalStopFlags & (TileStopFlags.ForcedRoadblock | TileStopFlags.ForcedReinforcedRoadblock)) != 0));
                bool portalActorHasBorn = rawSelf != null && rawSelf.BornLandId >= 0 && board.Contains(rawSelf.BornLandId);

                LandingTileThreatSummary EvalPortalDestCached(int destId)
                {
                    var session = s_activeEvalSession;
                    string pKey = null;
                    if (session != null && session.Matches(board, eligibleMonsters, localPlayerId))
                    {
                        pKey = EvalSessionCache.BuildPortalDestKey(destId, candidateSpec.Kind, entranceBrewHeal, difficulty, maxDisplayEntries, players);
                        if (session.TryGetPortalDest(pKey, out var cachedDest))
                            return cachedDest;
                    }
                    var builtDest = EvaluateSingleCandidateInternal(
                        board, eligibleMonsters, players, localPlayerIdx, localPlayerId,
                        new LandingCandidateSpec(destId, candidateSpec.Kind),
                        maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                        difficulty, isTeammateActor, actorDisplayLabel, tileStops, mapId,
                        tileBrewHealTotals, tileLandTypes,
                        overrideBrewHeal: entranceBrewHeal, suppressLandTypeEffects: true);
                    if (pKey != null) session.PutPortalDest(pKey, builtDest);
                    return builtDest;
                }

                if (otherPortals.Count == 1 && !hasRoadblockOnPortal)
                {
                    int dest = otherPortals[0];
                    var destSummary = EvalPortalDestCached(dest);
                    return ReprojectSummaryToCandidate(
                        destSummary, candidateSpec, "传送门", forceUnresolved: false, maxDisplayEntries, isPortalLanding: true);
                }
                if (otherPortals.Count >= 1)
                {
                    // Re-review #4/#5/#9 (#3): When ANY living player (actor OR teammate) has unknown starting HP on a
                    // multi-exit portal with HP-sensitive/direct-damage monsters, hold feasible starting HPs fixed OUTSIDE
                    // portal exit averaging so exits never mix incompatible actor/teammate HPs!
                    var jointHpPortalSummary = TryEvaluateJointUnknownHpSplit(
                        board, eligibleMonsters, players, localPlayerIdx, localPlayerId, candidateSpec,
                        maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                        difficulty, isTeammateActor, actorDisplayLabel, tileStops, mapId,
                        tileBrewHealTotals, tileLandTypes, overrideBrewHeal, suppressLandTypeEffects,
                        actorBrewHeal: entranceBrewHeal, requireOverInternalBudgetOnly: false);
                    if (jointHpPortalSummary != null)
                        return jointHpPortalSummary;

                    var possibleDests = new List<int>(otherPortals.Count + (hasRoadblockOnPortal ? 1 : 0));
                    if (hasRoadblockOnPortal) possibleDests.Add(candidateSpec.LandId);
                    possibleDests.AddRange(otherPortals);

                    // A04: When the actor's Born tile is unknown and Cranes may teleport, fix the actor's Born tile
                    // OUTSIDE portal exit averaging so one actor never uses different Born tiles across exits!
                    List<int> portalKnownBornTiles = CollectKnownBornTiles(board, tileStops);
                    int? portalSingletonBorn = portalKnownBornTiles.Count == 1 ? (int?)portalKnownBornTiles[0] : null;
                    if (!portalActorHasBorn && !portalSingletonBorn.HasValue &&
                        rawSelf != null && rawSelf.IsSkillTargetable &&
                        (CanAnyPossibleCraneReachAnyLand(board, eligibleMonsters, difficulty, possibleDests, includeUnplacedCranes: true) ||
                         CanAnyPossibleArchmage1078ExileActor(board, eligibleMonsters, includeUnplaced: true)))
                    {
                        var orderedForPortal = new MonsterState[eligibleMonsters.Count];
                        for (int i = 0; i < eligibleMonsters.Count; i++)
                            orderedForPortal[i] = eligibleMonsters[i].EvalState;
                        var candidateBornSet = new HashSet<int>();
                        bool portalBornBudgetExceeded = false;
                        for (int pi = 0; pi < possibleDests.Count; pi++)
                        {
                            var destBorns = CollectFeasibleActorBornDestinations(
                                board, eligibleMonsters, orderedForPortal, possibleDests[pi], portalKnownBornTiles, rawSelf, players,
                                out bool destExceeded);
                            if (destExceeded) portalBornBudgetExceeded = true;
                            for (int bi = 0; bi < destBorns.Count; bi++) candidateBornSet.Add(destBorns[bi]);
                        }
                        if (candidateBornSet.Count > 0)
                        {
                            var candidateBorns = new List<int>(candidateBornSet);
                            candidateBorns.Sort();
                            var perBornPortalSummaries = new List<LandingTileThreatSummary>(candidateBorns.Count);
                            for (int bi = 0; bi < candidateBorns.Count; bi++)
                            {
                                int fixedBorn = candidateBorns[bi];
                                var destSummariesForBorn = new List<LandingTileThreatSummary>(possibleDests.Count);
                                for (int pi = 0; pi < possibleDests.Count; pi++)
                                {
                                    destSummariesForBorn.Add(EvaluateSingleCandidateWithFixedActorBorn(
                                        board, eligibleMonsters, players, localPlayerIdx, localPlayerId,
                                        new LandingCandidateSpec(possibleDests[pi], candidateSpec.Kind),
                                        maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                                        difficulty, isTeammateActor, actorDisplayLabel, tileStops, portalKnownBornTiles,
                                        actorBornOverride: fixedBorn, reportActorHasBorn: false, mapId: mapId,
                                        tileBrewHealTotals: tileBrewHealTotals, tileLandTypes: tileLandTypes,
                                        overrideBrewHeal: entranceBrewHeal, suppressLandTypeEffects: true));
                                }
                                perBornPortalSummaries.Add(CombinePortalDestinationSummaries(
                                    destSummariesForBorn, candidateSpec, possibleDests, maxDisplayEntries,
                                    isTeammateActor, actorDisplayLabel, actorHasBorn: false));
                            }
                            if (perBornPortalSummaries.Count == 1 && !portalBornBudgetExceeded)
                                return perBornPortalSummaries[0];
                            return CombineUnknownActorBornSummaries(
                                perBornPortalSummaries, board, orderedForPortal, rawSelf, candidateSpec, candidateBorns,
                                difficulty, maxDisplayEntries, isTeammateActor, actorDisplayLabel,
                                portalBornBudgetExceeded, players, portalKnownBornTiles, tileStops, tileBrewHealTotals, tileLandTypes,
                                overrideBrewHeal: entranceBrewHeal, suppressLandTypeEffects: true);
                        }
                    }

                    var destSummaries = new List<LandingTileThreatSummary>(possibleDests.Count);
                    for (int pi = 0; pi < possibleDests.Count; pi++)
                    {
                        destSummaries.Add(EvalPortalDestCached(possibleDests[pi]));
                    }
                    return CombinePortalDestinationSummaries(
                        destSummaries, candidateSpec, possibleDests, maxDisplayEntries, isTeammateActor, actorDisplayLabel, portalActorHasBorn);
                }

                var entranceOnly = EvaluateSingleCandidateInternal(
                    board, eligibleMonsters, players, localPlayerIdx, localPlayerId,
                    candidateSpec, maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                    difficulty, isTeammateActor, actorDisplayLabel, tileStops, mapId,
                    tileBrewHealTotals, tileLandTypes,
                    overrideBrewHeal: entranceBrewHeal, suppressLandTypeEffects: true);
                return ReprojectSummaryToCandidate(
                    entranceOnly, candidateSpec, "传送门", forceUnresolved: false, maxDisplayEntries, isPortalLanding: true);
            }

            // Re-review #9 (#2): On direct (non-portal) landings, when unknown starting HP exceeds the simulator's
            // internal 24-world finite expansion budget (e.g. MaxHp = 25), hold starting HPs fixed OUTSIDE stochastic
            // routing across exact critical HPs so stochastic branches never mix incompatible starting HPs!
            {
                int directBrewHeal = overrideBrewHeal.HasValue
                    ? Math.Max(0, overrideBrewHeal.Value)
                    : LandingDirectDamageSimulator.ResolveStackedBrewHeal(
                        rawSelf, candidateSpec.LandId, candidateSpec.Kind, tileStops, tileBrewHealTotals);
                var directUnknownHpSummary = TryEvaluateJointUnknownHpSplit(
                    board, eligibleMonsters, players, localPlayerIdx, localPlayerId, candidateSpec,
                    maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                    difficulty, isTeammateActor, actorDisplayLabel, tileStops, mapId,
                    tileBrewHealTotals, tileLandTypes, overrideBrewHeal, suppressLandTypeEffects,
                    actorBrewHeal: directBrewHeal, requireOverInternalBudgetOnly: true);
                if (directUnknownHpSummary != null)
                    return directUnknownHpSummary;
            }

            List<int> knownBornTiles = CollectKnownBornTiles(board, tileStops);
            // R5-H2: Resolve a singleton Born tile immediately for actor (and any unknown-Born teammate)!
            int? singletonBorn = knownBornTiles.Count == 1 ? (int?)knownBornTiles[0] : null;
            bool selfHasKnownBorn = rawSelf.BornLandId >= 0 && board.Contains(rawSelf.BornLandId);
            if (!selfHasKnownBorn && !singletonBorn.HasValue &&
                rawSelf != null && rawSelf.IsSkillTargetable &&
                (CanAnyPossibleCraneReachLand(board, eligibleMonsters, difficulty, candidateSpec.LandId, includeUnplacedCranes: true) ||
                 CanAnyPossibleArchmage1078ExileActor(board, eligibleMonsters, includeUnplaced: true)))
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
                            actorBornOverride: candidateBorns[bi], reportActorHasBorn: false, mapId: mapId,
                            tileBrewHealTotals: tileBrewHealTotals, tileLandTypes: tileLandTypes,
                            overrideBrewHeal: overrideBrewHeal, suppressLandTypeEffects: suppressLandTypeEffects));
                    }
                    if (perDestSummaries.Count == 1 && !bornSignatureBudgetExceeded)
                        return perDestSummaries[0];
                    return CombineUnknownActorBornSummaries(
                        perDestSummaries, board, orderedForDest, rawSelf, candidateSpec, candidateBorns,
                        difficulty, maxDisplayEntries, isTeammateActor, actorDisplayLabel,
                        bornSignatureBudgetExceeded, players, knownBornTiles, tileStops, tileBrewHealTotals, tileLandTypes,
                        overrideBrewHeal: overrideBrewHeal, suppressLandTypeEffects: suppressLandTypeEffects);
                }
            }

            int? fixedBornOverride = (!selfHasKnownBorn && singletonBorn.HasValue) ? singletonBorn : null;
            bool reportHasBorn = selfHasKnownBorn || singletonBorn.HasValue;
            return EvaluateSingleCandidateWithFixedActorBorn(
                board, eligibleMonsters, players, localPlayerIdx, localPlayerId, candidateSpec,
                maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                difficulty, isTeammateActor, actorDisplayLabel, tileStops, knownBornTiles,
                actorBornOverride: fixedBornOverride, reportActorHasBorn: reportHasBorn, mapId: mapId,
                tileBrewHealTotals: tileBrewHealTotals, tileLandTypes: tileLandTypes,
                overrideBrewHeal: overrideBrewHeal, suppressLandTypeEffects: suppressLandTypeEffects);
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
            int mapId = -1,
            IReadOnlyDictionary<int, int> tileBrewHealTotals = null,
            IReadOnlyDictionary<int, int> tileLandTypes = null,
            int? overrideBrewHeal = null,
            bool suppressLandTypeEffects = false)
        {
            int candidateLandId = candidateSpec.LandId;
            int? singletonTeammateBorn = knownBornTiles != null && knownBornTiles.Count == 1 ? (int?)knownBornTiles[0] : null;
            var origSelf = actorBornOverride.HasValue
                ? ClonePlayerAtLand(players[localPlayerIdx], players[localPlayerIdx].LandId, players[localPlayerIdx].IsAlive, actorBornOverride)
                : players[localPlayerIdx];

            bool hasPossibleCrane = HasAnyPossibleCraneCaster(eligibleMonsters, difficulty);
            bool hasLonelyBoss = HasAnyLonelyBoss(eligibleMonsters);
            var hypotheticalPlayers = new List<TrackedPlayer>(players.Count);
            var trackedTeammates = new List<TrackedPlayer>(4);
            var unplacedDdTeammates = new List<TrackedPlayer>(4);
            var teammateBitById = new Dictionary<long, int>(4);
            bool hasPossibleArchmageExile = CanAnyPossibleArchmage1078ExileActor(board, eligibleMonsters, includeUnplaced: true);
            bool hasPossibleMartialLaw1018 = false;
            for (int ei = 0; ei < eligibleMonsters.Count; ei++)
            {
                var em = eligibleMonsters[ei].EvalState;
                if (em != null && em.HeroId == MonsterDiceModel.HeroIdSecurityOfficer_1018 &&
                    (em.Has1018ExtremeMartialLawPassive ||
                     difficulty >= MonsterDiceModel.MagicAcademyExtremeDifficulty ||
                     (difficulty < 0 && !em.HasCompleteBuffInventory)))
                {
                    hasPossibleMartialLaw1018 = true;
                    break;
                }
            }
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
                    bool trackForTeleportUnplaced = !board.Contains(p.LandId) &&
                        (hasPossibleCrane || hasPossibleArchmageExile) &&
                        p.IsSkillTargetable;
                    if ((board.Contains(p.LandId) || trackForTeleportUnplaced) && trackedTeammates.Count < 10)
                    {
                        trackedTeammates.Add(p);
                    }
                    else if (!board.Contains(p.LandId) &&
                             (p.IsSkillTargetable || p.IsTargetable || p.CanBeAttacked ||
                              p.HeroId == MonsterDiceModel.HeroIdPartner306 ||
                              IsPlayerSpecialMonsterTarget(eligibleMonsters, p.PlayerId) ||
                              (hasPossibleMartialLaw1018 && (p.HasProblemStudentMark || !p.HasCompleteBuffInventory)) ||
                              hasLonelyBoss))
                    {
                        // V13-R1-H6 + H7 + Re-review #12 (High #3) + R2-02: Retain unplaced living teammates (including
                        // untargetable passive aura providers, retained boss targets, Lonely observers, and marked 101812 holders).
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
                bool isBloodLossLand = !suppressLandTypeEffects &&
                    tileLandTypes != null &&
                    tileLandTypes.TryGetValue(candidateLandId, out int emptyLt) &&
                    emptyLt == LandingEvaluationContext.LandTypeBloodLoss;
                if (isBloodLossLand)
                {
                    int blDmg = LandingEvaluationContext.BloodLossTileDamageAmount;
                    int blBrewHeal = overrideBrewHeal.HasValue
                        ? Math.Max(0, overrideBrewHeal.Value)
                        : LandingDirectDamageSimulator.ResolveStackedBrewHeal(
                            origSelf, candidateLandId, candidateSpec.Kind, tileStops, tileBrewHealTotals);
                    LandingDirectDamageSimulator.ComputeActorLandingHpAfterEffects(
                        origSelf, blBrewHeal, optionalHeal: 0, landDamage: blDmg,
                        out _, out _, out _, out _);
                    var blEntry = new LandingDirectDamageEntry(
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
                        isUncertain: false);
                    var blSummary = new LandingTileThreatSummary(
                        candidateLandId,
                        Array.Empty<LandingMonsterThreatEntry>(),
                        Array.Empty<LandingConditionalThreatEntry>(),
                        anyAttackProbability: 0.0,
                        hasAnyPositiveSupport: false,
                        isAnyAttackExactCertain: false,
                        hasEarlierStackedDefender: false,
                        hasUnresolvedThreats: false,
                        isConditionalOnCurrentStatus: false,
                        qualificationNote: string.Empty,
                        formattedCardText: string.Empty,
                        hasEarlierCombatReduction: false,
                        fullCardText: null,
                        minAnyAttackProbability: 0.0,
                        minAnyAttackHasPositiveSupport: false,
                        baselineAnyAttackIsExactCertain: false,
                        candidateKind: candidateSpec.Kind,
                        isTeammateActor: isTeammateActor,
                        actorDisplayLabel: actorDisplayLabel,
                        willBeTeleportedByCrane: false,
                        craneTeleportUncertain: false,
                        craneTeleportLethalRisk: false,
                        craneTeleportNote: string.Empty,
                        craneTeleportLethalCertain: false,
                        directDamageEntries: new[] { blEntry },
                        totalDirectDamageMin: blDmg,
                        totalDirectDamageMax: blDmg,
                        hasAnyDirectDamage: true,
                        hasCertainDirectDamage: true,
                        hasUncertainDirectDamage: false,
                        directDamageLethalRisk: false,
                        directDamageLethalCertain: false);
                    return WithFormattedCard(blSummary, maxDisplayEntries);
                }

                var emptySummary = new LandingTileThreatSummary(
                    candidateLandId,
                    Array.Empty<LandingMonsterThreatEntry>(),
                    Array.Empty<LandingConditionalThreatEntry>(),
                    anyAttackProbability: 0.0,
                    hasAnyPositiveSupport: false,
                    isAnyAttackExactCertain: false,
                    hasEarlierStackedDefender: false,
                    hasUnresolvedThreats: false,
                    isConditionalOnCurrentStatus: false,
                    qualificationNote: string.Empty,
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
                knownBornTiles, reportActorHasBorn, mapId, actorStealthNoCombat: !origSelf.CanBeAttacked,
                tileBrewHealTotals: tileBrewHealTotals, tileLandTypes: tileLandTypes,
                overrideBrewHeal: overrideBrewHeal, suppressLandTypeEffects: suppressLandTypeEffects);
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
            bool actorStealthNoCombat = false,
            IReadOnlyDictionary<int, int> tileBrewHealTotals = null,
            IReadOnlyDictionary<int, int> tileLandTypes = null,
            int? overrideBrewHeal = null,
            bool suppressLandTypeEffects = false)
        {
            const int MaxSimulatedStates = 64;
            int candidateLandId = candidateSpec.LandId;
            var ddCtx = LandingDirectDamageSimulator.CreateContext(
                board, origSelf, candidateLandId, candidateSpec.Kind, ddTeammates,
                difficulty, mapId, knownBornTiles, tileStops, tileBrewHealTotals, tileLandTypes,
                overrideBrewHeal, suppressLandTypeEffects);
            var ddCtxNoActorCombat = LandingDirectDamageSimulator.CreateContext(
                board, origSelf, candidateLandId, candidateSpec.Kind, ddTeammates,
                difficulty, mapId, knownBornTiles, tileStops, tileBrewHealTotals, tileLandTypes,
                overrideBrewHeal, suppressLandTypeEffects);
            // V13-R1-H1 + R6-H1/H7: Apply confirmed landing heals (stacked Gourd/Brew + ordinary Heal/Fill/Born)
            // to origSelf BEFORE any monster pre-roll skill simulation (e.g. Crane lethality cast-pruning)!
            if (ddCtx.ActorBrewHealApplied > 0 && origSelf != null && origSelf.HasHp)
            {
                long rawPostHeal = Math.Max(0L, (long)origSelf.Hp) + ddCtx.ActorBrewHealApplied;
                int postHealHp = origSelf.MaxHp > 0
                    ? (int)Math.Min((long)origSelf.MaxHp, rawPostHeal)
                    : (int)Math.Min((long)int.MaxValue, rawPostHeal);
                origSelf = ClonePlayerAtLand(origSelf, origSelf.LandId, origSelf.IsAlive, hpOverride: postHealHp);
            }
            var ddStepsByMonster = new DirectDamageStepFeedback[eligibleMonsters.Count];
            var ddStepsNoActorCombat = new DirectDamageStepFeedback[eligibleMonsters.Count];
            var postCombatMinAliveHadHit = new double[eligibleMonsters.Count];
            var ddStepCanDamageActor = new bool[eligibleMonsters.Count];
            var entryAliveMinProbs = new List<double>(eligibleMonsters.Count);
            var entryRawMaxProbs = new List<double>(eligibleMonsters.Count);
            bool anyEntryLoweredByUnplacedFallback = false;
            bool anyFallbackTileOrWitnessTruncated = false;
            HashSet<int> fallbackAffectedMonsterIndices = null;
            List<(int MonsterIdx, TrackedPlayer Teammate, int Tile)> fallbackLowerWitnesses = null;
            bool allEntriesTrackedInDdExp = true;
            double maxProbAliveAndNoHit = 1.0;
            double prevMaxAliveForAny = 1.0;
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
                var computed = ComputeFirstContactCached(
                    board,
                    monsterIdx,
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
            bool hasComputationalUnresolved = false;
            List<string> reachableUnplacedNames = null;
            bool willBeTeleportedByCrane = false;
            bool craneTeleportUncertain = false;
            bool craneTeleportLethalRisk = false;
            bool craneTeleportLethalCertain = false;
            string craneCasterName = string.Empty;

            var primaryState = initialState;
            bool anyDynamicCrimeShiftPossible = false;
            bool earlierOfficer = false;
            bool anyCrimeWeightedEntry = false;
            bool anyRangedCombatHitActor = false;
            int jointEntryCount = 0;
            double ddAnyHitMin = 0.0, ddAnyHitMax = 0.0;
            bool ddAnyHitMinPos = false, ddAnyHitMaxPos = false;
            bool ddAnyHitMinExact = false, ddAnyHitMaxExact = false;

            for (int mi = 0; mi < eligibleMonsters.Count; mi++)
            {
                var item = eligibleMonsters[mi];
                // 101811 and 101812 can change the next officer's target independently in each history.
                bool routeByMarks = earlierOfficer && item.EvalState.ChasesProblemStudent;
                earlierOfficer |= item.EvalState.HeroId == MonsterDiceModel.HeroIdSecurityOfficer_1018;
                var ddStep = LandingDirectDamageSimulator.AdvanceOneMonster(
                    ddCtx, mi, item.EvalState, item.DisplayName, hypotheticalPlayers);
                ddStepsByMonster[mi] = ddStep;
                ddStepsNoActorCombat[mi] = LandingDirectDamageSimulator.AdvanceOneMonster(
                    ddCtxNoActorCombat, mi, item.EvalState, item.DisplayName, hypotheticalPlayers);
                if (ddStep.PreMoveRangedCombat.HasThreat)
                {
                    anyRangedCombatHitActor = true;
                    var rc = ddStep.PreMoveRangedCombat;
                    var rcEntry = BuildRangedCombatThreatEntry(item, rc);
                    entries.Add(rcEntry);
                    entryAliveMinProbs.Add(rc.MinProb);
                    entryRawMaxProbs.Add(rc.MaxProb);
                    if (rc.MaxPos) hasAnyPositiveSupport = true;
                    if (rc.MaxExact) baselineAnyCertain = true;
                    anyAttackProb += maxProbAliveAndNoHit * rc.MaxProb;
                    maxProbAliveAndNoHit *= (1.0 - rc.MaxProb);
                    anyCrimeWeightedEntry = true;
                    if (allEntriesTrackedInDdExp && !ddCtx.FrontierOverflowUnresolved &&
                        LandingDirectDamageSimulator.ComputeWorldGroupedAnyMovementHitBounds(
                            ddCtx, out double jMin, out double jMax, out bool jMinPos, out bool jMaxPos,
                            out bool jMinExact, out bool jMaxExact))
                    {
                        jointEntryCount = entries.Count;
                        ddAnyHitMin = jMin;
                        ddAnyHitMax = jMax;
                        ddAnyHitMinPos = jMinPos;
                        ddAnyHitMaxPos = jMaxPos;
                        ddAnyHitMinExact = jMinExact;
                        ddAnyHitMaxExact = jMaxExact;
                    }
                }
                if (item.EvalState.HeroId == MonsterDiceModel.HeroIdLibraryWarden_1067 &&
                    (!item.EvalState.RequiresCrimeTarget || !item.EvalState.HasCompleteBuffInventory) &&
                    !(item.EvalState.HasHp && item.EvalState.Hp <= 0))
                {
                    anyDynamicCrimeShiftPossible = true;
                }
                ddStepCanDamageActor[mi] = ddCtx.ByMonsterIdx.TryGetValue(mi, out var ddAccMi) &&
                                           (ddAccMi.MaxDmgWhenHit > 0 || ddAccMi.HasUnresolvedUpperBound);
                bool isPinata = item.EvalState.HeroId == MonsterDiceModel.HeroIdPinata_1040;
                ulong preWalkGuarKo = isPinata ? 0UL : ddStep.GuaranteedKoTeammateMask;
                var preWalkFeasibleKoMasks = isPinata ? null : ddStep.FeasibleDirectKoMasks;
                bool preWalkActorGuarDead = !isPinata && ddStep.ActorGuaranteedDead;
                bool preWalkActorPossDead = !isPinata && ddStep.ActorPossibleDead;
                LandingDirectDamageSimulator.InspectStealthState(
                    ddCtx,
                    out bool actorStealthMayBeBrokenThisStep,
                    out bool actorStealthAlwaysBrokenThisStep,
                    out bool anyStealthMayBeBrokenThisStep);
                bool stepActorStealthNoCombat = actorStealthNoCombat && !actorStealthMayBeBrokenThisStep;
                bool IsPlayerStealthMayBeBrokenNow(long pid)
                {
                    if (!anyStealthMayBeBrokenThisStep || ddCtx.PlayerMeta == null || ddCtx.Frontier == null) return false;
                    for (int pi = 0; pi < ddCtx.PlayerMeta.Length; pi++)
                    {
                        var meta = ddCtx.PlayerMeta[pi];
                        if (meta == null || meta.PlayerId != pid) continue;
                        if (!LandingDirectDamageSimulator.HasBreakableStealth(meta) ||
                            LandingDirectDamageSimulator.IsPermanentlyUnattackableInMovement(meta))
                            return false;
                        for (int hi = 0; hi < ddCtx.Frontier.Count; hi++)
                        {
                            var fh = ddCtx.Frontier[hi];
                            if (pi < fh.Players.Length && fh.Players[pi].CanBeAlive && !fh.Players[pi].MustHaveStealth)
                                return true;
                        }
                        return false;
                    }
                    return false;
                }
                List<LandingDirectDamageSimulator.ExternalCombatWorld> stepCombatWorlds = null;
                List<LandingDirectDamageSimulator.ExternalCombatWorld> stepCombatWorldsNoActor = null;
                void RecordCombatWorldEncounters(
                    SkillSimulationState cwState,
                    int cwActorLand,
                    LandingDirectDamageSimulator.ExternalCombatEncounter[] encounters,
                    bool forceActorUnk = false,
                    bool actorKnownBornFallback = false,
                    int reqSkillMonsterIdx = -1,
                    HashSet<int> reqSkillOrigins = null,
                    bool hasCrimeMaskConstraint = false,
                    uint requiredCrimePosMask = 0u,
                    uint origCrimePosMask = 0u,
                    int[] crimeMaskDdPlayerIndices = null,
                    bool hasExplicitActorHitBounds = false,
                    double worldActorMinHit = 0.0,
                    double worldActorMaxHit = 0.0,
                    bool worldActorMinPos = false,
                    bool worldActorMaxPos = false,
                    bool worldActorMinExact = false,
                    bool worldActorMaxExact = false,
                    bool worldHasExtraMinReduction = false,
                    bool hasRoutingMask = true,
                    uint breakableStealthBits = 0u)
                {
                    bool hasEncs = encounters != null && encounters.Length > 0;
                    if (!hasEncs && !hasCrimeMaskConstraint && !hasExplicitActorHitBounds) return;
                    var safeEncs = hasEncs ? encounters : Array.Empty<LandingDirectDamageSimulator.ExternalCombatEncounter>();
                    stepCombatWorlds ??= new List<LandingDirectDamageSimulator.ExternalCombatWorld>(4);
                    var tiles = BuildWorldPlayerTiles(board, trackedTeammates, ddTeammates, cwState, cwActorLand, forceActorUnk);
                    stepCombatWorlds.Add(new LandingDirectDamageSimulator.ExternalCombatWorld(
                        tiles, safeEncs, actorKnownBornFallback, reqSkillMonsterIdx, reqSkillOrigins,
                        hasCrimeMaskConstraint, requiredCrimePosMask, origCrimePosMask, crimeMaskDdPlayerIndices,
                        hasExplicitActorHitBounds, worldActorMinHit, worldActorMaxHit,
                        worldActorMinPos, worldActorMaxPos, worldActorMinExact, worldActorMaxExact,
                        worldHasExtraMinReduction, routeByMarks, hasRoutingMask, breakableStealthBits));

                    // Re-review #4/#5 (High #1/#2): Mirror teammate-only combat encounters into ddCtxNoActorCombat
                    // (stripping actorHit and re-normalizing conditional probability given no actor hit) so missed
                    // rolls never injure a teammate and no-prior-actor-hit histories stay Bayes-exact!
                    bool allExact = true;
                    double sumActorHitP = 0.0;
                    for (int ei = 0; ei < safeEncs.Length; ei++)
                    {
                        if (safeEncs[ei].Probability < 0.0) { allExact = false; break; }
                        if (safeEncs[ei].ActorHit) sumActorHitP += safeEncs[ei].Probability;
                    }
                    double noActorMass = allExact ? Math.Max(0.0, 1.0 - sumActorHitP) : -1.0;
                    List<LandingDirectDamageSimulator.ExternalCombatEncounter> tmOnly = null;
                    for (int ei = 0; ei < safeEncs.Length; ei++)
                    {
                        if (safeEncs[ei].TeammateMask != 0UL && !safeEncs[ei].ActorHit)
                        {
                            double condP = (allExact && noActorMass > 1e-12)
                                ? Math.Min(1.0, safeEncs[ei].Probability / noActorMass)
                                : -1.0;
                            tmOnly ??= new List<LandingDirectDamageSimulator.ExternalCombatEncounter>(safeEncs.Length);
                            tmOnly.Add(new LandingDirectDamageSimulator.ExternalCombatEncounter(false, safeEncs[ei].TeammateMask, condP, safeEncs[ei].GuaranteedTeammateMask));
                        }
                    }
                    if ((tmOnly != null && tmOnly.Count > 0) || hasCrimeMaskConstraint || (hasExplicitActorHitBounds && noActorMass > 1e-12))
                    {
                        stepCombatWorldsNoActor ??= new List<LandingDirectDamageSimulator.ExternalCombatWorld>(4);
                        stepCombatWorldsNoActor.Add(new LandingDirectDamageSimulator.ExternalCombatWorld(
                            tiles,
                            tmOnly != null ? tmOnly.ToArray() : Array.Empty<LandingDirectDamageSimulator.ExternalCombatEncounter>(),
                            actorKnownBornFallback, reqSkillMonsterIdx, reqSkillOrigins,
                            hasCrimeMaskConstraint, requiredCrimePosMask, origCrimePosMask, crimeMaskDdPlayerIndices,
                            hasExplicitActorHitBounds, routeByMarks: routeByMarks,
                            hasRoutingMask: hasRoutingMask, breakableStealthBits: breakableStealthBits));
                    }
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
                bool sawWalkBranch = false;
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
                    bool hastePair = branches.Count == 2 && branches[0].GainedSwallowHaste != branches[1].GainedSwallowHaste &&
                        branches[0].PostState.Equals(branches[1].PostState);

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
                        // v1.4.0: Assume every living teammate survives the entire monster attack round.
                        var postStateAfterGuar = br.PostState;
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
                            hasComputationalUnresolved = true;
                            overflowMerged = hasOverflowMerged
                                ? MergeOverflowSimulationState(overflowMerged, postStateAfterGuar)
                                : postStateAfterGuar;
                            hasOverflowMerged = true;
                        }
                        // v1.4.0: Assume all living teammates survive the entire monster attack round (no teammate-KO branching).
                        var walkVariants = new List<(SkillSimulationState State, bool IsBaseline, string Cause)>(1)
                        {
                            (postStateAfterGuar, isBaselineBranch, branchCause)
                        };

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
                            ddTeammates.Count > 0)
                        {
                            bool monsterHasStep = item.IsUnplacedCombatant
                                ? (baseUnplacedOrigins == null
                                    ? board.ActiveDirectedEdgeCount > 0
                                    : HasAnyOriginWithOutgoingEdge(board, baseUnplacedOrigins))
                                : (board.Contains(item.EvalState.CurrentLandId) && board.GetValidNeighbors(item.EvalState.CurrentLandId).Count > 0);
                            if (monsterHasStep)
                            {
                                for (int ti = 0; ti < trackedTeammates.Count && ti < 63; ti++)
                                {
                                    if ((postStateAfterGuar.AliveTeammatesMask & (1UL << ti)) == 0UL) continue;
                                    if (postStateAfterGuar.IsTeammateTeleportDestinationUnknown(ti)) continue;
                                    var tt = trackedTeammates[ti];
                                    if (tt == null || !tt.IsAlive || tt.IsConfirmedAbsent || tt.IsPresenceQuarantined) continue;
                                    if (!tt.CanBeAttacked && !IsPlayerStealthMayBeBrokenNow(tt.PlayerId)) continue;
                                    int effTmLand = LandingThreatSkillSimulator.ResolvePlayerEffectiveLand(board, tt, tt.LandId, postStateAfterGuar.IsTeammateTeleported(ti));
                                    if (board.Contains(effTmLand)) continue;
                                    bool ttTaunt = item.EvalState.IsTaunted && item.EvalState.TauntTargetPlayerId == tt.PlayerId;
                                    if (item.EvalState.RequiresCrimeTarget && tt.CrimeNum <= 0 && !ttTaunt) continue;
                                    unplacedExtraTmMask |= (1UL << ti);
                                }
                                for (int uti = trackedTeammates.Count; uti < ddTeammates.Count && uti < 63; uti++)
                                {
                                    var ut = ddTeammates[uti];
                                    if (ut == null || !ut.IsAlive || ut.IsConfirmedAbsent || ut.IsPresenceQuarantined) continue;
                                    if (!ut.CanBeAttacked && !IsPlayerStealthMayBeBrokenNow(ut.PlayerId)) continue;
                                    bool utTaunt = item.EvalState.IsTaunted && item.EvalState.TauntTargetPlayerId == ut.PlayerId;
                                    if (item.EvalState.RequiresCrimeTarget && ut.CrimeNum <= 0 && !utTaunt) continue;
                                    unplacedExtraTmMask |= (1UL << uti);
                                }
                            }
                        }

                        if (item.IsUnplacedCombatant && br.EffectiveDistribution.CanMove && lonelyCanReachAnyOrigin && !baseUnplacedOriginsImpossible)
                        {
                            // R6-M1: Collect distinct origin buckets from this unplaced monster's own pre-walk direct-damage
                            // skill (e.g. Jelly dist > 5 shield-break vs dist <= 5 miss) so its movement combat ONLY widens
                            // HP on histories whose skill origin set actually intersects a movement-reachable origin!
                            List<HashSet<int>> ownSkillOriginBuckets = null;
                            bool hasUnconstrainedOwnSkill = false;
                            if (ddCtx != null && ddCtx.Frontier != null)
                            {
                                for (int fhi = 0; fhi < ddCtx.Frontier.Count; fhi++)
                                {
                                    var fh = ddCtx.Frontier[fhi];
                                    if (fh.LastUnplacedSkillMonsterIdx != mi) continue;
                                    if (fh.LastUnplacedSkillOrigins == null)
                                    {
                                        hasUnconstrainedOwnSkill = true;
                                        continue;
                                    }
                                    ownSkillOriginBuckets ??= new List<HashSet<int>>(4);
                                    bool dupBucket = false;
                                    for (int sbi = 0; sbi < ownSkillOriginBuckets.Count; sbi++)
                                    {
                                        if (ReferenceEquals(ownSkillOriginBuckets[sbi], fh.LastUnplacedSkillOrigins) ||
                                            ownSkillOriginBuckets[sbi].SetEquals(fh.LastUnplacedSkillOrigins))
                                        {
                                            dupBucket = true;
                                            break;
                                        }
                                    }
                                    if (!dupBucket) ownSkillOriginBuckets.Add(fh.LastUnplacedSkillOrigins);
                                }
                                if (ownSkillOriginBuckets != null && ownSkillOriginBuckets.Count > 0 && hasUnconstrainedOwnSkill)
                                    ownSkillOriginBuckets.Add(null);
                            }
                            int bucketCount = (ownSkillOriginBuckets != null && ownSkillOriginBuckets.Count > 0)
                                ? ownSkillOriginBuckets.Count
                                : 1;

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
                                var unpActor = (actorStealthNoCombat && actorStealthMayBeBrokenThisStep && origSelf != null)
                                    ? ClonePlayerAtLand(origSelf, origSelf.LandId, origSelf.IsAlive)
                                    : origSelf;
                                if (unpActor != null && !ReferenceEquals(unpActor, origSelf))
                                    unpActor.CanBeAttacked = true;
                                if (anyStealthMayBeBrokenThisStep && statePlayersForUnp != null)
                                {
                                    var unpPlayers = new List<TrackedPlayer>(statePlayersForUnp.Count);
                                    for (int upi = 0; upi < statePlayersForUnp.Count; upi++)
                                    {
                                        var up = statePlayersForUnp[upi];
                                        if (up != null && !up.CanBeAttacked && IsPlayerStealthMayBeBrokenNow(up.PlayerId))
                                        {
                                            var upc = ClonePlayerAtLand(up, up.LandId, up.IsAlive);
                                            upc.CanBeAttacked = true;
                                            unpPlayers.Add(upc);
                                        }
                                        else unpPlayers.Add(up);
                                    }
                                    statePlayersForUnp = unpPlayers;
                                }

                                for (int obi = 0; obi < bucketCount; obi++)
                                {
                                    HashSet<int> skillBucket = (ownSkillOriginBuckets != null && ownSkillOriginBuckets.Count > 0)
                                        ? ownSkillOriginBuckets[obi]
                                        : null;
                                    HashSet<int> effOrigins = variantOrigins;
                                    if (skillBucket != null)
                                    {
                                        if (variantOrigins == null)
                                        {
                                            effOrigins = skillBucket;
                                        }
                                        else
                                        {
                                            effOrigins = new HashSet<int>(variantOrigins);
                                            effOrigins.IntersectWith(skillBucket);
                                        }
                                        if (effOrigins.Count == 0) continue;
                                    }

                                    bool unplacedActorHit = !stepActorStealthNoCombat && !preWalkActorGuarDead &&
                                        CanUnplacedCombatantReachActor(
                                            board, item.EvalState, br, uState, statePlayersForUnp,
                                            unpActor, br.EffectiveActorLandId, knownBornTiles, effOrigins);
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
                                    ulong unkPosTmMask = (effOrigins == null || HasAnyOriginWithOutgoingEdge(board, effOrigins))
                                        ? unplacedExtraTmMask
                                        : 0UL;
                                    if (unplacedActorHit)
                                    {
                                        if (uState.IsActorTeleportDestinationUnknown || br.EffectiveActorLandId < 0)
                                            unkPosActorHit = true;
                                        else
                                            byTile[br.EffectiveActorLandId] = (true, 0UL);
                                    }
                                    for (int ti = 0; ti < trackedTeammates.Count && ti < 10; ti++)
                                    {
                                        var unpTm = trackedTeammates[ti];
                                        if (unpTm != null && !unpTm.CanBeAttacked && IsPlayerStealthMayBeBrokenNow(unpTm.PlayerId))
                                        {
                                            unpTm = ClonePlayerAtLand(unpTm, unpTm.LandId, unpTm.IsAlive);
                                            unpTm.CanBeAttacked = true;
                                        }
                                        if (CanUnplacedCombatantReachTeammate(
                                                board, item.EvalState, br, uState, statePlayersForUnp,
                                                unpTm, ti, knownBornTiles, effOrigins, localPlayerId))
                                        {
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
                                            // v1.4.0: Do not branch on teammate KO from unplaced movement combat.
                                        }
                                    }
                                    if (byTile.Count > 0 || unkPosActorHit || unkPosTmMask != 0UL)
                                    {
                                        var encList = new List<LandingDirectDamageSimulator.ExternalCombatEncounter>(byTile.Count + 2);
                                        foreach (var ekv in byTile)
                                            encList.Add(new LandingDirectDamageSimulator.ExternalCombatEncounter(ekv.Value.ActorHit || unkPosActorHit, ekv.Value.TmMask | unkPosTmMask));
                                        if (unkPosActorHit || unkPosTmMask != 0UL)
                                            encList.Add(new LandingDirectDamageSimulator.ExternalCombatEncounter(unkPosActorHit, unkPosTmMask));
                                        RecordCombatWorldEncounters(
                                            uState,
                                            br.EffectiveActorLandId,
                                            encList.ToArray(),
                                            reqSkillMonsterIdx: skillBucket != null ? mi : -1,
                                            reqSkillOrigins: skillBucket);
                                    }
                                }
                            }
                        }

                        if (!item.CanInitiateCombat) continue;

                        for (int wvi = 0; wvi < walkVariants.Count; wvi++)
                        {
                            var wState = walkVariants[wvi].State;
                            LandingMonsterThreatEntry WidenForPlacements(LandingMonsterThreatEntry entry,
                                List<TrackedPlayer> statePlayers, List<TrackedPlayer> teammates, out bool changed,
                                TrackedPlayer actorOverride = null)
                            {
                                changed = false;
                                if (wState.IsActorTeleportDestinationUnknown || teammates.Count == 0) return entry;
                                var widened = WidenEntryForUnknownPositionTeammatesFallback(
                                    board, mi, item, br.EffectiveDistribution, br.EffectiveActorLandId,
                                    actorOverride ?? origSelf, trackedTeammates, teammates, statePlayers,
                                    localPlayerIdx, localPlayerId, wState, knownBornTiles, entry,
                                    out bool fbLoweredMin, out bool fbUpperIncomplete, out bool fbTruncated, out bool fbAffected,
                                    ref fallbackLowerWitnesses);
                                if (fbLoweredMin) anyEntryLoweredByUnplacedFallback = true;
                                if (fbTruncated) anyFallbackTileOrWitnessTruncated = true;
                                if (fbAffected)
                                {
                                    fallbackAffectedMonsterIndices ??= new HashSet<int>();
                                    fallbackAffectedMonsterIndices.Add(item.SourceMonsterIndex);
                                }
                                if (fbUpperIncomplete)
                                {
                                    hasUnresolved = true;
                                    hasOtherUnresolved = true;
                                    hasComputationalUnresolved = true;
                                }
                                // The original encounter groups describe only the initial placement.
                                changed = CompareOutcomeStrength(widened, entry) != 0 || CompareEntryLowerBound(widened, entry) != 0;
                                return widened;
                            }

                            LandingMonsterThreatEntry grouped = null;
                            bool placementChanged = false;
                            FirstContactEvaluation eval = null;
                            LandingMonsterThreatEntry unkBornEntry = null;
                            if (br.EffectiveDistribution.CanMove)
                            {
                                if (stepActorStealthNoCombat || preWalkActorGuarDead)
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
                                    Func<int, SkillSimulationState, MonsterStepDistribution, int, FirstContactEvaluation> getEvalKnownBorn = GetOrEvaluate;
                                    var kbPlayers = GetPlayersFor(wState);
                                    var kbActor = origSelf;
                                    if (actorStealthNoCombat && actorStealthMayBeBrokenThisStep)
                                    {
                                        kbActor = origSelf != null ? ClonePlayerAtLand(origSelf, origSelf.LandId, origSelf.IsAlive) : null;
                                        if (kbActor != null) kbActor.CanBeAttacked = true;
                                        var brokenPlayers = new List<TrackedPlayer>(kbPlayers.Count);
                                        for (int kbi = 0; kbi < kbPlayers.Count; kbi++)
                                        {
                                            var kbp = kbPlayers[kbi];
                                            if (kbp != null && kbi == localPlayerIdx && !kbp.CanBeAttacked)
                                            {
                                                var kbpc = ClonePlayerAtLand(kbp, kbp.LandId, kbp.IsAlive);
                                                kbpc.CanBeAttacked = true;
                                                brokenPlayers.Add(kbpc);
                                            }
                                            else brokenPlayers.Add(kbp);
                                        }
                                        kbPlayers = brokenPlayers;
                                        getEvalKnownBorn = (mIdx, ps, d, effLand) =>
                                        {
                                            var evalP = (localPlayerIdx >= 0 && localPlayerIdx < kbPlayers.Count &&
                                                         kbPlayers[localPlayerIdx] != null &&
                                                         kbPlayers[localPlayerIdx].LandId != effLand)
                                                ? ClonePlayersWithActorAt(kbPlayers, localPlayerIdx, effLand)
                                                : kbPlayers;
                                            return ComputeFirstContactCached(
                                                board, mIdx, eligibleMonsters[mIdx].EvalState, evalP,
                                                localPlayerId, effLand, d.MaxSteps, collectEncounterGroups: true);
                                        };
                                    }
                                    grouped = EvaluateKnownBornSetThreat(
                                        mi, item, board, wState, br.EffectiveDistribution,
                                        knownBornTiles, getEvalKnownBorn, out eval, kbActor, trackedTeammates, kbPlayers, localPlayerIdx, localPlayerId);
                                    if (grouped != null && actorStealthNoCombat && actorStealthMayBeBrokenThisStep && !actorStealthAlwaysBrokenThisStep)
                                    {
                                        grouped = CloneEntryWithReduction(grouped, null, 0.0, double.NegativeInfinity, minPos: false, minExact: false, isReduction: false);
                                    }
                                    if (eval != null && eval.HasUnresolvedHorizon)
                                    {
                                        hasUnresolved = true;
                                        hasOtherUnresolved = true;
                                        hasComputationalUnresolved = true;
                                    }
                                }
                                else
                                {
                                    // v1.4.1 (S4 large-board): When direct-damage surviving histories strictly constrain
                                    // unplaced teammates to a small finite tile set, evaluate movement ONLY over those
                                    // surviving placements so impossible open-route hits are never paired with survival!
                                    var survivingConstrained = (!wState.IsActorTeleportDestinationUnknown && ddTeammates.Count > 0)
                                        ? LandingDirectDamageSimulator.TryCollectSurvivingUnknownTeammateTiles(ddCtx)
                                        : null;
                                    if (survivingConstrained != null &&
                                        TryEvaluateConstrainedSurvivingMovement(
                                            board, mi, item, br.EffectiveDistribution, br.EffectiveActorLandId,
                                            origSelf, trackedTeammates, GetPlayersFor(wState), ddTeammates, localPlayerIdx, localPlayerId,
                                            wState, knownBornTiles, br.SkillProvenanceNote, survivingConstrained,
                                            out var constrainedGrouped, out var constrainedEval,
                                            out bool cFbLowered, out bool cFbUpperInc, out bool cFbTrunc, out bool cFbAffected,
                                            ref fallbackLowerWitnesses))
                                    {
                                        eval = constrainedEval;
                                        grouped = constrainedGrouped;
                                        if (cFbLowered) anyEntryLoweredByUnplacedFallback = true;
                                        if (cFbTrunc) anyFallbackTileOrWitnessTruncated = true;
                                        if (cFbAffected)
                                        {
                                            fallbackAffectedMonsterIndices ??= new HashSet<int>();
                                            fallbackAffectedMonsterIndices.Add(item.SourceMonsterIndex);
                                        }
                                        if (cFbUpperInc)
                                        {
                                            hasUnresolved = true;
                                            hasOtherUnresolved = true;
                                            hasComputationalUnresolved = true;
                                        }
                                        if (eval != null && eval.HasUnresolvedHorizon)
                                        {
                                            hasUnresolved = true;
                                            hasOtherUnresolved = true;
                                            hasComputationalUnresolved = true;
                                        }
                                    }
                                    else
                                    {
                                        eval = GetOrEvaluate(mi, wState, br.EffectiveDistribution, br.EffectiveActorLandId);
                                        if (eval.HasUnresolvedHorizon)
                                        {
                                            hasUnresolved = true;
                                            hasOtherUnresolved = true;
                                            hasComputationalUnresolved = true;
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

                                        grouped = WidenForPlacements(grouped, GetPlayersFor(wState), ddTeammates, out placementChanged);
                                    }

                                    // R3-M1 + R4-H5: Without Born metadata, preserve feasible attackers starting at step 1!
                                    if (wState.IsActorTeleportDestinationUnknown)
                                    {
                                        var ubPlayers = GetPlayersFor(wState);
                                        Func<int, SkillSimulationState, MonsterStepDistribution, int, FirstContactEvaluation> getEvalUnkBorn = GetOrEvaluate;
                                        if (actorStealthNoCombat && actorStealthMayBeBrokenThisStep)
                                        {
                                            var brokenUbPlayers = new List<TrackedPlayer>(ubPlayers.Count);
                                            for (int ubi = 0; ubi < ubPlayers.Count; ubi++)
                                            {
                                                var ubp = ubPlayers[ubi];
                                                if (ubp != null && ubi == localPlayerIdx && !ubp.CanBeAttacked)
                                                {
                                                    var ubpc = ClonePlayerAtLand(ubp, ubp.LandId, ubp.IsAlive);
                                                    ubpc.CanBeAttacked = true;
                                                    brokenUbPlayers.Add(ubpc);
                                                }
                                                else brokenUbPlayers.Add(ubp);
                                            }
                                            ubPlayers = brokenUbPlayers;
                                            getEvalUnkBorn = (mIdx, ps, d, effLand) =>
                                            {
                                                var evalP = (localPlayerIdx >= 0 && localPlayerIdx < ubPlayers.Count &&
                                                             ubPlayers[localPlayerIdx] != null &&
                                                             ubPlayers[localPlayerIdx].LandId != effLand)
                                                    ? ClonePlayersWithActorAt(ubPlayers, localPlayerIdx, effLand)
                                                    : ubPlayers;
                                                return ComputeFirstContactCached(
                                                    board, mIdx, eligibleMonsters[mIdx].EvalState, evalP,
                                                    localPlayerId, effLand, d.MaxSteps, collectEncounterGroups: true);
                                            };
                                        }
                                        unkBornEntry = EvaluateUnknownActorBornBestThreat(
                                            mi, item, board, wState, br.EffectiveDistribution,
                                            br.EffectiveActorLandId, knownBornTiles, ubPlayers,
                                            localPlayerId, getEvalUnkBorn);
                                        if (unkBornEntry != null && actorStealthNoCombat && actorStealthMayBeBrokenThisStep && !actorStealthAlwaysBrokenThisStep)
                                        {
                                            unkBornEntry = CloneEntryWithReduction(unkBornEntry, null, 0.0, double.NegativeInfinity, minPos: false, minExact: false, isReduction: false);
                                        }
                                    }
                                }
                            }

                            // Re-evaluate first contact for each distinct, reachable routing/stealth-break mask (crime, marks, or 1270202 stealth break).
                            Dictionary<uint, (FirstContactEvaluation Eval, LandingMonsterThreatEntry Grouped, bool PlacementChanged)> crimeMaskEvals = null;
                            int[] crimeDdIdxByBit = null;
                            uint crimeOrigMaskForWorlds = 0u;
                            bool crimeHasRoutingMask = false;
                            uint crimeBreakableStealthBits = 0u;
                            bool needRoutingMask = routeByMarks || (item.EvalState.RequiresCrimeTarget && anyDynamicCrimeShiftPossible);
                            if ((needRoutingMask || anyStealthMayBeBrokenThisStep) &&
                                (br.EffectiveDistribution.CanMove || hastePair) && !wState.IsActorTeleportDestinationUnknown &&
                                ddCtx.Frontier.Count > 0)
                            {
                                var basePl = GetPlayersFor(wState);
                                // Mask positions follow the simulation (actor first), not sparse roster indices.
                                // Dead locked targets still steer forks. A teammate displaced to an unknown
                                // Born tile remains alive in the simulation even when hidden on the board.
                                int pCount = Math.Min(ddCtx.PlayerMeta.Length, 8);
                                uint origCrimeMask = 0u;
                                uint breakableStealthBits = 0u;
                                var ddIdxByBit = new int[pCount];
                                var bitBySlot = new int[basePl.Count];
                                for (int slot = 0; slot < basePl.Count; slot++) bitBySlot[slot] = -1;
                                for (int bit = 0; bit < pCount; bit++)
                                {
                                    var player = ddCtx.PlayerMeta[bit];
                                    ddIdxByBit[bit] = bit;
                                    for (int slot = 0; slot < basePl.Count; slot++)
                                    {
                                        if (basePl[slot]?.PlayerId != player.PlayerId) continue;
                                        bitBySlot[slot] = bit;
                                        break;
                                    }
                                    if (needRoutingMask && (routeByMarks ? player.HasProblemStudentMark : player.CrimeNum > 0))
                                        origCrimeMask |= 1u << bit;
                                    if (LandingDirectDamageSimulator.HasBreakableStealth(player) &&
                                        !LandingDirectDamageSimulator.IsPermanentlyUnattackableInMovement(player))
                                        breakableStealthBits |= 1u << bit;
                                }
                                if (ddCtx.PlayerMeta.Length > pCount)
                                    hasUnresolved = hasOtherUnresolved = hasComputationalUnresolved = true;
                                var matchTiles = BuildWorldPlayerTiles(board, trackedTeammates, ddTeammates, wState, br.EffectiveActorLandId, false);
                                var matchingFrontier = new List<DirectDamageHistory>(ddCtx.Frontier.Count);
                                for (int hi2 = 0; hi2 < ddCtx.Frontier.Count; hi2++)
                                {
                                    if (LandingDirectDamageSimulator.MatchesWorldPlayerTiles(ddCtx.Frontier[hi2], matchTiles, actorHasKnownBornFallback: false, knownBornTiles))
                                        matchingFrontier.Add(ddCtx.Frontier[hi2]);
                                }
                                if (matchingFrontier.Count == 0) matchingFrontier.AddRange(ddCtx.Frontier);

                                bool anyCrimeDiffersFromOrig = false;
                                for (int bi2 = 0; bi2 < pCount && !anyCrimeDiffersFromOrig; bi2++)
                                {
                                    int ddIdx = ddIdxByBit[bi2];
                                    if (ddIdx < 0) continue;
                                    bool origP = (origCrimeMask & (1u << bi2)) != 0u;
                                    bool checkStealth = (breakableStealthBits & (1u << bi2)) != 0u;
                                    for (int hi2 = 0; hi2 < matchingFrontier.Count; hi2++)
                                    {
                                        var dps = matchingFrontier[hi2].Players[ddIdx];
                                        if (!dps.CanBeAlive) continue;
                                        if (checkStealth && !dps.MustHaveStealth)
                                        {
                                            anyCrimeDiffersFromOrig = true;
                                            break;
                                        }
                                        if (needRoutingMask &&
                                            (routeByMarks
                                                ? origP && !dps.MustHaveProblemStudent
                                                : dps.CrimeMutated && (origP ? dps.CrimeMin <= 0 : dps.CrimeMax > 0)))
                                        {
                                            anyCrimeDiffersFromOrig = true;
                                            break;
                                        }
                                    }
                                }

                                if (anyCrimeDiffersFromOrig)
                                {
                                    crimeMaskEvals = new Dictionary<uint, (FirstContactEvaluation, LandingMonsterThreatEntry, bool)>(4);
                                    (FirstContactEvaluation Eval, LandingMonsterThreatEntry Grouped, bool PlacementChanged) GetOrEvalCrimeMask(uint mask)
                                    {
                                        if (crimeMaskEvals.TryGetValue(mask, out var cachedM)) return cachedM;
                                        // Cache only masks requested by reachable histories. A stationary
                                        // branch supplies an empty encounter for each matching mask.
                                        if (mask == origCrimeMask || !br.EffectiveDistribution.CanMove)
                                            return crimeMaskEvals[mask] = (eval, grouped, placementChanged);
                                        var altPlayers = new List<TrackedPlayer>(basePl.Count);
                                        var altTeammates = new List<TrackedPlayer>(ddTeammates);
                                        for (int bi2 = 0; bi2 < basePl.Count; bi2++)
                                        {
                                            var bp = basePl[bi2];
                                            if (bp == null) { altPlayers.Add(null); continue; }
                                            int targetLand = bi2 == localPlayerIdx ? br.EffectiveActorLandId : bp.LandId;
                                            int bit = bitBySlot[bi2];
                                            bool positive = bit >= 0 && (mask & (1u << bit)) != 0u;
                                            bool routingDiff = needRoutingMask && bit >= 0 &&
                                                (positive != (routeByMarks ? bp.HasProblemStudentMark : bp.CrimeNum > 0));
                                            bool stealthBroken = bit >= 0 &&
                                                (breakableStealthBits & (1u << bit)) != 0u &&
                                                (mask & (1u << (8 + bit))) != 0u;
                                            bool targetCanBeAttacked = stealthBroken || bp.CanBeAttacked;
                                            if (targetLand != bp.LandId || routingDiff || targetCanBeAttacked != bp.CanBeAttacked)
                                            {
                                                var cp = ClonePlayerAtLand(bp, targetLand, bp.IsAlive);
                                                if (needRoutingMask && bit >= 0)
                                                {
                                                    if (routeByMarks) cp.HasProblemStudentMark = positive;
                                                    else cp.CrimeNum = positive ? Math.Max(1, bp.CrimeNum) : 0;
                                                }
                                                cp.CanBeAttacked = targetCanBeAttacked;
                                                altPlayers.Add(cp);
                                                if (bit > 0)
                                                {
                                                    // Keep original tile and life state for unknown-position probes.
                                                    var tm = ddTeammates[bit - 1].Clone();
                                                    tm.CrimeNum = cp.CrimeNum;
                                                    tm.HasProblemStudentMark = cp.HasProblemStudentMark;
                                                    tm.CanBeAttacked = cp.CanBeAttacked;
                                                    altTeammates[bit - 1] = tm;
                                                }
                                            }
                                            else altPlayers.Add(bp);
                                        }
                                        var altEval = ComputeFirstContactCached(
                                            board, mi, item.EvalState, altPlayers, localPlayerId,
                                            br.EffectiveActorLandId, br.EffectiveDistribution.MaxSteps, collectEncounterGroups: true);
                                        if (altEval.HasUnresolvedHorizon)
                                        {
                                            hasUnresolved = true;
                                            hasOtherUnresolved = true;
                                            hasComputationalUnresolved = true;
                                        }
                                        var altGrouped = BuildGroupedEntry(
                                            item, altEval, br.EffectiveDistribution, br.SkillProvenanceNote,
                                            wState.IsActorTeleported, wState.IsActorTeleportDestinationUnknown, false);
                                        var altActor = (localPlayerIdx >= 0 && localPlayerIdx < altPlayers.Count) ? altPlayers[localPlayerIdx] : origSelf;
                                        altGrouped = WidenForPlacements(altGrouped, altPlayers, altTeammates, out bool altChanged, altActor);
                                        var pair = (altEval, altGrouped, altChanged);
                                        crimeMaskEvals[mask] = pair;
                                        return pair;
                                    }

                                    double wMinP = 0.0, wMaxP = 0.0;
                                    bool wMinPos = false, wMaxPos = false, wMinExact = false, wMaxExact = false;
                                    Dictionary<uint, double> exactSingleWorldWeights = null;
                                    bool reduced = LandingDirectDamageSimulator.ComputeWorldGroupedCrimeMaskBounds(
                                        matchingFrontier, ddIdxByBit, origCrimeMask,
                                        m =>
                                        {
                                            bool maskActorBlocked = preWalkActorGuarDead || (actorStealthNoCombat &&
                                                ((breakableStealthBits & 1u) == 0u || (m & (1u << 8)) == 0u));
                                            var mg = GetOrEvalCrimeMask(m).Grouped;
                                            if (mg == null || maskActorBlocked)
                                                return (0.0, 0.0, false, false, false, false);
                                            double hiM = Math.Max(0.0, Math.Min(1.0, mg.AttackProbability));
                                            double loM = Math.Max(0.0, Math.Min(hiM, mg.MinAttackProbabilityAcrossReachableStates));
                                            return (loM, hiM, mg.MinAcrossReachableHasPositiveSupport, mg.HasPositiveSupport,
                                                mg.MinAcrossReachableIsExactCertain, mg.IsExactCertain);
                                        },
                                        out wMinP, out wMaxP, out wMinPos, out wMaxPos, out wMinExact, out wMaxExact,
                                        out exactSingleWorldWeights, ddCtx.FrontierOverflowUnresolved, routeByMarks,
                                        hasRoutingMask: needRoutingMask, breakableStealthBits: breakableStealthBits);
                                    if (!reduced || ddCtx.PlayerMeta.Length > ddIdxByBit.Length)
                                    {
                                        hasUnresolved = true;
                                        hasOtherUnresolved = true;
                                        hasComputationalUnresolved = true;
                                        wMinP = 0.0;
                                        wMinPos = false;
                                        wMinExact = false;
                                        exactSingleWorldWeights = null;
                                    }

                                    grouped = BuildWeightedCrimeEntry(
                                        crimeMaskEvals, origCrimeMask, exactSingleWorldWeights,
                                        wMinP, wMaxP, wMinPos, wMaxPos, wMinExact, wMaxExact);
                                    // A now-empty pursuit also invalidates the initial route.
                                    if (routeByMarks || breakableStealthBits != 0u || grouped != null) anyCrimeWeightedEntry = true;
                                    crimeDdIdxByBit = ddIdxByBit;
                                    crimeOrigMaskForWorlds = origCrimeMask;
                                    crimeHasRoutingMask = needRoutingMask;
                                    crimeBreakableStealthBits = breakableStealthBits;
                                }
                            }

                            if (!stepActorStealthNoCombat && !preWalkActorGuarDead)
                            {
                                // The primary skill outcome need not maximize reach. A branch
                                // with no hit still contributes a zero lower endpoint.
                                if (!sawWalkBranch || CompareEntryLowerBound(grouped, worstReductionEntry) < 0)
                                {
                                    worstReductionEntry = grouped;
                                    reductionState = wState;
                                }
                                sawWalkBranch = true;
                                // Unconfirmed Phoenix HP is qualified separately by Assault Gate.
                                // Swallow's two recipient states AND feasible Exile/Teleport branches are movement outcomes.
                                bool allowUpperBaseline =
                                    walkVariants[wvi].IsBaseline ||
                                    st.HasUncertainSwallowFor(mi) ||
                                    wState.TeleportedPlayersBits != initialState.TeleportedPlayersBits ||
                                    wState.UnknownTeleportTeammatesBits != initialState.UnknownTeleportTeammatesBits ||
                                    st.TeleportedPlayersBits != initialState.TeleportedPlayersBits ||
                                    st.UnknownTeleportTeammatesBits != initialState.UnknownTeleportTeammatesBits;
                                LandingMonsterThreatEntry upperCand = grouped;
                                if (unkBornEntry != null && unkBornEntry.HasPositiveSupport && IsStrictlyHigherOutcome(unkBornEntry, upperCand))
                                    upperCand = unkBornEntry;
                                if (allowUpperBaseline && IsStrictlyHigherOutcome(upperCand, baselineEntry))
                                    baselineEntry = upperCand;
                            }

                            // Preserve each roll and its miss mass when haste affects theft or
                            // crime routing, or when distinct resolved teleport histories map uniquely onto ddCtx worlds.
                            bool separateHaste = hastePair && !wState.IsActorTeleportDestinationUnknown &&
                                (crimeMaskEvals != null || item.EvalState.HeroId == MonsterDiceModel.HeroIdSinTeapot_1069 ||
                                 item.EvalState.HeroId == MonsterDiceModel.HeroIdSecurityOfficer_1018);
                            bool uniqueResolvedTeleportWorld = orderedStatesList.Count == 1;
                            if (!uniqueResolvedTeleportWorld && !wState.IsActorTeleportDestinationUnknown && wState.UnknownTeleportTeammatesBits == 0u)
                            {
                                uniqueResolvedTeleportWorld = true;
                                for (int osi = 0; osi < orderedStatesList.Count; osi++)
                                {
                                    var otherSt = orderedStatesList[osi];
                                    if (otherSt.Equals(st)) continue;
                                    if (otherSt.TeleportedPlayersBits == wState.TeleportedPlayersBits &&
                                        otherSt.UnknownTeleportTeammatesBits == wState.UnknownTeleportTeammatesBits)
                                    {
                                        uniqueResolvedTeleportWorld = false;
                                        break;
                                    }
                                }
                            }
                            bool attachPerTeleportWorldBounds = orderedStatesList.Count > 1 && uniqueResolvedTeleportWorld &&
                                !wState.IsActorTeleportDestinationUnknown && wState.UnknownTeleportTeammatesBits == 0u &&
                                (branches.Count == 1 || separateHaste) && !placementChanged && unplacedExtraTmMask == 0UL &&
                                !item.EvalState.HasUnresolvedCombatState;
                            if (attachPerTeleportWorldBounds) anyCrimeWeightedEntry = true;

                            List<LandingDirectDamageSimulator.ExternalCombatEncounter> BuildEncountersForEval(
                                FirstContactEvaluation targetEval,
                                LandingMonsterThreatEntry targetGrouped,
                                bool widened,
                                bool actorBlockedForWorld)
                            {
                                List<LandingDirectDamageSimulator.ExternalCombatEncounter> encList = null;
                                bool anyGrpAct = false;
                                bool canAttachExact =
                                    targetEval != null &&
                                    targetEval.EncounterGroupOutcomes != null &&
                                    targetEval.EncounterGroupOutcomes.Count > 0 &&
                                    !targetEval.HasUnresolvedHorizon &&
                                    !item.EvalState.HasUnresolvedCombatState &&
                                    !wState.IsActorTeleportDestinationUnknown &&
                                    uniqueResolvedTeleportWorld &&
                                    (branches.Count == 1 || separateHaste) && !widened &&
                                    unplacedExtraTmMask == 0UL;

                                if (canAttachExact)
                                {
                                    for (int gi = 0; gi < targetEval.EncounterGroupOutcomes.Count; gi++)
                                    {
                                        var ego = targetEval.EncounterGroupOutcomes[gi];
                                        if (ego == null || ego.DefenderIds == null || ego.DefenderIds.Count == 0) continue;
                                        double gProb = 0.0;
                                        for (int si2 = 0; si2 < ego.StepArrivals.Count; si2++)
                                        {
                                            var sa = ego.StepArrivals[si2];
                                            if (!sa.HasPositiveSupport || sa.DistanceSteps <= 0 || sa.DistanceSteps > br.EffectiveDistribution.MaxSteps) continue;
                                            double r = br.EffectiveDistribution.ProbabilityAtLeast(sa.DistanceSteps);
                                            if (r > 0.0) gProb += sa.PathProbability * r;
                                        }
                                        if (gProb <= 0.0) continue;
                                        bool grpActorHit = false;
                                        ulong grpTmMask = 0UL;
                                        ulong guaranteedTmMask = 0UL;
                                        for (int di = 0; di < ego.DefenderIds.Count; di++)
                                        {
                                            long dpid = ego.DefenderIds[di];
                                            if (dpid == localPlayerId)
                                            {
                                                if (!actorBlockedForWorld)
                                                {
                                                    grpActorHit = true;
                                                    // Reaching this seat requires every preceding fight.
                                                    guaranteedTmMask = grpTmMask;
                                                }
                                            }
                                            else if (teammateBitById.TryGetValue(dpid, out int tbit) && tbit >= 0 && tbit < 63)
                                            {
                                                grpTmMask |= (1UL << tbit);
                                                if (di == 0) guaranteedTmMask = grpTmMask;
                                            }
                                        }
                                        if (grpActorHit || grpTmMask != 0UL)
                                        {
                                            if (grpActorHit) anyGrpAct = true;
                                            encList ??= new List<LandingDirectDamageSimulator.ExternalCombatEncounter>(targetEval.EncounterGroupOutcomes.Count + 1);
                                            // Surviving-round policy guarantees the actor encounter even
                                            // behind another defender. DefenderIds are in seat order.
                                            encList.Add(new LandingDirectDamageSimulator.ExternalCombatEncounter(
                                                grpActorHit, grpTmMask, Math.Min(1.0, gProb), guaranteedTmMask));
                                        }
                                    }
                                }
                                else if (targetEval != null && targetEval.EncounterDefenderGroups != null)
                                {
                                    for (int gi = 0; gi < targetEval.EncounterDefenderGroups.Count; gi++)
                                    {
                                        var grp = targetEval.EncounterDefenderGroups[gi];
                                        if (grp == null || grp.Count == 0) continue;
                                        bool grpActorHit = false;
                                        ulong grpTmMask = unplacedExtraTmMask;
                                        for (int di = 0; di < grp.Count; di++)
                                        {
                                            long dpid = grp[di];
                                            if (dpid == localPlayerId)
                                            {
                                                if (!actorBlockedForWorld) grpActorHit = true;
                                            }
                                            else if (teammateBitById.TryGetValue(dpid, out int tbit) && tbit >= 0 && tbit < 63)
                                                grpTmMask |= (1UL << tbit);
                                        }
                                        if (grpActorHit || grpTmMask != 0UL)
                                        {
                                            if (grpActorHit) anyGrpAct = true;
                                            encList ??= new List<LandingDirectDamageSimulator.ExternalCombatEncounter>(targetEval.EncounterDefenderGroups.Count + 1);
                                            encList.Add(new LandingDirectDamageSimulator.ExternalCombatEncounter(grpActorHit, grpTmMask));
                                        }
                                    }
                                }
                                if (targetGrouped != null && targetGrouped.HasPositiveSupport && !actorBlockedForWorld && !anyGrpAct)
                                {
                                    encList ??= new List<LandingDirectDamageSimulator.ExternalCombatEncounter>(2);
                                    encList.Add(new LandingDirectDamageSimulator.ExternalCombatEncounter(true, unplacedExtraTmMask));
                                }
                                if (unplacedExtraTmMask != 0UL)
                                {
                                    encList ??= new List<LandingDirectDamageSimulator.ExternalCombatEncounter>(1);
                                    encList.Add(new LandingDirectDamageSimulator.ExternalCombatEncounter(false, unplacedExtraTmMask));
                                }
                                return encList;
                            }

                            bool walkActorFromUnknownBorn = unkBornEntry != null && unkBornEntry.HasPositiveSupport &&
                                !stepActorStealthNoCombat && !preWalkActorGuarDead;

                            void RecordWalkWorld(FirstContactEvaluation contact, LandingMonsterThreatEntry entry,
                                bool widened, uint? crimeMask = null)
                            {
                                bool maskActorBlocked = preWalkActorGuarDead || (actorStealthNoCombat && (
                                    crimeMask.HasValue
                                        ? ((crimeBreakableStealthBits & 1u) == 0u || (crimeMask.Value & (1u << 8)) == 0u)
                                        : !actorStealthMayBeBrokenThisStep));
                                var encounters = BuildEncountersForEval(contact, entry, widened, maskActorBlocked);
                                if (!crimeMask.HasValue && !separateHaste && !attachPerTeleportWorldBounds)
                                {
                                    RecordCombatWorldEncounters(wState, br.EffectiveActorLandId, encounters?.ToArray());
                                    return;
                                }

                                if (maskActorBlocked) entry = null;
                                double max = Math.Max(0.0, Math.Min(1.0, entry?.AttackProbability ?? 0.0));
                                double min = Math.Max(0.0, Math.Min(max, entry?.MinAttackProbabilityAcrossReachableStates ?? 0.0));
                                RecordCombatWorldEncounters(
                                    wState, br.EffectiveActorLandId, encounters?.ToArray(),
                                    hasCrimeMaskConstraint: crimeMask.HasValue,
                                    requiredCrimePosMask: crimeMask.GetValueOrDefault(),
                                    origCrimePosMask: crimeOrigMaskForWorlds,
                                    crimeMaskDdPlayerIndices: crimeDdIdxByBit,
                                    hasExplicitActorHitBounds: true,
                                    worldActorMinHit: min, worldActorMaxHit: max,
                                    worldActorMinPos: entry?.MinAcrossReachableHasPositiveSupport == true,
                                    worldActorMaxPos: entry?.HasPositiveSupport == true,
                                    worldActorMinExact: entry?.MinAcrossReachableIsExactCertain == true,
                                    worldActorMaxExact: entry?.IsExactCertain == true,
                                    worldHasExtraMinReduction: missingMonstersPossible || item.EvalState.HasUnresolvedCombatState || max - min > 1e-12,
                                    hasRoutingMask: crimeHasRoutingMask,
                                    breakableStealthBits: crimeBreakableStealthBits);
                            }

                            if (crimeMaskEvals != null)
                            {
                                foreach (var kv in crimeMaskEvals)
                                    RecordWalkWorld(kv.Value.Eval, kv.Value.Grouped, kv.Value.PlacementChanged, kv.Key);
                            }
                            else
                            {
                                RecordWalkWorld(eval, grouped, placementChanged);
                            }
                            if (walkActorFromUnknownBorn)
                            {
                                RecordCombatWorldEncounters(wState, br.EffectiveActorLandId,
                                    new[] { new LandingDirectDamageSimulator.ExternalCombatEncounter(true, unplacedExtraTmMask) },
                                    forceActorUnk: true, actorKnownBornFallback: knownBornTiles != null && knownBornTiles.Count > 0);
                            }

                            // v1.4.0: Do not branch on teammate KO during monster movement combat.
                        }
                    }
                }

                bool hasReduction = sawWalkBranch && CompareEntryLowerBound(worstReductionEntry, baselineEntry) < 0;

                if (hasOverflowMerged)
                {
                    nextReachable.Add(overflowMerged);
                    if (!nextStateCauseMap.ContainsKey(overflowMerged))
                        nextStateCauseMap[overflowMerged] = "前序技能或状态变化";
                }
                primaryState = nextPrimaryState;
                reachableStates = nextReachable;
                stateCauseMap = nextStateCauseMap;

                double combatStepAliveMinP = 0.0;
                double combatStepRawMaxP = 0.0;
                bool combatStepHasExtraMinReduction = false;
                bool combatStepHasEntry = baselineEntry != null;
                if (baselineEntry != null)
                {
                    double rawP = Math.Max(0.0, Math.Min(1.0, baselineEntry.AttackProbability));
                    combatStepRawMaxP = rawP;
                    double entryMinAlive = isPinata ? 1.0 : ddStep.ActorMinAliveProbability;
                    double entryMaxAlive = isPinata ? 1.0 : ddStep.ActorMaxAliveProbability;
                    // Re-review #6 (High #3) + Re-review #9 (#2): Any-hit accumulation ONLY adds probability mass from
                    // no-prior-hit histories, and an unexpanded unknown-HP interval or frontier overflow with possible
                    // pre-walk death cannot certify an exact 100% baseline hit!
                    double entryMaxAliveNoHit = isPinata ? 1.0 : ddStepsNoActorCombat[mi].ActorMaxAliveProbability;
                    bool canCertifyBaselineAlive = !(preWalkActorPossDead && (ddCtxNoActorCombat.HasUnexpandedUnknownHpInterval || ddCtxNoActorCombat.FrontierOverflowUnresolved));
                    if (canCertifyBaselineAlive && baselineEntry.BaselineIsExactCertain && entryMaxAliveNoHit >= 1.0 - 1e-12 && prevMaxAliveForAny >= 1.0 - 1e-12)
                        baselineAnyCertain = true;

                    double effectiveMinP = baselineEntry.MinAttackProbabilityAcrossReachableStates;
                    double effectiveMinLogP = baselineEntry.MinAttackLogProbabilityAcrossReachableStates;
                    bool effectiveMinPos = baselineEntry.MinAcrossReachableHasPositiveSupport;
                    bool effectiveMinExact = baselineEntry.MinAcrossReachableIsExactCertain;
                    string effectiveRedWho = null;
                    bool effectiveIsReduction = false;
                    bool minChanged = false;

                    if (preWalkActorPossDead)
                    {
                        // Re-review #5 (High #1/#2): Weight lower bound by exact stochastic actor survival probability
                        // instead of collapsing to 0 whenever ActorPossibleDead is true!
                        double baseAliveMin = hasReduction
                            ? (worstReductionEntry != null ? worstReductionEntry.MinAttackProbabilityAcrossReachableStates : 0.0)
                            : baselineEntry.MinAttackProbabilityAcrossReachableStates;
                        bool baseAlivePos = hasReduction
                            ? (worstReductionEntry != null && worstReductionEntry.MinAcrossReachableHasPositiveSupport)
                            : baselineEntry.MinAcrossReachableHasPositiveSupport;
                        effectiveMinP = Math.Max(0.0, Math.Min(1.0, baseAliveMin * entryMinAlive));
                        effectiveMinLogP = effectiveMinP > 0.0 ? Math.Log(effectiveMinP) : double.NegativeInfinity;
                        effectiveMinPos = baseAlivePos && entryMinAlive > 0.0;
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

                    double aliveMinP = baselineEntry.MinAttackProbabilityAcrossReachableStates;
                    if (hasReduction)
                    {
                        aliveMinP = worstReductionEntry != null ? worstReductionEntry.MinAttackProbabilityAcrossReachableStates : 0.0;
                    }
                    if (entryMaxAlive < 1.0 - 1e-12)
                    {
                        // Re-review #5/#7 (High #1 / Medium #5): Scale BOTH parent entry AND every distance breakdown row
                        // by ActorMaxAliveProbability so distance rows never contradict parent attack probabilities!
                        double scaledMaxP = Math.Max(0.0, Math.Min(1.0, rawP * entryMaxAlive));
                        double scaledMinP = Math.Max(0.0, Math.Min(scaledMaxP, effectiveMinP));
                        double scaledLog = scaledMaxP > 0.0 ? Math.Log(scaledMaxP) : double.NegativeInfinity;
                        double scaledMinLog = scaledMinP > 0.0 ? Math.Log(scaledMinP) : double.NegativeInfinity;
                        IReadOnlyList<LandingThreatDistanceBreakdown> scaledBds = baselineEntry.DistanceBreakdowns;
                        if (baselineEntry.DistanceBreakdowns != null && baselineEntry.DistanceBreakdowns.Count > 0)
                        {
                            var bdList = new List<LandingThreatDistanceBreakdown>(baselineEntry.DistanceBreakdowns.Count);
                            for (int bdi = 0; bdi < baselineEntry.DistanceBreakdowns.Count; bdi++)
                            {
                                var bd = baselineEntry.DistanceBreakdowns[bdi];
                                double bdAtk = Math.Max(0.0, Math.Min(1.0, bd.AttackProbability * entryMaxAlive));
                                double bdRoll = Math.Max(0.0, Math.Min(1.0, bd.RollReachProbability * entryMaxAlive));
                                double bdLog = bdAtk > 0.0 ? Math.Log(bdAtk) : double.NegativeInfinity;
                                bdList.Add(new LandingThreatDistanceBreakdown(
                                    bd.DistanceSteps,
                                    bd.PathProbability,
                                    bdRoll,
                                    bdAtk,
                                    bdLog,
                                    hasPositiveSupport: bd.HasPositiveSupport && entryMaxAlive > 0.0,
                                    isExactCertain: false));
                            }
                            scaledBds = bdList;
                        }
                        baselineEntry = new LandingMonsterThreatEntry(
                            baselineEntry.MonsterId, baselineEntry.MonsterName, baselineEntry.ActionOrderRank, baselineEntry.DistanceSteps,
                            baselineEntry.PathProbability,
                            Math.Max(0.0, Math.Min(1.0, baselineEntry.RollReachProbability * entryMaxAlive)),
                            scaledMaxP, scaledLog,
                            hasPositiveSupport: baselineEntry.HasPositiveSupport && entryMaxAlive > 0.0,
                            isExactCertain: false,
                            hasEarlierStackedDefender: baselineEntry.HasEarlierStackedDefender,
                            baselineEntry.DiceMode, baselineEntry.NetMoveModifier, scaledBds,
                            minAttackProbabilityAcrossReachableStates: scaledMinP,
                            hasEarlierCombatReduction: effectiveIsReduction,
                            reductionConditionTeammatesLabel: effectiveRedWho,
                            baselineIsExactCertain: false,
                            minAttackLogProbabilityAcrossReachableStates: scaledMinLog,
                            minAcrossReachableHasPositiveSupport: effectiveMinPos,
                            minAcrossReachableIsExactCertain: false,
                            hasUnresolvedCombatState: baselineEntry.HasUnresolvedCombatState,
                            unresolvedStateNote: baselineEntry.UnresolvedStateNote,
                            skillProvenanceNote: baselineEntry.SkillProvenanceNote,
                            evaluatesAfterCraneTeleport: baselineEntry.EvaluatesAfterCraneTeleport)
                        {
                            SourceMonsterIndex = baselineEntry.SourceMonsterIndex,
                            CustomActionLabel = baselineEntry.CustomActionLabel
                        };
                    }
                    else if (minChanged)
                    {
                        baselineEntry = CloneEntryWithReduction(
                            baselineEntry, effectiveRedWho, effectiveMinP, effectiveMinLogP,
                            effectiveMinPos, effectiveMinExact, isReduction: effectiveIsReduction);
                    }
                    double clampedAliveMin = Math.Max(0.0, Math.Min(rawP, aliveMinP));
                    combatStepAliveMinP = clampedAliveMin;
                    combatStepHasExtraMinReduction = missingMonstersPossible || baselineEntry.HasUnresolvedCombatState || (rawP - clampedAliveMin > 1e-12);
                    entries.Add(baselineEntry);
                    entryAliveMinProbs.Add(clampedAliveMin);
                    entryRawMaxProbs.Add(rawP);
                    if (baselineEntry.HasPositiveSupport) hasAnyPositiveSupport = true;
                    if (baselineEntry.HasEarlierStackedDefender) anyEarlierStackedDefender = true;
                    double rMax = prevMaxAliveForAny > 1e-15 ? Math.Min(1.0, entryMaxAliveNoHit / prevMaxAliveForAny) : 0.0;
                    maxProbAliveAndNoHit *= rMax;
                    anyAttackProb += maxProbAliveAndNoHit * rawP;
                    maxProbAliveAndNoHit *= (1.0 - rawP);
                    prevMaxAliveForAny = entryMaxAliveNoHit;
                }

                // v1.4.0 + Re-review #10 (#2) + #12 (#4) + #13 (#2): Apply movement combat uncertainty AND correlate
                // expected-attack accumulation directly onto ddCtx's epistemic tree (exhaustive 1..MaxHp up to 30,
                // sound interval above 30 so reachable downstream hits are never dropped!).
                if (stepCombatWorlds != null && stepCombatWorlds.Count > 0)
                {
                    bool hasDownstreamDirectDamage = false;
                    for (int dj = mi + 1; dj < eligibleMonsters.Count; dj++)
                    {
                        if (LandingDirectDamageSimulator.ResolveDirectDamageCastCertainty(eligibleMonsters[dj].EvalState, difficulty) != SkillCastCertainty.WillNotCast)
                        {
                            hasDownstreamDirectDamage = true;
                            break;
                        }
                    }
                    int stepAttackerHeroId = eligibleMonsters[mi].EvalState != null ? eligibleMonsters[mi].EvalState.HeroId : 0;
                    if (stepAttackerHeroId == MonsterDiceModel.HeroIdSinTeapot_1069)
                    {
                        anyDynamicCrimeShiftPossible = true;
                    }
                    LandingDirectDamageSimulator.ApplyExternalCombatUncertainty(
                        ddCtx, stepCombatWorlds,
                        recordExpectedAttacks: combatStepHasEntry,
                        actorMinHitWhenAlive: combatStepAliveMinP,
                        actorMaxHitWhenAlive: combatStepRawMaxP,
                        hasExtraMinReduction: combatStepHasExtraMinReduction,
                        expandSurvivingActorHp: hasDownstreamDirectDamage,
                        combatAttackerHeroId: stepAttackerHeroId,
                        actorMinHitPosOverride: combatStepHasEntry && baselineEntry.MinAcrossReachableHasPositiveSupport,
                        actorMaxHitPosOverride: combatStepHasEntry && baselineEntry.HasPositiveSupport,
                        actorMinHitExactOverride: combatStepHasEntry && baselineEntry.MinAcrossReachableIsExactCertain,
                        actorMaxHitExactOverride: combatStepHasEntry && baselineEntry.IsExactCertain);
                }
                else if (combatStepHasEntry)
                {
                    allEntriesTrackedInDdExp = false;
                }
                // A later skill may compress the HP frontier without changing any
                // preceding movement event. Save the joint distribution at contact.
                if (entries.Count > 0 && (combatStepHasEntry || jointEntryCount != entries.Count) &&
                    anyCrimeWeightedEntry && allEntriesTrackedInDdExp &&
                    !ddCtx.FrontierOverflowUnresolved &&
                    LandingDirectDamageSimulator.ComputeWorldGroupedAnyMovementHitBounds(
                        ddCtx, out double jointMin, out double jointMax, out bool minPos, out bool maxPos,
                        out bool minExact, out bool maxExact))
                {
                    jointEntryCount = entries.Count;
                    ddAnyHitMin = jointMin;
                    ddAnyHitMax = jointMax;
                    ddAnyHitMinPos = minPos;
                    ddAnyHitMaxPos = maxPos;
                    ddAnyHitMinExact = minExact;
                    ddAnyHitMaxExact = maxExact;
                }
                postCombatMinAliveHadHit[mi] = LandingDirectDamageSimulator.ComputeMinAliveAndHadCombatProbability(ddCtx);
                if (stepCombatWorldsNoActor != null && stepCombatWorldsNoActor.Count > 0)
                {
                    int stepAttackerHeroIdNoActor = eligibleMonsters[mi].EvalState != null ? eligibleMonsters[mi].EvalState.HeroId : 0;
                    LandingDirectDamageSimulator.ApplyExternalCombatUncertainty(
                        ddCtxNoActorCombat, stepCombatWorldsNoActor,
                        combatAttackerHeroId: stepAttackerHeroIdNoActor);
                }

                // Extreme Magic Academy end-of-turn passives:
                // 1) 1018 (危机统辖安全官) 「戒严」(101812): ranged combat challenge against all living 【问题学生】 when count >= 3 (or >= 2 if HP < 50%).
                //    Empirical 3,052-replay server truth: bypasses Bonnie stealth (1270202, breaking it!), Hannah Float (3050101), and Iron Maiden (1030101/1030201).
                if (item.EvalState.HeroId == MonsterDiceModel.HeroIdSecurityOfficer_1018)
                {
                    var mlBounds = LandingDirectDamageSimulator.EvaluateEndOfTurnMartialLaw101812(
                        ddCtx, item.EvalState, difficulty, actorCanBeAttacked: origSelf.IsSkillTargetable && !preWalkActorGuarDead);
                    LandingDirectDamageSimulator.EvaluateEndOfTurnMartialLaw101812(
                        ddCtxNoActorCombat, item.EvalState, difficulty, actorCanBeAttacked: false);
                    if (mlBounds.HasThreat)
                    {
                        anyRangedCombatHitActor = true;
                        var mlEntry = BuildRangedCombatThreatEntry(item, mlBounds);
                        entries.Add(mlEntry);
                        entryAliveMinProbs.Add(mlBounds.MinProb);
                        entryRawMaxProbs.Add(mlBounds.MaxProb);
                        if (mlBounds.MaxPos) hasAnyPositiveSupport = true;
                        if (mlBounds.MaxExact) baselineAnyCertain = true;
                        anyAttackProb = Math.Min(1.0, anyAttackProb + maxProbAliveAndNoHit * mlBounds.MaxProb);
                        maxProbAliveAndNoHit *= (1.0 - mlBounds.MaxProb);
                        anyCrimeWeightedEntry = true;
                        if (allEntriesTrackedInDdExp && !ddCtx.FrontierOverflowUnresolved &&
                            LandingDirectDamageSimulator.ComputeWorldGroupedAnyMovementHitBounds(
                                ddCtx, out double mlJMin, out double mlJMax, out bool mlJMinPos, out bool mlJMaxPos,
                                out bool mlJMinExact, out bool mlJMaxExact))
                        {
                            jointEntryCount = entries.Count;
                            ddAnyHitMin = mlJMin;
                            ddAnyHitMax = mlJMax;
                            ddAnyHitMinPos = mlJMinPos;
                            ddAnyHitMaxPos = mlJMaxPos;
                            ddAnyHitMinExact = mlJMinExact;
                            ddAnyHitMaxExact = mlJMaxExact;
                        }
                        postCombatMinAliveHadHit[mi] = LandingDirectDamageSimulator.ComputeMinAliveAndHadCombatProbability(ddCtx);
                    }
                }
                // 2) 1019 (众望所归大院长) 「临界反击」(101912): end-of-turn (<50% HP) >5 max-HP 4-tile AoE chain lightning (3 dmg).
                else if (item.EvalState.HeroId == MonsterDiceModel.HeroIdActingDean_1019)
                {
                    var effDist1019 = item.Distribution;
                    MonsterStepDistribution? altDist1019 = null;
                    bool anySwallowCertain = false;
                    bool anyWithoutSwallow = false;
                    bool anySwallowUncertain = false;
                    foreach (var preS in orderedStatesList)
                    {
                        bool hasC = preS.HasSwallowAddedFor(mi);
                        bool hasU = preS.HasUncertainSwallowFor(mi);
                        if (hasC) anySwallowCertain = true;
                        else anyWithoutSwallow = true;
                        if (hasU) anySwallowUncertain = true;
                    }
                    if ((anySwallowCertain || anySwallowUncertain) && item.EvalState.DiceMode == MonsterDiceMode.StandardUniform1To10)
                    {
                        var swallowDist1019 = LandingThreatSkillSimulator.BuildDistribution(
                            item.EvalState.DiceMode,
                            (long)item.EvalState.ExtraAddMovePoint + MonsterDiceModel.SwallowHasteBonus,
                            item.EvalState.ExtraMinusMovePoint);
                        if (anySwallowCertain && !anyWithoutSwallow && !anySwallowUncertain)
                        {
                            effDist1019 = swallowDist1019;
                        }
                        else
                        {
                            altDist1019 = swallowDist1019;
                        }
                    }
                    LandingDirectDamageSimulator.AdvanceEndOfTurnDirectDamage101912(
                        ddCtx, mi, item.EvalState, item.DisplayName, effDist1019, altDist1019);
                    LandingDirectDamageSimulator.AdvanceEndOfTurnDirectDamage101912(
                        ddCtxNoActorCombat, mi, item.EvalState, item.DisplayName, effDist1019, altDist1019);
                    if (ddCtx.ByMonsterIdx.TryGetValue(mi, out var ddAcc1019) &&
                        (ddAcc1019.MaxDmgWhenHit > 0 || ddAcc1019.HasUnresolvedUpperBound))
                    {
                        ddStepCanDamageActor[mi] = true;
                    }
                }
                // v1.4.0: Teammate-KO and secondary conditional branches are omitted; all living teammates remain alive.
            }

            // R5-H4 + R5-M1 + R5-M2 + R6-L2 + V13-R1-M1: Unify Crane damage, lethality, AND teleport certainty strictly
            // from histories where Crane actually strikes the living actor (ddRes), so an actor already killed by an
            // earlier skill never gets a phantom "will teleport, damage immune" notice!
            LandingThreatSkillSimulator.EvaluateExactActorCraneTelemetry(
                board, orderedStates, origSelf, candidateLandId, origSelf.BornLandId, difficulty,
                out bool exactWillTp, out bool exactTpUncertain, out _, out string exactCasterName,
                out _, out _, out bool exactPosUnc, out bool exactCastUnc);
            var ddRes = LandingDirectDamageSimulator.FinalizeResult(ddCtx);
            ddRes.ActorExileCertain = AllHistoriesExileActor(ddCtx);
            if (ddRes.CranePossibleTeleport)
            {
                // R2-34: EvaluateExactActorCraneTelemetry ignores 1078 Exile displacement; when 1078 Exile
                // participates and the ddCtx frontier is complete, derive Crane certainty directly from ddRes.
                bool archmageParticipates = CanAnyPossibleArchmage1078ExileActor(board, eligibleMonsters, includeUnplaced: true) &&
                                            !ddCtx.FrontierOverflowUnresolved;
                willBeTeleportedByCrane = archmageParticipates
                    ? ddRes.CraneWillTeleport
                    : (exactWillTp && ddRes.CraneWillTeleport);
                craneTeleportUncertain = !willBeTeleportedByCrane && (exactTpUncertain || ddRes.CranePossibleTeleport);
                if (string.IsNullOrEmpty(exactCasterName) && ddRes.Entries != null)
                {
                    for (int dei = 0; dei < ddRes.Entries.Count; dei++)
                    {
                        if (ddRes.Entries[dei].HeroId == MonsterDiceModel.HeroIdCrane_1045 &&
                            !string.IsNullOrEmpty(ddRes.Entries[dei].MonsterName))
                        {
                            exactCasterName = ddRes.Entries[dei].MonsterName;
                            break;
                        }
                    }
                }
            }
            else
            {
                willBeTeleportedByCrane = false;
                craneTeleportUncertain = false;
            }
            craneTeleportLethalRisk = false;
            craneTeleportLethalCertain = false;
            int craneMinDmg = ddRes.HasCraneHit ? ddRes.CraneHitMinDamage : 0;
            int craneMaxDmg = ddRes.HasCraneHit ? ddRes.CraneHitMaxDamage : 0;
            if (!string.IsNullOrEmpty(exactCasterName))
                craneCasterName = exactCasterName;

            // v1.4.0: Suppress verbose unresolved-roster / stacked-defender / teammate-KO reduction noise,
            // while preserving genuine computational uncertainty (v1.4.1 S6: post-cap horizon, state/DP/fallback truncation).
            anyEarlierStackedDefender = false;
            anyEarlierCombatReduction = false;
            hasComputationalUnresolved |= ddRes.HasUnresolved && ddCtx.FrontierOverflowUnresolved;
            hasUnresolved = hasComputationalUnresolved;
            hasOtherUnresolved = hasComputationalUnresolved;
            bool hasReachableUnplacedCombatant = false;
            string reachableUnplacedLabel = string.Empty;

            double ddExpMin = 0.0;
            double ddExpMax = 0.0;
            bool hasDdExpBounds = entries.Count > 0 && allEntriesTrackedInDdExp &&
                LandingDirectDamageSimulator.ComputeWorldGroupedExpectedAttacksBounds(ddCtx, out ddExpMin, out ddExpMax);

            bool hasDdAnyHitBounds = anyCrimeWeightedEntry && entries.Count > 0;
            if (hasDdAnyHitBounds)
            {
                // Unknown dependence after overflow: max marginal <= union <= sum.
                for (int i = jointEntryCount; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    ddAnyHitMin = Math.Max(ddAnyHitMin, entry.MinAttackProbabilityAcrossReachableStates);
                    ddAnyHitMax = Math.Min(1.0, ddAnyHitMax + entry.AttackProbability);
                    ddAnyHitMinPos |= entry.MinAcrossReachableHasPositiveSupport;
                    ddAnyHitMaxPos |= entry.HasPositiveSupport;
                    ddAnyHitMinExact |= entry.MinAcrossReachableIsExactCertain;
                    ddAnyHitMaxExact |= entry.BaselineIsExactCertain;
                }
            }

            LandingDirectDamageSimulator.InspectStealthState(
                ddCtx, out bool finalActorStealthEverBroken, out bool finalActorStealthAlwaysBroken, out _);

            return FinalizeCandidateSummary(
                board, eligibleMonsters, orderedStates, hypotheticalPlayers, trackedTeammates, teammateBitById,
                localPlayerIdx, localPlayerId, origSelf, candidateSpec, fullAliveMask, initialState,
                entries, conditionalThreats, anyAttackProb, baselineAnyCertain, hasAnyPositiveSupport,
                anyEarlierStackedDefender, anyEarlierCombatReduction, hasUnresolved, unresolvedRoster: false,
                missingMonstersPossible: false,
                willBeTeleportedByCrane, craneTeleportUncertain, craneTeleportLethalRisk, craneTeleportLethalCertain, craneCasterName,
                needCrimeQualification: false, preActionStatesByMonster, playersByPosKeyCache,
                difficulty, isTeammateActor, actorDisplayLabel, maxDisplayEntries, GetOrEvaluate, knownBornTiles, reportActorHasBorn,
                exactPosUnc, exactCastUnc, ddRes, ddStepsByMonster, actorStealthNoCombat, hasUnplacedPossibleCrane: false, craneMinDmg, craneMaxDmg,
                hasReachableUnplacedCombatant, reachableUnplacedLabel, hasOtherUnresolved, extraLandingQualificationNote: string.Empty,
                ddStepsNoActorCombat: ddStepsNoActorCombat, ddStepCanDamageActor: ddStepCanDamageActor,
                entryAliveMinProbs: entryAliveMinProbs, entryRawMaxProbs: entryRawMaxProbs,
                postCombatMinAliveHadHit: postCombatMinAliveHadHit,
                hasDdExpBounds: hasDdExpBounds, ddExpMin: ddExpMin, ddExpMax: ddExpMax,
                anyEntryLoweredByUnplacedFallback: anyEntryLoweredByUnplacedFallback,
                fallbackLowerWitnesses: fallbackLowerWitnesses,
                ddTeammates: ddTeammates,
                anyFallbackTileOrWitnessTruncated: anyFallbackTileOrWitnessTruncated,
                fallbackAffectedMonsterIndices: fallbackAffectedMonsterIndices,
                hasDdAnyHitBounds: hasDdAnyHitBounds,
                ddAnyHitMin: ddAnyHitMin, ddAnyHitMax: ddAnyHitMax,
                ddAnyHitMinPos: ddAnyHitMinPos, ddAnyHitMaxPos: ddAnyHitMaxPos,
                ddAnyHitMinExact: ddAnyHitMinExact, ddAnyHitMaxExact: ddAnyHitMaxExact,
                actorStealthEverBroken: finalActorStealthEverBroken,
                actorStealthAlwaysBroken: finalActorStealthAlwaysBroken,
                anyRangedCombatHitActor: anyRangedCombatHitActor);
        }

        private static LandingMonsterThreatEntry BuildRangedCombatThreatEntry(
            EligibleMonsterEval item,
            RangedCombatStepBounds rc)
        {
            double maxP = Math.Max(0.0, Math.Min(1.0, rc.MaxProb));
            double minP = Math.Max(0.0, Math.Min(maxP, rc.MinProb));
            double logMax = maxP > 0.0 ? Math.Log(maxP) : double.NegativeInfinity;
            double logMin = minP > 0.0 ? Math.Log(minP) : double.NegativeInfinity;
            bool exactBoth = rc.MaxExact && rc.MinExact && minP >= 1.0 - 1e-12;
            return new LandingMonsterThreatEntry(
                item.EvalState.MonsterId,
                item.DisplayName,
                item.EvalState.ActionOrderRank,
                distanceSteps: 0,
                pathProbability: maxP,
                rollReachProbability: 1.0,
                attackProbability: maxP,
                logAttackProbability: logMax,
                hasPositiveSupport: rc.MaxPos,
                isExactCertain: exactBoth,
                hasEarlierStackedDefender: false,
                item.Distribution.Mode,
                item.Distribution.NetModifier,
                Array.Empty<LandingThreatDistanceBreakdown>(),
                minAttackProbabilityAcrossReachableStates: minP,
                hasEarlierCombatReduction: false,
                reductionConditionTeammatesLabel: null,
                baselineIsExactCertain: rc.MaxExact,
                minAttackLogProbabilityAcrossReachableStates: logMin,
                minAcrossReachableHasPositiveSupport: rc.MinPos,
                minAcrossReachableIsExactCertain: rc.MinExact,
                hasUnresolvedCombatState: item.EvalState.HasUnresolvedCombatState,
                unresolvedStateNote: null,
                skillProvenanceNote: rc.ActionLabel,
                evaluatesAfterCraneTeleport: false)
            {
                SourceMonsterIndex = item.SourceMonsterIndex,
                CustomActionLabel = rc.ActionLabel
            };
        }

        private static LandingMonsterThreatEntry BuildWeightedCrimeEntry(
            Dictionary<uint, (FirstContactEvaluation Eval, LandingMonsterThreatEntry Grouped, bool PlacementChanged)> crimeMaskEvals,
            uint origCrimeMask,
            Dictionary<uint, double> exactSingleWorldWeights,
            double weightedMinP,
            double weightedMaxP,
            bool weightedMinPos,
            bool weightedMaxPos,
            bool weightedMinExact,
            bool weightedMaxExact)
        {
            if (!weightedMaxPos || crimeMaskEvals == null || crimeMaskEvals.Count == 0)
                return null;

            LandingMonsterThreatEntry template = null;
            uint templateMask = 0u;
            foreach (var kv in crimeMaskEvals)
            {
                var g = kv.Value.Grouped;
                if (g == null || !g.HasPositiveSupport) continue;
                if (template == null ||
                    g.AttackProbability > template.AttackProbability + 1e-12 ||
                    (Math.Abs(g.AttackProbability - template.AttackProbability) <= 1e-12 &&
                     (kv.Key == origCrimeMask || (templateMask != origCrimeMask && g.DistanceSteps < template.DistanceSteps))))
                {
                    template = g;
                    templateMask = kv.Key;
                }
            }
            if (template == null) return null;

            double clampedMaxP = Math.Max(0.0, Math.Min(1.0, weightedMaxP));
            double clampedMinP = Math.Max(0.0, Math.Min(clampedMaxP, weightedMinP));
            double logMax = clampedMaxP > 0.0 ? Math.Log(clampedMaxP) : double.NegativeInfinity;
            double logMin = clampedMinP > 0.0 ? Math.Log(clampedMinP) : double.NegativeInfinity;
            bool exactUpper = weightedMaxExact && clampedMaxP >= 1.0 - 1e-12 && !template.HasUnresolvedCombatState;
            bool exactBothCertain = exactUpper && weightedMinExact && clampedMinP >= 1.0 - 1e-12;
            bool hasStacked = template.HasEarlierStackedDefender && clampedMinP <= 1e-12;

            int finalDist = template.DistanceSteps;
            double scale = template.AttackProbability > 0.0 ? Math.Min(1.0, clampedMaxP / template.AttackProbability) : 1.0;
            double finalPathP = template.PathProbability * scale;
            double finalRollP = finalPathP > 0.0 ? Math.Min(1.0, clampedMaxP / finalPathP) : template.RollReachProbability;
            IReadOnlyList<LandingThreatDistanceBreakdown> finalBds = template.DistanceBreakdowns;

            if (exactSingleWorldWeights != null && exactSingleWorldWeights.Count > 0)
            {
                var byDist = new Dictionary<int, (double Atk, double PathSum, bool Pos, bool Exact)>(4);
                int minDistFound = int.MaxValue;
                foreach (var kv in exactSingleWorldWeights)
                {
                    double w = kv.Value;
                    if (w <= 0.0) continue;
                    if (!crimeMaskEvals.TryGetValue(kv.Key, out var pair) || pair.Grouped == null || !pair.Grouped.HasPositiveSupport) continue;
                    var g = pair.Grouped;
                    if (g.DistanceSteps > 0 && g.DistanceSteps < minDistFound) minDistFound = g.DistanceSteps;
                    if (g.DistanceBreakdowns != null && g.DistanceBreakdowns.Count > 0)
                    {
                        for (int bdi = 0; bdi < g.DistanceBreakdowns.Count; bdi++)
                        {
                            var bd = g.DistanceBreakdowns[bdi];
                            if (bd.DistanceSteps > 0 && bd.DistanceSteps < minDistFound) minDistFound = bd.DistanceSteps;
                            bool seen = byDist.TryGetValue(bd.DistanceSteps, out var cur);
                            byDist[bd.DistanceSteps] = (
                                cur.Atk + w * bd.AttackProbability,
                                cur.PathSum + w * bd.PathProbability,
                                cur.Pos || bd.HasPositiveSupport,
                                (!seen || cur.Exact) && bd.IsExactCertain);
                        }
                    }
                }
                if (byDist.Count > 0)
                {
                    var distKeys = new List<int>(byDist.Keys);
                    distKeys.Sort();
                    var bdList = new List<LandingThreatDistanceBreakdown>(distKeys.Count);
                    finalPathP = 0.0;
                    for (int di = 0; di < distKeys.Count; di++)
                    {
                        int d = distKeys[di];
                        var acc = byDist[d];
                        double bdAtk = Math.Max(0.0, Math.Min(1.0, acc.Atk));
                        double bdPath = Math.Max(0.0, Math.Min(1.0, acc.PathSum));
                        double bdRoll = bdPath > 0.0 ? Math.Min(1.0, bdAtk / bdPath) : 0.0;
                        finalPathP += bdPath;
                        double bdLog = bdAtk > 0.0 ? Math.Log(bdAtk) : double.NegativeInfinity;
                        bdList.Add(new LandingThreatDistanceBreakdown(
                            d, bdPath, bdRoll, bdAtk, bdLog,
                            hasPositiveSupport: acc.Pos,
                            isExactCertain: acc.Exact && bdAtk >= 1.0 - 1e-12));
                    }
                    finalPathP = Math.Min(1.0, finalPathP);
                    finalRollP = finalPathP > 0.0 ? Math.Min(1.0, clampedMaxP / finalPathP) : 0.0;
                    finalBds = bdList;
                    if (minDistFound < int.MaxValue) finalDist = minDistFound;
                }
            }
            else if (template.DistanceBreakdowns != null && template.DistanceBreakdowns.Count > 0)
            {
                var bdList = new List<LandingThreatDistanceBreakdown>(template.DistanceBreakdowns.Count);
                for (int bdi = 0; bdi < template.DistanceBreakdowns.Count; bdi++)
                {
                    var bd = template.DistanceBreakdowns[bdi];
                    double bdAtk = Math.Max(0.0, Math.Min(1.0, bd.AttackProbability * scale));
                    double bdLog = bdAtk > 0.0 ? Math.Log(bdAtk) : double.NegativeInfinity;
                    bdList.Add(new LandingThreatDistanceBreakdown(
                        bd.DistanceSteps, bd.PathProbability * scale, bd.RollReachProbability, bdAtk, bdLog,
                        hasPositiveSupport: bd.HasPositiveSupport && weightedMaxPos,
                        isExactCertain: exactUpper && bd.IsExactCertain && scale >= 1.0 - 1e-12));
                }
                finalBds = bdList;
            }

            return new LandingMonsterThreatEntry(
                template.MonsterId, template.MonsterName, template.ActionOrderRank, finalDist,
                finalPathP, finalRollP, clampedMaxP, logMax,
                hasPositiveSupport: weightedMaxPos,
                isExactCertain: exactBothCertain,
                hasEarlierStackedDefender: hasStacked,
                template.DiceMode, template.NetMoveModifier, finalBds,
                minAttackProbabilityAcrossReachableStates: clampedMinP,
                hasEarlierCombatReduction: false,
                reductionConditionTeammatesLabel: null,
                baselineIsExactCertain: exactUpper,
                minAttackLogProbabilityAcrossReachableStates: logMin,
                minAcrossReachableHasPositiveSupport: weightedMinPos,
                minAcrossReachableIsExactCertain: exactBothCertain,
                hasUnresolvedCombatState: template.HasUnresolvedCombatState,
                unresolvedStateNote: template.UnresolvedStateNote,
                skillProvenanceNote: template.SkillProvenanceNote,
                evaluatesAfterCraneTeleport: template.EvaluatesAfterCraneTeleport)
            {
                SourceMonsterIndex = template.SourceMonsterIndex,
                CustomActionLabel = template.CustomActionLabel
            };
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
            bool hasOtherUnresolved = false,
            string extraLandingQualificationNote = null,
            DirectDamageStepFeedback[] ddStepsNoActorCombat = null,
            bool[] ddStepCanDamageActor = null,
            List<double> entryAliveMinProbs = null,
            List<double> entryRawMaxProbs = null,
            double[] postCombatMinAliveHadHit = null,
            bool hasDdExpBounds = false,
            double ddExpMin = 0.0,
            double ddExpMax = 0.0,
            bool anyEntryLoweredByUnplacedFallback = false,
            List<(int MonsterIdx, TrackedPlayer Teammate, int Tile)> fallbackLowerWitnesses = null,
            List<TrackedPlayer> ddTeammates = null,
            bool anyFallbackTileOrWitnessTruncated = false,
            HashSet<int> fallbackAffectedMonsterIndices = null,
            bool hasDdAnyHitBounds = false,
            double ddAnyHitMin = 0.0,
            double ddAnyHitMax = 0.0,
            bool ddAnyHitMinPos = false,
            bool ddAnyHitMaxPos = false,
            bool ddAnyHitMinExact = false,
            bool ddAnyHitMaxExact = false,
            bool actorStealthEverBroken = false,
            bool actorStealthAlwaysBroken = false,
            bool anyRangedCombatHitActor = false)
        {
            int candidateLandId = candidateSpec.LandId;
            var dpDdSteps = ddStepsNoActorCombat ?? ddStepsByMonster;
            var dpMemo = new Dictionary<(int MonsterIdx, SkillSimulationState State), (double MaxSurvival, bool GuaranteedHit, bool AnyPositiveHit)>();
            int dpWorkBudget = 2048;
            bool dpBudgetExhausted = false;
            var trackedDp = entries.Count > 0
                ? EvaluateWorstCaseRemaining(
                    0, initialState, board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                    trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty,
                    getOrEvaluate, dpMemo, ref dpWorkBudget, ref dpBudgetExhausted, knownBornTiles, dpDdSteps)
                : (MaxSurvival: 1.0, GuaranteedHit: false, AnyPositiveHit: false);
            if (dpBudgetExhausted)
            {
                hasUnresolved = true;
                hasOtherUnresolved = true;
            }

            double maxSurvivalAcrossHistories = trackedDp.MaxSurvival;
            bool allHistoriesGuaranteedHit = entries.Count > 0 && trackedDp.GuaranteedHit;
            bool allHistoriesHavePositiveHit = entries.Count > 0 && trackedDp.AnyPositiveHit;

            if (hasDdAnyHitBounds && entries.Count > 0)
            {
                anyAttackProb = Math.Max(0.0, Math.Min(1.0, ddAnyHitMax));
                maxSurvivalAcrossHistories = Math.Max(0.0, Math.Min(1.0, 1.0 - ddAnyHitMin));
                allHistoriesGuaranteedHit = ddAnyHitMinExact && ddAnyHitMin >= 1.0 - 1e-12;
                allHistoriesHavePositiveHit = ddAnyHitMinPos;
                hasAnyPositiveSupport = ddAnyHitMaxPos;
                baselineAnyCertain = ddAnyHitMaxExact && ddAnyHitMax >= 1.0 - 1e-12;
            }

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
                                        localPlayerId, difficulty, getOrEvaluate, dpMemo, ref dpWorkBudget, ref dpBudgetExhausted, knownBornTiles, dpDdSteps);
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

            double minExpectedAttacksWitness = double.PositiveInfinity;
            bool hasExpectedAttacksWitness = false;
            bool lowerSearchIncomplete = false;
            int unplacedAttackableOrTargetableCount = 0;
            if (ddTeammates != null)
            {
                for (int ti = 0; ti < ddTeammates.Count; ti++)
                {
                    var tm = ddTeammates[ti];
                    if (tm != null && tm.IsAlive && (!tm.HasHp || tm.Hp > 0) &&
                        !tm.IsConfirmedAbsent && !tm.IsPresenceQuarantined &&
                        !board.Contains(tm.LandId) &&
                        (tm.CanBeAttacked || tm.IsTargetable || IsPlayerSpecialMonsterTarget(eligibleMonsters, tm.PlayerId)))
                        unplacedAttackableOrTargetableCount++;
                }
            }
            if ((anyEntryLoweredByUnplacedFallback || anyFallbackTileOrWitnessTruncated) && entries.Count > 0)
            {
                // Ranged combat entries (101812 Martial Law / 107701 Duel Missile) are already evaluated over all
                // feasible unplaced teammate tiles inside ddCtx; movement-only fallback DP must never erase them.
                double rangedProvenMaxMinP = 0.0;
                double rangedProvenMinExp = 0.0;
                bool rangedProvenGuar = false;
                bool rangedProvenPos = false;
                for (int ei = 0; ei < entries.Count; ei++)
                {
                    if (string.IsNullOrEmpty(entries[ei].CustomActionLabel)) continue;
                    double rMin = Math.Max(0.0, Math.Min(1.0, entries[ei].MinAttackProbabilityAcrossReachableStates));
                    if (rMin > rangedProvenMaxMinP) rangedProvenMaxMinP = rMin;
                    rangedProvenMinExp += rMin;
                    if (entries[ei].MinAcrossReachableIsExactCertain) rangedProvenGuar = true;
                    if (entries[ei].MinAcrossReachableHasPositiveSupport) rangedProvenPos = true;
                }
                double rangedProvenMaxSurv = 1.0 - rangedProvenMaxMinP;

                if (entries.Count == 1)
                {
                    double eMinP = Math.Max(0.0, Math.Min(1.0, entries[0].MinAttackProbabilityAcrossReachableStates));
                    double eMaxSurv = 1.0 - eMinP;
                    if (eMaxSurv > maxSurvivalAcrossHistories) maxSurvivalAcrossHistories = eMaxSurv;
                    allHistoriesGuaranteedHit &= entries[0].MinAcrossReachableIsExactCertain;
                    allHistoriesHavePositiveHit &= entries[0].MinAcrossReachableHasPositiveSupport;
                    if (!hasExpectedAttacksWitness || eMinP < minExpectedAttacksWitness)
                    {
                        minExpectedAttacksWitness = eMinP;
                        hasExpectedAttacksWitness = true;
                    }
                }
                if (entries.Count == 1 && unplacedAttackableOrTargetableCount <= 1)
                {
                    if (anyFallbackTileOrWitnessTruncated && maxSurvivalAcrossHistories < 1.0 - 1e-12 && !rangedProvenGuar)
                    {
                        allHistoriesGuaranteedHit = false;
                        lowerSearchIncomplete = true;
                    }
                }
                else if (fallbackLowerWitnesses != null && fallbackLowerWitnesses.Count > 0)
                {
                    bool hasPreMoveLethalOrBranching = (ddRes != null && ddRes.LethalRisk) ||
                        (ddStepsByMonster != null && ddStepsByMonster.Length > 0 && hasUnresolved);
                    ApplyMultiEntryUnplacedFallbackLowerBoundV2(
                        board, eligibleMonsters, orderedStates, hypotheticalPlayers, trackedTeammates,
                        ddTeammates, teammateBitById, localPlayerIdx, localPlayerId, origSelf, candidateLandId,
                        initialState, difficulty, knownBornTiles, dpDdSteps, fallbackLowerWitnesses,
                        anyFallbackTileOrWitnessTruncated, hasPreMoveLethalOrBranching,
                        ref maxSurvivalAcrossHistories, ref allHistoriesGuaranteedHit, ref allHistoriesHavePositiveHit,
                        ref minExpectedAttacksWitness, ref hasExpectedAttacksWitness, out lowerSearchIncomplete);

                    // Preserve independently proven ranged-combat lower bounds (101812 / 107701).
                    if (rangedProvenMaxSurv < maxSurvivalAcrossHistories)
                        maxSurvivalAcrossHistories = rangedProvenMaxSurv;
                    if (rangedProvenGuar) allHistoriesGuaranteedHit = true;
                    if (rangedProvenPos) allHistoriesHavePositiveHit = true;
                    if (hasExpectedAttacksWitness && rangedProvenMinExp > minExpectedAttacksWitness)
                        minExpectedAttacksWitness = rangedProvenMinExp;

                    // Propagate joint multi-blocker lower bound back to single-entry (or zero-hit all-entries) rows!
                    if (entries.Count == 1 && string.IsNullOrEmpty(entries[0].CustomActionLabel))
                    {
                        double jointMinP = Math.Max(0.0, Math.Min(1.0, 1.0 - maxSurvivalAcrossHistories));
                        if (jointMinP < entries[0].MinAttackProbabilityAcrossReachableStates - 1e-12 ||
                            (!allHistoriesHavePositiveHit && entries[0].MinAcrossReachableHasPositiveSupport) ||
                            (!allHistoriesGuaranteedHit && entries[0].MinAcrossReachableIsExactCertain))
                        {
                            double minLog = jointMinP > 0.0 ? Math.Log(jointMinP) : double.NegativeInfinity;
                            entries[0] = CloneEntryWithReduction(
                                entries[0], null, jointMinP, minLog, allHistoriesHavePositiveHit,
                                minExact: allHistoriesGuaranteedHit, isReduction: false);
                        }
                    }
                    else if (maxSurvivalAcrossHistories >= 1.0 - 1e-12 && !allHistoriesHavePositiveHit)
                    {
                        for (int ei = 0; ei < entries.Count; ei++)
                        {
                            if (!string.IsNullOrEmpty(entries[ei].CustomActionLabel)) continue;
                            if (entries[ei].MinAttackProbabilityAcrossReachableStates > 1e-12 ||
                                entries[ei].MinAcrossReachableHasPositiveSupport ||
                                entries[ei].MinAcrossReachableIsExactCertain)
                            {
                                entries[ei] = CloneEntryWithReduction(
                                    entries[ei], null, 0.0, double.NegativeInfinity, minPos: false, minExact: false, isReduction: false);
                            }
                        }
                    }
                }
                else if (anyFallbackTileOrWitnessTruncated && maxSurvivalAcrossHistories < 1.0 - 1e-12 && !rangedProvenGuar)
                {
                    allHistoriesGuaranteedHit = false;
                    lowerSearchIncomplete = true;
                }

                // v1.4.1 (Re-review #5): On truncated/incomplete lower-bound search, NEVER publish an unproven
                // positive floor (such as ">99.99%~100.00%" or "1.00~2.00")! Relax affected movement monsters to proven bounds (0).
                if ((lowerSearchIncomplete || anyFallbackTileOrWitnessTruncated) && maxSurvivalAcrossHistories < 1.0 - 1e-12)
                {
                    bool actorHasDdLethal = ddRes != null && ddRes.LethalRisk;
                    double provenSurv = 1.0;
                    double provenMinExp = 0.0;
                    bool provenGuar = false;
                    bool provenPos = false;
                    for (int ei = 0; ei < entries.Count; ei++)
                    {
                        bool isRanged = !string.IsNullOrEmpty(entries[ei].CustomActionLabel);
                        bool isAffected = !isRanged && (fallbackAffectedMonsterIndices == null ||
                                          fallbackAffectedMonsterIndices.Contains(entries[ei].SourceMonsterIndex));
                        if (isAffected)
                        {
                            if (entries[ei].MinAttackProbabilityAcrossReachableStates > 1e-12 ||
                                entries[ei].MinAcrossReachableHasPositiveSupport ||
                                entries[ei].MinAcrossReachableIsExactCertain)
                            {
                                entries[ei] = CloneEntryWithReduction(
                                    entries[ei], null, 0.0, double.NegativeInfinity, minPos: false, minExact: false, isReduction: false);
                            }
                        }
                        else if (!actorHasDdLethal)
                        {
                            double uMin = Math.Max(0.0, Math.Min(1.0, entries[ei].MinAttackProbabilityAcrossReachableStates));
                            provenSurv = isRanged ? Math.Min(provenSurv, 1.0 - uMin) : (provenSurv * (1.0 - uMin));
                            provenMinExp += uMin;
                            if (entries[ei].MinAcrossReachableIsExactCertain) provenGuar = true;
                            if (entries[ei].MinAcrossReachableHasPositiveSupport) provenPos = true;
                        }
                    }
                    if (rangedProvenMaxSurv < provenSurv) provenSurv = rangedProvenMaxSurv;
                    if (rangedProvenMinExp > provenMinExp) provenMinExp = rangedProvenMinExp;
                    if (rangedProvenGuar) provenGuar = true;
                    if (rangedProvenPos) provenPos = true;
                    if (provenSurv > maxSurvivalAcrossHistories) maxSurvivalAcrossHistories = provenSurv;
                    allHistoriesGuaranteedHit = (allHistoriesGuaranteedHit && provenGuar) || rangedProvenGuar;
                    allHistoriesHavePositiveHit = (allHistoriesHavePositiveHit && provenPos) || rangedProvenPos;
                    if (!hasExpectedAttacksWitness || provenMinExp < minExpectedAttacksWitness)
                    {
                        minExpectedAttacksWitness = provenMinExp;
                        hasExpectedAttacksWitness = true;
                    }
                    lowerSearchIncomplete = true;
                    hasUnresolved = true;
                    hasOtherUnresolved = true;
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

            var forcedCombat = ForcedCombatOutcome.None;
            if (actorStealthNoCombat && anyRangedCombatHitActor)
            {
                if (actorStealthEverBroken)
                    forcedCombat = actorStealthAlwaysBroken ? ForcedCombatOutcome.CertainBreak : ForcedCombatOutcome.PossibleBreak;
                else
                    forcedCombat = isAnyAttackExactCertain ? ForcedCombatOutcome.CertainBypass : ForcedCombatOutcome.PossibleBypass;
            }
            string stealthBreakNote = ForcedCombatNote(forcedCombat);
            string qualificationNote = actorStealthNoCombat
                ? (!string.IsNullOrEmpty(stealthBreakNote)
                    ? stealthBreakNote
                    : ((eligibleMonsters.Count > 0 || hasUnplacedPossibleCrane) ? "按当前隐匿/免战状态估算" : string.Empty))
                : (needCrimeQualification
                    ? BuildExactCrimeQualificationNote(
                        board, eligibleMonsters, orderedStates, hypotheticalPlayers, trackedTeammates, teammateBitById,
                        playersByPosKeyCache, preActionStatesByMonster, fullAliveMask,
                        localPlayerIdx, localPlayerId, candidateLandId, origSelf, difficulty)
                    : string.Empty);
            if (!string.IsNullOrEmpty(extraLandingQualificationNote))
            {
                qualificationNote = string.IsNullOrEmpty(qualificationNote)
                    ? extraLandingQualificationNote
                    : (qualificationNote + "；" + extraLandingQualificationNote);
            }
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

            // Re-review #4/#5 (High #1/#2): Compute joint minimum expected movement attacks in chronological action order
            // BEFORE sorting entries by severity, tracking both prior-hit state AND exact cumulative stochastic actor survival!
            double sumExpMax = 0.0;
            double nextNoHit = 0.0;
            double nextHadHit = 0.0;
            bool anyEntryExpRange = false;
            var entryMinAlive = new double[entries.Count];
            var entryPreMinAliveHadHit = new double[entries.Count];
            var entryPostMinAliveHadHit = new double[entries.Count];
            for (int j = 0; j < entries.Count; j++)
            {
                int mj = entries[j].SourceMonsterIndex;
                bool isPinataJ = mj >= 0 && mj < eligibleMonsters.Count &&
                                 eligibleMonsters[mj].EvalState.HeroId == MonsterDiceModel.HeroIdPinata_1040;
                entryMinAlive[j] = (ddStepsNoActorCombat != null && mj >= 0 && mj < ddStepsNoActorCombat.Length && !isPinataJ)
                    ? ddStepsNoActorCombat[mj].ActorMinAliveProbability
                    : 1.0;
                entryPreMinAliveHadHit[j] = (ddStepsByMonster != null && mj >= 0 && mj < ddStepsByMonster.Length && !isPinataJ)
                    ? ddStepsByMonster[mj].ActorMinAliveAndHadCombatProbability
                    : 0.0;
                entryPostMinAliveHadHit[j] = (postCombatMinAliveHadHit != null && mj >= 0 && mj < postCombatMinAliveHadHit.Length && !isPinataJ)
                    ? postCombatMinAliveHadHit[mj]
                    : 0.0;
            }
            for (int j = entries.Count - 1; j >= 0; j--)
            {
                var en = entries[j];
                double scaledPMax = Math.Max(0.0, Math.Min(1.0, en.AttackProbability));
                sumExpMax += scaledPMax;
                double pEntryMin = Math.Max(0.0, Math.Min(scaledPMax, en.MinAttackProbabilityAcrossReachableStates));
                if (scaledPMax - pEntryMin > 1e-12) anyEntryExpRange = true;

                int mj = en.SourceMonsterIndex;
                bool isPinataJ = mj >= 0 && mj < eligibleMonsters.Count &&
                                 eligibleMonsters[mj].EvalState.HeroId == MonsterDiceModel.HeroIdPinata_1040;
                double minAliveJ = entryMinAlive[j];
                double prevMinAlive = j > 0 ? entryMinAlive[j - 1] : 1.0;
                double condSurvMin = prevMinAlive > 1e-15 ? Math.Min(1.0, minAliveJ / prevMinAlive) : 0.0;
                // Re-review #9 (#1): Condition transition survival on the exact SAME history set by dividing joint
                // P(alive before j AND had prior combat) by joint P(alive after j-1 AND had combat at/before j-1)!
                double condSurvHadHit = 1.0;
                if (j > 0)
                {
                    double prevPostHadHit = entryPostMinAliveHadHit[j - 1];
                    condSurvHadHit = prevPostHadHit > 1e-15 ? Math.Min(1.0, entryPreMinAliveHadHit[j] / prevPostHadHit) : 0.0;
                }
                bool noCombatDeadJ = minAliveJ <= 0.0 && ddStepsNoActorCombat != null && mj >= 0 && mj < ddStepsNoActorCombat.Length && !isPinataJ &&
                                     (ddStepsNoActorCombat[mj].ActorGuaranteedDead || ddStepsNoActorCombat[mj].ActorPossibleDead);
                bool fullDeadJ = ddStepsByMonster != null && mj >= 0 && mj < ddStepsByMonster.Length && !isPinataJ &&
                                 (ddStepsByMonster[mj].ActorGuaranteedDead || ddStepsByMonster[mj].ActorPossibleDead);

                bool ddBetweenPrevAndJ = false;
                if (fullDeadJ && j > 0 && ddStepCanDamageActor != null)
                {
                    int prevIdx = entries[j - 1].SourceMonsterIndex;
                    for (int d = Math.Max(0, prevIdx); d <= mj && d < ddStepCanDamageActor.Length; d++)
                    {
                        if (!ddStepCanDamageActor[d]) continue;
                        bool dIsPinata = d < eligibleMonsters.Count &&
                                         eligibleMonsters[d].EvalState.HeroId == MonsterDiceModel.HeroIdPinata_1040;
                        if (d == prevIdx && !dIsPinata) continue;
                        if (d == mj && dIsPinata) continue;
                        ddBetweenPrevAndJ = true;
                        break;
                    }
                }

                double rawPMax = (entryRawMaxProbs != null && j < entryRawMaxProbs.Count)
                    ? Math.Max(0.0, Math.Min(1.0, entryRawMaxProbs[j]))
                    : scaledPMax;
                double pMinAlive = noCombatDeadJ
                    ? 0.0
                    : (entryAliveMinProbs != null && j < entryAliveMinProbs.Count
                        ? Math.Max(0.0, Math.Min(rawPMax, entryAliveMinProbs[j]))
                        : pEntryMin);

                double curNoHit;
                if (noCombatDeadJ || condSurvMin <= 0.0)
                {
                    curNoHit = 0.0;
                }
                else
                {
                    double hitBranch = 1.0 + nextHadHit;
                    double missBranch = nextNoHit;
                    double aliveExp = Math.Min(
                        pMinAlive * hitBranch + (1.0 - pMinAlive) * missBranch,
                        rawPMax * hitBranch + (1.0 - rawPMax) * missBranch);
                    curNoHit = condSurvMin * aliveExp;
                }

                double effHadHitSurv = ddBetweenPrevAndJ ? Math.Min(condSurvMin, condSurvHadHit) : condSurvMin;
                double curHadHit;
                if (noCombatDeadJ || effHadHitSurv <= 0.0)
                {
                    curHadHit = 0.0;
                }
                else
                {
                    double hitBranch = 1.0 + nextHadHit;
                    double missBranch = nextHadHit;
                    double aliveExp = Math.Min(
                        pMinAlive * hitBranch + (1.0 - pMinAlive) * missBranch,
                        rawPMax * hitBranch + (1.0 - rawPMax) * missBranch);
                    curHadHit = effHadHitSurv * aliveExp;
                }

                nextNoHit = curNoHit;
                nextHadHit = curHadHit;
            }
            double sumEntryMins = 0.0;
            for (int j = 0; j < entries.Count; j++)
            {
                double pMaxJ = Math.Max(0.0, Math.Min(1.0, entries[j].AttackProbability));
                double pMinJ = Math.Max(0.0, Math.Min(pMaxJ, entries[j].MinAttackProbabilityAcrossReachableStates));
                sumEntryMins += pMinJ;
            }
            // Re-review #10 (#2) + #11 (#2): Prefer exact epistemic-tree expected-attack min AND max bounds when ddCtx
            // did not overflow, and always enforce linearity of expectation (sum of per-entry minima <= joint min)!
            if (hasDdExpBounds)
            {
                sumExpMax = Math.Max(0.0, Math.Min(sumExpMax, ddExpMax));
            }
            double rawExpMin = hasDdExpBounds ? Math.Max(ddExpMin, sumEntryMins) : Math.Max(nextNoHit, sumEntryMins);
            if (hasExpectedAttacksWitness && minExpectedAttacksWitness < rawExpMin)
            {
                rawExpMin = Math.Max(0.0, minExpectedAttacksWitness);
            }
            // v1.4.1 (S5 invariant): In every legal reality, E[attacks] >= P(at least 1 attack), so min E >= min P(any)!
            if (entries.Count > 0 && minAnyAttackProb > rawExpMin)
            {
                rawExpMin = minAnyAttackProb;
            }
            double sumExpMin = Math.Max(0.0, Math.Min(sumExpMax, rawExpMin));
            bool hasJointExpRange = (sumExpMax - sumExpMin) > 1e-12;

            entries.Sort(CompareThreatEntries);
            conditionalThreats.Sort(CompareConditionalEntries);

            bool actorCanDieBeforeMove = ddRes != null && ddRes.LethalRisk && !ddRes.LethalCertain;
            bool hasAnyProbRange = hasDdAnyHitBounds && ((anyAttackProb - minAnyAttackProb) > 1e-12 || (hasAnyPositiveSupport != allHistoriesHavePositiveHit));
            bool useMinAttackBounds = actorCanDieBeforeMove || anyEntryExpRange || hasJointExpRange || hasAnyProbRange || lowerSearchIncomplete || hasUnresolved;
            double summaryMinAnyProb = useMinAttackBounds ? minAnyAttackProb : anyAttackProb;
            bool summaryMinAnyPos = useMinAttackBounds ? allHistoriesHavePositiveHit : hasAnyPositiveSupport;
            bool summaryExactCertain = useMinAttackBounds ? isAnyAttackExactCertain : baselineAnyCertain;

            var rawSummary = new LandingTileThreatSummary(
                candidateLandId,
                entries,
                Array.Empty<LandingConditionalThreatEntry>(),
                anyAttackProb,
                hasAnyPositiveSupport,
                summaryExactCertain,
                hasEarlierStackedDefender: false,
                hasUnresolvedThreats: hasUnresolved,
                isConditionalOnCurrentStatus: !string.IsNullOrEmpty(stealthBreakNote),
                qualificationNote: stealthBreakNote,
                formattedCardText: string.Empty,
                hasEarlierCombatReduction: false,
                fullCardText: null,
                minAnyAttackProbability: summaryMinAnyProb,
                minAnyAttackHasPositiveSupport: summaryMinAnyPos,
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
                TotalDirectDamageMinLong = ddRes != null ? (long?)ddRes.TotalMinDamageLong : 0L,
                CraneJointMinDamageLong = (ddRes != null && ddRes.HasCraneHit) ? (long?)ddRes.CraneHitMinDamageLong : null,
                CraneJointCasterLabel = resolvedCraneCaster,
                HasReachableUnplacedCombatant = false,
                ReachableUnplacedCombatantLabel = string.Empty,
                HasOtherUnresolvedThreats = hasOtherUnresolved || hasUnresolved,
                CraneTeleportProbability = willBeTeleportedByCrane ? 1.0 : -1.0,
                EffectiveActorMaxLandingHeal = ddRes != null ? (int?)ddRes.ActorMaxLandingHeal : null,
                ActorExileCertain = ddRes != null && ddRes.ActorExileCertain,
                ForcedCombat = forcedCombat,
                ExpectedAttackCountMinOverride = (anyEntryExpRange || hasJointExpRange) ? (double?)sumExpMin : null,
                ExpectedAttackCountMaxOverride = (anyEntryExpRange || hasJointExpRange) ? (double?)sumExpMax : null
            };

            return WithFormattedCard(rawSummary, maxDisplayEntries);
        }

        private static bool AllHistoriesExileActor(DirectDamageSimulationContext ctx)
        {
            if (ctx == null || ctx.FrontierOverflowUnresolved || ctx.Frontier.Count == 0) return false;
            for (int i = 0; i < ctx.Frontier.Count; i++)
                if (!ctx.Frontier[i].ActorExiled) return false;
            return true;
        }

        private static bool AllBranchesExileActor(List<LandingTileThreatSummary> summaries)
        {
            if (summaries.Count == 0) return false;
            for (int i = 0; i < summaries.Count; i++)
                if (summaries[i] == null || !summaries[i].ActorExileCertain) return false;
            return true;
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
            double stepMinSurv = 1.0;
            if (!isPinata && ddStepsByMonster != null && monsterIdx < ddStepsByMonster.Length)
            {
                if (ddStep.ActorGuaranteedDead || (ddStep.ActorPossibleDead && ddStep.ActorMinAliveProbability <= 0.0))
                {
                    var actorDead = (1.0, false, false);
                    memo[key] = actorDead;
                    return actorDead;
                }
                if (ddStep.ActorMinAliveProbability < 1.0)
                {
                    double prevAppliedMinAlive = 1.0;
                    for (int k = monsterIdx - 1; k >= 0; k--)
                    {
                        if (eligibleMonsters[k].EvalState.HeroId != MonsterDiceModel.HeroIdPinata_1040)
                        {
                            prevAppliedMinAlive = ddStepsByMonster[k].ActorMinAliveProbability;
                            break;
                        }
                    }
                    stepMinSurv = prevAppliedMinAlive > 1e-15
                        ? Math.Max(0.0, Math.Min(1.0, ddStep.ActorMinAliveProbability / prevAppliedMinAlive))
                        : 0.0;
                    if (stepMinSurv <= 0.0)
                    {
                        var actorDead = (1.0, false, false);
                        memo[key] = actorDead;
                        return actorDead;
                    }
                }
            }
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
                // v1.4.0 + Re-review #10 (High #1): Apply the surviving-teammate assumption symmetrically with forward
                // movement evaluation (retaining living teammates across direct-damage & movement steps so lower bounds
                // never exceed upper bounds!).
                var brWorst = EvaluateSingleBranchWorstCase(
                    monsterIdx, br, br.PostState, board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                    trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty,
                    getOrEvaluate, memo, ref dpBudget, ref dpBudgetExhausted, knownBornTiles, ddStepsByMonster, state);
                combined = hasCombined ? MergeWorstCase(combined, brWorst) : brWorst;
                hasCombined = true;
            }

            if (!hasCombined) combined = (1.0, false, false);
            if (stepMinSurv < 1.0)
            {
                // Re-review #5 (High #1/#2): Weight survival by exact stochastic survival probability (1 - stepMinSurv)
                // dead-branch survival (=1) + stepMinSurv * alive-branch survival!
                combined = (
                    MaxSurvival: Math.Max(0.0, Math.Min(1.0, (1.0 - stepMinSurv) + stepMinSurv * combined.MaxSurvival)),
                    GuaranteedHit: false,
                    AnyPositiveHit: combined.AnyPositiveHit);
            }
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
            // v1.4.0 + Re-review #10 (High #1): Keep living teammates intact in the continuation state (matching forward
            // movement's surviving-teammate assumption) so lower bounds never invert above forward upper bounds!
            var noEncounter = EvaluateWorstCaseRemaining(
                monsterIdx + 1, postState,
                board, eligibleMonsters, orderedStates, origSelf, candidateLandId,
                trackedTeammates, hypotheticalPlayers, teammateBitById, localPlayerId, difficulty,
                getOrEvaluate, memo, ref dpBudget, ref dpBudgetExhausted, knownBornTiles, ddStepsByMonster);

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

                // Surviving earlier defenders do not prevent contact with the actor.
                var branchWorst = ego.ContainsTarget
                    ? (MaxSurvival: 0.0, GuaranteedHit: true, AnyPositiveHit: true)
                    : noEncounter;

                if (ego.HasPostCapArrival && eval.HasUnresolvedHorizon)
                {
                    postCapWorst = MergeWorstCase(postCapWorst, noEncounter);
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
                SourceMonsterIndex = baselineEntry.SourceMonsterIndex,
                CustomActionLabel = baselineEntry.CustomActionLabel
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
            bool monsterExactCertain = monsterPathCertain;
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
                hasEarlierStackedDefender: false,
                dist.Mode,
                dist.NetModifier,
                breakdowns,
                baselineIsExactCertain: monsterPathCertain,
                hasUnresolvedCombatState: false,
                unresolvedStateNote: null,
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
                int forbidden = -1;
                if (HasRouteDependentThreat(m.HeroId, eligibleMonsters[mi].CanInitiateCombat))
                {
                    int forcedExit = MonsterPathEngine.GetForcedFirstExit(board, m);
                    if (forcedExit >= 0 && forcedExit != m.FromLandId) forbidden = m.FromLandId;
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
                    var forwardSet = CollectDirectedNeighborhood(board, m.CurrentLandId, 4, forbidden);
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
                        if (m.HeroId == MonsterDiceModel.HeroIdCollectorBear_1073 ||
                            m.HeroId == MonsterDiceModel.HeroIdJellyDuelist_1077)
                        {
                            // V13-R1-H8: Collector Bear (<=5) and Jelly Duelist (<=6) target the NEAREST player in range,
                            // so distinguish every exact distance ring r = 0..skillRange!
                            for (int r = 0; r <= skillRange; r++)
                                sigSets.Add(CollectDirectedNeighborhood(board, m.CurrentLandId, r, -1));
                        }
                        else if (m.HeroId == MonsterDiceModel.HeroIdActingDean_1019 ||
                                 m.HeroId == MonsterDiceModel.HeroIdJellyArchmage_1078)
                        {
                            // Unreachable and distant tiles differ on directed boards. Counter range
                            // is measured from the end of the walk, including possible early stops.
                            var origins = new HashSet<int> { m.CurrentLandId };
                            if (m.HeroId == MonsterDiceModel.HeroIdActingDean_1019 && eligibleMonsters[mi].Distribution.CanMove)
                            {
                                long horizon = eligibleMonsters[mi].Distribution.MaxSteps + 2L;
                                origins.UnionWith(CollectDirectedNeighborhood(board, m.CurrentLandId, (int)Math.Min(board.Count, horizon), -1));
                            }
                            foreach (int origin in origins)
                            {
                                var beyond = new HashSet<int>();
                                var reachable = LandingThreatSkillSimulator.ComputeDirectedForwardDistances(board, origin);
                                foreach (var kv in reachable) if (kv.Value > skillRange) beyond.Add(kv.Key);
                                sigSets.Add(beyond);
                                if (m.HeroId == MonsterDiceModel.HeroIdJellyArchmage_1078)
                                    sigSets.Add(new HashSet<int>(reachable.Keys));
                                if (selfHasNancy) sigSets.Add(CollectDirectedNeighborhood(board, origin, MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange, -1));
                            }
                        }
                        else if (MonsterDiceModel.IsMinExclusiveRangeSkillHero(m.HeroId, out int minExclRange))
                        {
                            // V13-R1-H8 / v1.4.5: Jelly (1022, >5) and Trendy Mage (1076, >6) hit tiles BOTH reachable
                            // from the caster AND strictly > minExclRange steps away; emit the exact reachable-beyond set
                            // so unreachable tiles never collapse with in-range hit tiles!
                            var beyondHitSet = new HashSet<int>();
                            var q = new Queue<(int Tile, int Dist)>();
                            var vis = new HashSet<int> { m.CurrentLandId };
                            q.Enqueue((m.CurrentLandId, 0));
                            while (q.Count > 0)
                            {
                                var (cur, d) = q.Dequeue();
                                if (d > minExclRange) beyondHitSet.Add(cur);
                                var nbs = board.GetValidNeighbors(cur);
                                for (int ni = 0; ni < nbs.Count; ni++)
                                {
                                    int nb = nbs[ni];
                                    if (vis.Add(nb)) q.Enqueue((nb, d + 1));
                                }
                            }
                            sigSets.Add(beyondHitSet);
                        }
                        else
                        {
                            sigSets.Add(CollectDirectedNeighborhood(board, m.CurrentLandId, skillRange, -1));
                        }
                    }
                    // R2-23: For 1078 (Archmage) and 1019 (Dean), include AoE splash neighborhoods around every
                    // living on-board teammate AND nearest-target distance boundaries for 1078 Tier-3 Exile!
                    if ((m.HeroId == MonsterDiceModel.HeroIdJellyArchmage_1078 ||
                         m.HeroId == MonsterDiceModel.HeroIdActingDean_1019) &&
                        players != null)
                    {
                        var fwd1078 = m.HeroId == MonsterDiceModel.HeroIdJellyArchmage_1078
                            ? LandingThreatSkillSimulator.ComputeDirectedForwardDistances(board, m.CurrentLandId)
                            : null;
                        for (int pi = 0; pi < players.Count; pi++)
                        {
                            var tp = players[pi];
                            if (tp == null || (rawSelf != null && tp.PlayerId == rawSelf.PlayerId)) continue;
                            if (!tp.IsAlive || (tp.HasHp && tp.Hp <= 0) || tp.IsConfirmedAbsent || tp.IsPresenceQuarantined) continue;
                            // Crane and Exile can move the splash center before this caster acts.
                            for (int pos = 0; pos < 2; pos++)
                            {
                                int center = pos == 0 ? tp.LandId : tp.BornLandId;
                                if (!board.Contains(center) || (pos == 1 && center == tp.LandId)) continue;
                                if (m.HeroId == MonsterDiceModel.HeroIdJellyArchmage_1078)
                                {
                                    sigSets.Add(CollectDirectedNeighborhood(board, center, MonsterDiceModel.TierMagicSummonAoeRadius, -1));
                                    sigSets.Add(CollectDirectedNeighborhood(board, center, MonsterDiceModel.TierMagicLightningAoeRadius, -1));
                                    if (fwd1078 != null && fwd1078.TryGetValue(center, out int tmDist))
                                    {
                                        sigSets.Add(CollectDirectedNeighborhood(board, m.CurrentLandId, tmDist, -1));
                                        if (tmDist > 0)
                                            sigSets.Add(CollectDirectedNeighborhood(board, m.CurrentLandId, tmDist - 1, -1));
                                    }
                                }
                                else
                                {
                                    sigSets.Add(CollectDirectedNeighborhood(board, center, MonsterDiceModel.CriticalCounterAoeRadius, -1));
                                }
                            }
                        }
                    }
                    // V13-R1-H8: Global skills (Pirate 1004, Omen 1038, Chaos 1039 -> skillRange <= 0) ALSO obey
                    // Nancy's >2 firewall/passive distance threshold! Emit the <=2 neighborhood for both ranged and global skills!
                    if (selfHasNancy && (skillRange <= 0 || skillRange > MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange))
                        sigSets.Add(CollectDirectedNeighborhood(board, m.CurrentLandId, MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange, -1));
                }
                if (eligibleMonsters[mi].CanInitiateCombat)
                {
                    bool isCrimeCombatant = m.HeroId == MonsterDiceModel.HeroIdSinTeapot_1069;
                    long rawLimit = Math.Max(12L, eligibleMonsters[mi].Distribution.MaxSteps + 6L);
                    int limit = isCrimeCombatant
                        ? (int)Math.Min(Math.Max(20L, (long)board.Count), rawLimit)
                        : (int)Math.Min(20L, rawLimit);
                    var combatSet = CollectDirectedNeighborhood(board, m.CurrentLandId, limit, forbidden);
                    if (isCrimeCombatant)
                    {
                        // Astra v1.4.5 R1 #2: Partition destinations by crime-mutating combat reachability so the
                        // 256-destination cap never silently collapses a Teapot/Guard/Warden-reachable Born tile
                        // with an unreachable tile of identical skill-range signature!
                        sigSets.Add(combatSet);
                        int exactSteps = (int)Math.Min((long)board.Count, Math.Max(0L, eligibleMonsters[mi].Distribution.MaxSteps));
                        if (exactSteps > 0 && exactSteps != limit)
                            sigSets.Add(CollectDirectedNeighborhood(board, m.CurrentLandId, exactSteps, forbidden));
                    }
                    foreach (int cid in combatSet)
                    {
                        if (result.Count < 256) AddDest(cid);
                        else if (!seen.Contains(cid)) budgetExceeded = true;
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
                    bool isMinExclHero = MonsterDiceModel.IsMinExclusiveRangeSkillHero(hId, out int minExclRange);
                    int effRange = hId == MonsterDiceModel.HeroIdPinata_1040
                        ? 4
                        : (isMinExclHero ? minExclRange : GetDirectDamageBoundaryRange(hId));
                    if (effRange <= 0) continue;
                    for (int ai = 0; ai < anchors.Count; ai++)
                    {
                        int anchor = anchors[ai];
                        if (hId == MonsterDiceModel.HeroIdCollectorBear_1073 ||
                            hId == MonsterDiceModel.HeroIdJellyDuelist_1077)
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
                            if (isMinExclHero)
                            {
                                var beyondSet = new HashSet<int>();
                                var q = new Queue<(int Tile, int Dist)>();
                                var vis = new HashSet<int> { anchor };
                                q.Enqueue((anchor, 0));
                                while (q.Count > 0)
                                {
                                    var (cur, d) = q.Dequeue();
                                    if (d > minExclRange) beyondSet.Add(cur);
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

                // V13-R1-H8 + R3 (R2-H2 / R2-M7) + v1.4.5: When ANY unplaced min-exclusive caster (Jelly 1022 >5,
                // Trendy Mage 1076 >6) or unplaced Crane (1045) with Nancy exists on a >256-node board, build reverse
                // adjacency once and factor shared predecessor hubs so sparse/hub 1,025+ node boards stay exact!
                List<int> unplacedMinExclRanges = null;
                bool hasUnplacedCraneWithNancy = false;
                for (int ui = 0; ui < unplacedCasters.Count; ui++)
                {
                    int uhid = unplacedCasters[ui].HeroId;
                    if (MonsterDiceModel.IsMinExclusiveRangeSkillHero(uhid, out int uMinExcl))
                    {
                        unplacedMinExclRanges ??= new List<int>(2);
                        if (!unplacedMinExclRanges.Contains(uMinExcl)) unplacedMinExclRanges.Add(uMinExcl);
                    }
                    if (selfHasNancy && uhid == MonsterDiceModel.HeroIdCrane_1045) hasUnplacedCraneWithNancy = true;
                }
                if (unplacedMinExclRanges != null && unplacedMinExclRanges.Count > 1) unplacedMinExclRanges.Sort();
                if ((unplacedMinExclRanges != null && unplacedMinExclRanges.Count > 0) || hasUnplacedCraneWithNancy)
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

                    if (unplacedMinExclRanges != null && unplacedMinExclRanges.Count > 0)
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
                        var tmRevFields = new ShortestPathField[tmAnchors.Count];
                        for (int ai = 0; ai < tmAnchors.Count; ai++)
                            tmRevFields[ai] = board.ComputeShortestPathsTo(tmAnchors[ai]);
                        // R2-H3: Enumerate ALL jointly feasible teammate placement masks (including mixed
                        // Born_i + Curr_j combinations where Crane teleports one teammate while another stays!).
                        var checkMasks = new List<uint>(32);
                        var checkMaskDedup = new HashSet<uint>();
                        void AddCheckMask(uint msk) { if (checkMaskDedup.Add(msk)) checkMasks.Add(msk); }
                        AddCheckMask(0u); // any origin at finite dist > minExcl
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

                        var hitAnchorMask = new Dictionary<int, uint>(allActive.Count);
                        var foundMask = new bool[checkMasks.Count];
                        var beyondHubCache = new Dictionary<CanonicalPredKey, (byte[] Counts, int[] FirstWitness)>(16);
                        for (int ri = 0; ri < unplacedMinExclRanges.Count && !budgetExceeded; ri++)
                        {
                            int minExcl = unplacedMinExclRanges[ri];
                            hitAnchorMask.Clear();
                            for (int ai = 0; ai < tmAnchors.Count; ai++)
                            {
                                uint bit = 1u << ai;
                                var rf = tmRevFields[ai];
                                for (int ni = 0; ni < allActive.Count; ni++)
                                {
                                    int u = allActive[ni];
                                    int d = rf.GetDistance(u);
                                    if (d > minExcl && d < int.MaxValue)
                                    {
                                        hitAnchorMask.TryGetValue(u, out uint curM);
                                        hitAnchorMask[u] = curM | bit;
                                    }
                                }
                            }

                            var beyondMaskSets = new HashSet<int>[checkMasks.Count];
                            for (int ci = 0; ci < checkMasks.Count; ci++) beyondMaskSets[ci] = new HashSet<int>();
                            beyondHubCache.Clear();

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
                                // for every u != targetB. Record up to 2 witness origins with dist_multi(u, S) >= minExcl once per S!
                                if (predKeyByNode.TryGetValue(targetB, out var pk) &&
                                    predSetUseCount.TryGetValue(pk, out int pUse) && pUse >= 2)
                                {
                                    if (!beyondHubCache.TryGetValue(pk, out var hubRes))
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
                                            if (d >= minExcl)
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
                                        beyondHubCache[pk] = hubRes;
                                    }
                                    for (int ci = 0; ci < checkMasks.Count; ci++)
                                    {
                                        if (hubRes.Counts[ci] >= 2 || (hubRes.Counts[ci] == 1 && hubRes.FirstWitness[ci] != targetB))
                                            beyondMaskSets[ci].Add(targetB);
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
                                    if (d > minExcl)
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
                                    if (foundMask[ci]) beyondMaskSets[ci].Add(targetB);
                                }
                            }
                            for (int ci = 0; ci < checkMasks.Count; ci++)
                                sigSets.Add(beyondMaskSets[ci]);
                        }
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
                case MonsterDiceModel.HeroIdTrendyMage_1076: return MonsterDiceModel.ShadowMissileMinExclusiveRange;
                case MonsterDiceModel.HeroIdDreamAzusa_1026: return MonsterDiceModel.DreamDiscardRange;
                case MonsterDiceModel.HeroIdLoudmouth_1031: return MonsterDiceModel.LoudmouthRange;
                case MonsterDiceModel.HeroIdPinata_1040: return 4;
                case MonsterDiceModel.HeroIdCrane_1045: return MonsterDiceModel.CraneTeleportRange;
                case MonsterDiceModel.HeroIdGawuKid_1071: return MonsterDiceModel.GawuRange;
                case MonsterDiceModel.HeroIdToyDino_1072: return MonsterDiceModel.ToyDinoRange;
                case MonsterDiceModel.HeroIdCollectorBear_1073: return MonsterDiceModel.CollectorBearRange;
                case MonsterDiceModel.HeroIdJellyDuelist_1077: return MonsterDiceModel.DuelMissileRange;
                case MonsterDiceModel.HeroIdJellyArchmage_1078: return MonsterDiceModel.TierMagicMinExclusiveRange;
                case MonsterDiceModel.HeroIdActingDean_1019: return MonsterDiceModel.CriticalCounterMinExclusiveRange;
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
            int difficulty,
            IReadOnlyDictionary<int, TileStopFlags> tileStops = null,
            IReadOnlyDictionary<int, int> tileBrewHealTotals = null,
            IReadOnlyDictionary<int, int> tileLandTypes = null,
            int? overrideBrewHeal = null,
            bool suppressLandTypeEffects = false)
        {
            if (rawSelf == null || !rawSelf.HasHp || rawSelf.Hp <= 0 || players == null || players.Count < 2 || orderedStates == null)
                return false;
            int brewHeal = overrideBrewHeal.HasValue
                ? Math.Max(0, overrideBrewHeal.Value)
                : LandingDirectDamageSimulator.ResolveStackedBrewHeal(
                    rawSelf, candidateSpec.LandId, candidateSpec.Kind, tileStops, tileBrewHealTotals);
            int ordLandHeal = 0;
            if (!suppressLandTypeEffects &&
                ((tileLandTypes != null && tileLandTypes.TryGetValue(candidateSpec.LandId, out int lt) &&
                  (lt == LandingEvaluationContext.LandTypeHeal || lt == LandingEvaluationContext.LandTypeFillingStation || lt == LandingEvaluationContext.LandTypeBorn)) ||
                 candidateSpec.Kind == LandingCandidateKind.OptionalFillingStation ||
                 candidateSpec.Kind == LandingCandidateKind.OptionalOwnBorn))
            {
                ordLandHeal = LandingEvaluationContext.OrdinaryLandingHealAmount;
            }
            long actorMaxHp = rawSelf.MaxHp > 0
                ? Math.Min((long)rawSelf.MaxHp, (long)rawSelf.Hp + brewHeal + ordLandHeal)
                : ((long)rawSelf.Hp + brewHeal + ordLandHeal);

            // Conservatively upper-bound damage any earlier monster [0..pirateIdx-1] could inflict on a rival.
            // Even when earlier combat or skill damage is unbounded, initially living rivals still retain HP >= 1.
            long baseSkillBudget = 0L;
            long earlierCastCount = 0L;
            bool unboundedEarlierDmg = false;
            for (int k = 0; k < pirateIdx && k < orderedStates.Length; k++)
            {
                var m = orderedStates[k];
                if (m == null || m.IsDormantSleeping) continue;
                if (m.InitiatesMovementCombat &&
                    MonsterDiceModel.CanInitiateMovementCombat(m.HeroId, m.IsNormalAggressive, m.IsThief, m.DiceMode))
                {
                    unboundedEarlierDmg = true;
                    break;
                }
                if (!MonsterDiceModel.HasModeledDirectDamageAbility(m.HeroId)) continue;
                if (LandingDirectDamageSimulator.ResolveDirectDamageCastCertainty(m, difficulty) == SkillCastCertainty.WillNotCast)
                    continue;
                long maxSingle = 0L;
                switch (m.HeroId)
                {
                    case MonsterDiceModel.HeroIdCrane_1045: maxSingle = MonsterDiceModel.CraneTeleportDamage; break;
                    case MonsterDiceModel.HeroIdPirateBoss_1004: maxSingle = MonsterDiceModel.PirateShotDamage; break;
                    case MonsterDiceModel.HeroIdHalberd_1010: maxSingle = MonsterDiceModel.HalberdDamage; break;
                    case MonsterDiceModel.HeroIdFirecracker_1016:
                        if (!m.HasLiveAttack) { unboundedEarlierDmg = true; break; }
                        maxSingle = Math.Max(0, m.LiveAttack);
                        break;
                    case MonsterDiceModel.HeroIdJellyMage_1022: maxSingle = MonsterDiceModel.JellyMissileDamage; break;
                    case MonsterDiceModel.HeroIdTrendyMage_1076: maxSingle = MonsterDiceModel.ShadowMissileBaseDamage; break;
                    case MonsterDiceModel.HeroIdDreamAzusa_1026: maxSingle = MonsterDiceModel.DreamDiscardDamage; break;
                    case MonsterDiceModel.HeroIdLoudmouth_1031: maxSingle = MonsterDiceModel.LoudmouthDamage; break;
                    case MonsterDiceModel.HeroIdOmen_1038:
                    case MonsterDiceModel.HeroIdChaos_1039: maxSingle = MonsterDiceModel.HomunculusDrainDamage; break;
                    case MonsterDiceModel.HeroIdPinata_1040: maxSingle = 4L * MonsterDiceModel.PinataPassDamage; break;
                    case MonsterDiceModel.HeroIdGawuKid_1071: maxSingle = MonsterDiceModel.GawuDamage; break;
                    case MonsterDiceModel.HeroIdToyDino_1072: maxSingle = MonsterDiceModel.ToyDinoDamage; break;
                    case MonsterDiceModel.HeroIdCollectorBear_1073: maxSingle = MonsterDiceModel.CollectorBearDamage; break;
                    case MonsterDiceModel.HeroIdJellyDuelist_1077: maxSingle = MonsterDiceModel.DuelMissileDamage; break;
                    case MonsterDiceModel.HeroIdActingDean_1019: maxSingle = MonsterDiceModel.CriticalCounterDamage; break;
                    case MonsterDiceModel.HeroIdJellyArchmage_1078:
                        maxSingle = MonsterDiceModel.TierMagicSummonDamage + MonsterDiceModel.TierMagicLightningDamage + MonsterDiceModel.TierMagicExileDamage;
                        break;
                    default: unboundedEarlierDmg = true; maxSingle = 0L; break;
                }
                if (unboundedEarlierDmg) break;
                baseSkillBudget = (baseSkillBudget > long.MaxValue - maxSingle) ? long.MaxValue : (baseSkillBudget + maxSingle);
                long castsHere = m.HeroId == MonsterDiceModel.HeroIdPinata_1040 ? 4L :
                    m.HeroId == MonsterDiceModel.HeroIdJellyArchmage_1078 ? 3L : 1L;
                earlierCastCount = (earlierCastCount > long.MaxValue - castsHere) ? long.MaxValue : (earlierCastCount + castsHere);
            }

            for (int pi = 0; pi < players.Count; pi++)
            {
                var r = players[pi];
                if (r == null || r.PlayerId == rawSelf.PlayerId) continue;
                if (!r.IsAlive || (r.HasHp && r.Hp <= 0) || r.IsConfirmedAbsent || r.IsPresenceQuarantined || !r.IsSkillTargetable) continue;
                long rivalMinHp = 1L;
                if (!unboundedEarlierDmg && r.HasHp && r.HasCompleteBuffInventory)
                {
                    long perHitExtra = (r.SkillDamageVulnStacks > 0 ? (long)r.SkillDamageVulnStacks : (r.HasSkillDamageVuln ? 1L : 0L)) +
                                       (r.HasTrueCulpritMark ? 2L : 0L) + (r.MarkNum > 0 ? 1L : 0L);
                    long totalEarlierDmg;
                    if (earlierCastCount > 0L && perHitExtra > 0L &&
                        (earlierCastCount > long.MaxValue / perHitExtra || earlierCastCount * perHitExtra > long.MaxValue - baseSkillBudget))
                    {
                        totalEarlierDmg = long.MaxValue;
                    }
                    else
                    {
                        totalEarlierDmg = baseSkillBudget + earlierCastCount * perHitExtra;
                    }
                    long rawRivalMin = (long)r.Hp > totalEarlierDmg ? ((long)r.Hp - totalEarlierDmg) : 0L;
                    // Initially living players are assumed to survive the monster round with HP >= 1.
                    rivalMinHp = rawRivalMin >= 1L ? rawRivalMin : 1L;
                }
                if (rivalMinHp > actorMaxHp || (rivalMinHp == actorMaxHp && r.Slot < rawSelf.Slot))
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
            IReadOnlyList<int> knownBornTiles = null,
            IReadOnlyDictionary<int, TileStopFlags> tileStops = null,
            IReadOnlyDictionary<int, int> tileBrewHealTotals = null,
            IReadOnlyDictionary<int, int> tileLandTypes = null,
            bool isDifficultyMerge = false,
            string mergeUnresolvedNote = null,
            bool preserveActorKnownBorn = false,
            int? overrideBrewHeal = null,
            bool suppressLandTypeEffects = false)
        {
            string defaultMergeNote = !string.IsNullOrEmpty(mergeUnresolvedNote)
                ? mergeUnresolvedNote
                : (isDifficultyMerge ? "难度待确认" : "传送落点待确认");
            double maxAnyProb = 0.0;
            double minAnyProb = 1.0;
            bool anyPosSupport = false;
            bool allMinPosSupport = true;
            bool allExactCertain = true;
            bool anyBaselineExactCertain = false;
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
            var bestEntryByMonster = new Dictionary<(long MonsterId, int SourceIdx, int Rank, string Name, string ActionLabel, int Occ), LandingMonsterThreatEntry>();
            var entryPresentCount = new Dictionary<(long MonsterId, int SourceIdx, int Rank, string Name, string ActionLabel, int Occ), int>();
            var minEntryProbByMonster = new Dictionary<(long MonsterId, int SourceIdx, int Rank, string Name, string ActionLabel, int Occ), double>();
            var minEntryLogByMonster = new Dictionary<(long MonsterId, int SourceIdx, int Rank, string Name, string ActionLabel, int Occ), double>();
            var minEntryPosByMonster = new Dictionary<(long MonsterId, int SourceIdx, int Rank, string Name, string ActionLabel, int Occ), bool>();
            var minEntryExactByMonster = new Dictionary<(long MonsterId, int SourceIdx, int Rank, string Name, string ActionLabel, int Occ), bool>();
            var bestCondByMonster = new Dictionary<(long MonsterId, int SourceIdx, int Rank, string Name, string ActionLabel, int Occ), LandingConditionalThreatEntry>();
            var bestCondEvalByMonster = new Dictionary<(long MonsterId, int SourceIdx, int Rank, string Name, string ActionLabel, int Occ), LandingMonsterThreatEntry>();

            int n = summaries.Count;
            bool allWillTp = n > 0;
            bool allCraneLethalCertain = n > 0;
            bool anyWillTp = false;
            bool anyTpUnc = false;
            bool allPortalLanding = n > 0;
            bool allExactPortalCraneProb = n > 0;
            double minPortalCraneProb = 1.0;
            double maxPortalCraneProb = 0.0;
            int minDestCraneEntries = int.MaxValue;
            int maxDestCraneEntries = 0;
            double minDestExpected = n > 0 ? double.PositiveInfinity : 0.0;
            double maxDestExpected = 0.0;
            for (int i = 0; i < n; i++)
            {
                var s = summaries[i];
                if (!s.IsPortalLanding) allPortalLanding = false;
                if (s.CraneTeleportProbability >= 0.0)
                {
                    if (s.CraneTeleportProbability < minPortalCraneProb) minPortalCraneProb = s.CraneTeleportProbability;
                    if (s.CraneTeleportProbability > maxPortalCraneProb) maxPortalCraneProb = s.CraneTeleportProbability;
                }
                else
                {
                    allExactPortalCraneProb = false;
                }
                double dExpMin = s.ExpectedAttackCountMin;
                double dExpMax = s.ExpectedAttackCount;
                if (dExpMin < minDestExpected) minDestExpected = dExpMin;
                if (dExpMax > maxDestExpected) maxDestExpected = dExpMax;
                if (s.AnyAttackProbability > maxAnyProb) maxAnyProb = s.AnyAttackProbability;
                if (s.MinAnyAttackProbability < minAnyProb) minAnyProb = s.MinAnyAttackProbability;
                if (s.HasAnyPositiveSupport) anyPosSupport = true;
                allMinPosSupport = allMinPosSupport && s.MinAnyAttackHasPositiveSupport;
                allExactCertain = allExactCertain && s.IsAnyAttackExactCertain;
                if (s.BaselineAnyAttackIsExactCertain) anyBaselineExactCertain = true;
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

                var entryOccCounts = new Dictionary<(long, int, int, string, string), int>(s.Entries.Count);
                for (int ei = 0; ei < s.Entries.Count; ei++)
                {
                    var e = s.Entries[ei];
                    var baseKey = (e.MonsterId, e.SourceMonsterIndex, e.ActionOrderRank, e.MonsterName ?? string.Empty, e.CustomActionLabel ?? string.Empty);
                    entryOccCounts.TryGetValue(baseKey, out int occ);
                    entryOccCounts[baseKey] = occ + 1;
                    var eKey = (baseKey.Item1, baseKey.Item2, baseKey.Item3, baseKey.Item4, baseKey.Item5, occ);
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

                var condOccCounts = new Dictionary<(long, int, int, string, string), int>(s.ConditionalThreats.Count);
                for (int ci = 0; ci < s.ConditionalThreats.Count; ci++)
                {
                    var c = s.ConditionalThreats[ci];
                    var baseKey = (c.MonsterId, c.SourceMonsterIndex, c.ActionOrderRank, c.MonsterName ?? string.Empty, string.Empty);
                    condOccCounts.TryGetValue(baseKey, out int occ);
                    condOccCounts[baseKey] = occ + 1;
                    var cKey = (baseKey.Item1, baseKey.Item2, baseKey.Item3, baseKey.Item4, baseKey.Item5, occ);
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
                    unresolvedStateNote: !presentInAll && string.IsNullOrEmpty(best.UnresolvedStateNote)
                        ? defaultMergeNote
                        : best.UnresolvedStateNote,
                    skillProvenanceNote: best.SkillProvenanceNote,
                    evaluatesAfterCraneTeleport: best.EvaluatesAfterCraneTeleport)
                {
                    SourceMonsterIndex = best.SourceMonsterIndex,
                    CustomActionLabel = best.CustomActionLabel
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
            long mergedDdMinLong = 0L;
            bool hasMergedDdMin = false;
            int mergedDdMax = 0;
            bool mergedAnyDd = false;
            bool mergedCertainDd = true;
            bool mergedUncertainDd = false;
            bool mergedDdLethalRisk = false;
            bool mergedDdLethalCertain = true;
            long mergedCraneMinDmgLong = long.MaxValue;
            int mergedCraneMaxDmg = 0;
            bool anyCraneDmgSample = false;
            bool anyReachableUnplacedCombatant = false;
            bool anyOtherUnresolvedThreats = false;
            List<string> mergedUnplacedNames = null;

            // V13-R1-M7 + Re-review #4 (#3): Key merged direct-damage entries by stable occurrence and normalize
            // GawuKid variant SkillIds (107111 vs 0 across difficulties) so one monster never duplicates!
            var mergedDdAccum = new Dictionary<(long MonsterId, int HeroId, int SkillId, int OccurrenceOrdinal), (
                LandingDirectDamageEntry Template,
                int ResolvedSkillId,
                int MinDmg,
                long MinDmgLong,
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
                bool AllTpCertain,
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
                long sDdMinLong = s.EffectiveTotalDirectDamageMinLong;
                if (!hasMergedDdMin || sDdMinLong < mergedDdMinLong)
                {
                    mergedDdMinLong = sDdMinLong;
                    hasMergedDdMin = true;
                }
                if (s.TotalDirectDamageMax > mergedDdMax) mergedDdMax = s.TotalDirectDamageMax;
                if (s.HasAnyDirectDamage) mergedAnyDd = true;
                mergedCertainDd = mergedCertainDd && s.HasCertainDirectDamage;
                if (s.HasUncertainDirectDamage) mergedUncertainDd = true;
                if (s.DirectDamageLethalRisk) mergedDdLethalRisk = true;
                mergedDdLethalCertain = mergedDdLethalCertain && s.DirectDamageLethalCertain;

                // R3-M2: Use exact joint per-history Crane damage bounds carried on each summary rather than
                // summing mutually exclusive per-entry maxima across multiple Cranes!
                bool destHasCrane = s.CraneJointMaxDamage >= 0;
                long destCraneMinLong = destHasCrane ? s.EffectiveCraneJointMinDamageLong : 0L;
                int destCraneMax = destHasCrane ? s.CraneJointMaxDamage : 0;
                var unkeyedOrdinals = new Dictionary<(int HeroId, int SkillId), int>(4);
                for (int di = 0; di < s.DirectDamageEntries.Count; di++)
                {
                    var dde = s.DirectDamageEntries[di];
                    if (!destHasCrane && dde.HeroId == MonsterDiceModel.HeroIdCrane_1045)
                    {
                        destHasCrane = true;
                        destCraneMinLong += dde.MinDamageLong;
                        destCraneMax += dde.MaxDamage;
                    }
                    int keySkillId = dde.HeroId == MonsterDiceModel.HeroIdGawuKid_1071 ? 0 : dde.SkillId;
                    int occOrd;
                    if (dde.SourceMonsterIndex >= 0)
                    {
                        occOrd = dde.SourceMonsterIndex;
                    }
                    else if (dde.MonsterId <= 0)
                    {
                        var uk = (dde.HeroId, keySkillId);
                        unkeyedOrdinals.TryGetValue(uk, out occOrd);
                        unkeyedOrdinals[uk] = occOrd + 1;
                        occOrd = -1000 - occOrd;
                    }
                    else
                    {
                        occOrd = -1;
                    }
                    var ddKey = (dde.MonsterId, dde.HeroId, keySkillId, occOrd);
                    if (!mergedDdAccum.TryGetValue(ddKey, out var acc))
                    {
                        mergedDdAccum[ddKey] = (
                            dde,
                            dde.SkillId,
                            dde.MinDamage,
                            dde.MinDamageLong,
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
                            dde.TeleportsToBornCertain,
                            1);
                    }
                    else
                    {
                        int nextSkillId = acc.ResolvedSkillId == dde.SkillId ? acc.ResolvedSkillId : 0;
                        int nextMin = Math.Min(acc.MinDmg, dde.MinDamage);
                        long nextMinLong = Math.Min(acc.MinDmgLong, dde.MinDamageLong);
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
                            nextSkillId,
                            nextMin,
                            nextMinLong,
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
                            acc.AllTpCertain && dde.TeleportsToBornCertain,
                            acc.Count + 1);
                    }
                }
                if (destHasCrane)
                {
                    anyCraneDmgSample = true;
                    if (destCraneMinLong < mergedCraneMinDmgLong) mergedCraneMinDmgLong = destCraneMinLong;
                    if (destCraneMax > mergedCraneMaxDmg) mergedCraneMaxDmg = destCraneMax;
                }
            }
            if (!hasMergedDdMin) mergedDdMinLong = 0L;

            var mergedDdEntries = new List<LandingDirectDamageEntry>(mergedDdAccum.Count);
            foreach (var kv in mergedDdAccum)
            {
                var acc = kv.Value;
                bool inAll = acc.Count == n;
                // Re-review #10 (Low #4): Entry MinDamage is per-hit damage when hit; misses contribute 0 to
                // HitProbabilityMin and TotalDirectDamageMin without turning "2伤 (可能)" into "0~2伤 (可能)"!
                int finalMin = acc.MinDmg;
                int finalMax = acc.MaxDmg;
                double finalMinProb = inAll ? acc.MinProb : 0.0;
                double finalMaxProb = acc.MaxProb;
                // Re-review #4 + #9 (#4): Differing hit-probability bounds across worlds stay uncertain, while
                // identical exact hit probabilities remain exact even if damage varies!
                bool finalUnc = acc.AnyUncertain || !inAll || finalMin != finalMax || Math.Abs(finalMaxProb - finalMinProb) > 1e-12;
                bool finalExactProb = inAll && acc.AllExactProb && Math.Abs(finalMaxProb - finalMinProb) <= 1e-12;
                bool finalCertain = inAll && acc.AllCertain && !finalUnc;
                bool isImpactful = finalMax > 0 || acc.AnyUnresolvedUpper || acc.TeleportsToBorn || acc.AppliesAttention;
                if (isImpactful && finalUnc) mergedUncertainDd = true;
                int finalDist = acc.MinDist == int.MaxValue ? -1 : acc.MinDist;
                string note = !inAll && string.IsNullOrEmpty(acc.Template.ConditionNote)
                    ? defaultMergeNote
                    : acc.Template.ConditionNote;
                mergedDdEntries.Add(new LandingDirectDamageEntry(
                    acc.Template.MonsterId, acc.Template.MonsterName, acc.Template.HeroId, acc.ResolvedSkillId,
                    acc.Template.ActionOrderRank, finalDist, finalMin, finalMax,
                    finalMaxProb, finalMinProb, finalMaxProb, finalExactProb, acc.AnyUnresolvedUpper,
                    isCertain: finalCertain, isUncertain: finalUnc,
                    isPassThrough: acc.IsPassThrough, appliesAttentionMark: acc.AppliesAttention,
                    isUnconditionalLowHpGawu: acc.IsUncondGawu, teleportsToBorn: acc.TeleportsToBorn,
                    conditionNote: note)
                {
                    SourceMonsterIndex = acc.Template.SourceMonsterIndex,
                    MinDamageLong = acc.MinDmgLong,
                    TeleportsToBornCertain = inAll && acc.AllTpCertain
                });
            }
            mergedDdEntries.Sort((a, b) => a.ActionOrderRank.CompareTo(b.ActionOrderRank));

            // R2-M7 + R3 (Astra Section 4 Invariant #3): Preserve exact CraneTeleportLethalCertain and
            // DirectDamageLethalCertain across all exact partitions (<= 256 nodes and hub-factored exact >256-node
            // partitions); when a genuine dense >256-node board exhausts the reverse-BFS budget, sample unanimity
            // cannot prove either KO certainty, so suppress BOTH certainty flags and widen conservatively!
            bool effCraneLethalCertain = !bornSignatureBudgetExceeded && allCraneLethalCertain;
            if (!bornSignatureBudgetExceeded && mergedAnyDd && mergedDdMinLong > 0L)
            {
                mergedCertainDd = true;
            }

            if (bornSignatureBudgetExceeded)
            {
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
                        if (cm == null) continue;
                        bool isCraneTp = cm.HeroId == MonsterDiceModel.HeroIdCrane_1045 &&
                            LandingThreatSkillSimulator.ResolveCraneCastCertainty(cm, difficulty) != SkillCastCertainty.WillNotCast;
                        bool isArchmageTp = cm.HeroId == MonsterDiceModel.HeroIdJellyArchmage_1078 &&
                            !(cm.HasHp && cm.Hp <= 0) &&
                            !(cm.ActiveSkillCooldownKnown && cm.ActiveSkillCooldownRemaining > 0) &&
                            (cm.EnhancedMagic1078Stacks >= MonsterDiceModel.TierMagicExileMinStacks || !cm.HasCompleteBuffInventory);
                        if (isCraneTp || isArchmageTp)
                        {
                            firstCraneIdx = ci;
                            break;
                        }
                    }
                }

                // R3 Recheck #3: On genuine dense-graph overflow, an unsampled Born destination could cross Nancy's
                // >2 threshold (reducing each post-Crane ranged/Crane strike by 1 ONCE, never double-subtracting
                // strikes that were already evaluated at distance > 2 on a sampled Born tile).
                if (rawSelf != null && (rawSelf.HasNancyFirewallBuff || rawSelf.HasNancyPvePassiveBuff))
                {
                    int ResolveFirstCraneIndexInSample(LandingTileThreatSummary sample)
                    {
                        int minCraneIdx = int.MaxValue;
                        var entries = sample.DirectDamageEntries;
                        for (int ei = 0; ei < entries.Count; ei++)
                        {
                            var se = entries[ei];
                            if (se.HeroId == MonsterDiceModel.HeroIdCrane_1045 && se.SourceMonsterIndex >= 0 && se.SourceMonsterIndex < minCraneIdx)
                                minCraneIdx = se.SourceMonsterIndex;
                        }
                        return minCraneIdx;
                    }

                    bool IsNancyOverflowReducible(LandingDirectDamageEntry entry, int sampleFirstCraneIdx) =>
                        entry.SourceMonsterIndex >= sampleFirstCraneIdx &&
                        entry.HeroId > 0 &&
                        entry.HeroId != LandingEvaluationContext.HeroIdBloodLossTile &&
                        entry.HeroId != MonsterDiceModel.HeroIdPinata_1040 &&
                        entry.HeroId != MonsterDiceModel.HeroIdToyDino_1072;

                    int ResolveSampleDamageDistance(int sampleIdx, LandingDirectDamageEntry se)
                    {
                        if (orderedStates != null && se.SourceMonsterIndex >= 0 && se.SourceMonsterIndex < orderedStates.Length &&
                            candidateBorns != null && sampleIdx < candidateBorns.Count && board != null)
                        {
                            var cm = orderedStates[se.SourceMonsterIndex];
                            int sampleBorn = candidateBorns[sampleIdx];
                            if (cm != null && cm.CurrentLandId >= 0 && board.Contains(cm.CurrentLandId) &&
                                sampleBorn >= 0 && board.Contains(sampleBorn))
                            {
                                int pd = LandingThreatSkillSimulator.DirectedDistance(board, cm.CurrentLandId, sampleBorn);
                                return pd < int.MaxValue ? pd : -1;
                            }
                            return -1;
                        }
                        return se.DistanceSteps;
                    }

                    long SoftenNearEntryMinDamageLong(LandingDirectDamageEntry se)
                    {
                        return se.MinDamageLong > 0L ? (se.MinDamageLong - 1L) : 0L;
                    }

                    long SaturatingAddLongLocal(long a, long b)
                    {
                        if (b <= 0L) return a;
                        return a > long.MaxValue - b ? long.MaxValue : a + b;
                    }

                    void ForEachAtomicLeaf(LandingTileThreatSummary root, Action<LandingTileThreatSummary> visit)
                    {
                        var work = new List<LandingTileThreatSummary>(8) { root };
                        while (work.Count > 0)
                        {
                            int last = work.Count - 1;
                            var cur = work[last];
                            work.RemoveAt(last);
                            var children = cur.PortalExitSummaries;
                            if (children != null && children.Count > 0)
                            {
                                for (int ci = children.Count - 1; ci >= 0; ci--)
                                    work.Add(children[ci]);
                            }
                            else
                            {
                                visit(cur);
                            }
                        }
                    }

                    for (int di = 0; di < mergedDdEntries.Count; di++)
                    {
                        var de = mergedDdEntries[di];
                        if (!IsNancyOverflowReducible(de, firstCraneIdx) || de.MinDamageLong <= 0L)
                            continue;
                        // Compute the softened minimum PER ATOMIC LEAF (difficulty / HP world / portal exit) in 64-bit
                        // long, reducing only strikes at or after that leaf's own first hitting Crane whose distance <= 2.
                        long softenedEntryMinLong = de.MinDamageLong;
                        for (int si = 0; si < n; si++)
                        {
                            int sampleIdx = si;
                            ForEachAtomicLeaf(summaries[si], sub =>
                            {
                                if (!sub.WillBeTeleportedByCrane && !sub.CraneTeleportUncertain)
                                    return;
                                int subFirstCraneIdx = ResolveFirstCraneIndexInSample(sub);
                                if (subFirstCraneIdx == int.MaxValue) return;
                                var sEntries = sub.DirectDamageEntries;
                                for (int ei = 0; ei < sEntries.Count; ei++)
                                {
                                    var se = sEntries[ei];
                                    if (se.MonsterId == de.MonsterId &&
                                        se.SourceMonsterIndex == de.SourceMonsterIndex &&
                                        se.HeroId == de.HeroId &&
                                        se.MinDamageLong > 0L &&
                                        IsNancyOverflowReducible(se, subFirstCraneIdx))
                                    {
                                        int evalDist = ResolveSampleDamageDistance(sampleIdx, se);
                                        long sampleSoftMinLong = (evalDist >= 0 && evalDist <= MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange)
                                            ? SoftenNearEntryMinDamageLong(se)
                                            : se.MinDamageLong;
                                        if (sampleSoftMinLong < softenedEntryMinLong)
                                            softenedEntryMinLong = sampleSoftMinLong;
                                    }
                                }
                            });
                        }
                        int softenedEntryMin = softenedEntryMinLong > int.MaxValue ? int.MaxValue : (int)softenedEntryMinLong;
                        if (softenedEntryMin >= de.MinDamage)
                        {
                            if (softenedEntryMinLong < de.MinDamageLong) de.MinDamageLong = softenedEntryMinLong;
                            continue;
                        }

                        mergedDdEntries[di] = new LandingDirectDamageEntry(
                            de.MonsterId, de.MonsterName, de.HeroId, de.SkillId,
                            de.ActionOrderRank, de.DistanceSteps, softenedEntryMin, de.MaxDamage,
                            de.HitProbability, de.HitProbabilityMin, de.HitProbabilityMax, false,
                            de.HasUnresolvedUpperBound,
                            isCertain: false, isUncertain: true,
                            isPassThrough: de.IsPassThrough, appliesAttentionMark: de.AppliesAttentionMark,
                            isUnconditionalLowHpGawu: de.IsUnconditionalLowHpGawu, teleportsToBorn: de.TeleportsToBorn,
                            conditionNote: string.IsNullOrEmpty(de.ConditionNote) ? "传送落点待确认" : de.ConditionNote)
                        {
                            SourceMonsterIndex = de.SourceMonsterIndex,
                            MinDamageLong = softenedEntryMinLong,
                            TeleportsToBornCertain = de.TeleportsToBornCertain
                        };
                    }

                    // Per-atomic-leaf 64-bit Nancy floor: traverse grouped children (difficulty / HP world / portal exit)
                    // without any flat-list cap, accumulate in unclamped 64-bit long, and clamp to int.MaxValue at output.
                    for (int si = 0; si < n; si++)
                    {
                        int sampleIdx = si;
                        ForEachAtomicLeaf(summaries[si], sub =>
                        {
                            if (!sub.WillBeTeleportedByCrane && !sub.CraneTeleportUncertain)
                                return;
                            int subFirstCraneIdx = ResolveFirstCraneIndexInSample(sub);
                            if (subFirstCraneIdx == int.MaxValue) return;
                            long guarMinSumLong = 0L;
                            long softGuarMinSumLong = 0L;
                            long guarCraneMinSumLong = 0L;
                            long softGuarCraneMinSumLong = 0L;
                            long nearOptDropInSample = 0L;
                            long nearCraneOptDropInSample = 0L;
                            var sEntries = sub.DirectDamageEntries;
                            for (int ei = 0; ei < sEntries.Count; ei++)
                            {
                                var se = sEntries[ei];
                                if (se.MinDamageLong <= 0L) continue;
                                bool isGuarHit = se.HitProbabilityMin >= 1.0 - 1e-12;
                                bool isCraneEntry = se.HeroId == MonsterDiceModel.HeroIdCrane_1045;
                                bool isNearReducible = false;
                                if (IsNancyOverflowReducible(se, subFirstCraneIdx))
                                {
                                    int evalDist = ResolveSampleDamageDistance(sampleIdx, se);
                                    isNearReducible = evalDist >= 0 && evalDist <= MonsterDiceModel.NancyFirewallDamageReductionMinExclusiveRange;
                                }
                                if (isGuarHit)
                                {
                                    long baseMin = se.MinDamageLong;
                                    long softMin = isNearReducible ? SoftenNearEntryMinDamageLong(se) : baseMin;
                                    guarMinSumLong = SaturatingAddLongLocal(guarMinSumLong, baseMin);
                                    softGuarMinSumLong = SaturatingAddLongLocal(softGuarMinSumLong, softMin);
                                    if (isCraneEntry)
                                    {
                                        guarCraneMinSumLong = SaturatingAddLongLocal(guarCraneMinSumLong, baseMin);
                                        softGuarCraneMinSumLong = SaturatingAddLongLocal(softGuarCraneMinSumLong, softMin);
                                    }
                                }
                                else if (isNearReducible)
                                {
                                    long drop = se.MinDamageLong - SoftenNearEntryMinDamageLong(se);
                                    if (drop > 0L)
                                    {
                                        nearOptDropInSample = SaturatingAddLongLocal(nearOptDropInSample, drop);
                                        if (isCraneEntry) nearCraneOptDropInSample = SaturatingAddLongLocal(nearCraneOptDropInSample, drop);
                                    }
                                }
                            }
                            long subTotalMinLong = sub.EffectiveTotalDirectDamageMinLong;
                            long optBudgetInMin = subTotalMinLong > guarMinSumLong
                                ? (subTotalMinLong - guarMinSumLong)
                                : 0L;
                            long optAfterNancy = optBudgetInMin - Math.Min(nearOptDropInSample, optBudgetInMin);
                            long softenedTotalLong = SaturatingAddLongLocal(softGuarMinSumLong, optAfterNancy);
                            if (softenedTotalLong < mergedDdMinLong)
                                mergedDdMinLong = softenedTotalLong;

                            if (anyCraneDmgSample && sub.CraneJointMinDamage >= 0)
                            {
                                long subCraneMinLong = sub.EffectiveCraneJointMinDamageLong;
                                long optCraneBudget = subCraneMinLong > guarCraneMinSumLong
                                    ? (subCraneMinLong - guarCraneMinSumLong)
                                    : 0L;
                                long optCraneAfterNancy = optCraneBudget - Math.Min(nearCraneOptDropInSample, optCraneBudget);
                                long softenedCraneLong = SaturatingAddLongLocal(softGuarCraneMinSumLong, optCraneAfterNancy);
                                if (softenedCraneLong < mergedCraneMinDmgLong)
                                    mergedCraneMinDmgLong = softenedCraneLong;
                            }
                        });
                    }
                }

                // R2-H2 + R3 Recheck #2 + R5-L2: On genuine unfactorable dense-graph overflow, widen conservatively across
                // post-Crane castable direct-damage casters while applying cheap exact impossibility proofs (pre-Crane order,
                // graph diameter <= 5 for unplaced Jelly, known-Born range, and guaranteed higher-HP global Pirate rival)!
                if (orderedStates != null && (rawSelf == null || rawSelf.IsSkillTargetable))
                {
                    long observedVulnStacks = rawSelf != null
                        ? Math.Max(rawSelf.HasSkillDamageVuln ? 1L : 0L, rawSelf.SkillDamageVulnStacks > 0 ? (long)rawSelf.SkillDamageVulnStacks : 0L)
                        : 0L;
                    bool completeBuffs = rawSelf != null && rawSelf.HasCompleteBuffInventory;
                    // Mirror MonsterDiceModel.GetFeasibleSkillDamageBounds unobserved vulnerability modeling (up to +1 or >=2 stacks).
                    long vulnBonus = !completeBuffs
                        ? Math.Max(observedVulnStacks >= int.MaxValue ? (long)int.MaxValue : observedVulnStacks + 1L, 2L)
                        : observedVulnStacks;
                    if (rawSelf != null && rawSelf.MarkNum > 0) vulnBonus++;
                    long trueCulpritBonus = (rawSelf == null || rawSelf.HasTrueCulpritMark || !completeBuffs) ? 2L : 0L;
                    bool anyWidened = false;
                    Dictionary<int, bool> boardHasPairBeyondMinCache = null;
                    int earlier1069CombatCount = 0;
                    int earlierCrimeGainUpper = 0;

                    for (int oi = 0; oi < orderedStates.Length; oi++)
                    {
                        var om = orderedStates[oi];
                        if (om == null) continue;
                        if (!om.IsDormantSleeping && !(om.HasHp && om.Hp <= 0))
                        {
                            if (om.HeroId == MonsterDiceModel.HeroIdLibraryWarden_1067 &&
                                (!om.RequiresCrimeTarget || !om.HasCompleteBuffInventory) &&
                                earlierCrimeGainUpper < int.MaxValue)
                            {
                                earlierCrimeGainUpper++;
                            }
                            if (om.InitiatesMovementCombat && om.DiceMode != MonsterDiceMode.ImmovableZero)
                            {
                                if (om.HeroId == MonsterDiceModel.HeroIdSinTeapot_1069 &&
                                    earlier1069CombatCount < int.MaxValue)
                                {
                                    earlier1069CombatCount++;
                                }
                            }
                        }
                        if (oi < firstCraneIdx) continue;
                        if (om.HeroId == MonsterDiceModel.HeroIdCrane_1045 ||
                            !MonsterDiceModel.HasModeledDirectDamageAbility(om.HeroId))
                            continue;
                        if (LandingDirectDamageSimulator.ResolveDirectDamageCastCertainty(om, difficulty) == SkillCastCertainty.WillNotCast)
                            continue;

                        bool omPlaced = om.CurrentLandId >= 0 && board.Contains(om.CurrentLandId);
                        if (MonsterDiceModel.IsMinExclusiveRangeSkillHero(om.HeroId, out int omMinExcl))
                        {
                            if (omPlaced)
                            {
                                bool anyBeyond = false;
                                var jq = new Queue<(int Tile, int Dist)>();
                                var jv = new HashSet<int> { om.CurrentLandId };
                                jq.Enqueue((om.CurrentLandId, 0));
                                while (jq.Count > 0)
                                {
                                    var (cur, d) = jq.Dequeue();
                                    if (d > omMinExcl) { anyBeyond = true; break; }
                                    var jn = board.GetValidNeighbors(cur);
                                    for (int k = 0; k < jn.Count; k++)
                                        if (jv.Add(jn[k])) jq.Enqueue((jn[k], d + 1));
                                }
                                if (!anyBeyond) continue;
                            }
                            else
                            {
                                boardHasPairBeyondMinCache ??= new Dictionary<int, bool>(2);
                                if (!boardHasPairBeyondMinCache.TryGetValue(omMinExcl, out bool hasPair))
                                {
                                    hasPair = BoardHasAnyPairAtDirectedDistanceGreaterThan(board, omMinExcl);
                                    boardHasPairBeyondMinCache[omMinExcl] = hasPair;
                                }
                                if (!hasPair) continue;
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

                        if (om.HeroId == MonsterDiceModel.HeroIdPirateBoss_1004)
                        {
                            int? pirateOverrideHeal = overrideBrewHeal;
                            bool pirateSuppressLand = suppressLandTypeEffects;
                            if (!pirateOverrideHeal.HasValue)
                            {
                                int maxSampleHeal = -1;
                                for (int si = 0; si < n; si++)
                                {
                                    if (summaries[si].EffectiveActorMaxLandingHeal.HasValue &&
                                        summaries[si].EffectiveActorMaxLandingHeal.Value > maxSampleHeal)
                                        maxSampleHeal = summaries[si].EffectiveActorMaxLandingHeal.Value;
                                }
                                if (maxSampleHeal >= 0)
                                {
                                    pirateOverrideHeal = maxSampleHeal;
                                    pirateSuppressLand = true;
                                }
                                else if (allPortalLanding)
                                {
                                    pirateSuppressLand = true;
                                }
                            }
                            if (HasGuaranteedHigherHpRivalForGlobalPirate(
                                orderedStates, oi, rawSelf, candidateSpec, players, difficulty,
                                tileStops, tileBrewHealTotals, tileLandTypes,
                                pirateOverrideHeal, pirateSuppressLand))
                                continue;
                        }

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
                        int? explicitMinWhenHit = null;
                        bool unresolvedUpper = false;
                        int maxHits = 1;
                        long explicitTotalCasterMaxLong = -1L;
                        bool overflowArchmageExile = false;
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
                            case MonsterDiceModel.HeroIdTrendyMage_1076:
                            {
                                int baseMin1076;
                                if (rawSelf != null && rawSelf.HasCrimeNum)
                                {
                                    int c0 = Math.Max(0, rawSelf.CrimeNum);
                                    int cMin = c0 > earlier1069CombatCount ? (c0 - earlier1069CombatCount) : 0;
                                    int cMax = (!rawSelf.HasRawCrimeNum || !rawSelf.HasCompleteBuffInventory)
                                        ? int.MaxValue
                                        : (c0 > int.MaxValue - earlierCrimeGainUpper ? int.MaxValue : c0 + earlierCrimeGainUpper);
                                    baseMax = MonsterDiceModel.GetTrendyMageBaseDamage(cMin);
                                    baseMin1076 = MonsterDiceModel.GetTrendyMageBaseDamage(cMax);
                                }
                                else
                                {
                                    baseMax = MonsterDiceModel.ShadowMissileBaseDamage;
                                    baseMin1076 = MonsterDiceModel.ShadowMissileMinBaseDamage;
                                }
                                if (rawSelf != null)
                                {
                                    bool hasUncondMinus = rawSelf.HasSkillDamageMinusOne &&
                                        !rawSelf.HasWhetstoneBuff && !rawSelf.HasWhetstoneActiveBuff && !rawSelf.HasNancyFirewallBuff;
                                    int extraFlat = rawSelf.SkillDamageExtraFlatReduction > 0 ? rawSelf.SkillDamageExtraFlatReduction : 0;
                                    if (rawSelf.HasPartner306ReduceBuff && extraFlat < int.MaxValue) extraFlat++;
                                    if (rawSelf.HasSkillDamageMinusOneConditional && !rawSelf.HasWhetstoneBuff && !rawSelf.HasNancyFirewallBuff && extraFlat < int.MaxValue) extraFlat++;
                                    int vStacks = rawSelf.SkillDamageVulnStacks > 0 ? rawSelf.SkillDamageVulnStacks : (rawSelf.HasSkillDamageVuln ? 1 : 0);
                                    MonsterDiceModel.GetFeasibleSkillDamageBounds(
                                        baseDamage: baseMin1076,
                                        hasCompleteBuffInventory: rawSelf.HasCompleteBuffInventory,
                                        hasActiveShield1071101: rawSelf.HasSkillDamageInvuln,
                                        hasMapMinusTwo8000001: rawSelf.HasMapDamageMinusTwo,
                                        hasUnconditionalMinusOne: hasUncondMinus,
                                        hasWhetstone50082: rawSelf.HasWhetstoneBuff,
                                        hasWhetstoneActive5008202: rawSelf.HasWhetstoneActiveBuff,
                                        preHpMin: 1,
                                        preHpMax: rawSelf.HasHp ? Math.Max(1, rawSelf.Hp) : 0,
                                        maxHp: rawSelf.MaxHp,
                                        hasNancyFirewall1201202: rawSelf.HasNancyFirewallBuff,
                                        hasNancyPassive1201301: rawSelf.HasNancyPvePassiveBuff,
                                        distanceSteps: MonsterDiceModel.ShadowMissileMinExclusiveRange + 1,
                                        hasVulnPlusOne2000801: rawSelf.HasSkillDamageVuln,
                                        hasTrueCulpritPlusTwo10671302: rawSelf.HasTrueCulpritMark,
                                        allowUnobservedTrueCulprit: true,
                                        allowUnobservedMapMinusTwo: true,
                                        extraFlatReductionMin: extraFlat,
                                        extraFlatReductionMax: extraFlat,
                                        vulnPlusOneStacks: vStacks,
                                        out int minHit1076,
                                        out _, out _, hasMarkNumVulnerability: rawSelf.MarkNum > 0);
                                    explicitMinWhenHit = minHit1076;
                                }
                                else
                                {
                                    explicitMinWhenHit = 0;
                                }
                                break;
                            }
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
                            case MonsterDiceModel.HeroIdJellyDuelist_1077: baseMax = MonsterDiceModel.DuelMissileDamage; break;
                            case MonsterDiceModel.HeroIdActingDean_1019:
                                baseMax = MonsterDiceModel.CriticalCounterDamage;
                                skillId = MonsterDiceModel.SkillIdCriticalCounter_101912;
                                break;
                            case MonsterDiceModel.HeroIdJellyArchmage_1078:
                            {
                                long perHitBonus = (long)vulnBonus + trueCulpritBonus;
                                bool canTier2 = !om.HasCompleteBuffInventory || om.EnhancedMagic1078Stacks >= MonsterDiceModel.TierMagicLightningMinStacks;
                                bool canTier3 = !om.HasCompleteBuffInventory || om.EnhancedMagic1078Stacks >= MonsterDiceModel.TierMagicExileMinStacks;
                                overflowArchmageExile = canTier3;
                                long total1078 = (long)MonsterDiceModel.TierMagicSummonDamage + perHitBonus;
                                if (canTier2) total1078 += (long)MonsterDiceModel.TierMagicLightningDamage + perHitBonus;
                                if (canTier3) total1078 += (long)MonsterDiceModel.TierMagicExileDamage + perHitBonus;
                                baseMax = MonsterDiceModel.TierMagicSummonDamage;
                                explicitTotalCasterMaxLong = total1078;
                                break;
                            }
                            default: continue;
                        }

                        long totalCasterMaxLong;
                        if (explicitTotalCasterMaxLong >= 0L)
                        {
                            totalCasterMaxLong = explicitTotalCasterMaxLong;
                        }
                        else
                        {
                            long perHitLong = baseMax > 0 ? ((long)baseMax + vulnBonus + trueCulpritBonus) : 0L;
                            if (perHitLong > int.MaxValue) perHitLong = int.MaxValue;
                            totalCasterMaxLong = (long)maxHits * perHitLong;
                        }
                        int totalCasterMax = totalCasterMaxLong > int.MaxValue ? int.MaxValue : (int)totalCasterMaxLong;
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
                            bool growUpper = totalCasterMax > ex.MaxDamage || (unresolvedUpper && !ex.HasUnresolvedUpperBound);
                            bool dropLower = explicitMinWhenHit.HasValue && explicitMinWhenHit.Value < ex.MinDamage;
                            bool addExile = overflowArchmageExile && !ex.TeleportsToBorn;
                            if (growUpper || dropLower || addExile)
                            {
                                int newMin = explicitMinWhenHit.HasValue
                                    ? Math.Min(ex.MinDamage, explicitMinWhenHit.Value)
                                    : 0;
                                if (newMin < ex.MinDamage)
                                {
                                    long delta = (long)ex.MinDamage - newMin;
                                    mergedDdMinLong = mergedDdMinLong > delta ? (mergedDdMinLong - delta) : 0L;
                                }
                                mergedDdEntries[existingIdx] = new LandingDirectDamageEntry(
                                    ex.MonsterId, ex.MonsterName, ex.HeroId, ex.SkillId,
                                    ex.ActionOrderRank, ex.DistanceSteps, newMin, Math.Max(ex.MaxDamage, totalCasterMax),
                                    1.0, 0.0, 1.0, false,
                                    ex.HasUnresolvedUpperBound || unresolvedUpper,
                                    isCertain: false, isUncertain: true,
                                    isPassThrough: ex.IsPassThrough, appliesAttentionMark: ex.AppliesAttentionMark,
                                    isUnconditionalLowHpGawu: ex.IsUnconditionalLowHpGawu,
                                    teleportsToBorn: ex.TeleportsToBorn || overflowArchmageExile,
                                    conditionNote: string.IsNullOrEmpty(ex.ConditionNote) ? "传送落点待确认" : ex.ConditionNote)
                                {
                                    SourceMonsterIndex = ex.SourceMonsterIndex,
                                    MinDamageLong = Math.Min(ex.MinDamageLong, (long)newMin),
                                    TeleportsToBornCertain = false
                                };
                                mergedUncertainDd = true;
                                mergedCertainDd = false;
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
                                teleportsToBorn: overflowArchmageExile,
                                conditionNote: "传送落点待确认")
                            {
                                SourceMonsterIndex = oi,
                                TeleportsToBornCertain = false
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
                        long sumEntryMaxLong = 0L;
                        bool anyUnresUpper = false;
                        for (int di = 0; di < mergedDdEntries.Count; di++)
                        {
                            sumEntryMaxLong += Math.Max(0, mergedDdEntries[di].MaxDamage);
                            if (sumEntryMaxLong > int.MaxValue) sumEntryMaxLong = int.MaxValue;
                            if (mergedDdEntries[di].HasUnresolvedUpperBound) anyUnresUpper = true;
                        }
                        int sumEntryMax = (int)sumEntryMaxLong;
                        if (sumEntryMax > mergedDdMax) mergedDdMax = sumEntryMax;
                        if (sumEntryMax > 0 || anyUnresUpper) mergedAnyDd = true;
                    }
                }
            }
            int mergedDdMin = mergedDdMinLong > int.MaxValue ? int.MaxValue : (int)mergedDdMinLong;
            int minDmg = anyCraneDmgSample ? (mergedCraneMinDmgLong > int.MaxValue ? int.MaxValue : (int)mergedCraneMinDmgLong) : 0;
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

            double mergedPortalCraneProb = allPortalLanding && allExactPortalCraneProb && Math.Abs(maxPortalCraneProb - minPortalCraneProb) <= 1e-12
                ? maxPortalCraneProb
                : -1.0;
            bool mergedActorHasBorn = (isDifficultyMerge || preserveActorKnownBorn) && rawSelf != null && rawSelf.BornLandId >= 0 && board != null && board.Contains(rawSelf.BornLandId);
            string craneNote = BuildCraneTeleportNote(
                willTp, tpUncertain, anyLethalRisk, effCraneLethalCertain,
                resolvedMergedCraneCaster, actorHasBorn: mergedActorHasBorn,
                minDmgPerStrike: minDmg, maxDmgPerStrike: maxDmg,
                hasPositionUncertainty: anyPosUnc || (allPortalLanding && !willTp && anyPossibleTp),
                hasCastGateUncertainty: anyCastUnc || (isDifficultyMerge && !willTp && anyPossibleTp),
                exactProbability: mergedPortalCraneProb);

            int? combinedEffectiveMaxLandingHeal = null;
            for (int si = 0; si < n; si++)
            {
                if (summaries[si].EffectiveActorMaxLandingHeal.HasValue &&
                    (!combinedEffectiveMaxLandingHeal.HasValue ||
                     summaries[si].EffectiveActorMaxLandingHeal.Value > combinedEffectiveMaxLandingHeal.Value))
                {
                    combinedEffectiveMaxLandingHeal = summaries[si].EffectiveActorMaxLandingHeal.Value;
                }
            }
            if (!combinedEffectiveMaxLandingHeal.HasValue && overrideBrewHeal.HasValue)
                combinedEffectiveMaxLandingHeal = Math.Max(0, overrideBrewHeal.Value);

            IReadOnlyList<LandingTileThreatSummary> combinedAtomicLeaves = null;
            if (!bornSignatureBudgetExceeded && n > 0)
            {
                if (n == 1)
                {
                    combinedAtomicLeaves = summaries[0].PortalExitSummaries;
                }
                else
                {
                    var childSnap = new LandingTileThreatSummary[n];
                    for (int si = 0; si < n; si++) childSnap[si] = summaries[si];
                    combinedAtomicLeaves = childSnap;
                }
            }

            bool mergedHasUnresolved = anyUnresolved || bornSignatureBudgetExceeded;
            var forcedCombat = MergeForcedCombat(summaries, bornSignatureBudgetExceeded);
            qualNote = ForcedCombatNote(forcedCombat, qualNote);
            var combined = new LandingTileThreatSummary(
                candidateSpec.LandId,
                mergedEntries,
                mergedConds,
                maxAnyProb,
                anyPosSupport,
                // R6-L1: Preserve exact combined 100.00% certainty when EVERY feasible Born destination guarantees an attack!
                allExactCertain,
                hasEarlierStackedDefender: false,
                hasUnresolvedThreats: mergedHasUnresolved,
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
                TotalDirectDamageMinLong = mergedDdMinLong,
                CraneJointMinDamageLong = anyCraneDmgSample ? (long?)mergedCraneMinDmgLong : null,
                CraneJointCasterLabel = resolvedMergedCraneCaster,
                HasReachableUnplacedCombatant = anyReachableUnplacedCombatant,
                ReachableUnplacedCombatantLabel = mergedUnplacedNames != null && mergedUnplacedNames.Count > 0 ? string.Join("、", mergedUnplacedNames) : string.Empty,
                HasOtherUnresolvedThreats = anyOtherUnresolvedThreats || mergedHasUnresolved && !anyReachableUnplacedCombatant,
                IsPortalLanding = allPortalLanding,
                CraneTeleportProbability = mergedPortalCraneProb,
                EffectiveActorMaxLandingHeal = combinedEffectiveMaxLandingHeal,
                PortalExitSummaries = combinedAtomicLeaves,
                ActorExileCertain = !bornSignatureBudgetExceeded && AllBranchesExileActor(summaries),
                ForcedCombat = forcedCombat,
                ExpectedAttackCountMinOverride = n > 0 && !double.IsInfinity(minDestExpected) ? minDestExpected : 0.0,
                ExpectedAttackCountMaxOverride = maxDestExpected
            };
            return WithFormattedCard(combined, maxDisplayEntries);
        }

        private static LandingTileThreatSummary ReprojectSummaryToCandidate(
            LandingTileThreatSummary s,
            LandingCandidateSpec candidateSpec,
            string extraNote,
            bool forceUnresolved,
            int maxDisplayEntries,
            bool isPortalLanding = false)
        {
            if (s == null) return null;
            string note = ForcedCombatNote(s.ForcedCombat, string.IsNullOrEmpty(extraNote) ? s.QualificationNote : extraNote);
            bool unres = forceUnresolved || s.HasUnresolvedThreats;
            var copy = new LandingTileThreatSummary(
                candidateSpec.LandId,
                s.Entries,
                Array.Empty<LandingConditionalThreatEntry>(),
                s.AnyAttackProbability,
                s.HasAnyPositiveSupport,
                s.IsAnyAttackExactCertain,
                hasEarlierStackedDefender: false,
                hasUnresolvedThreats: unres,
                isConditionalOnCurrentStatus: !string.IsNullOrEmpty(note),
                qualificationNote: note,
                formattedCardText: string.Empty,
                hasEarlierCombatReduction: false,
                fullCardText: null,
                minAnyAttackProbability: s.MinAnyAttackProbability,
                minAnyAttackHasPositiveSupport: s.MinAnyAttackHasPositiveSupport,
                baselineAnyAttackIsExactCertain: s.BaselineAnyAttackIsExactCertain,
                candidateKind: candidateSpec.Kind,
                isTeammateActor: s.IsTeammateActor,
                actorDisplayLabel: s.ActorDisplayLabel,
                willBeTeleportedByCrane: s.WillBeTeleportedByCrane,
                craneTeleportUncertain: s.CraneTeleportUncertain,
                craneTeleportLethalRisk: s.CraneTeleportLethalRisk,
                craneTeleportNote: s.CraneTeleportNote,
                craneTeleportLethalCertain: s.CraneTeleportLethalCertain,
                directDamageEntries: s.DirectDamageEntries,
                totalDirectDamageMin: s.TotalDirectDamageMin,
                totalDirectDamageMax: s.TotalDirectDamageMax,
                hasAnyDirectDamage: s.HasAnyDirectDamage,
                hasCertainDirectDamage: s.HasCertainDirectDamage,
                hasUncertainDirectDamage: s.HasUncertainDirectDamage,
                directDamageLethalRisk: s.DirectDamageLethalRisk,
                directDamageLethalCertain: s.DirectDamageLethalCertain)
            {
                CraneJointMinDamage = s.CraneJointMinDamage,
                CraneJointMaxDamage = s.CraneJointMaxDamage,
                TotalDirectDamageMinLong = s.TotalDirectDamageMinLong,
                CraneJointMinDamageLong = s.CraneJointMinDamageLong,
                CraneJointCasterLabel = s.CraneJointCasterLabel,
                HasReachableUnplacedCombatant = false,
                ReachableUnplacedCombatantLabel = string.Empty,
                HasOtherUnresolvedThreats = unres,
                IsPortalLanding = s.IsPortalLanding || isPortalLanding,
                CraneTeleportProbability = s.CraneTeleportProbability,
                EffectiveActorMaxLandingHeal = s.EffectiveActorMaxLandingHeal,
                PortalExitSummaries = s.PortalExitSummaries,
                ActorExileCertain = s.ActorExileCertain,
                ForcedCombat = s.ForcedCombat,
                ExpectedAttackCountMinOverride = s.ExpectedAttackCountMinOverride,
                ExpectedAttackCountMaxOverride = s.ExpectedAttackCountMaxOverride
            };
            return WithFormattedCard(copy, maxDisplayEntries);
        }

        private static LandingTileThreatSummary CombinePortalDestinationSummaries(
            List<LandingTileThreatSummary> summaries,
            LandingCandidateSpec candidateSpec,
            List<int> portalDestinations,
            int maxDisplayEntries,
            bool isTeammateActor,
            string actorDisplayLabel,
            bool actorHasBorn)
        {
            int n = summaries.Count;
            double invN = n > 0 ? (1.0 / n) : 0.0;

            double sumAnyProb = 0.0;
            double sumMinAnyProb = 0.0;
            bool anyMinPosSupport = false;
            double sumExpMin = 0.0, sumExpMax = 0.0;
            bool anyExpBoundsDiffer = false;
            bool anyPosSupport = false, allExactCertain = n > 0, allBaselineExactCertain = n > 0;
            bool anyUnresolved = false;
            bool allWillTp = n > 0, anyWillTp = false, anyTpUnc = false, anyCraneLethal = false, allCraneLethalCertain = n > 0;
            double craneProbSum = 0.0;
            bool craneProbExact = n > 0;
            string craneCaster = string.Empty;
            bool craneCasterMixed = false;
            bool hasCraneJointMin = false;
            long craneJointMinLong = long.MaxValue;
            int craneJointMax = -1;
            long ddMinLong = 0L;
            int ddMax = 0;
            bool hasDdMin = false;
            bool anyDd = false, anyCertainDd = false, anyUncDd = false, anyDdLethal = false, allDdLethalCertain = n > 0;
            bool allExitsCertainDd = n > 0;

            var entryTemplate = new Dictionary<(long, int, int, string, string, int), LandingMonsterThreatEntry>();
            var entryCountByKey = new Dictionary<(long, int, int, string, string, int), int>();
            var entryProbSum = new Dictionary<(long, int, int, string, string, int), double>();
            var entryMinProbSum = new Dictionary<(long, int, int, string, string, int), double>();
            var entryMinPosAny = new Dictionary<(long, int, int, string, string, int), bool>();
            var entryMinAllExact = new Dictionary<(long, int, int, string, string, int), bool>();
            var entryAllExact = new Dictionary<(long, int, int, string, string, int), bool>();
            var entryAllBaselineExact = new Dictionary<(long, int, int, string, string, int), bool>();
            var entryDistStats = new Dictionary<(long, int, int, string, string, int), Dictionary<int, (double PathMass, double HitMass, bool AnyPos, bool AllExact, int Count)>>();
            var ddAccum = new Dictionary<(int, int, long, int, string), (LandingDirectDamageEntry T, int ResolvedSkillId, int MinD, long MinDLong, int MaxD, double SumMinP, double SumMaxP, bool AllExact, bool AnyUnresU, int MinDist, bool AllCert, bool AnyUnc, bool Pass, bool Attn, bool Uncond, bool Tp, bool AllTpCert, int Cnt)>();

            for (int i = 0; i < n; i++)
            {
                var s = summaries[i];
                sumAnyProb += s.AnyAttackProbability;
                sumMinAnyProb += s.MinAnyAttackProbability;
                if (s.MinAnyAttackHasPositiveSupport) anyMinPosSupport = true;
                sumExpMin += s.ExpectedAttackCountMin;
                sumExpMax += s.ExpectedAttackCount;
                if (s.ExpectedAttackCountMinOverride.HasValue || s.ExpectedAttackCountMaxOverride.HasValue ||
                    (s.ExpectedAttackCount - s.ExpectedAttackCountMin > 1e-12))
                    anyExpBoundsDiffer = true;
                if (s.HasAnyPositiveSupport) anyPosSupport = true;
                if (s.HasUnresolvedThreats) anyUnresolved = true;
                allExactCertain &= s.IsAnyAttackExactCertain;
                allBaselineExactCertain &= (s.IsAnyAttackExactCertain || s.BaselineAnyAttackIsExactCertain);

                if (s.WillBeTeleportedByCrane)
                {
                    anyWillTp = true;
                    craneProbSum += s.CraneTeleportProbability >= 0.0 ? s.CraneTeleportProbability : 1.0;
                }
                else
                {
                    allWillTp = false;
                    if (s.CraneTeleportUncertain)
                    {
                        anyTpUnc = true;
                        if (s.CraneTeleportProbability >= 0.0) craneProbSum += s.CraneTeleportProbability;
                        else craneProbExact = false;
                    }
                }
                if (s.CraneTeleportLethalRisk) anyCraneLethal = true;
                if (!s.CraneTeleportLethalCertain) allCraneLethalCertain = false;
                // A05: Only exits with actual teleport support contribute to Crane caster attribution and damage bounds!
                bool exitHasCraneSupport = s.WillBeTeleportedByCrane || s.CraneTeleportUncertain;
                if (exitHasCraneSupport)
                {
                    if (!string.IsNullOrEmpty(s.CraneJointCasterLabel))
                    {
                        if (string.IsNullOrEmpty(craneCaster)) craneCaster = s.CraneJointCasterLabel;
                        else if (!string.Equals(craneCaster, s.CraneJointCasterLabel, StringComparison.Ordinal)) craneCasterMixed = true;
                    }
                    if (s.CraneJointMinDamage >= 0)
                    {
                        long sCraneMinLong = s.EffectiveCraneJointMinDamageLong;
                        if (!hasCraneJointMin || sCraneMinLong < craneJointMinLong)
                        {
                            craneJointMinLong = sCraneMinLong;
                            hasCraneJointMin = true;
                        }
                    }
                    if (s.CraneJointMaxDamage > craneJointMax) craneJointMax = s.CraneJointMaxDamage;
                }

                long sExitDdMinLong = s.EffectiveTotalDirectDamageMinLong;
                if (!hasDdMin || sExitDdMinLong < ddMinLong)
                {
                    ddMinLong = sExitDdMinLong;
                    hasDdMin = true;
                }
                if (s.TotalDirectDamageMax > ddMax) ddMax = s.TotalDirectDamageMax;
                if (s.HasAnyDirectDamage) anyDd = true;
                if (!s.HasCertainDirectDamage) allExitsCertainDd = false;
                if (s.DirectDamageLethalRisk) anyDdLethal = true;
                if (!s.DirectDamageLethalCertain) allDdLethalCertain = false;

                var eOcc = new Dictionary<(long, int, int, string, string), int>(s.Entries.Count);
                for (int ei = 0; ei < s.Entries.Count; ei++)
                {
                    var e = s.Entries[ei];
                    var bk = (e.MonsterId, e.SourceMonsterIndex, e.ActionOrderRank, e.MonsterName ?? string.Empty, e.CustomActionLabel ?? string.Empty);
                    eOcc.TryGetValue(bk, out int occ); eOcc[bk] = occ + 1;
                    var ek = (bk.Item1, bk.Item2, bk.Item3, bk.Item4, bk.Item5, occ);
                    entryCountByKey.TryGetValue(ek, out int cnt); entryCountByKey[ek] = cnt + 1;
                    if (!entryTemplate.TryGetValue(ek, out var prev) || IsStrictlyHigherOutcome(e, prev)) entryTemplate[ek] = e;
                    entryProbSum[ek] = (entryProbSum.TryGetValue(ek, out double curP) ? curP : 0.0) + e.AttackProbability;
                    entryMinProbSum[ek] = (entryMinProbSum.TryGetValue(ek, out double curMinP) ? curMinP : 0.0) + e.MinAttackProbabilityAcrossReachableStates;
                    entryMinPosAny[ek] = (entryMinPosAny.TryGetValue(ek, out bool curMinPos) ? curMinPos : false) || e.MinAcrossReachableHasPositiveSupport;
                    entryMinAllExact[ek] = (entryMinAllExact.TryGetValue(ek, out bool curMinEx) ? curMinEx : true) && e.MinAcrossReachableIsExactCertain;
                    entryAllExact[ek] = (entryAllExact.TryGetValue(ek, out bool curEx) ? curEx : true) && e.IsExactCertain;
                    entryAllBaselineExact[ek] = (entryAllBaselineExact.TryGetValue(ek, out bool curBaseEx) ? curBaseEx : true) && (e.IsExactCertain || e.BaselineIsExactCertain);
                    if (!entryDistStats.TryGetValue(ek, out var dMap))
                    {
                        dMap = new Dictionary<int, (double, double, bool, bool, int)>();
                        entryDistStats[ek] = dMap;
                    }
                    // A06: Accumulate exact per-distance path mass and hit mass across portal exits.
                    if (e.DistanceBreakdowns != null && e.DistanceBreakdowns.Count > 0)
                    {
                        for (int bdi = 0; bdi < e.DistanceBreakdowns.Count; bdi++)
                        {
                            var bd = e.DistanceBreakdowns[bdi];
                            if (!dMap.TryGetValue(bd.DistanceSteps, out var curSt))
                                dMap[bd.DistanceSteps] = (bd.PathProbability, bd.AttackProbability, bd.HasPositiveSupport, bd.IsExactCertain, 1);
                            else
                                dMap[bd.DistanceSteps] = (curSt.PathMass + bd.PathProbability, curSt.HitMass + bd.AttackProbability,
                                    curSt.AnyPos || bd.HasPositiveSupport, curSt.AllExact && bd.IsExactCertain, curSt.Count + 1);
                        }
                    }
                    else if (e.DistanceSteps >= 0)
                    {
                        if (!dMap.TryGetValue(e.DistanceSteps, out var curSt))
                            dMap[e.DistanceSteps] = (e.PathProbability, e.AttackProbability, e.HasPositiveSupport, e.IsExactCertain, 1);
                        else
                            dMap[e.DistanceSteps] = (curSt.PathMass + e.PathProbability, curSt.HitMass + e.AttackProbability,
                                curSt.AnyPos || e.HasPositiveSupport, curSt.AllExact && e.IsExactCertain, curSt.Count + 1);
                    }
                }
                for (int di = 0; di < s.DirectDamageEntries.Count; di++)
                {
                    var dde = s.DirectDamageEntries[di];
                    int keySkillId = dde.HeroId == MonsterDiceModel.HeroIdGawuKid_1071 ? 0 : dde.SkillId;
                    var dk = (dde.SourceMonsterIndex, dde.HeroId, dde.MonsterId, keySkillId, dde.MonsterName ?? string.Empty);
                    // Re-review #6: Accumulate lower and upper direct-damage hit probabilities separately across portal exits!
                    double addMinP = dde.HasExactHitProbability ? dde.HitProbability : (dde.IsCertain ? 1.0 : dde.HitProbabilityMin);
                    double addMaxP = dde.HasExactHitProbability ? dde.HitProbability : (dde.IsCertain ? 1.0 : dde.HitProbabilityMax);
                    bool dExact = dde.HasExactHitProbability || dde.IsCertain;
                    if (!ddAccum.TryGetValue(dk, out var a))
                    {
                        ddAccum[dk] = (dde, dde.SkillId, dde.MinDamage, dde.MinDamageLong, dde.MaxDamage, addMinP, addMaxP, dExact, dde.HasUnresolvedUpperBound,
                            dde.DistanceSteps >= 0 ? dde.DistanceSteps : int.MaxValue,
                            dde.IsCertain, dde.IsUncertain, dde.IsPassThrough, dde.AppliesAttentionMark,
                            dde.IsUnconditionalLowHpGawu, dde.TeleportsToBorn, dde.TeleportsToBornCertain, 1);
                    }
                    else
                    {
                        int nSkill = a.ResolvedSkillId == dde.SkillId ? a.ResolvedSkillId : 0;
                        int nMin = Math.Min(a.MinD, dde.MinDamage), nMax = Math.Max(a.MaxD, dde.MaxDamage);
                        long nMinLong = Math.Min(a.MinDLong, dde.MinDamageLong);
                        var bestT = (dde.MaxDamage > a.T.MaxDamage || dde.HitProbability > a.T.HitProbability) ? dde : a.T;
                        ddAccum[dk] = (bestT, nSkill, nMin, nMinLong, nMax, a.SumMinP + addMinP, a.SumMaxP + addMaxP, a.AllExact && dExact, a.AnyUnresU || dde.HasUnresolvedUpperBound,
                            dde.DistanceSteps >= 0 ? Math.Min(a.MinDist, dde.DistanceSteps) : a.MinDist,
                            a.AllCert && dde.IsCertain, a.AnyUnc || dde.IsUncertain,
                            a.Pass || dde.IsPassThrough, a.Attn || dde.AppliesAttentionMark,
                            a.Uncond || dde.IsUnconditionalLowHpGawu, a.Tp || dde.TeleportsToBorn, a.AllTpCert && dde.TeleportsToBornCertain, a.Cnt + 1);
                    }
                }
            }
            if (!hasDdMin) ddMinLong = 0L;
            int ddMin = ddMinLong > int.MaxValue ? int.MaxValue : (int)ddMinLong;
            int craneJointMin = hasCraneJointMin ? (craneJointMinLong > int.MaxValue ? int.MaxValue : (int)craneJointMinLong) : int.MaxValue;

            double avgAnyProb = n > 0 ? Math.Max(0.0, Math.Min(1.0, sumAnyProb * invN)) : 0.0;
            double avgMinAnyProb = n > 0 ? Math.Max(0.0, Math.Min(avgAnyProb, sumMinAnyProb * invN)) : 0.0;
            if (allExactCertain) { avgAnyProb = 1.0; avgMinAnyProb = 1.0; }

            var mergedEntries = new List<LandingMonsterThreatEntry>(entryTemplate.Count);
            foreach (var kv in entryTemplate)
            {
                var e = kv.Value;
                bool inAll = entryCountByKey[kv.Key] == n;
                double avgP = Math.Max(0.0, Math.Min(1.0, entryProbSum[kv.Key] * invN));
                double avgMinP = Math.Max(0.0, Math.Min(avgP, entryMinProbSum[kv.Key] * invN));
                // Re-review #4 (#4 + #5): Derive portal certainty strictly from per-exit exact certainty flags (never >= 1-1e-12)!
                bool isExact = inAll && entryAllExact[kv.Key];
                if (isExact) { avgP = 1.0; avgMinP = 1.0; }
                double avgLog = avgP > 0.0 ? Math.Log(avgP) : double.NegativeInfinity;
                double avgMinLog = avgMinP > 0.0 ? Math.Log(avgMinP) : double.NegativeInfinity;
                bool minPos = avgMinP > 0.0 || entryMinPosAny[kv.Key];
                bool minExact = inAll && entryMinAllExact[kv.Key];
                bool baselineExact = inAll && entryAllBaselineExact[kv.Key];
                if (baselineExact) avgP = 1.0;
                var dMap = entryDistStats[kv.Key];
                var bds = new List<LandingThreatDistanceBreakdown>(dMap.Count);
                int firstDist = e.DistanceSteps;
                double totalPathProb = 0.0;
                if (dMap.Count > 0)
                {
                    var sortedDists = new List<int>(dMap.Count);
                    foreach (var dkv in dMap)
                        sortedDists.Add(dkv.Key);
                    sortedDists.Sort();
                    for (int sdi = 0; sdi < sortedDists.Count; sdi++)
                    {
                        int d = sortedDists[sdi];
                        var st = dMap[d];
                        if (bds.Count == 0) firstDist = d;
                        double dPathProb = Math.Max(0.0, Math.Min(1.0, st.PathMass * invN));
                        double dAttackProb = Math.Max(0.0, Math.Min(1.0, st.HitMass * invN));
                        double dRollProb = dPathProb > 0.0 ? Math.Max(0.0, Math.Min(1.0, dAttackProb / dPathProb)) : 0.0;
                        double dLog = dAttackProb > 0.0 ? Math.Log(dAttackProb) : double.NegativeInfinity;
                        bool dExact = st.Count == n && st.AllExact;
                        if (dExact) { dPathProb = 1.0; dRollProb = 1.0; dAttackProb = 1.0; dLog = 0.0; }
                        totalPathProb += dPathProb;
                        bds.Add(new LandingThreatDistanceBreakdown(d, dPathProb, dRollProb, dAttackProb, dLog, dAttackProb > 0.0 || st.AnyPos, dExact));
                    }
                }
                // A06: Derive parent PathProbability and RollReachProbability consistently from the merged distance rows.
                double parentPathProb = bds.Count > 0
                    ? Math.Max(0.0, Math.Min(1.0, totalPathProb))
                    : Math.Max(0.0, Math.Min(1.0, entryCountByKey[kv.Key] * invN * e.PathProbability));
                if (isExact) parentPathProb = 1.0;
                double parentRollProb = bds.Count > 0
                    ? bds[0].RollReachProbability
                    : (parentPathProb > 0.0 ? Math.Max(0.0, Math.Min(1.0, avgP / parentPathProb)) : e.RollReachProbability);
                mergedEntries.Add(new LandingMonsterThreatEntry(
                    e.MonsterId, e.MonsterName, e.ActionOrderRank, firstDist,
                    parentPathProb, parentRollProb, avgP, avgLog,
                    hasPositiveSupport: avgP > 0.0 || e.HasPositiveSupport, isExactCertain: isExact,
                    hasEarlierStackedDefender: false, e.DiceMode, e.NetMoveModifier, bds,
                    minAttackProbabilityAcrossReachableStates: avgMinP,
                    hasEarlierCombatReduction: false,
                    reductionConditionTeammatesLabel: null,
                    baselineIsExactCertain: baselineExact,
                    minAttackLogProbabilityAcrossReachableStates: avgMinLog,
                    minAcrossReachableHasPositiveSupport: minPos,
                    minAcrossReachableIsExactCertain: minExact,
                    hasUnresolvedCombatState: false,
                    unresolvedStateNote: null,
                    skillProvenanceNote: e.SkillProvenanceNote,
                    evaluatesAfterCraneTeleport: e.EvaluatesAfterCraneTeleport)
                {
                    SourceMonsterIndex = e.SourceMonsterIndex,
                    CustomActionLabel = e.CustomActionLabel
                });
            }
            mergedEntries.Sort(CompareThreatEntries);

            var mergedDd = new List<LandingDirectDamageEntry>(ddAccum.Count);
            foreach (var kv in ddAccum)
            {
                var a = kv.Value;
                bool inAll = a.Cnt == n;
                int fMin = a.MinD;
                int fMax = a.MaxD;
                double avgMinP = Math.Max(0.0, Math.Min(1.0, a.SumMinP * invN));
                double avgMaxP = Math.Max(0.0, Math.Min(1.0, a.SumMaxP * invN));
                if (avgMinP > avgMaxP) avgMinP = avgMaxP;
                // Re-review #10 (#3): Preserve exact hit probability across portal exits even when damage varies!
                bool fExact = a.AllExact && Math.Abs(avgMaxP - avgMinP) <= 1e-12;
                bool fCert = inAll && a.AllCert && !a.AnyUnc && fMin == fMax && avgMinP >= 1.0 - 1e-12;
                bool fUnc = a.AnyUnc || !fExact || fMin != fMax;
                bool fTpCert = inAll && a.AllTpCert;
                if (fCert && (fMax > 0 || a.Tp || a.Attn)) anyCertainDd = true;
                if (fUnc && (fMax > 0 || a.AnyUnresU || a.Tp || a.Attn)) anyUncDd = true;
                mergedDd.Add(new LandingDirectDamageEntry(
                    a.T.MonsterId, a.T.MonsterName, a.T.HeroId, a.ResolvedSkillId, a.T.ActionOrderRank,
                    a.MinDist == int.MaxValue ? -1 : a.MinDist, fMin, fMax, avgMaxP, avgMinP, avgMaxP, fExact,
                    a.AnyUnresU, isCertain: fCert, isUncertain: fUnc, isPassThrough: a.Pass,
                    appliesAttentionMark: a.Attn, isUnconditionalLowHpGawu: a.Uncond, teleportsToBorn: a.Tp, conditionNote: string.Empty)
                {
                    SourceMonsterIndex = a.T.SourceMonsterIndex,
                    MinDamageLong = a.MinDLong,
                    TeleportsToBornCertain = fTpCert
                });
            }
            mergedDd.Sort((a, b) => a.ActionOrderRank.CompareTo(b.ActionOrderRank));
            // Re-review #7: Aggregate guaranteed portal damage (e.g. different Loudmouths at every exit -> ddMin == 2)
            // sets HasCertainDirectDamage = true so severity ranks Medium instead of Low, while individual entries keep 50%!
            if (anyDd && (allExitsCertainDd || ddMin > 0)) anyCertainDd = true;

            // A05: Retain a single caster's name ONLY when the same contributing Crane accounts for the event across exits;
            // noncontributing Cranes (e.g. actor already KO'd at another exit) never affect attribution!
            int portalCraneCount = 0;
            string singlePortalCraneName = null;
            for (int di = 0; di < mergedDd.Count; di++)
            {
                var dde = mergedDd[di];
                if (dde.HeroId == MonsterDiceModel.HeroIdCrane_1045 &&
                    (dde.TeleportsToBorn || dde.HitProbability > 0.0 || dde.IsCertain || dde.IsUncertain))
                {
                    portalCraneCount++;
                    if (portalCraneCount == 1) singlePortalCraneName = dde.MonsterName;
                }
            }
            string resolvedPortalCraneCaster = (craneCasterMixed || portalCraneCount >= 2)
                ? "多只铜盏仙鹤"
                : (!string.IsNullOrEmpty(singlePortalCraneName) ? singlePortalCraneName : craneCaster);

            bool willTp = allWillTp;
            bool tpUnc = !allWillTp && (anyWillTp || anyTpUnc);
            double portalCraneProb = willTp ? 1.0 : (craneProbExact && (anyWillTp || anyTpUnc) ? Math.Max(0.0, Math.Min(1.0, craneProbSum * invN)) : -1.0);
            string resolvedPortalCraneNote = (willTp || tpUnc)
                ? BuildCraneTeleportNote(
                    willTp, tpUnc, anyCraneLethal, allCraneLethalCertain && willTp,
                    resolvedPortalCraneCaster, actorHasBorn: actorHasBorn,
                    minDmgPerStrike: hasCraneJointMin ? craneJointMin : 0,
                    maxDmgPerStrike: craneJointMax < 0 ? 0 : craneJointMax,
                    hasPositionUncertainty: !willTp, hasCastGateUncertainty: false,
                    exactProbability: portalCraneProb)
                : string.Empty;

            int? portalEffectiveMaxLandingHeal = null;
            var forcedCombat = MergeForcedCombat(summaries);
            var exitSnapshot = new LandingTileThreatSummary[n];
            for (int i = 0; i < n; i++)
            {
                var ex = summaries[i];
                exitSnapshot[i] = ex;
                if (ex.EffectiveActorMaxLandingHeal.HasValue &&
                    (!portalEffectiveMaxLandingHeal.HasValue || ex.EffectiveActorMaxLandingHeal.Value > portalEffectiveMaxLandingHeal.Value))
                    portalEffectiveMaxLandingHeal = ex.EffectiveActorMaxLandingHeal.Value;
            }
            var combined = new LandingTileThreatSummary(
                candidateSpec.LandId, mergedEntries, Array.Empty<LandingConditionalThreatEntry>(),
                avgAnyProb, anyPosSupport, allExactCertain, hasEarlierStackedDefender: false,
                hasUnresolvedThreats: anyUnresolved, isConditionalOnCurrentStatus: true, qualificationNote: ForcedCombatNote(forcedCombat, "传送门"),
                formattedCardText: string.Empty, hasEarlierCombatReduction: false, fullCardText: null,
                minAnyAttackProbability: avgMinAnyProb, minAnyAttackHasPositiveSupport: avgMinAnyProb > 0.0 || anyMinPosSupport,
                baselineAnyAttackIsExactCertain: allExactCertain || allBaselineExactCertain, candidateKind: candidateSpec.Kind,
                isTeammateActor: isTeammateActor, actorDisplayLabel: actorDisplayLabel,
                willBeTeleportedByCrane: willTp, craneTeleportUncertain: tpUnc,
                craneTeleportLethalRisk: anyCraneLethal, craneTeleportNote: resolvedPortalCraneNote,
                craneTeleportLethalCertain: allCraneLethalCertain && willTp,
                directDamageEntries: mergedDd, totalDirectDamageMin: ddMin, totalDirectDamageMax: ddMax,
                hasAnyDirectDamage: anyDd, hasCertainDirectDamage: anyCertainDd,
                hasUncertainDirectDamage: anyUncDd, directDamageLethalRisk: anyDdLethal,
                directDamageLethalCertain: allDdLethalCertain && anyDd)
            {
                CraneJointMinDamage = hasCraneJointMin ? craneJointMin : -1,
                CraneJointMaxDamage = craneJointMax,
                TotalDirectDamageMinLong = ddMinLong,
                CraneJointMinDamageLong = hasCraneJointMin ? (long?)craneJointMinLong : null,
                CraneJointCasterLabel = resolvedPortalCraneCaster,
                HasReachableUnplacedCombatant = false,
                ReachableUnplacedCombatantLabel = string.Empty,
                HasOtherUnresolvedThreats = anyUnresolved,
                IsPortalLanding = true,
                CraneTeleportProbability = portalCraneProb,
                EffectiveActorMaxLandingHeal = portalEffectiveMaxLandingHeal,
                PortalExitSummaries = exitSnapshot,
                ActorExileCertain = AllBranchesExileActor(summaries),
                ForcedCombat = forcedCombat,
                ExpectedAttackCountMinOverride = anyExpBoundsDiffer ? (double?)(sumExpMin * invN) : null,
                ExpectedAttackCountMaxOverride = anyExpBoundsDiffer ? (double?)(sumExpMax * invN) : null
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
            bool hasCastGateUncertainty = true,
            double exactProbability = -1.0)
        {
            if (!willTeleport && !uncertainTeleport) return string.Empty;
            string who = !string.IsNullOrEmpty(casterName) ? casterName : "铜盏仙鹤";
            string dmgPhrase;
            if (maxDmgPerStrike <= 0)
                dmgPhrase = "免伤";
            else if (minDmgPerStrike >= maxDmgPerStrike)
                dmgPhrase = maxDmgPerStrike + "伤";
            else
                dmgPhrase = minDmgPerStrike + "~" + maxDmgPerStrike + "伤";

            string probSuffix = string.Empty;
            if (exactProbability >= 0.0 && exactProbability < 1.0 - 1e-12)
            {
                probSuffix = " (" + FormatProbabilityPercent2(exactProbability, hasPositiveSupport: exactProbability > 0.0, isExactCertain: false) + ")";
            }
            else if (!willTeleport && uncertainTeleport)
            {
                probSuffix = " (可能)";
            }

            // Lethal warnings are disabled (player KO during the monster round is not modeled).
            return who + " 传送 " + dmgPhrase + probSuffix;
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
                bool isMinExcl = MonsterDiceModel.IsMinExclusiveRangeSkillHero(monster.HeroId, out int minExclRange);
                int skillRange = isMinExcl ? minExclRange : GetDirectDamageBoundaryRange(monster.HeroId);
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
                            if (isMinExcl ? (d > skillRange) : (d <= skillRange))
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
            HashSet<int> reachableBeforeMax = maxTargetStep > 1
                ? LandingThreatSkillSimulator.CollectDirectedReachableWithin(board, item.EvalState.CurrentLandId, maxTargetStep - 1)
                : null;
            void ConsiderBorn(int b)
            {
                if (!board.Contains(b)) return;
                totalFeasibleBornCount++;
                if (b == effectiveActorLandId)
                {
                    if (anyEarlierSeat) candidateInterceptBorns.Add(b);
                }
                else if (reachableBeforeMax != null && reachableBeforeMax.Contains(b))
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

        private static LandingMonsterThreatEntry WidenEntryForUnknownPositionTeammatesFallback(
            BoardGraph board,
            int monsterIdx,
            EligibleMonsterEval item,
            MonsterStepDistribution dist,
            int effectiveActorLandId,
            TrackedPlayer origSelf,
            List<TrackedPlayer> trackedTeammates,
            List<TrackedPlayer> ddTeammates,
            List<TrackedPlayer> statePlayers,
            int localPlayerIdx,
            long localPlayerId,
            SkillSimulationState postState,
            IReadOnlyList<int> knownBornTiles,
            LandingMonsterThreatEntry grouped,
            out bool loweredMinByFallback,
            out bool upperIncompleteByFallback,
            out bool fallbackTruncated,
            out bool affectedByUnknown,
            ref List<(int MonsterIdx, TrackedPlayer Teammate, int Tile)> fallbackLowerWitnesses)
        {
            loweredMinByFallback = false;
            upperIncompleteByFallback = false;
            fallbackTruncated = false;
            affectedByUnknown = false;
            if (board == null || item.EvalState == null || ddTeammates == null || ddTeammates.Count == 0 || !board.Contains(effectiveActorLandId))
                return grouped;
            if (!board.Contains(item.EvalState.CurrentLandId))
                return grouped;
            int minGraphDist = board.ComputeShortestPathsTo(effectiveActorLandId).GetDistance(item.EvalState.CurrentLandId);
            if (minGraphDist == int.MaxValue || (long)minGraphDist > dist.MaxSteps)
                return grouped;

            var baseEvalPlayers = BuildActorAlignedPlayers(statePlayers, localPlayerIdx, localPlayerId, origSelf, effectiveActorLandId);
            // Geometry alone cannot turn a crime-ineligible actor into a defender.
            var actor = baseEvalPlayers.Find(p => p != null && p.PlayerId == localPlayerId);
            if (actor == null || !actor.CanBeAttacked ||
                (item.EvalState.RequiresCrimeTarget && actor.CrimeNum <= 0 &&
                 !(item.EvalState.IsTaunted && item.EvalState.TauntTargetPlayerId == localPlayerId)))
                return grouped;
            var session = s_activeEvalSession;
            string widenCacheKey = null;
            if (session != null && ReferenceEquals(session.Board, board) && session.LocalPlayerId == localPlayerId &&
                session.TryBuildWidenKey(monsterIdx, dist.MaxSteps, effectiveActorLandId, baseEvalPlayers, ddTeammates, postState, grouped, out widenCacheKey) &&
                session.TryGetWiden(widenCacheKey, out var cachedWiden))
            {
                loweredMinByFallback = cachedWiden.LoweredMin;
                upperIncompleteByFallback = cachedWiden.UpperIncomplete;
                fallbackTruncated = cachedWiden.FallbackTruncated;
                affectedByUnknown = cachedWiden.AffectedByUnknown;
                if (cachedWiden.AddedWitnesses != null && cachedWiden.AddedWitnesses.Count > 0)
                {
                    fallbackLowerWitnesses ??= new List<(int MonsterIdx, TrackedPlayer Teammate, int Tile)>(cachedWiden.AddedWitnesses.Count);
                    for (int wi = 0; wi < cachedWiden.AddedWitnesses.Count; wi++)
                    {
                        var w = cachedWiden.AddedWitnesses[wi];
                        bool dup = false;
                        for (int ei = 0; ei < fallbackLowerWitnesses.Count; ei++)
                        {
                            if (fallbackLowerWitnesses[ei].MonsterIdx == w.MonsterIdx &&
                                fallbackLowerWitnesses[ei].Teammate.PlayerId == w.Teammate.PlayerId &&
                                fallbackLowerWitnesses[ei].Tile == w.Tile)
                            {
                                dup = true;
                                break;
                            }
                        }
                        if (!dup) fallbackLowerWitnesses.Add(w);
                    }
                }
                return cachedWiden.ResultEntry;
            }

            int trackedCount = trackedTeammates != null ? trackedTeammates.Count : 0;
            var allAffectingUnknowns = new List<(TrackedPlayer Tm, bool CanAttract, bool CanBlock, bool IsUnknownBorn, bool MissedCraneSubject)>(4);
            var eligibleUnknowns = new List<(TrackedPlayer Tm, bool CanAttract, bool CanBlock, bool IsUnknownBorn, bool MissedCraneSubject)>(4);
            var eligibleClassMembers = new List<List<TrackedPlayer>>(4);
            int totalAttractingUnknowns = 0;
            bool hasMissedCranes = postState.UnplacedTeammateMissedCraneLands != null &&
                                   postState.UnplacedTeammateMissedCraneLands.Length > 0;
            // Re-review #15 (#3): Separate unknown teammates by EVERY targeting attribute (marks, boss lock, taunt, Thief gold)
            // so marked and unmarked pursuit targets are never collapsed into one representative!
            var seenClasses = new Dictionary<(bool CanAttract, bool CanBlock, bool IsUnknownBorn, bool EarlierSeat, int TargetFlags, long ThiefGold), int>();
            for (int ti = 0; ti < ddTeammates.Count; ti++)
            {
                var tm = ddTeammates[ti];
                if (tm == null || !tm.IsAlive || tm.IsConfirmedAbsent || tm.IsPresenceQuarantined)
                    continue;
                bool isUnkBorn = false;
                if (ti < trackedCount)
                {
                    if ((postState.AliveTeammatesMask & (1UL << ti)) == 0UL) continue;
                    isUnkBorn = postState.IsTeammateTeleportDestinationUnknown(ti);
                    if (!isUnkBorn)
                    {
                        int eff = LandingThreatSkillSimulator.ResolvePlayerEffectiveLand(board, tm, tm.LandId, postState.IsTeammateTeleported(ti));
                        if (board.Contains(eff)) continue;
                    }
                }
                else if (board.Contains(tm.LandId))
                {
                    continue;
                }

                bool isTauntTarget = item.EvalState.IsTaunted && item.EvalState.TauntTargetPlayerId == tm.PlayerId;
                bool isBossTarget = IsActiveBossTarget(item.EvalState, tm.PlayerId);
                bool chasesProblemStudent = item.EvalState.ChasesProblemStudent && tm.HasProblemStudentMark;
                bool chasesMandarinDuck = item.EvalState.ChasesMandarinDuckMark && tm.HasMandarinDuckMark;
                bool crimeOk = !item.EvalState.RequiresCrimeTarget || tm.CrimeNum > 0 || isTauntTarget;
                bool canAttract = (tm.IsTargetable && crimeOk) || isBossTarget;
                bool canBlock = tm.CanBeAttacked && crimeOk;
                if (!canAttract && !canBlock) continue;
                bool missedCraneSubject = !isUnkBorn && ti < trackedCount && ti < 10 &&
                                          tm.IsSkillTargetable && hasMissedCranes;
                allAffectingUnknowns.Add((tm, canAttract, canBlock, isUnkBorn, missedCraneSubject));
                if (canAttract) totalAttractingUnknowns++;

                bool earlierSeat = origSelf != null &&
                    (tm.Slot < origSelf.Slot || (tm.Slot == origSelf.Slot && tm.PlayerId < localPlayerId));
                int targetFlags = (isTauntTarget ? 1 : 0) |
                                  (isBossTarget ? 2 : 0) |
                                  (chasesProblemStudent ? 4 : 0) |
                                  (chasesMandarinDuck ? 8 : 0) |
                                  (missedCraneSubject ? 16 : 0);
                long thiefGold = item.EvalState.IsThief ? tm.Gold : 0L;
                var clsKey = (canAttract, canBlock, isUnkBorn, earlierSeat, targetFlags, thiefGold);
                if (!seenClasses.TryGetValue(clsKey, out int clsIdx))
                {
                    clsIdx = eligibleUnknowns.Count;
                    seenClasses[clsKey] = clsIdx;
                    eligibleUnknowns.Add((tm, canAttract, canBlock, isUnkBorn, missedCraneSubject));
                    eligibleClassMembers.Add(new List<TrackedPlayer>(2) { tm });
                }
                else
                {
                    eligibleClassMembers[clsIdx].Add(tm);
                }
            }
            if (eligibleUnknowns.Count == 0) return grouped;

            const int MaxFallbackProbeTiles = 160;
            const int MaxWitnessesPerMonster = 12;
            const long MaxJointPerMonsterProbes = 256L;
            LandingMonsterThreatEntry best = grouped;
            List<(int MonsterIdx, TrackedPlayer Teammate, int Tile)> localAddedWitnesses = null;
            var monsterWitnessTilesSeen = new HashSet<int>();
            // v1.4.1 (Re-review #3 #2): Measure single-teammate witness admission against the ACTUAL unplaced
            // baseEvalPlayers outcome (O(1) cache hit), NOT against grouped's pre-lowered Crane/Born floor!
            var rawBaseEv = ComputeFirstContactCached(
                board, monsterIdx, item.EvalState, baseEvalPlayers, localPlayerId, effectiveActorLandId, dist.MaxSteps, collectEncounterGroups: false);
            var rawBaseGrouped = BuildGroupedEntry(item, rawBaseEv, dist, string.Empty, postState.IsActorTeleported, postState.IsActorTeleportDestinationUnknown, false);
            double baseMinP = rawBaseGrouped != null ? rawBaseGrouped.MinAttackProbabilityAcrossReachableStates : 0.0;
            bool baseMinPos = rawBaseGrouped != null && rawBaseGrouped.MinAcrossReachableHasPositiveSupport;
            double worstMinP = grouped != null ? grouped.MinAttackProbabilityAcrossReachableStates : 0.0;
            double worstMinLog = grouped != null ? grouped.MinAttackLogProbabilityAcrossReachableStates : double.NegativeInfinity;
            bool worstMinPos = grouped != null && grouped.MinAcrossReachableHasPositiveSupport;
            bool anyChanged = false;
            bool anyTileSearchTruncated = false;

            void RecordWitnessTile(TrackedPlayer wTm, int wTile, ref bool truncRef, ref List<(int MonsterIdx, TrackedPlayer Teammate, int Tile)> witnessList)
            {
                if (monsterWitnessTilesSeen.Contains(wTile) || monsterWitnessTilesSeen.Count < MaxWitnessesPerMonster)
                {
                    monsterWitnessTilesSeen.Add(wTile);
                    witnessList ??= new List<(int MonsterIdx, TrackedPlayer Teammate, int Tile)>(8);
                    for (int wi = 0; wi < witnessList.Count; wi++)
                    {
                        if (witnessList[wi].MonsterIdx == monsterIdx &&
                            witnessList[wi].Teammate.PlayerId == wTm.PlayerId &&
                            witnessList[wi].Tile == wTile)
                        {
                            return;
                        }
                    }
                    witnessList.Add((monsterIdx, wTm, wTile));
                    localAddedWitnesses ??= new List<(int MonsterIdx, TrackedPlayer Teammate, int Tile)>(4);
                    localAddedWitnesses.Add((monsterIdx, wTm, wTile));
                }
                else
                {
                    truncRef = true;
                }
            }

            var candTilesByClass = new List<List<int>>(eligibleUnknowns.Count);
            var classWitnessTiles = new List<List<int>>(eligibleUnknowns.Count);
            bool anyClassWitnessTruncated = false;
            for (int ui = 0; ui < eligibleUnknowns.Count; ui++)
            {
                var (repTm, canAttract, canBlock, isUnkBorn, missedCraneSubject) = eligibleUnknowns[ui];
                var candTiles = BuildFallbackCandidateTiles(
                    board, item.EvalState, repTm, canAttract, baseEvalPlayers, effectiveActorLandId, dist.MaxSteps,
                    isUnkBorn, knownBornTiles, missedCraneSubject ? postState.UnplacedTeammateMissedCraneLands : null,
                    MaxFallbackProbeTiles, out bool tileTrunc);
                candTilesByClass.Add(candTiles);
                var cwTiles = new List<int>(4);
                classWitnessTiles.Add(cwTiles);
                if (tileTrunc) anyTileSearchTruncated = true;
                if (candTiles.Count == 0) continue;
                for (int ci = 0; ci < candTiles.Count; ci++)
                {
                    int probeTile = candTiles[ci];
                    var testPlayers = ClonePlayersWithTeammateAt(baseEvalPlayers, repTm, probeTile);
                    var evT = ComputeFirstContactCached(
                        board, monsterIdx, item.EvalState, testPlayers, localPlayerId, effectiveActorLandId, dist.MaxSteps, collectEncounterGroups: false);
                    var gT = BuildGroupedEntry(item, evT, dist, string.Empty, postState.IsActorTeleported, postState.IsActorTeleportDestinationUnknown, false);
                    if (canAttract && gT != null && IsStrictlyHigherOutcome(gT, best))
                    {
                        best = gT;
                        anyChanged = true;
                    }
                    if (canBlock || canAttract)
                    {
                        double pMin = gT != null ? gT.MinAttackProbabilityAcrossReachableStates : 0.0;
                        double logMin = gT != null ? gT.MinAttackLogProbabilityAcrossReachableStates : double.NegativeInfinity;
                        bool posMin = gT != null && gT.MinAcrossReachableHasPositiveSupport;
                        if (pMin < baseMinP - 1e-12 || (!posMin && baseMinPos))
                        {
                            if (cwTiles.Count < MaxWitnessesPerMonster)
                                cwTiles.Add(probeTile);
                            else
                                anyClassWitnessTruncated = true;
                            if (!isUnkBorn)
                                RecordWitnessTile(repTm, probeTile, ref fallbackTruncated, ref fallbackLowerWitnesses);
                            if (pMin < worstMinP - 1e-12 || (!posMin && worstMinPos))
                            {
                                worstMinP = Math.Min(worstMinP, pMin);
                                worstMinLog = Math.Min(worstMinLog, logMin);
                                worstMinPos = worstMinPos && posMin;
                                loweredMinByFallback = true;
                                anyChanged = true;
                            }
                        }
                    }
                }
            }

            // v1.4.1 (Re-review #4): When >= 2 unknown teammates can affect a monster with a reachable pursuit fork
            // (and >= 1 can attract pursuit), single-teammate probes cannot certify EITHER the upper bound OR the lower bound!
            // Run an exact joint per-monster search when the active tile tuple product fits within budget (<= 256);
            // otherwise widen conservatively to proven reachability upper / 0 lower bounds and flag unresolved!
            bool hasReachableFork = totalAttractingUnknowns >= 1 &&
                                    MonsterHasReachablePursuitFork(board, item.EvalState, dist.MaxSteps);
            bool needMultiJointCheck = allAffectingUnknowns.Count >= 2 && totalAttractingUnknowns >= 1 && hasReachableFork;
            bool multiJointExhaustive = false;
            if (needMultiJointCheck && !anyTileSearchTruncated)
            {
                var perTmChoices = new List<int>[allAffectingUnknowns.Count];
                long jointProd = 1L;
                bool fits = true;
                for (int ai = 0; ai < allAffectingUnknowns.Count; ai++)
                {
                    var (tm, canAttract, _, isUnkBorn, missedCraneSubject) = allAffectingUnknowns[ai];
                    var cTiles = BuildFallbackCandidateTiles(
                        board, item.EvalState, tm, canAttract, baseEvalPlayers, effectiveActorLandId, dist.MaxSteps,
                        isUnkBorn, knownBornTiles, missedCraneSubject ? postState.UnplacedTeammateMissedCraneLands : null,
                        MaxFallbackProbeTiles, out bool tTrunc);
                    if (tTrunc) { anyTileSearchTruncated = true; fits = false; break; }
                    var choices = new List<int>(cTiles.Count + 1);
                    if (!isUnkBorn && cTiles.Count < board.Count) choices.Add(-1); // outside / inert tile
                    choices.AddRange(cTiles);
                    if (choices.Count == 0) { fits = false; break; }
                    if (jointProd > MaxJointPerMonsterProbes / choices.Count) { fits = false; break; }
                    jointProd *= choices.Count;
                    if (jointProd > MaxJointPerMonsterProbes) { fits = false; break; }
                    perTmChoices[ai] = choices;
                }

                if (fits && jointProd > 1L)
                {
                    var chosenTiles = new int[allAffectingUnknowns.Count];
                    bool localTrunc = fallbackTruncated;
                    bool localLowered = loweredMinByFallback;
                    var localWitnessesRef = fallbackLowerWitnesses;
                    void RecurseJoint(int depth, List<TrackedPlayer> curPlayers, int placedCount)
                    {
                        if (depth == allAffectingUnknowns.Count)
                        {
                            if (placedCount <= 1) return; // 0 and 1 already evaluated by baseline + single probes
                            var evJ = ComputeFirstContactCached(
                                board, monsterIdx, item.EvalState, curPlayers, localPlayerId, effectiveActorLandId, dist.MaxSteps, collectEncounterGroups: false);
                            var gJ = BuildGroupedEntry(item, evJ, dist, string.Empty, postState.IsActorTeleported, postState.IsActorTeleportDestinationUnknown, false);
                            if (gJ != null && IsStrictlyHigherOutcome(gJ, best))
                            {
                                best = gJ;
                                anyChanged = true;
                            }
                            double pMin = gJ != null ? gJ.MinAttackProbabilityAcrossReachableStates : 0.0;
                            double logMin = gJ != null ? gJ.MinAttackLogProbabilityAcrossReachableStates : double.NegativeInfinity;
                            bool posMin = gJ != null && gJ.MinAcrossReachableHasPositiveSupport;
                            if (pMin < baseMinP - 1e-12 || (!posMin && baseMinPos))
                            {
                                for (int pi = 0; pi < allAffectingUnknowns.Count; pi++)
                                {
                                    if (!allAffectingUnknowns[pi].IsUnknownBorn && chosenTiles[pi] >= 0)
                                        RecordWitnessTile(allAffectingUnknowns[pi].Tm, chosenTiles[pi], ref localTrunc, ref localWitnessesRef);
                                }
                                if (pMin < worstMinP - 1e-12 || (!posMin && worstMinPos))
                                {
                                    worstMinP = Math.Min(worstMinP, pMin);
                                    worstMinLog = Math.Min(worstMinLog, logMin);
                                    worstMinPos = worstMinPos && posMin;
                                    localLowered = true;
                                    anyChanged = true;
                                }
                            }
                            return;
                        }
                        var choices = perTmChoices[depth];
                        var tm = allAffectingUnknowns[depth].Tm;
                        for (int ci = 0; ci < choices.Count; ci++)
                        {
                            int tile = choices[ci];
                            chosenTiles[depth] = tile;
                            if (tile < 0)
                            {
                                RecurseJoint(depth + 1, curPlayers, placedCount);
                            }
                            else
                            {
                                var nextPl = ClonePlayersWithTeammateAt(curPlayers, tm, tile);
                                RecurseJoint(depth + 1, nextPl, placedCount + 1);
                            }
                        }
                    }

                    RecurseJoint(0, baseEvalPlayers, 0);
                    fallbackTruncated = localTrunc;
                    loweredMinByFallback = localLowered;
                    fallbackLowerWitnesses = localWitnessesRef;
                    multiJointExhaustive = true;
                }
            }

            // v1.4.1 (Re-review #2 #2): Even without an attracting fork (pure blockers / turn-start multi-arm split),
            // 2+ blockers can jointly reduce a single monster's floor below every single-blocker probe (e.g. 50% -> 0%)!
            bool multiBlockerLowerIncomplete = false;
            if (allAffectingUnknowns.Count >= 2 && !multiJointExhaustive && (worstMinP > 1e-12 || worstMinPos))
            {
                var blkGroups = new List<(List<TrackedPlayer> Members, List<int> Tiles)>(eligibleUnknowns.Count);
                var distinctBlkTiles = new HashSet<int>();
                int activeBlkMembers = 0;
                for (int ui = 0; ui < eligibleUnknowns.Count; ui++)
                {
                    var cwTiles = classWitnessTiles[ui];
                    if (cwTiles.Count == 0) continue;
                    var members = eligibleClassMembers[ui];
                    blkGroups.Add((members, cwTiles));
                    activeBlkMembers += members.Count;
                    for (int ci = 0; ci < cwTiles.Count; ci++) distinctBlkTiles.Add(cwTiles[ci]);
                }

                if (activeBlkMembers >= 2 && distinctBlkTiles.Count >= 2)
                {
                    const int MaxBlockerJointProbes = 64;
                    int blkProbes = 0;
                    bool blkBudgetHit = false;
                    bool localBlkLowered = loweredMinByFallback;
                    void RecurseBlockers(int gIdx, int mIdx, int startTileIdx, List<TrackedPlayer> curPlayers, int placedCount)
                    {
                        if ((worstMinP <= 1e-12 && !worstMinPos) || blkBudgetHit) return;
                        if (gIdx == blkGroups.Count)
                        {
                            if (placedCount <= 1) return;
                            if (blkProbes >= MaxBlockerJointProbes)
                            {
                                blkBudgetHit = true;
                                return;
                            }
                            blkProbes++;
                            var evB = ComputeFirstContactCached(
                                board, monsterIdx, item.EvalState, curPlayers, localPlayerId, effectiveActorLandId, dist.MaxSteps, collectEncounterGroups: false);
                            var gB = BuildGroupedEntry(item, evB, dist, string.Empty, postState.IsActorTeleported, postState.IsActorTeleportDestinationUnknown, false);
                            double pMin = gB != null ? gB.MinAttackProbabilityAcrossReachableStates : 0.0;
                            double logMin = gB != null ? gB.MinAttackLogProbabilityAcrossReachableStates : double.NegativeInfinity;
                            bool posMin = gB != null && gB.MinAcrossReachableHasPositiveSupport;
                            if (pMin < worstMinP - 1e-12 || (!posMin && worstMinPos))
                            {
                                worstMinP = Math.Min(worstMinP, pMin);
                                worstMinLog = Math.Min(worstMinLog, logMin);
                                worstMinPos = worstMinPos && posMin;
                                localBlkLowered = true;
                                anyChanged = true;
                            }
                            return;
                        }
                        var (grp, gTiles) = blkGroups[gIdx];
                        if (mIdx == grp.Count)
                        {
                            RecurseBlockers(gIdx + 1, 0, 0, curPlayers, placedCount);
                            return;
                        }
                        var tm = grp[mIdx];
                        for (int ti = startTileIdx; ti < gTiles.Count; ti++)
                        {
                            var nextPl = ClonePlayersWithTeammateAt(curPlayers, tm, gTiles[ti]);
                            RecurseBlockers(gIdx, mIdx + 1, ti, nextPl, placedCount + 1);
                            if ((worstMinP <= 1e-12 && !worstMinPos) || blkBudgetHit) return;
                        }
                    }

                    RecurseBlockers(0, 0, 0, baseEvalPlayers, 0);
                    loweredMinByFallback = localBlkLowered;
                    if ((blkBudgetHit || anyClassWitnessTruncated) && (worstMinP > 1e-12 || worstMinPos))
                        multiBlockerLowerIncomplete = true;
                }
            }

            bool incompleteUpperForMonster =
                (anyTileSearchTruncated && totalAttractingUnknowns >= 1) ||
                (needMultiJointCheck && !multiJointExhaustive);
            bool incompleteLowerForMonster =
                anyTileSearchTruncated ||
                (needMultiJointCheck && !multiJointExhaustive) ||
                multiBlockerLowerIncomplete;

            if (incompleteLowerForMonster)
            {
                fallbackTruncated = true;
                if (worstMinP > 1e-12 || worstMinPos)
                {
                    worstMinP = 0.0;
                    worstMinLog = double.NegativeInfinity;
                    worstMinPos = false;
                    loweredMinByFallback = true;
                    // Re-review #2 (#3): Relaxing an unproven positive floor to 0 due to search exhaustion
                    // MUST always propagate computational uncertainty (HasUnresolvedThreats = true)!
                    upperIncompleteByFallback = true;
                    anyChanged = true;
                }
            }

            // Re-review #2 (#1): Do NOT skip conservative upper-bound widening via IsMonsterLockedToPlacedTarget;
            // an unattackable placed taunter (d == 0) or post-combat taunt/boss-lock clear can still fall back to pursuit!
            if (incompleteUpperForMonster)
            {
                double maxReachProb = ComputeMaxReachableRollProbability(
                    board, item.EvalState, dist, baseEvalPlayers, localPlayerId, effectiveActorLandId, out int minSteps);
                double curBestP = best != null ? best.AttackProbability : 0.0;
                if (maxReachProb > curBestP + 1e-12)
                {
                    best = CloneOrBuildConservativeUpperEntry(
                        item, dist, best, minSteps, maxReachProb, worstMinP, worstMinLog, worstMinPos,
                        postState.IsActorTeleported, "队友未知位置组合超预算");
                    anyChanged = true;
                    upperIncompleteByFallback = true;
                }
                else if (best == null && maxReachProb > 0.0)
                {
                    upperIncompleteByFallback = true;
                }
            }

            LandingMonsterThreatEntry finalResult;
            if (!anyChanged || best == null)
            {
                finalResult = grouped;
            }
            else if (worstMinP < best.MinAttackProbabilityAcrossReachableStates - 1e-12 ||
                     (!worstMinPos && best.MinAcrossReachableHasPositiveSupport) ||
                     (incompleteLowerForMonster && best.MinAcrossReachableIsExactCertain))
            {
                finalResult = CloneEntryWithReduction(best, null, worstMinP, worstMinLog, worstMinPos, minExact: false, isReduction: false);
            }
            else
            {
                finalResult = best;
            }
            affectedByUnknown = loweredMinByFallback || fallbackTruncated || upperIncompleteByFallback ||
                                (localAddedWitnesses != null && localAddedWitnesses.Count > 0);
            if (widenCacheKey != null && session != null)
            {
                session.PutWiden(widenCacheKey, new WidenFallbackCacheEntry(
                    finalResult, loweredMinByFallback, upperIncompleteByFallback, fallbackTruncated, affectedByUnknown, localAddedWitnesses));
            }
            return finalResult;
        }

        private static bool CanAnyPossibleCraneReachTile(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            int difficulty,
            int tileId)
        {
            return CanAnyPossibleCraneReachLand(board, eligibleMonsters, difficulty, tileId, includeUnplacedCranes: false);
        }

        private static bool CanAnyPossibleCraneReachLand(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            int difficulty,
            int tileId,
            bool includeUnplacedCranes)
        {
            if (board == null || eligibleMonsters == null || !board.Contains(tileId)) return false;
            for (int i = 0; i < eligibleMonsters.Count; i++)
            {
                var m = eligibleMonsters[i].EvalState;
                if (m == null || m.HeroId != MonsterDiceModel.HeroIdCrane_1045) continue;
                if (LandingThreatSkillSimulator.ResolveCraneCastCertainty(m, difficulty) == SkillCastCertainty.WillNotCast) continue;
                if (!board.Contains(m.CurrentLandId))
                {
                    if (includeUnplacedCranes) return true;
                    continue;
                }
                var reach = LandingThreatSkillSimulator.CollectDirectedReachableWithin(
                    board, m.CurrentLandId, MonsterDiceModel.CraneTeleportRange);
                if (reach != null && reach.Contains(tileId)) return true;
            }
            return false;
        }

        private static LandingTileThreatSummary TryEvaluateIncompleteProblemStudentSplit(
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
            if (board == null || eligibleMonsters == null || players == null || localPlayerIdx < 0 || localPlayerIdx >= players.Count)
                return null;

            bool canRedirect = false;
            int minMartialThreshold = int.MaxValue;
            for (int i = 0; i < eligibleMonsters.Count; i++)
            {
                var em = eligibleMonsters[i];
                var m = em.EvalState;
                if (m == null || m.HeroId != MonsterDiceModel.HeroIdSecurityOfficer_1018) continue;
                bool extremePossible = m.Has1018ExtremeMartialLawPassive ||
                                       difficulty >= MonsterDiceModel.MagicAcademyExtremeDifficulty ||
                                       (difficulty < 0 && !m.HasCompleteBuffInventory);
                if (!extremePossible) continue;
                // A single mark can reverse pursuit even below the global challenge threshold.
                // For unconfirmed difficulty the pursuit-only probe still qualifies Assault Gate.
                if (em.CanInitiateCombat && m.ChasesProblemStudent &&
                    (m.Has1018ExtremeMartialLawPassive || difficulty >= MonsterDiceModel.MagicAcademyExtremeDifficulty))
                    canRedirect = true;
                bool hpKnown = m.HasHp && m.MaxHp > 0;
                int thr = (hpKnown && !MonsterDiceModel.IsBelowHalfHpStrict(m.Hp, m.MaxHp))
                    ? MonsterDiceModel.MartialLawBaseThreshold
                    : MonsterDiceModel.MartialLawLowHpThreshold;
                if (thr < minMartialThreshold) minMartialThreshold = thr;
            }
            if (minMartialThreshold == int.MaxValue) return null;

            int confirmedMarks = 0;
            var incompleteUnmarkedIndices = new List<int>(4);
            for (int pi = 0; pi < players.Count; pi++)
            {
                var p = players[pi];
                if (p == null || !p.IsAlive || (p.HasHp && p.Hp <= 0) || p.IsConfirmedAbsent || p.IsPresenceQuarantined) continue;
                if (p.HasProblemStudentMark) confirmedMarks++;
                else if (!p.HasCompleteBuffInventory) incompleteUnmarkedIndices.Add(pi);
            }
            if (incompleteUnmarkedIndices.Count == 0 || incompleteUnmarkedIndices.Count > 8)
                return null;
            if (!canRedirect && confirmedMarks + incompleteUnmarkedIndices.Count < minMartialThreshold)
                return null;

            int branchCount = 1 << incompleteUnmarkedIndices.Count;
            var orderedStates = new MonsterState[eligibleMonsters.Count];
            for (int i = 0; i < eligibleMonsters.Count; i++) orderedStates[i] = eligibleMonsters[i].EvalState;
            var rawSelf = players[localPlayerIdx];
            var branchSummaries = new List<LandingTileThreatSummary>(branchCount);

            bool prevOverride = LandingDirectDamageSimulator.ExactProblemStudentMarksOverride;
            LandingDirectDamageSimulator.ExactProblemStudentMarksOverride = true;
            try
            {
                for (int mask = 0; mask < branchCount; mask++)
                {
                    var branchPlayers = new List<TrackedPlayer>(players.Count);
                    for (int pi = 0; pi < players.Count; pi++)
                    {
                        var orig = players[pi];
                        branchPlayers.Add(orig != null ? orig.Clone() : null);
                    }
                    for (int bit = 0; bit < incompleteUnmarkedIndices.Count; bit++)
                    {
                        if ((mask & (1 << bit)) != 0)
                            branchPlayers[incompleteUnmarkedIndices[bit]].HasProblemStudentMark = true;
                    }
                    branchSummaries.Add(EvaluateSingleCandidateInternal(
                        board, eligibleMonsters, branchPlayers, localPlayerIdx, localPlayerId, candidateSpec,
                        maxDisplayEntries, unresolvedRoster, missingMonstersPossible, hasUnplacedPossibleCrane,
                        difficulty, isTeammateActor, actorDisplayLabel, tileStops, mapId,
                        tileBrewHealTotals, tileLandTypes, overrideBrewHeal, suppressLandTypeEffects));
                }
            }
            finally
            {
                LandingDirectDamageSimulator.ExactProblemStudentMarksOverride = prevOverride;
            }

            return CombineUnknownActorBornSummaries(
                branchSummaries, board, orderedStates, rawSelf, candidateSpec, new List<int>(0),
                difficulty, maxDisplayEntries, isTeammateActor, actorDisplayLabel,
                bornSignatureBudgetExceeded: false, players, CollectKnownBornTiles(board, tileStops),
                tileStops, tileBrewHealTotals, tileLandTypes,
                overrideBrewHeal: overrideBrewHeal, suppressLandTypeEffects: suppressLandTypeEffects);
        }

        private static bool CanAnyPossibleArchmage1078ExileActor(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            bool includeUnplaced)
        {
            if (board == null || eligibleMonsters == null) return false;
            for (int i = 0; i < eligibleMonsters.Count; i++)
            {
                var m = eligibleMonsters[i].EvalState;
                if (m == null || m.HeroId != MonsterDiceModel.HeroIdJellyArchmage_1078) continue;
                if (m.HasHp && m.Hp <= 0) continue;
                if (m.ActiveSkillCooldownKnown && m.ActiveSkillCooldownRemaining > 0) continue;
                bool tier3Possible = m.EnhancedMagic1078Stacks >= MonsterDiceModel.TierMagicExileMinStacks || !m.HasCompleteBuffInventory;
                if (!tier3Possible) continue;
                if (includeUnplaced || (m.CurrentLandId >= 0 && board.Contains(m.CurrentLandId)))
                    return true;
            }
            return false;
        }

        private static bool CanAnyPossibleCraneReachAnyLand(
            BoardGraph board,
            List<EligibleMonsterEval> eligibleMonsters,
            int difficulty,
            IReadOnlyList<int> tileIds,
            bool includeUnplacedCranes)
        {
            if (tileIds == null || tileIds.Count == 0) return false;
            for (int i = 0; i < tileIds.Count; i++)
            {
                if (CanAnyPossibleCraneReachLand(board, eligibleMonsters, difficulty, tileIds[i], includeUnplacedCranes))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Re-review #15 (#4) + #16: Propagates concrete unplaced-teammate lower-bound witnesses jointly across ALL
        /// movement entries via sequential multi-teammate placement in EvaluateWorstCaseRemaining (preserving every
        /// distinct unplaced teammate's identity, same-tile consistency across monsters, and the surviving-teammate rule).
        /// </summary>
        private static void ApplyMultiEntryUnplacedFallbackLowerBound(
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
            ref double maxSurvivalAcrossHistories,
            ref bool allHistoriesGuaranteedHit,
            ref bool allHistoriesHavePositiveHit)
        {
            if (fallbackLowerWitnesses == null || fallbackLowerWitnesses.Count == 0) return;
            bool hasAnyCrane = HasAnyPossibleCraneCaster(eligibleMonsters, difficulty);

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

            var distinctWitnessTiles = new List<int>(16);
            var witnessTileSet = new HashSet<int>();
            var monsterWitnessTiles = new Dictionary<int, List<int>>(4);
            for (int wi = 0; wi < fallbackLowerWitnesses.Count; wi++)
            {
                var (mIdx, _, tile) = fallbackLowerWitnesses[wi];
                if (!board.Contains(tile)) continue;
                if (witnessTileSet.Add(tile) && distinctWitnessTiles.Count < 16)
                    distinctWitnessTiles.Add(tile);
                if (!monsterWitnessTiles.TryGetValue(mIdx, out var mtList))
                {
                    mtList = new List<int>(4);
                    monsterWitnessTiles[mIdx] = mtList;
                }
                if (!mtList.Contains(tile)) mtList.Add(tile);
            }
            if (distinctWitnessTiles.Count == 0) return;

            bool CanTmAffectMonster(int mIdx, TrackedPlayer tm)
            {
                if (mIdx < 0 || mIdx >= eligibleMonsters.Count || tm == null) return false;
                var ms = eligibleMonsters[mIdx].EvalState;
                if (ms == null) return false;
                bool isTaunt = ms.IsTaunted && ms.TauntTargetPlayerId == tm.PlayerId;
                bool isBoss = IsActiveBossTarget(ms, tm.PlayerId);
                bool crimeOk = !ms.RequiresCrimeTarget || tm.CrimeNum > 0 || isTaunt;
                return isBoss || (crimeOk && (tm.CanBeAttacked || tm.IsTargetable));
            }

            bool IsSpecialMonsterTarget(long playerId)
            {
                for (int mi = 0; mi < eligibleMonsters.Count; mi++)
                {
                    var ms = eligibleMonsters[mi].EvalState;
                    if (ms != null && ((ms.IsTaunted && ms.TauntTargetPlayerId == playerId) || ms.BossTargetPlayerId == playerId))
                        return true;
                }
                return false;
            }

            double ProbePlacements(List<(TrackedPlayer Teammate, int Tile)> placements,
                ref double curMaxSurv, ref bool curGuar, ref bool curPos)
            {
                if (placements == null || placements.Count == 0) return -1.0;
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
                if (exhausted) return -1.0;
                if (subDp.MaxSurvival > curMaxSurv) curMaxSurv = subDp.MaxSurvival;
                curGuar = curGuar && subDp.GuaranteedHit;
                curPos = curPos && subDp.AnyPositiveHit;
                return subDp.MaxSurvival;
            }

            // Phase A: Greedy sequential placement across distinct unplaced teammates (deduping identical classes per round
            // so a 2nd equivalent teammate is placed on a complementary approach in the next round!).
            var locked = new List<(TrackedPlayer Teammate, int Tile)>(3);
            var usedIds = new HashSet<long>();
            var coveredMonsters = new HashSet<int>();
            var trial = new List<(TrackedPlayer Teammate, int Tile)>(4);
            int maxRounds = Math.Min(unplacedPool.Count, 3);
            for (int round = 0; round < maxRounds; round++)
            {
                var roundClasses = new HashSet<(bool Tar, bool Blk, bool Crime, bool PMark, bool MMark, bool Earlier, long Gold, long SpecId, bool CraneTarget, int CraneBorn)>();
                TrackedPlayer bestTm = null;
                int bestTile = -1;
                double bestRoundSurv = -1.0;
                int bestNewCov = -1;

                for (int ui = 0; ui < unplacedPool.Count; ui++)
                {
                    var tm = unplacedPool[ui];
                    if (usedIds.Contains(tm.PlayerId)) continue;
                    bool earlier = origSelf != null &&
                        (tm.Slot < origSelf.Slot || (tm.Slot == origSelf.Slot && tm.PlayerId < localPlayerId));
                    long specId = IsSpecialMonsterTarget(tm.PlayerId) ? tm.PlayerId : 0L;
                    bool craneTarget = hasAnyCrane && tm.IsSkillTargetable;
                    int craneBorn = craneTarget ? tm.BornLandId : -1;
                    if (!roundClasses.Add((tm.IsTargetable, tm.CanBeAttacked, tm.CrimeNum > 0,
                        tm.HasProblemStudentMark, tm.HasMandarinDuckMark, earlier, tm.Gold, specId, craneTarget, craneBorn)))
                        continue;

                    for (int ti = 0; ti < distinctWitnessTiles.Count; ti++)
                    {
                        int tile = distinctWitnessTiles[ti];
                        trial.Clear();
                        for (int li = 0; li < locked.Count; li++) trial.Add(locked[li]);
                        trial.Add((tm, tile));
                        double surv = ProbePlacements(trial, ref maxSurvivalAcrossHistories, ref allHistoriesGuaranteedHit, ref allHistoriesHavePositiveHit);
                        if (surv < 0.0) continue;
                        if (maxSurvivalAcrossHistories >= 1.0 - 1e-12 && !allHistoriesHavePositiveHit)
                            return;

                        int newCov = 0;
                        foreach (var kv in monsterWitnessTiles)
                        {
                            if (!coveredMonsters.Contains(kv.Key) && kv.Value.Contains(tile) && CanTmAffectMonster(kv.Key, tm))
                                newCov++;
                        }
                        if (surv > bestRoundSurv + 1e-12 ||
                            (Math.Abs(surv - bestRoundSurv) <= 1e-12 && newCov > bestNewCov))
                        {
                            bestRoundSurv = surv;
                            bestNewCov = newCov;
                            bestTm = tm;
                            bestTile = tile;
                        }
                    }
                }

                if (bestTm == null) break;
                locked.Add((bestTm, bestTile));
                usedIds.Add(bestTm.PlayerId);
                foreach (var kv in monsterWitnessTiles)
                {
                    if (kv.Value.Contains(bestTile) && CanTmAffectMonster(kv.Key, bestTm))
                        coveredMonsters.Add(kv.Key);
                }
            }

            // Phase B: Multi-monster complementary pairing safety net (covers dual 100% attackers where no single blocker alone raises MaxSurvival > 0).
            if (maxSurvivalAcrossHistories < 1.0 - 1e-12 && unplacedPool.Count >= 2 && monsterWitnessTiles.Count >= 2)
            {
                var paired = new List<(TrackedPlayer Teammate, int Tile)>(unplacedPool.Count);
                var pairedUsed = new HashSet<long>();
                foreach (var kv in monsterWitnessTiles)
                {
                    if (paired.Count >= unplacedPool.Count) break;
                    int tile = kv.Value[0];
                    for (int ui = 0; ui < unplacedPool.Count; ui++)
                    {
                        var tm = unplacedPool[ui];
                        if (pairedUsed.Contains(tm.PlayerId) || !CanTmAffectMonster(kv.Key, tm)) continue;
                        pairedUsed.Add(tm.PlayerId);
                        paired.Add((tm, tile));
                        break;
                    }
                }
                if (paired.Count >= 2)
                    ProbePlacements(paired, ref maxSurvivalAcrossHistories, ref allHistoriesGuaranteedHit, ref allHistoriesHavePositiveHit);
            }
        }
    }
}
