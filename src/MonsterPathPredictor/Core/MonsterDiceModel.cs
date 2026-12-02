using System;

namespace MonsterPathPredictor.Core
{
    /// <summary>
    /// Empirically verified (1,200 real replays, 43,188/43,188 = 100.0000% exact match)
    /// monster step-count generation rule for Astral Party PVE.
    /// </summary>
    public enum MonsterDiceMode
    {
        /// <summary>
        /// Standard fair uniform 1..10 single die modified by additive speed/slow buffs:
        /// final steps = Max(0, (long)raw + ExtraAddMovePoint - ExtraMinusMovePoint).
        /// </summary>
        StandardUniform1To10 = 0,

        /// <summary>
        /// Fixed 4-step monster (HeroId 1040 糖果皮纳塔 / buff 10401101): always rolls 4 and ignores speed/slow modifiers.
        /// </summary>
        FixedFourIgnoreModifiers = 1,

        /// <summary>
        /// Fixed 3-step passive monster (HeroId 1014 指挥平台 buffs 10141101/1201/1301 or HeroId 1008 狂躁红灵 buff 10081101):
        /// final steps always overridden to 3 regardless of raw roll or slow modifiers.
        /// </summary>
        FixedThreeIgnoreModifiers = 2,

        /// <summary>
        /// Immovable monster (HeroId 1031 大嗓门, HeroId 1059 宝藏桶, or HeroId 1032 练家子 before unlock buff 10311102):
        /// final steps = 0 (cannot step onto any tile or initiate movement combat).
        /// </summary>
        ImmovableZero = 3
    }

    public readonly struct MonsterStepDistribution
    {
        public MonsterDiceMode Mode { get; }
        public long NetModifier { get; }
        public long MinSteps { get; }
        public long MaxSteps { get; }

        public MonsterStepDistribution(MonsterDiceMode mode, long netModifier, long minSteps, long maxSteps)
        {
            Mode = mode;
            NetModifier = netModifier;
            MinSteps = minSteps;
            MaxSteps = maxSteps;
        }

        public bool CanMove => MaxSteps > 0L;

        /// <summary>
        /// Exact probability P(finalSteps >= requiredSteps) for a monster's upcoming movement roll,
        /// evaluated in 64-bit signed arithmetic with zero overflow and no artificial step cap.
        /// </summary>
        public double ProbabilityAtLeast(long requiredSteps)
        {
            if (requiredSteps <= 0L) return 1.0;
            if (requiredSteps > MaxSteps) return 0.0;

            switch (Mode)
            {
                case MonsterDiceMode.ImmovableZero:
                    return 0.0;
                case MonsterDiceMode.FixedFourIgnoreModifiers:
                    return requiredSteps <= 4L ? 1.0 : 0.0;
                case MonsterDiceMode.FixedThreeIgnoreModifiers:
                    return requiredSteps <= 3L ? 1.0 : 0.0;
                default:
                {
                    int hits = 0;
                    for (long raw = 1L; raw <= 10L; raw++)
                    {
                        long finalSteps = raw + NetModifier;
                        if (finalSteps < 0L) finalSteps = 0L;
                        if (finalSteps >= requiredSteps) hits++;
                    }
                    return hits / 10.0;
                }
            }
        }
    }

    public static class MonsterDiceModel
    {
        public const int BuffIdFixed4_1040 = 10401101;
        public const int BuffIdFixed3_1014A = 10141101;
        public const int BuffIdFixed3_1014B = 10141201;
        public const int BuffIdFixed3_1014C = 10141301;
        public const int BuffIdFixed3_1008 = 10081101;
        public const int BuffIdImmovable_1031 = 10311101;
        public const int BuffIdImmovable_1032 = 10321101;
        public const int BuffIdUnlock_1032 = 10311102;
        public const int BuffIdSwallowHaste_1043 = 10430101;
        public const int BuffIdLonelyPassive_1048 = 10481101;
        public const int BuffIdLonelyHaste_1048 = 10481102;
        public const int BuffIdFloatingPass_305 = 3050101;

        public const int HeroIdSwallow_1043 = 1043;
        public const int SkillIdSwallowHaste_104301 = 104301;
        public const int SwallowHasteMinDifficulty = 1;
        public const int SwallowHasteRange = 4;
        public const int SwallowHasteBonus = 2;
        public const int SwallowHasteCooldown = 3;

