using System;
using System.Collections.Generic;
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    public sealed class BonnieStealthAndMutatorsTests
    {
        private static BoardGraph BuildLineBoard(int count)
        {
            var nodes = new LandNodeSnapshot[count];
            for (int i = 0; i < count; i++)
            {
                var nbs = new List<int>(2);
                if (i > 0) nbs.Add(i - 1);
                if (i + 1 < count) nbs.Add(i + 1);
                nodes[i] = new LandNodeSnapshot(i, nbs.ToArray());
            }
            return new BoardGraph(nodes);
        }

        private static TrackedPlayer MakePlayer(
            long id, int slot, int landId, int hp = 10, int maxHp = 10, int bornLandId = 0,
            bool problemStudent = false, bool canBeAttacked = true,
            bool stealth = false, bool unbreakableImmunity = false, bool ignoresRoadblocks = false,
            bool invulnShield = false, int markNum = 0, bool vuln20008 = false, bool nancyPassive = false)
        {
            return new TrackedPlayer
            {
                PlayerId = id,
                Slot = slot,
                Name = "P" + (slot + 1),
                LandId = landId,
                BornLandId = bornLandId,
                Hp = hp,
                MaxHp = maxHp,
                HasHp = true,
                IsAlive = true,
                IsTargetable = true,
                IsSkillTargetable = true,
                CanBeAttacked = canBeAttacked,
                HasUnchallengeableStealth = stealth,
                HasUnbreakableMovementImmunity = unbreakableImmunity,
                IgnoresRoadblocks = ignoresRoadblocks,
                HasCompleteBuffInventory = true,
                HasProblemStudentMark = problemStudent,
                HasSkillDamageInvuln = invulnShield,
                MarkNum = markNum,
                HasSkillDamageVuln = vuln20008,
                SkillDamageVulnStacks = vuln20008 ? 1 : 0,
                HasNancyPvePassiveBuff = nancyPassive,
                HasNancyFirewallBuff = nancyPassive,
                HasSkillDamageMinusOneConditional = nancyPassive
            };
        }

        private static MonsterState MakeMonster(
            long id, int heroId, string name, int landId, int rank,
            int hp = 100, int maxHp = 100, bool aggressive = true,
            MonsterDiceMode diceMode = MonsterDiceMode.StandardUniform1To10,
            int cdRem = 0, bool cdKnown = true, bool has1018Passive = false, bool has1019Passive = false)
        {
            return new MonsterState
            {
                MonsterId = id,
                HeroId = heroId,
                Name = name,
                DisplayName = name,
                CurrentLandId = landId,
                ActionOrderRank = rank,
                Hp = hp,
                MaxHp = maxHp,
                HasHp = true,
                IsNormalAggressive = aggressive,
                InitiatesMovementCombat = aggressive && diceMode != MonsterDiceMode.ImmovableZero,
                DiceMode = diceMode,
                ActiveSkillCooldownRemaining = cdRem,
                ActiveSkillCooldownKnown = cdKnown,
                HasCompleteBuffInventory = true,
                Has1018ExtremeMartialLawPassive = has1018Passive,
                Has1019ExtremeCounterPassive = has1019Passive,
                ChasesProblemStudent = heroId == MonsterDiceModel.HeroIdSecurityOfficer_1018
            };
        }

        [Fact]
        public void BonnieStealth_Duelist1077_ForcesCombatBreaksStealth_AndAllows1077OwnWalk()
        {
            var board = BuildLineBoard(12);
            var duelist = MakeMonster(10771, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 0, rank: 1);
            var bonnie = MakePlayer(1, 0, landId: 4, hp: 10, maxHp: 10,
                problemStudent: true, canBeAttacked: false, stealth: true);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            // Verify both direct EvaluateCandidate and session-cached EvaluateCandidates (tests RoutingPlayersKey.CanBeAttackedMask!).
            var sum = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist }, new[] { bonnie }, localPlayerId: 1, candidateLandId: 4, context: ctx);
            var batch = LandingThreatPredictor.EvaluateCandidates(
                board, new[] { duelist }, new[] { bonnie }, localPlayerId: 1, candidateLandIds: new[] { 4 }, context: ctx);

            foreach (var s in new[] { sum, batch[0] })
            {
                Assert.Equal(2, s.TotalDirectDamageMin);
                Assert.Equal(2, s.TotalDirectDamageMax);
                Assert.Equal(2, s.Entries.Count); // 107701 ranged challenge (100%) + 1077 walk dist 4 (70%)
                Assert.Equal(1.0, s.AnyAttackProbability, 6);
                Assert.True(s.IsAnyAttackExactCertain);
                Assert.Equal(1.70, s.ExpectedAttackCount, 4);
                Assert.Equal(1.70, s.ExpectedAttackCountMin, 4);
                Assert.Equal("隐匿会被强制进战破除", s.QualificationNote);
                Assert.Contains("!隐匿会被强制进战破除", s.FullCardText);
            }
        }

        [Fact]
        public void BonnieStealth_Duelist1077_ZeroDmgShieldStillChallengesAndBreaksStealth_LethalDoesNotChallenge()
        {
            var board = BuildLineBoard(12);
            var duelist = MakeMonster(10771, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 0, rank: 1);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            // Shield 1071101 absorbs the 2 skill dmg -> 0 dmg, survives -> STILL challenges & breaks stealth!
            var bonnieShield = MakePlayer(1, 0, landId: 4, hp: 2, maxHp: 10,
                problemStudent: true, canBeAttacked: false, stealth: true, invulnShield: true);
            var sumShield = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist }, new[] { bonnieShield }, localPlayerId: 1, candidateLandId: 4, context: ctx);
            Assert.Equal(0, sumShield.TotalDirectDamageMax);
            Assert.Equal(2, sumShield.Entries.Count);
            Assert.Equal(1.0, sumShield.AnyAttackProbability, 6);
            Assert.Equal(1.70, sumShield.ExpectedAttackCount, 4);
            Assert.Equal("隐匿会被强制进战破除", sumShield.QualificationNote);

            // 2 HP without shield -> 107701 deals 2 lethal dmg -> NO ranged challenge & NO stealth break!
            var bonnieLethal = MakePlayer(1, 0, landId: 4, hp: 2, maxHp: 10,
                problemStudent: true, canBeAttacked: false, stealth: true, invulnShield: false);
            var sumLethal = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist }, new[] { bonnieLethal }, localPlayerId: 1, candidateLandId: 4, context: ctx);
            Assert.Equal(2, sumLethal.TotalDirectDamageMin);
            Assert.Empty(sumLethal.Entries);
            Assert.Equal(0.0, sumLethal.AnyAttackProbability, 6);
        }

        [Fact]
        public void BonnieStealth_Duelist1077_WithoutProblemStudent_KeepsStealthIntactForDownstreamMonsters()
        {
            var board = BuildLineBoard(12);
            var duelist = MakeMonster(10771, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 0, rank: 1);
            var follower = MakeMonster(10201, 1020, "小怪", landId: 1, rank: 2);
            var bonnie = MakePlayer(1, 0, landId: 4, hp: 10, maxHp: 10,
                problemStudent: false, canBeAttacked: false, stealth: true);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            var sum = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist, follower }, new[] { bonnie }, localPlayerId: 1, candidateLandId: 4, context: ctx);
            Assert.Equal(2, sum.TotalDirectDamageMin);
            Assert.Empty(sum.Entries);
            Assert.Equal(0.0, sum.AnyAttackProbability, 6);
            Assert.Equal(string.Empty, sum.QualificationNote);
        }

        [Fact]
        public void BonnieStealth_MartialLaw101812_BreaksStealthForLaterMonster_ExactJointBounds()
        {
            var board = BuildLineBoard(25);
            var officer = MakeMonster(10181, MonsterDiceModel.HeroIdSecurityOfficer_1018, "危机统辖安全官",
                landId: 0, rank: 1, hp: 200, maxHp: 200, diceMode: MonsterDiceMode.ImmovableZero);
            var follower = MakeMonster(10201, 1020, "果冻巡卫", landId: 11, rank: 2);
            follower.FromLandId = 10;
            var bonnie = MakePlayer(1, 0, landId: 15, hp: 10, maxHp: 10,
                problemStudent: true, canBeAttacked: false, stealth: true);
            var p2 = MakePlayer(2, 1, landId: 22, problemStudent: true);
            var p3 = MakePlayer(3, 2, landId: 23, problemStudent: true);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            // 101812 triggers (3 marked) -> challenges Bonnie (100%) & strips 1270202 -> follower at tile 11 (facing right) walks 4 tiles (70%).
            var sum = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { officer, follower }, new[] { bonnie, p2, p3 }, localPlayerId: 1, candidateLandId: 15, context: ctx);

            Assert.Equal(2, sum.Entries.Count);
            Assert.Equal(1.0, sum.AnyAttackProbability, 6);
            Assert.True(sum.IsAnyAttackExactCertain);
            Assert.Equal(1.70, sum.ExpectedAttackCount, 4);
            Assert.Equal(1.70, sum.ExpectedAttackCountMin, 4);
            Assert.Equal("隐匿会被强制进战破除", sum.QualificationNote);
        }

        [Fact]
        public void BonnieStealth_Probabilistic101812Break_ExactCorrelatedJointProbabilityAndExpectedHits()
        {
            var board = BuildLineBoard(25);
            // 1018 (<50% HP, threshold=2) at tile 0 chases marked P2 at tile 4 (dist 4 -> 70% walk combat -> 101811 removes P2's mark!).
            // Bonnie (1270202 + 2101001) is at tile 15; follower at tile 11 (facing right, dist 4 from Bonnie).
            // With 70% prob: 1018 hits P2 -> marked drops 2 -> 1 -> NO 101812 -> Bonnie keeps stealth -> follower 0%!
            // With 30% prob: 1018 misses P2 -> marked stays 2 -> 101812 triggers (100% hit on Bonnie & breaks stealth)
            //   -> follower hits Bonnie with 70% prob!
            // Exact marginals: 101812 = 30.00%, follower = 30% * 70% = 21.00%.
            // Exact joint: AnyAttack = 30.00% (NOT 1 - 0.70*0.79 = 44.7%), Expected = 0.30*1 + 0.21*1 = 0.51!
            var officer = MakeMonster(10181, MonsterDiceModel.HeroIdSecurityOfficer_1018, "危机统辖安全官",
                landId: 0, rank: 1, hp: 90, maxHp: 200);
            var follower = MakeMonster(10201, 1020, "果冻巡卫", landId: 11, rank: 2);
            follower.FromLandId = 10;
            var bonnie = MakePlayer(1, 0, landId: 15, hp: 10, maxHp: 10,
                problemStudent: true, canBeAttacked: false, stealth: true);
            var p2Marked = MakePlayer(2, 1, landId: 4, problemStudent: true);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            var sum = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { officer, follower }, new[] { bonnie, p2Marked }, localPlayerId: 1, candidateLandId: 15, context: ctx);

            Assert.Equal(2, sum.Entries.Count);
            var mlEntry = Assert.Single(sum.Entries, e => e.MonsterId == 10181);
            var flEntry = Assert.Single(sum.Entries, e => e.MonsterId == 10201);
            Assert.Equal(0.30, mlEntry.AttackProbability, 4);
            Assert.Equal(0.30, mlEntry.MinAttackProbabilityAcrossReachableStates, 4);
            Assert.Equal(0.21, flEntry.AttackProbability, 4);
            Assert.Equal(0.21, flEntry.MinAttackProbabilityAcrossReachableStates, 4);
            Assert.Equal(0.30, sum.AnyAttackProbability, 4);
            Assert.Equal(0.30, sum.MinAnyAttackProbability, 4);
            Assert.Equal(0.51, sum.ExpectedAttackCount, 4);
            Assert.Equal(0.51, sum.ExpectedAttackCountMin, 4);
            Assert.Equal("隐匿可能被强制进战破除", sum.QualificationNote);
        }

        [Fact]
        public void BonnieStealth_Epistemic1077TieBreak_CorrelatesDownstreamWalkBounds()
        {
            var board = BuildLineBoard(20);
            // 1077 immovable at tile 5; Bonnie (stealth + marked) at tile 2 (dist 3) ties with P2 at tile 8 (dist 3).
            // Follower at tile 14? Wait: put follower at tile 0 (dist 2 from Bonnie, dist 8 from P2) -> hits Bonnie 90% iff Bonnie's stealth broke!
            var duelist = MakeMonster(10771, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 5, rank: 1, diceMode: MonsterDiceMode.ImmovableZero);
            var follower = MakeMonster(10201, 1020, "果冻巡卫", landId: 0, rank: 2);
            var bonnie = MakePlayer(1, 0, landId: 2, hp: 10, maxHp: 10,
                problemStudent: true, canBeAttacked: false, stealth: true);
            var p2 = MakePlayer(2, 1, landId: 8, problemStudent: false);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            var sum = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist, follower }, new[] { bonnie, p2 }, localPlayerId: 1, candidateLandId: 2, context: ctx);

            Assert.Equal(2, sum.Entries.Count);
            Assert.Equal(0.0, sum.MinAnyAttackProbability, 4);
            Assert.Equal(1.0, sum.AnyAttackProbability, 4);
            Assert.Equal(0.0, sum.ExpectedAttackCountMin, 4);
            Assert.Equal(1.90, sum.ExpectedAttackCount, 4);
            Assert.Equal("隐匿可能被强制进战破除", sum.QualificationNote);
        }

        [Fact]
        public void TeammateStealthBrokenBy1077_BecomesMovementBlockerForActor()
        {
            var board = BuildLineBoard(15);
            // 1077 immovable at tile 1 targets nearest P2 at tile 3 (dist 2); follower at tile 0 walks toward P2 (dist 3) -> P1 (dist 5).
            var duelist = MakeMonster(10771, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 1, rank: 1, diceMode: MonsterDiceMode.ImmovableZero);
            var follower = MakeMonster(10201, 1020, "果冻巡卫", landId: 0, rank: 2);
            var p1 = MakePlayer(1, 0, landId: 5, hp: 10, maxHp: 10);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            // Case A: P2 has 1270202 + 2101001 -> 107701 breaks P2's stealth -> P2 blocks follower at tile 3 -> P1 gets 0%!
            var p2MarkedStealth = MakePlayer(2, 1, landId: 3, hp: 10, maxHp: 10,
                problemStudent: true, canBeAttacked: false, stealth: true);
            var sumBlocked = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist, follower }, new[] { p1, p2MarkedStealth }, localPlayerId: 1, candidateLandId: 5, context: ctx);
            Assert.True(sumBlocked.IsSafe);
            Assert.Equal(0.0, sumBlocked.AnyAttackProbability, 6);

            // Case B: P2 has 1270202 WITHOUT 2101001 -> 107701 does NOT break P2's stealth -> follower passes P2 to hit P1 at dist 5 (60%)!
            var p2UnmarkedStealth = MakePlayer(2, 1, landId: 3, hp: 10, maxHp: 10,
                problemStudent: false, canBeAttacked: false, stealth: true);
            var sumPass = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist, follower }, new[] { p1, p2UnmarkedStealth }, localPlayerId: 1, candidateLandId: 5, context: ctx);
            var flEntry = Assert.Single(sumPass.Entries);
            Assert.Equal(10201, flEntry.MonsterId);
            Assert.Equal(0.60, flEntry.AttackProbability, 4);
        }

        [Fact]
        public void Float3050101_And_IronMaiden1030101_ForcedBy1077And101812_ButNeverStrippedForMovement()
        {
            var board = BuildLineBoard(25);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            // Hannah Float (3050101): IgnoresRoadblocks=true, HasUnbreakableMovementImmunity=true, CanBeAttacked=false.
            var duelist = MakeMonster(10771, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者", landId: 0, rank: 1);
            var hannahFloat = MakePlayer(1, 0, landId: 4, hp: 10, maxHp: 10,
                problemStudent: true, canBeAttacked: false, stealth: false, unbreakableImmunity: true, ignoresRoadblocks: true);
            var sumFloat1077 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist }, new[] { hannahFloat }, localPlayerId: 1, candidateLandId: 4, context: ctx);
            // 107701 forces ranged challenge (100%), but 3050101 is NEVER stripped -> 1077 walk combat stays 0% (expected = 1.00, NOT 1.70!).
            Assert.Single(sumFloat1077.Entries);
            Assert.Equal(1.0, sumFloat1077.AnyAttackProbability, 6);
            Assert.Equal(1.0, sumFloat1077.ExpectedAttackCount, 4);
            Assert.Equal("免战会被戒严/决斗魔弹强制进战", sumFloat1077.QualificationNote);

            // Iron Maiden (1030101/1030201) vs 101812 + later follower:
            var officer = MakeMonster(10181, MonsterDiceModel.HeroIdSecurityOfficer_1018, "危机统辖安全官",
                landId: 0, rank: 1, hp: 200, maxHp: 200, diceMode: MonsterDiceMode.ImmovableZero);
            var follower = MakeMonster(10201, 1020, "果冻巡卫", landId: 11, rank: 2);
            follower.FromLandId = 10;
            var maiden = MakePlayer(1, 0, landId: 15, hp: 10, maxHp: 10,
                problemStudent: true, canBeAttacked: false, stealth: false, unbreakableImmunity: true, ignoresRoadblocks: false);
            var p2 = MakePlayer(2, 1, landId: 22, problemStudent: true);
            var p3 = MakePlayer(3, 2, landId: 23, problemStudent: true);
            var sumMaiden1018 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { officer, follower }, new[] { maiden, p2, p3 }, localPlayerId: 1, candidateLandId: 15, context: ctx);
            // 101812 forces combat (100%), Iron Maiden NOT stripped -> follower movement combat stays 0%!
            Assert.Single(sumMaiden1018.Entries);
            Assert.Equal(10181, sumMaiden1018.Entries[0].MonsterId);
            Assert.Equal(1.0, sumMaiden1018.ExpectedAttackCount, 4);
            Assert.Equal("免战会被戒严/决斗魔弹强制进战", sumMaiden1018.QualificationNote);
        }

        [Fact]
        public void MarkNum_60159_AddsPlusOneSkillDamageVulnerability_StacksWith20008_ReducedByNancy_BlockedByShield()
        {
            var board = BuildLineBoard(12);
            var mage = MakeMonster(10221, 1022, "果冻法师", landId: 0, rank: 1, diceMode: MonsterDiceMode.ImmovableZero);
            var duelist = MakeMonster(10771, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 0, rank: 1, diceMode: MonsterDiceMode.ImmovableZero);
            var dean = MakeMonster(10191, MonsterDiceModel.HeroIdActingDean_1019, "众望所归大院长",
                landId: 0, rank: 1, hp: 100, maxHp: 260, diceMode: MonsterDiceMode.ImmovableZero, has1019Passive: true);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            // 102201 base 3 + MarkNum(2) -> 4 dmg
            var pMark = MakePlayer(1, 0, landId: 7, hp: 10, maxHp: 10, markNum: 2);
            var s1 = LandingThreatPredictor.EvaluateCandidate(board, new[] { mage }, new[] { pMark }, 1, 7, context: ctx);
            Assert.Equal(4, s1.TotalDirectDamageMin);
            Assert.Equal(4, s1.TotalDirectDamageMax);

            // Stacks with 2000801 (+1) -> 5 dmg
            var pMarkVuln = MakePlayer(1, 0, landId: 7, hp: 10, maxHp: 10, markNum: 1, vuln20008: true);
            var s2 = LandingThreatPredictor.EvaluateCandidate(board, new[] { mage }, new[] { pMarkVuln }, 1, 7, context: ctx);
            Assert.Equal(5, s2.TotalDirectDamageMin);
            Assert.Equal(5, s2.TotalDirectDamageMax);

            // Nancy passive (-1 at dist > 2) -> 3 dmg
            var pMarkNancy = MakePlayer(1, 0, landId: 7, hp: 10, maxHp: 10, markNum: 2, nancyPassive: true);
            var s3 = LandingThreatPredictor.EvaluateCandidate(board, new[] { mage }, new[] { pMarkNancy }, 1, 7, context: ctx);
            Assert.Equal(3, s3.TotalDirectDamageMin);
            Assert.Equal(3, s3.TotalDirectDamageMax);

            // Shield 1071101 absorbs whole hit -> 0 dmg
            var pMarkShield = MakePlayer(1, 0, landId: 7, hp: 10, maxHp: 10, markNum: 2, invulnShield: true);
            var s4 = LandingThreatPredictor.EvaluateCandidate(board, new[] { mage }, new[] { pMarkShield }, 1, 7, context: ctx);
            Assert.Equal(0, s4.TotalDirectDamageMax);

            // 107701 base 2 + MarkNum -> 3 dmg
            var pMarkNear = MakePlayer(1, 0, landId: 4, hp: 10, maxHp: 10, markNum: 1);
            var s5 = LandingThreatPredictor.EvaluateCandidate(board, new[] { duelist }, new[] { pMarkNear }, 1, 4, context: ctx);
            Assert.Equal(3, s5.TotalDirectDamageMin);
            Assert.Equal(3, s5.TotalDirectDamageMax);

            // 101912 (>5 range) base 3 + MarkNum -> 4 dmg
            var s6 = LandingThreatPredictor.EvaluateCandidate(board, new[] { dean }, new[] { pMark }, 1, 7, context: ctx);
            Assert.Equal(4, s6.TotalDirectDamageMin);
            Assert.Equal(4, s6.TotalDirectDamageMax);
        }

        [Fact]
        public void MonsterSkillCooldownTracker_AppliesLive60006CooldownReduction_RejectsStaleSeq_HandlesSentinel()
        {
            var tracker = new MonsterSkillCooldownTracker();
            tracker.ReplaceFromFullSnapshot(snapshotSeq: 10, snapshotRound: 8, new[]
            {
                (MonsterId: 10771L, HeroId: 1077, SkillId: 107701, RemainingCd: 0, Known: true)
            });
            tracker.RecordCast(monsterId: 10771, heroId: 1077, castSkillId: 107701, appliedCd: 2, round: 8, eventSeq: 100);
            Assert.True(tracker.TryGetRemaining(10771, currentRound: 8, out int rem0));
            Assert.Equal(2, rem0);

            // Stale seq <= 100 rejected
            Assert.False(tracker.TryApplyLiveCooldownUpdate(10771, 1077, newRemainingCd: 1, round: 8, eventSeq: 100));
            Assert.True(tracker.TryGetRemaining(10771, currentRound: 8, out int remStale));
            Assert.Equal(2, remStale);

            // Mutator 60006 (狂风) reduces remaining CD from 2 -> 1 during R8 -> becomes 0 (ready!) in R9
            Assert.True(tracker.TryApplyLiveCooldownUpdate(10771, 1077, newRemainingCd: 1, round: 8, eventSeq: 105));
            Assert.True(tracker.TryGetRemaining(10771, currentRound: 8, out int rem1));
            Assert.Equal(1, rem1);
            Assert.True(tracker.TryGetRemaining(10771, currentRound: 9, out int rem2));
            Assert.Equal(0, rem2);

            // Sentinel >= 90 marks cooldown unknown
            Assert.True(tracker.TryApplyLiveCooldownUpdate(10771, 1077, newRemainingCd: 99, round: 9, eventSeq: 110));
            Assert.False(tracker.TryGetRemaining(10771, currentRound: 9, out int rem3));
            Assert.Equal(-1, rem3);
        }

        [Theory]
        [InlineData(2, 0, 1)]
        [InlineData(10, 1, 2)]
        public void DuelistSurvival_UsesHpPairedWithWhetstoneDamage(int hp, int flat, int challenges)
        {
            var player = MakePlayer(1, 0, 4, hp, hp, problemStudent: true, canBeAttacked: false, stealth: true, invulnShield: true);
            player.HasWhetstoneBuff = true;
            player.SkillDamageExtraFlatReduction = flat;
            var first = MakeMonster(11, 1077, "First", 0, 1, diceMode: MonsterDiceMode.ImmovableZero);
            var second = MakeMonster(12, 1077, "Second", 2, 2, diceMode: MonsterDiceMode.ImmovableZero);
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(12), new[] { first, second },
                new[] { player }, 1, 4, context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.Equal(2, result.DirectDamageEntries.Count);
            Assert.Equal(challenges, result.ExpectedAttackCount, 6);
            Assert.Equal(challenges, result.ExpectedAttackCountMin, 6);
        }

        [Theory]
        [InlineData(25)]
        [InlineData(0)]
        public void UnknownHpBlocker_SamplesBothSidesOfLethalMissile(int cap)
        {
            var actor = MakePlayer(1, 0, 5);
            var mate = MakePlayer(2, 1, 3, maxHp: cap, problemStudent: true, canBeAttacked: false, stealth: true, markNum: 1);
            mate.HasHp = false;
            var duel = MakeMonster(11, 1077, "Duel", 1, 1, diceMode: MonsterDiceMode.ImmovableZero);
            var guard = MakeMonster(12, 1020, "Guard", 0, 2);
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(15), new[] { duel, guard },
                new[] { actor, mate }, 1, 5, context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.Equal(0, result.MinAnyAttackProbability, 6);
            Assert.Equal(0.60, result.AnyAttackProbability, 6);
            Assert.Equal(0, result.ExpectedAttackCountMin, 6);
            Assert.Equal(0.60, result.ExpectedAttackCount, 6);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RevealedBlocker_UnknownLocationIncludesBothSidesOfCaster(bool crane)
        {
            var actor = MakePlayer(1, 0, crane ? 8 : 10);
            var mate = MakePlayer(2, 1, crane ? 2 : -1, bornLandId: -1, problemStudent: true, canBeAttacked: false, stealth: true);
            mate.IsTargetable = false;
            var monsters = new List<MonsterState> {
                MakeMonster(11, 1077, "Duel", crane ? 0 : 6, 1, diceMode: MonsterDiceMode.ImmovableZero)
            };
            if (crane) monsters.Add(MakeMonster(12, 1045, "Crane", 0, 2, diceMode: MonsterDiceMode.ImmovableZero));
            var guard = MakeMonster(13, 1020, "Guard", crane ? 0 : 6, 3);
            if (!crane) guard.FromLandId = 5;
            monsters.Add(guard);
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(13), monsters,
                new[] { actor, mate }, 1, actor.LandId, context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.Equal(crane ? 0.30 : 0.70, result.AnyAttackProbability, 6);
            Assert.Equal(0, result.MinAnyAttackProbability, 6);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void IncompleteBlocker_CanRemainImmuneAfterForcedCombat(bool stealth)
        {
            var actor = MakePlayer(1, 0, 5);
            var mate = MakePlayer(2, 1, 3, problemStudent: true, canBeAttacked: !stealth, stealth: stealth, invulnShield: true);
            mate.HasCompleteBuffInventory = false;
            var duel = MakeMonster(11, 1077, "Duel", 1, 1, diceMode: MonsterDiceMode.ImmovableZero);
            var guard = MakeMonster(12, 1020, "Guard", 0, 2);
            guard.HasLonelyHasteKnown = duel.HasLonelyHasteKnown = true;
            var ctx = new LandingEvaluationContext { Difficulty = 4, PreserveRosterIncompleteness = true };
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(15), new[] { duel, guard },
                new[] { actor, mate }, 1, 5, context: ctx);
            Assert.Equal(LandingThreatSeverity.Uncertain, result.Severity);
            Assert.Contains("队友", result.QualificationNote);

            // An independent guaranteed attack masks the probability change but not the extra 0.6 hits.
            var nearby = MakeMonster(13, 1020, "Nearby", 6, 3);
            nearby.FromLandId = 7;
            nearby.HasLonelyHasteKnown = true;
            var certain = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(15), new[] { duel, guard, nearby },
                new[] { actor, mate }, 1, 5, context: ctx);
            Assert.Equal(1, certain.AnyAttackProbability, 6);
            Assert.Contains("队友", certain.QualificationNote);

            mate.HasCompleteBuffInventory = true;
            Assert.True(LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(15), new[] { duel, guard },
                new[] { actor, mate }, 1, 5, context: ctx).IsSafe);
        }

        [Theory]
        [InlineData(true, "隐匿可能被强制进战破除")]
        [InlineData(false, "免战可能被戒严/决斗魔弹强制进战")]
        public void MixedMarkWorlds_DoNotClaimCertainChallenge(bool stealth, string note)
        {
            var actor = MakePlayer(1, 0, 5, canBeAttacked: false, stealth: stealth, unbreakableImmunity: !stealth);
            actor.HasCompleteBuffInventory = false;
            var officer = MakeMonster(11, 1018, "Officer", 1, 1, hp: 40, diceMode: MonsterDiceMode.ImmovableZero);
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(15), new[] { officer },
                new[] { actor, MakePlayer(2, 1, 8, problemStudent: true) }, 1, 5,
                context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.Equal(0, result.MinAnyAttackProbability, 6);
            Assert.Equal(1, result.AnyAttackProbability, 6);
            Assert.Equal(note, result.QualificationNote);
            Assert.Contains(note, result.FullCardText);
            Assert.Contains(note, LandingThreatPredictor.FormatCardPage(result, 0, 1, out _));
        }

        [Theory]
        [InlineData(false, "隐匿会被强制进战破除")]
        [InlineData(true, "隐匿可能被强制进战破除")]
        public void PortalReportsStealthAcrossExits_AndPrintsPortalOnce(bool multi, string note)
        {
            var actor = MakePlayer(1, 0, 12, problemStudent: true, canBeAttacked: false, stealth: true);
            var duelist = MakeMonster(11, 1077, "Duel", 0, 1);
            var tiles = new Dictionary<int, int> { [12] = LandingEvaluationContext.LandTypePortal, [4] = LandingEvaluationContext.LandTypePortal };
            if (multi) tiles[8] = LandingEvaluationContext.LandTypePortal;
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(15), new[] { duelist },
                new[] { actor }, 1, 12, context: new LandingEvaluationContext { Difficulty = 4, TileLandTypes = tiles });
            Assert.Equal(multi ? 0.5 : 1, result.AnyAttackProbability, 6);
            Assert.Equal(note, result.QualificationNote);
            Assert.Contains(note, result.FullCardText);
            Assert.Equal(2, result.FullCardText.Split("传送门").Length);
        }

        [Fact]
        public void SparseRoster_VacanciesDoNotHideActorsStealthBreak()
        {
            var players = new TrackedPlayer[9];
            players[8] = MakePlayer(1, 0, 4, problemStudent: true, canBeAttacked: false, stealth: true);
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(12),
                new[] { MakeMonster(11, 1077, "Duel", 0, 1) }, players, 1, 4,
                context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.Equal(1.70, result.ExpectedAttackCount, 6);
        }

        [Fact]
        public void BrokenStealthAndStolenCrime_ShareOneMovementHistory()
        {
            var actor = MakePlayer(1, 0, 4, problemStudent: true, canBeAttacked: false, stealth: true);
            actor.HasRawCrimeNum = actor.HasCrimeNum = true;
            actor.CrimeNum = 1;
            var duel = MakeMonster(11, 1077, "Duel", 0, 1, diceMode: MonsterDiceMode.ImmovableZero);
            var teapot = MakeMonster(12, 1069, "Teapot", 0, 2);
            var guard = MakeMonster(13, 1068, "Guard", 0, 3);
            guard.RequiresCrimeTarget = true;
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(12),
                new[] { duel, teapot, guard }, new[] { actor }, 1, 4,
                context: new LandingEvaluationContext { Difficulty = 4, MapId = 82016 });
            Assert.Equal(0.70, Assert.Single(result.Entries, e => e.MonsterId == 12).AttackProbability, 6);
            Assert.Equal(0.21, Assert.Single(result.Entries, e => e.MonsterId == 13).AttackProbability, 6);
            Assert.Equal(1, result.AnyAttackProbability, 6);
            Assert.Equal(1.91, result.ExpectedAttackCountMin, 6);
            Assert.Equal(1.91, result.ExpectedAttackCount, 6);
        }

        [Fact]
        public void MartialLawThreshold_ExposingActorAlsoExposesAtLeastOneBlocker()
        {
            var players = new TrackedPlayer[5];
            for (int i = 0; i < players.Length; i++)
            {
                players[i] = MakePlayer(i + 1, i, i + 1, canBeAttacked: false, stealth: true);
                players[i].HasCompleteBuffInventory = false;
            }
            var officer = MakeMonster(11, 1018, "Officer", 0, 1, hp: 40, diceMode: MonsterDiceMode.ImmovableZero);
            var guard = MakeMonster(12, 1020, "Guard", 0, 2);
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(12),
                new[] { officer, guard }, players, 5, 5, context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.Equal(11, Assert.Single(result.Entries).MonsterId);
            Assert.Equal(0, result.ExpectedAttackCountMin, 6);
            Assert.Equal(1, result.ExpectedAttackCount, 6);
        }

        [Fact]
        public void LethalStealthBranch_CannotRetainSurvivorsHpForPirateTargeting()
        {
            var actor = MakePlayer(1, 0, 5, 4);
            var mate = MakePlayer(2, 1, 4, 4, problemStudent: true, stealth: true, canBeAttacked: false);
            mate.HasNancyFirewallBuff = true;
            var monsters = new[] {
                MakeMonster(11, 1073, "Bear", 0, 1, diceMode: MonsterDiceMode.ImmovableZero),
                MakeMonster(12, 1077, "Duel", 0, 2, diceMode: MonsterDiceMode.ImmovableZero),
                MakeMonster(13, 1020, "Guard", 0, 3),
                MakeMonster(14, 1004, "Pirate", 0, 4, diceMode: MonsterDiceMode.ImmovableZero)
            };
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(12), monsters,
                new[] { actor, mate }, 1, 5, context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.Equal(0.6, result.AnyAttackProbability, 6);
            Assert.Equal(0, result.MinAnyAttackProbability, 6);
            Assert.Equal(4, result.TotalDirectDamageMax);
            Assert.Equal(4, result.TotalDirectDamageMin);
        }

        [Fact]
        public void SparseRoster_DeadLockedTargetStillDirectsFork()
        {
            var board = new BoardGraph(new[] {
                new LandNodeSnapshot(0, new[] { 1 }), new LandNodeSnapshot(1, new[] { 0, 2, 3 }),
                new LandNodeSnapshot(2, new[] { 1 }), new LandNodeSnapshot(3, new[] { 1 })
            });
            var officer = MakeMonster(11, 1018, "Officer", 0, 1);
            officer.BossTargetPlayerId = 2;
            var actor = MakePlayer(1, 0, 3);
            var target = MakePlayer(2, 1, 2, hp: 0);
            target.IsAlive = false;
            foreach (int size in new[] { 2, 9 })
            {
                var roster = new TrackedPlayer[size];
                roster[0] = target;
                roster[size - 1] = actor;
                var result = LandingThreatPredictor.EvaluateCandidate(board, new[] { officer }, roster, 1, 3,
                    context: new LandingEvaluationContext { Difficulty = 4 });
                Assert.Equal(0, result.AnyAttackProbability, 6);
            }
        }

        [Fact]
        public void DeanStopsAtMovementOnlyBlocker()
        {
            var blocker = MakePlayer(2, 1, 3);
            blocker.IsSkillTargetable = blocker.IsTargetable = false;
            var dean = MakeMonster(11, 1019, "Dean", 0, 1, hp: 40);
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(12), new[] { dean },
                new[] { MakePlayer(1, 0, 9), blocker }, 1, 9, context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.Equal(3, result.TotalDirectDamageMax);
            Assert.Equal(3, result.TotalDirectDamageMin);
        }

        [Fact]
        public void LethalMissile_KeepsPriorDamagePairedWithRemainingHpAndCrime()
        {
            var actor = MakePlayer(1, 0, 7, hp: 6, problemStudent: true, canBeAttacked: false, stealth: true, markNum: 1);
            actor.HasNancyFirewallBuff = true;
            actor.HasRawCrimeNum = actor.HasCrimeNum = true;
            actor.CrimeNum = 1;
            var monsters = new[] {
                MakeMonster(11, 1073, "Bear", 3, 1, diceMode: MonsterDiceMode.ImmovableZero),
                MakeMonster(12, 1077, "Duel", 6, 2, diceMode: MonsterDiceMode.ImmovableZero),
                MakeMonster(13, 1069, "Teapot", 8, 3),
                MakeMonster(14, 1076, "Mage", 0, 4, diceMode: MonsterDiceMode.ImmovableZero)
            };
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(9), monsters,
                new[] { actor }, 1, 7, context: new LandingEvaluationContext { Difficulty = 4, MapId = 82016 });
            // Lethal missile leaves crime intact. Surviving the missile allows the teapot to steal it.
            Assert.Equal(11, result.TotalDirectDamageMin);
            Assert.Equal(12, result.TotalDirectDamageMax);
        }

        [Theory]
        [InlineData(1073, 1077)]
        [InlineData(1073, 1073)]
        [InlineData(1077, 1077)]
        [InlineData(1077, 1073)]
        public void Whetstone_UsesTheSameHpForSuccessiveBearAndMissileHits(int firstHero, int secondHero)
        {
            var actor = MakePlayer(1, 0, 7, hp: 5, maxHp: 5, problemStudent: true,
                canBeAttacked: false, stealth: true, markNum: 1);
            actor.HasNancyFirewallBuff = actor.HasWhetstoneBuff = true;
            var first = MakeMonster(11, firstHero, "First", 3, 1, diceMode: MonsterDiceMode.ImmovableZero);
            var second = MakeMonster(12, secondHero, "Second", 4, 2, diceMode: MonsterDiceMode.ImmovableZero);
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(9),
                new[] { first, second }, new[] { actor }, 1, 7,
                context: new LandingEvaluationContext { Difficulty = 4, MapId = 82016 });
            // A first hit of 3 leaves at most 2 HP. A first hit of 2 can leave 3 HP,
            // but a forced fight can also lower it enough to activate Whetstone.
            Assert.Equal(firstHero == 1077 ? 3 : 4, result.TotalDirectDamageMin);
            Assert.Equal(5, result.TotalDirectDamageMax);
            Assert.Equal(firstHero == 1077 ? 1 : 0, result.MinAnyAttackProbability);
            Assert.Equal(firstHero == 1077 || secondHero == 1077 ? 1 : 0, result.AnyAttackProbability);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Whetstone_CardAndCraneSubtotalsMatchFeasibleHpPaths(bool archmage)
        {
            var actor = MakePlayer(1, 0, 7, hp: 5, maxHp: 5, bornLandId: 3, markNum: 1);
            actor.HasNancyFirewallBuff = actor.HasWhetstoneBuff = true;
            var mage = MakeMonster(11, 1078, "Archmage", 0, 1, diceMode: MonsterDiceMode.ImmovableZero);
            mage.EnhancedMagic1078Stacks = 2;
            var cranes = new[] {
                MakeMonster(11, 1045, "First", 6, 1, diceMode: MonsterDiceMode.ImmovableZero),
                MakeMonster(12, 1045, "Second", 0, 2, diceMode: MonsterDiceMode.ImmovableZero)
            };
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(9),
                archmage ? new[] { mage } : cranes, new[] { actor }, 1, 7,
                context: new LandingEvaluationContext { Difficulty = 4, MapId = 82016 });
            Assert.Equal(archmage ? 5 : 4, result.TotalDirectDamageMin);
            Assert.Equal(archmage ? 6 : 5, result.TotalDirectDamageMax);
            if (archmage)
            {
                var entry = Assert.Single(result.DirectDamageEntries);
                Assert.Equal(5, entry.MinDamage);
                Assert.Equal(6, entry.MaxDamage);
                Assert.Contains("5~6伤", result.FullCardText);
            }
            else
            {
                Assert.Equal(4, result.CraneJointMinDamage);
                Assert.Equal(5, result.CraneJointMaxDamage);
            }
        }

        [Theory]
        [InlineData(16, 8, 7, 0, 5)]
        [InlineData(16, 4, 1, 0, 5)]
        [InlineData(18, 8, 2, 4, 5)]
        [InlineData(8, 3, 0, 0, 3)]
        public void CraneSubtotal_InterveningDamageUsesHpOnTheSamePath(
            int hp, int firstNode, int thirdNode, int lastNode, int expectedMax)
        {
            var actor = MakePlayer(1, 0, 7, hp: hp, maxHp: hp, bornLandId: 3,
                problemStudent: true, stealth: true, canBeAttacked: false, markNum: hp == 8 ? 0 : 1);
            actor.HasNancyFirewallBuff = actor.HasWhetstoneBuff = true;
            var monsters = new[] {
                MakeMonster(11, hp == 8 ? 1073 : 1077, "First", firstNode, 1, diceMode: MonsterDiceMode.ImmovableZero),
                MakeMonster(12, 1045, "Crane", 6, 2, diceMode: MonsterDiceMode.ImmovableZero),
                MakeMonster(13, hp == 8 ? 1077 : 1073, "Third", thirdNode, 3, diceMode: MonsterDiceMode.ImmovableZero),
                MakeMonster(14, 1045, "Crane", lastNode, 4, diceMode: MonsterDiceMode.ImmovableZero)
            };
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(9), monsters,
                new[] { actor }, 1, 7, context: new LandingEvaluationContext { Difficulty = 4, MapId = 82016 });
            Assert.Equal(expectedMax, result.CraneJointMaxDamage);
        }

        [Fact]
        public void CraneSubtotal_MovementCombatCannotRestoreHpAfterMaximumHit()
        {
            var actor = MakePlayer(1, 0, 7, hp: 5, maxHp: 5, bornLandId: 3, markNum: 1);
            actor.HasNancyFirewallBuff = actor.HasWhetstoneBuff = true;
            var guard = MakeMonster(12, 1020, "Guard", 2, 2);
            guard.FromLandId = 1;
            var monsters = new[] {
                MakeMonster(11, 1045, "First", 6, 1, diceMode: MonsterDiceMode.ImmovableZero),
                guard,
                MakeMonster(13, 1045, "Second", 0, 3, diceMode: MonsterDiceMode.ImmovableZero)
            };
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(9), monsters,
                new[] { actor }, 1, 7, context: new LandingEvaluationContext { Difficulty = 4, MapId = 82016 });
            Assert.True(result.AnyAttackProbability > 0);
            Assert.Equal(5, result.TotalDirectDamageMax);
            Assert.Equal(5, result.CraneJointMaxDamage);
        }

        [Theory]
        [InlineData(6, 3, 6)]
        [InlineData(7, 2, 5)]
        [InlineData(8, 2, 3)]
        public void Archmage_SecondTargetMustHaveSurvivedWithHighestHp(int teammateHp, int min, int max)
        {
            var actor = MakePlayer(1, 0, 7, hp: 9, maxHp: 16, markNum: 1);
            actor.HasNancyFirewallBuff = actor.HasWhetstoneBuff = true;
            var teammate = MakePlayer(2, 1, 13, hp: teammateHp, maxHp: 10);
            var mage = MakeMonster(11, 1078, "Archmage", 0, 1, diceMode: MonsterDiceMode.ImmovableZero);
            mage.EnhancedMagic1078Stacks = 2;
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(15), new[] { mage },
                new[] { actor, teammate }, 1, 7, context: new LandingEvaluationContext { Difficulty = 4, MapId = 82016 });
            // The first hit leaves 6 or 7 HP. At 7 teammate HP, only the
            // lower first hit (2) permits a tie and another hit on the actor.
            Assert.Equal(min, result.TotalDirectDamageMin);
            Assert.Equal(max, result.TotalDirectDamageMax);
            var entry = Assert.Single(result.DirectDamageEntries);
            Assert.Equal(min, entry.MinDamage);
            Assert.Equal(max, entry.MaxDamage);
        }

        [Theory]
        [InlineData(3, 2, 9)]
        [InlineData(3, 3, 8)]
        [InlineData(5, 5, 8)]
        public void Archmage_OverkillCannotCarryIntoSecondHighestHpWin(int hp, int teammateHp, int max)
        {
            var actor = MakePlayer(1, 0, 7, hp: hp, maxHp: 10, markNum: 1);
            actor.HasCompleteBuffInventory = false;
            var teammate = MakePlayer(2, 1, 13, hp: teammateHp, maxHp: 10);
            var mage = MakeMonster(11, 1078, "Archmage", 0, 1, diceMode: MonsterDiceMode.ImmovableZero);
            mage.EnhancedMagic1078Stacks = 2;
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(15), new[] { mage },
                new[] { actor, teammate }, 1, 7, context: new LandingEvaluationContext { Difficulty = 4, MapId = 82016 });
            // The second hit can add eight only if the first leaves at least teammateHp.
            Assert.Equal(max, result.TotalDirectDamageMax);
            Assert.Equal(max, Assert.Single(result.DirectDamageEntries).MaxDamage);
        }

        [Fact]
        public void LiveBuffMap_RecognizesIronMaiden1030101And1030201()
        {
            var m1 = new LiveBuffMap();
            m1.ApplyFullReplace(new[] { new LiveBuffEntry(1, MonsterDiceModel.BuffIdIronMaiden_1030101, 0, 10301) });
            Assert.True(m1.BuildSummary().HasIronMaidenImmunity);

            var m2 = new LiveBuffMap();
            m2.ApplyFullReplace(new[] { new LiveBuffEntry(2, MonsterDiceModel.BuffIdIronMaidenEnhanced_1030201, 0, 10302) });
            Assert.True(m2.BuildSummary().HasIronMaidenImmunity);
        }
    }
}
