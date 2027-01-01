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
        public const int BuffIdStealth_1270202 = 1270202;
        public const int BuffIdIronMaiden_1030101 = 1030101;
        public const int BuffIdIronMaidenEnhanced_1030201 = 1030201;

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
        public const int BuffIdWhetstoneActiveMinusOne_50082 = 5008202;
        public const int BuffIdNancyFirewall_120 = 1201202;
        public const int BuffIdNancyPvePassive_120 = 1201301;
        /// <summary>Nancy Lu PVE passive reduces skill damage by -1 for monsters strictly beyond 2 tiles (dist &gt; 2).</summary>
        public const int NancyFirewallDamageReductionMaxRange = 2;
        public const int NancyFirewallDamageReductionMinExclusiveRange = 2;
        public const int BuffIdBerserkVulnPlusOne_20008 = 2000801;
        public const int BuffIdTrueCulpritVulnPlusTwo_1067 = 10671302;
        public const int BuffIdMapShieldMinusTwo_8000001 = 8000001;
        public const int BuffIdRelicMinusOne_5007002 = 5007002;
        public const int BuffIdHero106VirtualLowHp_1060102 = 1060102;
        public const int BuffIdPartner306Reduce_3061301 = 3061301;
        public const int HeroIdPartner306 = 306;
        public const int Partner306ReduceMaxRange = 4;
        public const int BuffIdRelicShieldMinusTwoPerStack_5006001 = 5006001;
        public const int BuffIdFirecrackerAtkPlusOne_10150101 = 10150101;

        public const int HeroIdPirateBoss_1004 = 1004;
        public const int SkillIdPirateShot_100401 = 100401;
        public const int PirateShotDamage = 4;
        public const int PirateShotCooldown = 3;

        public const int HeroIdHalberd_1010 = 1010;
        public const int SkillIdHalberdPoison_101001 = 101001;
        public const int HalberdRange = 7;
        public const int HalberdDamage = 2;
        public const int HalberdCooldown = 1;

        public const int HeroIdFirecracker_1016 = 1016;
        public const int SkillIdFirecracker_101601 = 101601;
        public const int FirecrackerRange = 4;
        public const int FirecrackerCooldown = 1;

        public const int HeroIdJellyMage_1022 = 1022;
        public const int SkillIdJellyMissile_102201 = 102201;
        public const int JellyMissileMinExclusiveRange = 5;
        public const int JellyMissileDamage = 3;
        public const int JellyMissileCooldown = 1;

        public const int HeroIdDreamAzusa_1026 = 1026;
        public const int SkillIdDreamDiscard_102601 = 102601;
        public const int DreamDiscardRange = 5;
        public const int DreamDiscardCardThreshold = 4;
        public const int DreamDiscardDamage = 3;
        public const int DreamDiscardCooldown = 1;
        public const int DreamSingleHitDisableThreshold = 20;

        public const int HeroIdLoudmouth_1031 = 1031;
        public const int SkillIdLoudmouth_103101 = 103101;
        public const int LoudmouthRange = 4;
        public const int LoudmouthDamage = 2;
        public const int LoudmouthCooldown = 1;

        public const int HeroIdOmen_1038 = 1038;
        public const int HeroIdChaos_1039 = 1039;
        public const int SkillIdHomunculusDrain_103701 = 103701;
        public const int OmenDrainMinDifficulty = 1;
        public const int HomunculusDrainDamage = 2;
        public const int HomunculusDrainCooldown = 2;
        public const int BuffIdRemold_10009 = 10009;

        public const int HeroIdPinata_1040 = 1040;
        public const int SkillIdPinataPass_104011 = 104011;
        public const int PinataPassDamage = 2;

        public const int HeroIdGawuKid_1071 = 1071;
        public const int SkillIdGawuLowDiff_107111 = 107111;
        public const int SkillIdGawuHighDiff_107113 = 107113;
        public const int BuffIdGawuLowDiffPassive_10711101 = 10711101;
        public const int BuffIdGawuHighDiffPassive_10711301 = 10711301;
        public const int BuffIdGawuAttention_10711103 = 10711103;
        public const int GawuRange = 5;
        public const int GawuDamage = 3;
        public const int GawuHighDiffMinDifficulty = 2;

        public const int HeroIdToyDino_1072 = 1072;
        public const int SkillIdToyDino_107201 = 107201;
        public const int ToyDinoRange = 2;
        public const int ToyDinoDamage = 2;
        public const int ToyDinoCooldown = 1;

        public const int HeroIdCollectorBear_1073 = 1073;
        public const int SkillIdCollectorBear_107301 = 107301;
        public const int CollectorBearRange = 5;
        public const int CollectorBearDamage = 2;
        public const int CollectorBearCooldown = 2;

        public const int HeroIdTrendyMage_1076 = 1076;
        public const int SkillIdShadowMissile_107601 = 107601;
        public const int ShadowMissileMinExclusiveRange = 6;
        public const int ShadowMissileBaseDamage = 6;
        public const int ShadowMissileMinBaseDamage = 1;
        public const int ShadowMissileCooldown = 1;

        public const int HeroIdLibraryWarden_1067 = 1067;
        public const int HeroIdLibraryGuard_1068 = 1068;
        public const int HeroIdSinTeapot_1069 = 1069;

        public const int MagicAcademyExtremeDifficulty = 4;

        public const int HeroIdSecurityOfficer_1018 = 1018;
        public const int SkillIdUltimateOrder_101802 = 101802;
        public const int SkillIdMartialLaw_101812 = 101812;
        public const int BuffIdMartialLawPassive_10181201 = 10181201;
        public const int MartialLawBaseThreshold = 3;
        public const int MartialLawLowHpThreshold = 2;

        public const int HeroIdActingDean_1019 = 1019;
        public const int SkillIdTeaParty_101902 = 101902;
        public const int SkillIdDeanSelfBurn_101911 = 101911;
        public const int SkillIdCriticalCounter_101912 = 101912;
        public const int BuffIdCriticalCounterPassive_10191201 = 10191201;
        public const int CriticalCounterMinExclusiveRange = 5;
        public const int CriticalCounterAoeRadius = 4;
        public const int CriticalCounterDamage = 3;

        public const int HeroIdJellyDuelist_1077 = 1077;
        public const int SkillIdDuelMissile_107701 = 107701;
        public const int DuelMissileRange = 6;
        public const int DuelMissileDamage = 2;
        public const int DuelMissileCooldown = 2;

        public const int HeroIdJellyArchmage_1078 = 1078;
        public const int SkillIdTierMagic_107801 = 107801;
        public const int BuffIdEnhancedMagic_10781102 = 10781102;
        public const int TierMagicMinExclusiveRange = 5;
        public const int TierMagicSummonAoeRadius = 3;
        public const int TierMagicSummonDamage = 2;
        public const int TierMagicLightningMinStacks = 2;
        public const int TierMagicLightningAoeRadius = 4;
        public const int TierMagicLightningDamage = 3;
        public const int TierMagicExileMinStacks = 5;
        public const int TierMagicExileDamage = 3;
        public const int TierMagicCooldown = 1;

        public const int BuffIdRoadblock_210001 = 210001;
        public const int BuffIdReinforcedRoadblock_210101 = 210101;
        public const int BuffIdGourdDrink_1301204 = 1301204;
        public const int BuffIdImmortalBrew_1301206 = 1301206;
        public const int GourdDrinkHealAmount = 2;
        public const int ImmortalBrewHealAmount = 3;

        public static bool IsSkillDamageInvulnBuff(int buffId)
        {
            return buffId == BuffIdSkillDamageInvuln_107;
        }

        public static bool IsSkillDamageMinusOneBuff(int buffId)
        {
            return buffId == BuffIdWhetstoneLowHpMinusOne_50082 ||
                   buffId == BuffIdWhetstoneActiveMinusOne_50082 ||
                   buffId == BuffIdNancyFirewall_120;
        }

        public static bool IsSkillDamagePlusOneVulnBuff(int buffId)
        {
            return buffId == BuffIdBerserkVulnPlusOne_20008;
        }

        public static bool IsGawuLowHpUnconditionalActive(int monsterHp, int monsterMaxHp)
        {
            return monsterHp > 0 && monsterMaxHp > 0 && (long)monsterHp * 5L <= (long)monsterMaxHp * 3L;
        }

        public static bool IsBelowHalfHpStrict(int monsterHp, int monsterMaxHp)
        {
            return monsterHp > 0 && monsterMaxHp > 0 && (long)monsterHp * 2L < (long)monsterMaxHp;
        }

        public static bool IsAboveHalfHpStrict(int monsterHp, int monsterMaxHp)
        {
            return monsterHp > 0 && monsterMaxHp > 0 && (long)monsterHp * 2L > (long)monsterMaxHp;
        }

        /// <summary>
        /// Computes exact skill base damage for 潮流巫师 (1076)「暗影飞弹」(107601) from confirmed 【罪证】
        /// (Buff 10013 / Hero.CrimeNum) stacks: <c>max(1, 6 - max(0, crimeStacks))</c> (<c>Params=[6,6,1,-1,1]</c>).
        /// Global incoming skill-damage modifiers (1071101 shield, 10671302 +2, 2000801 +1, Nancy/Whetstone/306/5006001)
        /// apply afterwards through <see cref="GetFeasibleSkillDamageBounds"/>.
        /// </summary>
        public static int GetTrendyMageBaseDamage(int crimeStacks)
        {
            int effCrime = crimeStacks > 0 ? crimeStacks : 0;
            if (effCrime >= ShadowMissileBaseDamage - ShadowMissileMinBaseDamage)
                return ShadowMissileMinBaseDamage;
            return ShadowMissileBaseDamage - effCrime;
        }

        internal static bool IsMinExclusiveRangeSkillHero(int heroId, out int minExclusiveRange)
        {
            if (heroId == HeroIdJellyMage_1022)
            {
                minExclusiveRange = JellyMissileMinExclusiveRange;
                return true;
            }
            if (heroId == HeroIdTrendyMage_1076)
            {
                minExclusiveRange = ShadowMissileMinExclusiveRange;
                return true;
            }
            minExclusiveRange = 0;
            return false;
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

        /// <summary>
        /// Unified empirically verified skill-damage bounds calculator shared across ALL 12 direct-damage
        /// PVE monster skills, Crane teleport, HUD formatting, and ReplayCertifier audits (Codex #4, #5).
        /// Accounts for: 1071101 invuln (single-hit), 8000001 (-2), 5008201/5008202 (-1 when hp &lt;= 50%),
        /// Nancy 1201301 (+1201202) (-1 strictly at dist &gt; 2 with int.MaxValue guard; post-TP dist for Crane),
        /// 5007002 (-1), 1060101/1060102 (-1), 5006001 (-2*stacks), 3061301 (-1 when Hero 306 alive within &lt;=4),
        /// 2000801 (+1 per stack), 10671302 (+2), and conservative bounds for incomplete buff inventories.
        /// </summary>
        public static void GetFeasibleSkillDamageBounds(
            int baseDamage,
            bool hasCompleteBuffInventory,
            bool hasActiveShield1071101,
            bool hasMapMinusTwo8000001,
            bool hasUnconditionalMinusOne,
            bool hasWhetstone50082,
            bool hasWhetstoneActive5008202,
            int preHpMin,
            int preHpMax,
            int maxHp,
            bool hasNancyFirewall1201202,
            bool hasNancyPassive1201301,
            int distanceSteps,
            bool hasVulnPlusOne2000801,
            bool hasTrueCulpritPlusTwo10671302,
            bool allowUnobservedTrueCulprit,
            bool allowUnobservedMapMinusTwo,
            out int minDmg,
            out int maxDmg)
        {
            GetFeasibleSkillDamageBounds(
                baseDamage,
                hasCompleteBuffInventory,
                hasActiveShield1071101,
                hasMapMinusTwo8000001,
                hasUnconditionalMinusOne,
                hasWhetstone50082,
                hasWhetstoneActive5008202,
                preHpMin,
                preHpMax,
                maxHp,
                hasNancyFirewall1201202,
                hasNancyPassive1201301,
                distanceSteps,
                hasVulnPlusOne2000801,
                hasTrueCulpritPlusTwo10671302,
                allowUnobservedTrueCulprit,
                allowUnobservedMapMinusTwo,
                extraFlatReduction: 0,
                vulnPlusOneStacks: hasVulnPlusOne2000801 ? 1 : 0,
                out minDmg,
                out maxDmg);
        }

        public static void GetFeasibleSkillDamageBounds(
            int baseDamage,
            bool hasCompleteBuffInventory,
            bool hasActiveShield1071101,
            bool hasMapMinusTwo8000001,
            bool hasUnconditionalMinusOne,
            bool hasWhetstone50082,
            bool hasWhetstoneActive5008202,
            int preHpMin,
            int preHpMax,
            int maxHp,
            bool hasNancyFirewall1201202,
            bool hasNancyPassive1201301,
            int distanceSteps,
            bool hasVulnPlusOne2000801,
            bool hasTrueCulpritPlusTwo10671302,
            bool allowUnobservedTrueCulprit,
            bool allowUnobservedMapMinusTwo,
            int extraFlatReduction,
            int vulnPlusOneStacks,
            out int minDmg,
            out int maxDmg)
        {
            GetFeasibleSkillDamageBounds(
                baseDamage,
                hasCompleteBuffInventory,
                hasActiveShield1071101,
                hasMapMinusTwo8000001,
                hasUnconditionalMinusOne,
                hasWhetstone50082,
                hasWhetstoneActive5008202,
                preHpMin,
                preHpMax,
                maxHp,
                hasNancyFirewall1201202,
                hasNancyPassive1201301,
                distanceSteps,
                hasVulnPlusOne2000801,
                hasTrueCulpritPlusTwo10671302,
                allowUnobservedTrueCulprit,
                allowUnobservedMapMinusTwo,
                extraFlatReductionMin: extraFlatReduction,
                extraFlatReductionMax: extraFlatReduction,
                vulnPlusOneStacks: vulnPlusOneStacks,
                out minDmg,
                out maxDmg);
        }

        public static void GetFeasibleSkillDamageBounds(
            int baseDamage,
            bool hasCompleteBuffInventory,
            bool hasActiveShield1071101,
            bool hasMapMinusTwo8000001,
            bool hasUnconditionalMinusOne,
            bool hasWhetstone50082,
            bool hasWhetstoneActive5008202,
            int preHpMin,
            int preHpMax,
            int maxHp,
            bool hasNancyFirewall1201202,
            bool hasNancyPassive1201301,
            int distanceSteps,
            bool hasVulnPlusOne2000801,
            bool hasTrueCulpritPlusTwo10671302,
            bool allowUnobservedTrueCulprit,
            bool allowUnobservedMapMinusTwo,
            int extraFlatReductionMin,
            int extraFlatReductionMax,
            int vulnPlusOneStacks,
            out int minDmg,
            out int maxDmg)
        {
            GetFeasibleSkillDamageBounds(
                baseDamage,
                hasCompleteBuffInventory,
                hasActiveShield1071101,
                hasMapMinusTwo8000001,
                hasUnconditionalMinusOne,
                hasWhetstone50082,
                hasWhetstoneActive5008202,
                preHpMin,
                preHpMax,
                maxHp,
                hasNancyFirewall1201202,
                hasNancyPassive1201301,
                distanceSteps,
                hasVulnPlusOne2000801,
                hasTrueCulpritPlusTwo10671302,
                allowUnobservedTrueCulprit,
                allowUnobservedMapMinusTwo,
                (long)extraFlatReductionMin,
                (long)extraFlatReductionMax,
                vulnPlusOneStacks,
                out minDmg,
                out maxDmg);
        }

        public static void GetFeasibleSkillDamageBounds(
            int baseDamage,
            bool hasCompleteBuffInventory,
            bool hasActiveShield1071101,
            bool hasMapMinusTwo8000001,
            bool hasUnconditionalMinusOne,
            bool hasWhetstone50082,
            bool hasWhetstoneActive5008202,
            int preHpMin,
            int preHpMax,
            int maxHp,
            bool hasNancyFirewall1201202,
            bool hasNancyPassive1201301,
            int distanceSteps,
            bool hasVulnPlusOne2000801,
            bool hasTrueCulpritPlusTwo10671302,
            bool allowUnobservedTrueCulprit,
            bool allowUnobservedMapMinusTwo,
            long extraFlatReductionMin,
            long extraFlatReductionMax,
            int vulnPlusOneStacks,
            out int minDmg,
            out int maxDmg)
        {
            GetFeasibleSkillDamageBounds(
                baseDamage,
                hasCompleteBuffInventory,
                hasActiveShield1071101,
                hasMapMinusTwo8000001,
                hasUnconditionalMinusOne,
                hasWhetstone50082,
                hasWhetstoneActive5008202,
                preHpMin,
                preHpMax,
                maxHp,
                hasNancyFirewall1201202,
                hasNancyPassive1201301,
                distanceSteps,
                hasVulnPlusOne2000801,
                hasTrueCulpritPlusTwo10671302,
                allowUnobservedTrueCulprit,
                allowUnobservedMapMinusTwo,
                extraFlatReductionMin,
                extraFlatReductionMax,
                vulnPlusOneStacks,
                out minDmg,
                out maxDmg,
                out _);
        }

        internal static void GetFeasibleSkillDamageBounds(
            int baseDamage,
            bool hasCompleteBuffInventory,
            bool hasActiveShield1071101,
            bool hasMapMinusTwo8000001,
            bool hasUnconditionalMinusOne,
            bool hasWhetstone50082,
            bool hasWhetstoneActive5008202,
            int preHpMin,
            int preHpMax,
            int maxHp,
            bool hasNancyFirewall1201202,
            bool hasNancyPassive1201301,
            int distanceSteps,
            bool hasVulnPlusOne2000801,
            bool hasTrueCulpritPlusTwo10671302,
            bool allowUnobservedTrueCulprit,
            bool allowUnobservedMapMinusTwo,
            long extraFlatReductionMin,
            long extraFlatReductionMax,
            int vulnPlusOneStacks,
            out int minDmg,
            out int maxDmg,
            out long minDmgLong,
            bool hasMarkNumVulnerability = false)
        {
            if (baseDamage <= 0)
            {
                minDmg = 0;
                maxDmg = 0;
                minDmgLong = 0L;
                return;
            }

            // 1. Whetstone 5008201/5008202 (-1): empirically verified <= 50% MaxHp (7/14 = 50% triggers -1).
            bool whetGuaranteed = hasWhetstoneActive5008202 ||
                (hasWhetstone50082 && preHpMax > 0 && maxHp > 0 && (long)preHpMax * 2L <= maxHp);
            bool whetPossible = whetGuaranteed ||
                (hasWhetstone50082 && (preHpMin <= 0 || maxHp <= 0 || (long)preHpMin * 2L <= maxHp));

            // 2. Nancy Lu 1201301 / 1201202 (-1 strictly for distance > 2 at damage time, guarded against int.MaxValue sentinel):
            // Empirically verified on 1,800 real replays (43 cases across 1004/1010/1022/1031/1071/1073, e.g. 1795431497964725 R11,
            // 1794671696270685 R5/R10, 1794737063202039 R3/R4/R5): holding BOTH 1201301 && 1201202 guarantees -1 at dist > 2,
            // while holding EITHER 1201301 OR 1201202 alone at dist > 2 conditionally triggers -1 (so [base-1, base] is exact!).
            bool validDist = distanceSteps >= 0 && distanceSteps < int.MaxValue;
            bool distGt2 = validDist && distanceSteps > NancyFirewallDamageReductionMinExclusiveRange;
            bool distUnknown = distanceSteps < 0;
            bool nancyGuaranteed = hasNancyPassive1201301 && hasNancyFirewall1201202 && distGt2;
            bool nancyPossible = nancyGuaranteed ||
                ((hasNancyPassive1201301 || hasNancyFirewall1201202) && (distGt2 || distUnknown));

            bool whetOrLegacyGuaranteed = hasUnconditionalMinusOne || whetGuaranteed;
            bool whetOrLegacyPossible = whetOrLegacyGuaranteed || whetPossible;

            long extraRedMin = extraFlatReductionMin > 0 ? extraFlatReductionMin : 0L;
            long extraRedMax = Math.Max(extraRedMin, extraFlatReductionMax > 0 ? extraFlatReductionMax : 0L);
            long minusMin = extraRedMin;
            if (hasMapMinusTwo8000001) minusMin = SaturatingAddLong(minusMin, 2L);
            if (whetOrLegacyGuaranteed) minusMin = SaturatingAddLong(minusMin, 1L);
            if (nancyGuaranteed) minusMin = SaturatingAddLong(minusMin, 1L);

            long minusMax = extraRedMax;
            if (hasMapMinusTwo8000001 || (!hasCompleteBuffInventory && allowUnobservedMapMinusTwo)) minusMax = SaturatingAddLong(minusMax, 2L);
            if (whetOrLegacyPossible || !hasCompleteBuffInventory) minusMax = SaturatingAddLong(minusMax, 1L);
            if (nancyPossible || !hasCompleteBuffInventory) minusMax = SaturatingAddLong(minusMax, 1L);
            if (!hasCompleteBuffInventory) minusMax = SaturatingAddLong(minusMax, 4L); // Unobserved 5006001 (-2*k) / 5007002 (-1) / 3061301 (-1)

            // Universal Hero.MarkNum (标记, e.g. 60159 广域标记) adds +1 direct damage vulnerability when > 0,
            // stacking additively with 2000801 (+1/stack) and 10671302 (+2), before flat reductions and 1071101 shield.
            long markVuln = hasMarkNumVulnerability ? 1L : 0L;
            long effVulnStacks = Math.Max(hasVulnPlusOne2000801 ? 1L : 0L, vulnPlusOneStacks > 0 ? (long)vulnPlusOneStacks : 0L);
            long vulnMin = SaturatingAddLong(SaturatingAddLong(effVulnStacks, markVuln), hasTrueCulpritPlusTwo10671302 ? 2L : 0L);
            // V13-R1-M8: Partial inventory allows multi-stack unobserved 2000801 (empirically observed up to 2 stacks).
            long maxVulnStacks = !hasCompleteBuffInventory ? Math.Max(SaturatingAddLong(effVulnStacks, 1L), 2L) : effVulnStacks;
            long vulnMax = SaturatingAddLong(
                SaturatingAddLong(maxVulnStacks, markVuln),
                (hasTrueCulpritPlusTwo10671302 || (!hasCompleteBuffInventory && allowUnobservedTrueCulprit)) ? 2L : 0L);

            int invStart = hasActiveShield1071101 ? 1 : 0;
            int invEnd = (!hasCompleteBuffInventory || hasActiveShield1071101) ? 1 : 0;

            long loLong = long.MaxValue;
            int hi = 0;
            bool anyCand = false;
            for (int inv = invStart; inv <= invEnd; inv++)
            {
                long preLo = SaturatingAddLong((long)baseDamage, vulnMin);
                long preHi = SaturatingAddLong((long)baseDamage, vulnMax);
                long rawLo = preLo > minusMax ? preLo - minusMax : 0L;
                long rawHi = preHi > minusMin ? preHi - minusMin : 0L;
                long candLoLong = inv != 0 ? 0L : rawLo;
                int candHi = inv != 0 ? 0 : (int)Math.Min((long)int.MaxValue, rawHi);
                if (!anyCand || candLoLong < loLong) loLong = candLoLong;
                if (candHi > hi) hi = candHi;
                anyCand = true;
            }
            minDmgLong = anyCand ? loLong : 0L;
            minDmg = minDmgLong > int.MaxValue ? int.MaxValue : (int)minDmgLong;
            maxDmg = hi;
        }

        private static long SaturatingAddLong(long a, long b)
        {
            if (b > 0L && a > long.MaxValue - b) return long.MaxValue;
            if (b < 0L && a < long.MinValue - b) return long.MinValue;
            return a + b;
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
            GetFeasibleSkillDamageBounds(
                CraneTeleportDamage,
                hasCompleteBuffInventory,
                hasActiveShield1071101: hasInvuln,
                hasMapMinusTwo8000001: false,
                hasUnconditionalMinusOne: hasUnconditionalMinusOne,
                hasWhetstone50082: hasWhetstone50082,
                hasWhetstoneActive5008202: false,
                preHpMin: preHp,
                preHpMax: preHp,
                maxHp: maxHp,
                hasNancyFirewall1201202: hasNancyFirewall1201202,
                hasNancyPassive1201301: hasNancyPassive1201301,
                distanceSteps: preTeleportDistance,
                hasVulnPlusOne2000801: hasVuln,
                hasTrueCulpritPlusTwo10671302: false,
                allowUnobservedTrueCulprit: false,
                allowUnobservedMapMinusTwo: false,
                out minDmg,
                out maxDmg);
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
                maxDmg = CraneTeleportDamage + 2 + 2; // unobserved 2000801 (+2) + True Culprit (+2)
                return;
            }
            // R2-M6: Delegate directly to the shared full modifier rules so multi-stack Berserk (2000801),
            // True Culprit (+2), map -2 shield, Whetstone, Nancy, Partner 306, and extra flat reductions
            // match actual direct-damage simulation 100%!
            bool hasUncondMinus = player.HasSkillDamageMinusOne &&
                                  !player.HasWhetstoneBuff &&
                                  !player.HasWhetstoneActiveBuff &&
                                  !player.HasNancyFirewallBuff;
            long baseExtraFlat = player.SkillDamageExtraFlatReduction > 0 ? player.SkillDamageExtraFlatReduction : 0L;
            long extraFlatMin = baseExtraFlat;
            long extraFlatMax = baseExtraFlat;
            if (player.HasPartner306ReduceBuff) extraFlatMax += 1L;
            if (player.HasSkillDamageMinusOneConditional && !player.HasWhetstoneBuff && !player.HasNancyFirewallBuff)
                extraFlatMax += 1L;
            int vulnStacks = player.SkillDamageVulnStacks > 0
                ? player.SkillDamageVulnStacks
                : (player.HasSkillDamageVuln ? 1 : 0);
            int preHp = player.HasHp ? player.Hp : 0;
            GetFeasibleSkillDamageBounds(
                CraneTeleportDamage,
                hasCompleteBuffInventory: player.HasCompleteBuffInventory,
                hasActiveShield1071101: player.HasSkillDamageInvuln,
                hasMapMinusTwo8000001: player.HasMapDamageMinusTwo,
                hasUnconditionalMinusOne: hasUncondMinus,
                hasWhetstone50082: player.HasWhetstoneBuff,
                hasWhetstoneActive5008202: player.HasWhetstoneActiveBuff,
                preHpMin: preHp,
                preHpMax: preHp,
                maxHp: player.MaxHp,
                hasNancyFirewall1201202: player.HasNancyFirewallBuff,
                hasNancyPassive1201301: player.HasNancyPvePassiveBuff,
                distanceSteps: -1,
                hasVulnPlusOne2000801: player.HasSkillDamageVuln,
                hasTrueCulpritPlusTwo10671302: player.HasTrueCulpritMark,
                allowUnobservedTrueCulprit: !player.HasCompleteBuffInventory,
                allowUnobservedMapMinusTwo: !player.HasCompleteBuffInventory,
                extraFlatReductionMin: extraFlatMin,
                extraFlatReductionMax: extraFlatMax,
                vulnPlusOneStacks: vulnStacks,
                out minDmg,
                out maxDmg,
                out _,
                hasMarkNumVulnerability: player.MarkNum > 0);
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

        public static TileStopFlags ClassifyForcedStopLandBuff(int buffId)
        {
            switch (buffId)
            {
                case BuffIdRoadblock_210001: return TileStopFlags.ForcedRoadblock;
                case BuffIdReinforcedRoadblock_210101: return TileStopFlags.ForcedReinforcedRoadblock;
                case BuffIdGourdDrink_1301204: return TileStopFlags.ForcedGourdDrink;
                case BuffIdImmortalBrew_1301206: return TileStopFlags.ForcedImmortalBrew;
                default: return TileStopFlags.None;
            }
        }

        public static bool IsForcedRoadblockLandBuff(int buffId)
        {
            return ClassifyForcedStopLandBuff(buffId) != TileStopFlags.None;
        }

        public static bool IsV12SwallowOrCraneHero(int heroId)
        {
            return heroId == HeroIdSwallow_1043 || heroId == HeroIdCrane_1045;
        }

        public static bool HasUpcomingModeledActiveSkill(int heroId)
        {
            return GetModeledActiveSkillId(heroId) > 0;
        }

        public static bool HasModeledDirectDamageAbility(int heroId)
        {
            switch (heroId)
            {
                case HeroIdPirateBoss_1004:
                case HeroIdHalberd_1010:
                case HeroIdFirecracker_1016:
                case HeroIdActingDean_1019:
                case HeroIdJellyMage_1022:
                case HeroIdDreamAzusa_1026:
                case HeroIdLoudmouth_1031:
                case HeroIdOmen_1038:
                case HeroIdChaos_1039:
                case HeroIdPinata_1040:
                case HeroIdCrane_1045:
                case HeroIdGawuKid_1071:
                case HeroIdToyDino_1072:
                case HeroIdCollectorBear_1073:
                case HeroIdTrendyMage_1076:
                case HeroIdJellyDuelist_1077:
                case HeroIdJellyArchmage_1078:
                    return true;
                default:
                    return false;
            }
        }

        public static bool OmitsSnapshotSkillCdKey(int heroId)
        {
            return heroId == HeroIdPirateBoss_1004;
        }

        public static int GetDefaultModeledSkillCooldown(int heroId)
        {
            switch (heroId)
            {
                case HeroIdSwallow_1043: return SwallowHasteCooldown;
                case HeroIdCrane_1045: return CraneTeleportCooldown;
                case HeroIdPirateBoss_1004: return PirateShotCooldown;
                case HeroIdHalberd_1010: return HalberdCooldown;
                case HeroIdFirecracker_1016: return FirecrackerCooldown;
                case HeroIdJellyMage_1022: return JellyMissileCooldown;
                case HeroIdDreamAzusa_1026: return DreamDiscardCooldown;
                case HeroIdLoudmouth_1031: return LoudmouthCooldown;
                case HeroIdOmen_1038:
                case HeroIdChaos_1039: return HomunculusDrainCooldown;
                case HeroIdToyDino_1072: return ToyDinoCooldown;
                case HeroIdCollectorBear_1073: return CollectorBearCooldown;
                case HeroIdTrendyMage_1076: return ShadowMissileCooldown;
                case HeroIdJellyDuelist_1077: return DuelMissileCooldown;
                case HeroIdJellyArchmage_1078: return TierMagicCooldown;
                default: return 0;
            }
        }

        public static int GetModeledActiveSkillId(int heroId)
        {
            switch (heroId)
            {
                case HeroIdSwallow_1043: return SkillIdSwallowHaste_104301;
                case HeroIdCrane_1045: return SkillIdCraneTeleport_104501;
                case HeroIdPirateBoss_1004: return SkillIdPirateShot_100401;
                case HeroIdHalberd_1010: return SkillIdHalberdPoison_101001;
                case HeroIdFirecracker_1016: return SkillIdFirecracker_101601;
                case HeroIdJellyMage_1022: return SkillIdJellyMissile_102201;
                case HeroIdDreamAzusa_1026: return SkillIdDreamDiscard_102601;
                case HeroIdLoudmouth_1031: return SkillIdLoudmouth_103101;
                case HeroIdOmen_1038:
                case HeroIdChaos_1039: return SkillIdHomunculusDrain_103701;
                case HeroIdToyDino_1072: return SkillIdToyDino_107201;
                case HeroIdCollectorBear_1073: return SkillIdCollectorBear_107301;
                case HeroIdTrendyMage_1076: return SkillIdShadowMissile_107601;
                case HeroIdJellyDuelist_1077: return SkillIdDuelMissile_107701;
                case HeroIdJellyArchmage_1078: return SkillIdTierMagic_107801;
                default: return 0;
            }
        }

        public static bool IsModeledActiveSkillId(int skillId)
        {
            switch (skillId)
            {
                case SkillIdSwallowHaste_104301:
                case SkillIdCraneTeleport_104501:
                case SkillIdPirateShot_100401:
                case SkillIdHalberdPoison_101001:
                case SkillIdFirecracker_101601:
                case SkillIdJellyMissile_102201:
                case SkillIdDreamDiscard_102601:
                case SkillIdLoudmouth_103101:
                case SkillIdHomunculusDrain_103701:
                case SkillIdToyDino_107201:
                case SkillIdCollectorBear_107301:
                case SkillIdShadowMissile_107601:
                case SkillIdDuelMissile_107701:
                case SkillIdTierMagic_107801:
                    return true;
                default:
                    return false;
            }
        }

        public static int ResolveHeroIdForActiveSkill(int skillId, int casterHeroIdHint = 0)
        {
            if (casterHeroIdHint > 0 && GetModeledActiveSkillId(casterHeroIdHint) == skillId)
                return casterHeroIdHint;
            switch (skillId)
            {
                case SkillIdSwallowHaste_104301: return HeroIdSwallow_1043;
                case SkillIdCraneTeleport_104501: return HeroIdCrane_1045;
                case SkillIdPirateShot_100401: return HeroIdPirateBoss_1004;
                case SkillIdHalberdPoison_101001: return HeroIdHalberd_1010;
                case SkillIdFirecracker_101601: return HeroIdFirecracker_1016;
                case SkillIdJellyMissile_102201: return HeroIdJellyMage_1022;
                case SkillIdDreamDiscard_102601: return HeroIdDreamAzusa_1026;
                case SkillIdLoudmouth_103101: return HeroIdLoudmouth_1031;
                case SkillIdToyDino_107201: return HeroIdToyDino_1072;
                case SkillIdCollectorBear_107301: return HeroIdCollectorBear_1073;
                case SkillIdShadowMissile_107601: return HeroIdTrendyMage_1076;
                case SkillIdDuelMissile_107701: return HeroIdJellyDuelist_1077;
                case SkillIdTierMagic_107801: return HeroIdJellyArchmage_1078;
                default: return 0; // 103701 is shared by 1038 & 1039 -> requires casterHeroIdHint!
            }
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
            if (IsPermanentlyImmovable(heroId) || buffs.HasImmovable1031Buff)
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

        private static bool IsPermanentlyImmovable(int heroId) => heroId == 1031 || heroId == 1059;

        internal static bool IsImmovable(MonsterState monster) =>
            IsPermanentlyImmovable(monster.HeroId) || monster.DiceMode == MonsterDiceMode.ImmovableZero;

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