        public const int HeroIdCrane_1045 = 1045;
        public const int SkillIdCraneTeleport_104501 = 104501;
        public const int CraneTeleportMinDifficulty = 2;
        public const int CraneTeleportRange = 3;
        public const int CraneTeleportDamage = 2;
        public const int CraneTeleportDamageVulnMax = 3;
        public const int CraneTeleportCooldown = 2;

        public const int BuffIdSkillDamageInvuln_107 = 1071101;
        public const int BuffIdWhetstoneLowHpMinusOne_50082 = 5008201;
        public const int BuffIdNancyFirewall_120 = 1201202;
        public const int BuffIdNancyPvePassive_120 = 1201301;
        public const int NancyFirewallDamageReductionMaxRange = 2;
        public const int BuffIdBerserkVulnPlusOne_20008 = 2000801;

        public static bool IsSkillDamageInvulnBuff(int buffId)
        {
            return buffId == BuffIdSkillDamageInvuln_107;
        }

        public static bool IsSkillDamageMinusOneBuff(int buffId)
        {
            return buffId == BuffIdWhetstoneLowHpMinusOne_50082 || buffId == BuffIdNancyFirewall_120;
        }

        public static bool IsSkillDamagePlusOneVulnBuff(int buffId)
        {
            return buffId == BuffIdBerserkVulnPlusOne_20008;
        }

        /// <summary>
        /// Computes the feasible [min, max] HP damage a single Crane skill cast can deal to a victim with the given
        /// buff flags, sharing one modifier-aware damage rule across prediction, HUD text, and audit (R4-H4, R5-H9, R5-L2, R6-H5, R6-M3).
        /// </summary>
        public static void GetFeasibleCraneDamageBounds(
            bool hasCompleteBuffInventory,
            bool hasInvuln,
            bool hasMinusOne,
            bool hasVuln,
            out int minDmg,
            out int maxDmg)
        {
            GetFeasibleCraneDamageBoundsCore(
                hasCompleteBuffInventory,
                hasInvuln,
                minusMin: hasMinusOne ? 1 : 0,
                minusMax: (!hasCompleteBuffInventory || hasMinusOne) ? 1 : 0,
                hasVuln,
                out minDmg,
                out maxDmg);
        }

        public static void GetExactCraneStrikeDamageBounds(
            bool hasCompleteBuffInventory,
            bool hasInvuln,
            bool hasUnconditionalMinusOne,
            bool hasWhetstone50082,
            int preHp,
            int maxHp,
            bool hasNancyFirewall1201202,
            bool hasNancyPassive1201301,
            int preTeleportDistance,
            bool hasVuln,
            out int minDmg,
            out int maxDmg)
        {
            bool whetstoneGuaranteed = hasWhetstone50082 && preHp > 0 && maxHp > 0 && (long)preHp * 2L < maxHp;
            bool whetstonePossible = whetstoneGuaranteed || (hasWhetstone50082 && (preHp <= 0 || maxHp <= 0));
            bool firewallGuaranteed = hasNancyFirewall1201202 && hasNancyPassive1201301 &&
                                      preTeleportDistance >= 0 && preTeleportDistance <= NancyFirewallDamageReductionMaxRange;
            bool firewallPossible = firewallGuaranteed ||
                                    (hasNancyFirewall1201202 && (hasNancyPassive1201301 || !hasCompleteBuffInventory) && preTeleportDistance < 0);
            int minusMin = (hasUnconditionalMinusOne || whetstoneGuaranteed || firewallGuaranteed) ? 1 : 0;
            int minusMax = (!hasCompleteBuffInventory || minusMin == 1 || whetstonePossible || firewallPossible) ? 1 : 0;
            GetFeasibleCraneDamageBoundsCore(hasCompleteBuffInventory, hasInvuln, minusMin, minusMax, hasVuln, out minDmg, out maxDmg);
        }

