using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Tests
{
    public class TrendyMage1076Tests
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

        private static TrackedPlayer MakePlayer(
            long id, int slot, int landId, int hp = 10, int maxHp = 10,
            int crime = 0, bool hasCrime = true, bool completeBuffs = true, int bornLandId = 0)
        {
            return new TrackedPlayer
            {
                PlayerId = id, Slot = slot, Name = "P" + (slot + 1),
                LandId = landId, BornLandId = bornLandId,
                Hp = hp, MaxHp = maxHp, HasHp = true,
                CrimeNum = crime, HasCrimeNum = hasCrime,
                IsAlive = true, IsTargetable = true, IsSkillTargetable = true,
                CanBeAttacked = true, HasCompleteBuffInventory = completeBuffs,
                HasModityNum = true
            };
        }

        private static MonsterState MakeMonster(
            long id, int heroId, int landId, int rank,
            bool combat = false, int cdRem = 0, bool cdKnown = true,
            bool requiresCrime = false, bool completeBuffs = true)
        {
            return new MonsterState
            {
                MonsterId = id, HeroId = heroId, CurrentLandId = landId, FromLandId = -1,
                ActionOrderRank = rank, ActionWeight = rank,
                Hp = 24, MaxHp = 24, HasHp = true,
                IsNormalAggressive = true, InitiatesMovementCombat = combat,
                DiceMode = combat ? MonsterDiceMode.StandardUniform1To10 : MonsterDiceMode.ImmovableZero,
                ActiveSkillCooldownRemaining = cdRem, ActiveSkillCooldownKnown = cdKnown,
                RequiresCrimeTarget = requiresCrime, HasCompleteBuffInventory = completeBuffs
            };
        }

        [Theory]
        [InlineData(-2, 6)]
        [InlineData(0, 6)]
        [InlineData(1, 5)]
        [InlineData(2, 4)]
        [InlineData(4, 2)]
        [InlineData(5, 1)]
        [InlineData(6, 1)]
        [InlineData(13, 1)]
        [InlineData(int.MaxValue, 1)]
        public void TrendyMage1076_BaseDamageFormula_AndMetadata(int crime, int expected)
        {
            Assert.Equal(expected, MonsterDiceModel.GetTrendyMageBaseDamage(crime));
            Assert.True(MonsterDiceModel.HasModeledDirectDamageAbility(MonsterDiceModel.HeroIdTrendyMage_1076));
            Assert.Equal(MonsterDiceModel.SkillIdShadowMissile_107601, MonsterDiceModel.GetModeledActiveSkillId(1076));
            Assert.True(MonsterDiceModel.IsModeledActiveSkillId(107601));
            Assert.Equal(1076, MonsterDiceModel.ResolveHeroIdForActiveSkill(107601));
            Assert.Equal(1, MonsterDiceModel.GetDefaultModeledSkillCooldown(1076));
            Assert.True(MonsterDiceModel.IsMinExclusiveRangeSkillHero(1076, out int r));
            Assert.Equal(6, r);
            Assert.False(MonsterDiceModel.IsNonMovementCombatHero(1076));
        }

        [Fact]
        public void TrendyMage1076_Dist6Safe_Dist7HitsHighestHpWithCrimeReduction()
        {
            var board = BuildLineBoard(9);
            var mage = MakeMonster(76, 1076, 0, rank: 1);
            var ctx = new LandingEvaluationContext { MapId = 82016, Difficulty = 2 };

            var safeActor = MakePlayer(1, 0, 6, hp: 12, maxHp: 12, crime: 0);
            var safeRes = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { mage }, new[] { safeActor }, 1, 6, 6, false, ctx);
            Assert.Empty(safeRes.DirectDamageEntries);

            var tmAt6 = MakePlayer(1, 0, 6, hp: 15, maxHp: 15, crime: 0);
            var actorAt7 = MakePlayer(2, 1, 7, hp: 10, maxHp: 10, crime: 2);
            var hitRes = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { mage }, new[] { tmAt6, actorAt7 }, 2, 7, 6, false, ctx);
            var entry = Assert.Single(hitRes.DirectDamageEntries);
            Assert.Equal(1076, entry.HeroId);
            Assert.Equal(107601, entry.SkillId);
            Assert.Equal("潮流巫师", entry.MonsterName);
            Assert.Equal(4, entry.MinDamage);
            Assert.Equal(4, entry.MaxDamage);
            Assert.True(entry.IsCertain);
            Assert.False(entry.IsUncertain);
            Assert.Equal("6格外最高血(罪证减伤)", entry.ConditionNote);
        }

        [Fact]
        public void TrendyMage1076_ModifiersStackAfterBaseFloor_AndUnknownCrimeWidens()
        {
            var board = BuildLineBoard(9);
            var mage = MakeMonster(76, 1076, 0, rank: 1);
            var ctx = new LandingEvaluationContext { MapId = 82016, Difficulty = 2 };

            var actorTc = MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 8);
            actorTc.HasTrueCulpritMark = true;
            var tcEntry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { mage }, new[] { actorTc }, 1, 7, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(3, tcEntry.MinDamage);
            Assert.Equal(3, tcEntry.MaxDamage);

            actorTc.HasNancyPvePassiveBuff = true;
            var nancyCondEntry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { mage }, new[] { actorTc }, 1, 7, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(2, nancyCondEntry.MinDamage);
            Assert.Equal(3, nancyCondEntry.MaxDamage);

            actorTc.HasNancyFirewallBuff = true;
            var nancyBothEntry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { mage }, new[] { actorTc }, 1, 7, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(2, nancyBothEntry.MinDamage);
            Assert.Equal(2, nancyBothEntry.MaxDamage);

            actorTc.HasSkillDamageInvuln = true;
            var shieldEntry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { mage }, new[] { actorTc }, 1, 7, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(0, shieldEntry.MinDamage);
            Assert.Equal(0, shieldEntry.MaxDamage);

            var unkCrime = MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 0, hasCrime: false, completeBuffs: true);
            var unkEntry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { mage }, new[] { unkCrime }, 1, 7, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(1, unkEntry.MinDamage);
            Assert.Equal(6, unkEntry.MaxDamage);
            Assert.True(unkEntry.IsUncertain);
            Assert.Equal("6格外最高血(罪证待确认)", unkEntry.ConditionNote);

            var incBuff = MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 2, hasCrime: true, completeBuffs: false);
            var incEntry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { mage }, new[] { incBuff }, 1, 7, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(0, incEntry.MinDamage);
            // baseMax=4 (confirmed crimeMin=2) + up to 2 unobserved 2000801 (+2) + unobserved 10671302 (+2) = 8.
            Assert.Equal(8, incEntry.MaxDamage);
            Assert.True(incEntry.IsUncertain);

            var incUnkCrime = MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 0, hasCrime: false, completeBuffs: false);
            var incUnkEntry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { mage }, new[] { incUnkCrime }, 1, 7, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(10, incUnkEntry.MaxDamage); // baseMax=6 + 2 + 2 = 10 -> confirms crimeMin=2 tightened upper bound!
        }

        [Fact]
        public void TrendyMage1076_Warden1067_CrimeMaxWidening_ConfirmedRevealedAndIncompleteBuffs()
        {
            var board = BuildLineBoard(9);
            var actor = MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 1);
            var mage = MakeMonster(76, 1076, 0, rank: 2);
            var ctx = new LandingEvaluationContext { MapId = 82016, Difficulty = 2 };

            var unrevealedWarden = MakeMonster(67, 1067, 1, rank: 1, combat: false, requiresCrime: true, completeBuffs: true);
            var exactEntry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { unrevealedWarden, mage }, new[] { actor }, 1, 7, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(5, exactEntry.MinDamage);
            Assert.Equal(5, exactEntry.MaxDamage);
            Assert.True(exactEntry.IsCertain);

            var revealedWarden = MakeMonster(67, 1067, 1, rank: 1, combat: false, requiresCrime: false, completeBuffs: true);
            var revEntry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { revealedWarden, mage }, new[] { actor }, 1, 7, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(4, revEntry.MinDamage);
            Assert.Equal(5, revEntry.MaxDamage);
            Assert.True(revEntry.IsUncertain);
            Assert.Equal("6格外最高血(罪证待确认)", revEntry.ConditionNote);

            var unknownRevealWarden = MakeMonster(67, 1067, 1, rank: 1, combat: false, requiresCrime: true, completeBuffs: false);
            var unkRevEntry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { unknownRevealWarden, mage }, new[] { actor }, 1, 7, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(4, unkRevEntry.MinDamage);
            Assert.Equal(5, unkRevEntry.MaxDamage);
            Assert.True(unkRevEntry.IsUncertain);
        }

        [Fact]
        public void TrendyMage1076_Guard1068AndTeapot1069_CombatDynamicCrimeBounds()
        {
            var board = BuildLineBoard(9);
            var mage = MakeMonster(76, 1076, 0, rank: 2);
            var ctx = new LandingEvaluationContext { MapId = 82016, Difficulty = 2 };

            // Guard 1068 at tile 6 fights actor at tile 7: under v1.4.0's no-combat-KO policy, counter-kill 106811 (+1)
            // is excluded, so crime stays exact [1, 1] => exact dmg [5, 5].
            var guard = MakeMonster(68, 1068, 6, rank: 1, combat: true, requiresCrime: false, completeBuffs: true);
            guard.FrontNodeIds = new[] { 7 };
            var actorC1 = MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 1);
            var gEntry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { guard, mage }, new[] { actorC1 }, 1, 7, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(5, gEntry.MinDamage);
            Assert.Equal(5, gEntry.MaxDamage);
            Assert.True(gEntry.IsCertain);

            // Sin Teapot 1069 at tile 6 facing tile 7 (dist=1 -> 100% active challenge):
            //   106911 definitely steals 1 crime (2 -> 1), no counter-kill 106912 transfer => exact dmg [5, 5].
            var teapot = MakeMonster(69, 1069, 6, rank: 1, combat: true);
            teapot.FrontNodeIds = new[] { 7 };
            var actorC2 = MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 2);
            var t2Entry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { teapot, mage }, new[] { actorC2 }, 1, 7, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(5, t2Entry.MinDamage);
            Assert.Equal(5, t2Entry.MaxDamage);
            Assert.True(t2Entry.IsCertain);

            // Partial-reach Sin Teapot 1069 (dist=8 -> 30% hit on actor at tile 8, crime=2):
            //   70% miss keeps crime=2 (4 dmg), 30% hit steals 1 -> crime=1 (5 dmg) => dmg [4, 5], uncertain!
            var teapotFar = MakeMonster(69, 1069, 0, rank: 1, combat: true);
            teapotFar.FrontNodeIds = new[] { 1 };
            var t2FarEntry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { teapotFar, mage }, new[] { MakePlayer(1, 0, 8, hp: 10, maxHp: 10, crime: 2) }, 1, 8, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(4, t2FarEntry.MinDamage);
            Assert.Equal(5, t2FarEntry.MaxDamage);
            Assert.True(t2FarEntry.IsUncertain);
            Assert.Equal("6格外最高血(罪证待确认)", t2FarEntry.ConditionNote);

            // crime=5 -> exact 4 (100% steal) => dmg [2, 2]; crime=6 -> exact 5 => floor dmg [1, 1]!
            var t5Entry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { teapot, mage }, new[] { MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 5) }, 1, 7, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(2, t5Entry.MinDamage);
            Assert.Equal(2, t5Entry.MaxDamage);

            var t6Entry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { teapot, mage }, new[] { MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 6) }, 1, 7, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(1, t6Entry.MinDamage);
            Assert.Equal(1, t6Entry.MaxDamage);
        }

        [Fact]
        public void TrendyMage1076_RevealedWarden1067_SkillAndCounterKillStack_AndDownstreamPirate1004()
        {
            var board = BuildLineBoard(9);
            var ctx = new LandingEvaluationContext { MapId = 82016, Difficulty = 2 };

            // Revealed 1067 at tile 6 fights actor at tile 7: ONLY 106702 (+1, unknown CD) applies;
            // counter-kill 106711 (+1) is excluded under no-combat-KO policy => crime [0, 1] => dmg [5, 6].
            var revWardenCombat = MakeMonster(67, 1067, 6, rank: 1, combat: true, requiresCrime: false, completeBuffs: true);
            revWardenCombat.FrontNodeIds = new[] { 7 };
            var mage = MakeMonster(76, 1076, 0, rank: 2);
            var stackedEntry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { revWardenCombat, mage }, new[] { MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 0) },
                1, 7, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(5, stackedEntry.MinDamage);
            Assert.Equal(6, stackedEntry.MaxDamage);

            // Downstream Pirate 1004 sensitivity to teammate crime change from revealed 1067:
            //   tm (Slot 0, HP=10, tile 7, crime=0), actor (Slot 1, HP=5, tile 1).
            //   Without 1067: 1076 hits tm for 6 -> tm HP=4 < 5 -> Pirate 1004 CERTAINLY hits actor (4 dmg).
            //   With revealed 1067: 106702 may raise tm crime to 1 -> 1076 deals 5 -> tm HP=5 ties actor & wins earlier Slot 0 -> NOT certain!
            var pirate = MakeMonster(4, 1004, 0, rank: 3);
            var tm = MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 0);
            var actor = MakePlayer(2, 1, 1, hp: 5, maxHp: 5, crime: 0);
            var noWarden = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { mage, pirate }, new[] { tm, actor }, 2, 1, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(1004, noWarden.HeroId);
            Assert.True(noWarden.IsCertain);

            var revWardenStill = MakeMonster(67, 1067, 2, rank: 1, combat: false, requiresCrime: false, completeBuffs: true);
            var withWarden = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { revWardenStill, mage, pirate }, new[] { tm, actor }, 2, 1, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(1004, withWarden.HeroId);
            Assert.False(withWarden.IsCertain);
            Assert.True(withWarden.IsUncertain);
        }

        [Fact]
        public void TrendyMage1076_CooldownAndLargeBoard265_PlacedAndUnplacedReverseBfsWithJelly1022()
        {
            var line = BuildLineBoard(9);
            var ctx = new LandingEvaluationContext { MapId = 82016, Difficulty = 2 };
            var mageOnCd = MakeMonster(76, 1076, 0, rank: 1, cdRem: 1, cdKnown: true);
            Assert.Empty(LandingThreatPredictor.EvaluateCandidate(
                line, new[] { mageOnCd }, new[] { MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 0) },
                1, 7, 6, false, ctx).DirectDamageEntries);

            // Directed 265-node board: chain 0->1->...->8 plus 256 hub leaves (9..264) all fed by predecessor 1.
            var nodes = new LandNodeSnapshot[265];
            var from1 = new List<int>(257) { 2 };
            for (int k = 9; k < 265; k++) from1.Add(k);
            nodes[0] = new LandNodeSnapshot(0, new[] { 1 });
            nodes[1] = new LandNodeSnapshot(1, from1.ToArray());
            for (int i = 2; i < 8; i++) nodes[i] = new LandNodeSnapshot(i, new[] { i + 1 });
            nodes[8] = new LandNodeSnapshot(8, Array.Empty<int>());
            for (int k = 9; k < 265; k++) nodes[k] = new LandNodeSnapshot(k, Array.Empty<int>());
            var bigBoard = new BoardGraph(nodes);

            // Placed Crane at 0 + placed Trendy Mage at 0, actor at 0 with unknown Born (-1):
            //   Must discover Born tile 7 (dist=7 > 6) -> Crane (2) + Trendy Mage (6) = 8 total max dmg!
            var crane = MakeMonster(45, 1045, 0, rank: 1);
            var magePlaced = MakeMonster(76, 1076, 0, rank: 2);
            var actorUnkBorn = MakePlayer(1, 0, 0, hp: 10, maxHp: 10, crime: 0, bornLandId: -1);
            var bigRes = LandingThreatPredictor.EvaluateCandidate(
                bigBoard, new[] { crane, magePlaced }, new[] { actorUnkBorn }, 1, 0, 6, false, ctx);
            Assert.Contains(bigRes.DirectDamageEntries, e => e.HeroId == 1076 && e.MaxDamage == 6);
            Assert.Equal(8, bigRes.TotalDirectDamageMax);

            // Unplaced Jelly (1022, >5) + unplaced Trendy Mage (1076, >6) coexisting on 265-node hub board:
            //   Hub-factored reverse BFS stays within budget and preserves BOTH a dist=6 witness (node 6) AND a dist>=7 witness (node 7/8)!
            var collectMethod = typeof(LandingThreatPredictor).GetMethod(
                "CollectFeasibleActorBornDestinations",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.NotNull(collectMethod);
            var unplacedPair = new[] { crane, MakeMonster(22, 1022, -1, rank: 2), MakeMonster(76, 1076, -1, rank: 3) };
            var eligibleListType = collectMethod.GetParameters()[1].ParameterType;
            var eligibleElemType = eligibleListType.GetGenericArguments()[0];
            var el = (System.Collections.IList)Activator.CreateInstance(eligibleListType);
            for (int i = 0; i < unplacedPair.Length; i++) el.Add(Activator.CreateInstance(eligibleElemType));
            var args = new object[] { bigBoard, el, unplacedPair, 0, null, actorUnkBorn, new[] { actorUnkBorn }, false };
            var dests = (List<int>)collectMethod.Invoke(null, args);
            Assert.False((bool)args[7]); // budgetExceeded == false
            Assert.Contains(6, dests);   // dist=6: hit by 1022 (>5), safe from 1076 (>6)
            Assert.True(dests.Contains(7) || dests.Contains(8)); // dist>=7: hit by BOTH 1022 and 1076
        }

        [Fact]
        public void TrendyMage1076_UnplacedSymmetryKey_DistinguishesCrime5AndCrime6_AndUnplacedDiameter6Safe()
        {
            // BuildUnplacedSymmetryKey must NOT clamp CrimeNum at 5 (so earlier 1069 steal can distinguish 5->4 vs 6->5).
            var symMethod = typeof(LandingThreatPredictor).GetMethod(
                "BuildUnplacedSymmetryKey",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.NotNull(symMethod);
            var eligibleListType = symMethod.GetParameters()[3].ParameterType;
            var emptyEligible = Activator.CreateInstance(eligibleListType);
            var actor = MakePlayer(10, 2, 1, hp: 10, maxHp: 10, crime: 0);
            var tm5 = MakePlayer(1, 0, -1, hp: 10, maxHp: 10, crime: 5);
            var tm6 = MakePlayer(2, 0, -1, hp: 10, maxHp: 10, crime: 6);
            string k5 = (string)symMethod.Invoke(null, new object[] { tm5, actor, 10L, emptyEligible, true, false, false });
            string k6 = (string)symMethod.Invoke(null, new object[] { tm6, actor, 10L, emptyEligible, true, false, false });
            Assert.NotEqual(k5, k6);

            // Diameter-6 line board (0..6, max directed distance = 6):
            //   Unplaced Trendy Mage (1076, >6) cannot hit any tile, while unplaced Jelly (1022, >5) hits at dist=6.
            var diam6 = BuildLineBoard(7);
            var target = MakePlayer(1, 0, 6, hp: 10, maxHp: 10, crime: 0);
            var ctx1076 = LandingDirectDamageSimulator.CreateContext(
                diam6, target, 6, default(LandingCandidateKind), Array.Empty<TrackedPlayer>(), difficulty: 2, mapId: 82016, knownBornTiles: null);
            LandingDirectDamageSimulator.AdvanceOneMonster(ctx1076, 0, MakeMonster(76, 1076, -1, 1), "潮流巫师", new[] { target });
            Assert.Empty(LandingDirectDamageSimulator.FinalizeResult(ctx1076).Entries);

            var ctx1022 = LandingDirectDamageSimulator.CreateContext(
                diam6, target, 6, default(LandingCandidateKind), Array.Empty<TrackedPlayer>(), difficulty: 2, mapId: 82016, knownBornTiles: null);
            LandingDirectDamageSimulator.AdvanceOneMonster(ctx1022, 0, MakeMonster(22, 1022, -1, 1), "果冻巫师", new[] { target });
            var jellyEntry = Assert.Single(LandingDirectDamageSimulator.FinalizeResult(ctx1022).Entries);
            Assert.Equal(3, jellyEntry.MaxDamage);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void TrendyMage1076_OverflowWidening_CountsPreCrane1069Steal_AndRespectsDiameter6(int mark)
        {
            var combine = typeof(LandingThreatPredictor).GetMethod(
                "CombineUnknownActorBornSummaries",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.NotNull(combine);
            var ctx = new LandingEvaluationContext { MapId = 82016, Difficulty = 2 };

            var board8 = BuildLineBoard(9);
            var actorC3 = MakePlayer(1, 0, 0, hp: 10, maxHp: 10, crime: 3, bornLandId: 0);
            actorC3.MarkNum = mark;
            var crane = MakeMonster(45, 1045, 0, rank: 2);
            var mage = MakeMonster(76, 1076, 0, rank: 3);
            var sample0 = LandingThreatPredictor.EvaluateCandidate(
                board8, new[] { crane }, new[] { actorC3 }, 1, 0, 6, false, ctx);
            var spec = new LandingCandidateSpec(0, default(LandingCandidateKind));

            // Without pre-Crane 1069: crime=3 -> baseMax=3.
            var noTeapot = (LandingTileThreatSummary)combine.Invoke(null, new object[]
            {
                new List<LandingTileThreatSummary> { sample0 }, board8, new[] { crane, mage },
                actorC3, spec, new List<int> { 0 }, 2, 6, false, "P1",
                true, new[] { actorC3 }, null, null, null, null, false, null, false, null, false
            });
            Assert.Equal(3 + mark, noTeapot.DirectDamageEntries.Single(e => e.HeroId == 1076).MaxDamage);

            // With pre-Crane 1069 (oi=0 < firstCraneIdx=1): crimeMin = 3 - 1 = 2 -> baseMax = 4!
            var teapot = MakeMonster(69, 1069, 2, rank: 1, combat: true);
            var withTeapot = (LandingTileThreatSummary)combine.Invoke(null, new object[]
            {
                new List<LandingTileThreatSummary> { sample0 }, board8, new[] { teapot, crane, mage },
                actorC3, spec, new List<int> { 0 }, 2, 6, false, "P1",
                true, new[] { actorC3 }, null, null, null, null, false, null, false, null, false
            });
            Assert.Equal(4 + mark, withTeapot.DirectDamageEntries.Single(e => e.HeroId == 1076).MaxDamage);

            // Diameter-6 board (0..6): unplaced 1076 (>6) must NOT widen on overflow!
            var diam6 = BuildLineBoard(7);
            var unplacedMage = MakeMonster(76, 1076, -1, rank: 2);
            var sampleD6 = LandingThreatPredictor.EvaluateCandidate(
                diam6, new[] { crane }, new[] { actorC3 }, 1, 0, 6, false, ctx);
            var mergedD6 = (LandingTileThreatSummary)combine.Invoke(null, new object[]
            {
                new List<LandingTileThreatSummary> { sampleD6 }, diam6, new[] { crane, unplacedMage },
                actorC3, spec, new List<int> { 0 }, 2, 6, false, "P1",
                true, new[] { actorC3 }, null, null, null, null, false, null, false, null, false
            });
            Assert.DoesNotContain(mergedD6.DirectDamageEntries, e => e.HeroId == 1076);
        }

        [Fact]
        public void TrendyMage1076_HighestHpTie_UniformRandomProbability_AndIntervalNoSlotExclusion()
        {
            var board = BuildLineBoard(10);
            var mage = MakeMonster(76, 1076, 0, rank: 1);
            var ctx = new LandingEvaluationContext { MapId = 82016, Difficulty = 2 };

            // 2-way exact HP tie at dist > 6: P1 (Slot 0, HP=10, crime=0) and P2 actor (Slot 1, HP=10, crime=2).
            // Unlike 1022 (ascending Slot -> P2 safe), 1076 hits P2 with exact 50% probability for [4, 4] dmg!
            var p1 = MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 0);
            var p2Actor = MakePlayer(2, 1, 8, hp: 10, maxHp: 10, crime: 2);
            var tie2 = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { mage }, new[] { p1, p2Actor }, 2, 8, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(4, tie2.MinDamage);
            Assert.Equal(4, tie2.MaxDamage);
            Assert.False(tie2.IsCertain);
            Assert.Equal(0.5, tie2.HitProbabilityMin, 6);
            Assert.Equal(0.5, tie2.HitProbabilityMax, 6);

            // Contrast with Jelly Mage (1022): ascending Slot tie-break keeps P2 (Slot 1) completely safe!
            var jelly = MakeMonster(22, 1022, 0, rank: 1);
            Assert.Empty(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { jelly }, new[] { p1, p2Actor }, 2, 8, 6, false, ctx).DirectDamageEntries);

            // 3-way exact HP tie: P1, P2, P3 all HP=10 at dist > 6 -> exact 1/3 probability each!
            var p3Actor = MakePlayer(3, 2, 9, hp: 10, maxHp: 10, crime: 1);
            var tie3 = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { mage }, new[] { p1, p2Actor, p3Actor }, 3, 9, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(5, tie3.MinDamage);
            Assert.Equal(5, tie3.MaxDamage);
            Assert.Equal(1.0 / 3.0, tie3.HitProbabilityMin, 6);
            Assert.Equal(1.0 / 3.0, tie3.HitProbabilityMax, 6);

            // Earlier-seat competitor at exact HP=5 with downstream Pirate 1004:
            //   When P2 (Slot 1, HP=10, crime=0) and P1 (Slot 0, HP=10, crime=0) tie for 1076 (6 dmg -> 4 HP):
            //   1076 hits P1 (50% -> P2 stays 10 HP, Pirate hits P2) or P2 (50% -> P1 stays 10 HP, Pirate hits P1)!
            var p1Same = MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 0);
            var p2Same = MakePlayer(2, 1, 8, hp: 10, maxHp: 10, crime: 0);
            var pirate = MakeMonster(4, 1004, 0, rank: 2);
            var seqRes = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { mage, pirate }, new[] { p1Same, p2Same }, 2, 8, 6, false, ctx);
            var pEntry = seqRes.DirectDamageEntries.Single(e => e.HeroId == 1004);
            Assert.Equal(0.5, pEntry.HitProbabilityMin, 6);
            Assert.Equal(0.5, pEntry.HitProbabilityMax, 6);
            Assert.Equal(4, seqRes.TotalDirectDamageMin); // either 4 (Pirate) or 6 (1076)
            Assert.Equal(6, seqRes.TotalDirectDamageMax);
            // Astra R1 #4: Guaranteed 4..6 aggregate direct damage MUST set HasCertainDirectDamage=true and rank >= Medium (not Low)!
            Assert.True(seqRes.HasCertainDirectDamage);
            Assert.True(seqRes.Severity >= LandingThreatSeverity.Medium);
        }

        [Fact]
        public void TrendyMage1076_AstraR1_DynamicCrimeRouting_IntervalTie_Modifiers_AndBuffOnlyCrime()
        {
            var board = BuildLineBoard(10);
            var ctx = new LandingEvaluationContext { MapId = 82016, Difficulty = 2 };

            // Astra R1 #1: Zero-crime actor@7, revealed Warden 1067 (rank 1), restricted Guard 1068@6 facing 7 (rank 2), Mage 1076@0 (rank 3).
            // If 106702 fires (+1), Guard 1068 CAN attack actor (0..1 expected attacks), and with counter-kill crime gain excluded,
            // crime is [0, 1] -> Mage dmg [5, 6]!
            var revWarden = MakeMonster(67, 1067, 1, rank: 1, combat: false, requiresCrime: false, completeBuffs: true);
            var resGuard = MakeMonster(68, 1068, 6, rank: 2, combat: true, requiresCrime: true, completeBuffs: true);
            resGuard.FrontNodeIds = new[] { 7 };
            var mage3 = MakeMonster(76, 1076, 0, rank: 3);
            var r1 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { revWarden, resGuard, mage3 },
                new[] { MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 0) }, 1, 7, 6, false, ctx);
            Assert.Contains(r1.Entries, e => e.MonsterId == 68 && e.AttackProbability > 0.99 && e.MinAttackProbabilityAcrossReachableStates < 1e-6);
            Assert.True(r1.ExpectedAttackCount >= 1.0 - 1e-6);
            Assert.Equal(0.0, r1.ExpectedAttackCountMin, 6);
            Assert.False(r1.Entries.Single(e => e.MonsterId == 68).IsExactCertain);
            var r1Mage = Assert.Single(r1.DirectDamageEntries);
            Assert.Equal(5, r1Mage.MinDamage);
            Assert.Equal(6, r1Mage.MaxDamage);

            // Astra R1 #5: Actor@8 HP=10, teammate@7 HP=16; revealed Warden + Mage #1 (deals 5 or 6 to tm -> [10, 11]) + Mage #2.
            // Mage #2 hits actor with 0% (vs 11 HP) or 50% (vs 10 HP) -> EXACT [0.0, 0.5], NOT [0.0, 1.0]!
            var mageA = MakeMonster(761, 1076, 0, rank: 2);
            var mageB = MakeMonster(762, 1076, 0, rank: 3);
            var tm16 = MakePlayer(1, 0, 7, hp: 16, maxHp: 16, crime: 0);
            var act10 = MakePlayer(2, 1, 8, hp: 10, maxHp: 10, crime: 0);
            var r5 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { revWarden, mageA, mageB }, new[] { tm16, act10 }, 2, 8, 6, false, ctx);
            var m2Entry = r5.DirectDamageEntries.Single(e => e.MonsterId == 762);
            Assert.Equal(0.0, m2Entry.HitProbabilityMin, 6);
            Assert.Equal(0.5, m2Entry.HitProbabilityMax, 6);

            // Astra R1 #6a: Sole target with crime=6 and incomplete buffs -> dmg [0, 5], MUST NOT be HasCertainDirectDamage!
            var soleInc = MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 6, hasCrime: true, completeBuffs: false);
            var r6a = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { MakeMonster(76, 1076, 0, rank: 1) }, new[] { soleInc }, 1, 7, 6, false, ctx);
            var r6aEntry = Assert.Single(r6a.DirectDamageEntries);
            Assert.Equal(0, r6aEntry.MinDamage);
            Assert.Equal(5, r6aEntry.MaxDamage);
            Assert.True(r6aEntry.IsUncertain);
            Assert.False(r6aEntry.IsCertain);
            Assert.False(r6a.HasCertainDirectDamage);

            // Astra R1 #6b: Exact 2-way tie where ONLY teammate's crime is unknown -> actor entry stays exact 50% / 6 dmg (IsUncertain == false)!
            var tmUnkC = MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 0, hasCrime: false, completeBuffs: true);
            var actKnownC = MakePlayer(2, 1, 8, hp: 10, maxHp: 10, crime: 0, hasCrime: true, completeBuffs: true);
            var r6b = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { MakeMonster(76, 1076, 0, rank: 1) }, new[] { tmUnkC, actKnownC }, 2, 8, 6, false, ctx);
            var r6bEntry = Assert.Single(r6b.DirectDamageEntries);
            Assert.Equal(6, r6bEntry.MinDamage);
            Assert.Equal(6, r6bEntry.MaxDamage);
            Assert.Equal(0.5, r6bEntry.HitProbabilityMin, 6);
            Assert.Equal(0.5, r6bEntry.HitProbabilityMax, 6);
            Assert.False(r6bEntry.IsUncertain);

            // Astra R1 #7: Buff-only crime evidence (HasCrimeNum=true, HasRawCrimeNum=false, completeBuffs=true, CrimeNum=2)
            // establishes CrimeMin=2 (max base dmg 4) while leaving CrimeMax unbounded (min base dmg 1)!
            var buffOnly = MakePlayer(1, 0, 7, hp: 10, maxHp: 10, crime: 2, hasCrime: true, completeBuffs: true);
            buffOnly.HasRawCrimeNum = false;
            var r7Entry = Assert.Single(LandingThreatPredictor.EvaluateCandidate(
                board, new[] { MakeMonster(76, 1076, 0, rank: 1) }, new[] { buffOnly }, 1, 7, 6, false, ctx).DirectDamageEntries);
            Assert.Equal(1, r7Entry.MinDamage);
            Assert.Equal(4, r7Entry.MaxDamage);
            Assert.True(r7Entry.IsUncertain);
        }

        [Fact]
        public void TrendyMage1076_AstraR1_Board282CapAndOverflowLowerBoundWidening()
        {
            var ctx = new LandingEvaluationContext { MapId = 82016, Difficulty = 2 };
            // Astra R1 #2: 282-node board where tile 280 is at dist 7 from Mage@0 and reachable by Teapot@279 (crime=3 -> 1..4 dmg).
            var nodes = new LandNodeSnapshot[282];
            var from0 = new List<int>(270) { 1 };
            for (int k = 8; k < 279; k++) from0.Add(k);
            nodes[0] = new LandNodeSnapshot(0, from0.ToArray());
            for (int i = 1; i <= 5; i++) nodes[i] = new LandNodeSnapshot(i, new[] { i + 1 });
            nodes[6] = new LandNodeSnapshot(6, new[] { 7, 280 });
            nodes[7] = new LandNodeSnapshot(7, Array.Empty<int>());
            for (int k = 8; k < 279; k++) nodes[k] = new LandNodeSnapshot(k, Array.Empty<int>());
            nodes[279] = new LandNodeSnapshot(279, new[] { 280 });
            nodes[280] = new LandNodeSnapshot(280, new[] { 281 });
            nodes[281] = new LandNodeSnapshot(281, Array.Empty<int>());
            var b282 = new BoardGraph(nodes);
            var crane = MakeMonster(45, 1045, 0, rank: 1);
            var teapot = MakeMonster(69, 1069, 279, rank: 2, combat: true);
            var mage = MakeMonster(76, 1076, 0, rank: 3);
            var actorC3 = MakePlayer(1, 0, 0, hp: 10, maxHp: 10, crime: 3, bornLandId: -1);
            // Astra R1 #2: 282-node board where tile 280 is at dist 7 from Mage@0 and reachable by Teapot@279.
            // Without counter-kill gain, crime=3 -> [2, 3] across Born tiles (2 on 280 after 106911 steal, 3 on tile 7) => dmg [3, 4].
            var r2 = LandingThreatPredictor.EvaluateCandidate(
                b282, new[] { crane, teapot, mage }, new[] { actorC3 }, 1, 0, 6, false, ctx);
            var r2Mage = r2.DirectDamageEntries.Single(e => e.HeroId == 1076);
            Assert.Equal(3, r2Mage.MinDamage);
            Assert.Equal(4, r2Mage.MaxDamage);

            // Astra R1 #3: Overflow fallback does NOT widen 1076 MinDamage downward for earlier Teapot (no counter-kill gain),
            // while STILL widening MinDamage 6 -> 5 for an earlier revealed Warden 1067 (106702 active skill +1 crime)!
            var combine = typeof(LandingThreatPredictor).GetMethod(
                "CombineUnknownActorBornSummaries",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.NotNull(combine);
            var b8 = BuildLineBoard(9);
            var actorC0 = MakePlayer(1, 0, 0, hp: 10, maxHp: 10, crime: 0, bornLandId: 7);
            var crane1 = MakeMonster(45, 1045, 0, rank: 1);
            var teapot2 = MakeMonster(69, 1069, 2, rank: 2, combat: true);
            var mage3 = MakeMonster(76, 1076, 0, rank: 3);
            var sampleHit6 = LandingThreatPredictor.EvaluateCandidate(
                b8, new[] { crane1, mage3 }, new[] { actorC0 }, 1, 0, 6, false, ctx);
            // Fix SourceMonsterIndex to 2 to match orderedStates=[crane1, teapot2, mage3].
            var origE = sampleHit6.DirectDamageEntries.Single(e => e.HeroId == 1076);
            origE.SourceMonsterIndex = 2;
            Assert.Equal(6, origE.MinDamage);
            Assert.Equal(6, origE.MaxDamage);
            var mergedTeapot = (LandingTileThreatSummary)combine.Invoke(null, new object[]
            {
                new List<LandingTileThreatSummary> { sampleHit6 }, b8, new[] { crane1, teapot2, mage3 },
                actorC0, new LandingCandidateSpec(0, default(LandingCandidateKind)), new List<int> { 7 }, 2, 6, false, "P1",
                true, new[] { actorC0 }, null, null, null, null, false, null, false, null, false
            });
            var mTeapot = mergedTeapot.DirectDamageEntries.Single(e => e.HeroId == 1076);
            Assert.Equal(6, mTeapot.MinDamage);
            Assert.Equal(6, mTeapot.MaxDamage);

            var revWarden2 = MakeMonster(67, 1067, 2, rank: 2, combat: false, requiresCrime: false, completeBuffs: true);
            var mergedWarden = (LandingTileThreatSummary)combine.Invoke(null, new object[]
            {
                new List<LandingTileThreatSummary> { sampleHit6 }, b8, new[] { crane1, revWarden2, mage3 },
                actorC0, new LandingCandidateSpec(0, default(LandingCandidateKind)), new List<int> { 7 }, 2, 6, false, "P1",
                true, new[] { actorC0 }, null, null, null, null, false, null, false, null, false
            });
            var mWarden = mergedWarden.DirectDamageEntries.Single(e => e.HeroId == 1076);
            Assert.Equal(5, mWarden.MinDamage);
            Assert.Equal(6, mWarden.MaxDamage);
            Assert.False(mWarden.IsCertain);
            Assert.True(mWarden.IsUncertain);
        }

        private static void AssertProbabilityInvariants(LandingTileThreatSummary summary, bool expectExactSingleWorld = false)
        {
            Assert.InRange(summary.MinAnyAttackProbability, 0.0, 1.0);
            Assert.InRange(summary.AnyAttackProbability, 0.0, 1.0);
            Assert.True(summary.MinAnyAttackProbability <= summary.AnyAttackProbability + 1e-9,
                $"MinAny ({summary.MinAnyAttackProbability}) > Any ({summary.AnyAttackProbability})");
            Assert.True(summary.ExpectedAttackCountMin <= summary.ExpectedAttackCount + 1e-9,
                $"ExpMin ({summary.ExpectedAttackCountMin}) > Exp ({summary.ExpectedAttackCount})");
            Assert.True(summary.ExpectedAttackCountMin >= summary.MinAnyAttackProbability - 1e-9,
                $"ExpMin ({summary.ExpectedAttackCountMin}) < MinAny ({summary.MinAnyAttackProbability})");
            Assert.True(summary.ExpectedAttackCount >= summary.AnyAttackProbability - 1e-9,
                $"Exp ({summary.ExpectedAttackCount}) < Any ({summary.AnyAttackProbability})");

            double sumMax = 0.0;
            double sumMin = 0.0;
            for (int i = 0; i < summary.Entries.Count; i++)
            {
                var e = summary.Entries[i];
                Assert.InRange(e.MinAttackProbabilityAcrossReachableStates, 0.0, 1.0);
                Assert.InRange(e.AttackProbability, 0.0, 1.0);
                Assert.True(e.MinAttackProbabilityAcrossReachableStates <= e.AttackProbability + 1e-9);
                sumMax += e.AttackProbability;
                sumMin += e.MinAttackProbabilityAcrossReachableStates;
            }
            Assert.True(sumMax >= summary.ExpectedAttackCount - 1e-9);
            Assert.True(sumMin <= summary.ExpectedAttackCountMin + 1e-9);
            if (expectExactSingleWorld)
            {
                Assert.Equal(summary.AnyAttackProbability, summary.MinAnyAttackProbability, 6);
                Assert.Equal(summary.ExpectedAttackCount, summary.ExpectedAttackCountMin, 6);
                Assert.Equal(sumMax, summary.ExpectedAttackCount, 6);
            }
        }

        private static BoardGraph BuildCrimeStealForkBoard()
        {
            // All forks are entered mid-walk (step 1) so monsters apply nearest-target chase (not turn-start Red>Blue):
            //   Warden 1067@0 (front=[100]): 0 -> 100 (fork [2, 11]):
            //     100 -> 11 (P3 closer teammate: dist 2)
            //     100 -> 2 -> 3 -> 4 -> 5 -> 6 -> 7 (P2 actor: dist 7 -> 40%)
            //   Guard 1068@50 (front=[51]): 50 -> 51 (fork [3, 11]):
            //     51 -> 11 (P3 closer teammate: dist 2)
            //     51 -> 3 -> 4 -> 5 -> 6 -> 7 (P2 actor: dist 6 -> 50%)
            //   Teapot 1069 solo-P3 lane: 20 -> 21 -> 22 -> 23 -> 24 -> 25 -> 26 -> 27 -> 11 (dist 8 from 20 -> 30%, dist 1 from 27 -> 100%)
            //   Teapot 1069 split lane@30 (degree-2 unknown-facing split [31, 41] => exact 50/50):
            //     30 -> 31 -> 32 -> 33 -> 34 -> 7 (P2 actor: dist 5 -> 0.5 * 0.6 = 30%)
            //     30 -> 41 -> 42 -> 43 -> 44 -> 45 -> 46 -> 11 (P3 teammate: dist 7 -> 0.5 * 0.4 = 20%)
            var nodes = new List<LandNodeSnapshot>
            {
                new LandNodeSnapshot(0, new[] { 100 }),
                new LandNodeSnapshot(100, new[] { 0, 2, 11 }),
                new LandNodeSnapshot(2, new[] { 3 }),
                new LandNodeSnapshot(3, new[] { 4 }),
                new LandNodeSnapshot(4, new[] { 5 }),
                new LandNodeSnapshot(5, new[] { 6 }),
                new LandNodeSnapshot(6, new[] { 7 }),
                new LandNodeSnapshot(7, Array.Empty<int>()),
                new LandNodeSnapshot(11, Array.Empty<int>()),
                new LandNodeSnapshot(20, new[] { 21 }),
                new LandNodeSnapshot(21, new[] { 22 }),
                new LandNodeSnapshot(22, new[] { 23 }),
                new LandNodeSnapshot(23, new[] { 24 }),
                new LandNodeSnapshot(24, new[] { 25 }),
                new LandNodeSnapshot(25, new[] { 26 }),
                new LandNodeSnapshot(26, new[] { 27 }),
                new LandNodeSnapshot(27, new[] { 11 }),
                new LandNodeSnapshot(30, new[] { 31, 41 }),
                new LandNodeSnapshot(31, new[] { 32 }),
                new LandNodeSnapshot(32, new[] { 33 }),
                new LandNodeSnapshot(33, new[] { 34 }),
                new LandNodeSnapshot(34, new[] { 7 }),
                new LandNodeSnapshot(41, new[] { 42 }),
                new LandNodeSnapshot(42, new[] { 43 }),
                new LandNodeSnapshot(43, new[] { 44 }),
                new LandNodeSnapshot(44, new[] { 45 }),
                new LandNodeSnapshot(45, new[] { 46 }),
                new LandNodeSnapshot(46, new[] { 11 }),
                new LandNodeSnapshot(50, new[] { 51 }),
                new LandNodeSnapshot(51, new[] { 50, 3, 11 })
            };
            return new BoardGraph(nodes);
        }

        [Fact]
        public void DynamicCrime_Replay1796828777274790_R5_ZeroCrimeActorNeverTargetedByUnrevealedWarden1067()
        {
            // Replay 1796828777274790 Round 5 (F1436):
            //   P2 (actor, crime=0, HP 8/9), P3 (teammate, crime=3, HP 12/15),
            //   Sin Teapot 1069 (8 steps from P2 -> 30% hit),
            //   Unrevealed Warden 1067 (RequiresCrimeTarget=true, CompleteBuffs=true, 7 steps from P2, 11 steps from P3).
            // Counter-kill 106912 crime transfer is excluded -> P2 stays crime=0 -> 1067 MUST NOT target P2!
            var board = BuildLineBoard(13);
            var ctx = new LandingEvaluationContext { MapId = 82016, Difficulty = 2 };
            var p2Actor = MakePlayer(2, 1, 8, hp: 8, maxHp: 9, crime: 0);
            var p3Teammate = MakePlayer(3, 2, 12, hp: 12, maxHp: 15, crime: 3);
            var teapot = MakeMonster(39873, 1069, 0, rank: 1, combat: true);
            teapot.FrontNodeIds = new[] { 1 };
            var warden = MakeMonster(35700, 1067, 1, rank: 2, combat: true, requiresCrime: true, completeBuffs: true);
            warden.FrontNodeIds = new[] { 2 };

            var res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { teapot, warden }, new[] { p2Actor, p3Teammate }, 2, 8, 6, false, ctx);
            AssertProbabilityInvariants(res, expectExactSingleWorld: true);

            var onlyEntry = Assert.Single(res.Entries);
            Assert.Equal(39873, onlyEntry.MonsterId);
            Assert.Equal(0.30, onlyEntry.AttackProbability, 6);
            Assert.Equal(0.30, onlyEntry.MinAttackProbabilityAcrossReachableStates, 6);
            Assert.Equal(0.30, res.AnyAttackProbability, 6);
            Assert.Equal(0.30, res.MinAnyAttackProbability, 6);
            Assert.Equal(0.30, res.ExpectedAttackCount, 6);
            Assert.Equal(0.30, res.ExpectedAttackCountMin, 6);
            Assert.Equal(LandingThreatSeverity.Low, res.Severity);
            Assert.DoesNotContain("典狱长", res.FormattedCardText);
            Assert.DoesNotContain("~", res.FormattedCardText);
        }

        [Fact]
        public void DynamicCrime_Teapot1069Steal_Self_Teammate_Combined_AndGuaranteed_ExactProbabilities()
        {
            var ctx = new LandingEvaluationContext { MapId = 82016, Difficulty = 2 };

            // Case A (Self steal): P2(crime=1)@8; 1069@0 hits P2 30% (1->0); unrevealed 1067@1 hits P2 40% iff P2>0.
            //   1069 = 30%, 1067 = 0.70 * 0.40 = 28% (exact), AnyAttack = 0.30 + 0.28 = 58% (NOT 49.6%!), Exp = 0.58.
            var line = BuildLineBoard(10);
            var p2Self = MakePlayer(2, 1, 8, hp: 10, maxHp: 10, crime: 1);
            var tA = MakeMonster(69, 1069, 0, rank: 1, combat: true);
            tA.FrontNodeIds = new[] { 1 };
            var wA = MakeMonster(67, 1067, 1, rank: 2, combat: true, requiresCrime: true, completeBuffs: true);
            wA.FrontNodeIds = new[] { 2 };
            var resA = LandingThreatPredictor.EvaluateCandidate(line, new[] { tA, wA }, new[] { p2Self }, 2, 8, 6, false, ctx);
            AssertProbabilityInvariants(resA, expectExactSingleWorld: true);
            var eA69 = resA.Entries.Single(e => e.MonsterId == 69);
            var eA67 = resA.Entries.Single(e => e.MonsterId == 67);
            Assert.Equal(0.30, eA69.AttackProbability, 6);
            Assert.Equal(0.28, eA67.AttackProbability, 6);
            Assert.Equal(0.28, eA67.MinAttackProbabilityAcrossReachableStates, 6);
            Assert.Equal(0.58, resA.AnyAttackProbability, 6);
            Assert.Equal(0.58, resA.MinAnyAttackProbability, 6);
            Assert.Equal(0.58, resA.ExpectedAttackCount, 6);
            Assert.DoesNotContain("~", resA.FormattedCardText);

            // Case B (Closer teammate steal): P2(crime=1)@7, P3(crime=1)@11; 1069@20 hits P3 30% (never P2);
            //   1067@0 chases P3(dist 2) unless P3 loses crime, else P2(dist 7 -> 40%).
            //   1067 = 0.30 * 0.40 = 12% (exact), AnyAttack = 12% (NOT clamped to 0%), Exp = 0.12.
            var forkBoard = BuildCrimeStealForkBoard();
            var p2Fork = MakePlayer(2, 1, 7, hp: 10, maxHp: 10, crime: 1);
            var p3Fork = MakePlayer(3, 2, 11, hp: 10, maxHp: 10, crime: 1);
            var tB = MakeMonster(69, 1069, 20, rank: 1, combat: true);
            tB.FrontNodeIds = new[] { 21 };
            var wB = MakeMonster(67, 1067, 0, rank: 2, combat: true, requiresCrime: true, completeBuffs: true);
            wB.FrontNodeIds = new[] { 100 };
            var resB = LandingThreatPredictor.EvaluateCandidate(forkBoard, new[] { tB, wB }, new[] { p2Fork, p3Fork }, 2, 7, 6, false, ctx);
            AssertProbabilityInvariants(resB, expectExactSingleWorld: true);
            var eB67 = Assert.Single(resB.Entries);
            Assert.Equal(67, eB67.MonsterId);
            Assert.Equal(0.12, eB67.AttackProbability, 6);
            Assert.Equal(0.12, eB67.MinAttackProbabilityAcrossReachableStates, 6);
            Assert.Equal(0.12, resB.AnyAttackProbability, 6);
            Assert.Equal(0.12, resB.MinAnyAttackProbability, 6);
            Assert.Equal(0.12, resB.ExpectedAttackCount, 6);

            // Case C (Combined self 30% + closer teammate 20% + miss 50%):
            //   1069@30 splits 50/50 -> P2(dist 5 -> 30%) / P3(dist 7 -> 20%), miss 50%;
            //   1067@0 hits P2(40%) iff 1069 stole P3 (20%) -> 1067 = 8%, AnyAttack = 0.30 + 0.08 = 38% (NOT 35.6%!), Exp = 0.38.
            var tC = MakeMonster(69, 1069, 30, rank: 1, combat: true);
            tC.FrontNodeIds = Array.Empty<int>();
            var resC = LandingThreatPredictor.EvaluateCandidate(forkBoard, new[] { tC, wB }, new[] { p2Fork, p3Fork }, 2, 7, 6, false, ctx);
            AssertProbabilityInvariants(resC, expectExactSingleWorld: true);
            Assert.Equal(0.30, resC.Entries.Single(e => e.MonsterId == 69).AttackProbability, 6);
            Assert.Equal(0.08, resC.Entries.Single(e => e.MonsterId == 67).AttackProbability, 6);
            Assert.Equal(0.38, resC.AnyAttackProbability, 6);
            Assert.Equal(0.38, resC.MinAnyAttackProbability, 6);
            Assert.Equal(0.38, resC.ExpectedAttackCount, 6);

            // Case D (100% steal removes actor's only crime): 1069@7 facing 8 (dist 1 -> 100%) + 1067@1 (dist 7 -> 40% iff P2>0).
            //   1067 MUST be completely eliminated (NOT 0%~40%!).
            var tD = MakeMonster(69, 1069, 7, rank: 1, combat: true);
            tD.FrontNodeIds = new[] { 8 };
            var resD = LandingThreatPredictor.EvaluateCandidate(line, new[] { tD, wA }, new[] { p2Self }, 2, 8, 6, false, ctx);
            AssertProbabilityInvariants(resD, expectExactSingleWorld: true);
            var eD69 = Assert.Single(resD.Entries);
            Assert.Equal(69, eD69.MonsterId);
            Assert.Equal(1.0, eD69.AttackProbability, 6);
            Assert.Equal(1.0, resD.AnyAttackProbability, 6);
            Assert.True(resD.IsAnyAttackExactCertain);
            Assert.Equal(1.0, resD.ExpectedAttackCount, 6);

            // Case E (100% steal removes closer teammate's only crime): 1069@27 facing 11 (dist 1 -> 100% on P3) + 1067@0 -> exact 40%!
            var tE = MakeMonster(69, 1069, 27, rank: 1, combat: true);
            tE.FrontNodeIds = new[] { 11 };
            var resE = LandingThreatPredictor.EvaluateCandidate(forkBoard, new[] { tE, wB }, new[] { p2Fork, p3Fork }, 2, 7, 6, false, ctx);
            AssertProbabilityInvariants(resE, expectExactSingleWorld: true);
            var eE67 = Assert.Single(resE.Entries);
            Assert.Equal(67, eE67.MonsterId);
            Assert.Equal(0.40, eE67.AttackProbability, 6);
            Assert.Equal(0.40, resE.AnyAttackProbability, 6);
            Assert.Equal(0.40, resE.ExpectedAttackCount, 6);
        }

        [Fact]
        public void DynamicCrime_CorrelatedChain_TeapotToGuardToWarden_AndEpistemic106702CorrelationInvariants()
        {
            var ctx = new LandingEvaluationContext { MapId = 82016, Difficulty = 2 };
            var forkBoard = BuildCrimeStealForkBoard();
            var p2 = MakePlayer(2, 1, 7, hp: 10, maxHp: 10, crime: 1);
            var p3 = MakePlayer(3, 2, 11, hp: 10, maxHp: 10, crime: 1);

            // Case A (Correlated chain 1069 -> 1068 -> 1067):
            //   1069@20 hits closer P3 30% (1->0); restricted 1068@50 hits P2 50% iff P3==0; restricted 1067@0 hits P2 40% iff P3==0.
            //   1068 = 15%, 1067 = 12%, AnyAttack = 0.30 * (1 - 0.50 * 0.60) = 21% (NOT independent 25.2%!), Exp = 0.27.
            var tChain = MakeMonster(69, 1069, 20, rank: 1, combat: true);
            tChain.FrontNodeIds = new[] { 21 };
            var gChain = MakeMonster(68, 1068, 50, rank: 2, combat: true, requiresCrime: true, completeBuffs: true);
            gChain.FrontNodeIds = new[] { 51 };
            var wChain = MakeMonster(67, 1067, 0, rank: 3, combat: true, requiresCrime: true, completeBuffs: true);
            wChain.FrontNodeIds = new[] { 100 };
            var resA = LandingThreatPredictor.EvaluateCandidate(
                forkBoard, new[] { tChain, gChain, wChain }, new[] { p2, p3 }, 2, 7, 6, false, ctx);
            AssertProbabilityInvariants(resA, expectExactSingleWorld: true);
            Assert.Equal(0.15, resA.Entries.Single(e => e.MonsterId == 68).AttackProbability, 6);
            Assert.Equal(0.12, resA.Entries.Single(e => e.MonsterId == 67).AttackProbability, 6);
            Assert.Equal(0.21, resA.AnyAttackProbability, 6);
            Assert.Equal(0.21, resA.MinAnyAttackProbability, 6);
            Assert.Equal(0.27, resA.ExpectedAttackCount, 6);
            Assert.Equal(0.27, resA.ExpectedAttackCountMin, 6);

            // Case B (Epistemic 106702 correlation): P2(crime=0)@7, P3(crime=0)@11, revealed 1067 (106702 unknown CD) + restricted 1068@50.
            //   Either neither has crime (0%) OR both gain +1 crime together so 1068 chases closer P3 (0% on P2).
            //   MUST NOT fabricate impossible {P3=0, P2=1} mask!
            var p2Zero = MakePlayer(2, 1, 7, hp: 10, maxHp: 10, crime: 0);
            var p3Zero = MakePlayer(3, 2, 11, hp: 10, maxHp: 10, crime: 0);
            var revWardenStill = MakeMonster(670, 1067, 20, rank: 1, combat: false, requiresCrime: false, completeBuffs: true);
            var resB = LandingThreatPredictor.EvaluateCandidate(
                forkBoard, new[] { revWardenStill, gChain }, new[] { p2Zero, p3Zero }, 2, 7, 6, false, ctx);
            AssertProbabilityInvariants(resB, expectExactSingleWorld: true);
            Assert.Empty(resB.Entries);
            Assert.Equal(0.0, resB.AnyAttackProbability, 6);

            // Case C (Combined epistemic 106702 + stochastic 1069 + restricted 1068):
            //   P2(crime=0)@8; revealed 1067 (no combat) -> 1069@0 (30% on P2) -> restricted 1068@1 (40% on P2 iff P2>0).
            //   No-cast world: 1068=0%, Any=30%, Exp=0.30. Cast world (P2=1): 1068=28%, Any=58%, Exp=0.58.
            var line = BuildLineBoard(10);
            var p2Line0 = MakePlayer(2, 1, 8, hp: 10, maxHp: 10, crime: 0);
            var revWardenLine = MakeMonster(671, 1067, 0, rank: 1, combat: false, requiresCrime: false, completeBuffs: true);
            var teapotLine = MakeMonster(69, 1069, 0, rank: 2, combat: true);
            teapotLine.FrontNodeIds = new[] { 1 };
            var guardLine = MakeMonster(68, 1068, 1, rank: 3, combat: true, requiresCrime: true, completeBuffs: true);
            guardLine.FrontNodeIds = new[] { 2 };
            var resC = LandingThreatPredictor.EvaluateCandidate(
                line, new[] { revWardenLine, teapotLine, guardLine }, new[] { p2Line0 }, 2, 8, 6, false, ctx);
            AssertProbabilityInvariants(resC, expectExactSingleWorld: false);
            var eC69 = resC.Entries.Single(e => e.MonsterId == 69);
            var eC68 = resC.Entries.Single(e => e.MonsterId == 68);
            Assert.Equal(0.30, eC69.MinAttackProbabilityAcrossReachableStates, 6);
            Assert.Equal(0.30, eC69.AttackProbability, 6);
            Assert.Equal(0.00, eC68.MinAttackProbabilityAcrossReachableStates, 6);
            Assert.Equal(0.28, eC68.AttackProbability, 6);
            Assert.Equal(0.30, resC.MinAnyAttackProbability, 6);
            Assert.Equal(0.58, resC.AnyAttackProbability, 6);
            Assert.Equal(0.30, resC.ExpectedAttackCountMin, 6);
            Assert.Equal(0.58, resC.ExpectedAttackCount, 6);

            // Case D (Mixed non-restricted + restricted chain: 1069 30% -> normal 1005 50% -> restricted 1067 40% iff P2>0):
            //   P(miss all 3) = 0.70 * 0.50 * 0.60 = 0.21 => AnyAttack = 79% (NOT independent 74.8%!), Exp = 0.30 + 0.50 + 0.28 = 1.08.
            var p2Mixed = MakePlayer(2, 1, 8, hp: 10, maxHp: 10, crime: 1);
            var teapotMix = MakeMonster(69, 1069, 0, rank: 1, combat: true);
            teapotMix.FrontNodeIds = new[] { 1 };
            var normalMix = MakeMonster(105, 1005, 2, rank: 2, combat: true); // dist 6 to 8 -> 50%
            normalMix.FrontNodeIds = new[] { 3 };
            var wardenMix = MakeMonster(67, 1067, 1, rank: 3, combat: true, requiresCrime: true, completeBuffs: true); // dist 7 -> 40%
            wardenMix.FrontNodeIds = new[] { 2 };
            var resD = LandingThreatPredictor.EvaluateCandidate(
                line, new[] { teapotMix, normalMix, wardenMix }, new[] { p2Mixed }, 2, 8, 6, false, ctx);
            AssertProbabilityInvariants(resD, expectExactSingleWorld: true);
            Assert.Equal(0.30, resD.Entries.Single(e => e.MonsterId == 69).AttackProbability, 6);
            Assert.Equal(0.50, resD.Entries.Single(e => e.MonsterId == 105).AttackProbability, 6);
            Assert.Equal(0.28, resD.Entries.Single(e => e.MonsterId == 67).AttackProbability, 6);
            Assert.Equal(0.79, resD.AnyAttackProbability, 6);
            Assert.Equal(0.79, resD.MinAnyAttackProbability, 6);
            Assert.Equal(1.08, resD.ExpectedAttackCount, 6);

            // Case E (No-counter-kill policy gate): Unlocked 1068 fighting 0-crime actor MUST NOT enable downstream restricted 1067!
            var p2ZeroLine = MakePlayer(2, 1, 8, hp: 10, maxHp: 10, crime: 0);
            var unlockedGuard = MakeMonster(680, 1068, 7, rank: 1, combat: true, requiresCrime: false, completeBuffs: true);
            unlockedGuard.FrontNodeIds = new[] { 8 };
            var resE = LandingThreatPredictor.EvaluateCandidate(
                line, new[] { unlockedGuard, wardenMix }, new[] { p2ZeroLine }, 2, 8, 6, false, ctx);
            AssertProbabilityInvariants(resE, expectExactSingleWorld: true);
            Assert.Equal(680, Assert.Single(resE.Entries).MonsterId);
            Assert.Equal(1.0, resE.ExpectedAttackCount, 6);
        }
    }
}
