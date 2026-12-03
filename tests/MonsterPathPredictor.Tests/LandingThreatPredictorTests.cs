using System;
using System.Collections.Generic;
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    public sealed class LandingThreatPredictorTests
    {
        private static BoardGraph MakeLine(int count)
        {
            var nodes = new List<LandNodeSnapshot>(count);
            for (int i = 0; i < count; i++)
            {
                var n = new List<int>();
                if (i > 0) n.Add(i - 1);
                if (i < count - 1) n.Add(i + 1);
                nodes.Add(new LandNodeSnapshot(i, n.ToArray(), x: i * 2f));
            }
            return new BoardGraph(nodes);
        }

        private static BoardGraph MakeCycle(int count)
        {
            var nodes = new List<LandNodeSnapshot>(count);
            for (int i = 0; i < count; i++)
            {
                int prev = (i - 1 + count) % count;
                int next = (i + 1) % count;
                nodes.Add(new LandNodeSnapshot(i, new[] { prev, next }, x: i * 2f));
            }
            return new BoardGraph(nodes);
        }

        private static TrackedPlayer MakePlayer(long id, int slot, int landId, bool canBeAttacked = true, int crimeNum = 0)
        {
            return new TrackedPlayer
            {
                PlayerId = id,
                Slot = slot,
                Name = "P" + (slot + 1),
                LandId = landId,
                IsAlive = true,
                IsTargetable = true,
                CanBeAttacked = canBeAttacked,
                CrimeNum = crimeNum
            };
        }

        private static MonsterState MakeMonster(long id, string name, int landId, int fromLandId, int heroId = 1002)
        {
            return new MonsterState
            {
                MonsterId = id,
                Name = name,
                DisplayName = name,
                HeroId = heroId,
                Hp = 10,
                MaxHp = 10,
                HasHp = true,
                IsNormalAggressive = true,
                CurrentLandId = landId,
                FromLandId = fromLandId,
                TurnStartLandId = landId
            };
        }

        [Fact]
        public void MonsterDiceModel_StandardSpeedSlowAndZeroClamp_AreExact()
        {
            var normal = MonsterDiceModel.GetDistribution(MonsterDiceMode.StandardUniform1To10, 0, 0);
            Assert.Equal(1, normal.MinSteps);
            Assert.Equal(10, normal.MaxSteps);
            Assert.Equal(1.0, normal.ProbabilityAtLeast(1), 6);
            Assert.Equal(0.8, normal.ProbabilityAtLeast(3), 6);
            Assert.Equal(0.1, normal.ProbabilityAtLeast(10), 6);
            Assert.Equal(0.0, normal.ProbabilityAtLeast(11), 6);

            // Slow -2: raw 1,2 -> 0; raw 3..10 -> 1..8
            var slow2 = MonsterDiceModel.GetDistribution(MonsterDiceMode.StandardUniform1To10, 0, 2);
            Assert.Equal(0, slow2.MinSteps);
            Assert.Equal(8, slow2.MaxSteps);
            Assert.Equal(0.8, slow2.ProbabilityAtLeast(1), 6);
            Assert.Equal(0.5, slow2.ProbabilityAtLeast(4), 6);
            Assert.Equal(0.1, slow2.ProbabilityAtLeast(8), 6);
            Assert.Equal(0.0, slow2.ProbabilityAtLeast(9), 6);

            // Speed +2: raw 1..10 -> 3..12
            var speed2 = MonsterDiceModel.GetDistribution(MonsterDiceMode.StandardUniform1To10, 2, 0);
            Assert.Equal(3, speed2.MinSteps);
            Assert.Equal(12, speed2.MaxSteps);
            Assert.Equal(1.0, speed2.ProbabilityAtLeast(3), 6);
            Assert.Equal(0.9, speed2.ProbabilityAtLeast(4), 6);
            Assert.Equal(0.1, speed2.ProbabilityAtLeast(12), 6);
            Assert.Equal(0.0, speed2.ProbabilityAtLeast(13), 6);

            // Slow -10: completely immobilized (0 steps)
            var slow10 = MonsterDiceModel.GetDistribution(MonsterDiceMode.StandardUniform1To10, 0, 10);
            Assert.False(slow10.CanMove);
            Assert.Equal(0.0, slow10.ProbabilityAtLeast(1), 6);
        }

        [Fact]
        public void MonsterDiceModel_SpecialVerifiedMonsters_MatchReplayGroundTruth()
        {
            // 1040 fixed 4 ignores slow -3
            var fixed4 = MonsterDiceModel.GetDistribution(MonsterDiceMode.FixedFourIgnoreModifiers, 0, 3);
            Assert.Equal(4, fixed4.MinSteps);
            Assert.Equal(4, fixed4.MaxSteps);
            Assert.Equal(1.0, fixed4.ProbabilityAtLeast(4), 6);
            Assert.Equal(0.0, fixed4.ProbabilityAtLeast(5), 6);

            // 1014 / 1008 fixed 3 ignores slow -3
            var fixed3 = MonsterDiceModel.GetDistribution(MonsterDiceMode.FixedThreeIgnoreModifiers, 0, 3);
            Assert.Equal(3, fixed3.MinSteps);
            Assert.Equal(3, fixed3.MaxSteps);
            Assert.Equal(1.0, fixed3.ProbabilityAtLeast(3), 6);
            Assert.Equal(0.0, fixed3.ProbabilityAtLeast(4), 6);

            // 1032 immovable with 10321101 only; unlocks back to 1..10 once 10311102 is present
            var lockedMap = new LiveBuffMap();
            lockedMap.ApplyFullReplace(new[] { new LiveBuffEntry(1, MonsterDiceModel.BuffIdImmovable_1032, 0, 0) });
            Assert.Equal(MonsterDiceMode.ImmovableZero, MonsterDiceModel.ResolveDiceMode(1032, lockedMap.BuildSummary()));

            var unlockedMap = new LiveBuffMap();
            unlockedMap.ApplyFullReplace(new[]
            {
                new LiveBuffEntry(1, MonsterDiceModel.BuffIdImmovable_1032, 0, 0),
                new LiveBuffEntry(2, MonsterDiceModel.BuffIdUnlock_1032, 0, 0)
            });
            Assert.Equal(MonsterDiceMode.StandardUniform1To10, MonsterDiceModel.ResolveDiceMode(1032, unlockedMap.BuildSummary()));
        }

        [Fact]
        public void StartTileExcludedAtStep0_ButLoopbackAtStepGe1TriggersAttack()
        {
            // Linear board: monster at tile 2 facing right (from=1). Candidate tile 2 cannot be looped back to.
            var line = MakeLine(12);
            var mLine = MakeMonster(100, "巡逻史莱姆", landId: 2, fromLandId: 1);
            var players = new[] { MakePlayer(1, 0, landId: 0) };

            var lineRes = LandingThreatPredictor.EvaluateCandidate(line, new[] { mLine }, players, 1, candidateLandId: 2);
            Assert.NotNull(lineRes);
            Assert.True(lineRes.IsSafe);
            Assert.Equal("安全", lineRes.FormattedCardText);

            // 4-tile cycle: monster at tile 0 facing 1 (from=3).
            // Step 0 is tile 0 (does NOT attack!), then walks 1->2->3->0 at step 4 -> DOES attack with P(R>=4)=70.00%!
            var cycle = MakeCycle(4);
            var mCycle = MakeMonster(101, "绕圈猫头鹰", landId: 0, fromLandId: 3);
            var cycleRes = LandingThreatPredictor.EvaluateCandidate(cycle, new[] { mCycle }, players, 1, candidateLandId: 0);
            Assert.NotNull(cycleRes);
            Assert.False(cycleRes.IsSafe);
            Assert.Single(cycleRes.Entries);
            Assert.Equal(4, cycleRes.Entries[0].DistanceSteps);
            Assert.Equal(0.7, cycleRes.Entries[0].AttackProbability, 6);
            Assert.Equal("绕圈猫头鹰 追 4 格：70.00%", cycleRes.FormattedCardText);
        }

        [Fact]
        public void EarlierTeammateConsumesMonstersSingleTurnAttack_WhileSameTileTeammateDoesNot()
        {
            // Line 0..10: monster at 0 (from=-1 -> walks 1,2,3,4,5...)
            var line = MakeLine(11);
            var m = MakeMonster(200, "守卫", landId: 0, fromLandId: -1);
            // Teammate P2 stands at tile 3. Local player P1 evaluates landing on tile 5 (behind P2) vs tile 3 (same as P2).
            var players = new[]
            {
                MakePlayer(1, 0, landId: 9),
                MakePlayer(2, 1, landId: 3)
            };

            var behindTeammate = LandingThreatPredictor.EvaluateCandidate(line, new[] { m }, players, 1, candidateLandId: 5);
            Assert.True(behindTeammate.IsSafe);

            var sameTileAsTeammate = LandingThreatPredictor.EvaluateCandidate(line, new[] { m }, players, 1, candidateLandId: 3);
            Assert.False(sameTileAsTeammate.IsSafe);
            Assert.Single(sameTileAsTeammate.Entries);
            Assert.Equal(3, sameTileAsTeammate.Entries[0].DistanceSteps);
            Assert.Equal(0.8, sameTileAsTeammate.Entries[0].AttackProbability, 6);
        }

        [Fact]
        public void SameMonsterMultiBranchDisjointSum_AndTwoDistinctMonstersIndependentProduct()
        {
            // Diamond fork at tile 0 (from=10, unknown/uniform split via ShirleyThrow on fork 0 -> branches 1 & 2):
            // Branch A: 0 -> 1 -> 9 (distance 2, prob 0.5 * P(R>=2) = 0.5 * 0.9 = 0.45)
            // Branch B: 0 -> 2 -> 3 -> 4 -> 5 -> 9 (distance 5, prob 0.5 * P(R>=5) = 0.5 * 0.6 = 0.30)
            // Disjoint sum for same monster = 0.45 + 0.30 = 0.75 (NOT 1 - 0.55*0.70 = 0.615!)
            var m1 = MakeMonster(300, "雪莉被扔怪", landId: 0, fromLandId: -1);
            m1.SkillMoveKind = SkillMoveKind.ShirleyThrow;
            var g2 = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 2 }),
                new LandNodeSnapshot(1, new[] { 0, 9 }),
                new LandNodeSnapshot(2, new[] { 0, 3 }),
                new LandNodeSnapshot(3, new[] { 2, 4 }),
                new LandNodeSnapshot(4, new[] { 3, 5 }),
                new LandNodeSnapshot(5, new[] { 4, 9 }),
                new LandNodeSnapshot(9, new[] { 1, 5, 11 }),
                new LandNodeSnapshot(11, new[] { 9 })
            });

            var players = new[] { MakePlayer(1, 0, landId: 11) };
            var resOne = LandingThreatPredictor.EvaluateCandidate(g2, new[] { m1 }, players, 1, candidateLandId: 9);
            // Grouped per monster (D1-M8): 1 entry with 2 distance breakdowns summing to 0.75
            Assert.Single(resOne.Entries);
            Assert.Equal(2, resOne.Entries[0].DistanceBreakdowns.Count);
            Assert.Equal(2, resOne.Entries[0].DistanceBreakdowns[0].DistanceSteps);
            Assert.Equal(0.45, resOne.Entries[0].DistanceBreakdowns[0].AttackProbability, 6);
            Assert.Equal(5, resOne.Entries[0].DistanceBreakdowns[1].DistanceSteps);
            Assert.Equal(0.30, resOne.Entries[0].DistanceBreakdowns[1].AttackProbability, 6);
            Assert.Equal(0.75, resOne.Entries[0].AttackProbability, 6);
            Assert.Equal(0.75, resOne.AnyAttackProbability, 6);
            Assert.Contains("雪莉被扔怪 追 2/5 格：75.00%", resOne.FormattedCardText);

            var g3 = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 2 }),
                new LandNodeSnapshot(1, new[] { 0, 9 }),
                new LandNodeSnapshot(2, new[] { 0, 3 }),
                new LandNodeSnapshot(3, new[] { 2, 4 }),
                new LandNodeSnapshot(4, new[] { 3, 5 }),
                new LandNodeSnapshot(5, new[] { 4, 9 }),
                new LandNodeSnapshot(9, new[] { 1, 5, 11 }),
                new LandNodeSnapshot(11, new[] { 9, 12 }),
                new LandNodeSnapshot(12, new[] { 11, 13 }),
                new LandNodeSnapshot(13, new[] { 12, 14 }),
                new LandNodeSnapshot(14, new[] { 13, 15 }),
                new LandNodeSnapshot(15, new[] { 14 })
            });
            var m2 = MakeMonster(301, "右侧精英", landId: 15, fromLandId: -1); // distance 5 to tile 9 -> P=60%

            var resTwo = LandingThreatPredictor.EvaluateCandidate(g3, new[] { m1, m2 }, players, 1, candidateLandId: 9);
            Assert.Equal(2, resTwo.Entries.Count);
            // Independent product: 1 - (1 - 0.75) * (1 - 0.60) = 1 - 0.25 * 0.40 = 0.90
            Assert.Equal(0.90, resTwo.AnyAttackProbability, 6);
            Assert.Contains("雪莉被扔怪 追 2/5 格：75.00%", resTwo.FormattedCardText);
            Assert.Contains("右侧精英 追 5 格：60.00%", resTwo.FormattedCardText);
            Assert.Equal(1.35, resTwo.ExpectedAttackCount, 6);
            Assert.Contains("受击率：90.00%，次数期望：1.35", resTwo.FormattedCardText);
        }

        [Fact]
        public void Stealth_CrimeRequirement_Thief_And_ActedMonster_AreRespected()
        {
            var line = MakeLine(8);
            var warden = MakeMonster(400, "典狱长", landId: 0, fromLandId: -1, heroId: 1067);
            warden.RequiresCrimeTarget = true;

            // Local P1 has CrimeNum=0 while teammate P2 on the SAME tile 3 has CrimeNum=2:
            // Warden attacks P2 on tile 3, NOT P1!
            var players = new[]
            {
                MakePlayer(1, 0, landId: 7, canBeAttacked: true, crimeNum: 0),
                MakePlayer(2, 1, landId: 3, canBeAttacked: true, crimeNum: 2)
            };
            var resWarden = LandingThreatPredictor.EvaluateCandidate(line, new[] { warden }, players, 1, candidateLandId: 3);
            Assert.True(resWarden.IsSafe);

            // Stealth P1 (CanBeAttacked=false) is safe from normal aggressive monster
            var normalM = MakeMonster(401, "普通怪", landId: 0, fromLandId: -1);
            var stealthPlayers = new[] { MakePlayer(1, 0, landId: 7, canBeAttacked: false) };
            Assert.True(LandingThreatPredictor.EvaluateCandidate(line, new[] { normalM }, stealthPlayers, 1, 3).IsSafe);

            // Thief & already-acted monster are excluded
            var thief = MakeMonster(402, "小偷", landId: 0, fromLandId: -1, heroId: 1001);
            thief.IsNormalAggressive = false;
            thief.IsThief = true;
            var acted = MakeMonster(403, "已行动怪", landId: 0, fromLandId: -1);
            acted.HasActedThisRound = true;
            var normalPlayers = new[] { MakePlayer(1, 0, landId: 7) };
            Assert.True(LandingThreatPredictor.EvaluateCandidate(line, new[] { thief, acted }, normalPlayers, 1, 3).IsSafe);
        }

        [Fact]
        public void LandingThreatCache_ReusesOnIdenticalInputs_AndInvalidatesOnMoveModifierChange()
        {
            var line = MakeLine(12);
            var m = MakeMonster(500, "史莱姆", landId: 0, fromLandId: -1);
            var players = new[] { MakePlayer(1, 0, landId: 10) };
            var cache = new LandingThreatCache();

            var first = cache.GetOrCompute(line, new[] { m }, players, 1, new[] { 4 }, layoutGen: 1);
            var second = cache.GetOrCompute(line, new[] { m }, players, 1, new[] { 4 }, layoutGen: 1);
            Assert.Same(first, second);
            Assert.Equal(0.7, first[0].AnyAttackProbability, 6);

            m.ExtraMinusMovePoint = 2;
            var third = cache.GetOrCompute(line, new[] { m }, players, 1, new[] { 4 }, layoutGen: 1);
            Assert.NotSame(first, third);
            Assert.Equal(0.5, third[0].AnyAttackProbability, 6);
        }

        [Fact]
        public void SpeedBoostReachesBeyond10_AndSlow3ReducesStep1To70Percent()
        {
            var line = MakeLine(16);
            var players = new[] { MakePlayer(1, 0, landId: 15) };

            var fast = MakeMonster(600, "加速史莱姆", landId: 0, fromLandId: -1);
            fast.ExtraAddMovePoint = 3; // rolls 4..13
            var res12 = LandingThreatPredictor.EvaluateCandidate(line, new[] { fast }, players, 1, candidateLandId: 12);
            Assert.False(res12.IsSafe);
            Assert.Equal(0.2, res12.Entries[0].AttackProbability, 6);
            Assert.Equal("加速史莱姆 追 12 格：20.00%", res12.FormattedCardText);

            var slow = MakeMonster(601, "减速史莱姆", landId: 0, fromLandId: -1);
            slow.ExtraMinusMovePoint = 3; // raw 1..3 -> 0; raw 4..10 -> 1..7
            var res1 = LandingThreatPredictor.EvaluateCandidate(line, new[] { slow }, players, 1, candidateLandId: 1);
            Assert.False(res1.IsSafe);
            Assert.Equal(0.7, res1.Entries[0].AttackProbability, 6);
            Assert.Equal("减速史莱姆 追 1 格：70.00%", res1.FormattedCardText);

            var res8 = LandingThreatPredictor.EvaluateCandidate(line, new[] { slow }, players, 1, candidateLandId: 8);
            Assert.True(res8.IsSafe);
        }

        [Fact]
        public void TauntedMonsterStillAttacksLocalPlayerBlockingItsPathToTaunter()
        {
            // Line 0..8: monster at 0 (from=-1), taunted by P2 at tile 6; P1 evaluates landing on tile 3 (blocking path).
            var line = MakeLine(9);
            var m = MakeMonster(700, "被嘲讽精英", landId: 0, fromLandId: -1);
            m.IsTaunted = true;
            m.TauntTargetPlayerId = 2;
            var players = new[]
            {
                MakePlayer(1, 0, landId: 8),
                MakePlayer(2, 1, landId: 6)
            };

            var res = LandingThreatPredictor.EvaluateCandidate(line, new[] { m }, players, 1, candidateLandId: 3);
            Assert.False(res.IsSafe);
            Assert.Single(res.Entries);
            Assert.Equal(3, res.Entries[0].DistanceSteps);
            Assert.Equal(0.8, res.Entries[0].AttackProbability, 6);
        }

        [Fact]
        public void FormattingBoundaries_OverflowTruncation_AndMultiCandidateDeduplication()
        {
            Assert.Equal("0.00%", LandingThreatPredictor.FormatProbabilityPercent2(0.0));
            Assert.Equal("0.00%", LandingThreatPredictor.FormatProbabilityPercent2(double.NaN));
            Assert.Equal("<0.01%", LandingThreatPredictor.FormatProbabilityPercent2(0.00001));
            Assert.Equal("0.01%", LandingThreatPredictor.FormatProbabilityPercent2(0.0001));
            Assert.Equal("33.33%", LandingThreatPredictor.FormatProbabilityPercent2(1.0 / 3.0));
            Assert.Equal("99.99%", LandingThreatPredictor.FormatProbabilityPercent2(0.9999));
            Assert.Equal(">99.99%", LandingThreatPredictor.FormatProbabilityPercent2(0.99999));
            Assert.Equal("100.00%", LandingThreatPredictor.FormatProbabilityPercent2(1.0));

            // 8 monsters attacking same tile -> top 6 displayed + overflow summary + combined probability
            var line = MakeLine(12);
            var monsters = new List<MonsterState>();
            for (int i = 0; i < 8; i++)
            {
                var m = MakeMonster(800 + i, "怪" + (i + 1), landId: 0, fromLandId: -1);
                m.ActionOrderRank = i + 1;
                monsters.Add(m);
            }
            var players = new[] { MakePlayer(1, 0, landId: 11) };
            var multi = LandingThreatPredictor.EvaluateCandidates(line, monsters, players, 1, new[] { 5, 5, 999, 11 }, maxDisplayEntries: 6);
            Assert.Equal(2, multi.Count);
            Assert.Equal(5, multi[0].CandidateLandId);
            Assert.Equal(8, multi[0].Entries.Count);
            Assert.Contains("...另有 2 项（共 8 项）", multi[0].FormattedCardText);
            Assert.Contains("受击率：", multi[0].FormattedCardText);
            Assert.Contains("次数期望：4.80", multi[0].FormattedCardText);
            Assert.Equal(11, multi[1].CandidateLandId);
            Assert.True(multi[1].IsSafe);
            Assert.Equal("安全", multi[1].FormattedCardText);
        }

        [Fact]
        public void ComputeInputSignature_ChangesOnEveryRelevantMonsterAndPlayerField()
        {
            var m = MakeMonster(900, "甲", landId: 2, fromLandId: 1);
            var p = MakePlayer(1, 0, landId: 5);
            string baseline = LandingThreatPredictor.ComputeInputSignature(new[] { m }, new[] { p }, 1, new[] { 4, 6 }, layoutGen: 1);

            m.ExtraAddMovePoint = 1;
            Assert.NotEqual(baseline, LandingThreatPredictor.ComputeInputSignature(new[] { m }, new[] { p }, 1, new[] { 4, 6 }, layoutGen: 1));
            m.ExtraAddMovePoint = 0;

            m.DiceMode = MonsterDiceMode.FixedFourIgnoreModifiers;
            Assert.NotEqual(baseline, LandingThreatPredictor.ComputeInputSignature(new[] { m }, new[] { p }, 1, new[] { 4, 6 }, layoutGen: 1));
            m.DiceMode = MonsterDiceMode.StandardUniform1To10;

            m.HasActedThisRound = true;
            Assert.NotEqual(baseline, LandingThreatPredictor.ComputeInputSignature(new[] { m }, new[] { p }, 1, new[] { 4, 6 }, layoutGen: 1));
            m.HasActedThisRound = false;

            m.ActionOrderRank = 3;
            Assert.NotEqual(baseline, LandingThreatPredictor.ComputeInputSignature(new[] { m }, new[] { p }, 1, new[] { 4, 6 }, layoutGen: 1));
            m.ActionOrderRank = 0;

            p.CanBeAttacked = false;
            Assert.NotEqual(baseline, LandingThreatPredictor.ComputeInputSignature(new[] { m }, new[] { p }, 1, new[] { 4, 6 }, layoutGen: 1));
            p.CanBeAttacked = true;

            Assert.NotEqual(baseline, LandingThreatPredictor.ComputeInputSignature(new[] { m }, new[] { p }, 1, new[] { 6, 4 }, layoutGen: 1));
            Assert.Equal(baseline, LandingThreatPredictor.ComputeInputSignature(new[] { m }, new[] { p }, 1, new[] { 4, 6 }, layoutGen: 1));
        }
    }
}
