using System;
using System.Collections.Generic;
using MonsterPathPredictor.Core;
#if HAS_GAME_REFS
using MonsterPathPredictor.Runtime;
#endif
using Xunit;

namespace MonsterPathPredictor.Tests
{
    public sealed class LandingSpecialStopsAndTeammateTests
    {
        private static BoardGraph BuildDiamondBoard()
        {
            // 0 -> 1 -> 2 -> 3 -> 4 (top)
            // 0 -> 5 -> 6 -> 7 -> 4 (bottom, unobstructed bypass to tile 4)
            var nodes = new List<LandNodeSnapshot>
            {
                new LandNodeSnapshot(0, new[] { 1, 5 }),
                new LandNodeSnapshot(1, new[] { 2, 0 }),
                new LandNodeSnapshot(2, new[] { 3, 1 }),
                new LandNodeSnapshot(3, new[] { 4, 2 }),
                new LandNodeSnapshot(4, new[] { 3, 7 }),
                new LandNodeSnapshot(5, new[] { 6, 0 }),
                new LandNodeSnapshot(6, new[] { 7, 5 }),
                new LandNodeSnapshot(7, new[] { 4, 6 })
            };
            return new BoardGraph(nodes);
        }

        private static BoardGraph BuildDeadEndBoard()
        {
            // 0 -> 1 -> 2 (dead end at length 2, shorter than canStep=4!)
            var nodes = new List<LandNodeSnapshot>
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 2, 0 }),
                new LandNodeSnapshot(2, new[] { 1 })
            };
            return new BoardGraph(nodes);
        }

        private static LandingCandidateSpec? FindSpec(IReadOnlyList<LandingCandidateSpec> specs, int landId)
        {
            for (int i = 0; i < specs.Count; i++)
                if (specs[i].LandId == landId) return specs[i];
            return null;
        }

        [Fact]
        public void Roadblock_TruncatesBlockedBranch_PreservesBypass_AndFloating305PassesThrough()
        {
            var board = BuildDiamondBoard();
            var leafPaths = new List<IReadOnlyList<int>>
            {
                new[] { 0, 1, 2, 3, 4 },
                new[] { 0, 5, 6, 7, 4 }
            };
            var stops = new Dictionary<int, TileStopFlags>
            {
                [2] = TileStopFlags.ForcedRoadblock
            };

            // Normal hero: top branch forced to stop at 2 (ForcedRoadblock); bottom branch still reaches terminal 4!
            var specs = LandingChoiceResolver.ResolveCandidatesWithSpecialStops(
                board, standLandId: 0, canStep: 4, enabledFirstEdges: new[] { 1, 5 },
                leafPaths, partialSearchPaths: Array.Empty<IReadOnlyList<int>>(),
                stops, actorBornLandId: 0, actorIgnoresRoadblocks: false, out bool mismatch);
            Assert.False(mismatch);
            Assert.Equal(2, specs.Count);
            Assert.Equal(LandingCandidateKind.ForcedRoadblock, FindSpec(specs, 2)?.Kind);
            Assert.Equal(LandingCandidateKind.Terminal, FindSpec(specs, 4)?.Kind);

            // Floating hero (远野汉娜 + 飘浮魔法): passes right over tile 2 -> ONLY terminal 4!
            var floatingSpecs = LandingChoiceResolver.ResolveCandidatesWithSpecialStops(
                board, standLandId: 0, canStep: 4, enabledFirstEdges: new[] { 1, 5 },
                leafPaths, partialSearchPaths: Array.Empty<IReadOnlyList<int>>(),
                stops, actorBornLandId: 0, actorIgnoresRoadblocks: true, out mismatch);
            Assert.False(mismatch);
            Assert.Single(floatingSpecs);
            Assert.Equal(4, floatingSpecs[0].LandId);
            Assert.Equal(LandingCandidateKind.Terminal, floatingSpecs[0].Kind);
        }

        [Fact]
        public void RoadblockBeforeDeadEnd_DiscoveredFromValidatedPartialPaths_Codex6()
        {
            var board = BuildDeadEndBoard();
            var partialPaths = new List<IReadOnlyList<int>> { new[] { 0, 1, 2 } };
            var stops = new Dictionary<int, TileStopFlags>
            {
                [1] = TileStopFlags.ForcedRoadblock
            };

            // canStep=4 exceeds dead-end length 2 so leafPaths is empty, yet roadblock at tile 1 MUST be found!
            var specs = LandingChoiceResolver.ResolveCandidatesWithSpecialStops(
                board, standLandId: 0, canStep: 4, enabledFirstEdges: new[] { 1 },
                searchLeafPaths: Array.Empty<IReadOnlyList<int>>(),
                partialSearchPaths: partialPaths,
                stops, actorBornLandId: 0, actorIgnoresRoadblocks: false, out bool mismatch);
            Assert.False(mismatch);
            Assert.Single(specs);
            Assert.Equal(1, specs[0].LandId);
            Assert.Equal(LandingCandidateKind.ForcedRoadblock, specs[0].Kind);

            // Stale partial path from wrong standLandId MUST still reject!
            var stalePartial = new List<IReadOnlyList<int>> { new[] { 2, 1 } };
            var rejected = LandingChoiceResolver.ResolveCandidatesWithSpecialStops(
                board, standLandId: 0, canStep: 4, enabledFirstEdges: new[] { 1 },
                searchLeafPaths: Array.Empty<IReadOnlyList<int>>(),
                partialSearchPaths: stalePartial,
                stops, actorBornLandId: 0, actorIgnoresRoadblocks: false, out mismatch);
            Assert.True(mismatch);
            Assert.Empty(rejected);
        }

        [Fact]
        public void OptionalFillingStation_OwnBornOnly_AndStopOrContinuePromptResolution()
        {
            var board = BuildDiamondBoard();
            var leafPaths = new List<IReadOnlyList<int>>
            {
                new[] { 0, 1, 2, 3, 4 },
                new[] { 0, 5, 6, 7, 4 }
            };
            var stops = new Dictionary<int, TileStopFlags>
            {
                [2] = TileStopFlags.OptionalFillingStation,
                [6] = TileStopFlags.BornTile, // actor's own born
                [7] = TileStopFlags.BornTile  // teammate's born -> MUST NOT stop actor!
            };

            var specs = LandingChoiceResolver.ResolveCandidatesWithSpecialStops(
                board, standLandId: 0, canStep: 4, enabledFirstEdges: new[] { 1, 5 },
                leafPaths, Array.Empty<IReadOnlyList<int>>(),
                stops, actorBornLandId: 6, actorIgnoresRoadblocks: false, out bool mismatch);
            Assert.False(mismatch);
            Assert.Equal(3, specs.Count);
            Assert.Equal(LandingCandidateKind.OptionalFillingStation, FindSpec(specs, 2)?.Kind);
            Assert.Equal(LandingCandidateKind.OptionalOwnBorn, FindSpec(specs, 6)?.Kind);
            Assert.Null(FindSpec(specs, 7)); // other player's Born never stops!
            Assert.Equal(LandingCandidateKind.Terminal, FindSpec(specs, 4)?.Kind);

            // StopOrContinue prompt: always publishes current standing tile even with 0 steps or 1 exit,
            // AND merges downstream stops when canStep > 0!
            var stopOnly = LandingChoiceResolver.ResolveStopPromptCandidates(
                board, standLandId: 2, canStep: 0, forwardFirstEdges: Array.Empty<int>(),
                stops, actorBornLandId: 6, actorIgnoresRoadblocks: false);
            Assert.Single(stopOnly);
            Assert.Equal(2, stopOnly[0].LandId);
            Assert.Equal(LandingCandidateKind.CurrentStopPrompt, stopOnly[0].Kind);

            var stopWithDownstream = LandingChoiceResolver.ResolveStopPromptCandidates(
                board, standLandId: 2, canStep: 2, forwardFirstEdges: new[] { 3 },
                stops, actorBornLandId: 6, actorIgnoresRoadblocks: false);
            Assert.Equal(2, stopWithDownstream.Count);
            Assert.Equal(LandingCandidateKind.CurrentStopPrompt, FindSpec(stopWithDownstream, 2)?.Kind);
            Assert.Equal(LandingCandidateKind.Terminal, FindSpec(stopWithDownstream, 4)?.Kind);
        }

        [Fact]
        public void TeammateEvaluation_AndCompactDenseBadge_PreserveActorStopTagAndLethalCraneZeroCombat()
        {
            var nodes = new List<LandNodeSnapshot>();
            for (int i = 0; i < 15; i++)
            {
                var nbs = new List<int>();
                if (i + 1 < 15) nbs.Add(i + 1);
                if (i - 1 >= 0) nbs.Add(i - 1);
                nodes.Add(new LandNodeSnapshot(i, nbs.ToArray()));
            }
            var board = new BoardGraph(nodes);

            // Teammate P2 (PlayerId=2, Slot=1) chooses landing on tile 5 (保障点) with 2 HP, stealth=true (0 movement attacks!),
            // while Crane (1045) at tile 7 (d=2 <= 3) will cast 仙力反噬 -> 0 combat attacks YET lethal-risk crane teleport!
            var players = new[]
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, Name = "P1", LandId = 0, BornLandId = 0, Hp = 10, HasHp = true, IsAlive = true, IsTargetable = true, CanBeAttacked = true },
                new TrackedPlayer { PlayerId = 2, Slot = 1, Name = "P2", LandId = 3, BornLandId = 12, Hp = 2, HasHp = true, IsAlive = true, IsTargetable = true, CanBeAttacked = false }
            };
            var crane = new MonsterState
            {
                MonsterId = 900,
                HeroId = MonsterDiceModel.HeroIdCrane_1045,
                Name = "铜盏仙鹤",
                DisplayName = "铜盏仙鹤",
                Hp = 20,
                MaxHp = 20,
                HasHp = true,
                CurrentLandId = 7,
                FromLandId = 8,
                ActionOrderRank = 1,
                IsNormalAggressive = true,
                InitiatesMovementCombat = true,
                HasCompleteBuffInventory = true,
                ActiveSkillCooldownRemaining = 0,
                ActiveSkillCooldownKnown = true
            };

            var ctx = new LandingEvaluationContext
            {
                Difficulty = 2,
                IsTeammateActor = true,
                ActorDisplayLabel = "P2",
                CandidateSpecs = new[] { new LandingCandidateSpec(5, LandingCandidateKind.OptionalFillingStation) }
            };
            var results = LandingThreatPredictor.EvaluateCandidates(
                board, new[] { crane }, players, localPlayerId: 2, candidateLandIds: new[] { 5 }, context: ctx);
            Assert.Single(results);
            var sum = results[0];
            Assert.True(sum.IsTeammateActor);
            Assert.Equal("P2", sum.ActorDisplayLabel);
            Assert.Equal(LandingCandidateKind.OptionalFillingStation, sum.CandidateKind);
            Assert.False(sum.HasAnyPositiveSupport); // 0 movement combat attacks!
            Assert.True(sum.WillBeTeleportedByCrane);
            Assert.False(sum.CraneTeleportLethalRisk);
            Assert.False(sum.CraneTeleportLethalCertain);
            Assert.False(sum.IsSafe);
            Assert.Equal(LandingThreatSeverity.High, sum.Severity);
            Assert.Contains("【P2 保障点】", sum.FormattedCardText);
            Assert.Contains("铜盏仙鹤", sum.FormattedCardText);
            Assert.DoesNotContain("致死", sum.FormattedCardText);

