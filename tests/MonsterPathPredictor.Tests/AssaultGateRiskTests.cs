using System;
using System.Collections.Generic;
using System.Reflection;
using MonsterPathPredictor.Core;
using Xunit;
#if HAS_GAME_REFS
using System.Reflection.Emit;
using MonsterPathPredictor.Runtime;
using UI;
#endif

namespace MonsterPathPredictor.Tests
{
    public class AssaultGateRiskTests
    {
        private static BoardGraph BuildLineBoard(int count)
        {
            var nodes = new LandNodeSnapshot[count];
            for (int i = 0; i < count; i++)
            {
                int id = i + 1;
                var neighbors = new List<int>(2);
                if (id < count) neighbors.Add(id + 1);
                if (id > 1) neighbors.Add(id - 1);
                nodes[i] = new LandNodeSnapshot(id, neighbors.ToArray());
            }
            return new BoardGraph(nodes);
        }

        [Theory]
        [InlineData(LandingThreatSeverity.High, "▲高危")]
        [InlineData(LandingThreatSeverity.Medium, "◆中危")]
        [InlineData(LandingThreatSeverity.Low, "●低危")]
        [InlineData(LandingThreatSeverity.Safe, "○安全")]
        [InlineData(LandingThreatSeverity.Uncertain, "◇待定")]
        public void FormatBadgeLabel_And_BuildBadgeVisual_MatchOverlayTokens(LandingThreatSeverity severity, string expected)
        {
            Assert.Equal(expected, AssaultGateRiskPlanner.FormatBadgeLabel(severity));
            var visual = AssaultGateRiskPlanner.BuildBadgeVisual(severity);
            var expectedColor = OverlayTokens.SeverityColor(severity, lightSurface: false);
            Assert.Equal(severity, visual.Severity);
            Assert.Equal(expected, visual.Label);
            Assert.Equal(expectedColor.R, visual.TextColor.R);
            Assert.Equal(expectedColor.G, visual.TextColor.G);
            Assert.Equal(expectedColor.B, visual.TextColor.B);
            Assert.Equal(1.0f, visual.TextColor.A);
            Assert.True(visual.FillColor.A >= 0.94f);
            Assert.True(visual.BorderColor.A >= 0.85f);
            Assert.Equal(0.0f, visual.OutlineColor.A);
        }

        [Fact]
        public void ResolveMonsterLandIds_DeduplicatesSortsAndOmitsDeadUnknownOrOffBoard()
        {
            var board = BuildLineBoard(12);
            var logical = new List<MonsterState>
            {
                new MonsterState { MonsterId = 101, CurrentLandId = 9, HasActedThisRound = true, HasHp = true, Hp = 5 },
                new MonsterState { MonsterId = 102, CurrentLandId = 3, HasActedThisRound = false, HasHp = true, Hp = 8 },
                new MonsterState { MonsterId = 103, CurrentLandId = 9, HasActedThisRound = false, HasHp = true, Hp = 4 },
                new MonsterState { MonsterId = 104, CurrentLandId = 5, HasHp = true, Hp = 0 },
                new MonsterState { MonsterId = 105, CurrentLandId = -1, HasHp = true, Hp = 6 },
                new MonsterState { MonsterId = 106, CurrentLandId = 999, HasHp = true, Hp = 6 }
            };
            var displayed = new long[] { 101, 102, 103, 104, 105, 106, 777, 0, -5, 101 };
            var map = new Dictionary<long, int>();
            var uniqueLands = new List<int>();

            AssaultGateRiskPlanner.ResolveMonsterLandIds(board, logical, displayed, map, uniqueLands);

            Assert.Equal(3, map.Count);
            Assert.Equal(9, map[101]);
            Assert.Equal(3, map[102]);
            Assert.Equal(9, map[103]);
            Assert.False(map.ContainsKey(104));
            Assert.False(map.ContainsKey(105));
            Assert.False(map.ContainsKey(106));
            Assert.False(map.ContainsKey(777));
            Assert.Equal(new[] { 3, 9 }, uniqueLands);
        }

        [Fact]
        public void EvaluateMonsters_ClassifiesHighMediumLowAndSafeAcrossBoard()
        {
            var board = BuildLineBoard(25);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer
                {
                    PlayerId = 1,
                    Slot = 0,
                    LandId = 25,
                    IsAlive = true,
                    IsTargetable = true,
                    CanBeAttacked = true,
                    HasHp = true,
                    Hp = 10,
                    MaxHp = 10
                }
            };
            var monsters = new List<MonsterState>
            {
                // Unacted standard 1..10 attacker at tile 1 moving toward increasing node IDs
                new MonsterState
                {
                    MonsterId = 200,
                    HeroId = 1002,
                    CurrentLandId = 1,
                    TurnStartLandId = 1,
                    FromLandId = -1,
                    FrontNodeIds = new[] { 2 },
                    HasActedThisRound = false,
                    IsNormalAggressive = true,
                    InitiatesMovementCombat = true,
                    HasHp = true,
                    Hp = 10,
                    MaxHp = 10
                },
                // Already-acted targets placed along the path
                new MonsterState { MonsterId = 201, HeroId = 1002, CurrentLandId = 2, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 },  // 10/10 = 100% -> High
                new MonsterState { MonsterId = 202, HeroId = 1002, CurrentLandId = 5, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 },  // 7/10 = 70% -> Medium
                new MonsterState { MonsterId = 203, HeroId = 1002, CurrentLandId = 9, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 },  // 3/10 = 30% -> Low
                new MonsterState { MonsterId = 204, HeroId = 1002, CurrentLandId = 18, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 }  // 0/10 = 0% -> Safe
            };

            var results = AssaultGateRiskPlanner.EvaluateMonsters(
                board, monsters, players, localPlayerId: 1,
                displayedMonsterIds: new long[] { 201, 202, 203, 204 });

            Assert.Equal(LandingThreatSeverity.High, results[201].Severity);
            Assert.Equal(LandingThreatSeverity.Medium, results[202].Severity);
            Assert.Equal(LandingThreatSeverity.Low, results[203].Severity);
            Assert.Equal(LandingThreatSeverity.Safe, results[204].Severity);
        }