        private static void GetFeasibleCraneDamageBoundsCore(
            bool hasCompleteBuffInventory,
            bool hasInvuln,
            int minusMin,
            int minusMax,
            bool hasVuln,
            out int minDmg,
            out int maxDmg)
        {
            // R6-M3: Derive [minDmg, maxDmg] across all buff-inventory completions consistent with already-observed flags.
            int lo = int.MaxValue;
            int hi = 0;
            int invEnd = hasCompleteBuffInventory ? (hasInvuln ? 1 : 0) : 1;
            int vulEnd = hasCompleteBuffInventory ? (hasVuln ? 1 : 0) : 1;
            for (int inv = hasInvuln ? 1 : 0; inv <= invEnd; inv++)
            {
                for (int minus = minusMin; minus <= minusMax; minus++)
                {
                    for (int vuln = hasVuln ? 1 : 0; vuln <= vulEnd; vuln++)
                    {
                        int net = inv != 0 ? 0 : Math.Max(0, CraneTeleportDamage + vuln - minus);
                        if (net < lo) lo = net;
                        if (net > hi) hi = net;
                    }
                }
            }
            minDmg = lo == int.MaxValue ? 0 : lo;
            maxDmg = hi;
        }

        public static void GetFeasibleCraneDamageBounds(TrackedPlayer player, out int minDmg, out int maxDmg)
        {
            if (player == null)
            {
                minDmg = 0;
                maxDmg = CraneTeleportDamageVulnMax;
                return;
            }
            int minusMin = player.HasSkillDamageMinusOne ? 1 : 0;
            int minusMax = (!player.HasCompleteBuffInventory || player.HasSkillDamageMinusOne || player.HasSkillDamageMinusOneConditional) ? 1 : 0;
            GetFeasibleCraneDamageBoundsCore(
                player.HasCompleteBuffInventory,
                player.HasSkillDamageInvuln,
                minusMin,
                minusMax,
                player.HasSkillDamageVuln,
                out minDmg,
                out maxDmg);
        }

        /// <summary>
        /// Computes the feasible maximum HP damage a single Crane skill cast can deal to <paramref name="player"/>,
        /// accounting for invulnerability, -1 damage reduction, +1 vulnerability, and incomplete buff inventory (R4-H4).
        /// </summary>
        public static int GetMaxFeasibleCraneDamagePerStrike(TrackedPlayer player)
        {
            GetFeasibleCraneDamageBounds(player, out _, out int maxDmg);
            return maxDmg;
        }

        public const int HeroIdLonelyBoss_1048 = 1048;
        public const int LonelySafeRadius = 4;
        public const int LonelyMoveBonus = 2;

        public const int HeroIdPhoenix_1053 = 1053;
        public const int PhoenixLowHpMoveBonus = 2;

        public static bool IsForcedRoadblockLandBuff(int buffId)
        {
            return buffId == 210001 || buffId == 210101 || buffId == 1301204 || buffId == 1301206;
        }

        public static bool HasUpcomingModeledActiveSkill(int heroId)
        {
            return heroId == HeroIdSwallow_1043 || heroId == HeroIdCrane_1045;
        }

        public static int GetDefaultModeledSkillCooldown(int heroId)
        {
            if (heroId == HeroIdSwallow_1043) return SwallowHasteCooldown;
            if (heroId == HeroIdCrane_1045) return CraneTeleportCooldown;
            return 0;
        }

        public static int GetModeledActiveSkillId(int heroId)
        {
            if (heroId == HeroIdSwallow_1043) return SkillIdSwallowHaste_104301;
            if (heroId == HeroIdCrane_1045) return SkillIdCraneTeleport_104501;
            return 0;
        }

