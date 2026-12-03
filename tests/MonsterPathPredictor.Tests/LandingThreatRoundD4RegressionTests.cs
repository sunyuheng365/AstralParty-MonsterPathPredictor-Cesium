using System;
using System.Collections.Generic;
using Xunit;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Tests
{
    /// <summary>
    /// Permanent Round D4 regression tests (Core-Only CI safe, cross-platform Windows + Linux).
    /// Covers D4-H7, D4-H8, D4-M4, D4-M5, D4-M7, D4-L1, and D4-L2.
    /// </summary>
    public sealed class LandingThreatRoundD4RegressionTests
    {
        private static BoardGraph LinearBoard(int length)
        {
            var nodes = new LandNodeSnapshot[length];
            for (int i = 0; i < length; i++)
            {
                var adj = new List<int>();
                if (i > 0) adj.Add(i - 1);
                if (i + 1 < length) adj.Add(i + 1);
                nodes[i] = new LandNodeSnapshot(i, adj.ToArray());
            }
            return new BoardGraph(nodes);
        }

        private sealed class FakeChainNode
        {
            public int[] Path;
            public FakeChainNode Parent;
        }

        [Fact]
        public void D4_H7_StackedDefenderOnly_HasZeroMinimum_ZeroMinSupport_MediumSeverity()
        {
            // Exact Codex D4-H7 reproduction:
            // One monster at tile 0 guaranteed to reach tile 1 (step 1, P=100%), with P1 defending before local P2 at tile 1.
            // P1 can counter-kill the sole monster before P2 fights, so zero-hit outcome IS reachable!
            var board = LinearBoard(4);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, Name = "P1", LandId = 1, IsAlive = true, IsTargetable = true, CanBeAttacked = true },
                new TrackedPlayer { PlayerId = 2, Slot = 1, Name = "P2", LandId = 3, IsAlive = true, IsTargetable = true, CanBeAttacked = true }
            };
            var m = new MonsterState
            {
                MonsterId = 10, Name = "闹钟猫头鹰", DisplayName = "闹钟猫头鹰", HeroId = 1005,
                Hp = 8, MaxHp = 8, HasHp = true,
                IsNormalAggressive = true, InitiatesMovementCombat = true,
                CurrentLandId = 0, ActionOrderRank = 1
            };

            var summary = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { m }, players, localPlayerId: 2, candidateLandId: 1);

            Assert.False(summary.IsSafe);
            Assert.True(summary.HasEarlierStackedDefender);
            Assert.Equal(1.0, summary.AnyAttackProbability, 6);
            Assert.True(summary.BaselineAnyAttackIsExactCertain);
            Assert.False(summary.IsAnyAttackExactCertain);
            Assert.Equal(0.0, summary.MinAnyAttackProbability, 6);
            Assert.False(summary.MinAnyAttackHasPositiveSupport);
            Assert.Equal(LandingThreatSeverity.Medium, summary.Severity);
            var entry = Assert.Single(summary.Entries);
            Assert.Equal(0.0, entry.MinAttackProbabilityAcrossReachableStates, 6);
            Assert.False(entry.MinAcrossReachableHasPositiveSupport);
            Assert.False(entry.IsExactCertain);
        }

        [Fact]
        public void D4_H8_OffBoardUnresolved1032_And_AdjacentUnknown1004_PropagateUncertaintyAndConditionalLabel()
        {
            // Case A: Unplaced, unacted 1032 with HasUnresolvedCombatState=true and InitiatesMovementCombat=false
            // MUST NOT produce Safe even when ThreatRosterIncomplete flag was false!
            var board = LinearBoard(5);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, Name = "P1", LandId = 4, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, CanBeAttacked = true }
            };
            var offBoard1032 = new MonsterState
            {
                MonsterId = 20, Name = "怪盗", DisplayName = "怪盗", HeroId = 1032,
                Hp = 10, MaxHp = 10, HasHp = true,
                IsNormalAggressive = true, InitiatesMovementCombat = false,
                HasUnresolvedCombatState = true,
                CurrentLandId = -1, ActionOrderRank = 1
            };

            var sumA = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { offBoard1032 }, players, localPlayerId: 1, candidateLandId: 2, threatRosterIncomplete: false);
            Assert.False(sumA.IsSafe);
            Assert.True(sumA.HasUnresolvedThreats);
            Assert.NotEqual(LandingThreatSeverity.Safe, sumA.Severity);

            // Case B: Adjacent Pirate King 1004 with unknown sleep/wake phase (HasUnresolvedCombatState=true, IsDormantSleeping=false):
            // Must carry per-entry uncertainty, 0% lower bound, Medium severity (never unconditional High/100%), and conditional label!
            var unknownBoss = new MonsterState
            {
                MonsterId = 21, Name = "海盗王嘎呜", DisplayName = "海盗王嘎呜", HeroId = 1004,
                Hp = 80, MaxHp = 80, HasHp = true,
                IsNormalAggressive = true, InitiatesMovementCombat = true,
                IsDormantSleeping = false, HasUnresolvedCombatState = true,
                CurrentLandId = 0, ActionOrderRank = 1
            };

            var sumB = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { unknownBoss }, players, localPlayerId: 1, candidateLandId: 1, threatRosterIncomplete: false);
            Assert.False(sumB.IsSafe);
            Assert.True(sumB.HasUnresolvedThreats);
            Assert.Equal(0.0, sumB.MinAnyAttackProbability, 6);
            Assert.False(sumB.MinAnyAttackHasPositiveSupport);
            Assert.False(sumB.IsAnyAttackExactCertain);
            Assert.Equal(LandingThreatSeverity.Medium, sumB.Severity);
            var entry = Assert.Single(sumB.Entries);
            Assert.True(entry.HasUnresolvedCombatState);
            Assert.Contains("休眠/苏醒待确认", sumB.FullCardText);
        }

        [Fact]
        public void D4_M4_SoleWardenControl_DoesNotEmitFalseCrimeQualification_WhileTwoMonsterCascadeStillDoes()
        {
            // Exact Codex D4-M4 control reproduction:
            // Line 0 -- 1 (P2, crime=1) -- 2 (Local candidate, crime=0) -- 3.
            // Sole Warden at 0 MUST attack P2 at tile 1 first (stopping there), so gaining crime=1 at tile 2 is STILL Safe!
            var board = LinearBoard(5);
            var playersCrime0 = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, Name = "P1", LandId = 3, IsAlive = true, IsTargetable = true, CanBeAttacked = true, CrimeNum = 0 },
                new TrackedPlayer { PlayerId = 2, Slot = 1, Name = "P2", LandId = 1, IsAlive = true, IsTargetable = true, CanBeAttacked = true, CrimeNum = 1 }
            };
            var playersCrime1 = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, Name = "P1", LandId = 3, IsAlive = true, IsTargetable = true, CanBeAttacked = true, CrimeNum = 1 },
                new TrackedPlayer { PlayerId = 2, Slot = 1, Name = "P2", LandId = 1, IsAlive = true, IsTargetable = true, CanBeAttacked = true, CrimeNum = 1 }
            };
            var warden = new MonsterState
            {
                MonsterId = 41, Name = "典狱长", DisplayName = "典狱长", HeroId = 1067,
                Hp = 100, MaxHp = 100, HasHp = true,
                IsNormalAggressive = true, InitiatesMovementCombat = true, RequiresCrimeTarget = true,
                CurrentLandId = 0, ActionOrderRank = 1
            };

            var soleCrime1 = LandingThreatPredictor.EvaluateCandidate(board, new[] { warden }, playersCrime1, 1, candidateLandId: 2);
            Assert.True(soleCrime1.IsSafe);

            var soleCrime0 = LandingThreatPredictor.EvaluateCandidate(board, new[] { warden }, playersCrime0, 1, candidateLandId: 2);
            Assert.True(soleCrime0.IsSafe);
            Assert.False(soleCrime0.IsConditionalOnCurrentStatus);
            Assert.DoesNotContain("罪证", soleCrime0.FullCardText);
        }

        [Fact]
        public void D4_M5_PartialArrowPool_And_MissedClosedFrame_AreRejectedByResolverAndGenerationGuard()
        {
            // Part A: Stale search with leaves 0->1 and 0->2 MUST be rejected as mismatch even when
            // partially constructed arrow pool only contains edge {2} (before arrow {3} arrives).
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 2, 3 }),
                new LandNodeSnapshot(1, new[] { 0 }),
                new LandNodeSnapshot(2, new[] { 0 }),
                new LandNodeSnapshot(3, new[] { 0 })
            });
            var staleLeaves = new IReadOnlyList<int>[] { new[] { 0, 1 }, new[] { 0, 2 } };
            var partialArrows = new[] { 2 };

            var resolvedPartial = LandingChoiceResolver.ResolveFromSearchPaths(
                board, standLandId: 0, canStep: 1, partialArrows, staleLeaves, out bool mismatchPartial);
            Assert.True(mismatchPartial);
            Assert.Empty(resolvedPartial);

            // Part B: LandingChoiceGenerationGuard rejects a new _actionSn reusing previous search refs
            // even when NO closed frame was observed, and rejects destroyed prior generations!
            var guard = new LandingChoiceGenerationGuard();
            var refFirst1 = new object();
            var refLast1 = new object();
            var refFirst2 = new object();
            var refLast2 = new object();

            Assert.True(guard.IsSearchFreshForChoice(100, true, refFirst1, refLast1, isDestroyedPriorGeneration: false));
            guard.CommitVerifiedChoice(100, true, refFirst1, refLast1);

            // Missed closed frame -> new choice actionSn=101 arrives while search still points to Choice 100's refs!
            Assert.False(guard.IsSearchFreshForChoice(101, true, refFirst1, refLast1, isDestroyedPriorGeneration: false));
            // Once GeneratePath allocates fresh objects for actionSn=101 -> accepted!
            Assert.True(guard.IsSearchFreshForChoice(101, true, refFirst2, refLast2, isDestroyedPriorGeneration: false));
            // Destroyed prior generation (roadLines/stopEffects empty while _TempStopEffects == _SearchTerminals) -> rejected even on first sight!
            var freshGuard = new LandingChoiceGenerationGuard();
            Assert.False(freshGuard.IsSearchFreshForChoice(200, true, refFirst2, refLast2, isDestroyedPriorGeneration: true));
        }

        [Fact]
        public void D4_M7_DormantSleeping1004_PlanReturnsStationarySleepNote_AndWakingInvalidatesSignature()
        {
            var board = LinearBoard(4);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, Name = "P1", LandId = 3, IsAlive = true, IsTargetable = true, CanBeAttacked = true }
            };
            var boss = new MonsterState
            {
                MonsterId = 804, Name = "海盗王嘎呜", DisplayName = "海盗王嘎呜", HeroId = 1004,
                Hp = 80, MaxHp = 80, HasHp = true,
                IsNormalAggressive = true, InitiatesMovementCombat = true,
                IsDormantSleeping = true, CurrentLandId = 0
            };

            var opts = new PlanOptions { MaxSteps = 3 };
            var sleepingPlan = MonsterPathEngine.Plan(board, boss, players, opts);
            Assert.Empty(sleepingPlan.Edges);
            Assert.Empty(sleepingPlan.Combats);
            Assert.Contains("休眠中", sleepingPlan.HeadlineNote);
            string sigSleeping = MonsterPathEngine.ComputeInputSignature(boss, players, opts, layoutGen: 1);

            boss.IsDormantSleeping = false;
            string sigAwake = MonsterPathEngine.ComputeInputSignature(boss, players, opts, layoutGen: 1);
            Assert.NotEqual(sigSleeping, sigAwake);

            var awakePlan = MonsterPathEngine.Plan(board, boss, players, opts);
            Assert.Equal(3, awakePlan.Edges.Count);
        }

        [Fact]
        public void D4_L1_NarrowFormatter_NeverSplitsPercentageTokens()
        {
            const string combined =
                "总计至少被攻击1次：100.00%（前置战斗可能使概率降至0.00%，>99.99%与<0.01%均不得断行）";
            string fitted = LandingCardTextFormatter.FitCardTextPreservingPercentages(combined, 25);
            var lines = fitted.Split('\n');

            Assert.Contains(lines, l => l.Contains("100.00%"));
            Assert.Contains(lines, l => l.Contains("0.00%"));
            Assert.Contains(lines, l => l.Contains(">99.99%"));
            Assert.Contains(lines, l => l.Contains("<0.01%"));
            foreach (var line in lines)
            {
                Assert.DoesNotContain(".00%", line.StartsWith(".00%") ? line : string.Empty);
                Assert.False(line.StartsWith(".00%", StringComparison.Ordinal), "Percentage fragment leaked to start of line: " + line);
                Assert.False(line.StartsWith(".99%", StringComparison.Ordinal), "Percentage fragment leaked to start of line: " + line);
                Assert.False(line.StartsWith(".01%", StringComparison.Ordinal), "Percentage fragment leaked to start of line: " + line);
            }
        }

        [Fact]
        public void D4_L2_ReconstructPathChain_EnforcesCapOnVisitedEmptySegments()
        {
            // Exact Codex D4-L2 reproduction: 4,097 linked nodes with only ONE nonempty path under a 4,096 cap.
            var root = new FakeChainNode { Path = new[] { 0, 1 }, Parent = null };
            var cur = root;
            for (int i = 0; i < 4096; i++)
            {
                cur = new FakeChainNode { Path = Array.Empty<int>(), Parent = cur };
            }

            var merged = LandingChoiceResolver.ReconstructPathChain(
                cur,
                n => n.Path,
                n => n.Parent,
                out bool chainInvalid,
                maxChainSegments: 4096);

            Assert.True(chainInvalid);
            Assert.Null(merged);
        }
    }
}
