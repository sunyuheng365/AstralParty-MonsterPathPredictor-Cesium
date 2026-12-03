using System;
using System.Collections.Generic;
using Xunit;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Tests
{
    public class LandingDirectDamageTests
    {
        private static BoardGraph BuildLineBoard(int count)
        {
            var nodes = new LandNodeSnapshot[count];
            for (int i = 0; i < count; i++)
            {
                var neigh = new List<int>(2);
                if (i > 0) neigh.Add(i - 1);
                if (i + 1 < count) neigh.Add(i + 1);
                nodes[i] = new LandNodeSnapshot(i, neigh.ToArray());
            }
            return new BoardGraph(nodes);
        }

        private static BoardGraph BuildForkBoard()
        {
            // 0 -> 1 -> 2 -> {3, 6}; 3 -> 4 -> 5; 6 -> 7 -> 8
            return new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1, 3, 6 }),
                new LandNodeSnapshot(3, new[] { 2, 4 }),
                new LandNodeSnapshot(4, new[] { 3, 5 }),
                new LandNodeSnapshot(5, new[] { 4 }),
                new LandNodeSnapshot(6, new[] { 2, 7 }),
                new LandNodeSnapshot(7, new[] { 6, 8 }),
                new LandNodeSnapshot(8, new[] { 7 })
            });
        }

        private static TrackedPlayer MakePlayer(
            long id,
            int slot,
            int landId,
            int hp = 10,
            int maxHp = 10,
            bool completeBuffs = true)
        {
            return new TrackedPlayer
            {
                PlayerId = id,
                Slot = slot,
                Name = "P" + (slot + 1),
                LandId = landId,
                BornLandId = 0,
                Hp = hp,
                MaxHp = maxHp,
                HasHp = true,
                IsAlive = true,
                IsTargetable = true,
                IsSkillTargetable = true,
                CanBeAttacked = true,
                HasCompleteBuffInventory = completeBuffs,
                HasModityNum = true
            };
        }

        private static MonsterState MakeMonster(
            long id,
            int heroId,
            int landId,
            int weight = 10,
            int hp = 100,
            int maxHp = 100,
            int cdRem = 0,
            bool cdKnown = true)
        {
            bool nonMove = MonsterDiceModel.IsNonMovementCombatHero(heroId);
            return new MonsterState
            {
                MonsterId = id,
                HeroId = heroId,
                Name = "M" + heroId,
                DisplayName = "M" + heroId,
                ActionWeight = weight,
                ActionOrderRank = 1,
                SpawnSequence = 1,
                CurrentLandId = landId,
                FromLandId = -1,
                Hp = hp,
                MaxHp = maxHp,
                HasHp = true,
                IsNormalAggressive = !nonMove,
                InitiatesMovementCombat = !nonMove,
                DiceMode = heroId == MonsterDiceModel.HeroIdLoudmouth_1031 ? MonsterDiceMode.ImmovableZero : MonsterDiceMode.StandardUniform1To10,
                ActiveSkillCooldownRemaining = cdRem,
                ActiveSkillCooldownKnown = cdKnown,
                HasCompleteBuffInventory = true
            };
        }

        [Fact]
        public void Gawu1071_ExactSixtyPercentBoundary_AndRangeFiveCutoff()
        {
            var board = BuildLineBoard(12);
            var p1 = MakePlayer(1, 0, landId: 5, hp: 10, maxHp: 10);
            var ctxD2 = new LandingEvaluationContext { Difficulty = 2, MapId = 82017 };

            // 84/140 = 60.00% -> unconditional 3 dmg at dist == 5!
            var gawuHit84 = MakeMonster(100, MonsterDiceModel.HeroIdGawuKid_1071, landId: 0, weight: 70, hp: 84, maxHp: 140);
            gawuHit84.Has1071HighDiffPassive = true;
            var sHit = LandingThreatPredictor.EvaluateCandidate(board, new[] { gawuHit84 }, new[] { p1 }, 1, candidateLandId: 5, context: ctxD2);
            Assert.True(sHit.HasCertainDirectDamage);
            Assert.Equal(3, sHit.TotalDirectDamageMin);
            Assert.Equal(3, sHit.TotalDirectDamageMax);
            Assert.Contains("≤60%血5格内无条件", sHit.FormattedCardText);

            // 85/140 = 60.71% -> unmarked player is safe from 107113!
            var gawuMiss85 = MakeMonster(100, MonsterDiceModel.HeroIdGawuKid_1071, landId: 0, weight: 70, hp: 85, maxHp: 140);
            gawuMiss85.Has1071HighDiffPassive = true;
            var sMiss85 = LandingThreatPredictor.EvaluateCandidate(board, new[] { gawuMiss85 }, new[] { p1 }, 1, candidateLandId: 5, context: ctxD2);
            Assert.False(sMiss85.HasAnyDirectDamage);

            // 90/150 = 60.00% -> hit; 92/150 = 61.33% -> miss; dist == 6 -> miss even at 90/150!
            var gawu90 = MakeMonster(100, MonsterDiceModel.HeroIdGawuKid_1071, landId: 0, weight: 70, hp: 90, maxHp: 150);
            gawu90.Has1071HighDiffPassive = true;
            var sHit90 = LandingThreatPredictor.EvaluateCandidate(board, new[] { gawu90 }, new[] { p1 }, 1, candidateLandId: 5, context: ctxD2);
            Assert.Equal(3, sHit90.TotalDirectDamageMin);
            var sOutRange6 = LandingThreatPredictor.EvaluateCandidate(board, new[] { gawu90 }, new[] { p1 }, 1, candidateLandId: 6, context: ctxD2);
            Assert.False(sOutRange6.HasAnyDirectDamage);

            var gawu92 = MakeMonster(100, MonsterDiceModel.HeroIdGawuKid_1071, landId: 0, weight: 70, hp: 92, maxHp: 150);
            gawu92.Has1071HighDiffPassive = true;
            var sMiss92 = LandingThreatPredictor.EvaluateCandidate(board, new[] { gawu92 }, new[] { p1 }, 1, candidateLandId: 5, context: ctxD2);
            Assert.False(sMiss92.HasAnyDirectDamage);

            // Marked player (10711103) at full HP in D0 still takes 3 dmg at dist <= 5.
            p1.HasGawuAttentionMark = true;
            var gawuD0 = MakeMonster(100, MonsterDiceModel.HeroIdGawuKid_1071, landId: 0, weight: 70, hp: 140, maxHp: 140);
            var sMarkedD0 = LandingThreatPredictor.EvaluateCandidate(board, new[] { gawuD0 }, new[] { p1 }, 1, candidateLandId: 5, context: new LandingEvaluationContext { Difficulty = 0, MapId = 82017 });
            Assert.True(sMarkedD0.HasCertainDirectDamage);
            Assert.Equal(3, sMarkedD0.TotalDirectDamageMin);
        }

        [Fact]
        public void CollectorBear1073_ChainsIntoGawu1071_EvenWhenBearHitBlockedByShield()
        {
            var board = BuildLineBoard(10);
            var p1 = MakePlayer(1, 0, landId: 4, hp: 5, maxHp: 10);
            var bear = MakeMonster(201, MonsterDiceModel.HeroIdCollectorBear_1073, landId: 2, weight: 20, hp: 30, maxHp: 30);
            var gawu = MakeMonster(202, MonsterDiceModel.HeroIdGawuKid_1071, landId: 0, weight: 70, hp: 140, maxHp: 140);
            var ctx = new LandingEvaluationContext { Difficulty = 0, MapId = 82017 };

            // Bear (w=20) hits P1 for 2 dmg + applies 10711103 -> Gawu (w=70) follows up for 3 dmg -> total 5 dmg (certain lethal on 5 HP!)
            var unshielded = LandingThreatPredictor.EvaluateCandidate(board, new[] { gawu, bear }, new[] { p1 }, 1, candidateLandId: 4, context: ctx);
            Assert.True(unshielded.HasCertainDirectDamage);
            Assert.Equal(5, unshielded.TotalDirectDamageMin);
            Assert.Equal(5, unshielded.TotalDirectDamageMax);
            Assert.True(unshielded.DirectDamageLethalCertain);

            // With 1071101 shield & Bear movement combat active (R3-H1): Bear's movement fight can injure 5-HP P1 to <=3 HP,
            // so Gawu's 3-dmg follow-up carries DirectDamageLethalRisk=true; without movement combat, 3 dmg on 5 HP is non-lethal!
            p1.HasSkillDamageInvuln = true;
            var shieldedWithCombat = LandingThreatPredictor.EvaluateCandidate(board, new[] { gawu, bear }, new[] { p1 }, 1, candidateLandId: 4, context: ctx);
            Assert.True(shieldedWithCombat.HasCertainDirectDamage);
            Assert.Equal(3, shieldedWithCombat.TotalDirectDamageMin);
            Assert.Equal(3, shieldedWithCombat.TotalDirectDamageMax);
            Assert.True(shieldedWithCombat.DirectDamageLethalRisk);

            bear.InitiatesMovementCombat = false;
            bear.DiceMode = MonsterDiceMode.ImmovableZero;
            var shieldedSkillOnly = LandingThreatPredictor.EvaluateCandidate(board, new[] { gawu, bear }, new[] { p1 }, 1, candidateLandId: 4, context: ctx);
            Assert.True(shieldedSkillOnly.HasCertainDirectDamage);
            Assert.Equal(3, shieldedSkillOnly.TotalDirectDamageMin);
            Assert.Equal(3, shieldedSkillOnly.TotalDirectDamageMax);
            Assert.False(shieldedSkillOnly.DirectDamageLethalRisk);
        }

        [Fact]
        public void JellyMage1022_ConditionalOutsideFive_AndUnreachableSentinelGuard()
        {
            // Disconnected tile 9 verifies int.MaxValue distance does NOT satisfy dist > 5!
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1, 3 }),
                new LandNodeSnapshot(3, new[] { 2, 4 }),
                new LandNodeSnapshot(4, new[] { 3, 5 }),
                new LandNodeSnapshot(5, new[] { 4, 6 }),
                new LandNodeSnapshot(6, new[] { 5 }),
                new LandNodeSnapshot(9, Array.Empty<int>())
            });
            var mage = MakeMonster(301, MonsterDiceModel.HeroIdJellyMage_1022, landId: 0, weight: 20);
            var p1 = MakePlayer(1, 0, landId: 6, hp: 10, maxHp: 10);
            var p2 = MakePlayer(2, 1, landId: 6, hp: 10, maxHp: 10);

            // Dist == 5 -> safe from 102201
            var at5 = LandingThreatPredictor.EvaluateCandidate(board, new[] { mage }, new[] { p1 }, 1, candidateLandId: 5);
            Assert.False(at5.HasAnyDirectDamage);

            // Dist == 6 -> 3 dmg; equal HP tie breaks by min Slot (P1 slot 0 wins over P2 slot 1)
            var at6 = LandingThreatPredictor.EvaluateCandidate(board, new[] { mage }, new[] { p1, p2 }, 1, candidateLandId: 6);
            Assert.True(at6.HasCertainDirectDamage);
            Assert.Equal(3, at6.TotalDirectDamageMin);
            Assert.Equal(3, at6.TotalDirectDamageMax);

            // If P2 (slot 1) has higher HP (12 > 10), P2 takes the hit and P1 is safe from 102201!
            p2.Hp = 12;
            p2.MaxHp = 12;
            var p2Higher = LandingThreatPredictor.EvaluateCandidate(board, new[] { mage }, new[] { p1, p2 }, 1, candidateLandId: 6);
            Assert.False(p2Higher.HasAnyDirectDamage);

            // Unreachable disconnected tile 9 -> distance is int.MaxValue -> MUST NOT trigger dist > 5!
            var disconnected = LandingThreatPredictor.EvaluateCandidate(board, new[] { mage }, new[] { p1 }, 1, candidateLandId: 9);
            Assert.False(disconnected.HasAnyDirectDamage);
        }

        [Fact]
        public void RemainingDirectDamageRoster_1004_1010_1016_1026_1031_1038_1039_1072()
        {
            var board = BuildLineBoard(12);
            var p1 = MakePlayer(1, 0, landId: 4, hp: 10, maxHp: 10);

            // 1004: awake CD=0 -> 4 dmg; dormant sleeping -> 0 dmg; CD=2 -> 0 dmg
            var boss1004 = MakeMonster(401, MonsterDiceModel.HeroIdPirateBoss_1004, landId: 0, weight: 20, cdRem: 0, cdKnown: true);
            var s1004Awake = LandingThreatPredictor.EvaluateCandidate(board, new[] { boss1004 }, new[] { p1 }, 1, candidateLandId: 10);
            Assert.Equal(4, s1004Awake.TotalDirectDamageMin);
            boss1004.IsDormantSleeping = true;
            var s1004Sleep = LandingThreatPredictor.EvaluateCandidate(board, new[] { boss1004 }, new[] { p1 }, 1, candidateLandId: 10);
            Assert.False(s1004Sleep.HasAnyDirectDamage);
            boss1004.IsDormantSleeping = false;
            boss1004.ActiveSkillCooldownRemaining = 2;
            var s1004Cd = LandingThreatPredictor.EvaluateCandidate(board, new[] { boss1004 }, new[] { p1 }, 1, candidateLandId: 10);
            Assert.False(s1004Cd.HasAnyDirectDamage);

            // 1010: <= 7 deals 2 dmg; dist 8 safe; skill-only (zero movement entries)
            var m1010 = MakeMonster(402, MonsterDiceModel.HeroIdHalberd_1010, landId: 0, weight: 20);
            var s1010Hit = LandingThreatPredictor.EvaluateCandidate(board, new[] { m1010 }, new[] { p1 }, 1, candidateLandId: 7);
            Assert.Empty(s1010Hit.Entries);
            Assert.Equal(2, s1010Hit.TotalDirectDamageMin);
            var s1010Miss = LandingThreatPredictor.EvaluateCandidate(board, new[] { m1010 }, new[] { p1 }, 1, candidateLandId: 8);
            Assert.False(s1010Miss.HasAnyDirectDamage);

            // 1016: <= 4 uses live ATK (5); HasLiveAttack=false marks uncertain
            var m1016 = MakeMonster(403, MonsterDiceModel.HeroIdFirecracker_1016, landId: 0, weight: 20);
            m1016.LiveAttack = 5;
            m1016.HasLiveAttack = true;
            var s1016Hit = LandingThreatPredictor.EvaluateCandidate(board, new[] { m1016 }, new[] { p1 }, 1, candidateLandId: 4);
            Assert.Equal(5, s1016Hit.TotalDirectDamageMin);
            Assert.Equal(5, s1016Hit.TotalDirectDamageMax);
            m1016.HasLiveAttack = false;
            var s1016Unk = LandingThreatPredictor.EvaluateCandidate(board, new[] { m1016 }, new[] { p1 }, 1, candidateLandId: 4);
            Assert.True(s1016Unk.HasUncertainDirectDamage);

            // 1026: <= 5, hand < 4 -> 3 dmg; hand == 4 -> safe; disabled this round -> safe
            var m1026 = MakeMonster(404, MonsterDiceModel.HeroIdDreamAzusa_1026, landId: 0, weight: 20);
            p1.HasHandCardCount = true;
            p1.HandCardCount = 3;
            var s1026Hit = LandingThreatPredictor.EvaluateCandidate(board, new[] { m1026 }, new[] { p1 }, 1, candidateLandId: 5);
            Assert.Equal(3, s1026Hit.TotalDirectDamageMin);
            p1.HandCardCount = 4;
            var s1026Safe = LandingThreatPredictor.EvaluateCandidate(board, new[] { m1026 }, new[] { p1 }, 1, candidateLandId: 5);
            Assert.False(s1026Safe.HasAnyDirectDamage);
            p1.HandCardCount = 2;
            m1026.ActiveSkillDisabledThisRound = true;
            var s1026Disabled = LandingThreatPredictor.EvaluateCandidate(board, new[] { m1026 }, new[] { p1 }, 1, candidateLandId: 5);
            Assert.False(s1026Disabled.HasAnyDirectDamage);

            // 1031: immovable <= 4 deals 2 dmg to all in range; dist 5 safe
            var m1031 = MakeMonster(405, MonsterDiceModel.HeroIdLoudmouth_1031, landId: 0, weight: 20);
            var s1031Hit = LandingThreatPredictor.EvaluateCandidate(board, new[] { m1031 }, new[] { p1 }, 1, candidateLandId: 4);
            Assert.Empty(s1031Hit.Entries);
            Assert.Equal(2, s1031Hit.TotalDirectDamageMin);
            Assert.False(LandingThreatPredictor.EvaluateCandidate(board, new[] { m1031 }, new[] { p1 }, 1, candidateLandId: 5).HasAnyDirectDamage);

            // 1038 (Diff >= 1) & 1039 (All diffs) with 10009 Remold mark
            p1.HasRemoldMark = true;
            var m1038 = MakeMonster(406, MonsterDiceModel.HeroIdOmen_1038, landId: 0, weight: 20);
            var m1039 = MakeMonster(407, MonsterDiceModel.HeroIdChaos_1039, landId: 0, weight: 20);
            Assert.False(LandingThreatPredictor.EvaluateCandidate(board, new[] { m1038 }, new[] { p1 }, 1, candidateLandId: 9, context: new LandingEvaluationContext { Difficulty = 0 }).HasAnyDirectDamage);
            Assert.Equal(2, LandingThreatPredictor.EvaluateCandidate(board, new[] { m1038 }, new[] { p1 }, 1, candidateLandId: 9, context: new LandingEvaluationContext { Difficulty = 1 }).TotalDirectDamageMin);
            Assert.Equal(2, LandingThreatPredictor.EvaluateCandidate(board, new[] { m1039 }, new[] { p1 }, 1, candidateLandId: 9, context: new LandingEvaluationContext { Difficulty = 0 }).TotalDirectDamageMin);
            p1.HasRemoldMark = false;
            Assert.False(LandingThreatPredictor.EvaluateCandidate(board, new[] { m1039 }, new[] { p1 }, 1, candidateLandId: 9, context: new LandingEvaluationContext { Difficulty = 0 }).HasAnyDirectDamage);

            // 1072: <= 2 deals 2 dmg; dist 3 safe from skill
            var m1072 = MakeMonster(408, MonsterDiceModel.HeroIdToyDino_1072, landId: 0, weight: 20);
            Assert.Equal(2, LandingThreatPredictor.EvaluateCandidate(board, new[] { m1072 }, new[] { p1 }, 1, candidateLandId: 2).TotalDirectDamageMin);
            Assert.False(LandingThreatPredictor.EvaluateCandidate(board, new[] { m1072 }, new[] { p1 }, 1, candidateLandId: 3).HasAnyDirectDamage);
        }

        [Fact]
        public void Pinata1040_PassThrough_StepZeroSafe_StepsOneToFourExactForkProbability()
        {
            var board = BuildForkBoard();
            var p1 = MakePlayer(1, 0, landId: 0, hp: 10, maxHp: 10);
            var pinata = MakeMonster(501, MonsterDiceModel.HeroIdPinata_1040, landId: 0, weight: 10);
            pinata.DiceMode = MonsterDiceMode.FixedFourIgnoreModifiers;
            pinata.FromLandId = -1;

            // Step 0 (sharing tile 0): 104011 does NOT trigger!
            var atStart = LandingThreatPredictor.EvaluateCandidate(board, new[] { pinata }, new[] { p1 }, 1, candidateLandId: 0);
            Assert.False(atStart.HasAnyDirectDamage);
            Assert.Empty(atStart.Entries);

            // Tile 2 (step 2 before fork): 100% pass-through -> certain 2 dmg!
            var atTile2 = LandingThreatPredictor.EvaluateCandidate(board, new[] { pinata }, new[] { p1 }, 1, candidateLandId: 2);
            Assert.True(atTile2.HasCertainDirectDamage);
            Assert.Equal(2, atTile2.TotalDirectDamageMin);
            Assert.Equal(2, atTile2.TotalDirectDamageMax);
            Assert.Empty(atTile2.Entries);

            // Tile 4 with only P1 on the board: Pinata chases P1 at fork 2 -> 100% pass-through (certain 2 dmg)!
            var atTile4Alone = LandingThreatPredictor.EvaluateCandidate(board, new[] { pinata }, new[] { p1 }, 1, candidateLandId: 4);
            Assert.True(atTile4Alone.HasCertainDirectDamage);
            Assert.Equal(2, atTile4Alone.TotalDirectDamageMin);
            Assert.Equal(2, atTile4Alone.TotalDirectDamageMax);

            // Tile 4 when P1 is hidden from movement targeting (e.g., stealth/untargetable, IsSkillTargetable=true):
            // at fork tile 2, Pinata splits 50%/50% between {3->4, 6->7} -> 50% pass-through (0..2 dmg)!
            var p1Untargetable = MakePlayer(1, 0, landId: 4, hp: 10, maxHp: 10);
            p1Untargetable.IsTargetable = false;
            p1Untargetable.CanBeAttacked = false;
            p1Untargetable.IsSkillTargetable = true;
            var atTile4 = LandingThreatPredictor.EvaluateCandidate(board, new[] { pinata }, new[] { p1Untargetable }, 1, candidateLandId: 4);
            Assert.True(atTile4.HasAnyDirectDamage);
            Assert.False(atTile4.HasCertainDirectDamage);
            Assert.Equal(0, atTile4.TotalDirectDamageMin);
            Assert.Equal(2, atTile4.TotalDirectDamageMax);
            Assert.Single(atTile4.DirectDamageEntries);
            Assert.InRange(atTile4.DirectDamageEntries[0].HitProbability, 0.499, 0.501);

            // Tile 5 (step 5): beyond 4 fixed steps -> safe!
            var atTile5 = LandingThreatPredictor.EvaluateCandidate(board, new[] { pinata }, new[] { p1 }, 1, candidateLandId: 5);
            Assert.False(atTile5.HasAnyDirectDamage);
        }

        [Fact]
        public void PerHitStateTransition_ShieldConsumed_HalfHpWhetstoneCrossing_NancyGt2_AndCombinedModifiers()
        {
            var board = BuildLineBoard(10);
            // P1: 7/10 HP, 1071101 shield + 5008201 Whetstone.
            // Hit 1 (m1, 1031, base 2): blocked by shield -> 0 dmg, shield consumed, HP stays 7/10.
            // Hit 2 (m2, 1072, base 3 via 1016 live ATK=3): HP 7 >= 50% -> takes 3 dmg -> HP becomes 4/10 (< 50%!).
            // Hit 3 (m3, 1010, base 2): HP 4 < 50% -> Whetstone -1 applies -> takes 1 dmg! Total = 0 + 3 + 1 = 4 dmg!
            var p1 = MakePlayer(1, 0, landId: 2, hp: 7, maxHp: 10);
            p1.HasSkillDamageInvuln = true;
            p1.HasWhetstoneBuff = true;

            var m1 = MakeMonster(601, MonsterDiceModel.HeroIdLoudmouth_1031, landId: 1, weight: 10);
            var m2 = MakeMonster(602, MonsterDiceModel.HeroIdFirecracker_1016, landId: 1, weight: 20);
            m2.LiveAttack = 3;
            m2.HasLiveAttack = true;
            var m3 = MakeMonster(603, MonsterDiceModel.HeroIdHalberd_1010, landId: 1, weight: 30);

            var seq = LandingThreatPredictor.EvaluateCandidate(board, new[] { m3, m1, m2 }, new[] { p1 }, 1, candidateLandId: 2);
            Assert.Equal(4, seq.TotalDirectDamageMin);
            Assert.Equal(4, seq.TotalDirectDamageMax);

            // Nancy 1201301 + 1201202: dist == 2 -> NO reduction; dist == 3 -> -1; stacks with Whetstone for -2!
            MonsterDiceModel.GetFeasibleSkillDamageBounds(
                baseDamage: 4, hasCompleteBuffInventory: true,
                hasActiveShield1071101: false, hasMapMinusTwo8000001: false,
                hasUnconditionalMinusOne: true, hasWhetstone50082: true, hasWhetstoneActive5008202: false,
                preHpMin: 4, preHpMax: 4, maxHp: 10,
                hasNancyFirewall1201202: true, hasNancyPassive1201301: true, distanceSteps: 2,
                hasVulnPlusOne2000801: false, hasTrueCulpritPlusTwo10671302: false,
                allowUnobservedTrueCulprit: false, allowUnobservedMapMinusTwo: false,
                out int minD2, out int maxD2);
            Assert.Equal(3, minD2); // Whetstone -1 only (Nancy inactive at dist 2)
            Assert.Equal(3, maxD2);

            MonsterDiceModel.GetFeasibleSkillDamageBounds(
                baseDamage: 4, hasCompleteBuffInventory: true,
                hasActiveShield1071101: false, hasMapMinusTwo8000001: false,
                hasUnconditionalMinusOne: true, hasWhetstone50082: true, hasWhetstoneActive5008202: false,
                preHpMin: 4, preHpMax: 4, maxHp: 10,
                hasNancyFirewall1201202: true, hasNancyPassive1201301: true, distanceSteps: 3,
                hasVulnPlusOne2000801: false, hasTrueCulpritPlusTwo10671302: false,
                allowUnobservedTrueCulprit: false, allowUnobservedMapMinusTwo: false,
                out int minD3, out int maxD3);
            Assert.Equal(2, minD3); // Whetstone -1 AND Nancy -1 at dist > 2
            Assert.Equal(2, maxD3);

            // 8000001 (-2) + 10671302 (+2) + 2000801 (+1) -> base 3 + 1 = 4!
            MonsterDiceModel.GetFeasibleSkillDamageBounds(
                baseDamage: 3, hasCompleteBuffInventory: true,
                hasActiveShield1071101: false, hasMapMinusTwo8000001: true,
                hasUnconditionalMinusOne: false, hasWhetstone50082: false, hasWhetstoneActive5008202: false,
                preHpMin: 10, preHpMax: 10, maxHp: 10,
                hasNancyFirewall1201202: false, hasNancyPassive1201301: false, distanceSteps: 1,
                hasVulnPlusOne2000801: true, hasTrueCulpritPlusTwo10671302: true,
                allowUnobservedTrueCulprit: false, allowUnobservedMapMinusTwo: false,
                out int minCombo, out int maxCombo);
            Assert.Equal(4, minCombo);
            Assert.Equal(4, maxCombo);
        }

        [Fact]
        public void ActionOrderReSelection_StealthSkillTargetability_BrewHealing_And1004Cooldown()
        {
            var board = BuildLineBoard(15);
            // Earlier hit reverses highest-HP winner: P1=10 HP, P2=9 HP.
            // Case A: m1 (1004, w=10) at tile 14 cannot reach P2 (tile 3, dist 11 > 10) in movement combat ->
            //         m1 hits P1 (10 -> 6 HP), P2 stays exact 9 HP, m2 (1010, w=20) hits P2 -> P1 takes EXACTLY 4 dmg!
            var p1 = MakePlayer(1, 0, landId: 3, hp: 10, maxHp: 10);
            var p2 = MakePlayer(2, 1, landId: 3, hp: 9, maxHp: 10);
            var m1Far = MakeMonster(701, MonsterDiceModel.HeroIdPirateBoss_1004, landId: 14, weight: 10);
            var m2 = MakeMonster(702, MonsterDiceModel.HeroIdHalberd_1010, landId: 0, weight: 20);
            var reselectExact = LandingThreatPredictor.EvaluateCandidate(board, new[] { m2, m1Far }, new[] { p1, p2 }, 1, candidateLandId: 3);
            Assert.Equal(4, reselectExact.TotalDirectDamageMin);
            Assert.Equal(4, reselectExact.TotalDirectDamageMax);

            // Case B (Codex #3): When m1 CAN also hit P2 in movement combat (tile 0 -> tile 3), P2's HP widens [0, 9] ->
            //                    m2 may still hit P1 (4..6 dmg)!
            var m1 = MakeMonster(701, MonsterDiceModel.HeroIdPirateBoss_1004, landId: 0, weight: 10);
            var reselectCombatWiden = LandingThreatPredictor.EvaluateCandidate(board, new[] { m2, m1 }, new[] { p1, p2 }, 1, candidateLandId: 3);
            Assert.Equal(4, reselectCombatWiden.TotalDirectDamageMin);
            Assert.Equal(6, reselectCombatWiden.TotalDirectDamageMax);

            // Stealth (1270202: CanBeAttacked=false, IsSkillTargetable=true): still hit by 1010 direct damage while safe from melee!
            var pStealth = MakePlayer(1, 0, landId: 2, hp: 10, maxHp: 10);
            pStealth.CanBeAttacked = false;
            pStealth.IsSkillTargetable = true;
            var sStealth = LandingThreatPredictor.EvaluateCandidate(board, new[] { m2 }, new[] { pStealth }, 1, candidateLandId: 2);
            Assert.Empty(sStealth.Entries);
            Assert.True(sStealth.HasCertainDirectDamage);
            Assert.Equal(2, sStealth.TotalDirectDamageMin);

            // Immortal Brew (+3 HP landing heal): P1 at 2/10 HP heals to 5/10 HP -> survives 4 dmg from 1004 (NOT lethal)!
            var pLow = MakePlayer(1, 0, landId: 4, hp: 2, maxHp: 10);
            var brewCtx = new LandingEvaluationContext
            {
                CandidateSpecs = new[] { new LandingCandidateSpec(4, LandingCandidateKind.ForcedImmortalBrew) }
            };
            var sBrew = LandingThreatPredictor.EvaluateCandidate(board, new[] { m1 }, new[] { pLow }, 1, candidateLandId: 4, context: brewCtx);
            Assert.Equal(4, sBrew.TotalDirectDamageMin);
            Assert.False(sBrew.DirectDamageLethalRisk);
            // Without Brew on normal terminal tile: 2 HP vs 4 dmg -> certain lethal!
            var sNoBrew = LandingThreatPredictor.EvaluateCandidate(board, new[] { m1 }, new[] { pLow }, 1, candidateLandId: 4);
            Assert.True(sNoBrew.DirectDamageLethalCertain);

            // 1004 omitted snapshot CD key: missing key without baseline -> unknown; after observed cast -> preserved across snapshot!
            var cd = new MonsterSkillCooldownTracker();
            var kind = MonsterSkillCooldownTracker.ClassifySnapshotSkillCd(1004, new Dictionary<int, int>(), out int rem, out bool known);
            Assert.Equal(MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.MissingKey, kind);
            Assert.False(known);
            cd.RecordCast(900, 1004, 100401, -1, round: 5, eventSeq: 100, isSentinel: false);
            Assert.True(cd.TryGetRemaining(900, 5, out int cdR5) && cdR5 == 3);
            Assert.True(cd.TryGetRemaining(900, 7, out int cdR7) && cdR7 == 1);
            Assert.True(cd.TryGetRemaining(900, 8, out int cdR8) && cdR8 == 0);
            // Snapshot at round 6 omitting 100401 key preserves uninterrupted CD=2!
            cd.ReplaceFromFullSnapshot(150, 6, new[] { (900L, 1004, 100401, -1, false) });
            Assert.True(cd.TryGetRemaining(900, 6, out int cdAfterSnap) && cdAfterSnap == 2);

            // v1.2 binary-compatibility constructor overload still compiles & works cleanly
            var v12Compat = new LandingTileThreatSummary(
                candidateLandId: 3, entries: null, conditionalThreats: null,
                anyAttackProbability: 0.5, hasAnyPositiveSupport: true, isAnyAttackExactCertain: false,
                hasEarlierStackedDefender: false, hasUnresolvedThreats: false, isConditionalOnCurrentStatus: false,
                qualificationNote: null, formattedCardText: "ok", hasEarlierCombatReduction: false, fullCardText: "ok",
                minAnyAttackProbability: 0.5, minAnyAttackHasPositiveSupport: true, baselineAnyAttackIsExactCertain: false,
                candidateKind: LandingCandidateKind.Terminal, isTeammateActor: false, actorDisplayLabel: null,
                willBeTeleportedByCrane: false, craneTeleportUncertain: false, craneTeleportLethalRisk: false,
                craneTeleportNote: null, craneTeleportLethalCertain: false);
            Assert.False(v12Compat.HasAnyDirectDamage);
            Assert.Empty(v12Compat.DirectDamageEntries);
        }

        [Fact]
        public void EmpiricalMechanics_Whetstone50Pct_Partner306_ExtraReductions_2000801Stacks_CranePostTpNancy_AlanaStaleFullOp()
        {
            var board = BuildLineBoard(12);

            // 1. Whetstone 5008201 triggers at <= 50% HP (7/14 -> -1; 8/14 -> 0)
            MonsterDiceModel.GetFeasibleSkillDamageBounds(
                3, true, false, false, false, true, false, 7, 7, 14, false, false, 1, false, false, false, false, 0, 0,
                out int wh50Min, out int wh50Max);
            Assert.Equal(2, wh50Min);
            Assert.Equal(2, wh50Max);
            MonsterDiceModel.GetFeasibleSkillDamageBounds(
                3, true, false, false, false, true, false, 8, 8, 14, false, false, 1, false, false, false, false, 0, 0,
                out int wh57Min, out int wh57Max);
            Assert.Equal(3, wh57Min);
            Assert.Equal(3, wh57Max);

            // 2. 2000801 stacks (+1 per instance), 5006001 (-2*progress), 5007002 (-1), 3061301 partner flag via LiveBuffMap
            var bmap = new LiveBuffMap();
            bmap.ApplyOperation(0, new[]
            {
                new LiveBuffEntry(1, MonsterDiceModel.BuffIdBerserkVulnPlusOne_20008, 1, 0),
                new LiveBuffEntry(2, MonsterDiceModel.BuffIdBerserkVulnPlusOne_20008, 1, 0),
                new LiveBuffEntry(3, MonsterDiceModel.BuffIdRelicShieldMinusTwoPerStack_5006001, 2, 0),
                new LiveBuffEntry(4, MonsterDiceModel.BuffIdRelicMinusOne_5007002, 1, 0),
                new LiveBuffEntry(6, MonsterDiceModel.BuffIdPartner306Reduce_3061301, 1, 0),
            });
            var bsum = bmap.BuildSummary();
            Assert.Equal(2, bsum.SkillDamageVulnStacks);
            Assert.Equal(5, bsum.SkillDamageFlatReduction); // 2*2 + 1 = 5
            Assert.True(bsum.HasPartner306ReduceBuff);
            // Hero 106 virtual low-HP buff 1060102 alone gives 0 reduction, but activates 5008201 Whetstone even at full HP!
            var b106Only = new LiveBuffMap();
            b106Only.ApplyOperation(0, new[] { new LiveBuffEntry(1, MonsterDiceModel.BuffIdHero106VirtualLowHp_1060102, 0, 0) });
            Assert.False(b106Only.BuildSummary().HasWhetstoneActiveBuff);
            Assert.Equal(0, b106Only.BuildSummary().SkillDamageFlatReduction);
            var b106Whet = new LiveBuffMap();
            b106Whet.ApplyOperation(0, new[]
            {
                new LiveBuffEntry(1, MonsterDiceModel.BuffIdHero106VirtualLowHp_1060102, 0, 0),
                new LiveBuffEntry(2, MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082, 0, 0)
            });
            Assert.True(b106Whet.BuildSummary().HasWhetstoneActiveBuff);
            MonsterDiceModel.GetFeasibleSkillDamageBounds(
                3, true, false, false, false, false, false, 10, 10, 10, false, false, 1, true, false, false, false, 0, 2,
                out int stkMin, out int stkMax);
            Assert.Equal(5, stkMin);
            Assert.Equal(5, stkMax);
            MonsterDiceModel.GetFeasibleSkillDamageBounds(
                5, true, false, false, false, false, false, 10, 10, 10, false, false, 1, false, false, false, false, 4, 0,
                out int redMin, out int redMax);
            Assert.Equal(1, redMin);
            Assert.Equal(1, redMax);

            // 3. Partner 3061301: -1 ONLY when HeroId 306 is alive within min(dir,rev) <= 4 tiles
            var loudmouth = MakeMonster(801, MonsterDiceModel.HeroIdLoudmouth_1031, landId: 1, weight: 10);
            var hannah = MakePlayer(1, 0, landId: 3, hp: 10, maxHp: 10);
            hannah.HeroId = 305;
            hannah.HasPartner306ReduceBuff = true;
            var partnerClose = MakePlayer(2, 1, landId: 7, hp: 10, maxHp: 10);
            partnerClose.HeroId = MonsterDiceModel.HeroIdPartner306;
            var resClose = LandingThreatPredictor.EvaluateCandidate(board, new[] { loudmouth }, new[] { hannah, partnerClose }, 1, candidateLandId: 3);
            Assert.Equal(1, resClose.TotalDirectDamageMin);
            Assert.Equal(1, resClose.TotalDirectDamageMax);

            var partnerFar = MakePlayer(2, 1, landId: 8, hp: 10, maxHp: 10); // dist 5 > 4
            partnerFar.HeroId = MonsterDiceModel.HeroIdPartner306;
            var resFar = LandingThreatPredictor.EvaluateCandidate(board, new[] { loudmouth }, new[] { hannah, partnerFar }, 1, candidateLandId: 3);
            Assert.Equal(2, resFar.TotalDirectDamageMin);
            Assert.Equal(2, resFar.TotalDirectDamageMax);

            var partnerDead = MakePlayer(2, 1, landId: 4, hp: 0, maxHp: 10);
            partnerDead.HeroId = MonsterDiceModel.HeroIdPartner306;
            partnerDead.IsAlive = false;
            var resDead = LandingThreatPredictor.EvaluateCandidate(board, new[] { loudmouth }, new[] { hannah, partnerDead }, 1, candidateLandId: 3);
            Assert.Equal(2, resDead.TotalDirectDamageMin);

            // 4. Crane 1045 + Nancy 1201202+1201301: evaluates POST-teleport Born distance, NOT pre-teleport distance!
            var crane = MakeMonster(802, MonsterDiceModel.HeroIdCrane_1045, landId: 0, weight: 10);
            var nancyNearBornFar = MakePlayer(1, 0, landId: 1, hp: 10, maxHp: 10);
            nancyNearBornFar.BornLandId = 4; // Pre-TP dist=1 (<=2), Post-TP dist=4 (>2 -> -1 -> 1 dmg!)
            nancyNearBornFar.HasNancyFirewallBuff = true;
            nancyNearBornFar.HasNancyPvePassiveBuff = true;
            var cranePostFar = LandingThreatPredictor.EvaluateCandidate(board, new[] { crane }, new[] { nancyNearBornFar }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(1, cranePostFar.TotalDirectDamageMin);
            Assert.Equal(1, cranePostFar.TotalDirectDamageMax);

            var nancyFarBornNear = MakePlayer(1, 0, landId: 3, hp: 10, maxHp: 10);
            nancyFarBornNear.BornLandId = 1; // Pre-TP dist=3 (>2, inside Crane range 3), Post-TP dist=1 (<=2 -> 0 reduction -> 2 dmg!)
            nancyFarBornNear.HasNancyFirewallBuff = true;
            nancyFarBornNear.HasNancyPvePassiveBuff = true;
            var cranePostNear = LandingThreatPredictor.EvaluateCandidate(board, new[] { crane }, new[] { nancyFarBornNear }, 1, candidateLandId: 3,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(2, cranePostNear.TotalDirectDamageMin);
            Assert.Equal(2, cranePostNear.TotalDirectDamageMax);

            // 5. Alana 1071101 stale-Op=0 quirk after 107301 inserts 10711103: Op=0 clearing 1071101 preserves 10711103!
            var alanaMap = new LiveBuffMap();
            alanaMap.ApplyOperation(0, new[] { new LiveBuffEntry(10, MonsterDiceModel.BuffIdSkillDamageInvuln_107, 1, 0) });
            alanaMap.ApplyOperation(1, new[] { new LiveBuffEntry(20, MonsterDiceModel.BuffIdGawuAttention_10711103, 1, MonsterDiceModel.SkillIdCollectorBear_107301) });
            Assert.True(alanaMap.ContainsBuff(MonsterDiceModel.BuffIdGawuAttention_10711103));
            // Stale server Op=0 removing 1071101 and omitting newly inserted 10711103:
            alanaMap.ApplyOperation(0, Array.Empty<LiveBuffEntry>());
            Assert.False(alanaMap.ContainsBuff(MonsterDiceModel.BuffIdSkillDamageInvuln_107));
            Assert.True(alanaMap.ContainsBuff(MonsterDiceModel.BuffIdGawuAttention_10711103));
            // Explicit Op=2 Delete still removes 10711103 cleanly:
            alanaMap.ApplyOperation(2, new[] { new LiveBuffEntry(20, MonsterDiceModel.BuffIdGawuAttention_10711103, 1, MonsterDiceModel.SkillIdCollectorBear_107301) });
            Assert.False(alanaMap.ContainsBuff(MonsterDiceModel.BuffIdGawuAttention_10711103));
        }

        [Fact]
        public void V13_R1_BatchAB_PinataPostCraneFork_UnplacedBearChain_AndShieldedUncertainMiss()
        {
            // H2: Crane teleports actor from tile 4 to Born tile 7; Piñata at 0 chooses fork 2->6->7 (NOT 2->3->4!)
            var fork = BuildForkBoard();
            var p1 = MakePlayer(1, 0, landId: 4, hp: 10, maxHp: 10);
            p1.BornLandId = 7;
            var crane = MakeMonster(901, MonsterDiceModel.HeroIdCrane_1045, landId: 4, weight: 10);
            var pinata = MakeMonster(902, MonsterDiceModel.HeroIdPinata_1040, landId: 0, weight: 20);
            pinata.FromLandId = -1;
            var resH2 = LandingThreatPredictor.EvaluateCandidate(fork, new[] { crane, pinata }, new[] { p1 }, 1,
                candidateLandId: 4, context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(4, resH2.TotalDirectDamageMin);
            Assert.Equal(4, resH2.TotalDirectDamageMax);

            // H3: Unplaced Bear (CurrentLandId = -1) before in-range D0 Gawu still chains attention mark -> 5 max dmg & LethalRisk!
            var line = BuildLineBoard(10);
            var p5 = MakePlayer(1, 0, landId: 3, hp: 5, maxHp: 10);
            var unplacedBear = MakeMonster(903, MonsterDiceModel.HeroIdCollectorBear_1073, landId: -1, weight: 10);
            var gawuD0 = MakeMonster(904, MonsterDiceModel.HeroIdGawuKid_1071, landId: 0, weight: 20, hp: 140, maxHp: 140);
            var resH3 = LandingThreatPredictor.EvaluateCandidate(line, new[] { unplacedBear, gawuD0 }, new[] { p5 }, 1,
                candidateLandId: 3, context: new LandingEvaluationContext { Difficulty = 0, MapId = 82017 });
            Assert.Equal(5, resH3.TotalDirectDamageMax);
            Assert.True(resH3.DirectDamageLethalRisk);
            Assert.False(resH3.DirectDamageLethalCertain);

            // H4: Shielded actor with unknown hand size facing Azusa (w=10) then Loudmouth (w=20) -> 0..2 dmg (NOT 2..2!)
            var pShield = MakePlayer(1, 0, landId: 2, hp: 10, maxHp: 10);
            pShield.HasSkillDamageInvuln = true;
            pShield.HasHandCardCount = false;
            var azusa = MakeMonster(905, MonsterDiceModel.HeroIdDreamAzusa_1026, landId: 0, weight: 10);
            var loud = MakeMonster(906, MonsterDiceModel.HeroIdLoudmouth_1031, landId: 1, weight: 20);
            var resH4 = LandingThreatPredictor.EvaluateCandidate(line, new[] { azusa, loud }, new[] { pShield }, 1,
                candidateLandId: 2, context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0, resH4.TotalDirectDamageMin);
            Assert.Equal(2, resH4.TotalDirectDamageMax);
        }

        [Fact]
        public void V13_R1_BatchAB_Partner306Bounds_WhetstoneUnknownMaxHp_AndFirecrackerAtk()
        {
            var line = BuildLineBoard(10);

            // H5: 2-HP actor with 3061301 + nearby Partner 306 exposed to earlier movement-combat monster + Loudmouth -> 1..2, not certain KO!
            var actor2Hp = MakePlayer(1, 0, landId: 6, hp: 2, maxHp: 10);
            actor2Hp.HeroId = 305;
            actor2Hp.HasPartner306ReduceBuff = true;
            var partner306 = MakePlayer(2, 1, landId: 3, hp: 7, maxHp: 10);
            partner306.HeroId = MonsterDiceModel.HeroIdPartner306;
            var attacker = MakeMonster(910, heroId: 1002, landId: 0, weight: 10);
            var loud = MakeMonster(911, MonsterDiceModel.HeroIdLoudmouth_1031, landId: 5, weight: 20);
            var resH5 = LandingThreatPredictor.EvaluateCandidate(line, new[] { attacker, loud }, new[] { actor2Hp, partner306 }, 1, candidateLandId: 6);
            Assert.Equal(1, resH5.TotalDirectDamageMin);
            Assert.Equal(2, resH5.TotalDirectDamageMax);
            Assert.True(resH5.DirectDamageLethalRisk);
            Assert.False(resH5.DirectDamageLethalCertain);

            // M2: Unknown MaxHp (0) + Whetstone 5008201 on 2-HP actor vs Loudmouth -> 1..2 (Whetstone may be active), not certain KO!
            var pUnkMax = MakePlayer(1, 0, landId: 2, hp: 2, maxHp: 0);
            pUnkMax.HasWhetstoneBuff = true;
            var loudNear = MakeMonster(912, MonsterDiceModel.HeroIdLoudmouth_1031, landId: 1, weight: 10);
            var resM2 = LandingThreatPredictor.EvaluateCandidate(line, new[] { loudNear }, new[] { pUnkMax }, 1, candidateLandId: 2);
            Assert.Equal(1, resM2.TotalDirectDamageMin);
            Assert.Equal(2, resM2.TotalDirectDamageMax);
            Assert.False(resM2.DirectDamageLethalCertain);

            // M3: Firecracker 1016 without live ATK -> fallback hints 2 and 5 both warn lethal on 4-HP actor & produce distinct cache signatures!
            var p4 = MakePlayer(1, 0, landId: 2, hp: 4, maxHp: 10);
            var fcHint2 = MakeMonster(913, MonsterDiceModel.HeroIdFirecracker_1016, landId: 0, weight: 10);
            fcHint2.HasLiveAttack = false;
            fcHint2.LiveAttack = 2;
            var fcHint5 = MakeMonster(913, MonsterDiceModel.HeroIdFirecracker_1016, landId: 0, weight: 10);
            fcHint5.HasLiveAttack = false;
            fcHint5.LiveAttack = 5;
            var resFc2 = LandingThreatPredictor.EvaluateCandidate(line, new[] { fcHint2 }, new[] { p4 }, 1, candidateLandId: 2);
            var resFc5 = LandingThreatPredictor.EvaluateCandidate(line, new[] { fcHint5 }, new[] { p4 }, 1, candidateLandId: 2);
            Assert.True(resFc2.DirectDamageLethalRisk);
            Assert.True(resFc5.DirectDamageLethalRisk);
            var sig2 = LandingThreatPredictor.ComputeInputSignature(new[] { fcHint2 }, new[] { p4 }, 1, new[] { 2 }, layoutGen: 1);
            var sig5 = LandingThreatPredictor.ComputeInputSignature(new[] { fcHint5 }, new[] { p4 }, 1, new[] { 2 }, layoutGen: 1);
            Assert.NotEqual(sig2, sig5);
        }

        [Fact]
        public void V13_R1_BatchAB_PinataStepOrder_EpistemicProb_Modifiers_ModityNum_Alana_AndZeroDmgSafe()
        {
            // M4: Piñata hits Actor (3061301) on step 1 BEFORE killing 2-HP Partner 306 on step 3 -> Actor takes 1 (NOT 2)!
            // Conversely, if Partner 306 is on step 1 and Actor on step 3, Partner 306 dies first -> Actor takes 2!
            var line = BuildLineBoard(8);
            var actor = MakePlayer(1, 0, landId: 1, hp: 10, maxHp: 10);
            actor.HeroId = 305;
            actor.HasPartner306ReduceBuff = true;
            var partner = MakePlayer(2, 1, landId: 3, hp: 2, maxHp: 10);
            partner.HeroId = MonsterDiceModel.HeroIdPartner306;
            var pinata = MakeMonster(920, MonsterDiceModel.HeroIdPinata_1040, landId: 0, weight: 10);
            var resActorFirst = LandingThreatPredictor.EvaluateCandidate(line, new[] { pinata }, new[] { actor, partner }, 1, candidateLandId: 1);
            Assert.Equal(1, resActorFirst.TotalDirectDamageMin);
            Assert.Equal(1, resActorFirst.TotalDirectDamageMax);

            actor.LandId = 3;
            partner.LandId = 1;
            var resPartnerFirst = LandingThreatPredictor.EvaluateCandidate(line, new[] { pinata }, new[] { actor, partner }, 1, candidateLandId: 3);
            Assert.Equal(2, resPartnerFirst.TotalDirectDamageMin);
            Assert.Equal(2, resPartnerFirst.TotalDirectDamageMax);

            // M4 part 2: Revisit loop 0->1->2->0->1 hits teammate on tile 1 TWICE (killing 4-HP teammate so later 1004 hits 3-HP actor!).
            var loop = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 2 }),
                new LandNodeSnapshot(2, new[] { 0 })
            });
            var tmLoop = MakePlayer(2, 1, landId: 1, hp: 4, maxHp: 10);
            var actorLoop = MakePlayer(1, 0, landId: 2, hp: 3, maxHp: 10);
            var pinataLoop = MakeMonster(921, MonsterDiceModel.HeroIdPinata_1040, landId: 0, weight: 10);
            var pirateLoop = MakeMonster(922, MonsterDiceModel.HeroIdPirateBoss_1004, landId: 0, weight: 20);
            var resLoop = LandingThreatPredictor.EvaluateCandidate(loop, new[] { pinataLoop, pirateLoop }, new[] { actorLoop, tmLoop }, 1, candidateLandId: 2);
            Assert.Equal(6, resLoop.TotalDirectDamageMin); // 2 (Piñata on tile 2) + 4 (Pirate after teammate at tile 1 died from 2+2=4!)

            // M5: Unknown CD Loudmouth reports probability bounds [0.0, 1.0] without an invented 0.5 point probability;
            // teammate-only uncertainty preserves actor LethalCertain!
            var p2 = MakePlayer(1, 0, landId: 4, hp: 2, maxHp: 10);
            var unkLoud = MakeMonster(923, MonsterDiceModel.HeroIdLoudmouth_1031, landId: 3, weight: 10, cdKnown: false);
            var resUnkCd = LandingThreatPredictor.EvaluateCandidate(line, new[] { unkLoud }, new[] { p2 }, 1, candidateLandId: 4);
            Assert.Single(resUnkCd.DirectDamageEntries);
            Assert.False(resUnkCd.DirectDamageEntries[0].HasExactHitProbability);
            Assert.Equal(0.0, resUnkCd.DirectDamageEntries[0].HitProbabilityMin, 6);
            Assert.Equal(1.0, resUnkCd.DirectDamageEntries[0].HitProbabilityMax, 6);

            var tmClose = MakePlayer(2, 1, landId: 1, hp: 10, maxHp: 10);
            var unkBear = MakeMonster(924, MonsterDiceModel.HeroIdCollectorBear_1073, landId: 0, weight: 10, cdKnown: false);
            var certLoud = MakeMonster(925, MonsterDiceModel.HeroIdLoudmouth_1031, landId: 3, weight: 20, cdKnown: true);
            var resActorCertain = LandingThreatPredictor.EvaluateCandidate(line, new[] { unkBear, certLoud }, new[] { p2, tmClose }, 1, candidateLandId: 4);
            Assert.True(resActorCertain.DirectDamageLethalCertain);

            // M8: Empirical 1,800-replay calibration (43 real cases) — Nancy 1201301 alone at dist > 2 conditionally reduces by -1 ([2, 3]);
            // partial inventory 2000801 allows >= +2 upper bound!
            MonsterDiceModel.GetFeasibleSkillDamageBounds(
                3, hasCompleteBuffInventory: true, false, false, false, false, false, 10, 10, 10,
                hasNancyFirewall1201202: false, hasNancyPassive1201301: true, distanceSteps: 5,
                false, false, false, false, 0, 0, 0, out int nancyOnlyLo, out int nancyOnlyHi);
            Assert.Equal(2, nancyOnlyLo);
            Assert.Equal(3, nancyOnlyHi);
            MonsterDiceModel.GetFeasibleSkillDamageBounds(
                3, hasCompleteBuffInventory: false, false, false, false, false, false, 10, 10, 10,
                false, false, 1, false, false, false, false, 0, 0, 0, out _, out int partialHi);
            Assert.True(partialHi >= 5);

            // M9: Remold 1039 gated strictly on HasModityNum, independent of HasCompleteBuffInventory!
            var pNoRemoldPartial = MakePlayer(1, 0, landId: 2, hp: 10, maxHp: 10, completeBuffs: false);
            pNoRemoldPartial.HasModityNum = true;
            pNoRemoldPartial.HasRemoldMark = false;
            var chaos = MakeMonster(926, MonsterDiceModel.HeroIdChaos_1039, landId: 0, weight: 10);
            var resM9Safe = LandingThreatPredictor.EvaluateCandidate(line, new[] { chaos }, new[] { pNoRemoldPartial }, 1, candidateLandId: 2);
            Assert.False(resM9Safe.HasAnyDirectDamage);

            var pUnkRemoldComplete = MakePlayer(1, 0, landId: 2, hp: 10, maxHp: 10, completeBuffs: true);
            pUnkRemoldComplete.HasModityNum = false;
            pUnkRemoldComplete.HasRemoldMark = false;
            var resM9Unc = LandingThreatPredictor.EvaluateCandidate(line, new[] { chaos }, new[] { pUnkRemoldComplete }, 1, candidateLandId: 2);
            Assert.True(resM9Unc.HasUncertainDirectDamage);

            // M10: Alana Op=0 with causeId!=0 genuinely removes mark; Op=0 with new UID replaces old UID cleanly!
            var alanaM10 = new LiveBuffMap();
            alanaM10.ApplyOperation(0, new[] { new LiveBuffEntry(10, MonsterDiceModel.BuffIdSkillDamageInvuln_107, 1, 0) }, causeId: 0);
            alanaM10.ApplyOperation(1, new[] { new LiveBuffEntry(20, MonsterDiceModel.BuffIdGawuAttention_10711103, 1, MonsterDiceModel.SkillIdCollectorBear_107301) }, causeId: MonsterDiceModel.SkillIdCollectorBear_107301);
            alanaM10.ApplyOperation(0, Array.Empty<LiveBuffEntry>(), causeId: 107111);
            Assert.False(alanaM10.ContainsBuff(MonsterDiceModel.BuffIdGawuAttention_10711103));

            // L1: Guaranteed 0-damage Loudmouth (2 - 2 via 8000001) with no teleport/mark stays Safe!
            var p800 = MakePlayer(1, 0, landId: 2, hp: 10, maxHp: 10);
            p800.HasMapDamageMinusTwo = true;
            var loudL1 = MakeMonster(927, MonsterDiceModel.HeroIdLoudmouth_1031, landId: 1, weight: 10);
            var resL1 = LandingThreatPredictor.EvaluateCandidate(line, new[] { loudL1 }, new[] { p800 }, 1, candidateLandId: 2);
            Assert.Equal(0, resL1.TotalDirectDamageMax);
            Assert.False(resL1.HasAnyDirectDamage);
            Assert.True(resL1.IsSafe);
            Assert.Equal(LandingThreatSeverity.Safe, resL1.Severity);
        }

        [Fact]
        public void V13_R1_BatchC_PreRollKoWalk_StealthTeammateCombat_UnplacedGlobal_UnknownBorn257_CraneM1_M7_L2()
        {
            var line = BuildLineBoard(10);

            // H1: Bear 1073 at tile 1 (facing forward from 0) kills 2-HP teammate at tile 2 before rolling ->
            // Bear's OWN walk reaches actor at tile 3 with 90% probability (both baseline and DP)!
            var bearH1 = MakeMonster(930, MonsterDiceModel.HeroIdCollectorBear_1073, landId: 1, weight: 10);
            bearH1.FromLandId = 0;
            var tmBlock = MakePlayer(2, 1, landId: 2, hp: 2, maxHp: 10);
            var actorH1 = MakePlayer(1, 0, landId: 3, hp: 10, maxHp: 10);
            var resH1 = LandingThreatPredictor.EvaluateCandidate(line, new[] { bearH1 }, new[] { actorH1, tmBlock }, 1, candidateLandId: 3);
            Assert.False(resH1.IsSafe);
            Assert.True(resH1.AnyAttackProbability > 0.85);
            Assert.Equal(0.9, resH1.MinAnyAttackProbability, 4);

            // H1 part 2: Pre-roll guaranteed actor KO (2-HP actor hit by Bear 107301 for 2 dmg) does not emit post-death walk hit!
            var actor2HpH1 = MakePlayer(1, 0, landId: 3, hp: 2, maxHp: 10);
            var resH1ActorKo = LandingThreatPredictor.EvaluateCandidate(line, new[] { bearH1 }, new[] { actor2HpH1 }, 1, candidateLandId: 3);
            Assert.True(resH1ActorKo.DirectDamageLethalCertain);
            Assert.Empty(resH1ActorKo.Entries);

            // H6: Stealth actor (5 HP, CanBeAttacked=false, IsSkillTargetable=true) + 7-HP teammate + earlier 1002 + later 1010 ->
            // 1002 can fight teammate -> widens teammate HP -> 1010 can hit stealth actor (NOT Safe)!
            var stealthActor = MakePlayer(1, 0, landId: 6, hp: 5, maxHp: 10);
            stealthActor.CanBeAttacked = false;
            var tm7 = MakePlayer(2, 1, landId: 2, hp: 7, maxHp: 10);
            var m1002 = MakeMonster(931, heroId: 1002, landId: 0, weight: 10);
            var m1010 = MakeMonster(932, MonsterDiceModel.HeroIdHalberd_1010, landId: 5, weight: 20);
            var resH6 = LandingThreatPredictor.EvaluateCandidate(line, new[] { m1002, m1010 }, new[] { stealthActor, tm7 }, 1, candidateLandId: 6);
            Assert.False(resH6.IsSafe);
            Assert.True(resH6.HasUncertainDirectDamage);
            Assert.True(resH6.TotalDirectDamageMax >= 2);

            // H7: Unplaced living 9-HP teammate (LandId=-1) still absorbs global Pirate 1004 targeting over 4-HP actor!
            var actor4H7 = MakePlayer(1, 0, landId: 2, hp: 4, maxHp: 10);
            var unplacedTm9 = MakePlayer(2, 1, landId: -1, hp: 9, maxHp: 10);
            var pirateH7 = MakeMonster(933, MonsterDiceModel.HeroIdPirateBoss_1004, landId: 0, weight: 10);
            var resH7 = LandingThreatPredictor.EvaluateCandidate(line, new[] { pirateH7 }, new[] { actor4H7, unplacedTm9 }, 1, candidateLandId: 2);
            Assert.False(resH7.HasAnyDirectDamage);
            Assert.False(resH7.DirectDamageLethalCertain);

            // H8: 257-tile line with Crane at 0, immobile Loudmouth at 250, 4-HP actor with unknown Born -> lethal risk preserved!
            var line257 = BuildLineBoard(257);
            var crane257 = MakeMonster(934, MonsterDiceModel.HeroIdCrane_1045, landId: 0, weight: 10);
            var loud257 = MakeMonster(935, MonsterDiceModel.HeroIdLoudmouth_1031, landId: 250, weight: 20);
            var actor257 = MakePlayer(1, 0, landId: 0, hp: 4, maxHp: 10);
            actor257.BornLandId = -1;
            var resH8 = LandingThreatPredictor.EvaluateCandidate(line257, new[] { crane257, loud257 }, new[] { actor257 }, 1,
                candidateLandId: 0, context: new LandingEvaluationContext { Difficulty = 2, MapId = 82015 });
            Assert.Equal(4, resH8.TotalDirectDamageMax);
            Assert.True(resH8.DirectDamageLethalRisk);

            // M1: 2-HP actor with 8000001 facing Crane -> 0 dmg, NO CraneTeleportLethalRisk, card says 免伤 (NOT 2伤 / 击倒)!
            var actor800 = MakePlayer(1, 0, landId: 1, hp: 2, maxHp: 10);
            actor800.BornLandId = 1;
            actor800.HasMapDamageMinusTwo = true;
            var craneM1 = MakeMonster(936, MonsterDiceModel.HeroIdCrane_1045, landId: 0, weight: 10);
            var resM1 = LandingThreatPredictor.EvaluateCandidate(line, new[] { craneM1 }, new[] { actor800 }, 1,
                candidateLandId: 1, context: new LandingEvaluationContext { Difficulty = 2, MapId = 82017 });
            Assert.Equal(0, resM1.TotalDirectDamageMax);
            Assert.False(resM1.DirectDamageLethalRisk);
            Assert.False(resM1.CraneTeleportLethalRisk);
            Assert.True(resM1.WillBeTeleportedByCrane);
            Assert.Contains("免伤", resM1.CraneTeleportNote);
            Assert.DoesNotContain("2伤", resM1.CraneTeleportNote);
            Assert.DoesNotContain("击倒", resM1.CraneTeleportNote);

            // M7: Unknown Born with two legal Born tiles across Nancy's dist-2 cutoff -> Crane entry merges to 1..2 (NOT 2..2)!
            var nancyM7 = MakePlayer(1, 0, landId: 1, hp: 10, maxHp: 10);
            nancyM7.BornLandId = -1;
            nancyM7.HasNancyFirewallBuff = true;
            nancyM7.HasNancyPvePassiveBuff = true;
            var m7Stops = new Dictionary<int, TileStopFlags> { [1] = TileStopFlags.BornTile, [5] = TileStopFlags.BornTile };
            var resM7 = LandingThreatPredictor.EvaluateCandidate(line, new[] { craneM1 }, new[] { nancyM7 }, 1,
                candidateLandId: 1, context: new LandingEvaluationContext { Difficulty = 2, MapId = 82015, TileStops = m7Stops });
            Assert.Equal(1, resM7.TotalDirectDamageMin);
            Assert.Equal(2, resM7.TotalDirectDamageMax);
            var craneDdEntry = Assert.Single(resM7.DirectDamageEntries);
            Assert.Equal(1, craneDdEntry.MinDamage);
            Assert.Equal(2, craneDdEntry.MaxDamage);
            Assert.Contains("1~2伤", resM7.CraneTeleportNote);

            // L2: FormatCardText caps direct-damage entries with maxDisplayEntries AND preserves combined lethal summary;
            // FormatCardPage ALSO includes combined lethal summary on Page 1!
            var actor4L2 = MakePlayer(1, 0, landId: 2, hp: 4, maxHp: 10);
            var loudL2 = MakeMonster(937, MonsterDiceModel.HeroIdLoudmouth_1031, landId: 1, weight: 10);
            var dinoL2 = MakeMonster(938, MonsterDiceModel.HeroIdToyDino_1072, landId: 1, weight: 20);
            var resL2 = LandingThreatPredictor.EvaluateCandidate(line, new[] { loudL2, dinoL2 }, new[] { actor4L2 }, 1, candidateLandId: 2);
            string cappedText = LandingThreatPredictor.FormatCardText(resL2, maxDisplayEntries: 1);
            Assert.Contains("另有 1 项威胁（共 2 项）", cappedText);
            Assert.Contains("技能直伤合计：4点（致死!）", cappedText);
            string page1 = LandingThreatPredictor.FormatCardPage(resL2, pageIndex: 0, pageSize: 1, out int totalPages);
            Assert.Equal(2, totalPages);
            Assert.Contains("技能直伤合计：4点（致死!）", page1);
        }

        [Fact]
        public void V13_R1_Recheck_Batch1And2_AllCounterexamples()
        {
            var line = BuildLineBoard(12);

            // H1: 2-HP actor on 3, Bear on 1, then non-skill 1002 on 2 facing 3 -> actor guaranteed dead from Bear, 0% move attack!
            var bearH1 = MakeMonster(1001, MonsterDiceModel.HeroIdCollectorBear_1073, landId: 1, weight: 10);
            var m1002After = MakeMonster(1002, heroId: 1002, landId: 2, weight: 20);
            m1002After.FromLandId = 1;
            var actor2H1 = MakePlayer(1, 0, landId: 3, hp: 2, maxHp: 10);
            var resH1 = LandingThreatPredictor.EvaluateCandidate(line, new[] { bearH1, m1002After }, new[] { actor2H1 }, 1, candidateLandId: 3);
            Assert.True(resH1.DirectDamageLethalCertain);
            Assert.Empty(resH1.Entries);
            Assert.Equal(0.0, resH1.AnyAttackProbability, 6);

            // H3: 4-HP actor on 2, 5-HP teammate on 4, unplaced Loudmouth then Pirate -> max 4, lethal risk!
            var actor4H3 = MakePlayer(1, 0, landId: 2, hp: 4, maxHp: 10);
            var tm5H3 = MakePlayer(2, 1, landId: 4, hp: 5, maxHp: 10);
            var unpLoud = MakeMonster(1003, MonsterDiceModel.HeroIdLoudmouth_1031, landId: -1, weight: 10);
            var pirateH3 = MakeMonster(1004, MonsterDiceModel.HeroIdPirateBoss_1004, landId: 0, weight: 20);
            var resH3 = LandingThreatPredictor.EvaluateCandidate(line, new[] { unpLoud, pirateH3 }, new[] { actor4H3, tm5H3 }, 1, candidateLandId: 2);
            Assert.Equal(4, resH3.TotalDirectDamageMax);
            Assert.True(resH3.DirectDamageLethalRisk);

            // H4: Two Azusas with Pirate between them, 10-HP actor unknown hand, 8-HP teammate with 8 cards -> exact 4..7 (NOT 3..7)!
            var actor10H4 = MakePlayer(1, 0, landId: 1, hp: 10, maxHp: 10);
            actor10H4.CanBeAttacked = false;
            var tm8H4 = MakePlayer(2, 1, landId: 2, hp: 8, maxHp: 10);
            tm8H4.CanBeAttacked = false;
            tm8H4.HasHandCardCount = true;
            tm8H4.HandCardCount = 8;
            var az1 = MakeMonster(1005, MonsterDiceModel.HeroIdDreamAzusa_1026, landId: 0, weight: 10);
            var pirMid = MakeMonster(1006, MonsterDiceModel.HeroIdPirateBoss_1004, landId: 9, weight: 20);
            var az2 = MakeMonster(1007, MonsterDiceModel.HeroIdDreamAzusa_1026, landId: 0, weight: 30);
            var resH4 = LandingThreatPredictor.EvaluateCandidate(line, new[] { az1, pirMid, az2 }, new[] { actor10H4, tm8H4 }, 1, candidateLandId: 1);
            Assert.Equal(4, resH4.TotalDirectDamageMin);
            Assert.Equal(7, resH4.TotalDirectDamageMax);

            // H5: 2-HP actor with 3061301 on 6, unknown-HP Partner 306 on 3, Loudmouths on 0 and 6 -> max 2, lethal risk!
            var actorH5 = MakePlayer(1, 0, landId: 6, hp: 2, maxHp: 10);
            actorH5.HasPartner306ReduceBuff = true;
            var p306Unk = MakePlayer(2, 1, landId: 3, hp: 0, maxHp: 0);
            p306Unk.HasHp = false;
            p306Unk.HeroId = MonsterDiceModel.HeroIdPartner306;
            var lmA = MakeMonster(1008, MonsterDiceModel.HeroIdLoudmouth_1031, landId: 0, weight: 10);
            var lmB = MakeMonster(1009, MonsterDiceModel.HeroIdLoudmouth_1031, landId: 6, weight: 20);
            var resH5 = LandingThreatPredictor.EvaluateCandidate(line, new[] { lmA, lmB }, new[] { actorH5, p306Unk }, 1, candidateLandId: 6);
            Assert.Equal(2, resH5.TotalDirectDamageMax);
            Assert.True(resH5.DirectDamageLethalRisk);

            // H6: Stealth actor + unplaced 1002 + later 1010 -> unplaced 1002 widens teammate HP so 1010 threatens actor!
            var stActor = MakePlayer(1, 0, landId: 6, hp: 5, maxHp: 10);
            stActor.CanBeAttacked = false;
            var tm7H6 = MakePlayer(2, 1, landId: 2, hp: 7, maxHp: 10);
            var unp1002 = MakeMonster(1010, heroId: 1002, landId: -1, weight: 10);
            var halH6 = MakeMonster(1011, MonsterDiceModel.HeroIdHalberd_1010, landId: 5, weight: 20);
            var resH6 = LandingThreatPredictor.EvaluateCandidate(line, new[] { unp1002, halH6 }, new[] { stActor, tm7H6 }, 1, candidateLandId: 6);
            Assert.False(resH6.IsSafe);
            Assert.True(resH6.TotalDirectDamageMax >= 2);

            // H7: Unplaced 9-HP teammate with only marked Born tile at 0, 1010 on 0, 2-HP actor on 1 -> max 2, lethal risk!
            var actor2H7 = MakePlayer(1, 0, landId: 1, hp: 2, maxHp: 10);
            var unpTm9H7 = MakePlayer(2, 1, landId: -1, hp: 9, maxHp: 10);
            var halH7 = MakeMonster(1012, MonsterDiceModel.HeroIdHalberd_1010, landId: 0, weight: 10);
            var resH7 = LandingThreatPredictor.EvaluateCandidate(line, new[] { halH7 }, new[] { actor2H7, unpTm9H7 }, 1,
                candidateLandId: 1, context: new LandingEvaluationContext { TileStops = new Dictionary<int, TileStopFlags> { [0] = TileStopFlags.BornTile } });
            Assert.Equal(2, resH7.TotalDirectDamageMax);
            Assert.True(resH7.DirectDamageLethalRisk);

            // H8: 257-tile line, Crane at 0, Pinata at 250 facing away from 249, 4-HP actor unknown Born -> max 4, lethal risk!
            var line257 = BuildLineBoard(257);
            var cr257 = MakeMonster(1013, MonsterDiceModel.HeroIdCrane_1045, landId: 0, weight: 10);
            var pin257 = MakeMonster(1014, MonsterDiceModel.HeroIdPinata_1040, landId: 250, weight: 20);
            pin257.FromLandId = 249;
            var actor4H8 = MakePlayer(1, 0, landId: 0, hp: 4, maxHp: 10);
            actor4H8.BornLandId = -1;
            var resH8 = LandingThreatPredictor.EvaluateCandidate(line257, new[] { cr257, pin257 }, new[] { actor4H8 }, 1,
                candidateLandId: 0, context: new LandingEvaluationContext { Difficulty = 2, MapId = 82015 });
            Assert.Equal(4, resH8.TotalDirectDamageMax);
            Assert.True(resH8.DirectDamageLethalRisk);

            // M1: 2-HP actor killed by Loudmouth before Crane -> NO phantom "will teleport, damage immune"!
            var actor2M1 = MakePlayer(1, 0, landId: 1, hp: 2, maxHp: 10);
            actor2M1.BornLandId = 1;
            var lmM1 = MakeMonster(1015, MonsterDiceModel.HeroIdLoudmouth_1031, landId: 0, weight: 10);
            var crM1 = MakeMonster(1016, MonsterDiceModel.HeroIdCrane_1045, landId: 0, weight: 20);
            var resM1 = LandingThreatPredictor.EvaluateCandidate(line, new[] { lmM1, crM1 }, new[] { actor2M1 }, 1,
                candidateLandId: 1, context: new LandingEvaluationContext { Difficulty = 2, MapId = 82015 });
            Assert.False(resM1.WillBeTeleportedByCrane);
            Assert.True(string.IsNullOrEmpty(resM1.CraneTeleportNote));

            // M3: Firecracker unknown live ATK (hint=3) vs 7-HP actor -> LethalRisk = true (no fake cap at 6)!
            var fcM3 = MakeMonster(1017, MonsterDiceModel.HeroIdFirecracker_1016, landId: 0, weight: 10);
            fcM3.HasLiveAttack = false;
            fcM3.LiveAttack = 3;
            var actor7M3 = MakePlayer(1, 0, landId: 2, hp: 7, maxHp: 10);
            var resM3 = LandingThreatPredictor.EvaluateCandidate(line, new[] { fcM3 }, new[] { actor7M3 }, 1, candidateLandId: 2);
            Assert.True(resM3.DirectDamageLethalRisk);
            Assert.True(resM3.DirectDamageEntries[0].HasUnresolvedUpperBound);

            // M6 & M8 & PassThrough fixedSteps=5:
            var pM6 = MakePlayer(1, 0, landId: 4, hp: 10, maxHp: 10, completeBuffs: true);
            var psimM6 = new DirectDamagePlayerSim { HasHp = true, MinHp = 10, MaxHp = 10, MaxHpCap = 10, ShieldPossibleUnobserved = true };
            LandingDirectDamageSimulator.ApplySingleHitToPlayerBounds(pM6, ref psimM6, 2, 2, 1, 82015, out int m6Lo, out int m6Hi);
            Assert.Equal(0, m6Lo);
            Assert.Equal(2, m6Hi);

            var pM8 = MakePlayer(1, 0, landId: 4, hp: 10, maxHp: 10, completeBuffs: false);
            var psimM8 = new DirectDamagePlayerSim { HasHp = true, MinHp = 10, MaxHp = 10, MaxHpCap = 10, ShieldConsumed = true };
            LandingDirectDamageSimulator.ApplySingleHitToPlayerBounds(pM8, ref psimM8, 9, 9, 4, 82015, out int m8Lo, out _);
            Assert.Equal(0, m8Lo);

            var pt5 = MonsterPathEngine.ComputePassThroughForLanding(line, MakeMonster(1018, 1040, 0, 10), new[] { MakePlayer(1, 0, 5, 10, 10) }, 1, 5, Array.Empty<TrackedPlayer>(), Array.Empty<int>(), fixedSteps: 5);
            Assert.Equal(1.0, pt5.ActorHitProbability, 6);
            Assert.Equal(5, pt5.JointOutcomes[0].StepTiles.Length);
            Assert.Equal(5, pt5.JointOutcomes[0].StepTiles[4]);
        }

        [Fact]
        public void V13_R1_Recheck2_WaveAB_AllCounterexamples()
        {
            // API1: v1.2.0 ReplaceFromFullSnapshot(1, 5, null) compiles unambiguously (no CS0121)!
            var cdTracker = new MonsterSkillCooldownTracker();
            cdTracker.ReplaceFromFullSnapshot(1, 5, null);

            // API2: v1.2.0 24-param LandingTileThreatSummary constructor preserves IsOptional metadata on last 13 params!
            var ctors = typeof(LandingTileThreatSummary).GetConstructors();
            System.Reflection.ConstructorInfo ctor24 = null;
            for (int i = 0; i < ctors.Length; i++)
            {
                if (ctors[i].GetParameters().Length == 24) { ctor24 = ctors[i]; break; }
            }
            Assert.NotNull(ctor24);
            var p24 = ctor24.GetParameters();
            for (int pi = 11; pi < 24; pi++) Assert.True(p24[pi].IsOptional, $"param {pi} ({p24[pi].Name}) must be optional");

            // H1a: 2-HP actor on 3 faces unknown-CD Loudmouth on 2 + 1002 on 2 facing away from 1 -> MinAnyAttackProbability == 0!
            var line8 = BuildLineBoard(8);
            var h1aLoud = MakeMonster(2001, 1031, 2, 10, cdKnown: false, cdRem: 0);
            h1aLoud.ActionOrderRank = 1;
            var h1aMob = MakeMonster(2002, 1002, 2, 10);
            h1aMob.FromLandId = 1;
            h1aMob.ActionOrderRank = 2;
            var resH1a = LandingThreatPredictor.EvaluateCandidate(line8, new[] { h1aLoud, h1aMob }, new[] { MakePlayer(1, 0, 3, hp: 2, maxHp: 10) }, 1, candidateLandId: 3);
            Assert.Equal(0.0, resH1a.MinAnyAttackProbability, 6);
            Assert.False(resH1a.IsAnyAttackExactCertain);

            // H1b: Unplaced immobile Bear first + 1002 on 0 second, 2-HP blockers on 1 & 2, actor on 3 -> NO conditional attack!
            var h1bBear = MakeMonster(2003, 1073, -1, 10, cdKnown: true, cdRem: 0);
            h1bBear.IsNormalAggressive = false;
            h1bBear.InitiatesMovementCombat = false;
            h1bBear.DiceMode = MonsterDiceMode.ImmovableZero;
            h1bBear.ActionOrderRank = 1;
            var h1bMob = MakeMonster(2004, 1002, 0, 10);
            h1bMob.ActionOrderRank = 2;
            var resH1b = LandingThreatPredictor.EvaluateCandidate(
                line8, new[] { h1bBear, h1bMob },
                new[] { MakePlayer(1, 0, 3, hp: 10), MakePlayer(2, 1, 1, hp: 2), MakePlayer(3, 2, 2, hp: 2) },
                1, candidateLandId: 3);
            Assert.Empty(resH1b.ConditionalThreats);

            // H2 & H7: Fork 0-1-2 -> {3-4-5, 6-7-8}, no marked Born tiles, 2-HP actor on 4, Piñata on 0.
            var fork = BuildForkBoard();
            var h2Tm = MakePlayer(2, 1, 7, hp: 10);
            h2Tm.BornLandId = -1;
            h2Tm.CanBeAttacked = false;
            var h2Crane = MakeMonster(2005, 1045, 8, 10, cdKnown: true, cdRem: 0);
            h2Crane.ActionOrderRank = 1;
            var h2Pinata = MakeMonster(2006, 1040, 0, 10);
            h2Pinata.ActionOrderRank = 2;
            var resH2 = LandingThreatPredictor.EvaluateCandidate(
                fork, new[] { h2Crane, h2Pinata },
                new[] { MakePlayer(1, 0, 4, hp: 2), h2Tm },
                1, candidateLandId: 4,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.False(resH2.DirectDamageLethalCertain);
            Assert.Equal(0, resH2.TotalDirectDamageMin);

            var h7Tm = MakePlayer(2, 1, -1, hp: 10);
            h7Tm.CanBeAttacked = false;
            var resH7 = LandingThreatPredictor.EvaluateCandidate(
                fork, new[] { MakeMonster(2007, 1040, 0, 10) },
                new[] { MakePlayer(1, 0, 4, hp: 2), h7Tm },
                1, candidateLandId: 4);
            Assert.False(resH7.DirectDamageLethalCertain);
            Assert.Equal(0, resH7.TotalDirectDamageMin);

            // H3: Line 0-11, 2-HP actor on 5, Born 8, both Nancy buffs, unplaced Crane -> max 2, lethal risk!
            var line12 = BuildLineBoard(12);
            var h3Actor = MakePlayer(1, 0, 5, hp: 2, maxHp: 10);
            h3Actor.BornLandId = 8;
            h3Actor.HasNancyFirewallBuff = true;
            h3Actor.HasNancyPvePassiveBuff = true;
            var h3Crane = MakeMonster(2008, 1045, -1, 10, cdKnown: true, cdRem: 0);
            var resH3 = LandingThreatPredictor.EvaluateCandidate(
                line12, new[] { h3Crane }, new[] { h3Actor }, 1, candidateLandId: 5,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(2, resH3.TotalDirectDamageMax);
            Assert.True(resH3.DirectDamageLethalRisk);

            // H6: Line 0-8, stealth 4-HP actor on 6, 7-HP unplaced teammate, 1002 on 0, Pirate on 8 -> 0..4, lethal possible!
            var line9 = BuildLineBoard(9);
            var h6Actor = MakePlayer(1, 0, 6, hp: 4, maxHp: 10);
            h6Actor.CanBeAttacked = false;
            var h6Tm = MakePlayer(2, 1, -1, hp: 7, maxHp: 10);
            var h6Mob = MakeMonster(2009, 1002, 0, 10);
            h6Mob.ActionOrderRank = 1;
            var h6Pirate = MakeMonster(2010, 1004, 8, 10, cdKnown: true, cdRem: 0);
            h6Pirate.ActionOrderRank = 2;
            var resH6 = LandingThreatPredictor.EvaluateCandidate(line9, new[] { h6Mob, h6Pirate }, new[] { h6Actor, h6Tm }, 1, candidateLandId: 6);
            Assert.Equal(4, resH6.TotalDirectDamageMax);
            Assert.True(resH6.DirectDamageLethalRisk);

            // H8: Line 0-256, 4-HP actor with 3061301 on 0 (unknown Born), Partner 306 on 0 (Born 243), Crane on 0, Loudmouth on 247 -> max 4, lethal risk!
            var line257 = BuildLineBoard(257);
            var h8Actor = MakePlayer(1, 0, 0, hp: 4, maxHp: 10);
            h8Actor.BornLandId = -1;
            h8Actor.HasPartner306ReduceBuff = true;
            var h8Partner = MakePlayer(2, 1, 0, hp: 10, maxHp: 10);
            h8Partner.HeroId = MonsterDiceModel.HeroIdPartner306;
            h8Partner.BornLandId = 243;
            var h8Crane = MakeMonster(2011, 1045, 0, 10, cdKnown: true, cdRem: 0);
            h8Crane.ActionOrderRank = 1;
            var h8Loud = MakeMonster(2012, 1031, 247, 10, cdKnown: true, cdRem: 0);
            h8Loud.ActionOrderRank = 2;
            var resH8 = LandingThreatPredictor.EvaluateCandidate(
                line257, new[] { h8Crane, h8Loud }, new[] { h8Actor, h8Partner }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(4, resH8.TotalDirectDamageMax);
            Assert.True(resH8.DirectDamageLethalRisk);

            // M1: 2-HP actor on 1, Born tiles {1,9}, Loudmouth on 0 before Crane on 0 -> WillBeTeleportedByCrane == false!
            var m1Actor = MakePlayer(1, 0, 1, hp: 2, maxHp: 10);
            m1Actor.BornLandId = -1;
            var m1Loud = MakeMonster(2013, 1031, 0, 10, cdKnown: true, cdRem: 0);
            m1Loud.ActionOrderRank = 1;
            var m1Crane = MakeMonster(2014, 1045, 0, 10, cdKnown: true, cdRem: 0);
            m1Crane.ActionOrderRank = 2;
            var m1Stops = new Dictionary<int, TileStopFlags> { [1] = TileStopFlags.BornTile, [9] = TileStopFlags.BornTile };
            var resM1 = LandingThreatPredictor.EvaluateCandidate(
                line12, new[] { m1Loud, m1Crane }, new[] { m1Actor }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2, TileStops = m1Stops });
            Assert.False(resM1.WillBeTeleportedByCrane);

            // M3: 1-HP actor on 2 vs Firecracker on 0 with unknown live ATK (hint 3) -> NOT certain KO!
            var m3Fc = MakeMonster(2015, 1016, 0, 10, cdKnown: true, cdRem: 0);
            m3Fc.HasLiveAttack = false;
            m3Fc.LiveAttack = 3;
            var resM3b = LandingThreatPredictor.EvaluateCandidate(line8, new[] { m3Fc }, new[] { MakePlayer(1, 0, 2, hp: 1, maxHp: 10) }, 1, candidateLandId: 2);
            Assert.Equal(0, resM3b.TotalDirectDamageMin);
            Assert.False(resM3b.DirectDamageLethalCertain);
            Assert.True(resM3b.DirectDamageLethalRisk);

            // M5: 2-HP actor on 1, two Loudmouths on 0 (first unk CD, second ready) -> second hit has [0,1], HasExactHitProbability == false!
            var m5L1 = MakeMonster(2016, 1031, 0, 10, cdKnown: false, cdRem: 0);
            m5L1.ActionOrderRank = 1;
            m5L1.DiceMode = MonsterDiceMode.ImmovableZero;
            var m5L2 = MakeMonster(2017, 1031, 0, 10, cdKnown: true, cdRem: 0);
            m5L2.ActionOrderRank = 2;
            m5L2.DiceMode = MonsterDiceMode.ImmovableZero;
            var resM5 = LandingThreatPredictor.EvaluateCandidate(line8, new[] { m5L1, m5L2 }, new[] { MakePlayer(1, 0, 1, hp: 2, maxHp: 10) }, 1, candidateLandId: 1);
            Assert.Equal(2, resM5.DirectDamageEntries.Count);
            Assert.False(resM5.DirectDamageEntries[1].HasExactHitProbability);
            Assert.Equal(0.0, resM5.DirectDamageEntries[1].HitProbabilityMin, 6);
            Assert.Equal(1.0, resM5.DirectDamageEntries[1].HitProbabilityMax, 6);

            // M7: 10-HP actor on 1, Born {1,10}, Crane on 0 + two MonsterId=0 Loudmouths on 0 and 11 -> two uncertain 0..2 Loudmouths!
            var m7Actor = MakePlayer(1, 0, 1, hp: 10, maxHp: 10);
            m7Actor.BornLandId = -1;
            var m7Crane = MakeMonster(2018, 1045, 0, 10, cdKnown: true, cdRem: 0);
            m7Crane.ActionOrderRank = 1;
            var m7L1 = MakeMonster(0, 1031, 0, 10, cdKnown: true, cdRem: 0);
            m7L1.ActionOrderRank = 2;
            var m7L2 = MakeMonster(0, 1031, 11, 10, cdKnown: true, cdRem: 0);
            m7L2.ActionOrderRank = 3;
            var m7Stops = new Dictionary<int, TileStopFlags> { [1] = TileStopFlags.BornTile, [10] = TileStopFlags.BornTile };
            var resM7 = LandingThreatPredictor.EvaluateCandidate(
                line12, new[] { m7Crane, m7L1, m7L2 }, new[] { m7Actor }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2, TileStops = m7Stops });
            int loudCnt = 0;
            for (int i = 0; i < resM7.DirectDamageEntries.Count; i++)
            {
                var d = resM7.DirectDamageEntries[i];
                if (d.HeroId == 1031)
                {
                    loudCnt++;
                    Assert.Equal(0, d.MinDamage);
                    Assert.Equal(2, d.MaxDamage);
                    Assert.True(d.IsUncertain);
                    Assert.False(d.IsCertain);
                }
            }
            Assert.Equal(2, loudCnt);

            // L2: Two ready Loudmouths on 0, actor on 1, no movement rows, display cap 1 -> FullCardText shows BOTH!
            var l2L1 = MakeMonster(2019, 1031, 0, 10, cdKnown: true, cdRem: 0);
            l2L1.Name = "LoudA";
            l2L1.DisplayName = "LoudA";
            l2L1.DiceMode = MonsterDiceMode.ImmovableZero;
            l2L1.ActionOrderRank = 1;
            var l2L2 = MakeMonster(2020, 1031, 0, 10, cdKnown: true, cdRem: 0);
            l2L2.Name = "LoudB";
            l2L2.DisplayName = "LoudB";
            l2L2.DiceMode = MonsterDiceMode.ImmovableZero;
            l2L2.ActionOrderRank = 2;
            var resL2 = LandingThreatPredictor.EvaluateCandidate(line8, new[] { l2L1, l2L2 }, new[] { MakePlayer(1, 0, 1, hp: 10) }, 1, candidateLandId: 1, maxDisplayEntries: 1);
            Assert.Contains("另有 1 项威胁", resL2.FormattedCardText);
            Assert.DoesNotContain("另有", resL2.FullCardText);
            Assert.Contains("LoudA", resL2.FullCardText);
            Assert.Contains("LoudB", resL2.FullCardText);
        }

        [Fact]
        public void V13_R1_Recheck3_WaveR3_PredictorCounterexamples()
        {
            // H3: Line 0-19, 4-HP actor on 0, Born 16; unknown-CD Crane on 0 then unplaced Loudmouth -> max 4, lethal risk!
            var line20 = BuildLineBoard(20);
            var h3Actor = MakePlayer(1, 0, 0, hp: 4, maxHp: 10);
            h3Actor.BornLandId = 16;
            var h3Crane = MakeMonster(3001, 1045, 0, 10, cdKnown: false, cdRem: 0);
            h3Crane.ActionOrderRank = 1;
            var h3Loud = MakeMonster(3002, 1031, -1, 10, cdKnown: true, cdRem: 0);
            h3Loud.ActionOrderRank = 2;
            var resH3 = LandingThreatPredictor.EvaluateCandidate(
                line20, new[] { h3Crane, h3Loud }, new[] { h3Actor }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(4, resH3.TotalDirectDamageMax);
            Assert.True(resH3.DirectDamageLethalRisk);

            // H8: Line 0-256, 4-HP actor + ready Crane on 0 (unknown actor Born), immobile Bear on 247, teammate on 248 -> max 4, lethal risk!
            var line257 = BuildLineBoard(257);
            var h8Actor = MakePlayer(1, 0, 0, hp: 4, maxHp: 10);
            h8Actor.BornLandId = -1;
            var h8Tm = MakePlayer(2, 1, 248, hp: 10, maxHp: 10);
            var h8Crane = MakeMonster(3003, 1045, 0, 10, cdKnown: true, cdRem: 0);
            h8Crane.ActionOrderRank = 1;
            var h8Bear = MakeMonster(3004, 1073, 247, 10, cdKnown: true, cdRem: 0);
            h8Bear.IsNormalAggressive = false;
            h8Bear.InitiatesMovementCombat = false;
            h8Bear.DiceMode = MonsterDiceMode.ImmovableZero;
            h8Bear.ActionOrderRank = 2;
            var resH8 = LandingThreatPredictor.EvaluateCandidate(
                line257, new[] { h8Crane, h8Bear }, new[] { h8Actor, h8Tm }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(4, resH8.TotalDirectDamageMax);
            Assert.True(resH8.DirectDamageLethalRisk);

            // H1: 2-HP blocker on 1, 2-HP actor on 3, unknown-CD Loudmouth + 1002 on 0 -> ZERO conditional attack!
            var line8 = BuildLineBoard(8);
            var h1Loud = MakeMonster(3005, 1031, 0, 10, cdKnown: false, cdRem: 0);
            h1Loud.ActionOrderRank = 1;
            var h1Mob = MakeMonster(3006, 1002, 0, 10);
            h1Mob.ActionOrderRank = 2;
            var resH1 = LandingThreatPredictor.EvaluateCandidate(
                line8, new[] { h1Loud, h1Mob },
                new[] { MakePlayer(1, 0, 3, hp: 2), MakePlayer(2, 1, 1, hp: 2) },
                1, candidateLandId: 3);
            Assert.Empty(resH1.ConditionalThreats);

            // H2 & H7: Fork board, Piñata on 0, 2-HP actor on 4; two unplaced teammates (1 pursuit-eligible + 1 skill-only) AND two Crane-teleported unknown-Born teammates -> min 0, hitProbMin 0!
            var fork = BuildForkBoard();
            var tmPursuit = MakePlayer(2, 1, -1, hp: 10);
            tmPursuit.CanBeAttacked = false;
            var tmSkillOnly = MakePlayer(3, 2, -1, hp: 10);
            tmSkillOnly.IsTargetable = false;
            tmSkillOnly.CanBeAttacked = false;
            var resH7Two = LandingThreatPredictor.EvaluateCandidate(
                fork, new[] { MakeMonster(3007, 1040, 0, 10) },
                new[] { MakePlayer(1, 0, 4, hp: 2), tmPursuit, tmSkillOnly }, 1, candidateLandId: 4);
            Assert.Equal(0, resH7Two.TotalDirectDamageMin);
            Assert.Equal(0.0, resH7Two.DirectDamageEntries[0].HitProbabilityMin, 6);

            var tmCr1 = MakePlayer(2, 1, 7, hp: 10); tmCr1.BornLandId = -1; tmCr1.CanBeAttacked = false;
            var tmCr2 = MakePlayer(3, 2, 7, hp: 10); tmCr2.BornLandId = -1; tmCr2.CanBeAttacked = false;
            var crH2 = MakeMonster(3008, 1045, 8, 10, cdKnown: true, cdRem: 0); crH2.ActionOrderRank = 1;
            var pinH2 = MakeMonster(3009, 1040, 0, 10); pinH2.ActionOrderRank = 2;
            var resH2Two = LandingThreatPredictor.EvaluateCandidate(
                fork, new[] { crH2, pinH2 },
                new[] { MakePlayer(1, 0, 4, hp: 2), tmCr1, tmCr2 }, 1, candidateLandId: 4,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0, resH2Two.TotalDirectDamageMin);
            Assert.False(resH2Two.DirectDamageLethalCertain);

            // M1 & M5: 2-HP actor on 1, Firecracker (unknown live ATK) on 0 before ready Loudmouth OR ready Crane -> Loudmouth not exact 1, Crane not certain TP!
            var fcUnk = MakeMonster(3010, 1016, 0, 10, cdKnown: true, cdRem: 0);
            fcUnk.HasLiveAttack = false;
            fcUnk.LiveAttack = 3;
            fcUnk.ActionOrderRank = 1;
            var loudAfterFc = MakeMonster(3011, 1031, 0, 10, cdKnown: true, cdRem: 0);
            loudAfterFc.ActionOrderRank = 2;
            var resM5Fc = LandingThreatPredictor.EvaluateCandidate(
                line8, new[] { fcUnk, loudAfterFc }, new[] { MakePlayer(1, 0, 1, hp: 2) }, 1, candidateLandId: 1);
            Assert.Equal(2, resM5Fc.DirectDamageEntries.Count);
            Assert.False(resM5Fc.DirectDamageEntries[1].HasExactHitProbability);
            Assert.Equal(0.0, resM5Fc.DirectDamageEntries[1].HitProbabilityMin, 6);

            var craneAfterFc = MakeMonster(3012, 1045, 0, 10, cdKnown: true, cdRem: 0);
            craneAfterFc.ActionOrderRank = 2;
            var resM1Fc = LandingThreatPredictor.EvaluateCandidate(
                line8, new[] { fcUnk, craneAfterFc }, new[] { MakePlayer(1, 0, 1, hp: 2) }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.False(resM1Fc.WillBeTeleportedByCrane);
            Assert.True(resM1Fc.CraneTeleportUncertain);

            // M3: Shielded 2-HP actor on 1, Firecracker (unknown live ATK hint 3) before Loudmouth -> 0..2, NOT certain KO!
            var shActor = MakePlayer(1, 0, 1, hp: 2);
            shActor.HasSkillDamageInvuln = true;
            var resM3Sh = LandingThreatPredictor.EvaluateCandidate(
                line8, new[] { fcUnk, loudAfterFc }, new[] { shActor }, 1, candidateLandId: 1);
            Assert.Equal(0, resM3Sh.TotalDirectDamageMin);
            Assert.Equal(2, resM3Sh.TotalDirectDamageMax);
            Assert.False(resM3Sh.DirectDamageLethalCertain);
            Assert.True(resM3Sh.DirectDamageLethalRisk);
        }

        [Fact]
        public void V13_R1_Recheck4_Batch1_PredictorCounterexamples()
        {
            // H3: Line 0-9, 2-HP actor in seat 1 on tile 9, teammate in seat 0 on tile 7, unplaced Bear -> max 2 & lethal risk!
            var line10 = BuildLineBoard(10);
            var h3Actor = MakePlayer(1, slot: 1, landId: 9, hp: 2, maxHp: 10);
            var h3Tm = MakePlayer(2, slot: 0, landId: 7, hp: 10, maxHp: 10);
            var h3Bear = MakeMonster(4001, 1073, -1, 10, cdKnown: true, cdRem: 0);
            h3Bear.IsNormalAggressive = false;
            h3Bear.InitiatesMovementCombat = false;
            h3Bear.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH3 = LandingThreatPredictor.EvaluateCandidate(line10, new[] { h3Bear }, new[] { h3Actor, h3Tm }, 1, candidateLandId: 9);
            Assert.Equal(2, resH3.TotalDirectDamageMax);
            Assert.True(resH3.DirectDamageLethalRisk);

            // H2 & H7: Line 0-6, Piñata starts with 1-HP actor on 0; 2-HP teammate eligible for skill damage but ineligible for pursuit;
            // Pirate follows. Both unplaced teammate AND post-Crane unknown-Born teammate MUST allow Piñata KO -> Pirate 4 dmg on actor!
            var line7 = BuildLineBoard(7);
            var h7Actor = MakePlayer(1, slot: 0, landId: 0, hp: 1, maxHp: 10);
            var h7TmUnp = MakePlayer(2, slot: 1, landId: -1, hp: 2, maxHp: 10);
            h7TmUnp.IsTargetable = false;
            h7TmUnp.IsSkillTargetable = true;
            var h7Pin = MakeMonster(4002, 1040, 0, 10); h7Pin.ActionOrderRank = 1;
            var h7Pir = MakeMonster(4003, 1004, 6, 10, cdKnown: true, cdRem: 0); h7Pir.ActionOrderRank = 2;
            var resH7 = LandingThreatPredictor.EvaluateCandidate(line7, new[] { h7Pin, h7Pir }, new[] { h7Actor, h7TmUnp }, 1, candidateLandId: 0);
            Assert.True(resH7.TotalDirectDamageMax >= 4, $"H7 expected Pirate max>=4 after Piñata kills unplaced skill-only teammate, got {resH7.TotalDirectDamageMax}");
            Assert.True(resH7.DirectDamageLethalRisk);

            var h2TmCr = MakePlayer(2, slot: 1, landId: 6, hp: 2, maxHp: 10);
            h2TmCr.BornLandId = -1;
            h2TmCr.IsTargetable = false;
            h2TmCr.IsSkillTargetable = true;
            var h2Cr = MakeMonster(4004, 1045, 6, 10, cdKnown: true, cdRem: 0); h2Cr.ActionOrderRank = 1;
            h2Cr.IsNormalAggressive = false; h2Cr.InitiatesMovementCombat = false; h2Cr.DiceMode = MonsterDiceMode.ImmovableZero;
            var h2Pin = MakeMonster(4005, 1040, 0, 10); h2Pin.ActionOrderRank = 2;
            var h2Pir = MakeMonster(4006, 1004, 6, 10, cdKnown: true, cdRem: 0); h2Pir.ActionOrderRank = 3;
            var resH2 = LandingThreatPredictor.EvaluateCandidate(
                line7, new[] { h2Cr, h2Pin, h2Pir }, new[] { h7Actor, h2TmCr }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resH2.TotalDirectDamageMax >= 4, $"H2 expected Pirate max>=4 after Crane+Piñata kills skill-only teammate, got {resH2.TotalDirectDamageMax}");
            Assert.True(resH2.DirectDamageLethalRisk);

            // H8: Line 0-256, shielded 6-HP Nancy (passive + firewall) on 0, unknown Born; Crane on 0, Loudmouth on 243,
            // Pirate on 247 facing away from 246 -> Birth 245 gives 6 dmg & LethalRisk!
            var line257 = BuildLineBoard(257);
            var h8Nancy = MakePlayer(1, slot: 0, landId: 0, hp: 6, maxHp: 10);
            h8Nancy.BornLandId = -1;
            h8Nancy.HasSkillDamageInvuln = true;
            h8Nancy.HasNancyFirewallBuff = true;
            h8Nancy.HasNancyPvePassiveBuff = true;
            var h8Cr = MakeMonster(4007, 1045, 0, 10, cdKnown: true, cdRem: 0); h8Cr.ActionOrderRank = 1;
            h8Cr.IsNormalAggressive = false; h8Cr.InitiatesMovementCombat = false; h8Cr.DiceMode = MonsterDiceMode.ImmovableZero;
            var h8Loud = MakeMonster(4008, 1031, 243, 10, cdKnown: true, cdRem: 0); h8Loud.ActionOrderRank = 2;
            h8Loud.IsNormalAggressive = false; h8Loud.InitiatesMovementCombat = false; h8Loud.DiceMode = MonsterDiceMode.ImmovableZero;
            var h8Pir = MakeMonster(4009, 1004, 247, 10, cdKnown: true, cdRem: 0); h8Pir.ActionOrderRank = 3; h8Pir.FromLandId = 246;
            h8Pir.IsNormalAggressive = false; h8Pir.InitiatesMovementCombat = false; h8Pir.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH8 = LandingThreatPredictor.EvaluateCandidate(
                line257, new[] { h8Cr, h8Loud, h8Pir }, new[] { h8Nancy }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(6, resH8.TotalDirectDamageMax);
            Assert.True(resH8.DirectDamageLethalRisk);

            // H1: 2-HP blocker on 1 (Born 1) + 2-HP actor on 3 (Born 3); immobile unknown-CD Crane on 0 + guard 1002 on 0 -> 0 guard attack!
            var line8 = BuildLineBoard(8);
            var h1Actor = MakePlayer(1, slot: 0, landId: 3, hp: 2, maxHp: 10); h1Actor.BornLandId = 3;
            var h1Blocker = MakePlayer(2, slot: 1, landId: 1, hp: 2, maxHp: 10); h1Blocker.BornLandId = 1;
            var h1Cr = MakeMonster(4010, 1045, 0, 10, cdKnown: false, cdRem: 0); h1Cr.ActionOrderRank = 1;
            h1Cr.IsNormalAggressive = false; h1Cr.InitiatesMovementCombat = false; h1Cr.DiceMode = MonsterDiceMode.ImmovableZero;
            var h1Guard = MakeMonster(4011, 1002, 0, 10); h1Guard.ActionOrderRank = 2;
            var resH1 = LandingThreatPredictor.EvaluateCandidate(
                line8, new[] { h1Cr, h1Guard }, new[] { h1Actor, h1Blocker }, 1, candidateLandId: 3,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0.0, resH1.AnyAttackProbability, 6);
            Assert.Empty(resH1.ConditionalThreats);

            // M1 & M5: 5-HP actor on 1, unknown-ATK Firecracker on 0 -> Loudmouth on 0 -> Crane on 0 -> Crane MUST hit (max >= 4) & possible teleport!
            var m1Actor = MakePlayer(1, slot: 0, landId: 1, hp: 5, maxHp: 10); m1Actor.BornLandId = 5;
            var m1Fc = MakeMonster(4012, 1016, 0, 10, cdKnown: true, cdRem: 0); m1Fc.HasLiveAttack = false; m1Fc.LiveAttack = 3; m1Fc.ActionOrderRank = 1;
            var m1Loud = MakeMonster(4013, 1031, 0, 10, cdKnown: true, cdRem: 0); m1Loud.ActionOrderRank = 2;
            var m1Cr = MakeMonster(4014, 1045, 0, 10, cdKnown: true, cdRem: 0); m1Cr.ActionOrderRank = 3;
            var resM1 = LandingThreatPredictor.EvaluateCandidate(
                line8, new[] { m1Fc, m1Loud, m1Cr }, new[] { m1Actor }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(3, resM1.DirectDamageEntries.Count);
            Assert.True(resM1.TotalDirectDamageMax >= 4, $"M1 expected max >= 4, got {resM1.TotalDirectDamageMax}");
            Assert.True(resM1.WillBeTeleportedByCrane || resM1.CraneTeleportUncertain);
        }

        [Fact]
        public void V13_R1_Recheck5_Batch1_PredictorCounterexamples()
        {
            // H2 & H7: Line 0-8, Piñata on 8 with 1-HP actor on 8; TWO 2-HP skill-only teammates (!IsTargetable, IsSkillTargetable).
            // Both unplaced AND post-Crane unknown-Born MUST let Piñata kill BOTH teammates -> Pirate deals 4 (lethal) to actor!
            var line9 = BuildLineBoard(9);
            var h7Actor = MakePlayer(1, slot: 0, landId: 8, hp: 1, maxHp: 10);
            var h7T1 = MakePlayer(2, slot: 1, landId: -1, hp: 2, maxHp: 10); h7T1.IsTargetable = false; h7T1.IsSkillTargetable = true;
            var h7T2 = MakePlayer(3, slot: 2, landId: -1, hp: 2, maxHp: 10); h7T2.IsTargetable = false; h7T2.IsSkillTargetable = true;
            var h7Pin = MakeMonster(5001, 1040, 8, 10); h7Pin.ActionOrderRank = 1;
            var h7Pir = MakeMonster(5002, 1004, 0, 10, cdKnown: true, cdRem: 0); h7Pir.ActionOrderRank = 2;
            var resH7Two = LandingThreatPredictor.EvaluateCandidate(
                line9, new[] { h7Pin, h7Pir }, new[] { h7Actor, h7T1, h7T2 }, 1, candidateLandId: 8);
            Assert.True(resH7Two.TotalDirectDamageMax >= 4, $"H7 expected Pirate max>=4 with 2 unplaced skill-only teammates, got {resH7Two.TotalDirectDamageMax}");
            Assert.True(resH7Two.DirectDamageLethalRisk);

            var h2T1 = MakePlayer(2, slot: 1, landId: 0, hp: 2, maxHp: 10); h2T1.BornLandId = -1; h2T1.IsTargetable = false; h2T1.IsSkillTargetable = true;
            var h2T2 = MakePlayer(3, slot: 2, landId: 0, hp: 2, maxHp: 10); h2T2.BornLandId = -1; h2T2.IsTargetable = false; h2T2.IsSkillTargetable = true;
            var h2Cr = MakeMonster(5003, 1045, 0, 10, cdKnown: true, cdRem: 0); h2Cr.ActionOrderRank = 1;
            h2Cr.IsNormalAggressive = false; h2Cr.InitiatesMovementCombat = false; h2Cr.DiceMode = MonsterDiceMode.ImmovableZero;
            var h2Pin = MakeMonster(5004, 1040, 8, 10); h2Pin.ActionOrderRank = 2;
            var h2Pir = MakeMonster(5005, 1004, 0, 10, cdKnown: true, cdRem: 0); h2Pir.ActionOrderRank = 3;
            var resH2Two = LandingThreatPredictor.EvaluateCandidate(
                line9, new[] { h2Cr, h2Pin, h2Pir }, new[] { h7Actor, h2T1, h2T2 }, 1, candidateLandId: 8,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resH2Two.TotalDirectDamageMax >= 4, $"H2 expected Pirate max>=4 after Crane+Piñata with 2 skill-only teammates, got {resH2Two.TotalDirectDamageMax}");
            Assert.True(resH2Two.DirectDamageLethalRisk);

            // H3: 3-HP actor on 0 (seat 1), 4-HP Nancy on 9 (seat 0, passive + firewall); unplaced Loudmouth -> Pirate => max 4 & lethal risk!
            var line10 = BuildLineBoard(10);
            var h3Actor = MakePlayer(1, slot: 1, landId: 0, hp: 3, maxHp: 10);
            var h3Nancy = MakePlayer(2, slot: 0, landId: 9, hp: 4, maxHp: 10);
            h3Nancy.HasNancyFirewallBuff = true;
            h3Nancy.HasNancyPvePassiveBuff = true;
            var h3Loud = MakeMonster(5006, 1031, -1, 10, cdKnown: true, cdRem: 0); h3Loud.ActionOrderRank = 1;
            h3Loud.IsNormalAggressive = false; h3Loud.InitiatesMovementCombat = false; h3Loud.DiceMode = MonsterDiceMode.ImmovableZero;
            var h3Pir = MakeMonster(5007, 1004, 5, 10, cdKnown: true, cdRem: 0); h3Pir.ActionOrderRank = 2;
            h3Pir.IsNormalAggressive = false; h3Pir.InitiatesMovementCombat = false; h3Pir.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH3 = LandingThreatPredictor.EvaluateCandidate(
                line10, new[] { h3Loud, h3Pir }, new[] { h3Actor, h3Nancy }, 1, candidateLandId: 0);
            Assert.Equal(4, resH3.TotalDirectDamageMax);
            Assert.True(resH3.DirectDamageLethalRisk);

            // H8: 257-tile DIRECTED line 0->1->...->256; 5-HP actor (unknown Born) & Crane on 0, immobile Jelly Mage on 246 -> Birth 252 gives 5 & lethal risk!
            var dirNodes = new LandNodeSnapshot[257];
            for (int i = 0; i < 257; i++)
                dirNodes[i] = new LandNodeSnapshot(i, i + 1 < 257 ? new[] { i + 1 } : Array.Empty<int>());
            var dirLine257 = new BoardGraph(dirNodes);
            var h8Actor = MakePlayer(1, slot: 0, landId: 0, hp: 5, maxHp: 10); h8Actor.BornLandId = -1;
            var h8Cr = MakeMonster(5008, 1045, 0, 10, cdKnown: true, cdRem: 0); h8Cr.ActionOrderRank = 1;
            h8Cr.IsNormalAggressive = false; h8Cr.InitiatesMovementCombat = false; h8Cr.DiceMode = MonsterDiceMode.ImmovableZero;
            var h8Jelly = MakeMonster(5009, 1022, 246, 10, cdKnown: true, cdRem: 0); h8Jelly.ActionOrderRank = 2;
            h8Jelly.IsNormalAggressive = false; h8Jelly.InitiatesMovementCombat = false; h8Jelly.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH8 = LandingThreatPredictor.EvaluateCandidate(
                dirLine257, new[] { h8Cr, h8Jelly }, new[] { h8Actor }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(5, resH8.TotalDirectDamageMax);
            Assert.True(resH8.DirectDamageLethalRisk);

            // H1: 2-HP actor takes Gourd Drink (+2 -> 4 HP) on tile 2 (Born 17), unknown-CD Crane on 0, forward-facing guard on 15 -> conditional guard threat 0.9!
            var line20 = BuildLineBoard(20);
            var h1Actor = MakePlayer(1, slot: 0, landId: 2, hp: 2, maxHp: 10); h1Actor.BornLandId = 17;
            var h1Cr = MakeMonster(5010, 1045, 0, 10, cdKnown: false, cdRem: 0); h1Cr.ActionOrderRank = 1;
            h1Cr.IsNormalAggressive = false; h1Cr.InitiatesMovementCombat = false; h1Cr.DiceMode = MonsterDiceMode.ImmovableZero;
            var h1Guard = MakeMonster(5011, 1002, 15, 10); h1Guard.FromLandId = 14; h1Guard.ActionOrderRank = 2;
            var resH1 = LandingThreatPredictor.EvaluateCandidate(
                line20, new[] { h1Cr, h1Guard }, new[] { h1Actor }, 1, candidateLandId: 2,
                context: new LandingEvaluationContext
                {
                    Difficulty = 2,
                    CandidateSpecs = new[] { new LandingCandidateSpec(2, LandingCandidateKind.ForcedGourdDrink) }
                });
            Assert.NotEmpty(resH1.ConditionalThreats);
            Assert.True(resH1.ConditionalThreats[0].AttackProbability > 0.85, $"H1 expected ~0.9 conditional guard attack after Gourd Drink heal, got {resH1.ConditionalThreats[0].AttackProbability}");

            // M1 & M5: 2-HP actor on 1, unknown-ATK Firecracker on 0 -> ready Bear on 0 -> ready Crane on 0 -> NO possible teleport!
            var line8 = BuildLineBoard(8);
            var m1Actor = MakePlayer(1, slot: 0, landId: 1, hp: 2, maxHp: 10); m1Actor.BornLandId = 5;
            var m1Fc = MakeMonster(5012, 1016, 0, 10, cdKnown: true, cdRem: 0); m1Fc.HasLiveAttack = false; m1Fc.LiveAttack = 3; m1Fc.ActionOrderRank = 1;
            var m1Bear = MakeMonster(5013, 1073, 0, 10, cdKnown: true, cdRem: 0); m1Bear.ActionOrderRank = 2;
            var m1Cr = MakeMonster(5014, 1045, 0, 10, cdKnown: true, cdRem: 0); m1Cr.ActionOrderRank = 3;
            var resM1 = LandingThreatPredictor.EvaluateCandidate(
                line8, new[] { m1Fc, m1Bear, m1Cr }, new[] { m1Actor }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.False(resM1.WillBeTeleportedByCrane);
            Assert.False(resM1.CraneTeleportUncertain);
        }

        [Fact]
        public void V13_R1_Recheck6_Batch1_PredictorCounterexamples()
        {
            // H3: Directed 3-cycle 0 -> 1 -> 2 -> 0, 4-HP actor on 2, unplaced Piñata.
            // Starting on 1 visits actor on steps 1 and 4 -> 4 damage and lethal risk!
            var cyc3Nodes = new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 2 }),
                new LandNodeSnapshot(2, new[] { 0 })
            };
            var cyc3 = new BoardGraph(cyc3Nodes);
            var h3Actor = MakePlayer(1, slot: 0, landId: 2, hp: 4, maxHp: 10);
            var h3Pin = MakeMonster(6001, 1040, -1, 10, cdKnown: true, cdRem: 0);
            h3Pin.ActionOrderRank = 1;
            h3Pin.IsNormalAggressive = false; h3Pin.InitiatesMovementCombat = false; h3Pin.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH3 = LandingThreatPredictor.EvaluateCandidate(
                cyc3, new[] { h3Pin }, new[] { h3Actor }, 1, candidateLandId: 2,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(4, resH3.TotalDirectDamageMax);
            Assert.True(resH3.DirectDamageLethalRisk);

            // H8: Line 0..256, shielded 4-HP actor Hero 306 (Slot 0) on 0 with unknown Born,
            // 8-HP teammate (Slot 1, Born 4) with Partner 306 reduction buff on 4.
            // Crane -> ATK-4 Firecracker -> Pirate. Born=9 disables reduction on Firecracker -> teammate 8-4=4 ties actor 4 (Slot 0) -> Pirate deals 4 (KO)!
            var line257 = BuildLineBoard(257);
            var h8Actor = MakePlayer(1, slot: 0, landId: 0, hp: 4, maxHp: 10);
            h8Actor.HasSkillDamageInvuln = true; h8Actor.HeroId = 306; h8Actor.BornLandId = -1;
            var h8Tm = MakePlayer(2, slot: 1, landId: 4, hp: 8, maxHp: 10);
            h8Tm.BornLandId = 4; h8Tm.HasPartner306ReduceBuff = true;
            var h8Cr = MakeMonster(6002, 1045, 0, 10, cdKnown: true, cdRem: 0); h8Cr.ActionOrderRank = 1;
            h8Cr.IsNormalAggressive = false; h8Cr.InitiatesMovementCombat = false; h8Cr.DiceMode = MonsterDiceMode.ImmovableZero;
            var h8Fc = MakeMonster(6003, 1016, 0, 10, cdKnown: true, cdRem: 0); h8Fc.HasLiveAttack = true; h8Fc.LiveAttack = 4; h8Fc.ActionOrderRank = 2;
            h8Fc.IsNormalAggressive = false; h8Fc.InitiatesMovementCombat = false; h8Fc.DiceMode = MonsterDiceMode.ImmovableZero;
            var h8Pir = MakeMonster(6004, 1004, 0, 10, cdKnown: true, cdRem: 0); h8Pir.ActionOrderRank = 3;
            h8Pir.IsNormalAggressive = false; h8Pir.InitiatesMovementCombat = false; h8Pir.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH8 = LandingThreatPredictor.EvaluateCandidate(
                line257, new[] { h8Cr, h8Fc, h8Pir }, new[] { h8Actor, h8Tm }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(4, resH8.TotalDirectDamageMax);
            Assert.True(resH8.DirectDamageLethalRisk);

            // H2, H7: Directed 4-cycle 0 -> 1 -> 2 -> 3 -> 0; Piñata visits every tile.
            // Skill-only teammate (!IsTargetable, IsSkillTargetable) with hidden tile (and with Crane + unknown Born).
            var cyc4Nodes = new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 2 }),
                new LandNodeSnapshot(2, new[] { 3 }),
                new LandNodeSnapshot(3, new[] { 0 })
            };
            var cyc4 = new BoardGraph(cyc4Nodes);
            var h2Actor = MakePlayer(1, slot: 1, landId: 1, hp: 6, maxHp: 10); h2Actor.BornLandId = 1;
            var h2TmHidden = MakePlayer(2, slot: 0, landId: -1, hp: 2, maxHp: 10);
            h2TmHidden.IsTargetable = false; h2TmHidden.IsSkillTargetable = true; h2TmHidden.BornLandId = -1;
            var h2Pin = MakeMonster(6005, 1040, 0, 10, cdKnown: true, cdRem: 0); h2Pin.ActionOrderRank = 1;
            h2Pin.IsNormalAggressive = false; h2Pin.InitiatesMovementCombat = false; h2Pin.DiceMode = MonsterDiceMode.ImmovableZero;
            var h2Pir = MakeMonster(6006, 1004, 0, 10, cdKnown: true, cdRem: 0); h2Pir.ActionOrderRank = 2;
            h2Pir.IsNormalAggressive = false; h2Pir.InitiatesMovementCombat = false; h2Pir.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH2Hidden = LandingThreatPredictor.EvaluateCandidate(
                cyc4, new[] { h2Pin, h2Pir }, new[] { h2Actor, h2TmHidden }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(6, resH2Hidden.TotalDirectDamageMin);
            Assert.Equal(6, resH2Hidden.TotalDirectDamageMax);
            Assert.True(resH2Hidden.DirectDamageLethalCertain);

            // With Crane first + unknown teammate birth -> 2 (Crane) + 2 (Piñata) + 4 (Pirate) = 8 certain KO!
            var h7Actor = MakePlayer(1, slot: 1, landId: 1, hp: 8, maxHp: 10); h7Actor.BornLandId = 1;
            var h7Tm = MakePlayer(2, slot: 0, landId: 2, hp: 4, maxHp: 10);
            h7Tm.IsTargetable = false; h7Tm.IsSkillTargetable = true; h7Tm.BornLandId = -1;
            var h7Cr = MakeMonster(6007, 1045, 0, 10, cdKnown: true, cdRem: 0); h7Cr.ActionOrderRank = 1;
            h7Cr.IsNormalAggressive = false; h7Cr.InitiatesMovementCombat = false; h7Cr.DiceMode = MonsterDiceMode.ImmovableZero;
            var h7Pin = MakeMonster(6008, 1040, 0, 10, cdKnown: true, cdRem: 0); h7Pin.ActionOrderRank = 2;
            h7Pin.IsNormalAggressive = false; h7Pin.InitiatesMovementCombat = false; h7Pin.DiceMode = MonsterDiceMode.ImmovableZero;
            var h7Pir = MakeMonster(6009, 1004, 0, 10, cdKnown: true, cdRem: 0); h7Pir.ActionOrderRank = 3;
            h7Pir.IsNormalAggressive = false; h7Pir.InitiatesMovementCombat = false; h7Pir.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH7Crane = LandingThreatPredictor.EvaluateCandidate(
                cyc4, new[] { h7Cr, h7Pin, h7Pir }, new[] { h7Actor, h7Tm }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(8, resH7Crane.TotalDirectDamageMin);
            Assert.Equal(8, resH7Crane.TotalDirectDamageMax);
            Assert.True(resH7Crane.DirectDamageLethalCertain);

            // H1: Gourd Drink (+2 -> 4 HP) on tile 2 (Born 17), ready Loudmouth (-2 -> 2 HP) before unknown-CD Crane,
            // forward-facing guard on 15 -> Crane casting kills actor (2-2=0), skipping leaves actor on 2 (out of guard range) -> 0 attack!
            var line20 = BuildLineBoard(20);
            var h1Actor = MakePlayer(1, slot: 0, landId: 2, hp: 2, maxHp: 10); h1Actor.BornLandId = 17;
            var h1Lm = MakeMonster(6010, 1031, 0, 10, cdKnown: true, cdRem: 0); h1Lm.ActionOrderRank = 1;
            h1Lm.IsNormalAggressive = false; h1Lm.InitiatesMovementCombat = false; h1Lm.DiceMode = MonsterDiceMode.ImmovableZero;
            var h1Cr = MakeMonster(6011, 1045, 0, 10, cdKnown: false, cdRem: 0); h1Cr.ActionOrderRank = 2;
            h1Cr.IsNormalAggressive = false; h1Cr.InitiatesMovementCombat = false; h1Cr.DiceMode = MonsterDiceMode.ImmovableZero;
            var h1Guard = MakeMonster(6012, 1002, 15, 10); h1Guard.FromLandId = 14; h1Guard.ActionOrderRank = 3;
            var resH1 = LandingThreatPredictor.EvaluateCandidate(
                line20, new[] { h1Lm, h1Cr, h1Guard }, new[] { h1Actor }, 1, candidateLandId: 2,
                context: new LandingEvaluationContext
                {
                    Difficulty = 2,
                    CandidateSpecs = new[] { new LandingCandidateSpec(2, LandingCandidateKind.ForcedGourdDrink) }
                });
            Assert.Equal(0.0, resH1.AnyAttackProbability, 6);
            Assert.Empty(resH1.ConditionalThreats);

            // M1, M5: 2-HP actor (Slot 0) on 1 + 1-HP teammate (Slot 1) on 2.
            // Unknown-ATK Firecracker -> ready Bear (or Pirate) -> ready Crane -> NO possible teleport!
            var line8 = BuildLineBoard(8);
            var m1Actor = MakePlayer(1, slot: 0, landId: 1, hp: 2, maxHp: 10); m1Actor.BornLandId = 5;
            var m1Tm = MakePlayer(2, slot: 1, landId: 2, hp: 1, maxHp: 10); m1Tm.BornLandId = 6;
            var m1Fc = MakeMonster(6013, 1016, 0, 10, cdKnown: true, cdRem: 0); m1Fc.HasLiveAttack = false; m1Fc.LiveAttack = 3; m1Fc.ActionOrderRank = 1;
            var m1Bear = MakeMonster(6014, 1073, 0, 10, cdKnown: true, cdRem: 0); m1Bear.ActionOrderRank = 2;
            var m1Cr = MakeMonster(6015, 1045, 0, 10, cdKnown: true, cdRem: 0); m1Cr.ActionOrderRank = 3;
            var resM1Bear = LandingThreatPredictor.EvaluateCandidate(
                line8, new[] { m1Fc, m1Bear, m1Cr }, new[] { m1Actor, m1Tm }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.False(resM1Bear.WillBeTeleportedByCrane);
            Assert.False(resM1Bear.CraneTeleportUncertain);

            var m1Pir = MakeMonster(6016, 1004, 0, 10, cdKnown: true, cdRem: 0); m1Pir.ActionOrderRank = 2;
            var resM1Pir = LandingThreatPredictor.EvaluateCandidate(
                line8, new[] { m1Fc, m1Pir, m1Cr }, new[] { m1Actor, m1Tm }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.False(resM1Pir.WillBeTeleportedByCrane);
            Assert.False(resM1Pir.CraneTeleportUncertain);
        }

        [Theory]
        [InlineData(1073)] // Collector Bear
        [InlineData(1004)] // Pirate King
        public void V13_R1_Recheck7_Batch1_M1M5_HpConservationCertainKo(int secondMonsterHeroId)
        {
            var line8 = BuildLineBoard(8);
            var actor = MakePlayer(1, slot: 0, landId: 1, hp: 2, maxHp: 10); actor.BornLandId = 5;
            var tm = MakePlayer(2, slot: 1, landId: 2, hp: 1, maxHp: 10); tm.BornLandId = 6;
            var fc = MakeMonster(7001, 1016, 0, 10, cdKnown: true, cdRem: 0); fc.HasLiveAttack = false; fc.LiveAttack = 3; fc.ActionOrderRank = 1;
            var second = MakeMonster(7002, secondMonsterHeroId, 0, 10, cdKnown: true, cdRem: 0); second.ActionOrderRank = 2;
            var cr = MakeMonster(7003, 1045, 0, 10, cdKnown: true, cdRem: 0); cr.ActionOrderRank = 3;
            var res = LandingThreatPredictor.EvaluateCandidate(
                line8, new[] { fc, second, cr }, new[] { actor, tm }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(2, res.TotalDirectDamageMin);
            Assert.True(res.DirectDamageLethalCertain);
            Assert.False(res.WillBeTeleportedByCrane);
            Assert.False(res.CraneTeleportUncertain);
        }

        [Fact]
        public void V13_R1_Recheck7_Batch1_PredictorInvariants()
        {
            // H3: 0->1, 1->{0,2}, 2->{0,1}; 4-HP actor on 0; unplaced Piñata must cover concrete start 2 (2->0->1->2->0 -> 4 dmg & lethal risk)!
            var gH3 = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 0, 1 })
            });
            var h3Actor = MakePlayer(1, slot: 0, landId: 0, hp: 4, maxHp: 10);
            int concreteMaxH3 = 0;
            for (int start = 0; start <= 2; start++)
            {
                var pinC = MakeMonster(7010, 1040, start, 10, cdKnown: true, cdRem: 0);
                pinC.IsNormalAggressive = false; pinC.InitiatesMovementCombat = false; pinC.DiceMode = MonsterDiceMode.ImmovableZero;
                var rc = LandingThreatPredictor.EvaluateCandidate(gH3, new[] { pinC }, new[] { h3Actor }, 1, candidateLandId: 0);
                if (rc.TotalDirectDamageMax > concreteMaxH3) concreteMaxH3 = rc.TotalDirectDamageMax;
            }
            Assert.Equal(4, concreteMaxH3);
            var pinUnp = MakeMonster(7010, 1040, -1, 10, cdKnown: true, cdRem: 0);
            pinUnp.IsNormalAggressive = false; pinUnp.InitiatesMovementCombat = false; pinUnp.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH3 = LandingThreatPredictor.EvaluateCandidate(gH3, new[] { pinUnp }, new[] { h3Actor }, 1, candidateLandId: 0);
            Assert.Equal(4, resH3.TotalDirectDamageMax);
            Assert.True(resH3.DirectDamageLethalRisk);

            // H8: Line 0..256, 4-HP actor (unknown Born) + 10-HP teammate (Born 0) on 0, ready Crane on 0 + unplaced Jelly Mage -> max 5 & lethal risk!
            var line257 = BuildLineBoard(257);
            var h8Actor = MakePlayer(1, slot: 0, landId: 0, hp: 4, maxHp: 10); h8Actor.BornLandId = -1;
            var h8Tm = MakePlayer(2, slot: 1, landId: 0, hp: 10, maxHp: 10); h8Tm.BornLandId = 0;
            var h8Cr = MakeMonster(7011, 1045, 0, 10, cdKnown: true, cdRem: 0); h8Cr.ActionOrderRank = 1;
            h8Cr.IsNormalAggressive = false; h8Cr.InitiatesMovementCombat = false; h8Cr.DiceMode = MonsterDiceMode.ImmovableZero;
            var h8Jelly = MakeMonster(7012, 1022, -1, 10, cdKnown: true, cdRem: 0); h8Jelly.ActionOrderRank = 2;
            h8Jelly.IsNormalAggressive = false; h8Jelly.InitiatesMovementCombat = false; h8Jelly.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH8 = LandingThreatPredictor.EvaluateCandidate(
                line257, new[] { h8Cr, h8Jelly }, new[] { h8Actor, h8Tm }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(5, resH8.TotalDirectDamageMax);
            Assert.True(resH8.DirectDamageLethalRisk);

            // H1: 6-HP actor on 1 (Born 17) + teammate on 16 (Born 5); ready Crane on 0 + Crane on 17 (ready vs unknown CD) + forward-facing guard on 15.
            // Neither Crane #2 state kills actor (6-2-2=2 HP survives) -> guard attack > 0.85 in BOTH ready and unknown-CD cases!
            var line20 = BuildLineBoard(20);
            var h1Actor = MakePlayer(1, slot: 0, landId: 1, hp: 6, maxHp: 10); h1Actor.BornLandId = 17;
            var h1Tm = MakePlayer(2, slot: 1, landId: 16, hp: 6, maxHp: 10); h1Tm.BornLandId = 5;
            var h1Cr1 = MakeMonster(7013, 1045, 0, 10, cdKnown: true, cdRem: 0); h1Cr1.ActionOrderRank = 1;
            h1Cr1.IsNormalAggressive = false; h1Cr1.InitiatesMovementCombat = false; h1Cr1.DiceMode = MonsterDiceMode.ImmovableZero;
            var h1Guard = MakeMonster(7015, 1002, 15, 10); h1Guard.FromLandId = 14; h1Guard.ActionOrderRank = 3;
            foreach (bool cr2Known in new[] { true, false })
            {
                var h1Cr2 = MakeMonster(7014, 1045, 17, 10, cdKnown: cr2Known, cdRem: 0); h1Cr2.ActionOrderRank = 2;
                h1Cr2.IsNormalAggressive = false; h1Cr2.InitiatesMovementCombat = false; h1Cr2.DiceMode = MonsterDiceMode.ImmovableZero;
                var resH1 = LandingThreatPredictor.EvaluateCandidate(
                    line20, new[] { h1Cr1, h1Cr2, h1Guard }, new[] { h1Actor, h1Tm }, 1, candidateLandId: 1,
                    context: new LandingEvaluationContext { Difficulty = 2 });
                double peakProb = resH1.AnyAttackProbability;
                for (int ci = 0; ci < resH1.ConditionalThreats.Count; ci++)
                    if (resH1.ConditionalThreats[ci].AttackProbability > peakProb) peakProb = resH1.ConditionalThreats[ci].AttackProbability;
                Assert.True(peakProb > 0.85, $"H1 (cr2Known={cr2Known}) expected guard attack ~0.9, got {peakProb}");
            }

            // H2: Directed 4-cycle; 2-HP actor with Partner 306 buff + 4-HP skill-only teammate Hero 306.
            // Every concrete tile 0..3 AND hidden tile -1 must give exact 1 Piñata damage and NO lethal risk!
            var cyc4 = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 2 }),
                new LandNodeSnapshot(2, new[] { 3 }),
                new LandNodeSnapshot(3, new[] { 0 })
            });
            var h2Actor = MakePlayer(1, slot: 0, landId: 1, hp: 2, maxHp: 10); h2Actor.HasPartner306ReduceBuff = true;
            var h2Pin = MakeMonster(7016, 1040, 0, 10, cdKnown: true, cdRem: 0);
            h2Pin.IsNormalAggressive = false; h2Pin.InitiatesMovementCombat = false; h2Pin.DiceMode = MonsterDiceMode.ImmovableZero;
            foreach (int tmTile in new[] { 0, 1, 2, 3, -1 })
            {
                var h2Tm = MakePlayer(2, slot: 1, landId: tmTile, hp: 4, maxHp: 10);
                h2Tm.HeroId = 306; h2Tm.IsTargetable = false; h2Tm.IsSkillTargetable = true;
                var resH2 = LandingThreatPredictor.EvaluateCandidate(cyc4, new[] { h2Pin }, new[] { h2Actor, h2Tm }, 1, candidateLandId: 1);
                Assert.Equal(1, resH2.TotalDirectDamageMin);
                Assert.Equal(1, resH2.TotalDirectDamageMax);
                Assert.False(resH2.DirectDamageLethalRisk);
            }

            // H7: Line 0..2; 7-HP actor on 1, 6-HP teammate on 2; ready Crane -> Loudmouth -> Pirate from 0.
            // Every concrete teammate Born 0..2 AND unknown Born -1 must give exact 8 damage & DirectDamageLethalCertain == true!
            var line3 = BuildLineBoard(3);
            var h7Actor = MakePlayer(1, slot: 0, landId: 1, hp: 7, maxHp: 10); h7Actor.BornLandId = 1;
            var h7Cr = MakeMonster(7017, 1045, 0, 10, cdKnown: true, cdRem: 0); h7Cr.ActionOrderRank = 1;
            h7Cr.IsNormalAggressive = false; h7Cr.InitiatesMovementCombat = false; h7Cr.DiceMode = MonsterDiceMode.ImmovableZero;
            var h7Lm = MakeMonster(7018, 1031, 0, 10, cdKnown: true, cdRem: 0); h7Lm.ActionOrderRank = 2;
            h7Lm.IsNormalAggressive = false; h7Lm.InitiatesMovementCombat = false; h7Lm.DiceMode = MonsterDiceMode.ImmovableZero;
            var h7Pir = MakeMonster(7019, 1004, 0, 10, cdKnown: true, cdRem: 0); h7Pir.ActionOrderRank = 3;
            h7Pir.IsNormalAggressive = false; h7Pir.InitiatesMovementCombat = false; h7Pir.DiceMode = MonsterDiceMode.ImmovableZero;
            foreach (int tmBorn in new[] { 0, 1, 2, -1 })
            {
                var h7Tm = MakePlayer(2, slot: 1, landId: 2, hp: 6, maxHp: 10); h7Tm.BornLandId = tmBorn;
                var resH7 = LandingThreatPredictor.EvaluateCandidate(
                    line3, new[] { h7Cr, h7Lm, h7Pir }, new[] { h7Actor, h7Tm }, 1, candidateLandId: 1,
                    context: new LandingEvaluationContext { Difficulty = 2 });
                Assert.Equal(8, resH7.TotalDirectDamageMin);
                Assert.Equal(8, resH7.TotalDirectDamageMax);
                Assert.True(resH7.DirectDamageLethalCertain);
            }
        }

        [Fact]
        public void V13_R1_Recheck8_BatchA_PredictorInvariants()
        {
            // H3: 25-node graph: 0->3, 3->0, 1->7, 2->1, 7->[0,2,3], 8->[0,2], every other node -> 0.
            // 4-HP actor on tile 2; unplaced Piñata must cover start 8 (8->2->1->7->2 -> 4 dmg & lethal risk)!
            var n25 = new LandNodeSnapshot[25];
            for (int i = 0; i < 25; i++)
            {
                int[] nbs;
                switch (i)
                {
                    case 0: nbs = new[] { 3 }; break;
                    case 1: nbs = new[] { 7 }; break;
                    case 2: nbs = new[] { 1 }; break;
                    case 3: nbs = new[] { 0 }; break;
                    case 7: nbs = new[] { 0, 2, 3 }; break;
                    case 8: nbs = new[] { 0, 2 }; break;
                    default: nbs = new[] { 0 }; break;
                }
                n25[i] = new LandNodeSnapshot(i, nbs);
            }
            var g25 = new BoardGraph(n25);
            var h3Actor = MakePlayer(1, slot: 0, landId: 2, hp: 4, maxHp: 10);
            var h3Pin = MakeMonster(8001, 1040, -1, 10, cdKnown: true, cdRem: 0);
            h3Pin.IsNormalAggressive = false; h3Pin.InitiatesMovementCombat = false; h3Pin.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH3 = LandingThreatPredictor.EvaluateCandidate(g25, new[] { h3Pin }, new[] { h3Actor }, 1, candidateLandId: 2);
            Assert.Equal(4, resH3.TotalDirectDamageMax);
            Assert.True(resH3.DirectDamageLethalRisk);

            // H8: 257-node directed graph: 0->8, every nonzero -> 0, and chain 1->2->3->4->5->6->7.
            // 4-HP actor (unknown Born), 10-HP teammate (Born 0), ready Crane on 0, unplaced Jelly -> max 5 & lethal risk!
            var n257 = new LandNodeSnapshot[257];
            n257[0] = new LandNodeSnapshot(0, new[] { 8 });
            for (int i = 1; i < 257; i++)
            {
                n257[i] = (i >= 1 && i <= 6)
                    ? new LandNodeSnapshot(i, new[] { 0, i + 1 })
                    : new LandNodeSnapshot(i, new[] { 0 });
            }
            var g257 = new BoardGraph(n257);
            var h8Actor = MakePlayer(1, slot: 0, landId: 0, hp: 4, maxHp: 10); h8Actor.BornLandId = -1;
            var h8Tm = MakePlayer(2, slot: 1, landId: 0, hp: 10, maxHp: 10); h8Tm.BornLandId = 0;
            var h8Cr = MakeMonster(8002, 1045, 0, 10, cdKnown: true, cdRem: 0); h8Cr.ActionOrderRank = 1;
            h8Cr.IsNormalAggressive = false; h8Cr.InitiatesMovementCombat = false; h8Cr.DiceMode = MonsterDiceMode.ImmovableZero;
            var h8Jelly = MakeMonster(8003, 1022, -1, 10, cdKnown: true, cdRem: 0); h8Jelly.ActionOrderRank = 2;
            h8Jelly.IsNormalAggressive = false; h8Jelly.InitiatesMovementCombat = false; h8Jelly.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH8 = LandingThreatPredictor.EvaluateCandidate(
                g257, new[] { h8Cr, h8Jelly }, new[] { h8Actor, h8Tm }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(5, resH8.TotalDirectDamageMax);
            Assert.True(resH8.DirectDamageLethalRisk);

            // H7: Line 0..2; 8-HP actor on 1 (Born 1), 8-HP Nancy teammate on 2 (both Nancy buffs);
            // ready Crane -> Loudmouth -> Pirate from 0. Concrete Borns 0..2 AND hidden Born -1 all give exact 8 & certain KO!
            var line3 = BuildLineBoard(3);
            var h7Actor = MakePlayer(1, slot: 0, landId: 1, hp: 8, maxHp: 10); h7Actor.BornLandId = 1;
            var h7Cr = MakeMonster(8004, 1045, 0, 10, cdKnown: true, cdRem: 0); h7Cr.ActionOrderRank = 1;
            h7Cr.IsNormalAggressive = false; h7Cr.InitiatesMovementCombat = false; h7Cr.DiceMode = MonsterDiceMode.ImmovableZero;
            var h7Lm = MakeMonster(8005, 1031, 0, 10, cdKnown: true, cdRem: 0); h7Lm.ActionOrderRank = 2;
            h7Lm.IsNormalAggressive = false; h7Lm.InitiatesMovementCombat = false; h7Lm.DiceMode = MonsterDiceMode.ImmovableZero;
            var h7Pir = MakeMonster(8006, 1004, 0, 10, cdKnown: true, cdRem: 0); h7Pir.ActionOrderRank = 3;
            h7Pir.IsNormalAggressive = false; h7Pir.InitiatesMovementCombat = false; h7Pir.DiceMode = MonsterDiceMode.ImmovableZero;
            foreach (int tmBorn in new[] { 0, 1, 2, -1 })
            {
                var h7Tm = MakePlayer(2, slot: 1, landId: 2, hp: 8, maxHp: 10);
                h7Tm.BornLandId = tmBorn; h7Tm.HasNancyFirewallBuff = true; h7Tm.HasNancyPvePassiveBuff = true;
                var resH7 = LandingThreatPredictor.EvaluateCandidate(
                    line3, new[] { h7Cr, h7Lm, h7Pir }, new[] { h7Actor, h7Tm }, 1, candidateLandId: 1,
                    context: new LandingEvaluationContext { Difficulty = 2 });
                Assert.Equal(8, resH7.TotalDirectDamageMin);
                Assert.Equal(8, resH7.TotalDirectDamageMax);
                Assert.True(resH7.DirectDamageLethalCertain);
            }

            // H2: Line 0..7; 6-HP Hero 306 actor on 0, 6-HP teammate with Partner 306 reduction buff.
            // Ready Loudmouth -> Pirate from 0 gives exact 2 dmg & NO lethal risk across concrete tiles 0..7 AND hidden tile -1!
            var line8 = BuildLineBoard(8);
            var h2Actor = MakePlayer(1, slot: 0, landId: 0, hp: 6, maxHp: 10); h2Actor.HeroId = 306;
            var h2Lm = MakeMonster(8007, 1031, 0, 10, cdKnown: true, cdRem: 0); h2Lm.ActionOrderRank = 1;
            h2Lm.IsNormalAggressive = false; h2Lm.InitiatesMovementCombat = false; h2Lm.DiceMode = MonsterDiceMode.ImmovableZero;
            var h2Pir = MakeMonster(8008, 1004, 0, 10, cdKnown: true, cdRem: 0); h2Pir.ActionOrderRank = 2;
            h2Pir.IsNormalAggressive = false; h2Pir.InitiatesMovementCombat = false; h2Pir.DiceMode = MonsterDiceMode.ImmovableZero;
            foreach (int tmTile in new[] { 0, 1, 2, 3, 4, 5, 6, 7, -1 })
            {
                var h2Tm = MakePlayer(2, slot: 1, landId: tmTile, hp: 6, maxHp: 10); h2Tm.HasPartner306ReduceBuff = true;
                var resH2 = LandingThreatPredictor.EvaluateCandidate(
                    line8, new[] { h2Lm, h2Pir }, new[] { h2Actor, h2Tm }, 1, candidateLandId: 0);
                Assert.Equal(2, resH2.TotalDirectDamageMin);
                Assert.Equal(2, resH2.TotalDirectDamageMax);
                Assert.False(resH2.DirectDamageLethalRisk);
            }

            // H1: Line 0..19; 6-HP actor on 1 (Born 17) + 10-HP teammate on 16 (Born 5);
            // unknown-CD Crane on 0 -> ready Loudmouth on 17 -> unknown-CD Crane on 17 -> guard on 15 (From 14) -> 0 attack & empty conditional threats!
            var line20 = BuildLineBoard(20);
            var h1Actor = MakePlayer(1, slot: 0, landId: 1, hp: 6, maxHp: 10); h1Actor.BornLandId = 17;
            var h1Tm = MakePlayer(2, slot: 1, landId: 16, hp: 10, maxHp: 10); h1Tm.BornLandId = 5;
            var h1Cr1 = MakeMonster(8009, 1045, 0, 10, cdKnown: false, cdRem: 0); h1Cr1.ActionOrderRank = 1;
            h1Cr1.IsNormalAggressive = false; h1Cr1.InitiatesMovementCombat = false; h1Cr1.DiceMode = MonsterDiceMode.ImmovableZero;
            var h1Lm = MakeMonster(8010, 1031, 17, 10, cdKnown: true, cdRem: 0); h1Lm.ActionOrderRank = 2;
            h1Lm.IsNormalAggressive = false; h1Lm.InitiatesMovementCombat = false; h1Lm.DiceMode = MonsterDiceMode.ImmovableZero;
            var h1Cr2 = MakeMonster(8011, 1045, 17, 10, cdKnown: false, cdRem: 0); h1Cr2.ActionOrderRank = 3;
            h1Cr2.IsNormalAggressive = false; h1Cr2.InitiatesMovementCombat = false; h1Cr2.DiceMode = MonsterDiceMode.ImmovableZero;
            var h1Guard = MakeMonster(8012, 1002, 15, 10); h1Guard.FromLandId = 14; h1Guard.ActionOrderRank = 4;
            var resH1 = LandingThreatPredictor.EvaluateCandidate(
                line20, new[] { h1Cr1, h1Lm, h1Cr2, h1Guard }, new[] { h1Actor, h1Tm }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0.0, resH1.AnyAttackProbability, 6);
            Assert.Empty(resH1.ConditionalThreats);
        }

        [Fact]
        public void V13_R1_Recheck9_PredictorInvariants()
        {
            // H3: 0->1->2->3->4->5->3; 4-HP actor at 0, 7-HP skill-only hidden teammate; unplaced Piñata + Pirate -> max 4 & lethal risk!
            var g6 = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 2 }),
                new LandNodeSnapshot(2, new[] { 3 }),
                new LandNodeSnapshot(3, new[] { 4 }),
                new LandNodeSnapshot(4, new[] { 5 }),
                new LandNodeSnapshot(5, new[] { 3 })
            });
            var h3a = MakePlayer(1, slot: 0, landId: 0, hp: 4, maxHp: 10);
            var h3tm = MakePlayer(2, slot: 1, landId: -1, hp: 7, maxHp: 10);
            h3tm.IsTargetable = false; h3tm.CanBeAttacked = false; h3tm.IsSkillTargetable = true;
            var h3Pin = MakeMonster(9001, 1040, -1, 10, cdKnown: true, cdRem: 0); h3Pin.ActionOrderRank = 1;
            h3Pin.IsNormalAggressive = false; h3Pin.InitiatesMovementCombat = false; h3Pin.DiceMode = MonsterDiceMode.ImmovableZero;
            var h3Pir = MakeMonster(9002, 1004, 0, 10, cdKnown: true, cdRem: 0); h3Pir.ActionOrderRank = 2;
            h3Pir.IsNormalAggressive = false; h3Pir.InitiatesMovementCombat = false; h3Pir.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH3 = LandingThreatPredictor.EvaluateCandidate(g6, new[] { h3Pin, h3Pir }, new[] { h3a, h3tm }, 1, candidateLandId: 0);
            Assert.Equal(4, resH3.TotalDirectDamageMax);
            Assert.True(resH3.DirectDamageLethalRisk);

            // H8a: 1,025-node sparse board (0->8, nonzero->0, 1->2->3->4->5->6->7) -> hidden Born still reports max 5 & lethal risk!
            var n1025 = new LandNodeSnapshot[1025];
            n1025[0] = new LandNodeSnapshot(0, new[] { 8 });
            for (int i = 1; i < 1025; i++)
                n1025[i] = (i >= 1 && i <= 6) ? new LandNodeSnapshot(i, new[] { 0, i + 1 }) : new LandNodeSnapshot(i, new[] { 0 });
            var g1025 = new BoardGraph(n1025);
            var h8a = MakePlayer(1, slot: 0, landId: 0, hp: 4, maxHp: 10); h8a.BornLandId = -1;
            var h8t = MakePlayer(2, slot: 1, landId: 0, hp: 10, maxHp: 10); h8t.BornLandId = 0;
            var h8Cr = MakeMonster(9003, 1045, 0, 10, cdKnown: true, cdRem: 0); h8Cr.ActionOrderRank = 1;
            h8Cr.IsNormalAggressive = false; h8Cr.InitiatesMovementCombat = false; h8Cr.DiceMode = MonsterDiceMode.ImmovableZero;
            var h8J = MakeMonster(9004, 1022, -1, 10, cdKnown: true, cdRem: 0); h8J.ActionOrderRank = 2;
            h8J.IsNormalAggressive = false; h8J.InitiatesMovementCombat = false; h8J.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH8a = LandingThreatPredictor.EvaluateCandidate(g1025, new[] { h8Cr, h8J }, new[] { h8a, h8t }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(5, resH8a.TotalDirectDamageMax);
            Assert.True(resH8a.DirectDamageLethalRisk);

            // H8b: 257-node 2-teammate board: 0->8, nonzero->0, 10..15->{1,3}, 20..25->{2,3}, 30..35->4 -> hidden Born reports max 5 & lethal risk!
            var n257b = new LandNodeSnapshot[257];
            n257b[0] = new LandNodeSnapshot(0, new[] { 8 });
            for (int i = 1; i < 257; i++)
            {
                if (i >= 10 && i <= 14) n257b[i] = new LandNodeSnapshot(i, new[] { 0, i + 1 });
                else if (i == 15) n257b[i] = new LandNodeSnapshot(i, new[] { 0, 1, 3 });
                else if (i >= 20 && i <= 24) n257b[i] = new LandNodeSnapshot(i, new[] { 0, i + 1 });
                else if (i == 25) n257b[i] = new LandNodeSnapshot(i, new[] { 0, 2, 3 });
                else if (i >= 30 && i <= 34) n257b[i] = new LandNodeSnapshot(i, new[] { 0, i + 1 });
                else if (i == 35) n257b[i] = new LandNodeSnapshot(i, new[] { 0, 4 });
                else n257b[i] = new LandNodeSnapshot(i, new[] { 0 });
            }
            var g257b = new BoardGraph(n257b);
            var h8t1 = MakePlayer(2, slot: 1, landId: 1, hp: 10, maxHp: 10); h8t1.BornLandId = 1;
            var h8t2 = MakePlayer(3, slot: 2, landId: 2, hp: 10, maxHp: 10); h8t2.BornLandId = 2;
            var resH8b = LandingThreatPredictor.EvaluateCandidate(g257b, new[] { h8Cr, h8J }, new[] { h8a, h8t1, h8t2 }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(5, resH8b.TotalDirectDamageMax);
            Assert.True(resH8b.DirectDamageLethalRisk);

            // H7a: Line 0..2; Bear at 0, 2-HP actor at 1, hidden teammate -> Bear MUST NOT report certain KO (0..2)!
            var line3 = BuildLineBoard(3);
            var h7a = MakePlayer(1, slot: 0, landId: 1, hp: 2, maxHp: 10);
            var h7tm = MakePlayer(2, slot: 1, landId: -1, hp: 10, maxHp: 10);
            var h7Bear = MakeMonster(9005, 1073, 0, 10, cdKnown: true, cdRem: 0);
            h7Bear.IsNormalAggressive = false; h7Bear.InitiatesMovementCombat = false; h7Bear.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH7a = LandingThreatPredictor.EvaluateCandidate(line3, new[] { h7Bear }, new[] { h7a, h7tm }, 1, candidateLandId: 1);
            Assert.Equal(0, resH7a.TotalDirectDamageMin);
            Assert.Equal(2, resH7a.TotalDirectDamageMax);
            Assert.False(resH7a.DirectDamageLethalCertain);

            // H7b: Line 0..2; unplaced Pirate against 4-HP Nancy actor at 1 (both Nancy buffs) -> exact 4 damage!
            var h7Nancy = MakePlayer(1, slot: 0, landId: 1, hp: 4, maxHp: 10);
            h7Nancy.HasNancyFirewallBuff = true; h7Nancy.HasNancyPvePassiveBuff = true;
            var h7UnpPir = MakeMonster(9006, 1004, -1, 10, cdKnown: true, cdRem: 0);
            h7UnpPir.IsNormalAggressive = false; h7UnpPir.InitiatesMovementCombat = false; h7UnpPir.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH7b = LandingThreatPredictor.EvaluateCandidate(line3, new[] { h7UnpPir }, new[] { h7Nancy }, 1, candidateLandId: 1);
            Assert.Equal(4, resH7b.TotalDirectDamageMin);
            Assert.Equal(4, resH7b.TotalDirectDamageMax);
            Assert.True(resH7b.DirectDamageLethalCertain);

            // H2: Line 0..7; 4-HP Hero 306 actor at 0, Piñata at 0 walking 1..4 -> Pirate; hidden 6-HP skill-only teammate with Partner 306 -> exact 0 actor dmg!
            var line8 = BuildLineBoard(8);
            var h2a = MakePlayer(1, slot: 0, landId: 0, hp: 4, maxHp: 10); h2a.HeroId = 306;
            var h2tm = MakePlayer(2, slot: 1, landId: -1, hp: 6, maxHp: 10);
            h2tm.IsTargetable = false; h2tm.CanBeAttacked = false; h2tm.IsSkillTargetable = true; h2tm.HasPartner306ReduceBuff = true;
            var h2Pin = MakeMonster(9007, 1040, 0, 10, cdKnown: true, cdRem: 0); h2Pin.ActionOrderRank = 1;
            h2Pin.IsNormalAggressive = false; h2Pin.InitiatesMovementCombat = false; h2Pin.DiceMode = MonsterDiceMode.FixedFourIgnoreModifiers;
            var h2Pir = MakeMonster(9008, 1004, 0, 10, cdKnown: true, cdRem: 0); h2Pir.ActionOrderRank = 2;
            h2Pir.IsNormalAggressive = false; h2Pir.InitiatesMovementCombat = false; h2Pir.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH2 = LandingThreatPredictor.EvaluateCandidate(line8, new[] { h2Pin, h2Pir }, new[] { h2a, h2tm }, 1, candidateLandId: 0);
            Assert.Equal(0, resH2.TotalDirectDamageMax);
            Assert.False(resH2.DirectDamageLethalRisk);

            // H1: Same #8 fixture with second Crane KNOWN READY -> 0 guard attack & empty conditional threats!
            var line20 = BuildLineBoard(20);
            var h1a = MakePlayer(1, slot: 0, landId: 1, hp: 6, maxHp: 10); h1a.BornLandId = 17;
            var h1t = MakePlayer(2, slot: 1, landId: 16, hp: 10, maxHp: 10); h1t.BornLandId = 5;
            var h1Cr1 = MakeMonster(9009, 1045, 0, 10, cdKnown: false, cdRem: 0); h1Cr1.ActionOrderRank = 1;
            h1Cr1.IsNormalAggressive = false; h1Cr1.InitiatesMovementCombat = false; h1Cr1.DiceMode = MonsterDiceMode.ImmovableZero;
            var h1Lm = MakeMonster(9010, 1031, 17, 10, cdKnown: true, cdRem: 0); h1Lm.ActionOrderRank = 2;
            h1Lm.IsNormalAggressive = false; h1Lm.InitiatesMovementCombat = false; h1Lm.DiceMode = MonsterDiceMode.ImmovableZero;
            var h1Cr2 = MakeMonster(9011, 1045, 17, 10, cdKnown: true, cdRem: 0); h1Cr2.ActionOrderRank = 3;
            h1Cr2.IsNormalAggressive = false; h1Cr2.InitiatesMovementCombat = false; h1Cr2.DiceMode = MonsterDiceMode.ImmovableZero;
            var h1Guard = MakeMonster(9012, 1002, 15, 10); h1Guard.FromLandId = 14; h1Guard.ActionOrderRank = 4;
            var resH1 = LandingThreatPredictor.EvaluateCandidate(
                line20, new[] { h1Cr1, h1Lm, h1Cr2, h1Guard }, new[] { h1a, h1t }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0.0, resH1.AnyAttackProbability, 6);
            Assert.Empty(resH1.ConditionalThreats);
        }

        [Fact]
        public void V13_R2_BatchA_PredictorInvariants()
        {
            // R2-H1: 26-tile board (0..25), 0->1, 24->25, others->0; 2-HP actor on 25, hidden teammate, unplaced Piñata -> max >= 2 & lethal risk!
            var n26 = new LandNodeSnapshot[26];
            n26[0] = new LandNodeSnapshot(0, new[] { 1 });
            n26[24] = new LandNodeSnapshot(24, new[] { 25 });
            for (int i = 1; i < 26; i++)
            {
                if (i == 24) continue;
                n26[i] = new LandNodeSnapshot(i, new[] { 0 });
            }
            var g26 = new BoardGraph(n26);
            var r2h1a = MakePlayer(1, slot: 0, landId: 25, hp: 2, maxHp: 10);
            var r2h1tm = MakePlayer(2, slot: 1, landId: -1, hp: 10, maxHp: 10);
            var r2h1Pin = MakeMonster(9101, 1040, -1, 10, cdKnown: true, cdRem: 0);
            r2h1Pin.IsNormalAggressive = false; r2h1Pin.InitiatesMovementCombat = false; r2h1Pin.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH1 = LandingThreatPredictor.EvaluateCandidate(g26, new[] { r2h1Pin }, new[] { r2h1a, r2h1tm }, 1, candidateLandId: 25);
            Assert.True(resH1.TotalDirectDamageMax >= 2);
            Assert.True(resH1.DirectDamageLethalRisk);
            Assert.NotEmpty(resH1.DirectDamageEntries);

            // R2-H1 overflow control: 30-node star where 29 origins point to actor at 29 (>24 budget!) -> STILL >= 2 & lethal risk!
            var n30 = new LandNodeSnapshot[30];
            for (int i = 0; i < 29; i++) n30[i] = new LandNodeSnapshot(i, new[] { 29 });
            n30[29] = new LandNodeSnapshot(29, new[] { 0 });
            var g30 = new BoardGraph(n30);
            var r2h1a30 = MakePlayer(1, slot: 0, landId: 29, hp: 2, maxHp: 10);
            var resH1Star = LandingThreatPredictor.EvaluateCandidate(g30, new[] { r2h1Pin }, new[] { r2h1a30 }, 1, candidateLandId: 29);
            Assert.True(resH1Star.TotalDirectDamageMax >= 2);
            Assert.True(resH1Star.DirectDamageLethalRisk);

            // Real-map-scale (65 nodes <= 256 direct enumeration) shielded 3-HP & 9-HP True Culprit Crane + unplaced Jelly
            // (synthetic > 256-node budget-overflow R2-H2/M7 redesign is deferred to Round 3; real game maps are 42-65 nodes).
            var n65 = new LandNodeSnapshot[65];
            var out0 = new int[10];
            for (int i = 0; i < 10; i++) out0[i] = i + 1;
            n65[0] = new LandNodeSnapshot(0, out0);
            for (int i = 1; i < 65; i++)
                n65[i] = (i >= 58 && i <= 63) ? new LandNodeSnapshot(i, new[] { 0, i + 1 }) : new LandNodeSnapshot(i, new[] { 0 });
            var g65 = new BoardGraph(n65);
            var h2Tm = MakePlayer(2, slot: 1, landId: 0, hp: 10, maxHp: 10); h2Tm.BornLandId = 0;
            var h2Cr = MakeMonster(9102, 1045, 0, 10, cdKnown: true, cdRem: 0); h2Cr.ActionOrderRank = 1;
            h2Cr.IsNormalAggressive = false; h2Cr.InitiatesMovementCombat = false; h2Cr.DiceMode = MonsterDiceMode.ImmovableZero;
            var h2J = MakeMonster(9103, 1022, -1, 10, cdKnown: true, cdRem: 0); h2J.ActionOrderRank = 2;
            h2J.IsNormalAggressive = false; h2J.InitiatesMovementCombat = false; h2J.DiceMode = MonsterDiceMode.ImmovableZero;

            var h2aShield = MakePlayer(1, slot: 0, landId: 0, hp: 3, maxHp: 10); h2aShield.BornLandId = -1; h2aShield.HasSkillDamageInvuln = true;
            var resH2a = LandingThreatPredictor.EvaluateCandidate(g65, new[] { h2Cr, h2J }, new[] { h2aShield, h2Tm }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resH2a.TotalDirectDamageMax >= 3);
            Assert.True(resH2a.DirectDamageLethalRisk);

            var h2aTc = MakePlayer(1, slot: 0, landId: 0, hp: 9, maxHp: 10); h2aTc.BornLandId = -1; h2aTc.HasTrueCulpritMark = true;
            var resH2b = LandingThreatPredictor.EvaluateCandidate(g65, new[] { h2Cr, h2J }, new[] { h2aTc, h2Tm }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resH2b.TotalDirectDamageMax >= 9);
            Assert.True(resH2b.DirectDamageLethalRisk);

            // R2-H3: 257-node mixed teammate Born/current placement ({2,3}) -> shielded 3-HP Partner-306 actor reports max 3 & lethal risk!
            var n257 = new LandNodeSnapshot[257];
            n257[0] = new LandNodeSnapshot(0, new[] { 1 });
            for (int i = 1; i < 257; i++)
            {
                if (i == 3) n257[i] = new LandNodeSnapshot(i, new[] { 0, 4 });
                else if (i >= 10 && i <= 14) n257[i] = new LandNodeSnapshot(i, new[] { 0, i + 1 });
                else if (i == 15) n257[i] = new LandNodeSnapshot(i, new[] { 0, 2, 5, 6 });
                else if (i >= 20 && i <= 24) n257[i] = new LandNodeSnapshot(i, new[] { 0, i + 1 });
                else if (i == 25) n257[i] = new LandNodeSnapshot(i, new[] { 0, 3, 5, 6 });
                else if (i >= 30 && i <= 34) n257[i] = new LandNodeSnapshot(i, new[] { 0, i + 1 });
                else if (i == 35) n257[i] = new LandNodeSnapshot(i, new[] { 0, 4, 6 });
                else n257[i] = new LandNodeSnapshot(i, new[] { 0 });
            }
            var g257 = new BoardGraph(n257);
            var h3a = MakePlayer(1, slot: 0, landId: 0, hp: 3, maxHp: 10); h3a.BornLandId = -1;
            h3a.HasSkillDamageInvuln = true; h3a.HasPartner306ReduceBuff = true;
            var h3t1 = MakePlayer(2, slot: 1, landId: 1, hp: 10, maxHp: 10); h3t1.BornLandId = 2;
            var h3t2 = MakePlayer(3, slot: 2, landId: 3, hp: 10, maxHp: 10); h3t2.BornLandId = 4; h3t2.HeroId = 306;
            var resH3 = LandingThreatPredictor.EvaluateCandidate(g257, new[] { h2Cr, h2J }, new[] { h3a, h3t1, h3t2 }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(3, resH3.TotalDirectDamageMax);
            Assert.True(resH3.DirectDamageLethalRisk);

            // R2-H4: Bear + 2-HP seat-0 actor both on tile 0, hidden seat-1 teammate -> exact 2-2 & certain KO!
            var line3 = BuildLineBoard(3);
            var h4a = MakePlayer(1, slot: 0, landId: 0, hp: 2, maxHp: 10);
            var h4tm = MakePlayer(2, slot: 1, landId: -1, hp: 10, maxHp: 10);
            var h4Bear = MakeMonster(9104, 1073, 0, 10, cdKnown: true, cdRem: 0);
            h4Bear.IsNormalAggressive = false; h4Bear.InitiatesMovementCombat = false; h4Bear.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH4 = LandingThreatPredictor.EvaluateCandidate(line3, new[] { h4Bear }, new[] { h4a, h4tm }, 1, candidateLandId: 0);
            Assert.Equal(2, resH4.TotalDirectDamageMin);
            Assert.Equal(2, resH4.TotalDirectDamageMax);
            Assert.True(resH4.DirectDamageLethalCertain);

            // R2-H7 (Sandbox): VirtualPlayerSandbox.ApplyOverrides preserves v1.3 Remold mark & Chaos certain KO!
            var sandbox = new VirtualPlayerSandbox();
            var h7a = MakePlayer(1, slot: 0, landId: 0, hp: 2, maxHp: 10);
            h7a.HasRemoldMark = true; h7a.HasModityNum = true;
            var clonedList = sandbox.ApplyOverrides(new[] { h7a }, line3);
            Assert.Single(clonedList);
            Assert.True(clonedList[0].HasRemoldMark);
            Assert.True(clonedList[0].HasModityNum);
            var h7Chaos = MakeMonster(9105, 1039, 2, 10, cdKnown: true, cdRem: 0);
            h7Chaos.IsNormalAggressive = false; h7Chaos.InitiatesMovementCombat = false; h7Chaos.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH7 = LandingThreatPredictor.EvaluateCandidate(line3, new[] { h7Chaos }, clonedList, 1, candidateLandId: 0);
            Assert.Equal(2, resH7.TotalDirectDamageMin);
            Assert.Equal(2, resH7.TotalDirectDamageMax);
            Assert.True(resH7.DirectDamageLethalCertain);

            // R2-M6: GetFeasibleCraneDamageBounds with 2 Berserk stacks + True Culprit returns 6-6 & max 6!
            var m6p = MakePlayer(1, slot: 0, landId: 0, hp: 10, maxHp: 10);
            m6p.HasCompleteBuffInventory = true; m6p.HasSkillDamageVuln = true; m6p.SkillDamageVulnStacks = 2; m6p.HasTrueCulpritMark = true;
            MonsterDiceModel.GetFeasibleCraneDamageBounds(m6p, out int m6Min, out int m6Max);
            Assert.Equal(6, m6Min);
            Assert.Equal(6, m6Max);
            Assert.Equal(6, MonsterDiceModel.GetMaxFeasibleCraneDamagePerStrike(m6p));

            // R2-M7: Unknown Born preserves CraneTeleportLethalCertain=true when all destinations guarantee KO!
            var m7a = MakePlayer(1, slot: 0, landId: 0, hp: 2, maxHp: 10); m7a.BornLandId = -1;
            var resM7 = LandingThreatPredictor.EvaluateCandidate(line3, new[] { h2Cr }, new[] { m7a }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resM7.CraneTeleportLethalCertain);
            Assert.True(resM7.DirectDamageLethalCertain);

            // R2-M8: Unknown Born keeps two MonsterId=0 guards (ranks 2 & 3) distinct!
            var m8a = MakePlayer(1, slot: 0, landId: 1, hp: 10, maxHp: 10); m8a.BornLandId = -1;
            var m8G1 = MakeMonster(0, 1002, 0, 10); m8G1.ActionOrderRank = 2;
            var m8G2 = MakeMonster(0, 1002, 0, 10); m8G2.ActionOrderRank = 3;
            var resM8 = LandingThreatPredictor.EvaluateCandidate(line3, new[] { h2Cr, m8G1, m8G2 }, new[] { m8a }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(2, resM8.Entries.Count);

            // R2-L1: Difficulty 2 Gawu with complete buff inventory lacking 10711301 emits SkillId = 107111!
            var l1a = MakePlayer(1, slot: 0, landId: 1, hp: 10, maxHp: 10); l1a.HasGawuAttentionMark = true;
            var l1Gawu = MakeMonster(9106, 1071, 0, 100, cdKnown: true, cdRem: 0);
            l1Gawu.HasCompleteBuffInventory = true; l1Gawu.Has1071HighDiffPassive = false;
            l1Gawu.IsNormalAggressive = false; l1Gawu.InitiatesMovementCombat = false; l1Gawu.DiceMode = MonsterDiceMode.ImmovableZero;
            var resL1 = LandingThreatPredictor.EvaluateCandidate(line3, new[] { l1Gawu }, new[] { l1a }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Single(resL1.DirectDamageEntries);
            Assert.Equal(MonsterDiceModel.SkillIdGawuLowDiff_107111, resL1.DirectDamageEntries[0].SkillId);
        }

        [Fact]
        public void V13_R2_Recheck1_PredictorBlockers()
        {
            // R2-H1a: Sink board 0..23 -> 24, actor on 24 -> hidden Piñata MUST preserve 0-dmg miss (0..2, uncertain, minProb=0)!
            var sinkNodes = new LandNodeSnapshot[25];
            for (int i = 0; i < 24; i++) sinkNodes[i] = new LandNodeSnapshot(i, new[] { 24 });
            sinkNodes[24] = new LandNodeSnapshot(24, Array.Empty<int>());
            var sinkBoard = new BoardGraph(sinkNodes);
            var pSink = MakePlayer(1, slot: 0, landId: 24, hp: 2, maxHp: 10);
            var hidPin = MakeMonster(9201, 1040, -1, 10);
            hidPin.IsNormalAggressive = false; hidPin.InitiatesMovementCombat = false; hidPin.DiceMode = MonsterDiceMode.FixedFourIgnoreModifiers;
            var resH1a = LandingThreatPredictor.EvaluateCandidate(sinkBoard, new[] { hidPin }, new[] { pSink }, 1, candidateLandId: 24);
            Assert.Equal(0, resH1a.TotalDirectDamageMin);
            Assert.Equal(2, resH1a.TotalDirectDamageMax);
            Assert.False(resH1a.DirectDamageLethalCertain);
            Assert.True(resH1a.DirectDamageLethalRisk);
            Assert.Single(resH1a.DirectDamageEntries);
            Assert.Equal(0.0, resH1a.DirectDamageEntries[0].HitProbabilityMin, 6);

            // R2-H1b: 0..23 -> {24,25}, 24 <-> 27, 25 -> 26; actor on 26, tm on 24 -> hidden Piñata max hit prob MUST be 100%!
            var forkNodes = new LandNodeSnapshot[28];
            for (int i = 0; i < 24; i++) forkNodes[i] = new LandNodeSnapshot(i, new[] { 24, 25 });
            forkNodes[24] = new LandNodeSnapshot(24, new[] { 27 });
            forkNodes[27] = new LandNodeSnapshot(27, new[] { 24 });
            forkNodes[25] = new LandNodeSnapshot(25, new[] { 26 });
            forkNodes[26] = new LandNodeSnapshot(26, Array.Empty<int>());
            var forkBoard = new BoardGraph(forkNodes);
            var pForkA = MakePlayer(1, slot: 0, landId: 26, hp: 10, maxHp: 10);
            var pForkTm = MakePlayer(2, slot: 1, landId: 24, hp: 10, maxHp: 10);
            var resH1b = LandingThreatPredictor.EvaluateCandidate(forkBoard, new[] { hidPin }, new[] { pForkA, pForkTm }, 1, candidateLandId: 26);
            Assert.Single(resH1b.DirectDamageEntries);
            Assert.Equal(1.0, resH1b.DirectDamageEntries[0].HitProbabilityMax, 6);

            // Exact non-overflow signature partition (1,025-node line board, budgetExceeded == false):
            var line1025 = BuildLineBoard(1025);
            var cr1025 = MakeMonster(9202, 1045, 0, 100, cdKnown: true, cdRem: 0);
            cr1025.ActionOrderRank = 1; cr1025.IsNormalAggressive = false; cr1025.InitiatesMovementCombat = false; cr1025.DiceMode = MonsterDiceMode.ImmovableZero;
            var jUnplaced = MakeMonster(9203, 1022, -1, 50, cdKnown: true, cdRem: 0);
            jUnplaced.ActionOrderRank = 2; jUnplaced.IsNormalAggressive = false; jUnplaced.InitiatesMovementCombat = false; jUnplaced.DiceMode = MonsterDiceMode.ImmovableZero;

            // R2-H2a (non-overflow): Shielded 5/10 HP actor with Whetstone landing on Gourd Drink (+2 -> 7/10 HP, Whetstone off!) -> max damage 3 + Jelly entry listed!
            var pGourd = MakePlayer(1, slot: 0, landId: 0, hp: 5, maxHp: 10);
            pGourd.BornLandId = -1; pGourd.HasSkillDamageInvuln = true; pGourd.HasWhetstoneBuff = true;
            var tileStopsGourd = new Dictionary<int, TileStopFlags> { [0] = TileStopFlags.ForcedGourdDrink };
            var resH2a = LandingThreatPredictor.EvaluateCandidate(line1025, new[] { cr1025, jUnplaced }, new[] { pGourd }, 1,
                candidateLandId: 0,
                context: new LandingEvaluationContext
                {
                    Difficulty = 2,
                    TileStops = tileStopsGourd,
                    CandidateSpecs = new[] { new LandingCandidateSpec(0, LandingCandidateKind.ForcedGourdDrink) }
                });
            Assert.Equal(3, resH2a.TotalDirectDamageMax);
            Assert.Contains(resH2a.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022 && e.MaxDamage == 3);

            // R2-H2b (non-overflow): Shielded 3-HP actor on ordinary tile -> total reaches 3 AND lists Jelly Mage source entry!
            var pShield3 = MakePlayer(1, slot: 0, landId: 0, hp: 3, maxHp: 10);
            pShield3.BornLandId = -1; pShield3.HasSkillDamageInvuln = true;
            var resH2b = LandingThreatPredictor.EvaluateCandidate(line1025, new[] { cr1025, jUnplaced }, new[] { pShield3 }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(3, resH2b.TotalDirectDamageMax);
            Assert.True(resH2b.DirectDamageLethalRisk);
            Assert.Contains(resH2b.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022 && e.MaxDamage == 3);

            // R2-M7 (non-overflow): Unshielded 2-HP actor killed by Crane before unplaced Jelly -> BOTH KO certainty flags true, 2-2, NO Jelly!
            var p2Unshield = MakePlayer(1, slot: 0, landId: 0, hp: 2, maxHp: 10); p2Unshield.BornLandId = -1;
            var resM7 = LandingThreatPredictor.EvaluateCandidate(line1025, new[] { cr1025, jUnplaced }, new[] { p2Unshield }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resM7.DirectDamageLethalCertain);
            Assert.True(resM7.CraneTeleportLethalCertain);
            Assert.Equal(2, resM7.TotalDirectDamageMin);
            Assert.Equal(2, resM7.TotalDirectDamageMax);
            Assert.DoesNotContain(resM7.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022);

            // Turn order [ready Crane -> unplaced Jelly -> Crane on CD 3] on exact non-overflow partition -> 2-2, NO Jelly!
            var crCd3 = MakeMonster(9205, 1045, 0, 10, cdKnown: true, cdRem: 3);
            crCd3.ActionOrderRank = 3; crCd3.IsNormalAggressive = false; crCd3.InitiatesMovementCombat = false; crCd3.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH2Cd3 = LandingThreatPredictor.EvaluateCandidate(line1025, new[] { cr1025, jUnplaced, crCd3 }, new[] { p2Unshield }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resH2Cd3.DirectDamageLethalCertain);
            Assert.True(resH2Cd3.CraneTeleportLethalCertain);
            Assert.Equal(2, resH2Cd3.TotalDirectDamageMin);
            Assert.Equal(2, resH2Cd3.TotalDirectDamageMax);
            Assert.DoesNotContain(resH2Cd3.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022);

            // R2-M7 (non-overflow): 1-HP actor with Nancy Firewall -> minimum Crane strike is 1 >= 1 HP -> BOTH KO certainty flags true!
            var p1Nancy = MakePlayer(1, slot: 0, landId: 0, hp: 1, maxHp: 10);
            p1Nancy.BornLandId = -1; p1Nancy.HasNancyFirewallBuff = true;
            var resM7Nancy = LandingThreatPredictor.EvaluateCandidate(line1025, new[] { cr1025, jUnplaced }, new[] { p1Nancy }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resM7Nancy.DirectDamageLethalCertain);
            Assert.True(resM7Nancy.CraneTeleportLethalCertain);
            var resM7NancyCd3 = LandingThreatPredictor.EvaluateCandidate(line1025, new[] { cr1025, jUnplaced, crCd3 }, new[] { p1Nancy }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resM7NancyCd3.DirectDamageLethalCertain);
            Assert.True(resM7NancyCd3.CraneTeleportLethalCertain);
            Assert.Equal(1, resM7NancyCd3.TotalDirectDamageMin);
            Assert.Equal(2, resM7NancyCd3.TotalDirectDamageMax);
            Assert.DoesNotContain(resM7NancyCd3.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022);

            // R2-H1 (Recheck #2a): No-U-turn dead-end 0..23 -> 24, 24 <-> 25, actor on 24 -> hidden Piñata MUST preserve 0-dmg miss (0..4, minProb=0)!
            var uturnNodes = new LandNodeSnapshot[26];
            for (int i = 0; i < 24; i++) uturnNodes[i] = new LandNodeSnapshot(i, new[] { 24 });
            uturnNodes[24] = new LandNodeSnapshot(24, new[] { 25 });
            uturnNodes[25] = new LandNodeSnapshot(25, new[] { 24 });
            var uturnBoard = new BoardGraph(uturnNodes);
            var resH1Uturn = LandingThreatPredictor.EvaluateCandidate(uturnBoard, new[] { hidPin }, new[] { pSink }, 1, candidateLandId: 24);
            Assert.Equal(0, resH1Uturn.TotalDirectDamageMin);
            Assert.Equal(0.0, resH1Uturn.DirectDamageEntries[0].HitProbabilityMin, 6);

            // R2-H1 (Recheck #2b): 3-cycle 0..23 -> 24, 24 -> 25 -> 26 -> 24, actor on 24 -> hidden Piñata MUST include single-pass 2 dmg (2..4, NOT 4..4)!
            var cycNodes = new LandNodeSnapshot[27];
            for (int i = 0; i < 24; i++) cycNodes[i] = new LandNodeSnapshot(i, new[] { 24 });
            cycNodes[24] = new LandNodeSnapshot(24, new[] { 25 });
            cycNodes[25] = new LandNodeSnapshot(25, new[] { 26 });
            cycNodes[26] = new LandNodeSnapshot(26, new[] { 24 });
            var cycBoard = new BoardGraph(cycNodes);
            var pCyc = MakePlayer(1, slot: 0, landId: 24, hp: 10, maxHp: 10);
            var resH1Cyc = LandingThreatPredictor.EvaluateCandidate(cycBoard, new[] { hidPin }, new[] { pCyc }, 1, candidateLandId: 24);
            Assert.Equal(2, resH1Cyc.TotalDirectDamageMin);
            Assert.Equal(4, resH1Cyc.TotalDirectDamageMax);

            // R2-M8: Two MonsterId=0 same-name, same-rank guards on disjoint patrols 1<->2 and 3<->4 with Born tiles {2, 4}:
            // MUST remain 2 separate entries each with 0% min probability!
            var patrolBoard = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, Array.Empty<int>()),
                new LandNodeSnapshot(1, new[] { 2 }),
                new LandNodeSnapshot(2, new[] { 1 }),
                new LandNodeSnapshot(3, new[] { 4 }),
                new LandNodeSnapshot(4, new[] { 3 })
            });
            var m8Actor = MakePlayer(1, slot: 0, landId: 0, hp: 10, maxHp: 10); m8Actor.BornLandId = -1;
            var m8Crane = MakeMonster(9204, 1045, 0, 100, cdKnown: true, cdRem: 0);
            m8Crane.ActionOrderRank = 1; m8Crane.IsNormalAggressive = false; m8Crane.InitiatesMovementCombat = false; m8Crane.DiceMode = MonsterDiceMode.ImmovableZero;
            var gPatrol1 = MakeMonster(0, 1002, 1, 10); gPatrol1.Name = "Guard"; gPatrol1.DisplayName = "Guard"; gPatrol1.ActionOrderRank = 2; gPatrol1.SpawnSequence = 1;
            var gPatrol2 = MakeMonster(0, 1002, 3, 10); gPatrol2.Name = "Guard"; gPatrol2.DisplayName = "Guard"; gPatrol2.ActionOrderRank = 2; gPatrol2.SpawnSequence = 2;
            var m8Stops = new Dictionary<int, TileStopFlags> { [2] = TileStopFlags.BornTile, [4] = TileStopFlags.BornTile };
            var resM8 = LandingThreatPredictor.EvaluateCandidate(patrolBoard, new[] { m8Crane, gPatrol1, gPatrol2 }, new[] { m8Actor }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2, TileStops = m8Stops });
            Assert.Equal(2, resM8.Entries.Count);
            Assert.All(resM8.Entries, e => Assert.Equal(0.0, e.MinAttackProbabilityAcrossReachableStates, 6));
        }

        private static BoardGraph BuildSparse1025BudgetOverflowBoard()
        {
            var n1025 = new LandNodeSnapshot[1025];
            var out0 = new int[501];
            for (int i = 0; i < 501; i++) out0[i] = i + 1;
            n1025[0] = new LandNodeSnapshot(0, out0);
            for (int i = 1; i < 1025; i++)
                n1025[i] = (i >= 1000 && i <= 1005)
                    ? new LandNodeSnapshot(i, new[] { 0, i + 1 })
                    : new LandNodeSnapshot(i, new[] { 0 });
            return new BoardGraph(n1025);
        }

        [Fact]
        public void V13_R2_Final_Sparse1025_V130ZeroRegressionParity()
        {
            var g1025 = BuildSparse1025BudgetOverflowBoard();

            MonsterState MakeImmovable(long id, int heroId, int landId, int rank, bool cdKnown, int cdRem)
            {
                var m = MakeMonster(id, heroId, landId, 100, cdKnown: cdKnown, cdRem: cdRem);
                m.ActionOrderRank = rank;
                m.IsNormalAggressive = false;
                m.InitiatesMovementCombat = false;
                m.DiceMode = MonsterDiceMode.ImmovableZero;
                return m;
            }

            // 0. Prove sparse 1,025-node fixture genuinely hits bornSignatureBudgetExceeded == true.
            var probeActor = MakePlayer(1, slot: 0, landId: 0, hp: 2, maxHp: 10); probeActor.BornLandId = -1;
            var twoCranesJelly = new[]
            {
                MakeImmovable(9301, 1045, 0, 1, cdKnown: false, cdRem: 0),
                MakeImmovable(9302, 1045, 0, 2, cdKnown: true, cdRem: 0),
                MakeImmovable(9303, 1022, -1, 3, cdKnown: true, cdRem: 0)
            };
            var collectMethod = typeof(LandingThreatPredictor).GetMethod(
                "CollectFeasibleActorBornDestinations",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.NotNull(collectMethod);
            var eligibleListType = collectMethod.GetParameters()[1].ParameterType;
            var eligibleElemType = eligibleListType.GetGenericArguments()[0];
            bool CheckOverflow(BoardGraph b, MonsterState[] ms, TrackedPlayer actor)
            {
                var el = (System.Collections.IList)Activator.CreateInstance(eligibleListType);
                for (int i = 0; i < ms.Length; i++) el.Add(Activator.CreateInstance(eligibleElemType));
                var args = new object[] { b, el, ms, actor.LandId, null, actor, new[] { actor }, false };
                collectMethod.Invoke(null, args);
                return (bool)args[7];
            }
            // 0. R3 Batch 3D (R2-H2 / R2-M7): Hub-factored exact single-predecessor reverse-BFS keeps sparse/hub
            //    1,025-node boards (g1025, gAllReach1025, gNancyUnp) strictly WITHIN budget (budgetExceeded == false)
            //    so ALL 1,025 Born positions are partitioned 100% exactly!
            Assert.False(CheckOverflow(g1025, twoCranesJelly, probeActor));

            // 1. Two-Crane mutually exclusive KO on g1025: EXACT 2-2, BOTH KO certainty flags true, NO Jelly!
            var resTwoCranes = LandingThreatPredictor.EvaluateCandidate(g1025, twoCranesJelly, new[] { probeActor }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(2, resTwoCranes.TotalDirectDamageMin);
            Assert.Equal(2, resTwoCranes.TotalDirectDamageMax);
            Assert.True(resTwoCranes.DirectDamageLethalCertain);
            Assert.True(resTwoCranes.CraneTeleportLethalCertain);
            Assert.DoesNotContain(resTwoCranes.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022);

            // 2. All-reachable 1,025-node board: 3 HP · ready Crane #1 -> ready Crane #2 -> unplaced Jelly
            //    EXACT 4-4, BOTH KO certainty flags true, NO Jelly!
            var allReachNodes = new LandNodeSnapshot[1025];
            var allReachOut0 = new int[1024];
            for (int i = 0; i < 1024; i++) allReachOut0[i] = i + 1;
            allReachNodes[0] = new LandNodeSnapshot(0, allReachOut0);
            for (int i = 1; i < 1025; i++)
                allReachNodes[i] = (i >= 1000 && i <= 1005)
                    ? new LandNodeSnapshot(i, new[] { i + 1 })
                    : new LandNodeSnapshot(i, new[] { 0 });
            var gAllReach1025 = new BoardGraph(allReachNodes);
            var p3 = MakePlayer(1, slot: 0, landId: 0, hp: 3, maxHp: 10); p3.BornLandId = -1;
            var twoReadyCranesJelly = new[]
            {
                MakeImmovable(9309, 1045, 0, 1, cdKnown: true, cdRem: 0),
                MakeImmovable(9310, 1045, 0, 2, cdKnown: true, cdRem: 0),
                MakeImmovable(9311, 1022, -1, 3, cdKnown: true, cdRem: 0)
            };
            Assert.False(CheckOverflow(gAllReach1025, twoReadyCranesJelly, p3));
            var resAllReachCranes = LandingThreatPredictor.EvaluateCandidate(gAllReach1025, twoReadyCranesJelly, new[] { p3 }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(4, resAllReachCranes.TotalDirectDamageMin);
            Assert.Equal(4, resAllReachCranes.TotalDirectDamageMax);
            Assert.True(resAllReachCranes.DirectDamageLethalCertain);
            Assert.True(resAllReachCranes.CraneTeleportLethalCertain);
            Assert.DoesNotContain(resAllReachCranes.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022);

            // 3. Crane -> Pirate -> unplaced Jelly on g1025: EXACT 6-6, direct KO certain, Crane KO NOT certain, NO Jelly!
            var cranePirateJelly = new[]
            {
                MakeImmovable(9315, 1045, 0, 1, cdKnown: true, cdRem: 0),
                MakeImmovable(9316, 1004, 0, 2, cdKnown: true, cdRem: 0),
                MakeImmovable(9317, 1022, -1, 3, cdKnown: true, cdRem: 0)
            };
            var resCranePirate = LandingThreatPredictor.EvaluateCandidate(g1025, cranePirateJelly, new[] { p3 }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(6, resCranePirate.TotalDirectDamageMin);
            Assert.Equal(6, resCranePirate.TotalDirectDamageMax);
            Assert.True(resCranePirate.DirectDamageLethalCertain);
            Assert.False(resCranePirate.CraneTeleportLethalCertain);
            Assert.DoesNotContain(resCranePirate.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022);

            // 4. Crane -> Jelly #1 -> Pirate -> Jelly #2 on g1025: EXACT 5-6, Jelly #1 PRESENT (0-3), Jelly #2 ABSENT!
            var craneJellyPirateJelly = new[]
            {
                MakeImmovable(9318, 1045, 0, 1, cdKnown: true, cdRem: 0),
                MakeImmovable(9319, 1022, -1, 2, cdKnown: true, cdRem: 0),
                MakeImmovable(9320, 1004, 0, 3, cdKnown: true, cdRem: 0),
                MakeImmovable(9321, 1022, -1, 4, cdKnown: true, cdRem: 0)
            };
            var resCjpj = LandingThreatPredictor.EvaluateCandidate(g1025, craneJellyPirateJelly, new[] { p3 }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(5, resCjpj.TotalDirectDamageMin);
            Assert.Equal(6, resCjpj.TotalDirectDamageMax);
            Assert.True(resCjpj.DirectDamageLethalCertain);
            Assert.Contains(resCjpj.DirectDamageEntries, e => e.MonsterId == 9319 && e.MaxDamage == 3);
            Assert.DoesNotContain(resCjpj.DirectDamageEntries, e => e.MonsterId == 9321);

            // 5. R2-M7 witness #2: Unplaced first Crane + 2-HP Nancy Firewall on 1,025-node board (0 -> all nonzero except 1006, 1005 -> 1006):
            //    EXACT 1-2, possible KO (NEITHER DirectDamageLethalCertain NOR CraneTeleportLethalCertain!), NO Jelly!
            var nNancyUnp = new LandNodeSnapshot[1025];
            var out0No1006 = new int[1023];
            int k = 0;
            for (int i = 1; i < 1025; i++) if (i != 1006) out0No1006[k++] = i;
            nNancyUnp[0] = new LandNodeSnapshot(0, out0No1006);
            for (int i = 1; i < 1025; i++)
                nNancyUnp[i] = i == 1005 ? new LandNodeSnapshot(i, new[] { 0, 1006 }) : new LandNodeSnapshot(i, new[] { 0 });
            var gNancyUnp = new BoardGraph(nNancyUnp);
            var p2Nancy = MakePlayer(1, slot: 0, landId: 0, hp: 2, maxHp: 10);
            p2Nancy.BornLandId = -1; p2Nancy.HasNancyFirewallBuff = true;
            var unpCraneJelly = new[]
            {
                MakeImmovable(9322, 1045, -1, 1, cdKnown: true, cdRem: 0),
                MakeImmovable(9323, 1022, -1, 2, cdKnown: true, cdRem: 0)
            };
            Assert.False(CheckOverflow(gNancyUnp, unpCraneJelly, p2Nancy));
            var resUnpNancy = LandingThreatPredictor.EvaluateCandidate(gNancyUnp, unpCraneJelly, new[] { p2Nancy }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(1, resUnpNancy.TotalDirectDamageMin);
            Assert.Equal(2, resUnpNancy.TotalDirectDamageMax);
            Assert.True(resUnpNancy.DirectDamageLethalRisk);
            Assert.False(resUnpNancy.DirectDamageLethalCertain);
            Assert.False(resUnpNancy.CraneTeleportLethalCertain);
            Assert.DoesNotContain(resUnpNancy.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022);

            // 5b. R2-M7 witness #1: 2-HP unshielded actor, ready Crane -> unplaced Jelly on g1025: EXACT 2-2, BOTH KO certainty flags true, NO Jelly!
            var readyCraneJelly = new[]
            {
                MakeImmovable(9327, 1045, 0, 1, cdKnown: true, cdRem: 0),
                MakeImmovable(9328, 1022, -1, 2, cdKnown: true, cdRem: 0)
            };
            var resM7Solo = LandingThreatPredictor.EvaluateCandidate(g1025, readyCraneJelly, new[] { probeActor }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(2, resM7Solo.TotalDirectDamageMin);
            Assert.Equal(2, resM7Solo.TotalDirectDamageMax);
            Assert.True(resM7Solo.DirectDamageLethalCertain);
            Assert.True(resM7Solo.CraneTeleportLethalCertain);
            Assert.DoesNotContain(resM7Solo.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022);

            // 5c. R2-H2 witnesses #1 & #2 on g1025 (with 10/10 teammate at 0, Born 0):
            //     - 3/10 with one-hit shield 1071101 -> EXACT 0-3, DirectDamageLethalRisk=true, Jelly listed for 3!
            //     - 9/10 with True Culprit 10671302  -> EXACT 4-9, DirectDamageLethalRisk=true, Jelly listed for 5!
            var tm10At0 = MakePlayer(2, slot: 1, landId: 0, hp: 10, maxHp: 10); tm10At0.BornLandId = 0;
            var p3ShieldH2 = MakePlayer(1, slot: 0, landId: 0, hp: 3, maxHp: 10); p3ShieldH2.BornLandId = -1; p3ShieldH2.HasSkillDamageInvuln = true;
            var resR2H2Shield = LandingThreatPredictor.EvaluateCandidate(g1025, readyCraneJelly, new[] { p3ShieldH2, tm10At0 }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0, resR2H2Shield.TotalDirectDamageMin);
            Assert.Equal(3, resR2H2Shield.TotalDirectDamageMax);
            Assert.True(resR2H2Shield.DirectDamageLethalRisk);
            Assert.Contains(resR2H2Shield.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022 && e.MaxDamage == 3);

            var p9TcH2 = MakePlayer(1, slot: 0, landId: 0, hp: 9, maxHp: 10); p9TcH2.BornLandId = -1; p9TcH2.HasTrueCulpritMark = true;
            var resR2H2Tc = LandingThreatPredictor.EvaluateCandidate(g1025, readyCraneJelly, new[] { p9TcH2, tm10At0 }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(4, resR2H2Tc.TotalDirectDamageMin);
            Assert.Equal(9, resR2H2Tc.TotalDirectDamageMax);
            Assert.True(resR2H2Tc.DirectDamageLethalRisk);
            Assert.Contains(resR2H2Tc.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022 && e.MaxDamage == 5);

            // 5d. R3 Recheck: Two-hub + 1000..1006 board (hubs 0,1 -> 2..501, nonzero -> 0,1, plus 1000..1006)
            //     NOW stays inside budget via canonical multi-predecessor factoring! Shielded 4/10 with boolean
            //     HasSkillDamageVuln=true (stacks=0) gets EXACT 0-4, lethal risk, Jelly listed for 4!
            var twoHubChainNodes = new LandNodeSnapshot[1025];
            var twoHub501 = new int[501];
            twoHub501[0] = 1;
            for (int i = 1; i < 501; i++) twoHub501[i] = i + 1;
            var twoHub501b = new int[501];
            twoHub501b[0] = 0;
            for (int i = 1; i < 501; i++) twoHub501b[i] = i + 1;
            twoHubChainNodes[0] = new LandNodeSnapshot(0, twoHub501);
            twoHubChainNodes[1] = new LandNodeSnapshot(1, twoHub501b);
            for (int i = 2; i < 1025; i++)
                twoHubChainNodes[i] = (i >= 1000 && i <= 1005)
                    ? new LandNodeSnapshot(i, new[] { 0, 1, i + 1 })
                    : new LandNodeSnapshot(i, new[] { 0, 1 });
            var gTwoHubChain = new BoardGraph(twoHubChainNodes);
            var p4ShieldVuln = MakePlayer(1, slot: 0, landId: 0, hp: 4, maxHp: 10);
            p4ShieldVuln.BornLandId = -1; p4ShieldVuln.HasSkillDamageInvuln = true; p4ShieldVuln.HasSkillDamageVuln = true; p4ShieldVuln.SkillDamageVulnStacks = 0;
            Assert.False(CheckOverflow(gTwoHubChain, readyCraneJelly, p4ShieldVuln));
            var resTwoHubVuln = LandingThreatPredictor.EvaluateCandidate(gTwoHubChain, readyCraneJelly, new[] { p4ShieldVuln, tm10At0 }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0, resTwoHubVuln.TotalDirectDamageMin);
            Assert.Equal(4, resTwoHubVuln.TotalDirectDamageMax);
            Assert.True(resTwoHubVuln.DirectDamageLethalRisk);
            Assert.Contains(resTwoHubVuln.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022 && e.MaxDamage == 4);

            // 5e. R3 Recheck: Two-hub diameter-2 board (0,1 -> 2..1024 -> 0,1) stays inside budget and proves NO Jelly hit!
            var twoHubDiam2Nodes = new LandNodeSnapshot[1025];
            var twoHubAll = new int[1023];
            for (int i = 0; i < 1023; i++) twoHubAll[i] = i + 2;
            twoHubDiam2Nodes[0] = new LandNodeSnapshot(0, twoHubAll);
            twoHubDiam2Nodes[1] = new LandNodeSnapshot(1, twoHubAll);
            for (int i = 2; i < 1025; i++)
                twoHubDiam2Nodes[i] = new LandNodeSnapshot(i, new[] { 0, 1 });
            var gTwoHubDiam2 = new BoardGraph(twoHubDiam2Nodes);
            Assert.False(CheckOverflow(gTwoHubDiam2, readyCraneJelly, p3ShieldH2));
            var resTwoHubDiam2 = LandingThreatPredictor.EvaluateCandidate(gTwoHubDiam2, readyCraneJelly, new[] { p3ShieldH2 }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0, resTwoHubDiam2.TotalDirectDamageMax);
            Assert.False(resTwoHubDiam2.DirectDamageLethalRisk);

            // 5f. R3 Recheck: 257-node (0..256) multi-Crane (placed Crane -> unplaced Crane -> Loudmouth at 1) with Nancy:
            //     Post-teleport exact dist==3 partition MUST discover Born 255 -> 4-5 dmg with Loudmouth included!
            var n257 = new LandNodeSnapshot[257];
            var out0_257 = new int[256];
            for (int i = 0; i < 256; i++) out0_257[i] = i + 1;
            n257[0] = new LandNodeSnapshot(0, out0_257);
            var out1_257 = new int[254];
            int idx257 = 0;
            for (int i = 2; i <= 256; i++) if (i != 255) out1_257[idx257++] = i;
            n257[1] = new LandNodeSnapshot(1, out1_257);
            for (int i = 2; i <= 256; i++)
                n257[i] = i == 254 ? new LandNodeSnapshot(i, new[] { 1, 255 }) : new LandNodeSnapshot(i, new[] { 1 });
            var g257 = new BoardGraph(n257);
            var p4NancyBoth = MakePlayer(1, slot: 0, landId: 0, hp: 4, maxHp: 10);
            p4NancyBoth.BornLandId = -1; p4NancyBoth.HasNancyFirewallBuff = true; p4NancyBoth.HasNancyPvePassiveBuff = true;
            var multiCraneLm = new[]
            {
                MakeImmovable(9331, 1045, 0, 1, cdKnown: true, cdRem: 0),
                MakeImmovable(9332, 1045, -1, 2, cdKnown: true, cdRem: 0),
                MakeImmovable(9333, 1031, 1, 3, cdKnown: true, cdRem: 0)
            };
            Assert.False(CheckOverflow(g257, multiCraneLm, p4NancyBoth));
            var res257 = LandingThreatPredictor.EvaluateCandidate(g257, multiCraneLm, new[] { p4NancyBoth }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(5, res257.TotalDirectDamageMax);
            Assert.Contains(res257.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdLoudmouth_1031);

            // 5g. 5-hub diameter-2 board (Finding 6): canonical arbitrary-size predecessor factoring solves it EXACTLY
            //     (budgetExceeded == false) -> 0-0, no KO (100% parity with v1.3.1 ZIP & brute-force oracle, NO synthetic widening)!
            var fiveHubNodes = new LandNodeSnapshot[1025];
            var fiveHubOut = new int[1020];
            for (int i = 0; i < 1020; i++) fiveHubOut[i] = i + 5;
            for (int h = 0; h < 5; h++) fiveHubNodes[h] = new LandNodeSnapshot(h, fiveHubOut);
            for (int i = 5; i < 1025; i++)
                fiveHubNodes[i] = new LandNodeSnapshot(i, new[] { 0, 1, 2, 3, 4 });
            var gFiveHub = new BoardGraph(fiveHubNodes);
            Assert.False(CheckOverflow(gFiveHub, readyCraneJelly, probeActor));
            var resFiveHubShieldVuln = LandingThreatPredictor.EvaluateCandidate(gFiveHub, readyCraneJelly, new[] { p4ShieldVuln }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0, resFiveHubShieldVuln.TotalDirectDamageMax);
            Assert.False(resFiveHubShieldVuln.DirectDamageLethalRisk);

            // 5h. Finding 5 (Astra 0..1024 5-hub + leaf 1024): 0->all nonzero, hubs 1..5->1..1023\{self}, leaves 6..1023->1..5, 1023->1024.
            //     4-HP actor at 0 with both Nancy modifiers, ready Crane(0) -> unplaced ready Crane -> ready Loudmouth(1).
            //     Canonical arbitrary-size predecessor factoring solves EXACTLY (budgetExceeded == false), finding Born 1024 -> 5-5 with Loudmouth!
            var astra5HubNodes = new LandNodeSnapshot[1025];
            var out0Astra = new int[1024];
            for (int i = 0; i < 1024; i++) out0Astra[i] = i + 1;
            astra5HubNodes[0] = new LandNodeSnapshot(0, out0Astra);
            for (int h = 1; h <= 5; h++)
            {
                var hOut = new int[1022];
                int idx = 0;
                for (int v = 1; v <= 1023; v++)
                    if (v != h) hOut[idx++] = v;
                astra5HubNodes[h] = new LandNodeSnapshot(h, hOut);
            }
            for (int i = 6; i <= 1022; i++)
                astra5HubNodes[i] = new LandNodeSnapshot(i, new[] { 1, 2, 3, 4, 5 });
            astra5HubNodes[1023] = new LandNodeSnapshot(1023, new[] { 1, 2, 3, 4, 5, 1024 });
            astra5HubNodes[1024] = new LandNodeSnapshot(1024, Array.Empty<int>());
            var gAstra5Hub = new BoardGraph(astra5HubNodes);
            var astra5Monsters = new[]
            {
                MakeImmovable(9337, 1045, 0, 1, cdKnown: true, cdRem: 0),
                MakeImmovable(9338, 1045, -1, 2, cdKnown: true, cdRem: 0),
                MakeImmovable(9339, 1031, 1, 3, cdKnown: true, cdRem: 0)
            };
            Assert.False(CheckOverflow(gAstra5Hub, astra5Monsters, p4NancyBoth));
            var resAstra5Hub = LandingThreatPredictor.EvaluateCandidate(gAstra5Hub, astra5Monsters, new[] { p4NancyBoth }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(5, resAstra5Hub.TotalDirectDamageMax);
            Assert.Contains(resAstra5Hub.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdLoudmouth_1031);

            // 5i. Genuine unfactorable dense >256-node board WITH a genuine >5-step reachable tail (509->510->...->515):
            //     Every core node 0..509 has a unique distinct predecessor set (~80 preds) so budgetExceeded == true genuinely
            //     for BOTH Jelly AND Nancy+Crane, AND tail 510..515 has genuine dist > 5 (515) & dist == 3 (510)!
            //     Verify BOTH DirectDamageEntries consistency (Jelly & Loudmouth included!) AND Astra Section 4 invariants!
            var denseTailNodes = new LandNodeSnapshot[516];
            for (int i = 0; i < 510; i++)
            {
                var nbs = new List<int>(85);
                var nbSet = new HashSet<int>();
                for (int dk = 1; dk <= 80; dk++)
                {
                    int target = (i + dk * 7 + (i * 3 % 17) + (dk % 5)) % 510;
                    if (target != i && nbSet.Add(target)) nbs.Add(target);
                }
                if (i == 0 && nbSet.Add(510)) nbs.Add(510);
                if (i == 509 && nbSet.Add(510)) nbs.Add(510);
                denseTailNodes[i] = new LandNodeSnapshot(i, nbs.ToArray());
            }
            for (int i = 510; i < 515; i++)
                denseTailNodes[i] = new LandNodeSnapshot(i, new[] { i + 1 });
            denseTailNodes[515] = new LandNodeSnapshot(515, Array.Empty<int>());
            var gDenseTail = new BoardGraph(denseTailNodes);
            Assert.True(CheckOverflow(gDenseTail, readyCraneJelly, probeActor));
            var resDense2Hp = LandingThreatPredictor.EvaluateCandidate(gDenseTail, readyCraneJelly, new[] { probeActor }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resDense2Hp.HasUnresolvedThreats);
            Assert.False(resDense2Hp.DirectDamageLethalCertain);
            Assert.False(resDense2Hp.CraneTeleportLethalCertain);
            Assert.True(resDense2Hp.DirectDamageLethalRisk);
            Assert.Contains(resDense2Hp.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022);
            var resDenseShieldVuln = LandingThreatPredictor.EvaluateCandidate(gDenseTail, readyCraneJelly, new[] { p4ShieldVuln }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resDenseShieldVuln.TotalDirectDamageMax >= 4);
            Assert.True(resDenseShieldVuln.DirectDamageLethalRisk);
            Assert.Contains(resDenseShieldVuln.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022 && e.MaxDamage >= 4);
            var resDenseTc9 = LandingThreatPredictor.EvaluateCandidate(gDenseTail, readyCraneJelly, new[] { p9TcH2 }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resDenseTc9.TotalDirectDamageMax >= 9);
            Assert.True(resDenseTc9.DirectDamageLethalRisk);
            var resDenseNancy = LandingThreatPredictor.EvaluateCandidate(gDenseTail, unpCraneJelly, new[] { p2Nancy }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resDenseNancy.TotalDirectDamageMin <= 1);
            Assert.False(resDenseNancy.DirectDamageLethalCertain);
            Assert.False(resDenseNancy.CraneTeleportLethalCertain);
            Assert.True(CheckOverflow(gDenseTail, astra5Monsters, p4NancyBoth));
            var resDenseNancyLm = LandingThreatPredictor.EvaluateCandidate(gDenseTail, astra5Monsters, new[] { p4NancyBoth }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resDenseNancyLm.TotalDirectDamageMax >= 5);
            Assert.Contains(resDenseNancyLm.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdLoudmouth_1031);

            // 5j. Recheck #3 Blocker 3 (Astra 0..256 dense cyclic overflow where ALL 3 sources are ALREADY listed on [0,1]):
            //     0->1..256, 1->2..255, each i in 2..255 -> {1} U next 48 cyclic successors in 2..255, 192..255 -> 256 (sink).
            //     MUST STILL recompute aggregate upper bound >= 5 AND soften second Crane's MinDamage <= 1!
            var astra257OvNodes = new LandNodeSnapshot[257];
            var out0Ov = new int[256];
            for (int i = 0; i < 256; i++) out0Ov[i] = i + 1;
            astra257OvNodes[0] = new LandNodeSnapshot(0, out0Ov);
            var out1Ov = new int[254];
            for (int i = 0; i < 254; i++) out1Ov[i] = i + 2;
            astra257OvNodes[1] = new LandNodeSnapshot(1, out1Ov);
            for (int i = 2; i <= 255; i++)
            {
                var nbs = new List<int>(50) { 1 };
                for (int step = 1; step <= 48; step++)
                    nbs.Add(2 + ((i - 2 + step) % 254));
                if (i >= 192) nbs.Add(256);
                astra257OvNodes[i] = new LandNodeSnapshot(i, nbs.ToArray());
            }
            astra257OvNodes[256] = new LandNodeSnapshot(256, Array.Empty<int>());
            var gAstra257Ov = new BoardGraph(astra257OvNodes);
            Assert.True(CheckOverflow(gAstra257Ov, astra5Monsters, p4NancyBoth));
            var resAstra257Ov = LandingThreatPredictor.EvaluateCandidate(gAstra257Ov, astra5Monsters, new[] { p4NancyBoth }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resAstra257Ov.TotalDirectDamageMax >= 5);
            Assert.Contains(resAstra257Ov.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdLoudmouth_1031);
            Assert.Contains(resAstra257Ov.DirectDamageEntries, e => e.MonsterId == 9338 && e.MinDamage <= 1 && e.MaxDamage >= 2);

            // 6. Incomplete buffs on g1025: NO precision widening beyond v1.3.0 (max <= 15, NOT 19)!
            var p2Incomp = MakePlayer(1, slot: 0, landId: 0, hp: 2, maxHp: 10);
            p2Incomp.BornLandId = -1; p2Incomp.HasCompleteBuffInventory = false;
            var resIncomp = LandingThreatPredictor.EvaluateCandidate(g1025, twoCranesJelly, new[] { p2Incomp }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resIncomp.TotalDirectDamageMax <= 15);
            Assert.False(resIncomp.DirectDamageLethalCertain);
            Assert.False(resIncomp.CraneTeleportLethalCertain);

            // 7. Positive control at candidate 1006 on g1025: unknown Crane -> unplaced Jelly -> ready Crane
            //    Jelly genuinely reaches candidate 1006 (d(1000, 1006) = 6 > 5) -> Jelly source present, direct KO certain!
            var p2At1006 = MakePlayer(1, slot: 0, landId: 1006, hp: 2, maxHp: 10); p2At1006.BornLandId = -1;
            var jellyMid1006 = new[]
            {
                MakeImmovable(9324, 1045, 1006, 1, cdKnown: false, cdRem: 0),
                MakeImmovable(9325, 1022, -1, 2, cdKnown: true, cdRem: 0),
                MakeImmovable(9326, 1045, 1006, 3, cdKnown: true, cdRem: 0)
            };
            var resJellyMid1006 = LandingThreatPredictor.EvaluateCandidate(g1025, jellyMid1006, new[] { p2At1006 }, 1, candidateLandId: 1006,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resJellyMid1006.DirectDamageLethalCertain);
            Assert.Contains(resJellyMid1006.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022 && e.MaxDamage == 3);

            // 8. Real-map-scale 65-node direct-enumeration board (all 9 real maps have 42-65 nodes <= 256 -> budgetExceeded == false):
            //    Exact results for two-Crane KO, middle-Jelly, Crane -> Pirate, shielded 3-HP, and Gourd Drink!
            var n65 = new LandNodeSnapshot[65];
            var out0 = new int[10];
            for (int i = 0; i < 10; i++) out0[i] = i + 1;
            n65[0] = new LandNodeSnapshot(0, out0);
            for (int i = 1; i < 65; i++)
                n65[i] = (i >= 58 && i <= 63) ? new LandNodeSnapshot(i, new[] { 0, i + 1 }) : new LandNodeSnapshot(i, new[] { 0 });
            var g65 = new BoardGraph(n65);
            Assert.False(CheckOverflow(g65, twoCranesJelly, probeActor));
            var res65TwoCranes = LandingThreatPredictor.EvaluateCandidate(g65, twoCranesJelly, new[] { probeActor }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(2, res65TwoCranes.TotalDirectDamageMin);
            Assert.Equal(2, res65TwoCranes.TotalDirectDamageMax);
            Assert.True(res65TwoCranes.DirectDamageLethalCertain);
            Assert.True(res65TwoCranes.CraneTeleportLethalCertain);
            Assert.DoesNotContain(res65TwoCranes.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022);

            var res65CranePirate = LandingThreatPredictor.EvaluateCandidate(g65, cranePirateJelly, new[] { p3 }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(6, res65CranePirate.TotalDirectDamageMin);
            Assert.Equal(6, res65CranePirate.TotalDirectDamageMax);
            Assert.True(res65CranePirate.DirectDamageLethalCertain);
            Assert.False(res65CranePirate.CraneTeleportLethalCertain);
            Assert.DoesNotContain(res65CranePirate.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022);
        }

        [Fact]
        public void V13_R3_BatchA_CorePredictorInvariants()
        {
            var ringNodes = new LandNodeSnapshot[20];
            for (int i = 0; i < 20; i++)
                ringNodes[i] = new LandNodeSnapshot(i, new[] { (i + 1) % 20, (i + 19) % 20 });
            var ring20 = new BoardGraph(ringNodes);

            // R3-H1 (1): Earlier movement combat on evaluated actor (5/10 HP) before ready Pirate (4 dmg):
            // surviving actor losing >= 1 HP in combat takes lethal 4-dmg shot -> LethalRisk MUST be true & combat loss NOT counted as min direct dmg!
            var guard1002 = MakeMonster(9401, 1002, 0, 10);
            guard1002.FromLandId = 19; guard1002.ActionOrderRank = 1;
            var pirate = MakeMonster(9402, 1004, 12, 100, cdKnown: true, cdRem: 0);
            pirate.ActionOrderRank = 2; pirate.IsNormalAggressive = false; pirate.InitiatesMovementCombat = false; pirate.DiceMode = MonsterDiceMode.ImmovableZero;
            var p1Hp5 = MakePlayer(1, slot: 0, landId: 1, hp: 5, maxHp: 10);
            var resH1Solo = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { guard1002, pirate }, new[] { p1Hp5 }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(4, resH1Solo.TotalDirectDamageMin);
            Assert.Equal(4, resH1Solo.TotalDirectDamageMax);
            Assert.True(resH1Solo.DirectDamageLethalRisk);
            Assert.False(resH1Solo.DirectDamageLethalCertain);

            // R3-H1 (2): Adding P2 (4 HP) -> losing >= 2 HP in fight drops P1 below P2 so Pirate can target P2 instead (0..4, NOT 4..4)!
            var p2Hp4 = MakePlayer(2, slot: 1, landId: 7, hp: 4, maxHp: 10);
            var resH1Duo = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { guard1002, pirate }, new[] { p1Hp5, p2Hp4 }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0, resH1Duo.TotalDirectDamageMin);
            Assert.Equal(4, resH1Duo.TotalDirectDamageMax);
            Assert.True(resH1Duo.DirectDamageLethalRisk);
            Assert.False(resH1Duo.DirectDamageLethalCertain);

            // R3-H1 (3): Shielded P1 after combat -> Pirate deals 0 dmg -> LethalRisk MUST remain false!
            var p1Shield = MakePlayer(1, slot: 0, landId: 1, hp: 5, maxHp: 10); p1Shield.HasSkillDamageInvuln = true;
            var resH1Shield = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { guard1002, pirate }, new[] { p1Shield }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0, resH1Shield.TotalDirectDamageMax);
            Assert.False(resH1Shield.DirectDamageLethalRisk);

            // R3-H2: Unknown actor HP (HasHp=false) + ready Loudmouth -> 2-2, DirectDamageLethalRisk=true, LethalCertain=false, Severity=High!
            var lm = MakeMonster(9403, 1031, 0, 50, cdKnown: true, cdRem: 0);
            lm.IsNormalAggressive = false; lm.InitiatesMovementCombat = false; lm.DiceMode = MonsterDiceMode.ImmovableZero;
            var pUnkHp = MakePlayer(1, slot: 0, landId: 1, hp: 0, maxHp: 0); pUnkHp.HasHp = false;
            var resH2 = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { lm }, new[] { pUnkHp }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(2, resH2.TotalDirectDamageMin);
            Assert.Equal(2, resH2.TotalDirectDamageMax);
            Assert.True(resH2.DirectDamageLethalRisk);
            Assert.False(resH2.DirectDamageLethalCertain);
            Assert.Equal(LandingThreatSeverity.High, resH2.Severity);
            // Shielded unknown-HP actor absorbs 0 dmg -> LethalRisk MUST remain false!
            var pUnkHpShield = MakePlayer(1, slot: 0, landId: 1, hp: 0, maxHp: 0); pUnkHpShield.HasHp = false; pUnkHpShield.HasSkillDamageInvuln = true;
            var resH2Shield = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { lm }, new[] { pUnkHpShield }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0, resH2Shield.TotalDirectDamageMax);
            Assert.False(resH2Shield.DirectDamageLethalRisk);

            // R3 Carry-Over #3: Gawu difficulty 2 with incomplete monster buff inventory -> unresolved SkillId MUST be 0 (not 107113)!
            var gawuInc = MakeMonster(9404, 1071, 0, 100, cdKnown: true, cdRem: 0);
            gawuInc.HasCompleteBuffInventory = false; gawuInc.Has1071HighDiffPassive = false;
            gawuInc.IsNormalAggressive = false; gawuInc.InitiatesMovementCombat = false; gawuInc.DiceMode = MonsterDiceMode.ImmovableZero;
            var pMarked = MakePlayer(1, slot: 0, landId: 1, hp: 10, maxHp: 10); pMarked.HasGawuAttentionMark = true;
            var resGawuInc = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { gawuInc }, new[] { pMarked }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Single(resGawuInc.DirectDamageEntries);
            Assert.Equal(0, resGawuInc.DirectDamageEntries[0].SkillId);

            // R3-M1: Firecracker without live ATK prints "0~?伤" and "0~?点" (NEVER "0~3" display hint as a ceiling)!
            var fcNoAtk = MakeMonster(9405, 1016, 0, 50, cdKnown: true, cdRem: 0);
            fcNoAtk.HasLiveAttack = false; fcNoAtk.LiveAttack = -1;
            fcNoAtk.IsNormalAggressive = false; fcNoAtk.InitiatesMovementCombat = false; fcNoAtk.DiceMode = MonsterDiceMode.ImmovableZero;
            var p1Hp = MakePlayer(1, slot: 0, landId: 1, hp: 1, maxHp: 10);
            var resM1 = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { fcNoAtk }, new[] { p1Hp }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resM1.DirectDamageEntries[0].HasUnresolvedUpperBound);
            Assert.Contains("0~?伤", resM1.FormattedCardText);
            Assert.Contains("0~?点", resM1.FormattedCardText);
            Assert.DoesNotContain("0~3", resM1.FormattedCardText);

            // R3-M2: Multi-Crane note uses joint per-history damage (2, NOT 4!) and neutral multi-Crane attribution (NOT Crane A alone)!
            var crA = MakeMonster(9406, 1045, 0, 50, cdKnown: false, cdRem: 0);
            crA.Name = "CraneA"; crA.DisplayName = "CraneA"; crA.ActionOrderRank = 1;
            crA.IsNormalAggressive = false; crA.InitiatesMovementCombat = false; crA.DiceMode = MonsterDiceMode.ImmovableZero;
            var crB = MakeMonster(9407, 1045, 0, 50, cdKnown: true, cdRem: 0);
            crB.Name = "CraneB"; crB.DisplayName = "CraneB"; crB.ActionOrderRank = 2;
            crB.IsNormalAggressive = false; crB.InitiatesMovementCombat = false; crB.DiceMode = MonsterDiceMode.ImmovableZero;
            var p2HidBorn = MakePlayer(1, slot: 0, landId: 0, hp: 2, maxHp: 10); p2HidBorn.BornLandId = -1;
            var resM2MutEx = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { crA, crB }, new[] { p2HidBorn }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Contains("2伤", resM2MutEx.CraneTeleportNote);
            Assert.DoesNotContain("4伤", resM2MutEx.CraneTeleportNote);
            Assert.DoesNotContain("CraneA", resM2MutEx.CraneTeleportNote);
            // Two ready Cranes vs 10-HP actor -> 4伤 attributed to multi-Crane, NOT CraneA alone!
            var crAReady = MakeMonster(9408, 1045, 0, 50, cdKnown: true, cdRem: 0);
            crAReady.Name = "CraneA"; crAReady.DisplayName = "CraneA"; crAReady.ActionOrderRank = 1;
            crAReady.IsNormalAggressive = false; crAReady.InitiatesMovementCombat = false; crAReady.DiceMode = MonsterDiceMode.ImmovableZero;
            var p10 = MakePlayer(1, slot: 0, landId: 0, hp: 10, maxHp: 10); p10.BornLandId = 0;
            var resM2Both = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { crAReady, crB }, new[] { p10 }, 1, candidateLandId: 0,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Contains("4伤", resM2Both.CraneTeleportNote);
            Assert.DoesNotContain("CraneA", resM2Both.CraneTeleportNote);

            // R3-M4: Pirate 4-4 (High) + later 50% aggressive 1002 MUST remain High (never downgrade to Medium)!
            var pirateFirst = MakeMonster(9409, 1004, 12, 100, cdKnown: true, cdRem: 0);
            pirateFirst.ActionOrderRank = 1; pirateFirst.IsNormalAggressive = false; pirateFirst.InitiatesMovementCombat = false; pirateFirst.DiceMode = MonsterDiceMode.ImmovableZero;
            var guardLater = MakeMonster(9410, 1002, 2, 10); guardLater.ActionOrderRank = 2; guardLater.FromLandId = -1;
            var p10At1 = MakePlayer(1, slot: 0, landId: 1, hp: 10, maxHp: 10);
            var resM4 = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { pirateFirst, guardLater }, new[] { p10At1 }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(4, resM4.TotalDirectDamageMin);
            Assert.Equal(4, resM4.TotalDirectDamageMax);
            Assert.Equal(LandingThreatSeverity.High, resM4.Severity);

            // R3-L1 (+ Recheck): BoardGraph.GetValidNeighbors returns strictly immutable IReadOnlyList<int>
            // (neither castable to int[] NOR exposing ICollection.SyncRoot)!
            var nbs0 = ring20.GetValidNeighbors(0);
            Assert.False(nbs0 is int[]);
            Assert.False(nbs0 is System.Collections.ICollection);
            Assert.True(ring20.IsValidNeighbor(0, 1));

            // R3 Recheck (H1 mutually exclusive histories): On a 30-node ring (so 16 is >10 steps from tile 1, matching 82010),
            // 10-HP actor at 1, Born 15; unknown-CD Crane at 0 -> aggressive 1002 at 16 -> ready Loudmouth at 0
            // MUST NOT mix Crane-branch combat into Loudmouth branch (2-2, no KO risk)!
            var ring30Nodes = new LandNodeSnapshot[30];
            for (int i = 0; i < 30; i++)
                ring30Nodes[i] = new LandNodeSnapshot(i, new[] { (i + 1) % 30, (i + 29) % 30 });
            var ring30 = new BoardGraph(ring30Nodes);
            var crUnkH1 = MakeMonster(9411, 1045, 0, 100, cdKnown: false, cdRem: 0);
            crUnkH1.ActionOrderRank = 1; crUnkH1.IsNormalAggressive = false; crUnkH1.InitiatesMovementCombat = false; crUnkH1.DiceMode = MonsterDiceMode.ImmovableZero;
            var g16H1 = MakeMonster(9412, 1002, 16, 10); g16H1.ActionOrderRank = 2; g16H1.FromLandId = -1;
            var lm0H1 = MakeMonster(9413, 1031, 0, 50, cdKnown: true, cdRem: 0);
            lm0H1.ActionOrderRank = 3; lm0H1.IsNormalAggressive = false; lm0H1.InitiatesMovementCombat = false; lm0H1.DiceMode = MonsterDiceMode.ImmovableZero;
            var p10Born15 = MakePlayer(1, slot: 0, landId: 1, hp: 10, maxHp: 10); p10Born15.BornLandId = 15;
            var resH1NoMix = LandingThreatPredictor.EvaluateCandidate(ring30, new[] { crUnkH1, g16H1, lm0H1 }, new[] { p10Born15 }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(2, resH1NoMix.TotalDirectDamageMin);
            Assert.Equal(2, resH1NoMix.TotalDirectDamageMax);
            Assert.False(resH1NoMix.DirectDamageLethalRisk);

            // R3 Recheck (H2 winner comparison lower bound): Unknown-HP P1 (MaxHp=20) vs known 10-HP P2 + ready Pirate (4 dmg)
            // MUST NOT report direct KO risk (beating P2 requires HP >= 10, surviving 4 dmg)! While vs 4-HP P2 MUST report KO risk!
            var p1Unk20 = MakePlayer(1, slot: 0, landId: 1, hp: 0, maxHp: 20); p1Unk20.HasHp = false;
            var p2Known10 = MakePlayer(2, slot: 1, landId: 7, hp: 10, maxHp: 10);
            var resH2Vs10 = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { pirateFirst }, new[] { p1Unk20, p2Known10 }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0, resH2Vs10.TotalDirectDamageMin);
            Assert.Equal(4, resH2Vs10.TotalDirectDamageMax);
            Assert.False(resH2Vs10.DirectDamageLethalRisk);
            var p2Known4 = MakePlayer(2, slot: 1, landId: 7, hp: 4, maxHp: 10);
            var resH2Vs4 = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { pirateFirst }, new[] { p1Unk20, p2Known4 }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(resH2Vs4.DirectDamageLethalRisk);

            // R3 Recheck #2 (Finding 1 — H1 teammate combat across mutually exclusive Crane histories):
            // On ring30: P1 at 1 (10 HP, Born 20), P2 at 29 (13 HP, Born 24); Crane(0, unk CD) -> Guard(2, From=3) -> Pirate(15).
            // No-Crane: Guard hits P1 at 1, P2 stays 13 -> Pirate hits P2 -> 0-0, no KO.
            // Crane: P1=20 (8 HP), P2=24 (11 HP); Guard hits P2 at 24 (8 steps), misses P1 at 20 (12 steps > 10) -> Pirate hits P1 -> 2-6, no KO.
            // Mixed unknown-CD Crane MUST NOT bleed Crane-branch P2 injury into No-Crane P1 injury -> 0-6, NO direct KO!
            var p1Rec2H1 = MakePlayer(1, slot: 0, landId: 1, hp: 10, maxHp: 20); p1Rec2H1.BornLandId = 20;
            var p2Rec2H1 = MakePlayer(2, slot: 1, landId: 29, hp: 13, maxHp: 20); p2Rec2H1.BornLandId = 24;
            var guardRec2H1 = MakeMonster(9414, 1002, 2, 10); guardRec2H1.FromLandId = 3; guardRec2H1.ActionOrderRank = 2;
            var pirRec2H1 = MakeMonster(9415, 1004, 15, 100, cdKnown: true, cdRem: 0);
            pirRec2H1.ActionOrderRank = 3; pirRec2H1.IsNormalAggressive = false; pirRec2H1.InitiatesMovementCombat = false; pirRec2H1.DiceMode = MonsterDiceMode.ImmovableZero;
            var resRec2H1Mix = LandingThreatPredictor.EvaluateCandidate(ring30, new[] { crUnkH1, guardRec2H1, pirRec2H1 }, new[] { p1Rec2H1, p2Rec2H1 }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0, resRec2H1Mix.TotalDirectDamageMin);
            Assert.Equal(6, resRec2H1Mix.TotalDirectDamageMax);
            Assert.False(resRec2H1Mix.DirectDamageLethalRisk);

            // R3 Recheck #2 (Finding 2 — H1 unplaced aggressive Guard actor combat):
            // 10-HP P1 at 1, unplaced aggressive Guard (-1), ready Loudmouth at 0 -> 2-2, DirectDamageLethalRisk == true!
            var unpGuard = MakeMonster(9416, 1002, -1, 10); unpGuard.ActionOrderRank = 1;
            var lmAfterUnp = MakeMonster(9417, 1031, 0, 50, cdKnown: true, cdRem: 0);
            lmAfterUnp.ActionOrderRank = 2; lmAfterUnp.IsNormalAggressive = false; lmAfterUnp.InitiatesMovementCombat = false; lmAfterUnp.DiceMode = MonsterDiceMode.ImmovableZero;
            var resUnpGuardKo = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { unpGuard, lmAfterUnp }, new[] { p10At1 }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(2, resUnpGuardKo.TotalDirectDamageMin);
            Assert.Equal(2, resUnpGuardKo.TotalDirectDamageMax);
            Assert.True(resUnpGuardKo.DirectDamageLethalRisk);

            // R3 Recheck #2 (Finding 3a — H2 both unknown HP, later-slot P1 needs >=2 HP to beat earlier-slot P2 -> 1 dmg cannot KO!):
            var p1LaterUnk4 = MakePlayer(1, slot: 1, landId: 1, hp: 0, maxHp: 4);
            p1LaterUnk4.HasHp = false; p1LaterUnk4.HasMapDamageMinusTwo = true; p1LaterUnk4.HasNancyFirewallBuff = true; p1LaterUnk4.HasNancyPvePassiveBuff = true;
            var p2EarlierUnk4 = MakePlayer(2, slot: 0, landId: 7, hp: 0, maxHp: 4); p2EarlierUnk4.HasHp = false;
            var resH2BothUnk = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { pirateFirst }, new[] { p1LaterUnk4, p2EarlierUnk4 }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0, resH2BothUnk.TotalDirectDamageMin);
            Assert.Equal(1, resH2BothUnk.TotalDirectDamageMax);
            Assert.False(resH2BothUnk.DirectDamageLethalRisk);

            // R3 Recheck #2 (Finding 3b — H2 unknown-HP actor MaxHp=10 on +2 Gourd Drink heals to MinHp >= 3:
            // 2-dmg Crane / Loudmouth / Piñata MUST NOT warn direct KO, while 3-dmg Gawu & Azusa MUST warn KO!):
            var p1Unk10Brew = MakePlayer(1, slot: 0, landId: 1, hp: 0, maxHp: 10);
            p1Unk10Brew.HasHp = false; p1Unk10Brew.BornLandId = 1; p1Unk10Brew.HasGawuAttentionMark = true; p1Unk10Brew.HasHandCardCount = true; p1Unk10Brew.HandCardCount = 0;
            var brewCtx = new LandingEvaluationContext
            {
                Difficulty = 2,
                CandidateSpecs = new[] { new LandingCandidateSpec(1, LandingCandidateKind.ForcedGourdDrink) }
            };
            var crReadyBrew = MakeMonster(9418, 1045, 0, 50, cdKnown: true, cdRem: 0);
            crReadyBrew.IsNormalAggressive = false; crReadyBrew.InitiatesMovementCombat = false; crReadyBrew.DiceMode = MonsterDiceMode.ImmovableZero;
            var resBrewCrane = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { crReadyBrew }, new[] { p1Unk10Brew }, 1, candidateLandId: 1, context: brewCtx);
            Assert.False(resBrewCrane.DirectDamageLethalRisk);
            Assert.False(resBrewCrane.CraneTeleportLethalRisk);
            var resBrewLm = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { lm }, new[] { p1Unk10Brew }, 1, candidateLandId: 1, context: brewCtx);
            Assert.False(resBrewLm.DirectDamageLethalRisk);
            var pinBrew = MakeMonster(9419, 1040, 0, 50, cdKnown: true, cdRem: 0);
            pinBrew.FromLandId = 19; pinBrew.IsNormalAggressive = false; pinBrew.InitiatesMovementCombat = false; pinBrew.DiceMode = MonsterDiceMode.FixedFourIgnoreModifiers;
            var resBrewPin = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { pinBrew }, new[] { p1Unk10Brew }, 1, candidateLandId: 1, context: brewCtx);
            Assert.False(resBrewPin.DirectDamageLethalRisk);
            var gawuBrew = MakeMonster(9420, 1071, 0, 100, cdKnown: true, cdRem: 0);
            gawuBrew.IsNormalAggressive = false; gawuBrew.InitiatesMovementCombat = false; gawuBrew.DiceMode = MonsterDiceMode.ImmovableZero;
            var resBrewGawu = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { gawuBrew }, new[] { p1Unk10Brew }, 1, candidateLandId: 1, context: brewCtx);
            Assert.True(resBrewGawu.DirectDamageLethalRisk);
            var azusaBrew = MakeMonster(9421, 1026, 0, 100, cdKnown: true, cdRem: 0);
            azusaBrew.IsNormalAggressive = false; azusaBrew.InitiatesMovementCombat = false; azusaBrew.DiceMode = MonsterDiceMode.ImmovableZero;
            var resBrewAzusa = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { azusaBrew }, new[] { p1Unk10Brew }, 1, candidateLandId: 1, context: brewCtx);
            Assert.True(resBrewAzusa.DirectDamageLethalRisk);

            // R3 Recheck #2 (bonus unknown-HP MaxHp decrement): Unknown-HP P1 (MaxHp=5, slot 0) vs known 4-HP P2 (slot 1)
            // + TWO ready Pirates MUST report 4-4 (matching every fixed HP 1..5, NOT 4-8)!
            var p1Unk5 = MakePlayer(1, slot: 0, landId: 1, hp: 0, maxHp: 5); p1Unk5.HasHp = false;
            var pirSecond = MakeMonster(9422, 1004, 13, 100, cdKnown: true, cdRem: 0);
            pirSecond.ActionOrderRank = 2; pirSecond.IsNormalAggressive = false; pirSecond.InitiatesMovementCombat = false; pirSecond.DiceMode = MonsterDiceMode.ImmovableZero;
            var resTwoPirUnk5 = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { pirateFirst, pirSecond }, new[] { p1Unk5, p2Known4 }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(4, resTwoPirUnk5.TotalDirectDamageMin);
            Assert.Equal(4, resTwoPirUnk5.TotalDirectDamageMax);

            // R3 Recheck #3 (Blocker 1a — stacked defenders [P2, P3] on same tile fight sequentially in ONE encounter):
            // 4-HP P1 (slot 0) at 15, two 5-HP rivals (slots 1 & 2) stacked at 1; Guard(2, From=3) -> Pirate(12) MUST give 0-4 & possible KO!
            var p1StackedTest = MakePlayer(1, slot: 0, landId: 15, hp: 4, maxHp: 10);
            var p2Stacked = MakePlayer(2, slot: 1, landId: 1, hp: 5, maxHp: 10);
            var p3Stacked = MakePlayer(3, slot: 2, landId: 1, hp: 5, maxHp: 10);
            var guardStacked = MakeMonster(9423, 1002, 2, 10); guardStacked.FromLandId = 3; guardStacked.ActionOrderRank = 1;
            var pirStacked = MakeMonster(9424, 1004, 12, 100, cdKnown: true, cdRem: 0);
            pirStacked.ActionOrderRank = 2; pirStacked.IsNormalAggressive = false; pirStacked.InitiatesMovementCombat = false; pirStacked.DiceMode = MonsterDiceMode.ImmovableZero;
            var resStackedDef = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { guardStacked, pirStacked }, new[] { p1StackedTest, p2Stacked, p3Stacked }, 1, candidateLandId: 15,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0, resStackedDef.TotalDirectDamageMin);
            Assert.Equal(4, resStackedDef.TotalDirectDamageMax);
            Assert.True(resStackedDef.DirectDamageLethalRisk);
            Assert.Contains(resStackedDef.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdPirateBoss_1004);

            // R3 Recheck #3 (Blocker 1b — unplaced aggressive Guard + earlier-slot teammate sharing P1's tile -> STILL possible KO!):
            var p1LaterShared = MakePlayer(1, slot: 1, landId: 1, hp: 10, maxHp: 10);
            var p2EarlierShared = MakePlayer(2, slot: 0, landId: 1, hp: 10, maxHp: 10);
            var resUnpStacked = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { unpGuard, lmAfterUnp }, new[] { p1LaterShared, p2EarlierShared }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(2, resUnpStacked.TotalDirectDamageMax);
            Assert.True(resUnpStacked.DirectDamageLethalRisk);

            // R3 Recheck #3 (Blocker 2 — Chaos kills unplaced 1-HP Remold P2 before Guard(2) -> Loudmouth(0) MUST NOT suppress actor combat!):
            var chaosKillUnp = MakeMonster(9425, 1039, 10, 50, cdKnown: true, cdRem: 0);
            chaosKillUnp.ActionOrderRank = 1; chaosKillUnp.IsNormalAggressive = false; chaosKillUnp.InitiatesMovementCombat = false; chaosKillUnp.DiceMode = MonsterDiceMode.ImmovableZero;
            var guardAfterChaos = MakeMonster(9426, 1002, 2, 10); guardAfterChaos.FromLandId = 3; guardAfterChaos.ActionOrderRank = 2;
            var lmAfterChaos = MakeMonster(9427, 1031, 0, 50, cdKnown: true, cdRem: 0);
            lmAfterChaos.ActionOrderRank = 3; lmAfterChaos.IsNormalAggressive = false; lmAfterChaos.InitiatesMovementCombat = false; lmAfterChaos.DiceMode = MonsterDiceMode.ImmovableZero;
            var p2UnpRemold = MakePlayer(2, slot: 1, landId: -1, hp: 1, maxHp: 10); p2UnpRemold.HasModityNum = true; p2UnpRemold.HasRemoldMark = true;
            var resUnpTmDead = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { chaosKillUnp, guardAfterChaos, lmAfterChaos }, new[] { p10At1, p2UnpRemold }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(2, resUnpTmDead.TotalDirectDamageMax);
            Assert.True(resUnpTmDead.DirectDamageLethalRisk);
        }

        [Fact]
        public void V13_R4_Batch4A_OfficialMapCombatAndUnknownHpInvariants()
        {
            var ringNodes = new LandNodeSnapshot[20];
            for (int i = 0; i < 20; i++)
                ringNodes[i] = new LandNodeSnapshot(i, new[] { (i + 1) % 20, (i + 19) % 20 });
            var ring20 = new BoardGraph(ringNodes);
            var ctx = new LandingEvaluationContext { Difficulty = 2 };

            // R4-H1 (v1.3.2 regression): P1 at 1 (4/15 HP), P2 unplaced (5/15 HP, Born 1), P3 at 1 (5/15 HP);
            // Guard(2) -> Pirate(12) MUST include Pirate (0-4, possible KO, High), matching fixed P2 at tile 1!
            var p1H1 = MakePlayer(1, slot: 0, landId: 1, hp: 4, maxHp: 15);
            var p2H1Unp = MakePlayer(2, slot: 1, landId: -1, hp: 5, maxHp: 15); p2H1Unp.BornLandId = 1;
            var p2H1Fixed1 = MakePlayer(2, slot: 1, landId: 1, hp: 5, maxHp: 15); p2H1Fixed1.BornLandId = 1;
            var p3H1 = MakePlayer(3, slot: 2, landId: 1, hp: 5, maxHp: 15);
            var g2H1 = MakeMonster(9501, 1002, 2, 10); g2H1.ActionOrderRank = 1;
            var pir12H1 = MakeMonster(9502, 1004, 12, 100, cdKnown: true, cdRem: 0);
            pir12H1.ActionOrderRank = 2; pir12H1.IsNormalAggressive = false; pir12H1.InitiatesMovementCombat = false; pir12H1.DiceMode = MonsterDiceMode.ImmovableZero;

            var resH1Fixed = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { g2H1, pir12H1 }, new[] { p1H1, p2H1Fixed1, p3H1 }, 1, candidateLandId: 1, context: ctx);
            var resH1Unp = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { g2H1, pir12H1 }, new[] { p1H1, p2H1Unp, p3H1 }, 1, candidateLandId: 1, context: ctx);
            Assert.Equal(4, resH1Fixed.TotalDirectDamageMax);
            Assert.True(resH1Fixed.DirectDamageLethalRisk);
            Assert.Equal(0, resH1Unp.TotalDirectDamageMin);
            Assert.Equal(4, resH1Unp.TotalDirectDamageMax);
            Assert.True(resH1Unp.DirectDamageLethalRisk);
            Assert.Equal(LandingThreatSeverity.High, resH1Unp.Severity);
            Assert.Contains(resH1Unp.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdPirateBoss_1004);

            // R4-H2: Both Guard (-1) and rival P2 (-1, 5/15 HP) unplaced, P1 at 1 (4/15 HP), Pirate(12) -> 0-4, Pirate present, possible KO!
            var gUnpH2 = MakeMonster(9503, 1002, -1, 10); gUnpH2.ActionOrderRank = 1;
            var resH2 = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { gUnpH2, pir12H1 }, new[] { p1H1, p2H1Unp }, 1, candidateLandId: 1, context: ctx);
            Assert.Equal(0, resH2.TotalDirectDamageMin);
            Assert.Equal(4, resH2.TotalDirectDamageMax);
            Assert.True(resH2.DirectDamageLethalRisk);
            Assert.Contains(resH2.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdPirateBoss_1004);

            // R4-M3 (1) (v1.3.2 regression): Unknown-HP P1 (MaxHp=8, Whetstone, slot 0) + known 4-HP P2 (slot 1) + Pirate(0):
            // Zero KOs across all 8 fixed HPs (1..3 hit P2; 4 triggers Whetstone -> 3 dmg survives; 5..8 survive 4 dmg)!
            var pir0 = MakeMonster(9504, 1004, 0, 100, cdKnown: true, cdRem: 0);
            pir0.ActionOrderRank = 1; pir0.IsNormalAggressive = false; pir0.InitiatesMovementCombat = false; pir0.DiceMode = MonsterDiceMode.ImmovableZero;
            var p1M3 = MakePlayer(1, slot: 0, landId: 1, hp: 0, maxHp: 8); p1M3.HasHp = false; p1M3.HasWhetstoneBuff = true;
            var p2M3 = MakePlayer(2, slot: 1, landId: 7, hp: 4, maxHp: 10);
            var resM3Rival = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { pir0 }, new[] { p1M3, p2M3 }, 1, candidateLandId: 1, context: ctx);
            Assert.Equal(0, resM3Rival.TotalDirectDamageMin);
            Assert.Equal(4, resM3Rival.TotalDirectDamageMax);
            Assert.False(resM3Rival.DirectDamageLethalRisk);
            // Positive control: 3-HP rival lets P1 win at HP=3 (3 - 3 = 0 KO)!
            var p2M3Ctrl = MakePlayer(2, slot: 1, landId: 7, hp: 3, maxHp: 10);
            var resM3Ctrl = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { pir0 }, new[] { p1M3, p2M3Ctrl }, 1, candidateLandId: 1, context: ctx);
            Assert.True(resM3Ctrl.DirectDamageLethalRisk);

            // R4-M3 (2): Unknown-HP P1 (MaxHp=8, Whetstone) on Immortal Brew (+3 -> [4..8]) + Pirate(0) -> 3-4, NO KO!
            var brewCtx = new LandingEvaluationContext
            {
                Difficulty = 2,
                CandidateSpecs = new[] { new LandingCandidateSpec(1, LandingCandidateKind.ForcedImmortalBrew) }
            };
            var resM3Brew = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { pir0 }, new[] { p1M3 }, 1, candidateLandId: 1, context: brewCtx);
            Assert.Equal(3, resM3Brew.TotalDirectDamageMin);
            Assert.Equal(4, resM3Brew.TotalDirectDamageMax);
            Assert.False(resM3Brew.DirectDamageLethalRisk);

            // R4-M3 (3): Unknown-HP P1 (MaxHp=5, Whetstone, Born 1) on Immortal Brew (+3 -> [4..5]) + Loudmouth(0) -> Crane(0):
            // Exhaustive fixed-HP oracle 1..5 gives 3-4, NO general KO and NO Crane KO!
            var p1M3Cap5 = MakePlayer(1, slot: 0, landId: 1, hp: 0, maxHp: 5); p1M3Cap5.HasHp = false; p1M3Cap5.HasWhetstoneBuff = true; p1M3Cap5.BornLandId = 1;
            var lm0 = MakeMonster(9505, 1031, 0, 50, cdKnown: true, cdRem: 0);
            lm0.ActionOrderRank = 1; lm0.IsNormalAggressive = false; lm0.InitiatesMovementCombat = false; lm0.DiceMode = MonsterDiceMode.ImmovableZero;
            var cr0 = MakeMonster(9506, 1045, 0, 50, cdKnown: true, cdRem: 0);
            cr0.ActionOrderRank = 2; cr0.IsNormalAggressive = false; cr0.InitiatesMovementCombat = false; cr0.DiceMode = MonsterDiceMode.ImmovableZero;
            var resM3Chain = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { lm0, cr0 }, new[] { p1M3Cap5 }, 1, candidateLandId: 1, context: brewCtx);
            Assert.Equal(3, resM3Chain.TotalDirectDamageMin);
            Assert.Equal(4, resM3Chain.TotalDirectDamageMax);
            Assert.False(resM3Chain.DirectDamageLethalRisk);
            Assert.False(resM3Chain.CraneTeleportLethalRisk);

            // R4-L1: Unknown-HP P1 (MaxHp=5, Whetstone) on Gourd Drink (+2 -> [3..5] > 2.5) + Pirate(0) -> exact 4-4 (matching all 5 fixed HPs)!
            var gourdCtx = new LandingEvaluationContext
            {
                Difficulty = 2,
                CandidateSpecs = new[] { new LandingCandidateSpec(1, LandingCandidateKind.ForcedGourdDrink) }
            };
            var resL1 = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { pir0 }, new[] { p1M3Cap5 }, 1, candidateLandId: 1, context: gourdCtx);
            Assert.Equal(4, resL1.TotalDirectDamageMin);
            Assert.Equal(4, resL1.TotalDirectDamageMax);
            Assert.True(resL1.DirectDamageLethalRisk);

            // R4-M4 (1): Unknown-HP P1 (MaxHp=3) + Pirate(0, 4 dmg) -> Guard(2): MUST report DirectDamageLethalCertain=true & ZERO later movement!
            var p1M4Cap3 = MakePlayer(1, slot: 0, landId: 1, hp: 0, maxHp: 3); p1M4Cap3.HasHp = false;
            var g2Later = MakeMonster(9507, 1002, 2, 10); g2Later.ActionOrderRank = 2;
            var resM4Pir = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { pir0, g2Later }, new[] { p1M4Cap3 }, 1, candidateLandId: 1, context: ctx);
            Assert.Equal(4, resM4Pir.TotalDirectDamageMin);
            Assert.Equal(4, resM4Pir.TotalDirectDamageMax);
            Assert.True(resM4Pir.DirectDamageLethalCertain);
            Assert.Equal(0.0, resM4Pir.AnyAttackProbability, 6);
            Assert.Empty(resM4Pir.Entries);

            // R4-M4 (2): Unknown-HP P1 (MaxHp=2, Born 1) + Crane(0, 2 dmg) -> Guard(2): BOTH general & Crane KO certain, ZERO later movement!
            var p1M4Cap2 = MakePlayer(1, slot: 0, landId: 1, hp: 0, maxHp: 2); p1M4Cap2.HasHp = false; p1M4Cap2.BornLandId = 1;
            var cr0First = MakeMonster(9508, 1045, 0, 50, cdKnown: true, cdRem: 0);
            cr0First.ActionOrderRank = 1; cr0First.IsNormalAggressive = false; cr0First.InitiatesMovementCombat = false; cr0First.DiceMode = MonsterDiceMode.ImmovableZero;
            var resM4Crane = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { cr0First, g2Later }, new[] { p1M4Cap2 }, 1, candidateLandId: 1, context: ctx);
            Assert.Equal(2, resM4Crane.TotalDirectDamageMin);
            Assert.Equal(2, resM4Crane.TotalDirectDamageMax);
            Assert.True(resM4Crane.DirectDamageLethalCertain);
            Assert.True(resM4Crane.CraneTeleportLethalCertain);
            Assert.Equal(0.0, resM4Crane.AnyAttackProbability, 6);
            Assert.Empty(resM4Crane.Entries);

            // R4-M4 (3, Recheck Blocker 2a): Unknown-HP P1 (MaxHp=3) + Loudmouth(0) -> Guard(2) -> Pirate(0):
            // Intervening Guard MUST NOT erase DirectDamageLethalCertain (fixed HPs 1,2,3 all die with 2/2/6 dmg)!
            var g2Mid = MakeMonster(9509, 1002, 2, 10); g2Mid.ActionOrderRank = 2;
            var pir0Third = MakeMonster(9510, 1004, 0, 100, cdKnown: true, cdRem: 0);
            pir0Third.ActionOrderRank = 3; pir0Third.IsNormalAggressive = false; pir0Third.InitiatesMovementCombat = false; pir0Third.DiceMode = MonsterDiceMode.ImmovableZero;
            var resM4MidGuard = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { lm0, g2Mid, pir0Third }, new[] { p1M4Cap3 }, 1, candidateLandId: 1, context: ctx);
            Assert.Equal(2, resM4MidGuard.TotalDirectDamageMin);
            Assert.Equal(6, resM4MidGuard.TotalDirectDamageMax);
            Assert.True(resM4MidGuard.DirectDamageLethalCertain);

            // R4-M4 (4, Recheck Blocker 2b): Unplaced Guard (-1) AFTER already-certain Pirate(0) or Crane(0) KO
            // MUST NOT add HasUnresolvedThreats (matching all fixed Guard placements), while non-lethal MaxHp=10 DOES!
            var gUnpLater = MakeMonster(9511, 1002, -1, 10); gUnpLater.ActionOrderRank = 2;
            var resM4PirUnpG = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { pir0, gUnpLater }, new[] { p1M4Cap3 }, 1, candidateLandId: 1, context: ctx);
            Assert.True(resM4PirUnpG.DirectDamageLethalCertain);
            Assert.False(resM4PirUnpG.HasUnresolvedThreats);
            var resM4CrUnpG = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { cr0First, gUnpLater }, new[] { p1M4Cap2 }, 1, candidateLandId: 1, context: ctx);
            Assert.True(resM4CrUnpG.DirectDamageLethalCertain);
            Assert.True(resM4CrUnpG.CraneTeleportLethalCertain);
            Assert.False(resM4CrUnpG.HasUnresolvedThreats);
            var p1M4Cap10 = MakePlayer(1, slot: 0, landId: 1, hp: 0, maxHp: 10); p1M4Cap10.HasHp = false;
            var resM4SurvUnpG = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { pir0, gUnpLater }, new[] { p1M4Cap10 }, 1, candidateLandId: 1, context: ctx);
            Assert.True(resM4SurvUnpG.HasUnresolvedThreats);
        }

        [Fact]
        public void V13_R5_Batch5A_UnplacedReachabilityAndDirectKoInvariants()
        {
            var ringNodes = new LandNodeSnapshot[20];
            for (int i = 0; i < 20; i++)
                ringNodes[i] = new LandNodeSnapshot(i, new[] { (i + 1) % 20, (i + 19) % 20 });
            var ring20 = new BoardGraph(ringNodes);
            var ctx = new LandingEvaluationContext { Difficulty = 4 };

            // R5-H1: Ready Swallow(2) + unplaced slowed Guard (StandardUniform1To10, ExtraMinusMovePoint=10) + Pirate(12)
            // against 8-HP actor at 1: Guard can gain +2 within <=4 of Swallow and reach 1 in <=2 steps -> unresolved & Pirate KO!
            var p1H1 = MakePlayer(1, slot: 0, landId: 1, hp: 8, maxHp: 15);
            var swNear = MakeMonster(9601, MonsterDiceModel.HeroIdSwallow_1043, 2, weight: 20, cdRem: 0, cdKnown: true);
            swNear.ActionOrderRank = 1; swNear.ExtraMinusMovePoint = 10; swNear.IsNormalAggressive = false; swNear.InitiatesMovementCombat = false;
            var gUnpSlow = MakeMonster(9602, 1002, -1, weight: 10);
            gUnpSlow.ActionOrderRank = 2; gUnpSlow.ExtraMinusMovePoint = 10;
            var pir12 = MakeMonster(9603, 1004, 12, weight: 5, cdRem: 0, cdKnown: true);
            pir12.ActionOrderRank = 3; pir12.IsNormalAggressive = false; pir12.InitiatesMovementCombat = false; pir12.DiceMode = MonsterDiceMode.ImmovableZero;

            var resH1NoPir = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { swNear, gUnpSlow }, new[] { p1H1 }, 1, candidateLandId: 1, context: ctx);
            Assert.False(resH1NoPir.IsSafe);
            Assert.True(resH1NoPir.HasUnresolvedThreats);

            var resH1WithPir = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { swNear, gUnpSlow, pir12 }, new[] { p1H1 }, 1, candidateLandId: 1, context: ctx);
            Assert.True(resH1WithPir.HasUnresolvedThreats);
            Assert.Equal(4, resH1WithPir.TotalDirectDamageMin);
            Assert.Equal(4, resH1WithPir.TotalDirectDamageMax);
            Assert.True(resH1WithPir.DirectDamageLethalRisk);

            // R5-H1 negative controls: (a) Far Swallow at 10 (no tile within <=4 of 10 can reach 1 in <=2 steps) -> Safe / no KO;
            // (b) ImmovableZero unplaced monster next to near Swallow(2) -> still Safe.
            var swFar = MakeMonster(9604, MonsterDiceModel.HeroIdSwallow_1043, 10, weight: 20, cdRem: 0, cdKnown: true);
            swFar.ActionOrderRank = 1; swFar.ExtraMinusMovePoint = 10; swFar.IsNormalAggressive = false; swFar.InitiatesMovementCombat = false;
            var resH1FarNoPir = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { swFar, gUnpSlow }, new[] { p1H1 }, 1, candidateLandId: 1, context: ctx);
            Assert.True(resH1FarNoPir.IsSafe);
            Assert.False(resH1FarNoPir.HasUnresolvedThreats);
            var resH1FarWithPir = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { swFar, gUnpSlow, pir12 }, new[] { p1H1 }, 1, candidateLandId: 1, context: ctx);
            Assert.False(resH1FarWithPir.HasUnresolvedThreats);
            Assert.False(resH1FarWithPir.DirectDamageLethalRisk);

            var gImmov = MakeMonster(9605, 1002, -1, weight: 10);
            gImmov.ActionOrderRank = 2; gImmov.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH1Immov = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { swNear, gImmov }, new[] { p1H1 }, 1, candidateLandId: 1, context: ctx);
            Assert.True(resH1Immov.IsSafe);

            // R5-H2 + R5-M2: Unplaced crime-restricted 1068 taunted to zero-crime rival P2 (P1=4/15, P2=5/15, both CrimeNum=0) -> Pirate KO!
            var p1H2 = MakePlayer(1, slot: 0, landId: 1, hp: 4, maxHp: 15); p1H2.CrimeNum = 0;
            var p2H2 = MakePlayer(2, slot: 1, landId: 1, hp: 5, maxHp: 15); p2H2.CrimeNum = 0;
            var crimeTauntUnp = MakeMonster(9606, 1068, -1, weight: 15);
            crimeTauntUnp.ActionOrderRank = 1; crimeTauntUnp.RequiresCrimeTarget = true;
            crimeTauntUnp.IsTaunted = true; crimeTauntUnp.TauntTargetPlayerId = 2;
            var resH2 = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { crimeTauntUnp, pir12 }, new[] { p1H2, p2H2 }, 1, candidateLandId: 1, context: ctx);
            Assert.Equal(0, resH2.TotalDirectDamageMin);
            Assert.Equal(4, resH2.TotalDirectDamageMax);
            Assert.True(resH2.DirectDamageLethalRisk);
            Assert.Equal(LandingThreatSeverity.High, resH2.Severity);
            Assert.True(resH2.HasUnresolvedThreats);

            // R5-M2: Zero-crime untaunted unplaced 1068 against sole zero-crime actor -> Safe (0/20 fixed origins can attack).
            var crimeUntauntUnp = MakeMonster(9607, 1068, -1, weight: 15);
            crimeUntauntUnp.ActionOrderRank = 1; crimeUntauntUnp.RequiresCrimeTarget = true;
            var resM2Crime = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { crimeUntauntUnp }, new[] { p1H2 }, 1, candidateLandId: 1, context: ctx);
            Assert.True(resM2Crime.IsSafe);
            Assert.False(resM2Crime.HasUnresolvedThreats);
            Assert.Equal(LandingThreatSeverity.Safe, resM2Crime.Severity);

            // R5-M2: Isolated in-degree-0 tile with ordinary unplaced Guard -> Safe.
            var isoBoard = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0 }),
                new LandNodeSnapshot(2, new[] { 1 }) // no incoming edge into 2
            });
            var gUnpNorm = MakeMonster(9608, 1002, -1, weight: 10); gUnpNorm.ActionOrderRank = 1;
            var resM2Iso = LandingThreatPredictor.EvaluateCandidate(isoBoard, new[] { gUnpNorm }, new[] { MakePlayer(1, 0, 2, 8, 10) }, 1, candidateLandId: 2, context: ctx);
            Assert.True(resM2Iso.IsSafe);
            Assert.False(resM2Iso.HasUnresolvedThreats);

            // R5-H3: P1 at 0 (8 HP), P2 at 11 (1 HP) on line12, unplaced Guard taunted to P2 -> Pirate:
            // 0/12 fixed origins hit P1 or cause KO -> unplaced must give 4-4, no KO, not unresolved!
            var line12 = BuildLineBoard(12);
            var p1H3 = MakePlayer(1, slot: 0, landId: 0, hp: 8, maxHp: 15);
            var p2H3 = MakePlayer(2, slot: 1, landId: 11, hp: 1, maxHp: 15);
            var gTauntP2Unp = MakeMonster(9609, 1002, -1, weight: 15);
            gTauntP2Unp.ActionOrderRank = 1; gTauntP2Unp.IsTaunted = true; gTauntP2Unp.TauntTargetPlayerId = 2;
            var pirLine = MakeMonster(9610, 1004, 11, weight: 5, cdRem: 0, cdKnown: true);
            pirLine.ActionOrderRank = 2; pirLine.IsNormalAggressive = false; pirLine.InitiatesMovementCombat = false; pirLine.DiceMode = MonsterDiceMode.ImmovableZero;
            for (int u = 0; u < 12; u++)
            {
                var gFix = MakeMonster(9609, 1002, u, weight: 15);
                gFix.ActionOrderRank = 1; gFix.IsTaunted = true; gFix.TauntTargetPlayerId = 2;
                var fx = LandingThreatPredictor.EvaluateCandidate(line12, new[] { gFix, pirLine }, new[] { p1H3, p2H3 }, 1, candidateLandId: 0, context: ctx);
                Assert.False(fx.HasAnyPositiveSupport);
                Assert.False(fx.DirectDamageLethalRisk);
            }
            var resH3 = LandingThreatPredictor.EvaluateCandidate(line12, new[] { gTauntP2Unp, pirLine }, new[] { p1H3, p2H3 }, 1, candidateLandId: 0, context: ctx);
            Assert.Equal(4, resH3.TotalDirectDamageMin);
            Assert.Equal(4, resH3.TotalDirectDamageMax);
            Assert.False(resH3.DirectDamageLethalRisk);
            Assert.False(resH3.HasUnresolvedThreats);

            // R5-H3 positive control: incidental combat on 0-1-2 when Guard at 0 taunted to P2 at 2 crosses P1 at 1 -> KO preserved!
            var line3 = BuildLineBoard(3);
            var p1Inc = MakePlayer(1, slot: 0, landId: 1, hp: 8, maxHp: 15);
            var p2Inc = MakePlayer(2, slot: 1, landId: 2, hp: 1, maxHp: 15);
            var pir3 = MakeMonster(9611, 1004, 2, weight: 5, cdRem: 0, cdKnown: true);
            pir3.ActionOrderRank = 2; pir3.IsNormalAggressive = false; pir3.InitiatesMovementCombat = false; pir3.DiceMode = MonsterDiceMode.ImmovableZero;
            var resH3Inc = LandingThreatPredictor.EvaluateCandidate(line3, new[] { gTauntP2Unp, pir3 }, new[] { p1Inc, p2Inc }, 1, candidateLandId: 1, context: ctx);
            Assert.True(resH3Inc.HasUnresolvedThreats);
            Assert.True(resH3Inc.DirectDamageLethalRisk);

            // R5-H4: Unplaced Lonely 1048 (StandardUniform1To10, ExtraMinusMovePoint=10, known absent held haste) -> Pirate(12)
            // against sole 8-HP actor at 1: 0/20 fixed origins can hit (<=4 -> 0 steps; >4 -> 2 steps < 5) -> 4-4, no KO!
            var lonelyUnp = MakeMonster(9612, MonsterDiceModel.HeroIdLonelyBoss_1048, -1, weight: 15);
            lonelyUnp.ActionOrderRank = 1; lonelyUnp.ExtraMinusMovePoint = 10;
            lonelyUnp.HasLonelyHasteKnown = true; lonelyUnp.HasLonelyHasteBuff = false;
            for (int u = 0; u < 20; u++)
            {
                var lFix = MakeMonster(9612, MonsterDiceModel.HeroIdLonelyBoss_1048, u, weight: 15);
                lFix.ActionOrderRank = 1; lFix.ExtraMinusMovePoint = 10;
                lFix.HasLonelyHasteKnown = true; lFix.HasLonelyHasteBuff = false;
                var fx = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { lFix, pir12 }, new[] { p1H1 }, 1, candidateLandId: 1, context: ctx);
                Assert.False(fx.HasAnyPositiveSupport);
                Assert.False(fx.DirectDamageLethalRisk);
            }
            var resH4 = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { lonelyUnp, pir12 }, new[] { p1H1 }, 1, candidateLandId: 1, context: ctx);
            Assert.Equal(4, resH4.TotalDirectDamageMin);
            Assert.Equal(4, resH4.TotalDirectDamageMax);
            Assert.False(resH4.DirectDamageLethalRisk);
            Assert.False(resH4.HasUnresolvedThreats);

            // R5-H4 positive control: ExtraMinusMovePoint=8 gives 2 steps even when within <=4 -> reachable & KO risk!
            var lonelyReach = MakeMonster(9613, MonsterDiceModel.HeroIdLonelyBoss_1048, -1, weight: 15);
            lonelyReach.ActionOrderRank = 1; lonelyReach.ExtraMinusMovePoint = 8;
            lonelyReach.HasLonelyHasteKnown = true; lonelyReach.HasLonelyHasteBuff = false;
            var resH4Pos = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { lonelyReach, pir12 }, new[] { p1H1 }, 1, candidateLandId: 1, context: ctx);
            Assert.True(resH4Pos.HasUnresolvedThreats);
            Assert.True(resH4Pos.DirectDamageLethalRisk);

            // R5-M1: Whetstone actor cap 5 at 1, Guard(2) -> skill-only Pirate(12) -> skill-only Bear(2):
            // Both Unknown HP AND Known 5/5 MUST report 3-5 AND DirectDamageLethalCertain = true!
            var p1M1Unk = MakePlayer(1, slot: 0, landId: 1, hp: 0, maxHp: 5); p1M1Unk.HasHp = false; p1M1Unk.HasWhetstoneBuff = true;
            var p1M1Known = MakePlayer(1, slot: 0, landId: 1, hp: 5, maxHp: 5); p1M1Known.HasWhetstoneBuff = true;
            var gM1 = MakeMonster(9614, 1002, 2, weight: 20); gM1.ActionOrderRank = 1;
            var pirM1 = MakeMonster(9615, 1004, 12, weight: 10, cdRem: 0, cdKnown: true);
            pirM1.ActionOrderRank = 2; pirM1.IsNormalAggressive = false; pirM1.InitiatesMovementCombat = false; pirM1.DiceMode = MonsterDiceMode.ImmovableZero;
            var bearM1 = MakeMonster(9616, MonsterDiceModel.HeroIdCollectorBear_1073, 2, weight: 5, cdRem: 0, cdKnown: true);
            bearM1.ActionOrderRank = 3; bearM1.IsNormalAggressive = false; bearM1.InitiatesMovementCombat = false; bearM1.DiceMode = MonsterDiceMode.ImmovableZero;

            var resM1Unk = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { gM1, pirM1, bearM1 }, new[] { p1M1Unk }, 1, candidateLandId: 1, context: ctx);
            var resM1Known = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { gM1, pirM1, bearM1 }, new[] { p1M1Known }, 1, candidateLandId: 1, context: ctx);
            Assert.Equal(3, resM1Unk.TotalDirectDamageMin);
            Assert.Equal(5, resM1Unk.TotalDirectDamageMax);
            Assert.True(resM1Unk.DirectDamageLethalCertain);
            Assert.Equal(3, resM1Known.TotalDirectDamageMin);
            Assert.Equal(5, resM1Known.TotalDirectDamageMax);
            Assert.True(resM1Known.DirectDamageLethalRisk);
            Assert.True(resM1Known.DirectDamageLethalCertain);
        }

        [Fact]
        public void V13_R5_Batch5C_DenseOverflowImpossibilityProofs()
        {
            // Checked-in 257-node dense cyclic overflow fixture (max finite directed distance = 3 <= 5, sink = 256, in-degree(0) = 0).
            var astra257Nodes = new LandNodeSnapshot[257];
            var out0 = new int[256];
            for (int i = 0; i < 256; i++) out0[i] = i + 1;
            astra257Nodes[0] = new LandNodeSnapshot(0, out0);
            var out1 = new int[254];
            for (int i = 0; i < 254; i++) out1[i] = i + 2;
            astra257Nodes[1] = new LandNodeSnapshot(1, out1);
            for (int i = 2; i <= 255; i++)
            {
                var nbs = new List<int>(50) { 1 };
                for (int step = 1; step <= 48; step++)
                    nbs.Add(2 + ((i - 2 + step) % 254));
                if (i >= 192) nbs.Add(256);
                astra257Nodes[i] = new LandNodeSnapshot(i, nbs.ToArray());
            }
            astra257Nodes[256] = new LandNodeSnapshot(256, Array.Empty<int>());
            var g257 = new BoardGraph(astra257Nodes);
            var ctx = new LandingEvaluationContext { Difficulty = 2 };

            MonsterState MakeSkillOnly(long id, int heroId, int landId, int rank)
            {
                var m = MakeMonster(id, heroId, landId, weight: rank * 10, cdRem: 0, cdKnown: true);
                m.ActionOrderRank = rank;
                m.IsNormalAggressive = false;
                m.InitiatesMovementCombat = false;
                m.DiceMode = MonsterDiceMode.ImmovableZero;
                return m;
            }

            // 1) R5-L2 / R4-L2: Shielded 2-HP actor at 0, unknown Born, ready Crane(0) -> ready unplaced Jelly(-1):
            //    Max finite directed distance on g257 is 3 <= 5 => Jelly is impossible => 0-0, no Jelly entry, no KO!
            var pShield2 = MakePlayer(1, slot: 0, landId: 0, hp: 2, maxHp: 10);
            pShield2.BornLandId = -1;
            pShield2.HasSkillDamageInvuln = true;
            var crane0 = MakeSkillOnly(9701, MonsterDiceModel.HeroIdCrane_1045, 0, rank: 1);
            var jellyUnp = MakeSkillOnly(9702, MonsterDiceModel.HeroIdJellyMage_1022, -1, rank: 2);
            var resJellyImp = LandingThreatPredictor.EvaluateCandidate(g257, new[] { crane0, jellyUnp }, new[] { pShield2 }, 1, candidateLandId: 0, context: ctx);
            Assert.Equal(0, resJellyImp.TotalDirectDamageMin);
            Assert.Equal(0, resJellyImp.TotalDirectDamageMax);
            Assert.False(resJellyImp.DirectDamageLethalRisk);
            Assert.DoesNotContain(resJellyImp.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdJellyMage_1022);

            // 2) Pre-Crane action order: ready casters placed at sink 256 BEFORE Crane(0) while actor is at 0
            //    must NEVER be invented by overflow widening; pre-Crane shielded Pirate must stay 0 (NOT inflated to 4)!
            var craneRank2 = MakeSkillOnly(9703, MonsterDiceModel.HeroIdCrane_1045, 0, rank: 2);
            var jellyRank3 = MakeSkillOnly(9704, MonsterDiceModel.HeroIdJellyMage_1022, -1, rank: 3);
            int[] preSinkHeroes =
            {
                MonsterDiceModel.HeroIdLoudmouth_1031,
                MonsterDiceModel.HeroIdCollectorBear_1073,
                MonsterDiceModel.HeroIdFirecracker_1016,
                MonsterDiceModel.HeroIdGawuKid_1071,
                MonsterDiceModel.HeroIdPinata_1040,
                MonsterDiceModel.HeroIdHalberd_1010,
                MonsterDiceModel.HeroIdToyDino_1072
            };
            for (int hi = 0; hi < preSinkHeroes.Length; hi++)
            {
                int hid = preSinkHeroes[hi];
                var preM = MakeSkillOnly(9710 + hi, hid, 256, rank: 1);
                if (hid == MonsterDiceModel.HeroIdFirecracker_1016) { preM.HasLiveAttack = true; preM.LiveAttack = 7; }
                if (hid == MonsterDiceModel.HeroIdGawuKid_1071) { preM.Has1071HighDiffPassive = true; }
                var resPre = LandingThreatPredictor.EvaluateCandidate(g257, new[] { preM, craneRank2, jellyRank3 }, new[] { pShield2 }, 1, candidateLandId: 0, context: ctx);
                Assert.DoesNotContain(resPre.DirectDamageEntries, e => e.HeroId == hid);
                Assert.Equal(0, resPre.TotalDirectDamageMax);
                Assert.False(resPre.DirectDamageLethalRisk);
            }

            var prePirate = MakeSkillOnly(9720, MonsterDiceModel.HeroIdPirateBoss_1004, 256, rank: 1);
            var pShield10 = MakePlayer(1, slot: 0, landId: 0, hp: 10, maxHp: 10);
            pShield10.BornLandId = -1;
            pShield10.HasSkillDamageInvuln = true;
            var resPrePir = LandingThreatPredictor.EvaluateCandidate(g257, new[] { prePirate, craneRank2, jellyRank3 }, new[] { pShield10 }, 1, candidateLandId: 0, context: ctx);
            Assert.Contains(resPrePir.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdPirateBoss_1004 && e.MaxDamage == 0);
            Assert.Equal(2, resPrePir.TotalDirectDamageMax); // Pirate absorbed by shield (0), Crane deals 2!

            // 3) Earlier-slot higher-HP rival on actor's tile 0: pre-Crane unplaced Firecracker/Bear/Gawu/Pinata/Pirate -> 0 actor entries,
            //    AND post-Crane global Pirate with guaranteed unbeatable earlier-slot higher-HP rival -> 0 Pirate entries!
            var rivalP1 = MakePlayer(10, slot: 0, landId: 0, hp: 20, maxHp: 20); rivalP1.BornLandId = 0;
            var actorP2 = MakePlayer(20, slot: 1, landId: 0, hp: 2, maxHp: 10); actorP2.BornLandId = -1; actorP2.HasSkillDamageInvuln = true;
            int[] unpRivalHeroes =
            {
                MonsterDiceModel.HeroIdFirecracker_1016,
                MonsterDiceModel.HeroIdCollectorBear_1073,
                MonsterDiceModel.HeroIdGawuKid_1071,
                MonsterDiceModel.HeroIdPinata_1040,
                MonsterDiceModel.HeroIdPirateBoss_1004
            };
            for (int hi = 0; hi < unpRivalHeroes.Length; hi++)
            {
                int hid = unpRivalHeroes[hi];
                var unpM = MakeSkillOnly(9730 + hi, hid, -1, rank: 1);
                if (hid == MonsterDiceModel.HeroIdFirecracker_1016) { unpM.HasLiveAttack = true; unpM.LiveAttack = 7; }
                var resRival = LandingThreatPredictor.EvaluateCandidate(g257, new[] { unpM, craneRank2, jellyRank3 }, new[] { rivalP1, actorP2 }, 20, candidateLandId: 0, context: ctx);
                Assert.DoesNotContain(resRival.DirectDamageEntries, e => e.HeroId == hid);
            }

            var postPirateUnp = MakeSkillOnly(9740, MonsterDiceModel.HeroIdPirateBoss_1004, -1, rank: 2);
            var resPostPirRival = LandingThreatPredictor.EvaluateCandidate(g257, new[] { crane0, postPirateUnp, jellyRank3 }, new[] { rivalP1, actorP2 }, 20, candidateLandId: 0, context: ctx);
            Assert.DoesNotContain(resPostPirRival.DirectDamageEntries, e => e.HeroId == MonsterDiceModel.HeroIdPirateBoss_1004);
        }

        [Fact]
        public void V13_R5_RecheckBlockers_BearTaunterKo_CraneWorstCaseActorReloc_FarSwallowRecipients()
        {
            var line15 = BuildLineBoard(15);
            var ctx = new LandingEvaluationContext { Difficulty = 4 };

            // Recheck Blocker #1: Unplaced ready movement-capable Bear (1073) taunted to 1-HP P2 at 10,
            // P1 at 0 (8/15 HP), then skill-only Pirate at 12: Bear's own pre-walk skill can KO P2,
            // clearing the taunt so Bear walks into P1 -> MUST preserve DirectDamageLethalRisk & HasReachableUnplacedCombatant!
            var p1B1 = MakePlayer(1, slot: 0, landId: 0, hp: 8, maxHp: 15);
            var p2B1 = MakePlayer(2, slot: 1, landId: 10, hp: 1, maxHp: 15);
            var bearUnp = MakeMonster(9801, MonsterDiceModel.HeroIdCollectorBear_1073, -1, weight: 10, cdRem: 0, cdKnown: true);
            bearUnp.ActionOrderRank = 1; bearUnp.IsTaunted = true; bearUnp.TauntTargetPlayerId = 2;
            var pir12 = MakeMonster(9802, MonsterDiceModel.HeroIdPirateBoss_1004, 12, weight: 20, cdRem: 0, cdKnown: true);
            pir12.ActionOrderRank = 2; pir12.IsNormalAggressive = false; pir12.InitiatesMovementCombat = false; pir12.DiceMode = MonsterDiceMode.ImmovableZero;
            var resB1 = LandingThreatPredictor.EvaluateCandidate(line15, new[] { bearUnp, pir12 }, new[] { p1B1, p2B1 }, 1, candidateLandId: 0, context: ctx);
            Assert.True(resB1.HasReachableUnplacedCombatant);
            Assert.True(resB1.DirectDamageLethalRisk);

            // Recheck Blocker #2: Crane(10) teleports P1 (10 -> Born 1), P2 at 0 (Born 0), unplaced Guard taunted to P1,
            // then Guard at 2 facing 3 taunted to P2: Worst-case DP MUST relocate P1 to Born 1 so unplaced Guard
            // can cross/KO P2 -> MinAnyAttackProbability MUST drop to 0 (NOT false 100% certainty)!
            var p1B2 = MakePlayer(1, slot: 0, landId: 10, hp: 12, maxHp: 15); p1B2.BornLandId = 1;
            var p2B2 = MakePlayer(2, slot: 1, landId: 0, hp: 10, maxHp: 15); p2B2.BornLandId = 0;
            var craneB2 = MakeMonster(9803, MonsterDiceModel.HeroIdCrane_1045, 10, weight: 10, cdRem: 0, cdKnown: true);
            craneB2.ActionOrderRank = 1; craneB2.IsNormalAggressive = false; craneB2.InitiatesMovementCombat = false; craneB2.DiceMode = MonsterDiceMode.ImmovableZero;
            var gUnpTauntP1 = MakeMonster(9804, 1002, -1, weight: 20);
            gUnpTauntP1.ActionOrderRank = 2; gUnpTauntP1.IsTaunted = true; gUnpTauntP1.TauntTargetPlayerId = 1;
            var g2TauntP2 = MakeMonster(9805, 1002, 2, weight: 30);
            g2TauntP2.ActionOrderRank = 3; g2TauntP2.FrontNodeIds = new[] { 3 }; g2TauntP2.IsTaunted = true; g2TauntP2.TauntTargetPlayerId = 2;
            var resB2 = LandingThreatPredictor.EvaluateCandidate(line15, new[] { craneB2, gUnpTauntP1, g2TauntP2 }, new[] { p1B2, p2B2 }, 1, candidateLandId: 10, context: ctx);
            Assert.True(resB2.WillBeTeleportedByCrane);
            Assert.False(resB2.IsAnyAttackExactCertain);
            Assert.Equal(0.0, resB2.MinAnyAttackProbability, 6);

            // Recheck Blocker #3: Far ready Swallow(12) + unplaced aggressive slowed Swallow(1043) or Crane(1045) at CD=3
            // (penalty 10) + Pirate(12) against sole 8-HP P1 at 1: MUST NOT invent reachable combat or Pirate KO,
            // while near Swallow(2) MUST preserve reachable combat & Pirate KO!
            var p1B3 = MakePlayer(1, slot: 0, landId: 1, hp: 8, maxHp: 15);
            var swFar = MakeMonster(9806, MonsterDiceModel.HeroIdSwallow_1043, 12, weight: 10, cdRem: 0, cdKnown: true);
            swFar.ActionOrderRank = 1; swFar.ExtraMinusMovePoint = 10; swFar.IsNormalAggressive = false; swFar.InitiatesMovementCombat = false;
            var swNear = MakeMonster(9807, MonsterDiceModel.HeroIdSwallow_1043, 2, weight: 10, cdRem: 0, cdKnown: true);
            swNear.ActionOrderRank = 1; swNear.ExtraMinusMovePoint = 10; swNear.IsNormalAggressive = false; swNear.InitiatesMovementCombat = false;
            int[] recipientHeroes = { MonsterDiceModel.HeroIdSwallow_1043, MonsterDiceModel.HeroIdCrane_1045 };
            for (int ri = 0; ri < recipientHeroes.Length; ri++)
            {
                var recip = MakeMonster(9810 + ri, recipientHeroes[ri], -1, weight: 20, cdRem: 3, cdKnown: true);
                recip.ActionOrderRank = 2; recip.ExtraMinusMovePoint = 10;
                recip.IsNormalAggressive = true; recip.InitiatesMovementCombat = true; recip.DiceMode = MonsterDiceMode.StandardUniform1To10;
                var pirB3 = MakeMonster(9820 + ri, MonsterDiceModel.HeroIdPirateBoss_1004, 12, weight: 30, cdRem: 0, cdKnown: true);
                pirB3.ActionOrderRank = 3; pirB3.IsNormalAggressive = false; pirB3.InitiatesMovementCombat = false; pirB3.DiceMode = MonsterDiceMode.ImmovableZero;

                var resFar = LandingThreatPredictor.EvaluateCandidate(line15, new[] { swFar, recip, pirB3 }, new[] { p1B3 }, 1, candidateLandId: 1, context: ctx);
                Assert.False(resFar.HasReachableUnplacedCombatant);
                Assert.False(resFar.DirectDamageLethalRisk);
                Assert.Equal(4, resFar.TotalDirectDamageMin);
                Assert.Equal(4, resFar.TotalDirectDamageMax);

                var resNear = LandingThreatPredictor.EvaluateCandidate(line15, new[] { swNear, recip, pirB3 }, new[] { p1B3 }, 1, candidateLandId: 1, context: ctx);
                Assert.True(resNear.HasReachableUnplacedCombatant);
                Assert.True(resNear.DirectDamageLethalRisk);
            }

            // Bonus (>256-node sparse line H3): 257-node bidirectional line, P1 at 0 (8 HP), P2 at 11 (1 HP),
            // unplaced Guard taunted to P2 -> Pirate at 12: 0/257 origins hit P1 -> 4-4, no KO, not unresolved!
            var line257 = BuildLineBoard(257);
            var g257Taunt = MakeMonster(9830, 1002, -1, weight: 10);
            g257Taunt.ActionOrderRank = 1; g257Taunt.IsTaunted = true; g257Taunt.TauntTargetPlayerId = 2;
            var resLine257 = LandingThreatPredictor.EvaluateCandidate(line257, new[] { g257Taunt, pir12 }, new[] { p1B1, MakePlayer(2, 1, 11, 1, 15) }, 1, candidateLandId: 0, context: ctx);
            Assert.Equal(4, resLine257.TotalDirectDamageMin);
            Assert.Equal(4, resLine257.TotalDirectDamageMax);
            Assert.False(resLine257.DirectDamageLethalRisk);
            Assert.False(resLine257.HasUnresolvedThreats);
        }
    }
}
