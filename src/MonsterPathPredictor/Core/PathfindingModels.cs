using System;
using System.Collections.Generic;
using System.Globalization;

namespace MonsterPathPredictor.Core
{
    public enum SkillMoveKind
    {
        None = 0,
        /// <summary>垃圾桶/垃圾箱(Z3000) 拉过来：普通格方向随机，岔路口一定走红。</summary>
        TrashcanPull = 1,
        /// <summary>雪莉(橘雪莉) 扔出去：普通格方向随机，岔路口随机朝一个方向（不看红蓝）。</summary>
        ShirleyThrow = 2,
        /// <summary>玲玲(娇玲玲) 推开：普通格跟玲玲推的方向，岔路口有红走红没红走蓝。</summary>
        LinglingPush = 3
    }

    /// <summary>
    /// Controls how the X-step forecast behaves after passing a tile occupied by a living, targetable player.
    /// </summary>
    public enum PostCombatMode
    {
        /// <summary>
        /// Strict replay-verified guide behavior ("之后再遇岔，看当时站位"):
        /// marks the combat tile, continues drawing subsequent steps with a distinct muted continuation style,
        /// and evaluates subsequent forks using living player positions.
        /// </summary>
        ContinueByGuide = 0,

        /// <summary>
        /// Truncates the forecast immediately at the first tile where the monster encounters a living player.
        /// </summary>
        StopAtFirstCombat = 1,

        /// <summary>
        /// After encountering a player once, treats subsequent forks in this forecast as non-targeting (Red > Blue).
        /// </summary>
        RedBlueAfterCombat = 2
    }

    public enum ForkReasonKind
    {
        ForkStartRed,
        ForkStartBlue,
        PostCombatRed,
        PostCombatBlue,
        SpawnDirection,
        CurrentFacing,
        TauntChase,
        MarkedTargetChase,
        SkillTrashcanRed,
        SkillShirleyRandom,
        SkillLinglingRedBlue,
        SkillLinglingPushDir,
        SkillNormalRandom,
        MidForkChasePlayer,
        MidForkMultiShortestPath,
        MidForkAllUTurnFallback,
        MidForkNoTargetFallback,
        UnknownFacingSplit,
        Mixed
    }

    public sealed class MonsterState
    {
        public long MonsterId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public int HeroId { get; set; }
        public int Hp { get; set; }
        public int MaxHp { get; set; }
        /// <summary>False when current HP could not be read, preventing display of invented 0/max HP.</summary>
        public bool HasHp { get; set; } = true;
        public bool IsNormalAggressive { get; set; } = true;
        public bool IsThief { get; set; }
        public int ActionWeight { get; set; }
        /// <summary>1-based monotonic spawn sequence within the match (handles 100k -> 1 MonsterId wraparound).</summary>
        public int SpawnSequence { get; set; }
        /// <summary>
        /// 1-based append order for monsters spawned AFTER the current round's monster action queue froze
        /// (0 = normal ranked cohort sorted by ActionWeight ASC; &gt;0 = mid-monster-phase reinforcement appended
        /// to the tail of the current round's unacted queue, sorted by TailAppendOrder ASC).
        /// </summary>
        public int TailAppendOrder { get; set; }
        /// <summary>
        /// True when this monster spawned during round-closing deployments after all current-round monsters
        /// finished acting; it does not act in the closing round and joins next round's ranked cohort.
        /// </summary>
        public bool DeferredToNextRound { get; set; }
        /// <summary>Persistent per-match ordinal within monsters sharing the same Name (0 = unset).</summary>
        public int NameOrdinal { get; set; }
        /// <summary>True once two or more monsters with this Name existed in the match, preserving suffixes like "Slime 1".</summary>
        public bool NameGroupDisambiguated { get; set; }
        /// <summary>1-based live action-order rank in the sorted monster list.</summary>
        public int ActionOrderRank { get; set; }
        /// <summary>True when this monster is the active turn actor right now.</summary>
        public bool IsCurrentlyActing { get; set; }
        /// <summary>True when this monster already completed its turn in the current round.</summary>
        public bool HasActedThisRound { get; set; }

        public int CurrentLandId { get; set; } = -1;
        public int FromLandId { get; set; } = -1;
        public int[] FrontNodeIds { get; set; } = Array.Empty<int>();
        public int CanStep { get; set; }

        public bool IsCurrentlyMovingMidTurn { get; set; }
        /// <summary>True when the monster has already moved or taken mid-turn action during this turn (distinguishes turn-start from post-combat fork pause).</summary>
        public bool HasStartedMovingThisTurn { get; set; }
        /// <summary>False when live player positions or turn-start anchor are not yet confirmed, preventing premature planner boss-lock inference.</summary>
        public bool BossLockInferenceReady { get; set; } = true;
        /// <summary>Tile where the monster started its current turn (-1 if unknown / turn has not started yet).</summary>
        public int TurnStartLandId { get; set; } = -1;
        public bool JustFoughtOnCurrentFork { get; set; }
        public bool HasLaunchedFightThisTurn { get; set; }
        /// <summary>Combat or theft on this tile. Null for snapshots with only turn-wide evidence.</summary>
        public bool? EncounterOnCurrentLand { get; set; }
        internal bool HasEncounteredThisTurn =>
            HasLaunchedFightThisTurn || JustFoughtOnCurrentFork || EncounterOnCurrentLand == true;
        public bool JustSpawnedOnFork { get; set; }

