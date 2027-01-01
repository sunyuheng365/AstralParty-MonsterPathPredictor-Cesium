using System;
using System.Collections.Generic;
using System.Linq;
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    public sealed class ExtremeMagicAcademyTests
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
            bool problemStudent = false, bool canBeAttacked = true, bool invulnShield = false)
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
                HasCompleteBuffInventory = true,
                HasProblemStudentMark = problemStudent,
                HasSkillDamageInvuln = invulnShield
            };
        }

        private static MonsterState MakeMonster(
            long id, int heroId, string name, int landId, int rank,
            int hp = 100, int maxHp = 100, bool aggressive = true,
            MonsterDiceMode diceMode = MonsterDiceMode.StandardUniform1To10,
            int cdRem = 0, bool cdKnown = true, int stacks1078 = 0,
            bool completeBuffs = true, bool has1018Passive = false, bool has1019Passive = false)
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
                EnhancedMagic1078Stacks = stacks1078,
                HasCompleteBuffInventory = completeBuffs,
                Has1018ExtremeMartialLawPassive = has1018Passive,
                Has1019ExtremeCounterPassive = has1019Passive,
                ChasesProblemStudent = heroId == MonsterDiceModel.HeroIdSecurityOfficer_1018
            };
        }

        [Fact]
        public void LiveBuffMap_Reads1078EnhancedMagicStacksAndExtremeBossPassives()
        {
            var map = new LiveBuffMap();
            map.ApplyFullReplace(new[]
            {
                new LiveBuffEntry(101, MonsterDiceModel.BuffIdEnhancedMagic_10781102, progress: 5, sourceSkillId: 107811),
                new LiveBuffEntry(102, MonsterDiceModel.BuffIdMartialLawPassive_10181201, progress: 0, sourceSkillId: 101812),
                new LiveBuffEntry(103, MonsterDiceModel.BuffIdCriticalCounterPassive_10191201, progress: 0, sourceSkillId: 101912)
            });

            var summary = map.BuildSummary();
            Assert.Equal(5, summary.EnhancedMagic1078Stacks);
            Assert.True(summary.Has1018ExtremeMartialLawPassive);
            Assert.True(summary.Has1019ExtremeCounterPassive);
        }

        [Fact]
        public void Duelist1077_ClosestInRange6_Deals2DamageAndOnlyChallengesProblemStudent()
        {
            var board = BuildLineBoard(15);
            var duelist = MakeMonster(10771, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 0, rank: 1, diceMode: MonsterDiceMode.ImmovableZero);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            var p1Plain = MakePlayer(1, 0, landId: 4, problemStudent: false);
            var p2Far = MakePlayer(2, 1, landId: 6, problemStudent: true);
            var sumPlain = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist }, new[] { p1Plain, p2Far }, localPlayerId: 1, candidateLandId: 4, context: ctx);

            Assert.True(sumPlain.HasCertainDirectDamage);
            Assert.Equal(2, sumPlain.TotalDirectDamageMin);
            Assert.Equal(2, sumPlain.TotalDirectDamageMax);
            Assert.Empty(sumPlain.Entries);
            Assert.Equal(0.0, sumPlain.AnyAttackProbability, 6);

            var p1Marked = MakePlayer(1, 0, landId: 4, problemStudent: true);
            var sumMarked = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist }, new[] { p1Marked, p2Far }, localPlayerId: 1, candidateLandId: 4, context: ctx);

            Assert.Equal(2, sumMarked.TotalDirectDamageMin);
            Assert.Equal(2, sumMarked.TotalDirectDamageMax);
            Assert.Single(sumMarked.Entries);
            Assert.Equal(1.0, sumMarked.AnyAttackProbability, 6);
            Assert.True(sumMarked.IsAnyAttackExactCertain);
            Assert.Equal(1.0, sumMarked.ExpectedAttackCount, 6);
            Assert.Contains("远程挑战：100.00%", sumMarked.FullCardText);
        }

        [Fact]
        public void Duelist1077_CombinesRangedChallengeAndMovementCombatExpectedHitsAccurately()
        {
            var board = BuildLineBoard(12);
            var duelist = MakeMonster(10771, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 0, rank: 1);
            var p1 = MakePlayer(1, 0, landId: 4, problemStudent: true);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            var sum = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist }, new[] { p1 }, localPlayerId: 1, candidateLandId: 4, context: ctx);

            // Distance 4: 107701 deals 2 dmg + 100% ranged challenge, then movement combat rolls 4..10 = 70%.
            Assert.Equal(2, sum.TotalDirectDamageMin);
            Assert.Equal(2, sum.TotalDirectDamageMax);
            Assert.Equal(2, sum.Entries.Count);
            Assert.Equal(1.0, sum.AnyAttackProbability, 6);
            Assert.True(sum.IsAnyAttackExactCertain);
            Assert.Equal(1.7, sum.ExpectedAttackCount, 4);
            Assert.Equal(1.7, sum.ExpectedAttackCountMin, 4);
        }

        [Fact]
        public void Duelist1077_EqualDistanceTie_IsEpistemicallyUncertain_AndCooldownOrOutOfRangeSkipsSkill()
        {
            var board = BuildLineBoard(15);
            var duelist = MakeMonster(10771, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 5, rank: 1, diceMode: MonsterDiceMode.ImmovableZero);
            var p1 = MakePlayer(1, 0, landId: 2, problemStudent: true); // dist 3
            var p2 = MakePlayer(2, 1, landId: 8, problemStudent: false); // dist 3 (tie)
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            var sumTie = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist }, new[] { p1, p2 }, localPlayerId: 1, candidateLandId: 2, context: ctx);

            Assert.True(sumTie.HasUncertainDirectDamage);
            Assert.Single(sumTie.Entries);
            Assert.Equal(0.0, sumTie.MinAnyAttackProbability, 6);
            Assert.Equal(1.0, sumTie.AnyAttackProbability, 6);
            Assert.False(sumTie.IsAnyAttackExactCertain);

            // On cooldown -> 0 direct dmg & 0 ranged challenge.
            duelist.ActiveSkillCooldownRemaining = 1;
            var sumCd = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist }, new[] { p1 }, localPlayerId: 1, candidateLandId: 2, context: ctx);
            Assert.True(sumCd.IsSafe);

            // Beyond 6 tiles (dist 7) -> 0 direct dmg & 0 ranged challenge.
            duelist.ActiveSkillCooldownRemaining = 0;
            var p1Far = MakePlayer(1, 0, landId: 12, problemStudent: true);
            var sumFar = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist }, new[] { p1Far }, localPlayerId: 1, candidateLandId: 12, context: ctx);
            Assert.True(sumFar.IsSafe);

            // Empirical 3,052-replay server truth: 107701 bypasses Bonnie stealth (1270202) and forces ranged combat,
            // while an untargetable player (IsSkillTargetable=false) takes neither damage nor ranged challenge.
            var p1Stealth = MakePlayer(1, 0, landId: 2, problemStudent: true, canBeAttacked: false);
            var sumStealth = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist }, new[] { p1Stealth }, localPlayerId: 1, candidateLandId: 2, context: ctx);
            Assert.Equal(2, sumStealth.TotalDirectDamageMin);
            Assert.Single(sumStealth.Entries);
            Assert.Equal(1.0, sumStealth.AnyAttackProbability, 6);

            var p1Untargetable = MakePlayer(1, 0, landId: 2, problemStudent: true, canBeAttacked: false);
            p1Untargetable.IsSkillTargetable = false;
            var sumUntargetable = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist }, new[] { p1Untargetable }, localPlayerId: 1, candidateLandId: 2, context: ctx);
            Assert.True(sumUntargetable.IsSafe);
        }

        [Fact]
        public void Archmage1078_Tier1AndTier2_AoeSplashAndShieldConsumption()
        {
            var board = BuildLineBoard(16);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };
            // 1078 at tile 0; P2 (12 HP) at tile 7 (>5) is primary target; P1 (8 HP) at tile 4 (<=5 from 1078, dist 3 from P2).
            var archTier1 = MakeMonster(10781, MonsterDiceModel.HeroIdJellyArchmage_1078, "果冻大法师",
                landId: 0, rank: 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 1);
            var p1At4 = MakePlayer(1, 0, landId: 4, hp: 8, maxHp: 10);
            var p2At7 = MakePlayer(2, 1, landId: 7, hp: 12, maxHp: 12);

            var sumT1 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { archTier1 }, new[] { p1At4, p2At7 }, localPlayerId: 1, candidateLandId: 4, context: ctx);
            Assert.True(sumT1.HasCertainDirectDamage);
            Assert.Equal(2, sumT1.TotalDirectDamageMin);
            Assert.Equal(2, sumT1.TotalDirectDamageMax);

            // P1 at tile 3 (dist 4 from P2 at tile 7): outside Tier 1 radius 3 -> Safe at <2 stacks, hit for 3 dmg at >=2 stacks!
            var sumT1Safe = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { archTier1 }, new[] { MakePlayer(1, 0, landId: 3, hp: 8), p2At7 }, localPlayerId: 1, candidateLandId: 3, context: ctx);
            Assert.True(sumT1Safe.IsSafe);

            var archTier2 = MakeMonster(10781, MonsterDiceModel.HeroIdJellyArchmage_1078, "果冻大法师",
                landId: 0, rank: 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 2);
            var sumT2Dist4 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { archTier2 }, new[] { MakePlayer(1, 0, landId: 3, hp: 8), p2At7 }, localPlayerId: 1, candidateLandId: 3, context: ctx);
            Assert.Equal(3, sumT2Dist4.TotalDirectDamageMin);
            Assert.Equal(3, sumT2Dist4.TotalDirectDamageMax);

            // At tile 4 (within both radius 3 and radius 4 of P2 at tile 7): takes Tier 1 (2) + Tier 2 (3) = 5 dmg!
            var sumT2Both = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { archTier2 }, new[] { p1At4, p2At7 }, localPlayerId: 1, candidateLandId: 4, context: ctx);
            Assert.Equal(5, sumT2Both.TotalDirectDamageMin);
            Assert.Equal(5, sumT2Both.TotalDirectDamageMax);

            // Single-hit invuln shield 1071101 blocks Tier 1 (0 dmg) and gets consumed -> Tier 2 deals 3 dmg!
            var p1Shielded = MakePlayer(1, 0, landId: 4, hp: 8, maxHp: 10, invulnShield: true);
            var sumT2Shield = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { archTier2 }, new[] { p1Shielded, p2At7 }, localPlayerId: 1, candidateLandId: 4, context: ctx);
            Assert.Equal(3, sumT2Shield.TotalDirectDamageMin);
            Assert.Equal(3, sumT2Shield.TotalDirectDamageMax);
        }

        [Fact]
        public void Archmage1078_Tier3_ExilesNearestToBornAndUpdatesDownstreamMovementEvaluation()
        {
            var board = BuildLineBoard(20);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };
            // 1078 at tile 1 (5 stacks), P1 at tile 2 (closest, Born = 15), later Guard 1021 at tile 17 (dist 2 from Born 15!).
            var archTier3 = MakeMonster(10781, MonsterDiceModel.HeroIdJellyArchmage_1078, "果冻大法师",
                landId: 1, rank: 1, stacks1078: 5);
            var guard = MakeMonster(10211, 1021, "果冻护卫", landId: 17, rank: 2);
            guard.FromLandId = 18;
            var p1 = MakePlayer(1, 0, landId: 2, hp: 10, maxHp: 10, bornLandId: 15);

            var sum = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { archTier3, guard }, new[] { p1 }, localPlayerId: 1, candidateLandId: 2, context: ctx);

            // P1 is <=5 from 1078 (Tier 1 & 2 miss), but closest globally -> Tier 3 exiles P1 to Born 15 + 3 dmg!
            Assert.Equal(3, sum.TotalDirectDamageMin);
            Assert.Equal(3, sum.TotalDirectDamageMax);
            Assert.False(sum.WillBeTeleportedByCrane); // Never mislabeled as Crane!
            Assert.Contains("[放逐]", sum.FullCardText);
            Assert.Contains("放逐!", LandingBadgeFormatter.FormatThreatCore(sum));

            // After exile to tile 15: 1078 (at tile 1, max 10 steps) CANNOT reach tile 15, while Guard (at tile 17, dist 2) hits at 90%!
            Assert.DoesNotContain(sum.Entries, e => e.MonsterId == 10781);
            var guardEntry = Assert.Single(sum.Entries);
            Assert.Equal(10211, guardEntry.MonsterId);
            Assert.Equal(2, guardEntry.DistanceSteps);
            Assert.Equal(0.9, guardEntry.AttackProbability, 4);
        }

        [Fact]
        public void Archmage1078_IncompleteBuffInventory_ConservativelyCoversHigherTiers()
        {
            var board = BuildLineBoard(15);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };
            var archIncomplete = MakeMonster(10781, MonsterDiceModel.HeroIdJellyArchmage_1078, "果冻大法师",
                landId: 0, rank: 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 0, completeBuffs: false);
            var p1 = MakePlayer(1, 0, landId: 7, hp: 10, maxHp: 10, bornLandId: 7);

            var sum = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { archIncomplete }, new[] { p1 }, localPlayerId: 1, candidateLandId: 7, context: ctx);

            // Tier 1 = 2, Tier 1+2 = 5, Tier 1+2+3 = 8!
            Assert.True(sum.HasUncertainDirectDamage);
            Assert.Equal(2, sum.TotalDirectDamageMin);
            Assert.Equal(8, sum.TotalDirectDamageMax);
        }

        [Fact]
        public void SecurityOfficer1018_MartialLaw101812_GatedByDifficultyAndHpThreshold()
        {
            var board = BuildLineBoard(20);
            var officer = MakeMonster(10181, MonsterDiceModel.HeroIdSecurityOfficer_1018, "危机统辖安全官",
                landId: 0, rank: 1, hp: 200, maxHp: 200, diceMode: MonsterDiceMode.ImmovableZero);
            var p1 = MakePlayer(1, 0, landId: 15, problemStudent: true);
            var p2 = MakePlayer(2, 1, landId: 16, problemStudent: true);
            var p3 = MakePlayer(3, 2, landId: 17, problemStudent: true);

            // Non-Extreme (Difficulty 2) -> completely inert!
            var sumNonExtreme = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { officer }, new[] { p1, p2, p3 }, localPlayerId: 1, candidateLandId: 15,
                context: new LandingEvaluationContext { Difficulty = 2, MapId = 82012 });
            Assert.True(sumNonExtreme.IsSafe);

            // Extreme (Difficulty 4), full HP, 3 marked -> 100% 戒严·远程挑战!
            var sumExtreme3 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { officer }, new[] { p1, p2, p3 }, localPlayerId: 1, candidateLandId: 15,
                context: new LandingEvaluationContext { Difficulty = 4, MapId = 82012 });
            Assert.Single(sumExtreme3.Entries);
            Assert.Equal(1.0, sumExtreme3.AnyAttackProbability, 6);
            Assert.True(sumExtreme3.IsAnyAttackExactCertain);
            Assert.Contains("戒严·远程挑战：100.00%", sumExtreme3.FullCardText);

            // Extreme, full HP, only 2 marked -> Safe!
            var sumExtreme2Full = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { officer }, new[] { p1, p2 }, localPlayerId: 1, candidateLandId: 15,
                context: new LandingEvaluationContext { Difficulty = 4, MapId = 82012 });
            Assert.True(sumExtreme2Full.IsSafe);

            // Extreme, <50% HP (90/200), 2 marked -> threshold drops to 2 -> 100% 戒严·远程挑战!
            officer.Hp = 90;
            var sumExtreme2Low = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { officer }, new[] { p1, p2 }, localPlayerId: 1, candidateLandId: 15,
                context: new LandingEvaluationContext { Difficulty = 4, MapId = 82012 });
            Assert.Single(sumExtreme2Low.Entries);
            Assert.Equal(1.0, sumExtreme2Low.AnyAttackProbability, 6);
            Assert.True(sumExtreme2Low.IsAnyAttackExactCertain);
        }

        [Fact]
        public void SecurityOfficer1018_MartialLaw101812_ExactCorrelationWithOwnMovementCombat()
        {
            var board = BuildLineBoard(25);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            // Case 1: M=3, threshold 3, 1018 chases actor at dist 4 (70% movement).
            // On 70% hit: actor loses 2101001 -> no Martial Law. On 30% miss: Martial Law triggers -> 30%!
            // Combined: 100% hit prob, 1.00 expected hits (mutually exclusive, NEVER 1.70!).
            var officer1 = MakeMonster(10181, MonsterDiceModel.HeroIdSecurityOfficer_1018, "危机统辖安全官",
                landId: 0, rank: 1, hp: 200, maxHp: 200);
            var p1 = MakePlayer(1, 0, landId: 4, problemStudent: true);
            var p2 = MakePlayer(2, 1, landId: 20, problemStudent: true);
            var p3 = MakePlayer(3, 2, landId: 21, problemStudent: true);

            var sumSelfChase = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { officer1 }, new[] { p1, p2, p3 }, localPlayerId: 1, candidateLandId: 4, context: ctx);
            Assert.Equal(2, sumSelfChase.Entries.Count);
            Assert.Equal(1.0, sumSelfChase.AnyAttackProbability, 6);
            Assert.True(sumSelfChase.IsAnyAttackExactCertain);
            Assert.Equal(1.0, sumSelfChase.ExpectedAttackCount, 4);
            Assert.Equal(1.0, sumSelfChase.ExpectedAttackCountMin, 4);
            Assert.Contains("戒严·远程挑战：30.00%", sumSelfChase.FullCardText);

            // Case 2: M=3, threshold 3, 1018 chases marked teammate P2 at dist 2 (90% hit on P2), actor is far away at tile 20.
            // 90% of rolls strip P2's 2101001 -> count drops to 2 (<3, disarms Martial Law); 10% miss -> 10% Martial Law on actor!
            var officer2 = MakeMonster(10181, MonsterDiceModel.HeroIdSecurityOfficer_1018, "危机统辖安全官",
                landId: 0, rank: 1, hp: 200, maxHp: 200);
            var p1Far = MakePlayer(1, 0, landId: 20, problemStudent: true);
            var p2Near = MakePlayer(2, 1, landId: 2, problemStudent: true);
            var p3Far = MakePlayer(3, 2, landId: 21, problemStudent: true);

            var sumTmDisarm = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { officer2 }, new[] { p1Far, p2Near, p3Far }, localPlayerId: 1, candidateLandId: 20, context: ctx);
            var mlOnly = Assert.Single(sumTmDisarm.Entries);
            Assert.Equal(0.1, mlOnly.AttackProbability, 4);
            Assert.Equal(0.1, sumTmDisarm.AnyAttackProbability, 4);
            Assert.Equal(0.1, sumTmDisarm.ExpectedAttackCount, 4);
            Assert.Contains("戒严·远程挑战：10.00%", sumTmDisarm.FullCardText);
        }

        [Fact]
        public void SecurityOfficer1018_BeforeDuelist1077_CorrelatesProblemStudentRemovalAcrossMonsters()
        {
            var board = BuildLineBoard(15);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };
            // 1018 at tile 0 (dist 4 -> 70% chase on marked P1, M=1 so no Martial Law),
            // followed by immovable 1077 at tile 6 (dist 2 -> uniquely targets P1).
            // 70%: 1018 hits P1 & strips 2101001 -> 1077 deals 2 dmg only (0 ranged challenge).
            // 30%: 1018 misses -> P1 keeps 2101001 -> 1077 deals 2 dmg + ranged challenge (30% marginal).
            // Joint: 100.00% combat hit prob, 1.00 expected combat hits!
            var officer = MakeMonster(10181, MonsterDiceModel.HeroIdSecurityOfficer_1018, "危机统辖安全官",
                landId: 0, rank: 1, hp: 200, maxHp: 200);
            var duelist = MakeMonster(10771, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 6, rank: 2, diceMode: MonsterDiceMode.ImmovableZero);
            var p1 = MakePlayer(1, 0, landId: 4, problemStudent: true);

            var sum = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { officer, duelist }, new[] { p1 }, localPlayerId: 1, candidateLandId: 4, context: ctx);

            Assert.Equal(2, sum.TotalDirectDamageMin);
            Assert.Equal(2, sum.TotalDirectDamageMax);
            Assert.Equal(2, sum.Entries.Count);
            Assert.Equal(1.0, sum.AnyAttackProbability, 6);
            Assert.True(sum.IsAnyAttackExactCertain);
            Assert.Equal(1.0, sum.ExpectedAttackCount, 4);
            Assert.Equal(1.0, sum.ExpectedAttackCountMin, 4);
            Assert.Contains("远程挑战：30.00%", sum.FullCardText);
        }

        [Fact]
        public void ActingDean1019_CriticalCounter101912_GatedByDifficultyHpAndPostMoveAoeRange()
        {
            var board = BuildLineBoard(25);
            // Immovable 1019 at tile 0; P1 at tile 8 (>5) is highest HP.
            var dean = MakeMonster(10191, MonsterDiceModel.HeroIdActingDean_1019, "众望所归大院长",
                landId: 0, rank: 1, hp: 100, maxHp: 260, diceMode: MonsterDiceMode.ImmovableZero);
            var p1 = MakePlayer(1, 0, landId: 8, hp: 10, maxHp: 10);

            // Non-Extreme (Difficulty 2) -> inert even at <50% HP!
            var sumNonExtreme = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { dean }, new[] { p1 }, localPlayerId: 1, candidateLandId: 8,
                context: new LandingEvaluationContext { Difficulty = 2, MapId = 82012 });
            Assert.True(sumNonExtreme.IsSafe);

            // Extreme, >60% HP (200/260) -> inert!
            dean.Hp = 200;
            var sumHighHp = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { dean }, new[] { p1 }, localPlayerId: 1, candidateLandId: 8,
                context: new LandingEvaluationContext { Difficulty = 4, MapId = 82012 });
            Assert.True(sumHighHp.IsSafe);

            // Extreme, 55% HP (143/260, could drop <50% via 101911 -10%) -> uncertain 3 dmg!
            dean.Hp = 143;
            var sumMidHp = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { dean }, new[] { p1 }, localPlayerId: 1, candidateLandId: 8,
                context: new LandingEvaluationContext { Difficulty = 4, MapId = 82012 });
            Assert.True(sumMidHp.HasUncertainDirectDamage);
            Assert.Equal(3, sumMidHp.TotalDirectDamageMax);

            // Extreme, <45% HP (100/260), immovable -> certain 3 dmg!
            dean.Hp = 100;
            var sumLowHp = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { dean }, new[] { p1 }, localPlayerId: 1, candidateLandId: 8,
                context: new LandingEvaluationContext { Difficulty = 4, MapId = 82012 });
            Assert.True(sumLowHp.HasCertainDirectDamage);
            Assert.Equal(3, sumLowHp.TotalDirectDamageMin);
            Assert.Equal(3, sumLowHp.TotalDirectDamageMax);

            // AoE splash: P1 at tile 4 (<=5 from 1019, dist 4 from P2 at tile 8) takes 3 splash dmg!
            var p1Splash = MakePlayer(1, 0, landId: 4, hp: 6, maxHp: 10);
            var p2Primary = MakePlayer(2, 1, landId: 8, hp: 12, maxHp: 12);
            var sumSplash = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { dean }, new[] { p1Splash, p2Primary }, localPlayerId: 1, candidateLandId: 4,
                context: new LandingEvaluationContext { Difficulty = 4, MapId = 82012 });
            Assert.True(sumSplash.HasCertainDirectDamage);
            Assert.Equal(3, sumSplash.TotalDirectDamageMin);
            Assert.Equal(3, sumSplash.TotalDirectDamageMax);

            // Moving 1019 (standard 1..10 roll) at tile 0, P1 at tile 12: some post-move tiles (e.g. tile 1..6) keep dist >5,
            // some post-move tiles (tile 7..10) drop dist <=5 -> uncertain 3 dmg!
            var movingDean = MakeMonster(10191, MonsterDiceModel.HeroIdActingDean_1019, "众望所归大院长",
                landId: 0, rank: 1, hp: 100, maxHp: 260, aggressive: false);
            var p1At12 = MakePlayer(1, 0, landId: 12, hp: 10, maxHp: 10);
            var sumPostMove = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { movingDean }, new[] { p1At12 }, localPlayerId: 1, candidateLandId: 12,
                context: new LandingEvaluationContext { Difficulty = 4, MapId = 82012 });
            Assert.True(sumPostMove.HasUncertainDirectDamage);
            Assert.Equal(3, sumPostMove.TotalDirectDamageMax);
        }

        [Fact]
        public void Duelist1077_TieDoesNotEmitUnknownCooldown_AndIncompleteInventoryAllowsRangedChallenge()
        {
            var board = BuildLineBoard(12);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            // Equal distance tie (CD=0 known): ConditionNote must NOT falsely claim cooldown is unknown.
            var duelist = MakeMonster(10771, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 5, rank: 1, diceMode: MonsterDiceMode.ImmovableZero, cdRem: 0, cdKnown: true);
            var p1 = MakePlayer(1, 0, landId: 2, problemStudent: true);
            var p2 = MakePlayer(2, 1, landId: 8, problemStudent: false);
            var sumTie = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist }, new[] { p1, p2 }, localPlayerId: 1, candidateLandId: 2, context: ctx);
            Assert.Single(sumTie.DirectDamageEntries);
            Assert.DoesNotContain("冷却待确认", sumTie.DirectDamageEntries[0].ConditionNote);

            // Incomplete buff inventory on sole actor at dist 4 -> possible ranged challenge (0%~100%), never Safe 0%!
            var p1Inc = MakePlayer(1, 0, landId: 4, problemStudent: false);
            p1Inc.HasCompleteBuffInventory = false;
            var duelist0 = MakeMonster(10772, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 0, rank: 1, diceMode: MonsterDiceMode.ImmovableZero);
            var sumInc = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist0 }, new[] { p1Inc }, localPlayerId: 1, candidateLandId: 4, context: ctx);
            Assert.Single(sumInc.Entries);
            Assert.Equal(1.0, sumInc.AnyAttackProbability, 4);
            Assert.Equal(0.0, sumInc.MinAnyAttackProbability, 4);
            Assert.Contains("远程挑战", sumInc.FullCardText);
        }

        [Fact]
        public void SecurityOfficer1018_ExactHalfHp_MultiIncompleteMarks_AndGuaranteedMarkRemovalFor1077()
        {
            var board = BuildLineBoard(20);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            // Exact 50% HP (100/200) with 2 marked players -> strict <50% NOT met -> Safe!
            var officerHalf = MakeMonster(10181, MonsterDiceModel.HeroIdSecurityOfficer_1018, "危机统辖安全官",
                landId: 0, rank: 1, hp: 100, maxHp: 200, diceMode: MonsterDiceMode.ImmovableZero);
            var p1 = MakePlayer(1, 0, landId: 15, problemStudent: true);
            var p2 = MakePlayer(2, 1, landId: 16, problemStudent: true);
            var sumHalf = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { officerHalf }, new[] { p1, p2 }, localPlayerId: 1, candidateLandId: 15, context: ctx);
            Assert.True(sumHalf.IsSafe);

            // Full HP 1018 + marked actor + two unmarked teammates with incomplete inventory -> possible Martial Law!
            var officerFull = MakeMonster(10182, MonsterDiceModel.HeroIdSecurityOfficer_1018, "危机统辖安全官",
                landId: 0, rank: 1, hp: 200, maxHp: 200, diceMode: MonsterDiceMode.ImmovableZero);
            var tmA = MakePlayer(2, 1, landId: 16, problemStudent: false);
            tmA.HasCompleteBuffInventory = false;
            var tmB = MakePlayer(3, 2, landId: 17, problemStudent: false);
            tmB.HasCompleteBuffInventory = false;
            var sumIncMarks = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { officerFull }, new[] { p1, tmA, tmB }, localPlayerId: 1, candidateLandId: 15, context: ctx);
            Assert.False(sumIncMarks.IsSafe);
            Assert.Equal(1.0, sumIncMarks.AnyAttackProbability, 4);
            Assert.Equal(0.0, sumIncMarks.MinAnyAttackProbability, 4);

            // Guaranteed Martial Law (3 confirmed marks) removes 2101001 via 101811 -> downstream 1077 cannot launch a 2nd ranged challenge!
            var p3 = MakePlayer(3, 2, landId: 17, problemStudent: true);
            var duelistAfter = MakeMonster(10771, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 13, rank: 2, diceMode: MonsterDiceMode.ImmovableZero);
            var sumChain = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { officerFull, duelistAfter }, new[] { p1, p2, p3 }, localPlayerId: 1, candidateLandId: 15, context: ctx);
            Assert.Single(sumChain.Entries);
            Assert.Equal(10182, sumChain.Entries[0].MonsterId);
            Assert.Equal(1.0, sumChain.ExpectedAttackCount, 4);
            Assert.Equal(1.0, sumChain.ExpectedAttackCountMin, 4);
        }

        [Fact]
        public void Archmage1078_IncompleteBuffUnknownCdAndUnknownBorn_PreserveDownstreamThreats()
        {
            var board = BuildLineBoard(20);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            // 1) Incomplete buff inventory (0 observed stacks): non-primary Exile branch MUST still report Guard 90%!
            var archInc = MakeMonster(10781, MonsterDiceModel.HeroIdJellyArchmage_1078, "果冻大法师",
                landId: 1, rank: 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 0, completeBuffs: false);
            var guard = MakeMonster(10211, 1021, "果冻护卫", landId: 17, rank: 2);
            guard.FromLandId = 18;
            var p1 = MakePlayer(1, 0, landId: 2, hp: 10, maxHp: 10, bornLandId: 15);
            var sumInc = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { archInc, guard }, new[] { p1 }, localPlayerId: 1, candidateLandId: 2, context: ctx);
            var gInc = Assert.Single(sumInc.Entries);
            Assert.Equal(10211, gInc.MonsterId);
            Assert.Equal(0.9, gInc.AttackProbability, 4);
            Assert.Equal(0.0, gInc.MinAttackProbabilityAcrossReachableStates, 4);

            // 2) Unknown cooldown on 5-stack Archmage: no-cast branch MUST prevent exiled teammate from causing false Safe!
            var archUnkCd = MakeMonster(10782, MonsterDiceModel.HeroIdJellyArchmage_1078, "果冻大法师",
                landId: 9, rank: 1, diceMode: MonsterDiceMode.ImmovableZero, cdRem: 0, cdKnown: false, stacks1078: 5);
            var guardBlk = MakeMonster(10212, 1021, "果冻护卫", landId: 1, rank: 2);
            guardBlk.FromLandId = 0;
            var p1At4 = MakePlayer(1, 0, landId: 4, hp: 10, maxHp: 10, bornLandId: 15);
            var p2At10 = MakePlayer(2, 1, landId: 10, hp: 10, maxHp: 10, bornLandId: 2);
            var sumUnkCd = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { archUnkCd, guardBlk }, new[] { p1At4, p2At10 }, localPlayerId: 1, candidateLandId: 4, context: ctx);
            Assert.False(sumUnkCd.IsSafe);
            Assert.Contains(sumUnkCd.Entries, e => e.MonsterId == 10212 && Math.Abs(e.AttackProbability - 0.8) < 1e-4);

            // 3) Unknown actor Born with feasible Born tiles {2,3}: 5-stack 1078 + non-aggressive moving 1019 (40/100) -> max 6 dmg!
            var board16 = BuildLineBoard(16);
            var ctxBorn = new LandingEvaluationContext
            {
                Difficulty = 4,
                MapId = 82012,
                TileStops = new Dictionary<int, TileStopFlags>
                {
                    [2] = TileStopFlags.BornTile,
                    [3] = TileStopFlags.BornTile
                }
            };
            var arch0 = MakeMonster(10783, MonsterDiceModel.HeroIdJellyArchmage_1078, "果冻大法师",
                landId: 0, rank: 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5);
            var deanMove = MakeMonster(10191, MonsterDiceModel.HeroIdActingDean_1019, "代理院长",
                landId: 0, rank: 2, hp: 40, maxHp: 100, aggressive: false);
            var p1UnkBorn = MakePlayer(1, 0, landId: 1, hp: 10, maxHp: 10, bornLandId: -1);
            var sumUnkBorn = LandingThreatPredictor.EvaluateCandidate(
                board16, new[] { arch0, deanMove }, new[] { p1UnkBorn }, localPlayerId: 1, candidateLandId: 1, context: ctxBorn);
            Assert.Equal(6, sumUnkBorn.TotalDirectDamageMax);
        }

        [Fact]
        public void ActingDean1019_CriticalCounter_HandlesLoopsFacingUncertainSwallowAndHiddenTeammate()
        {
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            // 1) Directed 7-tile cycle 0->1->...->6->0: rolling 7 returns Dean to 0 (dist(0,6)=6 > 5 -> 3 dmg!).
            var cycleNodes = new LandNodeSnapshot[7];
            for (int i = 0; i < 7; i++)
                cycleNodes[i] = new LandNodeSnapshot(i, new[] { (i + 1) % 7 });
            var cycleBoard = new BoardGraph(cycleNodes);
            var deanLoop = MakeMonster(10191, MonsterDiceModel.HeroIdActingDean_1019, "代理院长",
                landId: 0, rank: 1, hp: 35, maxHp: 100, aggressive: true);
            var pStealth = MakePlayer(1, 0, landId: 6, canBeAttacked: false);
            var sumLoop = LandingThreatPredictor.EvaluateCandidate(
                cycleBoard, new[] { deanLoop }, new[] { pStealth }, localPlayerId: 1, candidateLandId: 6, context: ctx);
            Assert.Equal(3, sumLoop.TotalDirectDamageMax);

            // 2) Respect FrontNodeIds / FromLandId: Dean at tile 1 facing forward [2] with max 1 step cannot step backward to 0 (dist 6).
            var line8 = BuildLineBoard(8);
            var deanFace = MakeMonster(10192, MonsterDiceModel.HeroIdActingDean_1019, "代理院长",
                landId: 1, rank: 1, hp: 35, maxHp: 100, aggressive: false);
            deanFace.FrontNodeIds = new[] { 2 };
            deanFace.FromLandId = 0;
            deanFace.ExtraMinusMovePoint = 9; // rolls 0..1 -> only tiles 1 or 2 reachable (dist <= 5 from actor at 6)
            var pAt6 = MakePlayer(1, 0, landId: 6);
            var sumFace = LandingThreatPredictor.EvaluateCandidate(
                line8, new[] { deanFace }, new[] { pAt6 }, localPlayerId: 1, candidateLandId: 6, context: ctx);
            Assert.Equal(0, sumFace.TotalDirectDamageMax);

            // 3) Uncertain Swallow haste (Dean has incomplete buff inventory -> Swallow puts Dean in SwallowUncertainFuture):
            //    base roll=1 (without +2) leaves dist 6 -> 3 dmg MUST NOT be dropped by +2 substitution!
            var line14 = BuildLineBoard(14);
            var swallow = MakeMonster(10431, MonsterDiceModel.HeroIdSwallow_1043, "迎宾燕",
                landId: 0, rank: 1, aggressive: false, diceMode: MonsterDiceMode.ImmovableZero);
            var deanSw = MakeMonster(10193, MonsterDiceModel.HeroIdActingDean_1019, "代理院长",
                landId: 0, rank: 2, hp: 40, maxHp: 100, aggressive: false, completeBuffs: false);
            var pAt7 = MakePlayer(1, 0, landId: 7);
            var sumSw = LandingThreatPredictor.EvaluateCandidate(
                line14, new[] { swallow, deanSw }, new[] { pAt7 }, localPlayerId: 1, candidateLandId: 7, context: ctx);
            Assert.Equal(3, sumSw.TotalDirectDamageMax);

            // Unknown-CD Swallow alone also must NOT report false Safe under Assault Gate (PreserveRosterIncompleteness=true)!
            var deanSwComplete = MakeMonster(10195, MonsterDiceModel.HeroIdActingDean_1019, "代理院长",
                landId: 0, rank: 2, hp: 40, maxHp: 100, aggressive: false, completeBuffs: true);
            var swallowUnkCd = MakeMonster(10432, MonsterDiceModel.HeroIdSwallow_1043, "迎宾燕",
                landId: 0, rank: 1, aggressive: false, diceMode: MonsterDiceMode.ImmovableZero, cdRem: 0, cdKnown: false);
            var sumSwUnkCd = LandingThreatPredictor.EvaluateCandidate(
                line14, new[] { swallowUnkCd, deanSwComplete }, new[] { pAt7 }, localPlayerId: 1, candidateLandId: 7,
                context: new LandingEvaluationContext { Difficulty = 4, MapId = 82012, PreserveRosterIncompleteness = true });
            Assert.False(sumSwUnkCd.IsSafe);

            // 4) Hidden unplaced teammate (LandId=-1): Dean moves to origin 1 (dist(1,7)=6>5, splash dist(7,6)=1<=4 -> 3 dmg!).
            var deanHid = MakeMonster(10194, MonsterDiceModel.HeroIdActingDean_1019, "代理院长",
                landId: 0, rank: 1, hp: 40, maxHp: 100, aggressive: false);
            deanHid.ExtraMinusMovePoint = 8; // rolls 0..2 -> origins 0, 1, 2
            var pHiddenTm = MakePlayer(2, 1, landId: -1, hp: 12, maxHp: 12);
            var sumHid = LandingThreatPredictor.EvaluateCandidate(
                line8, new[] { deanHid }, new[] { pAt6, pHiddenTm }, localPlayerId: 1, candidateLandId: 6, context: ctx);
            Assert.Equal(3, sumHid.TotalDirectDamageMax);
        }

        [Fact]
        public void PortalMerges_SeparateRangedFromMovement_PreserveLabels_AndDistinguishPartialExile()
        {
            var board = BuildLineBoard(15);

            // 1) Portal with exits 4 and 8, marked actor, mobile 1077 at 0 -> Ranged 50% + Movement 50%, both labeled properly!
            var ctxPortal1077 = new LandingEvaluationContext
            {
                Difficulty = 4,
                MapId = 82012,
                TileLandTypes = new Dictionary<int, int>
                {
                    [12] = LandingEvaluationContext.LandTypePortal,
                    [4] = LandingEvaluationContext.LandTypePortal,
                    [8] = LandingEvaluationContext.LandTypePortal
                }
            };
            var duelist = MakeMonster(10771, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者", landId: 0, rank: 1);
            var p1Marked = MakePlayer(1, 0, landId: 12, problemStudent: true);
            var sumP1077 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { duelist }, new[] { p1Marked }, localPlayerId: 1, candidateLandId: 12, context: ctxPortal1077);
            Assert.Equal(2, sumP1077.Entries.Count);
            var rangedEntry = Assert.Single(sumP1077.Entries, e => e.CustomActionLabel == "远程挑战");
            var moveEntry = Assert.Single(sumP1077.Entries, e => string.IsNullOrEmpty(e.CustomActionLabel));
            Assert.Equal(0.5, rangedEntry.AttackProbability, 4);
            Assert.Equal(0.5, moveEntry.AttackProbability, 4);
            Assert.Contains("远程挑战：50.00%", sumP1077.FullCardText);

            // 2) Portal with exits 1 and 10, 5-stack immovable 1078 at 0, high-HP teammate at 6 ->
            // Exit 1 exiles actor (3 dmg), Exit 10 splashes actor via Tier 2 while teammate is exiled (3 dmg).
            // Damage is guaranteed 3, but exile is ONLY partial -> badge MUST show "放逐?", NEVER "放逐!"!
            var ctxPortal1078 = new LandingEvaluationContext
            {
                Difficulty = 4,
                MapId = 82012,
                TileLandTypes = new Dictionary<int, int>
                {
                    [12] = LandingEvaluationContext.LandTypePortal,
                    [1] = LandingEvaluationContext.LandTypePortal,
                    [10] = LandingEvaluationContext.LandTypePortal
                }
            };
            var arch5 = MakeMonster(10781, MonsterDiceModel.HeroIdJellyArchmage_1078, "果冻大法师",
                landId: 0, rank: 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5);
            var pActorLow = MakePlayer(1, 0, landId: 12, hp: 8, maxHp: 8, bornLandId: 13);
            var pTmHigh = MakePlayer(2, 1, landId: 6, hp: 12, maxHp: 12, bornLandId: 14);
            var sumP1078 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { arch5 }, new[] { pActorLow, pTmHigh }, localPlayerId: 1, candidateLandId: 12, context: ctxPortal1078);
            Assert.Equal(3, sumP1078.TotalDirectDamageMin);
            Assert.Equal(3, sumP1078.TotalDirectDamageMax);
            var dde1078 = Assert.Single(sumP1078.DirectDamageEntries);
            Assert.True(dde1078.TeleportsToBorn);
            Assert.False(dde1078.TeleportsToBornCertain);
            Assert.Contains("放逐?", LandingBadgeFormatter.FormatThreatCore(sumP1078));
            Assert.DoesNotContain("放逐!", LandingBadgeFormatter.FormatThreatCore(sumP1078));
            Assert.Contains("[可能放逐]", sumP1078.FullCardText);
            var moreExits = new Dictionary<int, int>(ctxPortal1078.TileLandTypes) { [11] = LandingEvaluationContext.LandTypePortal };
            ctxPortal1078.TileLandTypes = moreExits;
            var split = LandingThreatPredictor.EvaluateCandidate(board, new[] { arch5 }, new[] { pActorLow, pTmHigh },
                1, 12, context: ctxPortal1078);
            Assert.Contains("66.67%) [可能放逐]", split.FullCardText);

            // 3) Dense badge fallback for guaranteed exile retains 放逐!
            var sumGuarExile = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { arch5 }, new[] { MakePlayer(1, 0, landId: 1, hp: 8, maxHp: 8, bornLandId: 13) },
                localPlayerId: 1, candidateLandId: 1, context: new LandingEvaluationContext { Difficulty = 4, MapId = 82012 });
            var fallbacks = LandingBadgeFormatter.BuildCompactBadgeFallbacks(1, sumGuarExile, hasVisibleLegend: false);
            Assert.Contains(fallbacks, f => f.Contains("放逐!"));
        }

        [Fact]
        public void UnplacedTeammateFallback_PreservesGuaranteedMartialLaw101812()
        {
            var board = BuildLineBoard(20);
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };
            var officer = MakeMonster(10181, MonsterDiceModel.HeroIdSecurityOfficer_1018, "危机统辖安全官",
                landId: 0, rank: 1, hp: 200, maxHp: 200, diceMode: MonsterDiceMode.ImmovableZero);
            var guard = MakeMonster(10211, 1021, "果冻护卫", landId: 12, rank: 2);
            guard.FromLandId = 11;
            var p1 = MakePlayer(1, 0, landId: 15, problemStudent: true);
            var p2Unplaced = MakePlayer(2, 1, landId: -1, problemStudent: true);
            var p3Unplaced = MakePlayer(3, 2, landId: -1, problemStudent: true);

            var sum = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { officer, guard }, new[] { p1, p2Unplaced, p3Unplaced },
                localPlayerId: 1, candidateLandId: 15, context: ctx);
            Assert.Equal(1.0, sum.AnyAttackProbability, 4);
            Assert.Equal(1.0, sum.MinAnyAttackProbability, 4);
            Assert.True(sum.IsAnyAttackExactCertain);
            Assert.Contains(sum.Entries, e => e.MonsterId == 10181 && e.CustomActionLabel == "戒严·远程挑战" && e.MinAcrossReachableIsExactCertain);
        }

        [Fact]
        public void R2_P1_ExtremeMechanics_FalseSafeAndBoundsRegressions()
        {
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            // #01: Unknown-CD 5-stack 1078 at 9, marked actor at 4, teammate at 10 (Born 2), immovable 1077 at 0 -> NOT Safe!
            var board12 = BuildLineBoard(12);
            var archUnk = MakeMonster(10781, MonsterDiceModel.HeroIdJellyArchmage_1078, "果冻大法师",
                landId: 9, rank: 1, diceMode: MonsterDiceMode.ImmovableZero, cdRem: 0, cdKnown: false, stacks1078: 5);
            var duelist0 = MakeMonster(10771, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 0, rank: 2, diceMode: MonsterDiceMode.ImmovableZero);
            var p1At4 = MakePlayer(1, 0, landId: 4, problemStudent: true, bornLandId: 11);
            var p2At10 = MakePlayer(2, 1, landId: 10, bornLandId: 2);
            var s01 = LandingThreatPredictor.EvaluateCandidate(
                board12, new[] { archUnk, duelist0 }, new[] { p1At4, p2At10 }, localPlayerId: 1, candidateLandId: 4, context: ctx);
            Assert.False(s01.IsSafe);
            Assert.True(s01.TotalDirectDamageMax >= 2);
            Assert.True(s01.AnyAttackProbability > 0.0);

            // #02: Unplaced untargetable/unattackable marked P3 still counts toward 101812 Martial Law!
            var officerImmov = MakeMonster(10181, MonsterDiceModel.HeroIdSecurityOfficer_1018, "危机统辖安全官",
                landId: 0, rank: 1, hp: 200, maxHp: 200, diceMode: MonsterDiceMode.ImmovableZero);
            var p1M = MakePlayer(1, 0, landId: 8, problemStudent: true);
            var p2M = MakePlayer(2, 1, landId: 9, problemStudent: true);
            var p3HiddenUntarg = MakePlayer(3, 2, landId: -1, problemStudent: true, canBeAttacked: false);
            p3HiddenUntarg.IsTargetable = false;
            p3HiddenUntarg.IsSkillTargetable = false;
            var s02 = LandingThreatPredictor.EvaluateCandidate(
                board12, new[] { officerImmov }, new[] { p1M, p2M, p3HiddenUntarg }, localPlayerId: 1, candidateLandId: 8, context: ctx);
            Assert.Equal(1.0, s02.MinAnyAttackProbability, 4);
            Assert.Equal(1.0, s02.AnyAttackProbability, 4);

            // #03: Incomplete actor mark with mobile 1018 at 10 facing 11 and marked teammates at 14 & 15 -> 100% reversal max!
            var board18 = BuildLineBoard(18);
            var officerMob = MakeMonster(10182, MonsterDiceModel.HeroIdSecurityOfficer_1018, "危机统辖安全官",
                landId: 10, rank: 1, hp: 200, maxHp: 200);
            officerMob.FromLandId = 9;
            officerMob.FrontNodeIds = new[] { 11 };
            officerMob.BossLockInferenceReady = true;
            var p1Inc = MakePlayer(1, 0, landId: 9, problemStudent: false);
            p1Inc.HasCompleteBuffInventory = false;
            var p2At14 = MakePlayer(2, 1, landId: 14, problemStudent: true);
            var p3At15 = MakePlayer(3, 2, landId: 15, problemStudent: true);
            var s03 = LandingThreatPredictor.EvaluateCandidate(
                board18, new[] { officerMob }, new[] { p1Inc, p2At14, p3At15 }, localPlayerId: 1, candidateLandId: 9, context: ctx);
            Assert.Equal(1.0, s03.AnyAttackProbability, 4);

            // #04: Taunt reverses 1019 onto tile 4 (combat stop) -> actor at 10 (dist 6 > 5) takes 3 Counter dmg!
            var deanTaunt = MakeMonster(10191, MonsterDiceModel.HeroIdActingDean_1019, "代理院长",
                landId: 5, rank: 1, hp: 40, maxHp: 100, aggressive: true);
            deanTaunt.FromLandId = 4;
            deanTaunt.FrontNodeIds = new[] { 6 };
            deanTaunt.IsTaunted = true;
            deanTaunt.TauntTargetPlayerId = 2;
            var p1At10 = MakePlayer(1, 0, landId: 10);
            var p2Taunter = MakePlayer(2, 1, landId: 4);
            var s04 = LandingThreatPredictor.EvaluateCandidate(
                board12, new[] { deanTaunt }, new[] { p1At10, p2Taunter }, localPlayerId: 1, candidateLandId: 10, context: ctx);
            Assert.Equal(3, s04.TotalDirectDamageMax);

            // #05: Dead-end 6 stops 1019 (no artificial bounce back to 5) -> guaranteed 3 dmg at actor 0!
            var board7 = BuildLineBoard(7);
            var deanDeadEnd = MakeMonster(10192, MonsterDiceModel.HeroIdActingDean_1019, "代理院长",
                landId: 5, rank: 1, hp: 40, maxHp: 100, aggressive: false);
            deanDeadEnd.FromLandId = 4;
            deanDeadEnd.FrontNodeIds = new[] { 6 };
            deanDeadEnd.ExtraAddMovePoint = 2;
            var p1At0 = MakePlayer(1, 0, landId: 0);
            var s05 = LandingThreatPredictor.EvaluateCandidate(
                board7, new[] { deanDeadEnd }, new[] { p1At0 }, localPlayerId: 1, candidateLandId: 0, context: ctx);
            Assert.Equal(3, s05.TotalDirectDamageMin);
            Assert.Equal(3, s05.TotalDirectDamageMax);

            // #06: Directed line 0->..->16, two unplaced teammates (>256 product) stop aggressive 1019 at 1 -> 3 dmg at 7!
            var dirNodes = new LandNodeSnapshot[17];
            for (int i = 0; i < 17; i++)
                dirNodes[i] = new LandNodeSnapshot(i, i < 16 ? new[] { i + 1 } : Array.Empty<int>());
            var dirBoard17 = new BoardGraph(dirNodes);
            var deanAgg = MakeMonster(10193, MonsterDiceModel.HeroIdActingDean_1019, "代理院长",
                landId: 0, rank: 1, hp: 40, maxHp: 100, aggressive: true);
            deanAgg.ExtraAddMovePoint = 2;
            var p1Stealth7 = MakePlayer(1, 0, landId: 7, canBeAttacked: false);
            var p2Unp = MakePlayer(2, 1, landId: -1);
            var p3Unp = MakePlayer(3, 2, landId: -1);
            var s06 = LandingThreatPredictor.EvaluateCandidate(
                dirBoard17, new[] { deanAgg }, new[] { p1Stealth7, p2Unp, p3Unp }, localPlayerId: 1, candidateLandId: 7, context: ctx);
            Assert.Equal(3, s06.TotalDirectDamageMax);

            // #08: Two unplaced teammates (>256 product) as Exile competitors keep Guard 1021 threat alive at tile 3!
            var board20 = BuildLineBoard(20);
            var arch5 = MakeMonster(10782, MonsterDiceModel.HeroIdJellyArchmage_1078, "果冻大法师",
                landId: 0, rank: 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5);
            var guard4 = MakeMonster(10211, 1021, "果冻护卫", landId: 4, rank: 2);
            guard4.FromLandId = 5;
            var p1At3 = MakePlayer(1, 0, landId: 3, bornLandId: 18);
            var s08 = LandingThreatPredictor.EvaluateCandidate(
                board20, new[] { arch5, guard4 }, new[] { p1At3, p2Unp, p3Unp }, localPlayerId: 1, candidateLandId: 3, context: ctx);
            Assert.False(s08.IsSafe);
            Assert.Contains(s08.Entries, e => e.MonsterId == 10211 && e.AttackProbability >= 0.99);
        }

        [Fact]
        public void R2_P2_ExtremeMechanics_PrecisionAndMergeRegressions()
        {
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

            // #22: Incomplete-stack 1078 at 3 (actor at 4, Born 5) -> mobile 1018 at 0 -> immovable 1077 at 6: exact 1.00 expected attacks!
            var board10 = BuildLineBoard(10);
            var archInc = MakeMonster(10781, MonsterDiceModel.HeroIdJellyArchmage_1078, "果冻大法师",
                landId: 3, rank: 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 0, completeBuffs: false);
            var officer0 = MakeMonster(10181, MonsterDiceModel.HeroIdSecurityOfficer_1018, "危机统辖安全官",
                landId: 0, rank: 2, hp: 200, maxHp: 200);
            officer0.FrontNodeIds = new[] { 1 };
            var duelist6 = MakeMonster(10771, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 6, rank: 3, diceMode: MonsterDiceMode.ImmovableZero);
            var p1M4 = MakePlayer(1, 0, landId: 4, bornLandId: 5, problemStudent: true);
            var s22 = LandingThreatPredictor.EvaluateCandidate(
                board10, new[] { archInc, officer0, duelist6 }, new[] { p1M4 }, localPlayerId: 1, candidateLandId: 4, context: ctx);
            Assert.Equal(1.0, s22.ExpectedAttackCount, 4);
            Assert.Equal(1.0, s22.ExpectedAttackCountMin, 4);

            // #24: Possibly-marked 3rd player + immovable 1018 + immovable 1077 -> exact 1.00 expected attacks!
            var board12 = BuildLineBoard(12);
            var officerImmov = MakeMonster(10182, MonsterDiceModel.HeroIdSecurityOfficer_1018, "危机统辖安全官",
                landId: 0, rank: 1, hp: 200, maxHp: 200, diceMode: MonsterDiceMode.ImmovableZero);
            var duelist0 = MakeMonster(10772, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 0, rank: 2, diceMode: MonsterDiceMode.ImmovableZero);
            var p1M1 = MakePlayer(1, 0, landId: 1, problemStudent: true);
            var p2M8 = MakePlayer(2, 1, landId: 8, problemStudent: true);
            var p3Poss = MakePlayer(3, 2, landId: 10, problemStudent: false);
            p3Poss.HasCompleteBuffInventory = false;
            var s24 = LandingThreatPredictor.EvaluateCandidate(
                board12, new[] { officerImmov, duelist0 }, new[] { p1M1, p2M8, p3Poss }, localPlayerId: 1, candidateLandId: 1, context: ctx);
            Assert.Equal(1.0, s24.ExpectedAttackCount, 4);
            Assert.Equal(1.0, s24.ExpectedAttackCountMin, 4);

            // #26: 7-node directed cycle, 1019 at 0 with +32 move -> 34-step walk lands at 6 (dist 6 > 5 from actor at 5) -> 3 dmg!
            var cyc7 = new LandNodeSnapshot[7];
            for (int i = 0; i < 7; i++) cyc7[i] = new LandNodeSnapshot(i, new[] { (i + 1) % 7 });
            var deanFast = MakeMonster(10191, MonsterDiceModel.HeroIdActingDean_1019, "代理院长",
                landId: 0, rank: 1, hp: 40, maxHp: 100, aggressive: true);
            deanFast.ExtraAddMovePoint = 32;
            var p1Stealth5 = MakePlayer(1, 0, landId: 5, canBeAttacked: false);
            var s26 = LandingThreatPredictor.EvaluateCandidate(
                new BoardGraph(cyc7), new[] { deanFast }, new[] { p1Stealth5 }, localPlayerId: 1, candidateLandId: 5, context: ctx);
            Assert.Equal(3, s26.TotalDirectDamageMax);
            deanFast.ExtraAddMovePoint = int.MaxValue;
            Assert.Equal(3, LandingThreatPredictor.EvaluateCandidate(new BoardGraph(cyc7), new[] { deanFast },
                new[] { p1Stealth5 }, 1, 5, context: ctx).TotalDirectDamageMax);

            // #27: Immovable 1019 at exact 60% HP (156/260) -> max 10% loss leaves 50%, cannot trigger strict <50% Counter!
            var dean60 = MakeMonster(10192, MonsterDiceModel.HeroIdActingDean_1019, "代理院长",
                landId: 0, rank: 1, hp: 156, maxHp: 260, diceMode: MonsterDiceMode.ImmovableZero);
            var p1At8 = MakePlayer(1, 0, landId: 8);
            var s27 = LandingThreatPredictor.EvaluateCandidate(
                board12, new[] { dean60 }, new[] { p1At8 }, localPlayerId: 1, candidateLandId: 8, context: ctx);
            Assert.Equal(0, s27.TotalDirectDamageMax);

            // #28: Incomplete 1078 at 0 + aggressive 1019 at 0 (+2 move): no cross-history stop-at-1 + actor-at-8 bleed (max 3, NOT 6)!
            var archInc0 = MakeMonster(10782, MonsterDiceModel.HeroIdJellyArchmage_1078, "果冻大法师",
                landId: 0, rank: 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 0, completeBuffs: false);
            var deanAgg2 = MakeMonster(10193, MonsterDiceModel.HeroIdActingDean_1019, "代理院长",
                landId: 0, rank: 2, hp: 40, maxHp: 100, aggressive: true);
            deanAgg2.ExtraAddMovePoint = 2;
            var p1At1Born8 = MakePlayer(1, 0, landId: 1, bornLandId: 8);
            var s28 = LandingThreatPredictor.EvaluateCandidate(
                board12, new[] { archInc0, deanAgg2 }, new[] { p1At1Born8 }, localPlayerId: 1, candidateLandId: 1, context: ctx);
            Assert.Equal(3, s28.TotalDirectDamageMax);

            // #31: Unknown teammate Born in {2,6} + 5-stack 1078 at 0 + Duelists at 0 & 8 -> exact 2 dmg!
            var ctxBorn26 = new LandingEvaluationContext
            {
                Difficulty = 4,
                MapId = 82012,
                TileStops = new Dictionary<int, TileStopFlags>
                {
                    [2] = TileStopFlags.BornTile,
                    [6] = TileStopFlags.BornTile
                }
            };
            var arch5At0 = MakeMonster(10783, MonsterDiceModel.HeroIdJellyArchmage_1078, "果冻大法师",
                landId: 0, rank: 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5);
            var dAt0 = MakeMonster(10773, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 0, rank: 2, diceMode: MonsterDiceMode.ImmovableZero);
            var dAt8 = MakeMonster(10774, MonsterDiceModel.HeroIdJellyDuelist_1077, "果冻决斗者",
                landId: 8, rank: 3, diceMode: MonsterDiceMode.ImmovableZero);
            var p1At4 = MakePlayer(1, 0, landId: 4, bornLandId: 4);
            var p2UnkBorn = MakePlayer(2, 1, landId: 1, bornLandId: -1);
            var s31 = LandingThreatPredictor.EvaluateCandidate(
                board12, new[] { arch5At0, dAt0, dAt8 }, new[] { p1At4, p2UnkBorn }, localPlayerId: 1, candidateLandId: 4, context: ctxBorn26);
            Assert.Equal(2, s31.TotalDirectDamageMin);
            Assert.Equal(2, s31.TotalDirectDamageMax);

            // #33: Portal 12 exits at 1 & 19 with distinct 5-stack 1078s at 0 & 20 -> badge shows guaranteed "放逐!"!
            var board21 = BuildLineBoard(21);
            var ctxPortal2 = new LandingEvaluationContext
            {
                Difficulty = 4,
                MapId = 82012,
                TileLandTypes = new Dictionary<int, int>
                {
                    [12] = LandingEvaluationContext.LandTypePortal,
                    [1] = LandingEvaluationContext.LandTypePortal,
                    [19] = LandingEvaluationContext.LandTypePortal
                }
            };
            var archLeft = MakeMonster(10784, MonsterDiceModel.HeroIdJellyArchmage_1078, "果冻大法师",
                landId: 0, rank: 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5);
            var archRight = MakeMonster(10785, MonsterDiceModel.HeroIdJellyArchmage_1078, "果冻大法师",
                landId: 20, rank: 2, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5);
            var p1P = MakePlayer(1, 0, landId: 12, hp: 8, maxHp: 8, bornLandId: 2);
            var p2P = MakePlayer(2, 1, landId: 10, hp: 20, maxHp: 20, bornLandId: 10);
            var s33 = LandingThreatPredictor.EvaluateCandidate(
                board21, new[] { archLeft, archRight }, new[] { p1P, p2P }, localPlayerId: 1, candidateLandId: 12, context: ctxPortal2);
            Assert.Contains("放逐!", LandingBadgeFormatter.FormatThreatCore(s33));

            // #34: 5-stack 1078 at 1 exiles actor at 2 to Born 15 -> Crane at 16 guarantees CraneWillTeleport!
            var board18 = BuildLineBoard(18);
            var arch1 = MakeMonster(10786, MonsterDiceModel.HeroIdJellyArchmage_1078, "果冻大法师",
                landId: 1, rank: 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5);
            var crane16 = MakeMonster(10451, MonsterDiceModel.HeroIdCrane_1045, "纸鹤",
                landId: 16, rank: 2, diceMode: MonsterDiceMode.ImmovableZero);
            var p1At2 = MakePlayer(1, 0, landId: 2, hp: 12, maxHp: 12, bornLandId: 15);
            var s34 = LandingThreatPredictor.EvaluateCandidate(
                board18, new[] { arch1, crane16 }, new[] { p1At2 }, localPlayerId: 1, candidateLandId: 2, context: ctx);
            Assert.True(s34.WillBeTeleportedByCrane);
            Assert.False(s34.CraneTeleportUncertain);
            Assert.Contains("鹤传! 放逐!", LandingBadgeFormatter.BuildCompactBadgeFallbacks(1, s34, false, true));
        }

        private static readonly LandingEvaluationContext Extreme = new LandingEvaluationContext { Difficulty = 4, MapId = 82012 };

        [Fact]
        public void R3_PursuitCanReverseBelowMartialLawThreshold()
        {
            var officer = MakeMonster(11, 1018, "Officer", 10, 1);
            officer.FromLandId = 9;
            officer.FrontNodeIds = new[] { 11 };
            var actor = MakePlayer(1, 0, 9);
            actor.HasCompleteBuffInventory = false;
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(18), new[] { officer }, new[] { actor }, 1, 9, context: Extreme);
            Assert.Equal(0, result.MinAnyAttackProbability);
            Assert.Equal(1, result.AnyAttackProbability, 6);
        }

        [Fact]
        public void R3_MartialLawClearsMarksBeforeLaterPursuit()
        {
            var stationary = MakeMonster(11, 1018, "First", 0, 1, diceMode: MonsterDiceMode.ImmovableZero);
            var mobile = MakeMonster(12, 1018, "Second", 10, 2);
            mobile.FromLandId = 9;
            mobile.FrontNodeIds = new[] { 11 };
            var players = new[] { MakePlayer(1, 0, 11), MakePlayer(2, 1, 9, problemStudent: true),
                MakePlayer(3, 2, 6, problemStudent: true), MakePlayer(4, 3, 5, problemStudent: true) };
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(15), new[] { stationary, mobile }, players, 1, 11, context: Extreme);
            Assert.Equal(1, result.MinAnyAttackProbability, 6);
            Assert.Equal(1, result.AnyAttackProbability, 6);
        }

        [Fact]
        public void R3_StationaryMartialLawAndDuelCannotUseSamePossibleMarkTwice()
        {
            var stationary = MakeMonster(11, 1018, "Officer", 0, 1, diceMode: MonsterDiceMode.ImmovableZero);
            var duel = MakeMonster(12, 1077, "Duel", 0, 2, diceMode: MonsterDiceMode.ImmovableZero);
            var actor = MakePlayer(1, 0, 1);
            actor.HasCompleteBuffInventory = false;
            var players = new[] { actor, MakePlayer(2, 1, 8, problemStudent: true), MakePlayer(3, 2, 10, problemStudent: true) };
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(12), new[] { stationary, duel }, players, 1, 1, context: Extreme);
            Assert.Equal(1, result.ExpectedAttackCount, 6);
            Assert.DoesNotContain(result.Entries, e => e.MonsterId == 12);
        }

        [Fact]
        public void R3_SwallowBothSpeedsRemoveMarkOnFirstStep()
        {
            var swallow = MakeMonster(11, 1043, "Swallow", 0, 1, aggressive: false, diceMode: MonsterDiceMode.ImmovableZero);
            var mobile = MakeMonster(12, 1018, "Officer", 0, 2, completeBuffs: false);
            var players = new[] { MakePlayer(1, 0, 1, problemStudent: true),
                MakePlayer(2, 1, 8, problemStudent: true), MakePlayer(3, 2, 10, problemStudent: true) };
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(12), new[] { swallow, mobile }, players, 1, 1, context: Extreme);
            Assert.Equal(1, result.ExpectedAttackCount, 6);
            Assert.Single(result.Entries);
        }

        [Fact]
        public void R3_DeanUsesLegalForkExitsAndChecksMissingFacing()
        {
            var nodes = new LandNodeSnapshot[8];
            for (int i = 0; i < 8; i++)
                nodes[i] = new LandNodeSnapshot(i, i == 0 || i == 7 ? new[] { 1 } :
                    i == 1 ? new[] { 2, 0, 7 } : i == 6 ? new[] { 5 } : new[] { i - 1, i + 1 });
            var board = new BoardGraph(nodes);
            var players = new[] { MakePlayer(1, 0, 6) };
            var dean = MakeMonster(11, 1019, "Dean", 0, 1, hp: 40);
            var result = LandingThreatPredictor.EvaluateCandidate(board, new[] { dean }, players, 1, 6, context: Extreme);
            Assert.Equal(0, result.TotalDirectDamageMax);
            var uncertain = MakeMonster(12, 1019, "Dean", 1, 1, hp: 40, aggressive: false);
            uncertain.ExtraAddMovePoint = -9;
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012, PreserveRosterIncompleteness = true };
            Assert.False(LandingThreatPredictor.EvaluateCandidate(board, new[] { uncertain }, players, 1, 6, context: ctx).IsSafe);
        }

        [Fact]
        public void R3_DeanCanReverseTowardUnplacedTaunter()
        {
            var nodes = new LandNodeSnapshot[17];
            for (int i = 0; i < nodes.Length; i++)
                nodes[i] = new LandNodeSnapshot(i, i == 0 ? new[] { 1 } : i == 6 ? new[] { 5 } :
                    i == 3 ? new[] { 2, 4 }.Concat(Enumerable.Range(7, 10)).ToArray() :
                    i >= 7 ? new[] { 3 } : new[] { i - 1, i + 1 });
            var dean = MakeMonster(11, 1019, "Dean", 1, 1, hp: 40);
            dean.FromLandId = 0;
            dean.FrontNodeIds = new[] { 2 };
            dean.IsTaunted = true;
            dean.TauntTargetPlayerId = 2;
            var players = new[] { MakePlayer(1, 0, 6, canBeAttacked: false), MakePlayer(2, 1, -1, hp: 5), MakePlayer(3, 2, -1, hp: 3) };
            var result = LandingThreatPredictor.EvaluateCandidate(new BoardGraph(nodes), new[] { dean }, players, 1, 6, context: Extreme);
            Assert.Equal(3, result.TotalDirectDamageMax);
        }

        [Theory]
        [InlineData(1019, 0, 6)]
        [InlineData(1078, 10, 5)]
        public void R3_UnknownBornOnDirectedBoardRetainsReachableDistantTargets(int hero, int start, int expected)
        {
            var nodes = new LandNodeSnapshot[257];
            for (int i = 0; i < nodes.Length; i++)
                nodes[i] = new LandNodeSnapshot(i, i == 256 ? Array.Empty<int>() : new[] { i + 1 });
            var mage = MakeMonster(11, 1078, "Exile", start, 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5);
            var next = MakeMonster(12, hero, "Next", start, 2, hp: 40, aggressive: false,
                diceMode: hero == 1019 ? MonsterDiceMode.StandardUniform1To10 : MonsterDiceMode.ImmovableZero);
            var actor = MakePlayer(1, 0, start + 1, hp: expected, bornLandId: -1);
            var result = LandingThreatPredictor.EvaluateCandidate(new BoardGraph(nodes), new[] { mage, next }, new[] { actor }, 1, start + 1, context: Extreme);
            Assert.Equal(expected, result.TotalDirectDamageMax);
        }

        [Fact]
        public void R3_MissedArchmageCastConstrainsHiddenTargetsForNextCast()
        {
            var a = MakeMonster(11, 1078, "First", 0, 1, diceMode: MonsterDiceMode.ImmovableZero);
            var b = MakeMonster(12, 1078, "Second", 19, 2, diceMode: MonsterDiceMode.ImmovableZero);
            var players = new[] { MakePlayer(1, 0, 2), MakePlayer(2, 1, -1, hp: 11, maxHp: 11), MakePlayer(3, 2, -1, hp: 1) };
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(20), new[] { a, b }, players, 1, 2, context: Extreme);
            Assert.Equal(2, result.TotalDirectDamageMin);
        }

        [Theory]
        [InlineData(1077)]
        [InlineData(1078)]
        public void R3_UnknownCooldownCanLeaveHigherHpVictimForCounter(int hero)
        {
            var first = MakeMonster(11, hero, "Jelly", 0, 1, diceMode: MonsterDiceMode.ImmovableZero, cdKnown: false);
            var dean = MakeMonster(12, 1019, "Dean", 0, 2, hp: 40, diceMode: MonsterDiceMode.ImmovableZero);
            var players = new[] { MakePlayer(1, 0, 10, hp: 6), MakePlayer(2, 1, 6, hp: 11, maxHp: 11), MakePlayer(3, 2, 16) };
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(17), new[] { first, dean }, players, 1, 10, context: Extreme);
            Assert.Equal(3, result.TotalDirectDamageMax);
        }

        [Fact]
        public void R3_RepeatExileCannotChangeAnUnknownBorn()
        {
            var a = MakeMonster(11, 1078, "First", 0, 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5);
            var b = MakeMonster(12, 1078, "Second", 0, 2, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5);
            var c = MakeMonster(13, 1078, "Third", 19, 3, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 1);
            var players = new[] { MakePlayer(1, 0, 3, bornLandId: 3), MakePlayer(2, 1, 1, hp: 20, maxHp: 20, bornLandId: -1) };
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(20), new[] { a, b, c }, players, 1, 3, context: Extreme);
            Assert.Equal(2, result.TotalDirectDamageMin);
        }

        [Fact]
        public void R3_GuardsCannotAttackAcrossMutuallyExclusiveDestinations()
        {
            var mage = MakeMonster(11, 1078, "Exile", 4, 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5, cdKnown: false);
            var left = MakeMonster(12, 1002, "Left", 0, 2);
            var right = MakeMonster(13, 1002, "Right", 21, 3);
            var players = new[] { MakePlayer(1, 0, 3, bornLandId: 18) };
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(22), new[] { mage, left, right }, players, 1, 3, context: Extreme);
            Assert.Equal(.8, result.AnyAttackProbability, 6);
            Assert.Equal(.8, result.MinAnyAttackProbability, 6);
        }

        [Fact]
        public void R3_ExileAcrossDifferentCastersIsCertainEvenWithDamageHidden()
        {
            var a = MakeMonster(11, 1078, "First", 0, 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5, cdKnown: false);
            var b = MakeMonster(12, 1078, "Second", 1, 2, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5);
            var players = new[] { MakePlayer(1, 0, 2, bornLandId: 6), MakePlayer(2, 1, 4) };
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(9), new[] { a, b }, players, 1, 2, context: Extreme);
            Assert.Contains("放逐!", LandingBadgeFormatter.FormatThreatCore(result));
            Assert.Contains("放逐!", LandingBadgeFormatter.FormatThreatCore(result, true));
            Assert.Contains("放逐", LandingThreatPredictor.FormatCardText(result, 4, true));
        }

        [Fact]
        public void R3_DeanCombatInjuryCannotAffectCounterFromAnEarlierRoll()
        {
            var nodes = new LandNodeSnapshot[11];
            for (int i = 0; i < nodes.Length; i++)
                nodes[i] = new LandNodeSnapshot(i, i == 4 ? new[] { 5, 8 } : i == 7 || i == 10 ? Array.Empty<int>() : new[] { i + 1 });
            var dean = MakeMonster(11, 1019, "Dean", 0, 1, hp: 40);
            var players = new[] { MakePlayer(1, 1, 10, hp: 8), MakePlayer(2, 0, 7, hp: 12, maxHp: 12) };
            var result = LandingThreatPredictor.EvaluateCandidate(new BoardGraph(nodes), new[] { dean }, players, 1, 10, context: Extreme);
            Assert.Equal(0, result.TotalDirectDamageMax);
        }

        [Fact]
        public void R3_CounterKeepsLateDistinctOriginWithHiddenStops()
        {
            var nodes = new LandNodeSnapshot[31];
            for (int i = 0; i < nodes.Length; i++)
                nodes[i] = new LandNodeSnapshot(i, i < 30 ? new[] { i + 1 } : Array.Empty<int>());
            var dean = MakeMonster(11, 1019, "Dean", 0, 1, hp: 40);
            dean.ExtraAddMovePoint = 7;
            var players = new[] { MakePlayer(1, 0, 27, hp: 8), MakePlayer(2, 1, 22, hp: 12, maxHp: 12),
                MakePlayer(3, 2, -1, hp: 1), MakePlayer(4, 3, -1, hp: 2) };
            var result = LandingThreatPredictor.EvaluateCandidate(new BoardGraph(nodes), new[] { dean }, players, 1, 27, context: Extreme);
            Assert.Equal(3, result.TotalDirectDamageMax);
        }

        [Theory]
        [InlineData(1, false, 3, 3)]
        [InlineData(1, true, 0, 3)]
        [InlineData(6, false, 2, 5)]
        public void DeanCounter_UsesStealthAfterDuelInEachHistory(
            int duelistTile, bool permanentImmunity, int expectedMin, int expectedMax)
        {
            var duelist = MakeMonster(11, 1077, "Duelist", duelistTile, 1, diceMode: MonsterDiceMode.ImmovableZero);
            var dean = MakeMonster(12, 1019, "Dean", 0, 2, hp: 40);
            var teammate = MakePlayer(2, 1, 3, problemStudent: true, canBeAttacked: false);
            teammate.HasUnchallengeableStealth = true;
            teammate.HasUnbreakableMovementImmunity = permanentImmunity;

            // Challenging P2 caps the Dean's walk at tile 3 unless permanent immunity remains.
            // From tile 6 the Duelist can instead hit P1 for 2, leaving P2 hidden and the path open.
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(12),
                new[] { duelist, dean }, new[] { MakePlayer(1, 0, 9), teammate }, 1, 9, context: Extreme);

            Assert.Equal(expectedMin, result.TotalDirectDamageMin);
            Assert.Equal(expectedMax, result.TotalDirectDamageMax);
        }

        [Fact]
        public void R4_DeanPositionExpiresEvenWhenCounterCannotCast()
        {
            var a = MakeMonster(11, 1019, "First", 0, 1);
            var b = MakeMonster(12, 1019, "Second", 12, 2, hp: 40, diceMode: MonsterDiceMode.ImmovableZero);
            var party = new[] { MakePlayer(1, 0, 5), MakePlayer(2, 1, 1, hp: 5) };
            Assert.Equal(3, LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(13), new[] { a, b }, party, 1, 5, context: Extreme).TotalDirectDamageMax);
        }

        [Fact]
        public void R4_DeanSwallowHasteUsesLongNetModifier()
        {
            var swallow = MakeMonster(11, 1043, "Swallow", 0, 1, aggressive: false, diceMode: MonsterDiceMode.ImmovableZero);
            var dean = MakeMonster(12, 1019, "Dean", 0, 2, hp: 40, aggressive: false);
            dean.ExtraAddMovePoint = dean.ExtraMinusMovePoint = int.MaxValue;
            var result = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(14), new[] { swallow, dean }, new[] { MakePlayer(1, 0, 2) }, 1, 2, context: Extreme);
            Assert.Equal(3, result.TotalDirectDamageMax);
        }

        [Fact]
        public void R4_MartialLawCountsOnlyRangedHitsBeforeCompression()
        {
            var officer = MakeMonster(11, 1018, "Officer", 0, 1);
            var party = new[] { MakePlayer(1, 0, 4, problemStudent: true), MakePlayer(2, 1, 20, problemStudent: true),
                MakePlayer(3, 2, 21, problemStudent: true), MakePlayer(4, 3, 22, problemStudent: true) };
            var s = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(25), new[] { officer }, party, 1, 4, context: Extreme);
            Assert.Equal(.3, Assert.Single(s.Entries, e => e.CustomActionLabel == "戒严·远程挑战").AttackProbability, 6);
            Assert.Equal(1, s.ExpectedAttackCount, 6);
        }

        [Fact]
        public void R4_NoHitAfterRerouteMustNotCertifyAnotherGuard()
        {
            var a = MakeMonster(11, 1018, "First", 7, 1);
            var b = MakeMonster(12, 1018, "Second", 10, 2);
            b.FromLandId = 9;
            b.FrontNodeIds = new[] { 11 };
            var guard = MakeMonster(13, 1021, "Guard", 19, 3);
            guard.FrontNodeIds = new[] { 18 };
            var party = new[] { MakePlayer(1, 0, 9), MakePlayer(2, 1, 8, problemStudent: true) };
            var s = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(25), new[] { a, b, guard }, party, 1, 9, context: Extreme);
            Assert.Equal(.1, s.AnyAttackProbability, 6);
        }

        [Theory]
        [InlineData(1078, 4)]
        [InlineData(1019, 5)]
        public void R4_BornPartitionTracksTeleportedSplashCenter(int hero, int damage)
        {
            var board = new BoardGraph(Enumerable.Range(0, 257).Select(i =>
                new LandNodeSnapshot(i, i == 256 ? Array.Empty<int>() : new[] { i + 1 })).ToArray());
            var crane = MakeMonster(11, 1045, "Crane", 0, 1, diceMode: MonsterDiceMode.ImmovableZero);
            var next = MakeMonster(12, hero, "Next", 0, 2, hp: 40, diceMode: MonsterDiceMode.ImmovableZero);
            var party = new[] { MakePlayer(1, 0, 1, hp: damage, bornLandId: -1), MakePlayer(2, 1, 2, hp: 20, maxHp: 20, bornLandId: 200) };
            var s = LandingThreatPredictor.EvaluateCandidate(board, new[] { crane, next }, party, 1, 1, context: Extreme);
            Assert.Equal(damage, s.TotalDirectDamageMax);
            Assert.False(s.IsSafe);
        }

        [Fact]
        public void R4_SplashMissNarrowsHiddenTeammatePosition()
        {
            var a = MakeMonster(11, 1078, "First", 0, 1, diceMode: MonsterDiceMode.ImmovableZero);
            var b = MakeMonster(12, 1078, "Second", 1, 2, diceMode: MonsterDiceMode.ImmovableZero);
            var party = new[] { MakePlayer(1, 0, 13), MakePlayer(2, 1, 6, hp: 12, maxHp: 12),
                MakePlayer(3, 2, -1, hp: 11, maxHp: 11), MakePlayer(4, 3, -1, hp: 1) };
            Assert.Equal(2, LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(17), new[] { a, b }, party, 1, 13, context: Extreme).TotalDirectDamageMin);
        }

        [Fact]
        public void R4_RepeatExileUsesNarrowedNancyDistance()
        {
            var a = MakeMonster(11, 1078, "First", 0, 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5);
            var b = MakeMonster(12, 1078, "Second", 0, 2, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5);
            var c = MakeMonster(13, 1022, "Third", 9, 3, diceMode: MonsterDiceMode.ImmovableZero);
            var tm = MakePlayer(2, 0, 1, hp: 12, maxHp: 12, bornLandId: -1, invulnShield: true);
            tm.HasNancyFirewallBuff = tm.HasNancyPvePassiveBuff = true;
            var party = new[] { MakePlayer(1, 1, 2, bornLandId: 2), tm };
            var s = LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(10), new[] { a, b, c }, party, 1, 2, context: Extreme);
            Assert.Equal(3, s.TotalDirectDamageMin);
        }

        private sealed class CountingStops : Dictionary<int, TileStopFlags>, IReadOnlyDictionary<int, TileStopFlags>
        {
            public int Scans;
            IEnumerator<KeyValuePair<int, TileStopFlags>> IEnumerable<KeyValuePair<int, TileStopFlags>>.GetEnumerator()
            {
                Scans++;
                return GetEnumerator();
            }
        }

        [Fact]
        public void R4_BornSplitCannotReopenRejectedPlacementProduct()
        {
            var stops = new CountingStops();
            for (int i = 0; i < 4; i++) stops[i] = TileStopFlags.BornTile;
            var caster = MakeMonster(11, 1078, "Exile", 0, 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5);
            var party = new[] { MakePlayer(1, 0, 2, bornLandId: 3), MakePlayer(2, 1, -1, hp: 5, bornLandId: -1),
                MakePlayer(3, 2, -1, hp: 6, bornLandId: -1) };
            var ctx = new LandingEvaluationContext { Difficulty = 4, MapId = 82012, TileStops = stops };
            LandingThreatPredictor.EvaluateCandidate(BuildLineBoard(16), new[] { caster }, party, 1, 2, context: ctx);
            // Each candidate scans the Born flags. Allow multiple scans per bounded evaluation.
            Assert.InRange(stops.Scans, 1, 256);
        }

#if HAS_GAME_REFS
        [Fact]
        public void R4_DenseCacheRechecksExileCertainty()
        {
            var a = MakeMonster(11, 1078, "First", 3, 1, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5, cdKnown: false);
            var b = MakeMonster(12, 1078, "Second", 1, 2, diceMode: MonsterDiceMode.ImmovableZero, stacks1078: 5);
            var board = BuildLineBoard(9);
            LandingTileThreatSummary At(int tile) => LandingThreatPredictor.EvaluateCandidate(board, new[] { a, b },
                new[] { MakePlayer(1, 0, 2, bornLandId: 6, invulnShield: true), MakePlayer(2, 1, tile) }, 1, 2, context: Extreme);
            var before = At(5);
            var after = At(0);
            Assert.Contains("放逐!", LandingBadgeFormatter.FormatThreatCore(before));
            Assert.Contains("放逐?", LandingBadgeFormatter.FormatThreatCore(after));
            var equal = typeof(Runtime.DashedOverlayRenderer).GetMethod("AreDenseSummaryOutputsEquivalent",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.False((bool)equal.Invoke(null, new object[] { before, after }));
        }
#endif
    }
}
