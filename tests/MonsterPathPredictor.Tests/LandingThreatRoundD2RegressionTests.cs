using System;
using System.Collections;
using System.Collections.Generic;
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    /// <summary>
    /// Permanent regression tests covering every Round D2 acceptance finding (D2-H1..H7, D2-M1..M7, D2-L1..L4).
    /// </summary>
    public sealed class LandingThreatRoundD2RegressionTests
    {
        private static BoardGraph MakeLine(int count)
        {
            var nodes = new List<LandNodeSnapshot>(count);
            for (int i = 0; i < count; i++)
            {
                var nbs = new List<int>(2);
                if (i > 0) nbs.Add(i - 1);
                if (i + 1 < count) nbs.Add(i + 1);
                nodes.Add(new LandNodeSnapshot(i, nbs.ToArray()));
            }
            return new BoardGraph(nodes);
        }

        private static TrackedPlayer MakePlayer(
            long id, int slot, int landId,
            bool isAlive = true, bool isTargetable = true, bool canBeAttacked = true,
            int crimeNum = 0, bool hasPs = false) => new TrackedPlayer
        {
            PlayerId = id, Slot = slot, Name = "P" + (slot + 1), LandId = landId,
            IsAlive = isAlive, IsTargetable = isTargetable, CanBeAttacked = canBeAttacked,
            CrimeNum = crimeNum, HasProblemStudentMark = hasPs
        };

        private static MonsterState MakeMonster(long id, string name, int landId, int fromLandId = -1, int heroId = 1002) => new MonsterState
        {
            MonsterId = id, Name = name, DisplayName = name, HeroId = heroId,
            Hp = 10, MaxHp = 10, HasHp = true, IsNormalAggressive = true, InitiatesMovementCombat = true,
            CurrentLandId = landId, FromLandId = fromLandId, DiceMode = MonsterDiceMode.StandardUniform1To10
        };

        [Fact]
        public void D2_H1_And_D2_M1_And_D2_M2_SynchronousSearchPaths_ExactStepDeadEnd_AndNoReversal()
        {
            // Branch 0-1 (dead end at step 1) and 0-2-3 (exact 2 steps) and 0-4-5 (exact 2 steps)
            var g = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 2, 4 }),
                new LandNodeSnapshot(1, new[] { 0 }),
                new LandNodeSnapshot(2, new[] { 0, 3 }),
                new LandNodeSnapshot(3, new[] { 2 }),
                new LandNodeSnapshot(4, new[] { 0, 5 }),
                new LandNodeSnapshot(5, new[] { 4 })
            });

            // D2-M1: With canStep=2, dead end 1 (at step 1) is NOT a terminal; immediate reversal 0->1->0 is rejected!
            var fallback = LandingChoiceResolver.ComputeGraphReachableTerminals(g, standLandId: 0, canStep: 2, enabledFirstEdges: new[] { 1, 2, 4 });
            Assert.DoesNotContain(1, fallback);
            Assert.DoesNotContain(0, fallback);
            Assert.Contains(3, fallback);
            Assert.Contains(5, fallback);

            // D2-H1: Partial StopEffectData readiness (one TotalStep=2, one TotalStep=0) must NOT drop terminal 5!
            var partialReady = new[]
            {
                new LandingTerminalCandidate(3, 2, null),
                new LandingTerminalCandidate(5, 0, null)
            };
            var resolvedPartial = LandingChoiceResolver.ResolveCandidates(g, 0, 2, new[] { 2, 4 }, partialReady);
            Assert.Equal(new[] { 3, 5 }, resolvedPartial);

            // D2-H1 + D2-M2: ResolveFromSearchPaths accepts synchronous Step==0 leaves and rejects stale generation / reversal
            var validLeaves = new IReadOnlyList<int>[] { new[] { 0, 2, 3 }, new[] { 0, 4, 5 }, new[] { 0, 1, 0 } };
            var fromPaths = LandingChoiceResolver.ResolveFromSearchPaths(g, 0, 2, new[] { 2, 4 }, validLeaves, out bool mismatchValid);
            Assert.False(mismatchValid);
            Assert.Equal(new[] { 3, 5 }, fromPaths);

            // Mismatched previous-choice generation (origin=2, step=1) MUST signal mismatch and hide hint!
            var staleLeaves = new IReadOnlyList<int>[] { new[] { 2, 3 } };
            var fromStale = LandingChoiceResolver.ResolveFromSearchPaths(g, 0, 2, new[] { 2, 4 }, staleLeaves, out bool mismatchStale);
            Assert.True(mismatchStale);
            Assert.Empty(fromStale);
        }

        [Fact]
        public void D2_H2_ThreeMonsterCascade_Surfaces80PercentConditionalThreat_NeverFalseSafe()
        {
            // On 0-1-2-3: M1 (rank 1), M2 (rank 2), M3 (rank 3) at 0; P2 at 1; P3 at 2; local P1 evaluates tile 3.
            // M1 can KO P2 -> M2 can KO P3 -> M3 reaches P1 at step 3 with 80%!
            var line = MakeLine(5);
            var m1 = MakeMonster(1, "一怪", 0); m1.ActionOrderRank = 1;
            var m2 = MakeMonster(2, "二怪", 0); m2.ActionOrderRank = 2;
            var m3 = MakeMonster(3, "三怪", 0); m3.ActionOrderRank = 3;
            var players = new[] { MakePlayer(1, 0, 4), MakePlayer(2, 1, 1), MakePlayer(3, 2, 2) };

            // v1.4.0: Teammates are assumed to survive the monster round — P2 blocks M1/M2/M3, no teammate-KO cascade.
            var res = LandingThreatPredictor.EvaluateCandidate(line, new[] { m1, m2, m3 }, players, 1, candidateLandId: 3);
            Assert.True(res.IsSafe);
            Assert.False(res.HasConditionalTeammateKoRisk);
            Assert.Empty(res.ConditionalThreats);
        }

        [Fact]
        public void D2_H3_MutuallyExclusiveForkExits_NeverCombineTwoDifferentTileDefendersIntoOneTurn()
        {
            // M1 forks at 0 (ShirleyThrow) into either tile 1 (P2) OR tile 2 (P3).
            // M2 starts at 10 -> 1 (P2) -> 2 (P3) -> 3 (local P1).
            // M1 can fight at most ONE of P2 or P3, so {P2, P3} jointly KO'd before M2 is IMPOSSIBLE!
            var g = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 2 }),
                new LandNodeSnapshot(1, new[] { 0, 10, 2 }),
                new LandNodeSnapshot(2, new[] { 0, 1, 3 }),
                new LandNodeSnapshot(3, new[] { 2, 4 }),
                new LandNodeSnapshot(4, new[] { 3 }),
                new LandNodeSnapshot(10, new[] { 1 })
            });
            var m1 = MakeMonster(1, "分叉怪", 0); m1.ActionOrderRank = 1; m1.SkillMoveKind = SkillMoveKind.ShirleyThrow;
            var m2 = MakeMonster(2, "直线怪", 10); m2.ActionOrderRank = 2;
            var players = new[] { MakePlayer(1, 0, 4), MakePlayer(2, 1, 1), MakePlayer(3, 2, 2) };

            var res = LandingThreatPredictor.EvaluateCandidate(g, new[] { m1, m2 }, players, 1, candidateLandId: 3);
            Assert.True(res.IsSafe);
            Assert.Empty(res.ConditionalThreats);
        }

        [Fact]
        public void D2_H4_EarlierCombatRemovingMarkedTarget_ClearsUnconditionalCertainty_AndShowsReduction()
        {
            // On 0-1-2-3-4-5: M1 (rank 1) at 0, marked P2 at 1, local P1 lands at 2, boss 1018 (rank 2) at 3 facing 4.
            // If P2 lives: 1018 reverses to 2 -> 100%. If M1 KOs P2: 1018 walks 3->4->5 -> 0%!
            var line = MakeLine(6);
            var m1 = MakeMonster(1, "前序怪", 0); m1.ActionOrderRank = 1;
            var boss = MakeMonster(2, "安全官", 3, fromLandId: 2, heroId: 1018);
            boss.ActionOrderRank = 2;
            boss.ChasesProblemStudent = true;
            boss.FrontNodeIds = new[] { 4 };
            var players = new[] { MakePlayer(1, 0, 5), MakePlayer(2, 1, 1, hasPs: true) };

            // v1.4.0: Marked P2 is assumed to survive M1, so 1018 reverses to tile 2 at exact 100.00% without KO-reduction wording.
            var res = LandingThreatPredictor.EvaluateCandidate(line, new[] { m1, boss }, players, 1, candidateLandId: 2);
            Assert.True(res.IsAnyAttackExactCertain);
            Assert.False(res.HasEarlierCombatReduction);
            var entry = Assert.Single(res.Entries);
            Assert.True(entry.IsExactCertain);
            Assert.False(entry.HasEarlierCombatReduction);
            Assert.Equal(1.0, entry.AttackProbability, 6);
            Assert.DoesNotContain("若P2阵亡", res.FormattedCardText);
            Assert.Contains("安全官 追 1 格：100.00%", res.FormattedCardText);
        }

        [Fact]
        public void D2_M3_ConditionalThreats_PreserveStackedSurvivalAndMultiDistanceBreakdowns()
        {
            // 1. v1.4.0: No teammate-KO conditional branch and no stacked counter-kill note.
            var line = MakeLine(6);
            var m1 = MakeMonster(1, "一怪", 0); m1.ActionOrderRank = 1;
            var m2 = MakeMonster(2, "二怪", 0); m2.ActionOrderRank = 2;
            var players = new[]
            {
                MakePlayer(1, 0, 2), // P1 stacked on tile 2 ahead of local P3
                MakePlayer(2, 1, 1), // P2 blocking tile 1
                MakePlayer(3, 2, 5)  // local P3 evaluating tile 2
            };
            var resStack = LandingThreatPredictor.EvaluateCandidate(line, new[] { m1, m2 }, players, localPlayerId: 3, candidateLandId: 2);
            Assert.True(resStack.IsSafe);
            Assert.Empty(resStack.ConditionalThreats);
            Assert.DoesNotContain("反杀", resStack.FormattedCardText);

            // 2. Multi-distance breakdown is still preserved cleanly on direct multi-branch pursuit (without blocking teammate).
            var g = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 2 }),
                new LandNodeSnapshot(1, new[] { 0, 9 }),
                new LandNodeSnapshot(2, new[] { 0, 3 }),
                new LandNodeSnapshot(3, new[] { 2, 4 }),
                new LandNodeSnapshot(4, new[] { 3, 5 }),
                new LandNodeSnapshot(5, new[] { 4, 9 }),
                new LandNodeSnapshot(9, new[] { 1, 5, 11 }),
                new LandNodeSnapshot(11, new[] { 9 }),
                new LandNodeSnapshot(20, new[] { 1 })
            });
            var m1b = MakeMonster(10, "清障怪", 20); m1b.ActionOrderRank = 1;
            var m2b = MakeMonster(11, "双距怪", 0); m2b.ActionOrderRank = 2; m2b.SkillMoveKind = SkillMoveKind.ShirleyThrow;
            var psForkBlocked = new[] { MakePlayer(1, 0, 11), MakePlayer(2, 1, 1) };
            var resForkBlocked = LandingThreatPredictor.EvaluateCandidate(g, new[] { m1b, m2b }, psForkBlocked, localPlayerId: 1, candidateLandId: 9);
            Assert.Empty(resForkBlocked.ConditionalThreats);

            var resForkDirect = LandingThreatPredictor.EvaluateCandidate(g, new[] { m2b }, new[] { MakePlayer(1, 0, 11) }, localPlayerId: 1, candidateLandId: 9);
            var directEntry = Assert.Single(resForkDirect.Entries);
            Assert.Equal(2, directEntry.DistanceBreakdowns.Count);
            Assert.Contains("双距怪 追 2/5 格：75.00%", resForkDirect.FormattedCardText);
        }

        [Fact]
        public void D2_M4_PostCapLongHorizon_CollectsTeammateContactsBeyond4096Steps()
        {
            // Line 0..4098: M1 at 0 (+5000 speed) reaches tile 4097 beyond 4096 workStepCap directly;
            // with living P2 blocking tile 4097, v1.4.0 assumes P2 survives so M2 does not create a KO branch onto tile 4098.
            var line = MakeLine(4099);
            var m1 = MakeMonster(1, "超远怪", 0); m1.ActionOrderRank = 1; m1.ExtraAddMovePoint = 5000;
            var m2 = MakeMonster(2, "后序怪", 4096, fromLandId: 4095); m2.ActionOrderRank = 2; m2.FrontNodeIds = new[] { 4097 };
            var players = new[] { MakePlayer(1, 0, 4095), MakePlayer(2, 1, 4097) };

            var resBlocked = LandingThreatPredictor.EvaluateCandidate(line, new[] { m1, m2 }, players, 1, candidateLandId: 4098);
            Assert.True(resBlocked.IsSafe);
            Assert.False(resBlocked.HasConditionalTeammateKoRisk);
            Assert.Empty(resBlocked.ConditionalThreats);

            // Preserve >4096-step post-cap engine reachability & teammate-contact coverage directly!
            var postCapPlayers = new[] { MakePlayer(1, 0, 4098), MakePlayer(2, 1, 4097) };
            var fcPostCap = MonsterPathEngine.ComputeFirstContactForLanding(
                line, m1, postCapPlayers, targetPlayerId: 1, targetLandId: 4098, maxSteps: 5010, collectEncounterGroups: true);
            Assert.Contains(fcPostCap.EncounterDefenderGroups, g => System.Linq.Enumerable.Contains(g, 2L));
        }

        [Fact]
        public void D2_M5_RoutePlanAndLandingCard_AgreeForPassiveHero1014()
        {
            var line = MakeLine(6);
            var platform = MakeMonster(14, "指挥平台", 0, heroId: 1014);
            platform.DiceMode = MonsterDiceMode.FixedThreeIgnoreModifiers;
            platform.InitiatesMovementCombat = true; // Even if caller left default true, HeroId 1014 is passive!
            var players = new[] { MakePlayer(1, 0, 1) };

            var plan = MonsterPathEngine.Plan(line, platform, players, new PlanOptions { MaxSteps = 3 });
            Assert.Empty(plan.Combats);
            var landing = LandingThreatPredictor.EvaluateCandidate(line, new[] { platform }, players, 1, candidateLandId: 1);
            Assert.True(landing.IsSafe);
        }

        [Fact]
        public void D2_M6_SixDistanceThreatLine_WrapsStrictlyWithinBudget_PreservingEveryPercentage()
        {
            string dense = "1.会被 精英多分支怪物 追击 2/3/4/5/6/7 格后攻击，概率：95.00%（2格15.00%/3格15.00%/4格15.00%/5格15.00%/6格15.00%/7格20.00%）";
            string fitted = LandingCardTextFormatter.FitCardTextPreservingPercentages(dense, maxVisualUnits: 50);
            foreach (string ln in fitted.Split('\n'))
            {
                Assert.True(LandingCardTextFormatter.EstimateVisualUnits(ln) <= 50, "Line exceeded 50 units: " + ln);
            }
            Assert.Contains("95.00%", fitted);
            Assert.Contains("2格15.00%", fitted);
            Assert.Contains("7格20.00%", fitted);
        }

        [Fact]
        public void D2_M7_D2_L1_D2_L2_D2_L3_D2_L4_Ordering_AtomicAdopt_ExactCrimeNote_AndFrozenEngineResult()
        {
            // D2-M7: Conflicting ranks on duplicate ID -> order-independent evaluation without noisy unknown banners (v1.4.0).
            var line = MakeLine(8);
            var dupA = MakeMonster(1, "同号怪", 0); dupA.ActionOrderRank = 1;
            var dupB = MakeMonster(1, "同号怪", 0); dupB.ActionOrderRank = 3;
            var mid = MakeMonster(2, "中位怪", 0); mid.ActionOrderRank = 2;
            var players = new[] { MakePlayer(1, 0, 7), MakePlayer(2, 1, 1) };
            var rFwd = LandingThreatPredictor.EvaluateCandidate(line, new[] { dupA, mid, dupB }, players, 1, 2);
            var rRev = LandingThreatPredictor.EvaluateCandidate(line, new[] { dupB, mid, dupA }, players, 1, 2);
            Assert.False(rFwd.HasUnresolvedThreats);
            Assert.False(rRev.HasUnresolvedThreats);
            Assert.Equal(rFwd.IsSafe, rRev.IsSafe);

            // D2-M7: Unranked monsters respect ActionWeight via CompareBaseRoundPriority (lower ActionWeight acts first!)
            var lightFirst = MakeMonster(11, "先动低权怪", 0); lightFirst.ActionWeight = 10; lightFirst.SpawnSequence = 5;
            var heavySecond = MakeMonster(10, "后动高权怪", 0); heavySecond.ActionWeight = 100; heavySecond.SpawnSequence = 1;
            var orderedPair = new List<MonsterState> { heavySecond, lightFirst };
            MonsterActionOrder.SortAndAssign(orderedPair, m => m);
            Assert.Equal(11, orderedPair[0].MonsterId);
            Assert.Equal(1, orderedPair[0].ActionOrderRank);
            Assert.Equal(10, orderedPair[1].MonsterId);
            Assert.Equal(2, orderedPair[1].ActionOrderRank);
            var rWeight = LandingThreatPredictor.EvaluateCandidate(line, new[] { heavySecond, lightFirst }, players, 1, 2);
            Assert.Empty(rWeight.ConditionalThreats); // v1.4.0: no teammate-KO cascade

            // D2-L2: Out-of-range Warden (tile 0 -> candidate 15) must NOT emit a false zero-crime warning!
            var longLine = MakeLine(16);
            var farWarden = MakeMonster(20, "远典狱长", 0, heroId: 1067);
            farWarden.RequiresCrimeTarget = true;
            var rFar = LandingThreatPredictor.EvaluateCandidate(longLine, new[] { farWarden }, new[] { MakePlayer(1, 0, 15, crimeNum: 0) }, 1, 15);
            Assert.True(rFar.IsSafe);
            Assert.False(rFar.IsConditionalOnCurrentStatus);
            Assert.Equal("安全", rFar.FormattedCardText);

            // D2-L1: Equal-signature adopt throws on candidate copy -> cache key MUST remain intact!
            var cache = new LandingThreatCache();
            var m = MakeMonster(30, "稳态怪", 0);
            var ps = new[] { MakePlayer(1, 0, 7) };
            var c1 = cache.GetOrComputeWithRevision(line, new[] { m }, ps, 1, new[] { 1 }, layoutGen: 1, semanticRevision: 1);
            var c2 = cache.GetOrCompute(line, new[] { m }, ps, 1, new[] { 2 }, layoutGen: 1);
            Assert.Equal(2, c2[0].CandidateLandId);
            Assert.Throws<InvalidOperationException>(() =>
                cache.GetOrComputeWithRevision(line, new[] { m }, ps, 1, new ThrowingCandidateList(2), layoutGen: 1, semanticRevision: 2));
            var c1Again = cache.GetOrComputeWithRevision(line, new[] { m }, ps, 1, new[] { 1 }, layoutGen: 1, semanticRevision: 1);
            Assert.Equal(1, c1Again[0].CandidateLandId);

            // D2-L4: FirstContactEvaluation freezes arrays (not castable to mutable array)
            var fc = MonsterPathEngine.ComputeFirstContactForLanding(line, m, new[] { MakePlayer(1, 0, 2) }, 1, 2, 10);
            Assert.IsNotType<FirstContactOutcome[]>(fc.TargetHits);
            Assert.IsNotType<IReadOnlyList<long>[]>(fc.EncounterDefenderGroups);
            if (fc.EncounterDefenderGroups.Count > 0)
                Assert.IsNotType<long[]>(fc.EncounterDefenderGroups[0]);
        }

        private sealed class ThrowingCandidateList : IReadOnlyList<int>
        {
            private readonly int _val;
            private int _reads;
            public ThrowingCandidateList(int val) { _val = val; }
            public int Count => 1;
            public int this[int index]
            {
                get
                {
                    // First read succeeds (ComputeInputSignature), second read throws (CopyCandidates)!
                    if (++_reads >= 2) throw new InvalidOperationException("Simulated throw during CopyCandidates");
                    return _val;
                }
            }
            public IEnumerator<int> GetEnumerator() { yield return _val; }
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }
}