        public bool IsTaunted { get; set; }
        public long TauntTargetPlayerId { get; set; }

        /// <summary>
        /// Library (82016) Warden (1067, before true culprit reveal) and Guard (1068, before 5 dmg / buff 10681202):
        /// only pursues and attacks players with CrimeNum &gt; 0, and does not cascade past a behind nearest culprit.
        /// </summary>
        public bool RequiresCrimeTarget { get; set; }

        /// <summary>
        /// Magic Academy (82012) / Stadium (83001) Academy Security Officer (1018):
        /// prioritizes players marked with 【问题学生】 (buff 2101001) and may reverse at turn start to chase them.
        /// </summary>
        public bool ChasesProblemStudent { get; set; }

        /// <summary>
        /// Garden Courtyard (82015) Bronze Mandarin Duck (1047):
        /// prioritizes players marked with buff 10470101 and may reverse at turn start to chase them.
        /// </summary>
        public bool ChasesMandarinDuckMark { get; set; }

        /// <summary>
        /// Server-synchronized Hero.BossTargetId locked onto 1018 (学院安全官) or 1047 (铜盏鸳鸯).
        /// Once locked, persists across turns (even if mark expires or target dies) and allows U-turns
        /// until this monster fights its locked/marked target.
        /// </summary>
        public long BossTargetPlayerId { get; set; }

        /// <summary>
        /// True when a 1018/1047 monster already fought its locked BossTargetId or a marked target during
        /// the current turn, suppressing further marked/BossTargetId chasing for the remainder of the turn.
        /// </summary>
        public bool BossTargetClearedThisTurn { get; set; }

        public SkillMoveKind SkillMoveKind { get; set; } = SkillMoveKind.None;
        public int SkillMovePushDirectionLandId { get; set; } = -1;
        public int SkillMovePushFromLandId { get; set; } = -1;

        /// <summary>Additive movement-step bonus from speed buffs (BattleProperty.ExtraAddMovePoint / 1040 AddMove).</summary>
        public int ExtraAddMovePoint { get; set; }
        /// <summary>Subtractive movement-step penalty from slow debuffs (BattleProperty.ExtraMinusMovePoint / 1040 AddMove).</summary>
        public int ExtraMinusMovePoint { get; set; }
        /// <summary>Verified dice/step rule for this monster's movement roll.</summary>
        public MonsterDiceMode DiceMode { get; set; } = MonsterDiceMode.StandardUniform1To10;
        /// <summary>
        /// Explicit combat-initiation capability independent of broad MonsterType and movement capability.
        /// False for verified passive/pass-through monsters (e.g. 1014 指挥平台, 1040 糖果皮纳塔, 1070 大盗).
        /// </summary>
        public bool InitiatesMovementCombat { get; set; } = true;
        /// <summary>
        /// True when a phase-dependent boss (e.g. 1004 海盗王嘎呜) is confirmed dormant/asleep
        /// via <c>BossSleepS2C</c> and cannot move or initiate movement combat until awakened (D3-H8).
        /// </summary>
        public bool IsDormantSleeping { get; set; }
        /// <summary>
        /// True when combat-critical fields (e.g. incomplete buff inventory for 1032/1068, unknown sleep/wake
        /// phase for 1004, or first unreadable AddMove modifiers) prevent ruling out an attack (D3-H6).
        /// </summary>
        public bool HasUnresolvedCombatState { get; set; }
        /// <summary>True when buff 10430101 (迎宾燕「疾驰」+2 移速) is currently active on this monster.</summary>
        public bool HasSwallowHasteBuff { get; set; }
        /// <summary>True when buff 10481102 (姬梦枫·鸳鸯意识「孤寂」+2 移速) is currently active on this monster.</summary>
        public bool HasLonelyHasteBuff { get; set; }
        /// <summary>True when whether hidden buff 10481102 is held is confirmed (10481102 is omitted from incremental 1040 Buff updates).</summary>
        public bool HasLonelyHasteKnown { get; set; } = true;
        /// <summary>True when this monster's live buff inventory is complete (absence of 10430101 is confirmed).</summary>
        public bool HasCompleteBuffInventory { get; set; } = true;
        /// <summary>Remaining active-skill cooldown in rounds (0 = ready to cast on upcoming turn; -1 = unknown).</summary>
        public int ActiveSkillCooldownRemaining { get; set; } = -1;
        /// <summary>True when <see cref="ActiveSkillCooldownRemaining"/> was verified from spawn/snapshot/cast history.</summary>
        public bool ActiveSkillCooldownKnown { get; set; }
        /// <summary>Active-skill cooldown cap in rounds for F10 monster list display (0 = no displayable active skill CD).</summary>
        public int ActiveSkillCooldownCap { get; set; }
        /// <summary>Live monster ATK used by attack-scaled skills such as 1016 (爆竹呱呱) (-1 = unknown).</summary>
        public int LiveAttack { get; set; } = -1;
        /// <summary>True when <see cref="LiveAttack"/> was verified from live BattleProperty.ATK or protocol 1040 eff.Atk.</summary>
        public bool HasLiveAttack { get; set; }
        /// <summary>True when 1071 (孩子王嘎呜) carries high-difficulty passive buff 10711301 (unconditional &lt;=60% HP 3 dmg).</summary>
        public bool Has1071HighDiffPassive { get; set; }
        /// <summary>Stack count of buff 10781102 (【强化魔法】) on 1078 (果冻大法师): &gt;=2 adds chain lightning, &gt;=5 adds exile.</summary>
        public int EnhancedMagic1078Stacks { get; set; }
        /// <summary>True when 1018 (危机统辖安全官) carries Extreme passive buff 10181201 (「戒严」 end-of-turn ranged challenge).</summary>
        public bool Has1018ExtremeMartialLawPassive { get; set; }
        /// <summary>True when 1019 (众望所归大院长) carries Extreme passive buff 10191201 (「临界反击」 end-of-turn &lt;50% HP lightning).</summary>
        public bool Has1019ExtremeCounterPassive { get; set; }
        /// <summary>True when 1026 (天川真梦梓) took a single hit &gt; 20 dmg this round (passive 102611 disables 102601).</summary>
        public bool ActiveSkillDisabledThisRound { get; set; }
    }

