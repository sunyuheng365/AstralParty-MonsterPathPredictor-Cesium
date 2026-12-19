using System.Collections.Generic;
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    public class MonsterActionOrderTests
    {
        [Fact]
        public void SortsByActingNowThenUpcomingWeightAndSpawnSequenceThenActed()
        {
            var list = new List<MonsterState>
            {
                new MonsterState { MonsterId = 200, Name = "Boss", ActionWeight = 60, SpawnSequence = 1, HasActedThisRound = false },
                new MonsterState { MonsterId = 201, Name = "小怪", ActionWeight = 20, SpawnSequence = 2, HasActedThisRound = true },
                new MonsterState { MonsterId = 202, Name = "精英", ActionWeight = 40, SpawnSequence = 3, IsCurrentlyActing = true },
                new MonsterState { MonsterId = 203, Name = "小怪", ActionWeight = 20, SpawnSequence = 4, HasActedThisRound = false },
                new MonsterState { MonsterId = 204, Name = "未知权", ActionWeight = 0, SpawnSequence = 5, HasActedThisRound = false },
            };

            MonsterActionOrder.SortAndAssign(list, m => m);

            Assert.Equal(new long[] { 202, 203, 200, 204, 201 }, list.ConvertAll(m => m.MonsterId));
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, list.ConvertAll(m => m.ActionOrderRank));
        }

        [Fact]
        public void HandlesMonsterId100kWraparoundViaSpawnSequence()
        {
            // Real replay pattern (match 1788437771627793 R9):
            // Equal ActionWeight monsters with wrapped MonsterId act in spawn order (94124, 94126, 3995, 3996)
            var list = new List<MonsterState>
            {
                new MonsterState { MonsterId = 3996, Name = "迎宾燕", ActionWeight = 20, SpawnSequence = 4 },
                new MonsterState { MonsterId = 3995, Name = "迎宾燕", ActionWeight = 20, SpawnSequence = 3 },
                new MonsterState { MonsterId = 94126, Name = "迎宾燕", ActionWeight = 20, SpawnSequence = 2 },
                new MonsterState { MonsterId = 94124, Name = "迎宾燕", ActionWeight = 20, SpawnSequence = 1 },
            };

            MonsterActionOrder.SortAndAssign(list, m => m);

            Assert.Equal(new long[] { 94124, 94126, 3995, 3996 }, list.ConvertAll(m => m.MonsterId));
            Assert.Equal(new[] { "迎宾燕 1", "迎宾燕 2", "迎宾燕 3", "迎宾燕 4" }, list.ConvertAll(m => m.DisplayName));
        }

        [Fact]
        public void DuplicateNameSuffixesStayStableWhenEarlierMonsterFinishesActing()
        {
            var first = new MonsterState { MonsterId = 10, Name = "玩具恐龙", ActionWeight = 30, SpawnSequence = 1, HasActedThisRound = true };
            var second = new MonsterState { MonsterId = 11, Name = "玩具恐龙", ActionWeight = 30, SpawnSequence = 2, IsCurrentlyActing = true };
            var list = new List<MonsterState> { first, second };

            MonsterActionOrder.SortAndAssign(list, m => m);

            // Second acts first in the sorted display list, yet keeps its stable "玩具恐龙 2" suffix
            Assert.Equal(11, list[0].MonsterId);
            Assert.Equal("玩具恐龙 2", list[0].DisplayName);
            Assert.Equal(1, list[0].ActionOrderRank);

            Assert.Equal(10, list[1].MonsterId);
            Assert.Equal("玩具恐龙 1", list[1].DisplayName);
            Assert.Equal(2, list[1].ActionOrderRank);
        }

        [Fact]
        public void PersistentNameOrdinalPreservesSuffixWhenEarlierDuplicateDies()
        {
            var survivor2 = new MonsterState { MonsterId = 20, Name = "史莱姆", ActionWeight = 20, SpawnSequence = 2, NameOrdinal = 2 };
            var survivor3 = new MonsterState { MonsterId = 30, Name = "史莱姆", ActionWeight = 20, SpawnSequence = 3, NameOrdinal = 3 };
            var list = new List<MonsterState> { survivor3, survivor2 };

            MonsterActionOrder.SortAndAssign(list, m => m);
            Assert.Equal(new[] { "史莱姆 2", "史莱姆 3" }, list.ConvertAll(m => m.DisplayName));

            // Even when only one survivor with NameOrdinal > 1 remains, keep its suffix stable
            var single = new List<MonsterState> { survivor3 };
            MonsterActionOrder.SortAndAssign(single, m => m);
            Assert.Equal("史莱姆 3", single[0].DisplayName);

            // When Slime 2 dies and Slime 1 remains from a disambiguated group, Slime 1 keeps its suffix too
            var survivor1 = new MonsterState { MonsterId = 10, Name = "史莱姆", ActionWeight = 20, SpawnSequence = 1, NameOrdinal = 1, NameGroupDisambiguated = true };
            var single1 = new List<MonsterState> { survivor1 };
            MonsterActionOrder.SortAndAssign(single1, m => m);
            Assert.Equal("史莱姆 1", single1[0].DisplayName);

            // Mixed explicit ordinal 1 + unset ordinal 0 must never collide on "史莱姆 1"
            var explicit1 = new MonsterState { MonsterId = 10, Name = "史莱姆", ActionWeight = 20, SpawnSequence = 1, NameOrdinal = 1 };
            var unset = new MonsterState { MonsterId = 11, Name = "史莱姆", ActionWeight = 20, SpawnSequence = 2, NameOrdinal = 0 };
            var mixed = new List<MonsterState> { unset, explicit1 };
            MonsterActionOrder.SortAndAssign(mixed, m => m);
            Assert.Equal(new[] { "史莱姆 1", "史莱姆 2" }, mixed.ConvertAll(m => m.DisplayName));

            // Duplicate explicit ordinals (e.g. provisional nickname resolved into bucket already owning ordinal 1)
            // must be deduplicated cleanly so no two monsters ever display the same suffix!
            var dupA = new MonsterState { MonsterId = 10, Name = "史莱姆", ActionWeight = 20, SpawnSequence = 1, NameOrdinal = 1 };
            var dupB = new MonsterState { MonsterId = 11, Name = "史莱姆", ActionWeight = 20, SpawnSequence = 2, NameOrdinal = 1 };
            var dupList = new List<MonsterState> { dupB, dupA };
            MonsterActionOrder.SortAndAssign(dupList, m => m);
            Assert.Equal(new[] { "史莱姆 1", "史莱姆 2" }, dupList.ConvertAll(m => m.DisplayName));
        }

        [Fact]
        public void OrderBatchedNewSpawnIdsHandlesReversedEnumerationAnd100kWraparound()
        {
            // Normal reversed enumeration batch
            var normal = new List<long> { 105, 102, 104 };
            MonsterActionOrder.OrderBatchedNewSpawnIds(normal);
            Assert.Equal(new long[] { 102, 104, 105 }, normal);

            // Batched first observation across 100,000 -> 1 wraparound
            var wrapped = new List<long> { 3996, 94126, 3995, 94124 };
            MonsterActionOrder.OrderBatchedNewSpawnIds(wrapped);
            Assert.Equal(new long[] { 94124, 94126, 3995, 3996 }, wrapped);

            // Ambiguous mid-range pair (20,000 and 80,000) must NOT be falsely classified as wraparound
            var midRange = new List<long> { 80000, 20000 };
            MonsterActionOrder.OrderBatchedNewSpawnIds(midRange);
            Assert.Equal(new long[] { 20000, 80000 }, midRange);
        }

        [Fact]
        public void FrozenQueueTailReinforcementsSortAfterBaseCohortByAppendOrderEvenWithLowerWeight()
        {
            // Map 82010 replay pattern (F728 monster phase -> F733 spawns w=45 -> F747 w=50 acts -> F758 w=45 acts):
            //   m35 (w=35, currently acting), m50 (w=50, base cohort), m45 (w=45, tail #1), m20 (w=20, tail #2),
            //   mClose (w=10, round-closing deployment deferred to next round), mDone (w=10, already acted).
            var mDone = new MonsterState { MonsterId = 6, Name = "已动怪", ActionWeight = 10, SpawnSequence = 1, HasActedThisRound = true };
            var m35 = new MonsterState { MonsterId = 1, Name = "大王", ActionWeight = 35, SpawnSequence = 2, IsCurrentlyActing = true };
            var m50 = new MonsterState { MonsterId = 2, Name = "大怪", ActionWeight = 50, SpawnSequence = 3, TailAppendOrder = 0 };
            var m45 = new MonsterState { MonsterId = 3, Name = "爆竹", ActionWeight = 45, SpawnSequence = 4, TailAppendOrder = 1 };
            var m20 = new MonsterState { MonsterId = 4, Name = "增援", ActionWeight = 20, SpawnSequence = 5, TailAppendOrder = 2 };
            var mClose = new MonsterState { MonsterId = 5, Name = "收尾怪", ActionWeight = 10, SpawnSequence = 6, DeferredToNextRound = true };

            var list = new List<MonsterState> { mDone, mClose, m20, m45, m50, m35 };
            MonsterActionOrder.SortAndAssign(list, m => m);

            Assert.Equal(new long[] { 1, 2, 3, 4, 5, 6 }, list.ConvertAll(m => m.MonsterId));
            Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, list.ConvertAll(m => m.ActionOrderRank));

            // Next round: unfreeze (TailAppendOrder=0, DeferredToNextRound=false, HasActedThisRound=false, IsCurrentlyActing=false)
            // -> re-ranks strictly by (ActionWeight ASC, SpawnSequence ASC)!
            foreach (var m in list)
            {
                m.IsCurrentlyActing = false;
                m.HasActedThisRound = false;
                m.TailAppendOrder = 0;
                m.DeferredToNextRound = false;
            }
            MonsterActionOrder.SortAndAssign(list, m => m);
            Assert.Equal(new long[] { 6, 5, 4, 1, 3, 2 }, list.ConvertAll(m => m.MonsterId));
        }

        [Fact]
        public void LandingThreatPredictorRespectsTailAppendOrderAndSkipsDeferredClosingDeployments()
        {
            // Line board 0..9: actor P2 (crime=1) at tile 8.
            // Teapot 1069 (ActionWeight=40, dist 1 -> 100% steal 1->0) at tile 7 facing 8.
            // Unrevealed Warden 1067 (ActionWeight=60, RequiresCrimeTarget=true, dist 7 -> 40% iff crime>0) at tile 1 facing 2.
            var nodes = new LandNodeSnapshot[10];
            for (int i = 0; i < 10; i++)
            {
                var neigh = new List<int>(2);
                if (i > 0) neigh.Add(i - 1);
                if (i + 1 < 10) neigh.Add(i + 1);
                nodes[i] = new LandNodeSnapshot(i, neigh.ToArray());
            }
            var board = new BoardGraph(nodes);
            var actor = new TrackedPlayer
            {
                PlayerId = 2, Slot = 1, Name = "P2", LandId = 8, BornLandId = 0,
                Hp = 10, MaxHp = 10, HasHp = true, CrimeNum = 1, HasCrimeNum = true,
                IsAlive = true, IsTargetable = true, IsSkillTargetable = true,
                CanBeAttacked = true, HasCompleteBuffInventory = true, HasModityNum = true
            };
            var ctx = new LandingEvaluationContext { MapId = 82016, Difficulty = 2 };

            // Case A (Mid-monster-phase): Teapot spawned AFTER freeze (TailAppendOrder=1) despite lower weight 40 < 60.
            //   Warden (weight 60, cohort) acts FIRST while actor STILL has crime=1 (40% hit!), THEN Teapot acts (100%)!
            //   Expected attacks = 1.40 (both Warden and Teapot contribute!).
            var wardenCohort = new MonsterState
            {
                MonsterId = 67, HeroId = 1067, Name = "典狱长", CurrentLandId = 1, FrontNodeIds = new[] { 2 },
                ActionWeight = 60, SpawnSequence = 1, TailAppendOrder = 0,
                Hp = 24, MaxHp = 24, HasHp = true, IsNormalAggressive = true, InitiatesMovementCombat = true,
                DiceMode = MonsterDiceMode.StandardUniform1To10, RequiresCrimeTarget = true, HasCompleteBuffInventory = true
            };
            var teapotTail = new MonsterState
            {
                MonsterId = 69, HeroId = 1069, Name = "罪恶茶壶", CurrentLandId = 7, FrontNodeIds = new[] { 8 },
                ActionWeight = 40, SpawnSequence = 2, TailAppendOrder = 1,
                Hp = 24, MaxHp = 24, HasHp = true, IsNormalAggressive = true, InitiatesMovementCombat = true,
                DiceMode = MonsterDiceMode.StandardUniform1To10, HasCompleteBuffInventory = true
            };
            var deferredGuard = new MonsterState
            {
                MonsterId = 68, HeroId = 1068, Name = "看守", CurrentLandId = 7, FrontNodeIds = new[] { 8 },
                ActionWeight = 30, SpawnSequence = 3, DeferredToNextRound = true,
                Hp = 24, MaxHp = 24, HasHp = true, IsNormalAggressive = true, InitiatesMovementCombat = true,
                DiceMode = MonsterDiceMode.StandardUniform1To10, RequiresCrimeTarget = false, HasCompleteBuffInventory = true
            };
            var midPhaseList = new List<MonsterState> { teapotTail, wardenCohort, deferredGuard };
            MonsterActionOrder.SortAndAssign(midPhaseList, m => m);
            var midRes = LandingThreatPredictor.EvaluateCandidate(board, midPhaseList, new[] { actor }, 2, 8, 6, false, ctx);
            Assert.DoesNotContain(midRes.Entries, e => e.MonsterId == 68); // deferred closing deployment skipped
            Assert.Contains(midRes.Entries, e => e.MonsterId == 67 && System.Math.Abs(e.AttackProbability - 0.40) < 1e-6);
            Assert.Contains(midRes.Entries, e => e.MonsterId == 69 && System.Math.Abs(e.AttackProbability - 1.00) < 1e-6);
            Assert.Equal(1.40, midRes.ExpectedAttackCount, 6);

            // Case B (Next round unfrozen): TailAppendOrder=0, DeferredToNextRound=false ->
            //   Teapot (weight 40) acts BEFORE Warden (weight 60), stealing actor's only crime 1->0 and eliminating Warden!
            //   Deferred Guard (weight 30) also joins Round N+1 normally!
            teapotTail.TailAppendOrder = 0;
            deferredGuard.DeferredToNextRound = false;
            MonsterActionOrder.SortAndAssign(midPhaseList, m => m);
            var nextRoundRes = LandingThreatPredictor.EvaluateCandidate(board, midPhaseList, new[] { actor }, 2, 8, 6, false, ctx);
            Assert.DoesNotContain(nextRoundRes.Entries, e => e.MonsterId == 67);
            Assert.Contains(nextRoundRes.Entries, e => e.MonsterId == 69 && System.Math.Abs(e.AttackProbability - 1.00) < 1e-6);
            Assert.Contains(nextRoundRes.Entries, e => e.MonsterId == 68 && System.Math.Abs(e.AttackProbability - 1.00) < 1e-6);
            Assert.Equal(2.00, nextRoundRes.ExpectedAttackCount, 6);
        }
    }
}