#if HAS_GAME_REFS
            // Compact dense-fallback badge preserves Crane teleport & seat/stop tags without any lethal suffix.
            string badge = DashedOverlayRenderer.FormatCompactTileBadge(1, sum);
            Assert.Contains("【P2】", badge);
            Assert.Contains("保障点", badge);
            Assert.Contains("鹤传!", badge);
            Assert.DoesNotContain("致死", badge);
            var fallbacks = DashedOverlayRenderer.BuildCompactBadgeFallbacks(1, sum);
            Assert.True(fallbacks.Count >= 3);
            Assert.Contains("P2", fallbacks[0]);
            Assert.Contains("鹤传!", fallbacks[0]);
            Assert.Contains("P2", fallbacks[1]);
            Assert.Contains("鹤!", fallbacks[1]);
            Assert.DoesNotContain("致死", string.Join(" ", fallbacks));
            Assert.Equal("[1]P2", fallbacks[fallbacks.Count - 1]);
#endif
        }

        [Fact]
        public void DirectedCycle_HugeCanStep_65537_ResolvesExactTerminalWithoutStateCapDrop_CodexLow2()
        {
            // Directed cycle 0 -> 1 -> 2 -> 0 with 65,537 steps: 65537 % 3 == 2 -> terminal MUST be tile 2!
            var cycle = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 2 }),
                new LandNodeSnapshot(2, new[] { 0 })
            });
            var specs = LandingChoiceResolver.ResolveStopPromptCandidates(
                cycle, standLandId: 0, canStep: 65537, forwardFirstEdges: new[] { 1 },
                tileStops: null, actorBornLandId: -1, actorIgnoresRoadblocks: false);
            Assert.Equal(2, specs.Count);
            Assert.Equal(LandingCandidateKind.CurrentStopPrompt, FindSpec(specs, 0)?.Kind);
            Assert.Equal(LandingCandidateKind.Terminal, FindSpec(specs, 2)?.Kind);
        }

        [Fact]
        public void Round1_PartialSearchDoesNotInventUnsearchedBranch_M12_AndUncertainCraneBadgePreservesLethal_M15_L1()
        {
            // R1-M12: Board with 0->1 and 0->2 (both dead ends), canStep=3, roadblock at 2, ONLY [0,1] in live search.
            // Resolver must NOT invent tile 2 without live search evidence!
            var forkDeadEnds = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 2 }),
                new LandNodeSnapshot(1, new[] { 0 }),
                new LandNodeSnapshot(2, new[] { 0 })
            });
            var stops = new Dictionary<int, TileStopFlags> { [2] = TileStopFlags.ForcedRoadblock };
            var specs = LandingChoiceResolver.ResolveCandidatesWithSpecialStops(
                forkDeadEnds, standLandId: 0, canStep: 3, enabledFirstEdges: new[] { 1, 2 },
                searchLeafPaths: Array.Empty<IReadOnlyList<int>>(),
                partialSearchPaths: new IReadOnlyList<int>[] { new[] { 0, 1 } },
                tileStops: stops, actorBornLandId: -1, actorIgnoresRoadblocks: false, out bool mismatch);
            Assert.False(mismatch);
            Assert.Null(FindSpec(specs, 2)); // tile 2 had NO search evidence -> must NOT be invented!