    public sealed class TrackedPlayer
    {
        public long PlayerId { get; set; }
        /// <summary>0-based seat index (0 = P1, 1 = P2, 2 = P3, 3 = P4).</summary>
        public int Slot { get; set; }
        public string Name { get; set; } = string.Empty;
        public int LandId { get; set; } = -1;
        /// <summary>Player's starting/spawn tile ID (<c>Hero.BeBornNodeId</c> / <c>BattlePlayerData.GetBornLandId()</c>; -1 if unknown).</summary>
        public int BornLandId { get; set; } = -1;
        /// <summary>Player hero ID (e.g. 306 for Hannah 3061301 proximity reduction check, 0 = unknown).</summary>
        public int HeroId { get; set; }
        public int Hp { get; set; }
        public int MaxHp { get; set; }
        public bool HasHp { get; set; }
        /// <summary>Live hand-card count for 1026 (天川真梦梓) &lt;4-card check (-1 = unknown).</summary>
        public int HandCardCount { get; set; } = -1;
        /// <summary>True when <see cref="HandCardCount"/> was verified from live CardContainer / snapshot / 1040 eff.Card.</summary>
        public bool HasHandCardCount { get; set; }
        /// <summary>True when holding buff 3050101 (远野汉娜「飘浮魔法」) allowing pass-through over roadblocks.</summary>
        public bool IgnoresRoadblocks { get; set; }
        /// <summary>True when this player's live/protocol buff inventory was completely inspected (R4-H4).</summary>
        public bool HasCompleteBuffInventory { get; set; }
        /// <summary>True when holding an invulnerability buff (1071101) blocking skill damage (R4-H4).</summary>
        public bool HasSkillDamageInvuln { get; set; }
        /// <summary>True when holding an unconditionally active -1 skill-damage reduction (e.g. 5008201 磨刀石 below 50% HP) (R4-H4, R6-H5).</summary>
        public bool HasSkillDamageMinusOne { get; set; }
        /// <summary>True when holding a range/HP-conditional -1 skill-damage reduction (e.g. 1201202+1201301 防火墙, or 5008201 with unknown MaxHp) (R6-H5).</summary>
        public bool HasSkillDamageMinusOneConditional { get; set; }
        /// <summary>True when holding a +1 vulnerability debuff (2000801 狂暴卡) (R4-H4, R6-H5).</summary>
        public bool HasSkillDamageVuln { get; set; }
        /// <summary>Exact instance count of +1 vulnerability debuff 2000801 (stacks per instance).</summary>
        public int SkillDamageVulnStacks { get; set; }
        /// <summary>Additional flat skill-damage reduction (5007002 -1, 1060101/1060102 -1, 5006001 -2*stacks).</summary>
        public int SkillDamageExtraFlatReduction { get; set; }
        /// <summary>True when holding 3061301 (grants -1 skill damage while teammate Hero 306 is alive within &lt;= 4 tiles).</summary>
        public bool HasPartner306ReduceBuff { get; set; }
        /// <summary>True when holding 10671302 (典狱长「真凶」) adding +2 skill damage taken.</summary>
        public bool HasTrueCulpritMark { get; set; }
        /// <summary>True when holding 8000001 (82017 减伤护盾) reducing skill damage by -2.</summary>
        public bool HasMapDamageMinusTwo { get; set; }
        /// <summary>True when holding 5008201 (磨刀石) reducing skill damage by -1 when pre-hit HP &lt; 50% MaxHp.</summary>
        public bool HasWhetstoneBuff { get; set; }
        /// <summary>True when holding 5008202 (磨刀石已激活减伤态).</summary>
        public bool HasWhetstoneActiveBuff { get; set; }
        /// <summary>True when holding 1201202 (南希露防火墙).</summary>
        public bool HasNancyFirewallBuff { get; set; }
        /// <summary>True when holding 1201301 (南希露潜能激发 PVE 被动, dist &gt; 2 减伤 -1).</summary>
        public bool HasNancyPvePassiveBuff { get; set; }
        /// <summary>True when holding 10711103 (孩子王嘎呜「嘎呜的关注」).</summary>
        public bool HasGawuAttentionMark { get; set; }
        /// <summary>True when Hero.ModityNum &gt; 0 (改造, 1038/1039 技能目标).</summary>
        public bool HasRemoldMark { get; set; }
        /// <summary>True when Hero.ModityNum was confirmed from snapshot/protocol (independent of buff inventory completeness, V13-R1-M9).</summary>
        public bool HasModityNum { get; set; }
        public bool IsAlive { get; set; } = true;
        /// <summary>True when the player was explicitly removed via <c>HeroAttrEffect.Disappear</c> (not ordinary HP death).</summary>
        public bool IsConfirmedAbsent { get; set; }
        public bool IsTargetable { get; set; } = true;
        /// <summary>
        /// Underlying game-level skill eligibility (independent of user-configured pursuit exclusions and 1270202
        /// movement-combat stealth, Codex #3). False only when NotSelect, absent, or quarantined.
        /// </summary>
        public bool IsSkillTargetable { get; set; } = true;
        /// <summary>
        /// Whether aggressive monsters can initiate combat with this player on contact.
        /// False for stealth/unchallengeable buffs such as 1270202 (毒苹果隐匿) that still
        /// attract monster pathfinding at forks without triggering combat.
        /// </summary>
        public bool CanBeAttacked { get; set; } = true;
        /// <summary>Player's current stars/gold (-1 = unknown/assume positive for thief steal checks).</summary>
        public int Gold { get; set; } = -1;
        /// <summary>Library (82016) 【罪证】 stack count (buff 10013 / Hero.CrimeNum).</summary>
        public int CrimeNum { get; set; }
        /// <summary>True when raw <see cref="CrimeNum"/> or buff 10013 progress was confirmed from live/cached/snapshot data (Astra R6-3).</summary>
        public bool HasCrimeNum { get; set; } = true;
        /// <summary>True when raw <c>Hero.CrimeNum</c> (not solely buff 10013 progress) was confirmed (Astra v1.4.5 R1 #7).</summary>
        internal bool HasRawCrimeNum { get; set; } = true;
        /// <summary>Magic Academy (82012) / Stadium (83001) 【问题学生】 mark (buff 2101001).</summary>
        public bool HasProblemStudentMark { get; set; }
        /// <summary>Garden Courtyard (82015) Bronze Mandarin Duck mark (buff 10470101).</summary>
        public bool HasMandarinDuckMark { get; set; }
        /// <summary>
        /// True when a hero has positive HP but an unseen hidden animator (e.g. pre-absorbed before late
        /// enablement or hidden across reconnect): suspended from monster targeting &amp; virtual editing
        /// without destroying the user's virtual overrides or undo stack.
        /// </summary>
        public bool IsPresenceQuarantined { get; set; }
        /// <summary>Universal Mark stacks (Hero.MarkNum, 标记, e.g. from 60159 广域标记); adds +1 direct skill damage vulnerability when &gt; 0.</summary>
        public int MarkNum { get; set; }
        /// <summary>True when the player holds breakable Bonnie stealth (Buff 1270202 隐匿), which 107701/101812 forced combat strips.</summary>
        public bool HasUnchallengeableStealth { get; set; }
        /// <summary>True when the player holds non-breakable movement combat immunity (e.g. 3050101 飘浮 or 1030101/1030201 铁处女) that persists across 107701/101812.</summary>
        public bool HasUnbreakableMovementImmunity { get; set; }