        [Fact]
        public void EvaluateMonsters_SuppressesPortalLandingEffects_MatchingRealReplays()
        {
            var board = BuildLineBoard(25);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 25, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10 }
            };
            var monsters = new List<MonsterState>
            {
                new MonsterState { MonsterId = 300, HeroId = 1002, CurrentLandId = 1, TurnStartLandId = 1, FromLandId = -1, FrontNodeIds = new[] { 2 }, HasActedThisRound = false, IsNormalAggressive = true, InitiatesMovementCombat = true, HasHp = true, Hp = 10, MaxHp = 10 },
                new MonsterState { MonsterId = 301, HeroId = 1002, CurrentLandId = 20, HasActedThisRound = true, HasHp = true, Hp = 5, MaxHp = 5 }
            };
            // Tile 20 is a safe Portal, while the only other Portal (tile 2) is guaranteed 100% High risk.
            var landTypes = new Dictionary<int, int>
            {
                [2] = LandingEvaluationContext.LandTypePortal,
                [20] = LandingEvaluationContext.LandTypePortal
            };

            var normalCtx = new LandingEvaluationContext { TileLandTypes = landTypes, SuppressLandingTileEffects = false };
            var normalSummary = LandingThreatPredictor.EvaluateCandidate(board, monsters, players, 1, 20, context: normalCtx);
            Assert.Equal(LandingThreatSeverity.High, normalSummary.Severity);

            var pursuitResults = AssaultGateRiskPlanner.EvaluateMonsters(
                board, monsters, players, localPlayerId: 1,
                displayedMonsterIds: new long[] { 301 },
                tileLandTypes: landTypes);
            Assert.True(pursuitResults.TryGetValue(301, out var pursuitSummary));
            Assert.Equal(LandingThreatSeverity.Safe, pursuitSummary.Severity);
        }

        [Fact]
        public void EvaluateMonsters_PreservesDirectDamageSeverity_WithoutNumbersInBadgeLabel()
        {
            var board = BuildLineBoard(25);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 1, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10, HasCompleteBuffInventory = true }
            };
            // Unacted Collector Bear (1073) alone at tile 10 facing 11 (cannot bounce back within 1..10): 2 direct dmg at dist 0 -> Medium.
            var bear = new MonsterState
            {
                MonsterId = 401,
                HeroId = MonsterDiceModel.HeroIdCollectorBear_1073,
                CurrentLandId = 10,
                TurnStartLandId = 10,
                FromLandId = 9,
                FrontNodeIds = new[] { 11 },
                HasActedThisRound = false,
                IsNormalAggressive = true,
                InitiatesMovementCombat = true,
                ActiveSkillCooldownKnown = true,
                ActiveSkillCooldownRemaining = 0,
                HasCompleteBuffInventory = true,
                HasHp = true,
                Hp = 14,
                MaxHp = 14
            };
            var results = AssaultGateRiskPlanner.EvaluateMonsters(
                board, new[] { bear }, players, localPlayerId: 1,
                displayedMonsterIds: new long[] { 401 },
                difficulty: 0);

            Assert.True(results.TryGetValue(401, out var summary));
            Assert.Equal(LandingThreatSeverity.Medium, summary.Severity);
            string label = AssaultGateRiskPlanner.FormatBadgeLabel(summary.Severity);
            Assert.Equal("◆中危", label);
            Assert.DoesNotContain("伤", label);
        }

        [Fact]
        public void EvaluateMonsters_StackedMonstersShareSummary_AndIneligiblePlayerReturnsEmpty()
        {
            var board = BuildLineBoard(25);
            var monsters = new List<MonsterState>
            {
                new MonsterState { MonsterId = 500, HeroId = 1002, CurrentLandId = 1, TurnStartLandId = 1, FromLandId = -1, FrontNodeIds = new[] { 2 }, HasActedThisRound = false, IsNormalAggressive = true, InitiatesMovementCombat = true, HasHp = true, Hp = 10, MaxHp = 10 },
                new MonsterState { MonsterId = 501, HeroId = 1002, CurrentLandId = 2, HasActedThisRound = true, HasHp = true, Hp = 5, MaxHp = 5 },
                new MonsterState { MonsterId = 502, HeroId = 1002, CurrentLandId = 2, HasActedThisRound = true, HasHp = true, Hp = 7, MaxHp = 7 }
            };
            var living = new[]
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 10, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10 }
            };
            var ok = AssaultGateRiskPlanner.EvaluateMonsters(board, monsters, living, 1, new long[] { 501, 502 });
            Assert.Equal(LandingThreatSeverity.High, ok[501].Severity);
            Assert.Equal(LandingThreatSeverity.High, ok[502].Severity);

            var dead = new[]
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 10, IsAlive = false, HasHp = true, Hp = 0, MaxHp = 10 }
            };
            var empty = AssaultGateRiskPlanner.EvaluateMonsters(board, monsters, dead, 1, new long[] { 501, 502 });
            Assert.Empty(empty);
        }

        [Fact]
        public void ShouldSuppressPursuitPrompt_UsesClosureIdentityWhenAvailable_AndFallsBackToSn()
        {
            var closureA = new object();
            var closureB = new object();
            // Same SN with a fresh closure (genuine reopen) MUST NOT be suppressed (Astra R1 M1)
            Assert.False(AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(42, 42, closureB, closureA));
            // Same closure instance (stale lingering callback) IS suppressed regardless of SN
            Assert.True(AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(42, 42, closureA, closureA));
            Assert.True(AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(0, 0, closureA, closureA));
            Assert.False(AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(43, 42, closureB, closureA));
            Assert.False(AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(0, 0, closureB, closureA));
            Assert.False(AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(0, 42, closureB, closureA));
            // When closure identity is unavailable, fall back to positive action SN
            Assert.True(AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(42, 42, null, closureA));
            Assert.True(AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(42, 42, closureB, null));
            Assert.True(AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(42, 42, null, null));
            Assert.False(AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(43, 42, null, null));
            Assert.False(AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(0, 0, null, null));
        }

        [Fact]
        public void EvaluateMonsters_IncompleteRoster_DowngradesSafeToUncertain_PreservesHigh()
        {
            var board = BuildLineBoard(25);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 25, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10 }
            };
            var actedTarget = new MonsterState { MonsterId = 201, HeroId = 1002, CurrentLandId = 2, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 };
            var adjacentAttacker = new MonsterState { MonsterId = 200, HeroId = 1002, CurrentLandId = 1, TurnStartLandId = 1, FromLandId = -1, FrontNodeIds = new[] { 2 }, HasActedThisRound = false, IsNormalAggressive = true, InitiatesMovementCombat = true, HasHp = true, Hp = 10, MaxHp = 10 };

            // Listed attacker (200) missing from snapshot -> acted target (201) MUST downgrade from Safe to Uncertain (Astra R1 H1)
            var missingRes = AssaultGateRiskPlanner.EvaluateMonsters(
                board, new[] { actedTarget }, players, localPlayerId: 1,
                displayedMonsterIds: new long[] { 201, 200 });
            Assert.True(missingRes.TryGetValue(201, out var uncertainSummary));
            Assert.Equal(LandingThreatSeverity.Uncertain, uncertainSummary.Severity);
            Assert.True(uncertainSummary.HasUnresolvedThreats);
            Assert.False(uncertainSummary.IsSafe);
            Assert.False(missingRes.ContainsKey(200));

            // Tracker-flagged threatRosterIncomplete=true also downgrades Safe -> Uncertain
            var flaggedRes = AssaultGateRiskPlanner.EvaluateMonsters(
                board, new[] { actedTarget }, players, localPlayerId: 1,
                displayedMonsterIds: new long[] { 201 },
                difficulty: -1, mapId: -1, tileStops: null, tileLandTypes: null, tileBrewHealTotals: null,
                threatRosterIncomplete: true);
            Assert.Equal(LandingThreatSeverity.Uncertain, flaggedRes[201].Severity);

            // Restoring the attacker yields High (even when threatRosterIncomplete=true)
            var restoredRes = AssaultGateRiskPlanner.EvaluateMonsters(
                board, new[] { adjacentAttacker, actedTarget }, players, localPlayerId: 1,
                displayedMonsterIds: new long[] { 201, 200 },
                difficulty: -1, mapId: -1, tileStops: null, tileLandTypes: null, tileBrewHealTotals: null,
                threatRosterIncomplete: true);
            Assert.Equal(LandingThreatSeverity.High, restoredRes[201].Severity);
            Assert.Equal(LandingThreatSeverity.High, AssaultGateRiskPlanner.ResolveDisplayedSeverity(restoredRes[201], threatRosterIncomplete: true));
        }

        [Fact]
        public void ResolveAndEvaluate_ConflictingDuplicateMonsterIds_RejectedAndFlaggedAmbiguous()
        {
            var board = BuildLineBoard(12);
            var players = new[]
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 12, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10 }
            };
            var conflictA = new MonsterState { MonsterId = 202, HeroId = 1002, CurrentLandId = 1, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 };
            var conflictB = new MonsterState { MonsterId = 202, HeroId = 1002, CurrentLandId = 3, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 };
            var clean = new MonsterState { MonsterId = 203, HeroId = 1002, CurrentLandId = 8, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 };

            var map = new Dictionary<long, int>();
            var unique = new List<int>();
            AssaultGateRiskPlanner.ResolveMonsterLandIds(
                board, new[] { conflictA, conflictB, clean }, new long[] { 202, 203 }, map, unique, out bool ambiguous);
            Assert.True(ambiguous);
            Assert.False(map.ContainsKey(202));
            Assert.Equal(8, map[203]);

            // Public planner must NOT return false Safe for 202, and must downgrade 203 to Uncertain (Astra R1 L1)
            var eval = AssaultGateRiskPlanner.EvaluateMonsters(
                board, new[] { conflictA, conflictB, clean }, players, 1, new long[] { 202, 203 });
            Assert.False(eval.ContainsKey(202));
            Assert.Equal(LandingThreatSeverity.Uncertain, eval[203].Severity);

            // Identical duplicate records are allowed cleanly without ambiguity
            var dupOk = new MonsterState { MonsterId = 203, HeroId = 1002, CurrentLandId = 8, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 };
            AssaultGateRiskPlanner.ResolveMonsterLandIds(
                board, new[] { clean, dupOk }, new long[] { 203 }, map, unique, out bool dupAmbiguous);
            Assert.False(dupAmbiguous);
            Assert.Equal(8, map[203]);
        }

        [Fact]
        public void BuildBadgeVisual_ReturnsCachedInstancesWithZeroHeapAllocations()
        {
            _ = AssaultGateRiskPlanner.BuildBadgeVisual(LandingThreatSeverity.High);
            var a = AssaultGateRiskPlanner.BuildBadgeVisual(LandingThreatSeverity.High);
            var b = AssaultGateRiskPlanner.BuildBadgeVisual(LandingThreatSeverity.High);
            Assert.Same(a.Label, b.Label);
            Assert.Same(AssaultGateRiskPlanner.FormatBadgeLabel(LandingThreatSeverity.Safe),
                        AssaultGateRiskPlanner.FormatBadgeLabel(LandingThreatSeverity.Safe));
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                var v = AssaultGateRiskPlanner.BuildBadgeVisual((LandingThreatSeverity)(i % 5));
                if (v.Label.Length == 0) throw new InvalidOperationException();
            }
            long after = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal(0L, after - before);
        }

        [Fact]
        public void TryComputeBadgePillSize_RejectsCardsTooNarrowForMeasuredText()
        {
            // Astra R1 L5: 32x24 card with 33x14 measured text MUST return false rather than clipping inside 24x16
            Assert.False(AssaultGateRiskPlanner.TryComputeBadgePillSize(11, 33f, 14f, 32f, 24f, out _, out _));
            Assert.False(AssaultGateRiskPlanner.TryComputeBadgePillSize(11, 20f, 22f, 60f, 24f, out _, out _));
            // Compact 2-char text fitting inside a small card succeeds with pill >= measured + minimal padding
            Assert.True(AssaultGateRiskPlanner.TryComputeBadgePillSize(11, 22f, 14f, 40f, 24f, out float pw, out float ph));
            Assert.True(pw >= 26f && pw <= 40f);
            Assert.True(ph >= 16f && ph <= 24f);
        }

        [Fact]
        public void ComputeBadgeRect_PrefersTopRight_AvoidsObstacles_AndClampsSafely()
        {
            var icon = new AssaultGateRect(12f, 12f, 176f, 176f);
            var clearRect = AssaultGateRiskPlanner.ComputeBadgeRect(200f, 280f, 58f, 24f, icon, Array.Empty<AssaultGateRect>());
            Assert.True(clearRect.X > 120f && clearRect.Y <= 10f);

            // Top-right occupied by counter badge -> shifts to top-left with 0 overlap
            var counter = new AssaultGateRect(154f, 8f, 38f, 32f);
            var leftRect = AssaultGateRiskPlanner.ComputeBadgeRect(200f, 280f, 58f, 24f, icon, new[] { counter });
            Assert.Equal(0f, leftRect.IntersectionArea(counter));
            Assert.True(leftRect.X <= 10f && leftRect.Y <= 10f);

            // Both top corners occupied -> lands inside lower portrait corner with 0 overlap
            var topLeft = new AssaultGateRect(6f, 6f, 44f, 32f);
            var bottomName = new AssaultGateRect(10f, 196f, 180f, 28f);
            var obs = new[] { counter, topLeft, bottomName };
            var portraitRect = AssaultGateRiskPlanner.ComputeBadgeRect(200f, 280f, 58f, 24f, icon, obs);
            foreach (var o in obs) Assert.Equal(0f, portraitRect.IntersectionArea(o));
            Assert.True(portraitRect.X >= 0f && portraitRect.Right <= 200f);
            Assert.True(portraitRect.Y >= 0f && portraitRect.Bottom <= 280f);

            // Tiny & NaN card dimensions remain safe and finite
            var tiny = AssaultGateRiskPlanner.ComputeBadgeRect(40f, 20f, 60f, 26f, default, obs);
            Assert.True(tiny.X >= 0f && tiny.Y >= 0f && tiny.Width <= 40f && tiny.Height <= 20f);
            var nanRect = AssaultGateRiskPlanner.ComputeBadgeRect(float.NaN, 100f, 50f, 22f, default, obs);
            Assert.Equal(0f, nanRect.X);
            Assert.Equal(0f, nanRect.Y);
        }

        [Fact]
        public void ComputeBadgeFontSize_And_PillSize_ClampWithinBounds()
        {
            Assert.Equal(11, AssaultGateRiskPlanner.ComputeBadgeFontSize(60f, 40f, 10f));
            Assert.Equal(18, AssaultGateRiskPlanner.ComputeBadgeFontSize(400f, 500f, 36f));
            AssaultGateRiskPlanner.ComputeBadgePillSize(14, 42f, 18f, 200f, 280f, out float pw, out float ph);
            Assert.InRange(pw, 46f, 192f);
            Assert.InRange(ph, 20f, 272f);
        }

        [Fact]
        public void EvaluateMonsters_UnresolvedCombatStateOrBuffs_DowngradesSafeToUncertain()
        {
            var board = BuildLineBoard(12);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, LandId = 6, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10 }
            };
            var target = new MonsterState
            {
                MonsterId = 201, HeroId = 1002, CurrentLandId = 12, TurnStartLandId = 12, FromLandId = -1,
                IsNormalAggressive = true, InitiatesMovementCombat = true,
                HasActedThisRound = true, HasHp = true, Hp = 5
            };
            var unresolvedGuard = new MonsterState
            {
                MonsterId = 202, HeroId = 1002, CurrentLandId = 1, TurnStartLandId = 1, FromLandId = -1,
                IsNormalAggressive = true, InitiatesMovementCombat = true,
                HasActedThisRound = false, HasHp = true, Hp = 5,
                HasUnresolvedCombatState = true
            };
            var ctx = new LandingEvaluationContext();
            AssaultGateRiskPlanner.ConfigureEvaluationContext(ctx, 1, 0, null, null, null);

            var rUnresolved = LandingThreatPredictor.EvaluateCandidates(
                board, new[] { unresolvedGuard, target }, players, 1, new[] { 12 }, context: ctx);
            Assert.Single(rUnresolved);
            Assert.Equal(LandingThreatSeverity.Uncertain, rUnresolved[0].Severity);
            Assert.DoesNotContain("安全", rUnresolved[0].FormattedCardText);
            Assert.Contains("待确认", rUnresolved[0].FormattedCardText);

            var resolvedGuard = new MonsterState
            {
                MonsterId = 202, HeroId = 1002, CurrentLandId = 1, TurnStartLandId = 1, FromLandId = -1,
                IsNormalAggressive = true, InitiatesMovementCombat = true,
                HasActedThisRound = false, HasHp = true, Hp = 5,
                ExtraAddMovePoint = 3, HasUnresolvedCombatState = false
            };
            var rResolved = LandingThreatPredictor.EvaluateCandidates(
                board, new[] { resolvedGuard, target }, players, 1, new[] { 12 }, context: ctx);
            Assert.Equal(LandingThreatSeverity.Low, rResolved[0].Severity);
            Assert.InRange(rResolved[0].AnyAttackProbability, 0.299, 0.301);

            var incompleteBuffGuard = new MonsterState
            {
                MonsterId = 202, HeroId = 1002, CurrentLandId = 1, TurnStartLandId = 1, FromLandId = -1,
                IsNormalAggressive = true, InitiatesMovementCombat = true,
                HasActedThisRound = false, HasHp = true, Hp = 5,
                HasCompleteBuffInventory = false
            };
            Assert.Equal(LandingThreatSeverity.Uncertain,
                LandingThreatPredictor.EvaluateCandidates(board, new[] { incompleteBuffGuard, target }, players, 1, new[] { 12 }, context: ctx)[0].Severity);

            var unknownLonelyGuard = new MonsterState
            {
                MonsterId = 202, HeroId = 1002, CurrentLandId = 1, TurnStartLandId = 1, FromLandId = -1,
                IsNormalAggressive = true, InitiatesMovementCombat = true,
                HasActedThisRound = false, HasHp = true, Hp = 5,
                HasLonelyHasteKnown = false
            };
            Assert.Equal(LandingThreatSeverity.Uncertain,
                LandingThreatPredictor.EvaluateCandidates(board, new[] { unknownLonelyGuard, target }, players, 1, new[] { 12 }, context: ctx)[0].Severity);

            // R3-M1: Unacted 1032 with ImmovableZero, HasCompleteBuffInventory=false, HasUnresolvedCombatState=false
            // must still downgrade Safe -> Uncertain via the public pursuit planner even though canCombat is false.
            var locked1032PartialBuffs = new MonsterState
            {
                MonsterId = 203, HeroId = 1032, CurrentLandId = 10, TurnStartLandId = 10, FromLandId = -1,
                IsNormalAggressive = true, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                HasActedThisRound = false, HasHp = true, Hp = 5,
                HasUnresolvedCombatState = false, HasCompleteBuffInventory = false
            };
            var evalById = AssaultGateRiskPlanner.EvaluateMonsters(
                board, new[] { locked1032PartialBuffs, target }, players, 1, new[] { 201L }, difficulty: 1);
            Assert.True(evalById.TryGetValue(201L, out var targetSummary));
            Assert.Equal(LandingThreatSeverity.Uncertain, targetSummary.Severity);
            Assert.DoesNotContain("安全", targetSummary.FormattedCardText);

            // Dormant monster with partial buff inventory also downgrades pursuit evaluation, not normal landing cards.
            var dormantPartialBuffs = new MonsterState
            {
                MonsterId = 204, HeroId = 1004, CurrentLandId = 10, TurnStartLandId = 10, FromLandId = -1,
                IsDormantSleeping = true, InitiatesMovementCombat = false,
                HasActedThisRound = false, HasHp = true, Hp = 5,
                HasUnresolvedCombatState = false, HasCompleteBuffInventory = false
            };
            Assert.Equal(LandingThreatSeverity.Uncertain,
                LandingThreatPredictor.EvaluateCandidates(board, new[] { dormantPartialBuffs, target }, players, 1, new[] { 12 }, context: ctx)[0].Severity);
            Assert.Equal(LandingThreatSeverity.Safe,
                LandingThreatPredictor.EvaluateCandidates(board, new[] { locked1032PartialBuffs, target }, players, 1, new[] { 12 })[0].Severity);
        }

        [Fact]
        public void EvaluateMonsters_R6SemanticDeepAudit_CoversDuelUnlock_CraneCd_PlayerUnknowns_PhoenixHp_ForkFacing_AndParity()
        {
            // R6-1: On a 3-tile loop, selecting unacted crime-restricted 1068 (full HP) vs co-located acted 1002
            // produces distinct summaries: 1068 -> Uncertain (unlocks on surviving 5 damage), acted 1002 -> Safe.
            var loop3 = new BoardGraph(new[]
            {
                new LandNodeSnapshot(1, new[] { 2, 3 }),
                new LandNodeSnapshot(2, new[] { 3, 1 }),
                new LandNodeSnapshot(3, new[] { 1, 2 })
            });
            var zeroCrimePlayer = new[]
            {
                new TrackedPlayer
                {
                    PlayerId = 1, LandId = 2, IsAlive = true, IsTargetable = true, CanBeAttacked = true,
                    HasHp = true, Hp = 10, MaxHp = 10, HasCompleteBuffInventory = true, CrimeNum = 0, HasCrimeNum = true
                }
            };
            var restricted1068 = new MonsterState
            {
                MonsterId = 10, HeroId = 1068, CurrentLandId = 1, TurnStartLandId = 1, FromLandId = 3,
                FrontNodeIds = new[] { 2 }, HasActedThisRound = false, IsNormalAggressive = true,
                InitiatesMovementCombat = true, RequiresCrimeTarget = true, HasHp = true, Hp = 12, MaxHp = 12
            };
            var actedSibling = new MonsterState
            {
                MonsterId = 11, HeroId = 1002, CurrentLandId = 1, TurnStartLandId = 1, HasActedThisRound = true,
                HasHp = true, Hp = 6, MaxHp = 6
            };
            var r61 = AssaultGateRiskPlanner.EvaluateMonsters(loop3, new[] { restricted1068, actedSibling }, zeroCrimePlayer, 1, new long[] { 10, 11 });
            Assert.NotSame(r61[10], r61[11]);
            Assert.Equal(LandingThreatSeverity.Uncertain, r61[10].Severity);
            Assert.DoesNotContain("安全", r61[10].FormattedCardText);
            Assert.Equal(LandingThreatSeverity.Safe, r61[11].Severity);

            // Two identical acted siblings sharing a tile also get distinct summary instances.
            var actedSibling2 = new MonsterState { MonsterId = 12, HeroId = 1002, CurrentLandId = 1, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 };
            var r61Dup = AssaultGateRiskPlanner.EvaluateMonsters(loop3, new[] { actedSibling, actedSibling2 }, zeroCrimePlayer, 1, new long[] { 11, 12 });
            Assert.NotSame(r61Dup[11], r61Dup[12]);

            // R6-2: Unknown Crane (1045) cooldown cannot certify a fictitious teammate blocker on tile 2.
            var line25 = BuildLineBoard(25);
            var playersWithMate = new[]
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 25, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10, HasCompleteBuffInventory = true },
                new TrackedPlayer { PlayerId = 2, Slot = 1, LandId = 20, BornLandId = 2, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10, HasCompleteBuffInventory = true }
            };
            var craneUnknownCd = new MonsterState
            {
                MonsterId = 20, HeroId = MonsterDiceModel.HeroIdCrane_1045, CurrentLandId = 20, TurnStartLandId = 20,
                FromLandId = 19, FrontNodeIds = new[] { 21 }, ActionOrderRank = 1,
                HasActedThisRound = false, IsNormalAggressive = true, InitiatesMovementCombat = true,
                ActiveSkillCooldownKnown = false, ActiveSkillCooldownRemaining = 0, HasHp = true, Hp = 10, MaxHp = 10
            };
            var guard1 = new MonsterState
            {
                MonsterId = 21, HeroId = 1002, CurrentLandId = 1, TurnStartLandId = 1, FromLandId = -1,
                FrontNodeIds = new[] { 2 }, ActionOrderRank = 2,
                HasActedThisRound = false, IsNormalAggressive = true, InitiatesMovementCombat = true, HasHp = true, Hp = 10, MaxHp = 10
            };
            var target4 = new MonsterState { MonsterId = 22, HeroId = 1002, CurrentLandId = 4, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 };
            var r62 = AssaultGateRiskPlanner.EvaluateMonsters(line25, new[] { craneUnknownCd, guard1, target4 }, playersWithMate, 1, new long[] { 22 }, difficulty: 2);
            Assert.Equal(LandingThreatSeverity.Uncertain, r62[22].Severity);

            // R6-3a: Teammate on tile 2 with incomplete buffs cannot certify blocking guard on tile 1.
            var incompleteMate = new[]
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 25, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10, HasCompleteBuffInventory = true },
                new TrackedPlayer { PlayerId = 2, Slot = 1, LandId = 2, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10, HasCompleteBuffInventory = false }
            };
            var r63a = AssaultGateRiskPlanner.EvaluateMonsters(line25, new[] { guard1, target4 }, incompleteMate, 1, new long[] { 22 });
            Assert.Equal(LandingThreatSeverity.Uncertain, r63a[22].Severity);

            // R6-3b: Incomplete local buff inventory against 1018 (and 1047) cannot certify missing chase mark.
            var incompleteSelf = new[]
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 25, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10, HasCompleteBuffInventory = false }
            };
            var m1018 = new MonsterState
            {
                MonsterId = 30, HeroId = 1018, CurrentLandId = 11, TurnStartLandId = 11, FromLandId = 10,
                FrontNodeIds = new[] { 12 }, HasActedThisRound = false, IsNormalAggressive = true,
                InitiatesMovementCombat = true, ChasesProblemStudent = true, HasHp = true, Hp = 10, MaxHp = 10
            };
            var target10 = new MonsterState { MonsterId = 31, HeroId = 1002, CurrentLandId = 10, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 };
            Assert.Equal(LandingThreatSeverity.Uncertain,
                AssaultGateRiskPlanner.EvaluateMonsters(line25, new[] { m1018, target10 }, incompleteSelf, 1, new long[] { 31 })[31].Severity);

            // R6-3c: Unknown raw CrimeNum (HasCrimeNum=false) against adjacent restricted 1068 -> Uncertain.
            var unknownCrimeSelf = new[]
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 25, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10, HasCompleteBuffInventory = true, CrimeNum = 0, HasCrimeNum = false }
            };
            var adj1068 = new MonsterState
            {
                MonsterId = 32, HeroId = 1068, CurrentLandId = 9, TurnStartLandId = 9, FromLandId = 8,
                FrontNodeIds = new[] { 10 }, HasActedThisRound = false, IsNormalAggressive = true,
                InitiatesMovementCombat = true, RequiresCrimeTarget = true, HasHp = true, Hp = 10, MaxHp = 10
            };
            Assert.Equal(LandingThreatSeverity.Uncertain,
                AssaultGateRiskPlanner.EvaluateMonsters(line25, new[] { adj1068, target10 }, unknownCrimeSelf, 1, new long[] { 31 })[31].Severity);

            // R6-4: Unknown Phoenix (1053) HP at tile 1 facing 2 with target on tile 12 -> Uncertain (not Safe).
            var phoenixUnknownHp = new MonsterState
            {
                MonsterId = 40, HeroId = MonsterDiceModel.HeroIdPhoenix_1053, CurrentLandId = 1, TurnStartLandId = 1,
                FromLandId = -1, FrontNodeIds = new[] { 2 }, HasActedThisRound = false,
                IsNormalAggressive = true, InitiatesMovementCombat = true, HasHp = false, Hp = 0, MaxHp = 10
            };
            var target12 = new MonsterState { MonsterId = 41, HeroId = 1002, CurrentLandId = 12, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 };
            var cleanSelf = new[]
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 25, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10, HasCompleteBuffInventory = true }
            };
            Assert.Equal(LandingThreatSeverity.Uncertain,
                AssaultGateRiskPlanner.EvaluateMonsters(line25, new[] { phoenixUnknownHp, target12 }, cleanSelf, 1, new long[] { 41 })[41].Severity);

            // R6-5: Fork with exits [2,3,4], unreadable facing (empty FrontNodeIds & FromLandId=-1), target on 3 -> Uncertain.
            var fork = new BoardGraph(new[]
            {
                new LandNodeSnapshot(1, new[] { 2, 3, 4 }),
                new LandNodeSnapshot(2, new[] { 1 }),
                new LandNodeSnapshot(3, new[] { 1 }),
                new LandNodeSnapshot(4, new[] { 1 })
            });
            var forkGuard = new MonsterState
            {
                MonsterId = 50, HeroId = 1002, CurrentLandId = 1, TurnStartLandId = 1, FromLandId = -1,
                FrontNodeIds = Array.Empty<int>(), HasActedThisRound = false,
                IsNormalAggressive = true, InitiatesMovementCombat = true, HasHp = true, Hp = 10, MaxHp = 10
            };
            var forkTarget3 = new MonsterState { MonsterId = 51, HeroId = 1002, CurrentLandId = 3, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 };
            var forkSelf = new[] { new TrackedPlayer { PlayerId = 1, LandId = 4, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10, HasCompleteBuffInventory = true } };
            Assert.Equal(LandingThreatSeverity.Uncertain,
                AssaultGateRiskPlanner.EvaluateMonsters(fork, new[] { forkGuard, forkTarget3 }, forkSelf, 1, new long[] { 51 })[51].Severity);

            // R6-6: Low and Medium summaries retain HasUnresolvedThreats, HasOtherUnresolvedThreats, and QualificationNote.
            var unresolvedGuard = new MonsterState
            {
                MonsterId = 60, HeroId = 1002, CurrentLandId = 1, TurnStartLandId = 1, FromLandId = -1,
                FrontNodeIds = new[] { 2 }, HasActedThisRound = false, IsNormalAggressive = true,
                InitiatesMovementCombat = true, HasUnresolvedCombatState = true, HasHp = true, Hp = 10, MaxHp = 10
            };
            var t5 = new MonsterState { MonsterId = 61, HeroId = 1002, CurrentLandId = 5, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 };
            var t9 = new MonsterState { MonsterId = 62, HeroId = 1002, CurrentLandId = 9, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 };
            var r66 = AssaultGateRiskPlanner.EvaluateMonsters(line25, new[] { unresolvedGuard, t5, t9 }, cleanSelf, 1, new long[] { 61, 62 });
            Assert.Equal(LandingThreatSeverity.Medium, r66[61].Severity);
            Assert.Equal(LandingThreatSeverity.Low, r66[62].Severity);
            Assert.True(r66[61].HasUnresolvedThreats && r66[61].HasOtherUnresolvedThreats && !string.IsNullOrEmpty(r66[61].QualificationNote));
            Assert.True(r66[62].HasUnresolvedThreats && r66[62].HasOtherUnresolvedThreats && !string.IsNullOrEmpty(r66[62].QualificationNote));
            Assert.Contains("待确认", r66[61].FormattedCardText);
            Assert.Contains("待确认", r66[62].FullCardText);

            // R6-7: Unrelated 1001 thief with HasCompleteBuffInventory=false must NOT downgrade Safe -> Uncertain.
            var thief1001 = new MonsterState
            {
                MonsterId = 70, HeroId = 1001, CurrentLandId = 1, TurnStartLandId = 1, FromLandId = -1,
                FrontNodeIds = new[] { 2 }, IsThief = true, IsNormalAggressive = false, InitiatesMovementCombat = false,
                HasActedThisRound = false, HasCompleteBuffInventory = false, HasHp = true, Hp = 6, MaxHp = 6
            };
            Assert.Equal(LandingThreatSeverity.Safe,
                AssaultGateRiskPlanner.EvaluateMonsters(line25, new[] { thief1001, target12 }, cleanSelf, 1, new long[] { 41 })[41].Severity);

            // R6-8: Invalid displayed ID 0 and unlisted off-board unresolved guard both flag Uncertain in EvaluateMonsters.
            Assert.Equal(LandingThreatSeverity.Uncertain,
                AssaultGateRiskPlanner.EvaluateMonsters(line25, new[] { target12 }, cleanSelf, 1, new long[] { 41, 0 })[41].Severity);
            var offBoardUnresolved = new MonsterState
            {
                MonsterId = 80, HeroId = 1002, CurrentLandId = -1, HasActedThisRound = false,
                IsNormalAggressive = true, InitiatesMovementCombat = true, HasUnresolvedCombatState = true, HasHp = true, Hp = 6, MaxHp = 6
            };
            Assert.Equal(LandingThreatSeverity.Uncertain,
                AssaultGateRiskPlanner.EvaluateMonsters(line25, new[] { offBoardUnresolved, target12 }, cleanSelf, 1, new long[] { 41 })[41].Severity);

            // R6-9: DisplayName-only difference on duplicate MonsterId is NOT treated as conflicting combat evidence.
            var dupNameA = new MonsterState { MonsterId = 90, HeroId = 1002, DisplayName = "", CurrentLandId = 12, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 };
            var dupNameB = new MonsterState { MonsterId = 90, HeroId = 1002, DisplayName = "Guard", CurrentLandId = 12, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 };
            var r69 = AssaultGateRiskPlanner.EvaluateMonsters(line25, new[] { dupNameA, dupNameB }, cleanSelf, 1, new long[] { 90 });
            Assert.True(r69.ContainsKey(90));
            Assert.Equal(LandingThreatSeverity.Safe, r69[90].Severity);
        }

        [Fact]
        public void LandingThreatCache_And_EvaluateCandidate_HonorPreserveRosterIncompleteness()
        {
            var board = BuildLineBoard(12);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, LandId = 1, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10 }
            };
            var monsters = new List<MonsterState>
            {
                new MonsterState { MonsterId = 201, HeroId = 1001, CurrentLandId = 12, HasActedThisRound = true, HasHp = true, Hp = 5 }
            };
            var lands = new[] { 12 };
            var ctx = new LandingEvaluationContext();
            AssaultGateRiskPlanner.ConfigureEvaluationContext(ctx, 1, 0, null, null, null);

            var cache = new LandingThreatCache();
            Assert.Equal(LandingThreatSeverity.Safe, cache.GetOrCompute(board, monsters, players, 1, lands, 1, threatRosterIncomplete: false, context: ctx)[0].Severity);
            Assert.Equal(LandingThreatSeverity.Uncertain, cache.GetOrCompute(board, monsters, players, 1, lands, 1, threatRosterIncomplete: true, context: ctx)[0].Severity);

            var revCache = new LandingThreatCache();
            Assert.Equal(LandingThreatSeverity.Safe, revCache.GetOrComputeWithRevision(board, monsters, players, 1, lands, 1, 10L, threatRosterIncomplete: false, context: ctx)[0].Severity);
            Assert.Equal(LandingThreatSeverity.Uncertain, revCache.GetOrComputeWithRevision(board, monsters, players, 1, lands, 1, 10L, threatRosterIncomplete: true, context: ctx)[0].Severity);

            var specCtx = new LandingEvaluationContext
            {
                Difficulty = 1,
                SuppressLandingTileEffects = true,
                PreserveRosterIncompleteness = true,
                CandidateSpecs = new[] { new LandingCandidateSpec(12, LandingCandidateKind.Terminal) }
            };
            var single = LandingThreatPredictor.EvaluateCandidate(board, monsters, players, 1, 12, threatRosterIncomplete: true, context: specCtx);
            Assert.NotNull(single);
            Assert.Equal(LandingThreatSeverity.Uncertain, single.Severity);
            Assert.DoesNotContain("安全", single.FormattedCardText);
            Assert.DoesNotContain("安全", single.FullCardText);
        }

        [Fact]
        public void WithSafeDowngradedToUncertain_RegeneratesTextAndPreservesExtendedFields()
        {
            var board = BuildLineBoard(10);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, LandId = 1, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10 }
            };
            var monsters = new List<MonsterState>
            {
                new MonsterState { MonsterId = 201, HeroId = 1001, CurrentLandId = 10, HasActedThisRound = true, HasHp = true, Hp = 5 }
            };
            var tileLandTypes = new Dictionary<int, int>
            {
                [5] = LandingEvaluationContext.LandTypePortal,
                [8] = LandingEvaluationContext.LandTypePortal,
                [9] = LandingEvaluationContext.LandTypePortal
            };
            var portalCtx = new LandingEvaluationContext
            {
                Difficulty = 1,
                TileLandTypes = tileLandTypes,
                PreserveRosterIncompleteness = true
            };
            var downgraded = LandingThreatPredictor.EvaluateCandidate(board, monsters, players, 1, 5, threatRosterIncomplete: true, context: portalCtx);
            Assert.NotNull(downgraded);
            Assert.Equal(LandingThreatSeverity.Uncertain, downgraded.Severity);
            Assert.True(downgraded.IsPortalLanding);
            Assert.NotNull(downgraded.PortalExitSummaries);
            Assert.Equal(2, downgraded.PortalExitSummaries.Count);
            Assert.DoesNotContain("安全", downgraded.FormattedCardText);
            Assert.DoesNotContain("安全", downgraded.FullCardText);
            Assert.Contains("待确认", downgraded.FormattedCardText);
            Assert.Contains("待确认", downgraded.FullCardText);

            string cardText = LandingCardStyler.BuildRiskCardText(downgraded, out _);
            Assert.Contains("◇待定", cardText);
            Assert.DoesNotContain("安全", cardText);

            // Also verify direct WithSafeDowngradedToUncertain preserves overrides and extended damage fields.
            var enriched = new LandingTileThreatSummary(
                5, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(),
                0.0, false, false, false, false, false, null, "安全", false, "安全", 0.0, false, false)
            {
                IsPortalLanding = true,
                PortalExitSummaries = downgraded.PortalExitSummaries,
                ExpectedAttackCountMinOverride = 0.25,
                ExpectedAttackCountMaxOverride = 0.75,
                CraneJointMinDamage = 3,
                CraneJointMaxDamage = 5,
                TotalDirectDamageMinLong = 12L,
                CraneJointMinDamageLong = 3L,
                CraneJointCasterLabel = "仙鹤",
                EffectiveActorMaxLandingHeal = 2
            }.WithSafeDowngradedToUncertain();
            Assert.Same(downgraded.PortalExitSummaries, enriched.PortalExitSummaries);
            Assert.Equal(0.25, enriched.ExpectedAttackCountMinOverride);
            Assert.Equal(0.75, enriched.ExpectedAttackCountMaxOverride);
            Assert.Equal(3, enriched.CraneJointMinDamage);
            Assert.Equal(5, enriched.CraneJointMaxDamage);
            Assert.Equal(12L, enriched.TotalDirectDamageMinLong);
            Assert.Equal(3L, enriched.CraneJointMinDamageLong);
            Assert.Equal("仙鹤", enriched.CraneJointCasterLabel);
            Assert.Equal(2, enriched.EffectiveActorMaxLandingHeal);
            Assert.DoesNotContain("安全", enriched.FormattedCardText);
            Assert.DoesNotContain("安全", enriched.FullCardText);

            // Warm both cache-miss population AND fast-path hit JIT/PGO before measuring 10,000 hits (Astra R2 L4).
            // Take the minimum over 3 consecutive 10,000-hit windows so a concurrent-GC/OSR quantum artifact on one
            // parallel xUnit window cannot flake while any per-call allocation (>= 240,000 B/window) still fails hard.
            var cache = new LandingThreatCache();
            var lands = new[] { 5 };
            for (int w = 0; w < 64; w++)
                cache.GetOrComputeWithRevision(board, monsters, players, 1, lands, 1, 77L, threatRosterIncomplete: false, context: portalCtx);
            long minAlloc = long.MaxValue;
            for (int trial = 0; trial < 3; trial++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 10_000; i++)
                    cache.GetOrComputeWithRevision(board, monsters, players, 1, lands, 1, 77L, threatRosterIncomplete: false, context: portalCtx);
                long delta = GC.GetAllocatedBytesForCurrentThread() - before;
                if (delta < minAlloc) minAlloc = delta;
                if (minAlloc == 0L) break;
            }
            Assert.Equal(0L, minAlloc);
        }