#if HAS_GAME_REFS
            // Public summary constructor normalizes all four lethal flags to false (preserving binary signature)
            // so uncertain-CD Crane stays Uncertain severity and emits zero "致死" text across badge & fallbacks.
            var sum = new LandingTileThreatSummary(
                candidateLandId: 77,
                entries: Array.Empty<LandingMonsterThreatEntry>(),
                conditionalThreats: Array.Empty<LandingConditionalThreatEntry>(),
                anyAttackProbability: 0.0,
                hasAnyPositiveSupport: false,
                isAnyAttackExactCertain: false,
                hasEarlierStackedDefender: false,
                hasUnresolvedThreats: true,
                isConditionalOnCurrentStatus: false,
                qualificationNote: string.Empty,
                formattedCardText: string.Empty,
                hasEarlierCombatReduction: false,
                fullCardText: null,
                minAnyAttackProbability: -1.0,
                minAnyAttackHasPositiveSupport: false,
                baselineAnyAttackIsExactCertain: false,
                candidateKind: LandingCandidateKind.OptionalFillingStation,
                isTeammateActor: false,
                actorDisplayLabel: null,
                willBeTeleportedByCrane: false,
                craneTeleportUncertain: true,
                craneTeleportLethalRisk: true,
                craneTeleportNote: null,
                craneTeleportLethalCertain: true,
                directDamageEntries: null,
                directDamageLethalRisk: true,
                directDamageLethalCertain: true);
            Assert.False(sum.CraneTeleportLethalRisk);
            Assert.False(sum.CraneTeleportLethalCertain);
            Assert.False(sum.DirectDamageLethalRisk);
            Assert.False(sum.DirectDamageLethalCertain);
            Assert.Equal(LandingThreatSeverity.Uncertain, sum.Severity);
            string badge = DashedOverlayRenderer.FormatCompactTileBadge(1, sum);
            Assert.Contains("鹤传?", badge);
            Assert.DoesNotContain("致死", badge);
            var fallbacks = DashedOverlayRenderer.BuildCompactBadgeFallbacks(1, sum);
            Assert.True(fallbacks.Count >= 3);
            Assert.Contains("鹤传?", fallbacks[0]);
            Assert.Contains("鹤?", fallbacks[1]);
            Assert.DoesNotContain("致死", string.Join(" ", fallbacks));
#endif
        }
    }
}