        public string SeatTag => "P" + (Slot + 1);

        /// <summary>
        /// R2-H7: Shallow memberwise copy preserving EVERY prediction input field on <see cref="TrackedPlayer"/>
        /// so position overrides and partial merges can never drop v1.3+ buff/card/mark fields.
        /// </summary>
        internal TrackedPlayer Clone() => (TrackedPlayer)MemberwiseClone();

        /// <summary>
        /// R2-H7: Copies all non-position/identity prediction inputs from <paramref name="src"/> onto this instance
        /// in-place so partial roster refreshes preserve object identity while updating every v1.3+ field.
        /// </summary>
        internal void CopyPredictionInputsFrom(TrackedPlayer src)
        {
            if (src == null) return;
            if (src.HeroId > 0) HeroId = src.HeroId;
            if (src.HasHp)
            {
                Hp = src.Hp;
                // R2-H7: Always propagate incoming MaxHp (including 0 = unknown MaxHp on hero swap or partial read)
                // so a stale MaxHp from an earlier hero/frame can NEVER hide Whetstone/KO uncertainty!
                MaxHp = src.MaxHp;
                HasHp = true;
            }
            else
            {
                Hp = 0;
                MaxHp = 0;
                HasHp = false;
            }
            HandCardCount = src.HandCardCount;
            HasHandCardCount = src.HasHandCardCount;
            IgnoresRoadblocks = src.IgnoresRoadblocks;
            HasCompleteBuffInventory = src.HasCompleteBuffInventory;
            HasSkillDamageInvuln = src.HasSkillDamageInvuln;
            HasSkillDamageMinusOne = src.HasSkillDamageMinusOne;
            HasSkillDamageMinusOneConditional = src.HasSkillDamageMinusOneConditional;
            HasSkillDamageVuln = src.HasSkillDamageVuln;
            SkillDamageVulnStacks = src.SkillDamageVulnStacks;
            SkillDamageExtraFlatReduction = src.SkillDamageExtraFlatReduction;
            HasPartner306ReduceBuff = src.HasPartner306ReduceBuff;
            HasTrueCulpritMark = src.HasTrueCulpritMark;
            HasMapDamageMinusTwo = src.HasMapDamageMinusTwo;
            HasWhetstoneBuff = src.HasWhetstoneBuff;
            HasWhetstoneActiveBuff = src.HasWhetstoneActiveBuff;
            HasNancyFirewallBuff = src.HasNancyFirewallBuff;
            HasNancyPvePassiveBuff = src.HasNancyPvePassiveBuff;
            HasGawuAttentionMark = src.HasGawuAttentionMark;
            HasRemoldMark = src.HasRemoldMark;
            HasModityNum = src.HasModityNum;
            IsAlive = src.IsAlive;
            IsConfirmedAbsent = src.IsConfirmedAbsent;
            IsPresenceQuarantined = src.IsPresenceQuarantined;
            IsTargetable = src.IsTargetable;
            IsSkillTargetable = src.IsSkillTargetable;
            CanBeAttacked = src.CanBeAttacked;
            Gold = src.Gold;
            CrimeNum = src.CrimeNum;
            HasCrimeNum = src.HasCrimeNum;
            HasRawCrimeNum = src.HasRawCrimeNum;
            HasProblemStudentMark = src.HasProblemStudentMark;
            HasMandarinDuckMark = src.HasMandarinDuckMark;
            MarkNum = src.MarkNum;
            HasUnchallengeableStealth = src.HasUnchallengeableStealth;
            HasUnbreakableMovementImmunity = src.HasUnbreakableMovementImmunity;
        }
    }