#if HAS_GAME_REFS
        private sealed class FakePursuitClosure
        {
            public party.model.Action action;
            public void ShowMonsterPursuitHandler() { }
        }

        private sealed class FakeCardClosure
        {
            public int cardId = 1001;
            public party.model.Action action;
            public void ShowCardVailMonsterTargetHandler() { }
            public void ShowMonsterPursuitMisleadingName() { }
        }

        private sealed class FakeSkillClosure
        {
            public int _skillId = 2002;
            public void ShowSkillVailMonsterTargetHandler() { }
        }

        [Fact]
        public void RuntimeContract_BattleSelectMonsterWindowClosures_MatchOnlyShowMonsterPursuit()
        {
            var nested = typeof(BattleSelectMonsterWindow).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic);
            int matchedClosures = 0;
            int rejectedSkillOrCardClosures = 0;

            foreach (var t in nested)
            {
                if (!t.Name.StartsWith("<>c__DisplayClass", StringComparison.Ordinal))
                    continue;
                bool isPursuit = AssaultGateRiskOverlay.ClassifyPursuitClosureType(t, out var actionField, out bool hasNonPursuit);
                bool hasPursuitMethod = false;
                bool hasSkillOrCardMethod = false;
                foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (m.Name.IndexOf("ShowMonsterPursuit", StringComparison.Ordinal) >= 0) hasPursuitMethod = true;
                    if (m.Name.IndexOf("ShowSkill", StringComparison.Ordinal) >= 0 || m.Name.IndexOf("ShowCard", StringComparison.Ordinal) >= 0) hasSkillOrCardMethod = true;
                }

                if (hasPursuitMethod)
                {
                    Assert.True(isPursuit, "Expected pursuit closure type " + t.Name + " to classify as ShowMonsterPursuit.");
                    Assert.False(hasNonPursuit);
                    Assert.NotNull(actionField);
                    Assert.Equal(typeof(party.model.Action), actionField.FieldType);
                    matchedClosures++;
                }
                else if (hasSkillOrCardMethod)
                {
                    Assert.False(isPursuit, "Non-pursuit closure type " + t.Name + " MUST NOT classify as ShowMonsterPursuit.");
                    Assert.True(hasNonPursuit, "Expected non-pursuit marker field on " + t.Name);
                    rejectedSkillOrCardClosures++;
                }
            }

            Assert.Equal(1, matchedClosures);
            Assert.Equal(4, rejectedSkillOrCardClosures);
        }

        private static Delegate CreateNativeWindowClosureDelegate(string methodSubstring, party.model.Action actionValue, out object closureInstance)
        {
            foreach (var t in typeof(BattleSelectMonsterWindow).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (!t.Name.StartsWith("<>c__DisplayClass", StringComparison.Ordinal)) continue;
                foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (m.Name.IndexOf(methodSubstring, StringComparison.Ordinal) < 0) continue;
                    if (m.GetParameters().Length != 0 || m.ReturnType != typeof(void)) continue;
                    closureInstance = Activator.CreateInstance(t, nonPublic: true);
                    if (actionValue != null)
                    {
                        foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                        {
                            if (f.FieldType == typeof(party.model.Action))
                            {
                                f.SetValue(closureInstance, actionValue);
                                break;
                            }
                        }
                    }
                    return Delegate.CreateDelegate(typeof(Action), closureInstance, m);
                }
            }
            throw new InvalidOperationException("No native closure method matching " + methodSubstring);
        }

        [Fact]
        public void RuntimeContract_TryMatchPursuitDelegate_RejectsForeignAndMixedNativeMulticast_AndCachesZeroAlloc()
        {
            using var overlay = new AssaultGateRiskOverlay();
            var selfAction = new party.model.Action { PlayerId = 10001L, Sn = 987L };
            var pursuitDel = CreateNativeWindowClosureDelegate("ShowMonsterPursuit", selfAction, out object realPursuitClosure);
            var skillDel = CreateNativeWindowClosureDelegate("ShowSkill", null, out _);

            Assert.True(overlay.TryMatchPursuitDelegate(pursuitDel, localPlayerId: 10001L, out long sn, out object target));
            Assert.Equal(987L, sn);
            Assert.Same(realPursuitClosure, target);

            // Another player's action must be rejected
            Assert.False(overlay.TryMatchPursuitDelegate(pursuitDel, localPlayerId: 20002L, out _, out _));

            // Foreign type with misleading "ShowMonsterPursuit" method name MUST be rejected (Astra R1 M2)
            var foreignClosure = new FakePursuitClosure { action = selfAction };
            Action foreignDel = foreignClosure.ShowMonsterPursuitHandler;
            Assert.False(overlay.TryMatchPursuitDelegate(foreignDel, localPlayerId: 10001L, out _, out _));

            // Mixed native pursuit + skill multicast MUST be rejected in BOTH invocation orders (Astra R1 M2)
            var pursuitThenSkill = Delegate.Combine(pursuitDel, skillDel);
            var skillThenPursuit = Delegate.Combine(skillDel, pursuitDel);
            Assert.False(overlay.TryMatchPursuitDelegate(pursuitThenSkill, localPlayerId: 10001L, out _, out _));
            Assert.False(overlay.TryMatchPursuitDelegate(skillThenPursuit, localPlayerId: 10001L, out _, out _));

            // External mod hook combined with genuine native pursuit stays allowed
            Action externalHook = () => { };
            var pursuitWithHook = Delegate.Combine(pursuitDel, externalHook);
            Assert.True(overlay.TryMatchPursuitDelegate(pursuitWithHook, localPlayerId: 10001L, out long hookSn, out object hookTarget));
            Assert.Equal(987L, hookSn);
            Assert.Same(realPursuitClosure, hookTarget);

            // Two distinct native pursuit closures combined conflict -> rejected
            var pursuitDel2 = CreateNativeWindowClosureDelegate("ShowMonsterPursuit", selfAction, out _);
            Assert.False(overlay.TryMatchPursuitDelegate(Delegate.Combine(pursuitDel, pursuitDel2), 10001L, out _, out _));

            // Non-pursuit delegate cache avoids GetInvocationList allocations on repeated warm calls (Astra R1 L3)
            var cardClosure = new FakeCardClosure { action = selfAction };
            Action cardDel = cardClosure.ShowCardVailMonsterTargetHandler;
            Assert.False(overlay.TryMatchPursuitDelegate(cardDel, 10001L, out _, out _));
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 50; i++)
                Assert.False(overlay.TryMatchPursuitDelegate(cardDel, 10001L, out _, out _));
            Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);

            // Native skill closure rejected directly
            var skillClosure = new FakeSkillClosure();
            Assert.False(overlay.TryMatchPursuitDelegate((Action)skillClosure.ShowSkillVailMonsterTargetHandler, 10001L, out _, out _));
            Assert.False(overlay.TryMatchPursuitDelegate(skillDel, 10001L, out _, out _));
        }

        [Fact]
        public void RuntimeContract_ResetMatchState_ClearsBuffersAndEvalContextReferences()
        {
            using var overlay = new AssaultGateRiskOverlay();
            var t = typeof(AssaultGateRiskOverlay);
            var evalCtx = (LandingEvaluationContext)t.GetField("_evalContext", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(overlay);
            var stops = new Dictionary<int, TileStopFlags> { [1] = TileStopFlags.BornTile };
            var lands = new Dictionary<int, int> { [1] = 3 };
            var brews = new Dictionary<int, int> { [1] = 2 };
            AssaultGateRiskPlanner.ConfigureEvaluationContext(evalCtx, 2, 82010, stops, lands, brews);
            var monsterIds = (List<long>)t.GetField("_monsterIdsBuf", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(overlay);
            monsterIds.Add(123L);
            var summaryByLand = (Dictionary<int, LandingTileThreatSummary>)t.GetField("_summaryByLand", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(overlay);
            summaryByLand[1] = null;

            overlay.ResetMatchState();

            Assert.Null(evalCtx.TileStops);
            Assert.Null(evalCtx.TileLandTypes);
            Assert.Null(evalCtx.TileBrewHealTotals);
            Assert.Null(evalCtx.CandidateSpecs);
            Assert.Empty(monsterIds);
            Assert.Empty(summaryByLand);
        }

        [Fact]
        public void RuntimeContract_CreateBadgeTextFormat_UsesDefaultFontWithZeroOutlineAndFullAlphaColor()
        {
            foreach (LandingThreatSeverity sev in Enum.GetValues(typeof(LandingThreatSeverity)))
            {
                var visual = AssaultGateRiskPlanner.BuildBadgeVisual(sev);
                var tf = AssaultGateRiskOverlay.CreateBadgeTextFormat(16, visual);
                Assert.Null(tf.font);
                Assert.Equal(16, tf.size);
                Assert.True(tf.bold);
                Assert.Equal(0f, tf.outline);
                Assert.Equal(0f, tf.faceDilate);
                Assert.Equal(1f, tf.color.a, precision: 3);
                Assert.Equal(visual.TextColor.R, tf.color.r, precision: 3);
                Assert.Equal(visual.TextColor.G, tf.color.g, precision: 3);
                Assert.Equal(visual.TextColor.B, tf.color.b, precision: 3);
            }
        }

        [Fact]
        public void RuntimeContract_RequiredGameFieldsExist_AndOverlayNeverCallsLazyWindowGetter()
        {
            var cachedWin = typeof(UIManager).GetField("_cachedBattleSelectMonsterWindow", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(cachedWin);
            Assert.Equal(typeof(BattleSelectMonsterWindow), cachedWin.FieldType);

            Assert.NotNull(typeof(FairyGUI.EventListener).GetField("_bridge", BindingFlags.Instance | BindingFlags.NonPublic));
            Assert.NotNull(typeof(FairyGUI.EventBridge).GetField("_callback0", BindingFlags.Instance | BindingFlags.NonPublic));

            Assert.NotNull(typeof(UIBattleSelectMonsterWindow).GetField("list_Monster", BindingFlags.Instance | BindingFlags.Public));
            Assert.NotNull(typeof(UIBattleSelectMonsterWindow).GetField("btn_Sure", BindingFlags.Instance | BindingFlags.Public));
            Assert.NotNull(typeof(UIBattleSelectMonsterWindow).GetField("btn_Cancel", BindingFlags.Instance | BindingFlags.Public));
            Assert.NotNull(typeof(UIBattleSelectMonsterWindow).GetField("Hide", BindingFlags.Instance | BindingFlags.Public));
            Assert.NotNull(typeof(UIButton_MonsterItem).GetField("txt_Name", BindingFlags.Instance | BindingFlags.Public));
            Assert.NotNull(typeof(UIButton_MonsterItem).GetField("loader_Icon", BindingFlags.Instance | BindingFlags.Public));

            var lazyGetter = typeof(UIManager).GetProperty("battleSelectMonster", BindingFlags.Instance | BindingFlags.Public)?.GetGetMethod(true);
            Assert.NotNull(lazyGetter);

            var single = new OpCode[256];
            var multi = new OpCode[256];
            foreach (var f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var op = (OpCode)f.GetValue(null);
                ushort v = (ushort)op.Value;
                if (v < 0x100) single[v] = op;
                else if ((v & 0xFF00) == 0xFE00) multi[v & 0xFF] = op;
            }

            var module = typeof(AssaultGateRiskOverlay).Module;
            foreach (var m in typeof(AssaultGateRiskOverlay).GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                var body = m.GetMethodBody();
                if (body == null) continue;
                var il = body.GetILAsByteArray();
                int i = 0;
                while (i < il.Length)
                {
                    byte b = il[i++];
                    var op = b == 0xFE ? multi[il[i++]] : single[b];
                    switch (op.OperandType)
                    {
                        case OperandType.InlineNone: break;
                        case OperandType.ShortInlineBrTarget:
                        case OperandType.ShortInlineI:
                        case OperandType.ShortInlineVar: i += 1; break;
                        case OperandType.InlineVar: i += 2; break;
                        case OperandType.InlineBrTarget:
                        case OperandType.InlineI:
                        case OperandType.ShortInlineR:
                        case OperandType.InlineString:
                        case OperandType.InlineSig: i += 4; break;
                        case OperandType.InlineI8:
                        case OperandType.InlineR: i += 8; break;
                        case OperandType.InlineSwitch:
                            int count = BitConverter.ToInt32(il, i);
                            i += 4 + count * 4;
                            break;
                        case OperandType.InlineMethod:
                            int tok = BitConverter.ToInt32(il, i);
                            i += 4;
                            var resolved = module.ResolveMethod(tok, m.DeclaringType.GetGenericArguments(), m.IsGenericMethod ? m.GetGenericArguments() : Type.EmptyTypes);
                            Assert.NotEqual(lazyGetter, resolved);
                            break;
                        case OperandType.InlineField:
                        case OperandType.InlineType:
                        case OperandType.InlineTok:
                            i += 4;
                            break;
                    }
                }
            }
        }

        private static FairyGUI.EventListener CreateStubListener(Delegate cb0)
        {
            var bridge = (FairyGUI.EventBridge)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(FairyGUI.EventBridge));
            var cb0Field = typeof(FairyGUI.EventBridge).GetField("_callback0", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.NotNull(cb0Field);
            FairyGUI.EventCallback0 fgCb = null;
            if (cb0 != null)
            {
                foreach (var leaf in cb0.GetInvocationList())
                {
                    var converted = (FairyGUI.EventCallback0)Delegate.CreateDelegate(typeof(FairyGUI.EventCallback0), leaf.Target, leaf.Method);
                    fgCb = (FairyGUI.EventCallback0)Delegate.Combine(fgCb, converted);
                }
            }
            cb0Field.SetValue(bridge, fgCb);
            var listener = (FairyGUI.EventListener)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(FairyGUI.EventListener));
            var bridgeField = typeof(FairyGUI.EventListener).GetField("_bridge", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.NotNull(bridgeField);
            bridgeField.SetValue(listener, bridge);
            return listener;
        }

        private static FairyGUI.GButton CreateStubButton(Delegate cb0)
        {
            var btn = (FairyGUI.GButton)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(FairyGUI.GButton));
            var f = typeof(FairyGUI.GObject).GetField("_onClick", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.NotNull(f);
            f.SetValue(btn, cb0 != null ? CreateStubListener(cb0) : null);
            return btn;
        }

        [Fact]
        public void RuntimeContract_CollectVisibleMonsterItems_IncludesHiddenRowsForRosterValidation()
        {
            var list = (FairyGUI.GList)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(FairyGUI.GList));
            var childrenField = typeof(FairyGUI.GComponent).GetField("_children", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            var visField = typeof(FairyGUI.GObject).GetField("_visible", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.NotNull(childrenField);
            Assert.NotNull(visField);

            var rowVisible = (UIButton_MonsterItem)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(UIButton_MonsterItem));
            rowVisible.data = 201L;
            visField.SetValue(rowVisible, true);

            var rowHidden = (UIButton_MonsterItem)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(UIButton_MonsterItem));
            rowHidden.data = 202L;
            visField.SetValue(rowHidden, false);

            childrenField.SetValue(list, new List<FairyGUI.GObject> { rowVisible, rowHidden });

            var collect = typeof(AssaultGateRiskOverlay).GetMethod("CollectVisibleMonsterItems", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(collect);
            var outItems = new List<UIButton_MonsterItem>();
            var outIds = new List<long>();
            object[] args = { list, outItems, outIds, false };
            collect.Invoke(null, args);

            Assert.Single(outItems);
            Assert.Same(rowVisible, outItems[0]);
            Assert.Equal(new[] { 201L, 202L }, outIds);
            Assert.False((bool)args[3]);

            // With snapshot containing only 201, passing full outIds marks roster incomplete -> Uncertain.
            var board = BuildLineBoard(10);
            var snap = new[] { new MonsterState { MonsterId = 201L, CurrentLandId = 5, HasActedThisRound = true, HasHp = true, Hp = 5 } };
            AssaultGateRiskPlanner.ResolveMonsterLandIds(board, snap, outIds, new Dictionary<long, int>(), new List<int>(), out bool unresolved);
            Assert.True(unresolved);
        }

        [Fact]
        public void RuntimeContract_CloseActivePursuitSession_PreservesClosureIdentityAfterGc()
        {
            using var overlay = new AssaultGateRiskOverlay();
            var t = typeof(AssaultGateRiskOverlay);
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            t.GetField("_hasActivePursuit", flags).SetValue(overlay, true);
            t.GetField("_activePursuitSn", flags).SetValue(overlay, 42L);
            t.GetField("_activePursuitHadClosureIdentity", flags).SetValue(overlay, true);
            // Simulate GC having already collected the active closure before close detection.
            t.GetField("_activePursuitClosureRef", flags).SetValue(overlay, new WeakReference(null));

            t.GetMethod("CloseActivePursuitSession", flags).Invoke(overlay, null);

            Assert.True((bool)t.GetField("_hadClosedClosureIdentity", flags).GetValue(overlay));
            Assert.Equal(42L, (long)t.GetField("_lastClosedPursuitSn", flags).GetValue(overlay));
            Assert.Null(t.GetField("_lastClosedClosureRef", flags).GetValue(overlay));
            Assert.False((bool)t.GetField("_activePursuitHadClosureIdentity", flags).GetValue(overlay));
            // Same SN 42 with a live fresh closure after previous closure GC is NOT suppressed (AssaultGateRiskOverlay:268).
            bool shouldClearClosedSn = (bool)t.GetField("_hadClosedClosureIdentity", flags).GetValue(overlay) &&
                                       t.GetField("_lastClosedClosureRef", flags).GetValue(overlay) == null;
            Assert.True(shouldClearClosedSn);
        }

        [Fact]
        public void RuntimeContract_TryReadActivePursuitPrompt_ClassifiesBothButtonsSymmetrically()
        {
            using var overlay = new AssaultGateRiskOverlay();
            var selfAction = new party.model.Action { PlayerId = 10001L, Sn = 55L };
            var pursuitDelA = CreateNativeWindowClosureDelegate("ShowMonsterPursuit", selfAction, out object closureA);
            var pursuitDelB = CreateNativeWindowClosureDelegate("ShowMonsterPursuit", selfAction, out _);
            var skillDel = CreateNativeWindowClosureDelegate("ShowSkill", null, out _);
            Action externalHook = () => { };

            // Obtain second method on same closure instance if available, otherwise reuse pursuitDelA.
            var cancelSameClosure = pursuitDelA;
            foreach (var m in closureA.GetType().GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                if (m.GetParameters().Length == 0 && m.ReturnType == typeof(void) && m != pursuitDelA.Method)
                {
                    cancelSameClosure = Delegate.CreateDelegate(typeof(Action), closureA, m);
                    break;
                }
            }

            var readMethod = typeof(AssaultGateRiskOverlay).GetMethod("TryReadActivePursuitPrompt", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(readMethod);

            bool Probe(Delegate sure, Delegate cancel, out long sn, out object target)
            {
                var pane = (UIBattleSelectMonsterWindow)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(UIBattleSelectMonsterWindow));
                pane.btn_Sure = CreateStubButton(sure);
                pane.btn_Cancel = CreateStubButton(cancel);
                object[] args = { pane, 10001L, 0L, null };
                bool ok = (bool)readMethod.Invoke(overlay, args);
                sn = (long)args[2];
                target = args[3];
                return ok;
            }

            Assert.False(Probe(pursuitDelA, skillDel, out _, out _));
            Assert.False(Probe(skillDel, pursuitDelA, out _, out _));
            Assert.False(Probe(pursuitDelA, pursuitDelB, out _, out _));

            Assert.True(Probe(pursuitDelA, cancelSameClosure, out long sn1, out object t1));
            Assert.Equal(55L, sn1);
            Assert.Same(closureA, t1);

            Assert.True(Probe(externalHook, pursuitDelA, out long sn2, out object t2));
            Assert.Equal(55L, sn2);
            Assert.Same(closureA, t2);

            Assert.True(Probe(pursuitDelA, externalHook, out long sn3, out object t3));
            Assert.Equal(55L, sn3);
            Assert.Same(closureA, t3);

            Assert.False(Probe(externalHook, externalHook, out _, out _));
        }
#endif
    }
}
