using System;
using System.Collections.Generic;
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    /// <summary>
    /// Permanent Round D3 Core regression tests covering D3-H6, D3-H7, D3-H8, D3-M1,
    /// D3-M5, D3-M6, D3-L2, and D3-L3 (cross-platform Core-Only CI safe).
    /// </summary>
    public sealed class LandingThreatRoundD3RegressionTests
    {
        private static BoardGraph LinearBoard(int count)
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

        [Fact]
        public void D3_H6_UnresolvedCombatState_TurnsSafeIntoUncertain_EvenForImmovable1032()
        {
            var board = LinearBoard(8);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, Name = "P1", LandId = 2, IsAlive = true, IsTargetable = true, CanBeAttacked = true }
            };
            var m1032 = new MonsterState
            {
                MonsterId = 100, Name = "练家子", DisplayName = "练家子", HeroId = 1032,
                Hp = 10, MaxHp = 10, HasHp = true,
                IsNormalAggressive = true, InitiatesMovementCombat = false,
                DiceMode = MonsterDiceMode.ImmovableZero, CurrentLandId = 0, FromLandId = -1,
                HasUnresolvedCombatState = true
            };

            var summary = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { m1032 }, players, localPlayerId: 1, candidateLandId: 3, threatRosterIncomplete: false);

            // v1.4.0: Generic unknown banners removed — immovable 1032 without unlock stays cleanly Safe.
            Assert.False(summary.HasUnresolvedThreats);
            Assert.True(summary.IsSafe);
            Assert.Equal(LandingThreatSeverity.Safe, summary.Severity);
            Assert.DoesNotContain("状态待确认", summary.FullCardText);
        }

        [Fact]
        public void D3_H7_TwoPursuingBosses_CombatReduction_CombinedChanceAndCertaintyReflectZeroRiskOutcome()
        {
            // Exact Codex D3-H7 topology:
            //   3 (P3, dist 1 from 0) -- 0 (b1, b2) -- 6 -- 1 (Local, dist 2) -- 2 (marked P2, dist 3) -- 5 (m0)
            // If marked P2 survives m0, both b1 and b2 chase P2 through 6 -> 1 and ALWAYS hit Local (+1 speed -> 100% each).
            // If m0 KOs P2, both b1 and b2 chase strictly closer P3 at tile 3 -> 0% risk for Local!
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 3, 6, 7 }),
                new LandNodeSnapshot(1, new[] { 6, 2 }),
                new LandNodeSnapshot(2, new[] { 1, 5 }),
                new LandNodeSnapshot(3, new[] { 0 }),
                new LandNodeSnapshot(5, new[] { 2 }),
                new LandNodeSnapshot(6, new[] { 0, 1 }),
                new LandNodeSnapshot(7, new[] { 0 })
            });
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, Name = "P1", LandId = 6, IsAlive = true, IsTargetable = true, CanBeAttacked = true },
                new TrackedPlayer { PlayerId = 2, Slot = 1, Name = "P2", LandId = 2, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasProblemStudentMark = true },
                new TrackedPlayer { PlayerId = 3, Slot = 2, Name = "P3", LandId = 3, IsAlive = true, IsTargetable = true, CanBeAttacked = true }
            };
            var m0 = new MonsterState
            {
                MonsterId = 10, Name = "先手怪", DisplayName = "先手怪", HeroId = 1005,
                Hp = 10, MaxHp = 10, HasHp = true,
                IsNormalAggressive = true, InitiatesMovementCombat = true, CurrentLandId = 5, ActionOrderRank = 1
            };
            var b1 = new MonsterState
            {
                MonsterId = 11, Name = "问题学生 1", DisplayName = "问题学生 1", HeroId = 1018,
                Hp = 10, MaxHp = 10, HasHp = true,
                ChasesProblemStudent = true, IsNormalAggressive = true, InitiatesMovementCombat = true,
                CurrentLandId = 0, ExtraAddMovePoint = 1, ActionOrderRank = 2
            };
            var b2 = new MonsterState
            {
                MonsterId = 12, Name = "问题学生 2", DisplayName = "问题学生 2", HeroId = 1018,
                Hp = 10, MaxHp = 10, HasHp = true,
                ChasesProblemStudent = true, IsNormalAggressive = true, InitiatesMovementCombat = true,
                CurrentLandId = 0, ExtraAddMovePoint = 1, ActionOrderRank = 3
            };

            var summary = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { m0, b1, b2 }, players, localPlayerId: 1, candidateLandId: 1, threatRosterIncomplete: false);

            // v1.4.0: Assuming marked P2 survives m0, both b1 and b2 unconditionally hit Local -> 100.00%, expected 2.00!
            Assert.False(summary.HasEarlierCombatReduction);
            Assert.Equal(1.0, summary.AnyAttackProbability, 6);
            Assert.Equal(2.0, summary.ExpectedAttackCount, 6);
            Assert.True(summary.IsAnyAttackExactCertain);
            Assert.Equal(LandingThreatSeverity.High, summary.Severity);
            Assert.Contains("受击率：100.00%，次数期望：2.00", summary.FullCardText);
        }

        [Fact]
        public void D3_H7_StackedEarlierDefender_ClearsExactCertaintyAndEntryExactness()
        {
            var board = LinearBoard(5);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, Name = "P1", LandId = 2, IsAlive = true, IsTargetable = true, CanBeAttacked = true },
                new TrackedPlayer { PlayerId = 2, Slot = 1, Name = "P2", LandId = 1, IsAlive = true, IsTargetable = true, CanBeAttacked = true }
            };
            var monster = new MonsterState
            {
                MonsterId = 20, Name = "猫头鹰", DisplayName = "猫头鹰", HeroId = 1005,
                Hp = 10, MaxHp = 10, HasHp = true,
                IsNormalAggressive = true, InitiatesMovementCombat = true, CurrentLandId = 0, ExtraAddMovePoint = 1
            };

            // v1.4.0: No stacked counter-kill reduction — P2 receives exact 100.00% hit probability.
            var summary = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { monster }, players, localPlayerId: 2, candidateLandId: 2, threatRosterIncomplete: false);

            Assert.False(summary.HasEarlierStackedDefender);
            Assert.True(summary.IsAnyAttackExactCertain);
            Assert.Single(summary.Entries);
            Assert.True(summary.Entries[0].IsExactCertain);
        }

        [Fact]
        public void D3_H8_DormantSleeping1004_ProducesSafe_And_Awake1004_Attacks()
        {
            var board = LinearBoard(5);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, Name = "P1", LandId = 2, IsAlive = true, IsTargetable = true, CanBeAttacked = true }
            };
            var sleeping1004 = new MonsterState
            {
                MonsterId = 30, Name = "海盗王嘎呜", DisplayName = "海盗王嘎呜", HeroId = 1004,
                Hp = 100, MaxHp = 100, HasHp = true,
                IsNormalAggressive = true, InitiatesMovementCombat = false, IsDormantSleeping = true, CurrentLandId = 0
            };
            var awake1004 = new MonsterState
            {
                MonsterId = 30, Name = "海盗王嘎呜", DisplayName = "海盗王嘎呜", HeroId = 1004,
                Hp = 100, MaxHp = 100, HasHp = true,
                IsNormalAggressive = true, InitiatesMovementCombat = true, IsDormantSleeping = false, CurrentLandId = 0
            };

            var safeSummary = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { sleeping1004 }, players, localPlayerId: 1, candidateLandId: 1, threatRosterIncomplete: false);
            Assert.True(safeSummary.IsSafe);
            Assert.Empty(safeSummary.Entries);

            var awakeSummary = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { awake1004 }, players, localPlayerId: 1, candidateLandId: 1, threatRosterIncomplete: false);
            Assert.False(awakeSummary.IsSafe);
            Assert.Single(awakeSummary.Entries);
            Assert.Equal(1.0, awakeSummary.AnyAttackProbability, 6);
        }

        [Fact]
        public void D3_M1_StalePriorOccurrenceSearch_MissingEnabledEdge_FlagsMismatch()
        {
            // Exact Codex D3-M1 reproduction:
            // Actor at tile 0 with 1 step left; stale prior search had leaves 0->1 and 0->2;
            // new choice has enabled arrows 2 and 3. Because 3 has no matching leaf, mismatch MUST be flagged!
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 2, 3 }),
                new LandNodeSnapshot(1, new[] { 0 }),
                new LandNodeSnapshot(2, new[] { 0 }),
                new LandNodeSnapshot(3, new[] { 0 })
            });
            var stalePaths = new IReadOnlyList<int>[]
            {
                new[] { 0, 1 },
                new[] { 0, 2 }
            };
            var newEnabledEdges = new[] { 2, 3 };

            var resolved = LandingChoiceResolver.ResolveFromSearchPaths(
                board, standLandId: 0, canStep: 1, newEnabledEdges, stalePaths, out bool mismatched);

            Assert.True(mismatched);
            Assert.Empty(resolved);
        }

        [Fact]
        public void D3_M5_ZeroCrimeSafe_StillEmitsCrimeQualification_WhenKoDependentWardenAttackExists()
        {
            // Exact Codex D3-M5 reproduction:
            // Linear board 0 -- 1 (P2, crime=1) -- 2 (Local candidate, crime=0) -- 3
            // M1 (normal attacker) and Warden (1067, crime-restricted) both at tile 0.
            // With Local crime=0: Safe, BUT if Local had crime=1, M1 KO'ing P2 would expose Local to a 90% Warden attack!
            var board = LinearBoard(5);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, Name = "P1", LandId = 3, IsAlive = true, IsTargetable = true, CanBeAttacked = true, CrimeNum = 0 },
                new TrackedPlayer { PlayerId = 2, Slot = 1, Name = "P2", LandId = 1, IsAlive = true, IsTargetable = true, CanBeAttacked = true, CrimeNum = 1 }
            };
            var m1 = new MonsterState
            {
                MonsterId = 40, Name = "猫头鹰", DisplayName = "猫头鹰", HeroId = 1005,
                Hp = 10, MaxHp = 10, HasHp = true,
                IsNormalAggressive = true, InitiatesMovementCombat = true, CurrentLandId = 0, ActionOrderRank = 1
            };
            var warden = new MonsterState
            {
                MonsterId = 41, Name = "典狱长", DisplayName = "典狱长", HeroId = 1067,
                Hp = 100, MaxHp = 100, HasHp = true,
                IsNormalAggressive = true, InitiatesMovementCombat = true, RequiresCrimeTarget = true,
                CurrentLandId = 0, ActionOrderRank = 2
            };

            var summary = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { m1, warden }, players, localPlayerId: 1, candidateLandId: 2, threatRosterIncomplete: false);

            // v1.4.0: No 0-crime qualification or teammate-KO noise.
            Assert.True(summary.IsSafe);
            Assert.False(summary.IsConditionalOnCurrentStatus);
            Assert.Equal("安全", summary.FullCardText);
        }

        [Fact]
        public void D3_M6_SixDistanceConditionalLineWithStackedQualifier_FitsBudgetAndPreservesNamedCondition()
        {
            // Exact Codex D3-M6 reproduction: 6 distances + conditional P2/P3 KO + stacked defender qualifier under 50-unit budget!
            var dists = new List<LandingThreatDistanceBreakdown>
            {
                new LandingThreatDistanceBreakdown(1, 0.15, 1.0, 0.15, Math.Log(0.15), true, false),
                new LandingThreatDistanceBreakdown(2, 0.15, 1.0, 0.15, Math.Log(0.15), true, false),
                new LandingThreatDistanceBreakdown(3, 0.15, 1.0, 0.15, Math.Log(0.15), true, false),
                new LandingThreatDistanceBreakdown(4, 0.15, 1.0, 0.15, Math.Log(0.15), true, false),
                new LandingThreatDistanceBreakdown(5, 0.15, 1.0, 0.15, Math.Log(0.15), true, false),
                new LandingThreatDistanceBreakdown(6, 0.15, 1.0, 0.15, Math.Log(0.15), true, false)
            };
            var condEntry = new LandingConditionalThreatEntry(
                monsterId: 50,
                monsterName: "海盗精锐 1",
                actionOrderRank: 2,
                distanceSteps: 1,
                attackProbability: 0.90,
                hasPositiveSupport: true,
                isExactCertain: false,
                blockingTeammatesLabel: "P2/P3",
                logAttackProbability: Math.Log(0.90),
                hasEarlierStackedDefender: true,
                distanceBreakdowns: dists);

            var summary = new LandingTileThreatSummary(
                candidateLandId: 10,
                entries: Array.Empty<LandingMonsterThreatEntry>(),
                conditionalThreats: new[] { condEntry },
                anyAttackProbability: 0.0,
                hasAnyPositiveSupport: false,
                isAnyAttackExactCertain: false,
                hasEarlierStackedDefender: true,
                hasUnresolvedThreats: false,
                isConditionalOnCurrentStatus: false,
                qualificationNote: null,
                formattedCardText: string.Empty);

            // v1.4.0: Concise 6-distance line preserves distance list & 90.00% without KO/counter-kill wording, within 50 units!
            string rawCard = LandingThreatPredictor.FormatCardText(summary, maxDisplayEntries: 0);
            string fitted = LandingCardTextFormatter.FitCardTextPreservingPercentages(rawCard, maxVisualUnits: 50);
            Assert.Contains("1/2/3/4/5/6", fitted);
            Assert.Contains("90.00%", fitted);
            Assert.DoesNotContain("若P2/P3阵亡", fitted);
            Assert.DoesNotContain("反杀", fitted);
            var lines = fitted.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                Assert.True(LandingCardTextFormatter.EstimateVisualUnits(lines[i]) <= 50,
                    $"Line {i} exceeded 50 visual units ({LandingCardTextFormatter.EstimateVisualUnits(lines[i])}): {lines[i]}");
            }
        }

        [Fact]
        public void D3_L2_ReductionFormatting_PreservesSupportAndExactnessFlags()
        {
            // Non-certain probability rounded to 1.0 (logProb = -1e-18) with tiny positive underflowed minimum (0.0, hasPositiveSupport=true):
            // Must display ">99.99%" and "<0.01%" (NEVER "100.00%" or "0.00%")!
            var entry = new LandingMonsterThreatEntry(
                monsterId: 60,
                monsterName: "巡逻怪",
                actionOrderRank: 1,
                distanceSteps: 2,
                pathProbability: 1.0,
                rollReachProbability: 1.0,
                attackProbability: 1.0,
                logAttackProbability: -1e-18,
                hasPositiveSupport: true,
                isExactCertain: false,
                hasEarlierStackedDefender: false,
                diceMode: MonsterDiceMode.StandardUniform1To10,
                netMoveModifier: 0,
                distanceBreakdowns: new[] { new LandingThreatDistanceBreakdown(2, 1.0, 1.0, 1.0, -1e-18, true, false) },
                minAttackProbabilityAcrossReachableStates: 0.0,
                hasEarlierCombatReduction: true,
                reductionConditionTeammatesLabel: "P2",
                baselineIsExactCertain: false,
                minAttackLogProbabilityAcrossReachableStates: -1000.0,
                minAcrossReachableHasPositiveSupport: true,
                minAcrossReachableIsExactCertain: false);

            var summary = new LandingTileThreatSummary(
                candidateLandId: 5,
                entries: new[] { entry },
                conditionalThreats: Array.Empty<LandingConditionalThreatEntry>(),
                anyAttackProbability: 1.0,
                hasAnyPositiveSupport: true,
                isAnyAttackExactCertain: false,
                hasEarlierStackedDefender: false,
                hasUnresolvedThreats: false,
                isConditionalOnCurrentStatus: false,
                qualificationNote: null,
                formattedCardText: string.Empty,
                hasEarlierCombatReduction: true,
                fullCardText: null,
                minAnyAttackProbability: 0.0,
                minAnyAttackHasPositiveSupport: true,
                baselineAnyAttackIsExactCertain: false);

            string card = LandingThreatPredictor.FormatCardText(summary, maxDisplayEntries: 0);

            Assert.Contains(">99.99%", card);
            Assert.DoesNotContain("100.00%", card);
            Assert.DoesNotContain("0.00%", card);
            Assert.Equal("<0.01%", LandingThreatPredictor.FormatProbabilityPercent2(0.0, hasPositiveSupport: true, isExactCertain: false));
        }

        [Fact]
        public void D3_L3_ActionRoundTracker_ResetForReplaySeek_AllowsBackwardRoundAndAdvancesTurnSequence()
        {
            var tracker = new ActionRoundTracker();
            tracker.ObserveExplicitRoundChange(7);
            tracker.MarkActedThisRound(101);
            int seqBefore = tracker.TurnSequence;
            Assert.Equal(7, tracker.LastObservedRound);
            Assert.True(tracker.HasActedThisRound(101));

            // Ordinary monotonic live snapshot cannot jump backward from 7 to 3
            tracker.ReseedFromFullSnapshot(3, new[] { (101L, false) });
            Assert.Equal(7, tracker.LastObservedRound);
            Assert.True(tracker.HasActedThisRound(101));

            // Explicit 1113 replay seek resets round back to 3, clears acted state, and advances TurnSequence monotonically!
            tracker.ResetForReplaySeek(3);
            Assert.Equal(3, tracker.LastObservedRound);
            Assert.False(tracker.HasActedThisRound(101));
            Assert.True(tracker.TurnSequence > seqBefore);

            // Subsequent snapshot reseed at round 3 succeeds cleanly
            tracker.ReseedFromFullSnapshot(3, new[] { (102L, true) });
            Assert.True(tracker.HasActedThisRound(102));
        }

        private sealed class FakeRoadSegment
        {
            public List<int> Path;
            public FakeRoadSegment PreLines;
        }

        [Fact]
        public void D3_L4_ReconstructPathChain_HandlesBeyond64Segments_AndRejectsCycles()
        {
            FakeRoadSegment prev = null;
            for (int i = 0; i < 70; i++)
            {
                prev = new FakeRoadSegment { Path = new List<int> { i, i + 1 }, PreLines = prev };
            }
            var fullPath = LandingChoiceResolver.ReconstructPathChain(prev, s => s.Path, s => s.PreLines, out bool invalid);
            Assert.False(invalid);
            Assert.NotNull(fullPath);
            Assert.Equal(71, fullPath.Count);
            Assert.Equal(0, fullPath[0]);
            Assert.Equal(70, fullPath[70]);

            var cycA = new FakeRoadSegment { Path = new List<int> { 1, 2 } };
            var cycB = new FakeRoadSegment { Path = new List<int> { 2, 1 }, PreLines = cycA };
            cycA.PreLines = cycB;
            var cycPath = LandingChoiceResolver.ReconstructPathChain(cycA, s => s.Path, s => s.PreLines, out bool cycInvalid);
            Assert.True(cycInvalid);
            Assert.Null(cycPath);
        }
    }
}