    public sealed class PlanOptions
    {
        public int MaxSteps { get; set; } = 12;
        /// <summary>
        /// Optional branch pruning threshold (0.0 = exact probability conservation, no pruning).
        /// Any probability mass pruned when &gt; 0 is recorded in <see cref="PathPlan.PrunedProbability"/>.
        /// </summary>
        public double MinBranchProbability { get; set; } = 0.0;
        public bool SimulateCombatOnFork { get; set; } = true;
        public PostCombatMode PostCombatMode { get; set; } = PostCombatMode.ContinueByGuide;
    }

    public sealed class ForkExitPrediction
    {
        public int NextLandId { get; set; }
        public double ConditionalProbability { get; set; }
        /// <summary>
        /// Natural logarithm of the conditional exit probability (finite even when ConditionalProbability
        /// underflows IEEE-754 double to 0.0 on extreme 1076+ diamond graphs; NegativeInfinity when unreachable).
        /// </summary>
        public double LogConditionalProbability { get; set; } = double.NegativeInfinity;
        public double CumulativeProbability { get; set; }
        /// <summary>
        /// Natural logarithm of the cumulative exit probability (finite even when CumulativeProbability
        /// underflows IEEE-754 double to 0.0; NegativeInfinity when unreachable).
        /// </summary>
        public double LogCumulativeProbability { get; set; } = double.NegativeInfinity;
        public bool IsGlobalRedArrow { get; set; }

        public bool IsPositiveSupport => ConditionalProbability > 0.0 || !double.IsNegativeInfinity(LogConditionalProbability);

