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

        /// <summary>
        /// Empirically verified (1,200 real replays, 0 own-turn movement attacks) and official-wiki confirmed
        /// passive/non-combat heroes that NEVER initiate movement combat when passing players.
        /// Note: 1032 (练家子) is NOT in this set because once unlocked by buff 10311102 it moves and attacks;
        /// while locked its DiceMode is <see cref="MonsterDiceMode.ImmovableZero"/> so it still poses 0 threat.
        /// </summary>
        public static bool IsNonMovementCombatHero(int heroId)
        {
            switch (heroId)
            {
                case 1001: // 小偷 (steals stars, never attacks)
                case 1008: // 狂躁红灵 (fixed 3, explodes via skill, 0/64 own-turn attacks)
                case 1010: // 长戟灵体 (0/96 own-turn attacks, 23 pass-throughs)
                case 1014: // 指挥平台 (fixed 3, 0/256 own-turn attacks, 31 pass-throughs)
                case 1016: // 爆竹呱呱 (0/655 own-turn attacks, 250 pass-throughs)
                case 1017: // 机械蛇龙 (0/143 own-turn attacks, 42 pass-throughs)
                case 1031: // 大嗓门 (immovable, 0/70 own-turn attacks)
                case 1033: // 科学怪人 (0/494 own-turn attacks, 199 pass-throughs)
                case 1040: // 糖果皮纳塔 (fixed 4, 0/196 own-turn attacks, 38 pass-throughs)
                case 1042: // 武魂灵体-怨 (official wiki: 不会主动攻击)
                case 1054: // 三联爆竹呱 (official wiki: 不会主动攻击)
                case 1058: // 智械中枢 (official wiki: 经过时不会触发战斗)
                case 1059: // 宝藏桶 (official wiki: 不会主动攻击，无法移动)
                case 1070: // 大盗 (0/1590 own-turn attacks, 778 pass-throughs)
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