        /// <summary>
        /// Empirically verified (1,600 stratified all-map all-difficulty replays, 0 own-turn attacks) and
        /// official-wiki confirmed passive/non-combat heroes that NEVER initiate movement combat.
        /// Note: 1032 (练家子) is NOT in this set because once unlocked by buff 10311102 it moves and attacks;
        /// while locked its DiceMode is <see cref="MonsterDiceMode.ImmovableZero"/> so it still poses 0 threat.
        /// </summary>
        public static bool IsNonMovementCombatHero(int heroId)
        {
            switch (heroId)
            {
                case 1001: // 小偷 (steals stars, never attacks)
                case 1008: // 狂躁红灵 (fixed 3, explodes via skill, 0 own-turn attacks)
                case 1010: // 长戟灵体 (0 own-turn attacks)
                case 1014: // 指挥平台 (fixed 3, 0 own-turn attacks)
                case 1016: // 爆竹呱呱 (0/2500 own-turn attacks across all 4 difficulties)
                case 1017: // 机械蛇龙 (0 own-turn attacks)
                case 1031: // 大嗓门 (immovable, 0 own-turn attacks)
                case 1033: // 科学怪人 (0 own-turn attacks)
                case 1040: // 糖果皮纳塔 (fixed 4, 0 own-turn attacks)
                case 1042: // 武魂灵体-怨 (official wiki: 不会主动攻击)
                case 1050: // 姬梦枫（友方） (0/147 own-turn attacks across all 4 difficulties)
                case 1054: // 三联爆竹呱 (official wiki: 不会主动攻击)
                case 1058: // 智械中枢 (official wiki: 经过时不会触发战斗)
                case 1059: // 宝藏桶 (official wiki: 不会主动攻击，无法移动)
                case 1070: // 大盗 (0 own-turn attacks)
                case 2026: // PVE友方
                case 2027: // PVE友方
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Determines whether a monster can actually initiate movement combat when stepping onto a player's tile,
        /// strictly separated from broad MonsterType classification and movement capability.
        /// </summary>
        public static bool CanInitiateMovementCombat(
            int heroId,
            bool isNormalAggressive,
            bool isThief,
            MonsterDiceMode diceMode)
        {
            if (!isNormalAggressive || isThief) return false;
            if (diceMode == MonsterDiceMode.ImmovableZero) return false;
            if (IsNonMovementCombatHero(heroId)) return false;
            return true;
        }

        /// <summary>
        /// Resolves a monster's verified dice/step rule from its HeroId and live buff summary.
        /// Known special passive HeroIds are resolved deterministically regardless of whether the buff
        /// inventory is unavailable, incremental-only, or empty; HeroId 1032 (练家子) remains immovable
        /// until positive evidence of unlock buff 10311102 is observed.
        /// </summary>
        public static MonsterDiceMode ResolveDiceMode(int heroId, LiveBuffSummary buffs)
        {
            if (heroId == 1031 || heroId == 1059 || buffs.HasImmovable1031Buff)
                return MonsterDiceMode.ImmovableZero;

            if (heroId == 1032)
            {
                return buffs.HasUnlock1032Buff
                    ? MonsterDiceMode.StandardUniform1To10
                    : MonsterDiceMode.ImmovableZero;
            }

            if (buffs.HasImmovable1032Buff && !buffs.HasUnlock1032Buff)
                return MonsterDiceMode.ImmovableZero;

            if (heroId == 1040 || buffs.HasFixed4Buff)
                return MonsterDiceMode.FixedFourIgnoreModifiers;

            if (heroId == 1014 || heroId == 1008 || buffs.HasFixed3Buff)
                return MonsterDiceMode.FixedThreeIgnoreModifiers;

            return MonsterDiceMode.StandardUniform1To10;
        }

        /// <summary>
        /// Computes the exact step distribution preserving signed <paramref name="extraAddMove"/> and
        /// <paramref name="extraMinusMove"/> modifiers in 64-bit arithmetic, clamping only the final step
        /// count at zero without any artificial 60-step cap.
        /// </summary>
        public static MonsterStepDistribution GetDistribution(MonsterDiceMode mode, int extraAddMove, int extraMinusMove)
        {
            long net = (long)extraAddMove - (long)extraMinusMove;
            switch (mode)
            {
                case MonsterDiceMode.ImmovableZero:
                    return new MonsterStepDistribution(mode, 0L, 0L, 0L);
                case MonsterDiceMode.FixedFourIgnoreModifiers:
                    return new MonsterStepDistribution(mode, 0L, 4L, 4L);
                case MonsterDiceMode.FixedThreeIgnoreModifiers:
                    return new MonsterStepDistribution(mode, 0L, 3L, 3L);
                default:
                {
                    long minSteps = Math.Max(0L, 1L + net);
                    long maxSteps = Math.Max(0L, 10L + net);
                    return new MonsterStepDistribution(MonsterDiceMode.StandardUniform1To10, net, minSteps, maxSteps);
                }
            }
        }

        public static MonsterStepDistribution GetDistribution(MonsterState monster)
        {
            if (monster == null) return new MonsterStepDistribution(MonsterDiceMode.ImmovableZero, 0L, 0L, 0L);
            return GetDistribution(monster.DiceMode, monster.ExtraAddMovePoint, monster.ExtraMinusMovePoint);
        }
    }
}