        /// <summary>
        /// True when the parent fork has at least one other positive-support exit.
        /// Prevents a dominant branch that rounds to 1.0 in IEEE-754 double (e.g. 2^54/(2^54+1))
        /// from displaying "100%" alongside a sibling "&lt;0.1%" branch.
        /// </summary>
        public bool HasOtherPositiveExits { get; set; }

        /// <summary>
        /// True when other exits or sibling branches hold positive cumulative probability mass,
        /// preventing a cumulative probability rounded to 1.0 in double precision from formatting as "100%".
        /// </summary>
        public bool HasOtherCumulativeSupport { get; set; }

        public string FormatConditionalPercent() => FormatConditionalPercent(HasOtherPositiveExits ? 2 : 1);

        public string FormatConditionalPercent(int positiveExitCount)
        {
            if (ConditionalProbability <= 0.0 && !double.IsNegativeInfinity(LogConditionalProbability))
                return "<0.1%";
            if (ConditionalProbability >= 1.0 && positiveExitCount > 1)
                return ">99.9%";
            return ProbabilityFormat.Percent(ConditionalProbability);
        }

        public string FormatCumulativePercent()
        {
            if (CumulativeProbability <= 0.0 && !double.IsNegativeInfinity(LogCumulativeProbability))
                return "<0.1%";
            if (CumulativeProbability >= 1.0 && (HasOtherPositiveExits || HasOtherCumulativeSupport))
                return ">99.9%";
            return ProbabilityFormat.Percent(CumulativeProbability);
        }
    }

    public sealed class PredictedFork
    {
        public int ForkLandId { get; set; }
        public int IncomingLandId { get; set; }
        public int StepIndex { get; set; }
        public double ArrivalProbability { get; set; }
        public double LogArrivalProbability { get; set; } = double.NegativeInfinity;
        public bool IsAfterCombat { get; set; }
        public ForkReasonKind ReasonKind { get; set; }
        public string SummaryLabel { get; set; } = string.Empty;
        /// <summary>
        /// True only when the engine mathematically proves all positive exits share exact equal weight
        /// (e.g. exact 1/k uniform split or exact equal rational path-lot weights, never rounded near-ties).
        /// </summary>
        public bool IsExactUniformSplit { get; set; }
        public List<ForkExitPrediction> Exits { get; } = new List<ForkExitPrediction>();

        public bool HasMultipleBranches => Exits.Count > 1;
    }

    public sealed class PredictedEdge
    {
        public int FromLandId { get; set; }
        public int ToLandId { get; set; }
        /// <summary>
        /// Maximum per-step traversal probability across all predicted steps (exact for same-step
        /// branch merges; never inflated above a single looping branch's probability).
        /// </summary>
        public double Probability { get; set; }
        public int EarliestStep { get; set; }
        public bool IsAfterCombat { get; set; }
        /// <summary>
        /// True when this edge has no mathematically 100%-certain step traversal even if its
        /// rounded IEEE-754 double <see cref="Probability"/> equals 1.0 (e.g. a dominant branch
        /// with a tiny positive sibling alternative).
        /// </summary>
        public bool HasNonCertainDominantSplit { get; set; }
        public Dictionary<int, double> StepProbabilities { get; } = new Dictionary<int, double>();
    }

    public sealed class PredictedCombat
    {
        public int LandId { get; set; }
        public int StepIndex { get; set; }
        public double Probability { get; set; }
        public string TargetLabel { get; set; } = string.Empty;
        public bool IsSteal { get; set; }
        public List<long> TargetPlayerIds { get; } = new List<long>();
        public Dictionary<int, double> StepProbabilities { get; } = new Dictionary<int, double>();
    }

    /// <summary>
    /// Immutable first-contact arrival record for a single `(distanceSteps, targetPlayerId)` hit
    /// produced by <see cref="MonsterPathEngine.ComputeFirstContactForLanding"/>.
    /// </summary>
    public readonly struct FirstContactOutcome
    {
        public int DistanceSteps { get; }
        public double PathProbability { get; }
        public double LogPathProbability { get; }
        public bool IsCertain { get; }
        /// <summary>
        /// True when another living combat-eligible player with a lower seat slot shares the target tile.
        /// Empirically verified on 1,200 replays (899/899 = 100.00%): monsters fight ALL stacked defenders
        /// sequentially in ascending seat-slot order unless killed by an earlier defender's counterattack.
        /// </summary>
        public bool HasEarlierStackedDefender { get; }

        public bool HasPositiveSupport => PathProbability > 0.0 || !double.IsNegativeInfinity(LogPathProbability);

        public FirstContactOutcome(
            int distanceSteps,
            double pathProbability,
            double logPathProbability,
            bool isCertain,
            bool hasEarlierStackedDefender)
        {
            DistanceSteps = distanceSteps;
            PathProbability = pathProbability;
            LogPathProbability = logPathProbability;
            IsCertain = isCertain;
            HasEarlierStackedDefender = hasEarlierStackedDefender;
        }
    }

    /// <summary>
    /// Step-level arrival mass for one combat tile encounter group (D6-M1).
    /// </summary>
    public readonly struct EncounterGroupStepOutcome
    {
        public int DistanceSteps { get; }
        public double PathProbability { get; }
        public double LogPathProbability { get; }
        public bool HasPositiveSupport => PathProbability > 0.0 || !double.IsNegativeInfinity(LogPathProbability);

        public EncounterGroupStepOutcome(int distanceSteps, double pathProbability, double logPathProbability)
        {
            DistanceSteps = distanceSteps;
            PathProbability = pathProbability;
            LogPathProbability = logPathProbability;
        }
    }

    /// <summary>
    /// Exact mutually-exclusive probability mass for a single combat tile's defender group
    /// so <see cref="LandingThreatPredictor"/> preserves probability mass across forks and only
    /// applies teammate-KO uncertainty to monsters acting strictly AFTER the encounter (D6-M1).
    /// </summary>
    public sealed class EncounterGroupOutcome
    {
        public IReadOnlyList<long> DefenderIds { get; }
        public IReadOnlyList<EncounterGroupStepOutcome> StepArrivals { get; }
        public bool ContainsTarget { get; }
        public bool HasEarlierStackedDefender { get; }
        public bool HasPostCapArrival { get; }

        public EncounterGroupOutcome(
            IReadOnlyList<long> defenderIds,
            IReadOnlyList<EncounterGroupStepOutcome> stepArrivals,
            bool containsTarget,
            bool hasEarlierStackedDefender,
            bool hasPostCapArrival)
        {
            if (defenderIds == null || defenderIds.Count == 0)
            {
                DefenderIds = Array.Empty<long>();
            }
            else
            {
                var copy = new long[defenderIds.Count];
                for (int i = 0; i < defenderIds.Count; i++) copy[i] = defenderIds[i];
                DefenderIds = new System.Collections.ObjectModel.ReadOnlyCollection<long>(copy);
            }

            if (stepArrivals == null || stepArrivals.Count == 0)
            {
                StepArrivals = Array.Empty<EncounterGroupStepOutcome>();
            }
            else
            {
                var copy = new EncounterGroupStepOutcome[stepArrivals.Count];
                for (int i = 0; i < stepArrivals.Count; i++) copy[i] = stepArrivals[i];
                StepArrivals = new System.Collections.ObjectModel.ReadOnlyCollection<EncounterGroupStepOutcome>(copy);
            }

            ContainsTarget = containsTarget;
            HasEarlierStackedDefender = hasEarlierStackedDefender;
            HasPostCapArrival = hasPostCapArrival;
        }
    }

    /// <summary>
    /// Immutable lightweight first-contact evaluation returned by
    /// <see cref="MonsterPathEngine.ComputeFirstContactForLanding"/>.
    /// Avoids constructing or sorting overlay edges, forks, endpoints, and tile steps,
    /// and freezes all returned collections at the public boundary (D2-L4).
    /// </summary>
    public sealed class FirstContactEvaluation
    {
        public static readonly FirstContactEvaluation Empty = new FirstContactEvaluation(
            Array.Empty<FirstContactOutcome>(),
            Array.Empty<IReadOnlyList<long>>(),
            allPathsHitTarget: false,
            hasUnresolvedHorizon: false,
            encounterGroupOutcomes: Array.Empty<EncounterGroupOutcome>());

        public IReadOnlyList<FirstContactOutcome> TargetHits { get; }
        /// <summary>
        /// Distinct single-encounter defender groups (ordered in ascending seat-slot order)
        /// reachable at this monster's first combat tile, including teammates stacked on the
        /// target tile. Separate fork outcomes remain separate groups so mutually exclusive
        /// branches are never combined into a single turn (D2-H2, D2-H3).
        /// </summary>
        public IReadOnlyList<IReadOnlyList<long>> EncounterDefenderGroups { get; }
        /// <summary>
        /// Per-encounter-tile probability masses for exact branch-preserving multi-monster DP (D6-M1).
        /// </summary>
        public IReadOnlyList<EncounterGroupOutcome> EncounterGroupOutcomes { get; }
        public bool AllPathsHitTarget { get; }
        public bool HasUnresolvedHorizon { get; }

        public FirstContactEvaluation(
            IReadOnlyList<FirstContactOutcome> targetHits,
            IReadOnlyList<IReadOnlyList<long>> encounterDefenderGroups,
            bool allPathsHitTarget,
            bool hasUnresolvedHorizon,
            IReadOnlyList<EncounterGroupOutcome> encounterGroupOutcomes = null)
        {
            if (targetHits == null || targetHits.Count == 0)
            {
                TargetHits = Array.Empty<FirstContactOutcome>();
            }
            else
            {
                var hitsCopy = new FirstContactOutcome[targetHits.Count];
                for (int i = 0; i < targetHits.Count; i++) hitsCopy[i] = targetHits[i];
                TargetHits = new System.Collections.ObjectModel.ReadOnlyCollection<FirstContactOutcome>(hitsCopy);
            }

            if (encounterDefenderGroups == null || encounterDefenderGroups.Count == 0)
            {
                EncounterDefenderGroups = Array.Empty<IReadOnlyList<long>>();
            }
            else
            {
                var groupsCopy = new IReadOnlyList<long>[encounterDefenderGroups.Count];
                for (int i = 0; i < encounterDefenderGroups.Count; i++)
                {
                    var g = encounterDefenderGroups[i];
                    if (g == null || g.Count == 0)
                    {
                        groupsCopy[i] = Array.Empty<long>();
                    }
                    else
                    {
                        var inner = new long[g.Count];
                        for (int j = 0; j < g.Count; j++) inner[j] = g[j];
                        groupsCopy[i] = new System.Collections.ObjectModel.ReadOnlyCollection<long>(inner);
                    }
                }
                EncounterDefenderGroups = new System.Collections.ObjectModel.ReadOnlyCollection<IReadOnlyList<long>>(groupsCopy);
            }

            if (encounterGroupOutcomes == null || encounterGroupOutcomes.Count == 0)
            {
                EncounterGroupOutcomes = Array.Empty<EncounterGroupOutcome>();
            }
            else
            {
                var outcomesCopy = new EncounterGroupOutcome[encounterGroupOutcomes.Count];
                for (int i = 0; i < encounterGroupOutcomes.Count; i++) outcomesCopy[i] = encounterGroupOutcomes[i];
                EncounterGroupOutcomes = new System.Collections.ObjectModel.ReadOnlyCollection<EncounterGroupOutcome>(outcomesCopy);
            }

            AllPathsHitTarget = allPathsHitTarget;
            HasUnresolvedHorizon = hasUnresolvedHorizon;
        }
    }

    public sealed class PredictedEndpoint
    {
        public int LandId { get; set; }
        public int StepIndex { get; set; }
        public double Probability { get; set; }
        public bool IsDeadEnd { get; set; }
        public bool StoppedAtCombat { get; set; }
        public bool IsAfterCombat { get; set; }
        public bool HasNonCertainDominantSplit { get; set; }
    }

    public sealed class PredictedTileStep
    {
        public int LandId { get; set; }
        public int StepIndex { get; set; }
        public List<int> StepIndices { get; } = new List<int>();
        /// <summary>Maximum per-step arrival probability across steps visiting this tile.</summary>
        public double Probability { get; set; }
        public bool IsAfterCombat { get; set; }
        public bool IsEndpoint { get; set; }
        public bool IsDeadEnd { get; set; }
        public bool HasNonCertainDominantSplit { get; set; }
        public Dictionary<int, double> StepProbabilities { get; } = new Dictionary<int, double>();

        public string FormatStepBadge()
        {
            string stepsText = StepIndices.Count > 0
                ? string.Join("/", StepIndices)
                : StepIndex.ToString(CultureInfo.InvariantCulture);

            if (IsDeadEnd) return "终点(" + stepsText + "格)";
            if (IsEndpoint && StepIndex > 0) return stepsText + "格";
            return stepsText;
        }
    }

    public sealed class PathPlan
    {
        public long MonsterId { get; set; }
        public string MonsterName { get; set; } = string.Empty;
        public int StartLandId { get; set; } = -1;
        public int StepsRequested { get; set; }
        public bool IsNormalAggressive { get; set; } = true;
        public string HeadlineNote { get; set; } = string.Empty;
        /// <summary>Total probability mass pruned when <see cref="PlanOptions.MinBranchProbability"/> &gt; 0.</summary>
        public double PrunedProbability { get; set; }

        public List<PredictedEdge> Edges { get; } = new List<PredictedEdge>();
        public List<PredictedFork> Forks { get; } = new List<PredictedFork>();
        public List<PredictedCombat> Combats { get; } = new List<PredictedCombat>();
        public List<PredictedEndpoint> Endpoints { get; } = new List<PredictedEndpoint>();
        public List<PredictedTileStep> TileSteps { get; } = new List<PredictedTileStep>();
    }

    public static class ProbabilityFormat
    {
        public static string Percent(double probability)
        {
            if (double.IsNaN(probability) || probability <= 0.0) return "0%";
            if (probability >= 1.0) return "100%";

            double pct = probability * 100.0;
            double rounded = Math.Round(pct, 1, MidpointRounding.AwayFromZero);
            if (rounded <= 0.0) return "<0.1%";
            if (rounded >= 100.0) return ">99.9%";
            if (Math.Abs(rounded - Math.Round(rounded)) < 0.05)
            {
                return ((int)Math.Round(rounded)).ToString(CultureInfo.InvariantCulture) + "%";
            }
            return rounded.ToString("0.0", CultureInfo.InvariantCulture) + "%";
        }
    }
}
