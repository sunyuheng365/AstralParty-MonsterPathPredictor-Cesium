using System;
using System.Collections.Generic;
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    /// <summary>
    /// Permanent Core-only cross-platform regression tests covering all Core Round D6
    /// acceptance findings (D6-H4, D6-H7, D6-H8, D6-M1, D6-M2, D6-L1).
    /// </summary>
    public sealed class LandingThreatRoundD6RegressionTests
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

        private static TrackedPlayer MakePlayer(long id, int slot, string name, int landId, bool markedProblemStudent = false)
        {
            return new TrackedPlayer
            {
                PlayerId = id,
                Slot = slot,
                Name = name,
                LandId = landId,
                IsAlive = true,
                IsTargetable = true,
                CanBeAttacked = true,
                HasProblemStudentMark = markedProblemStudent
            };
        }

        private static MonsterState MakeMonster(long id, string name, int heroId, int landId, int rank, int fromLandId = -1, int addMove = 0, bool chasesProblemStudent = false)
        {
            return new MonsterState
            {
                MonsterId = id,
                Name = name,
                DisplayName = name,
                HeroId = heroId,
                Hp = 20,
                MaxHp = 20,
                HasHp = true,
                IsNormalAggressive = true,
                InitiatesMovementCombat = true,
                ChasesProblemStudent = chasesProblemStudent,
                CurrentLandId = landId,
                FromLandId = fromLandId,
                ExtraAddMovePoint = addMove,
                ActionOrderRank = rank
            };
        }

        [Fact]
        public void D6_H4_ChoiceGenerationGuard_RejectsNoLiveRoadVisualsEvenAfterPriorGenerationClosed()
        {
            var guard = new LandingChoiceGenerationGuard();
            var priorFirst = new object();
            var priorLast = new object();
            guard.RecordClosed(priorFirst, priorLast);

            var staleFirst = new object();
            var staleLast = new object();
            // After an unrelated prior generation closed, serial 300 with NO live road visuals MUST be rejected!
            Assert.False(guard.IsSearchFreshForChoice(
                actionSn: 300,
                hasConsistentActionSn: true,
                firstSearchRef: staleFirst,
                lastSearchRef: staleLast,
                isDestroyedPriorGeneration: false,
                hasLiveRoadVisuals: false));

            // Once GeneratePath populates live roadLines & stopEffects for serial 300, acceptance succeeds!
            Assert.True(guard.IsSearchFreshForChoice(
                actionSn: 300,
                hasConsistentActionSn: true,
                firstSearchRef: staleFirst,
                lastSearchRef: staleLast,
                isDestroyedPriorGeneration: false,
                hasLiveRoadVisuals: true));
        }

        [Fact]
        public void D6_H7_LiveHpFormula_ZeroReportedMaxHp_MatchesShippedClientClampZero()
        {
            // Shipped BattleProperty.OnLifeChanged stores maxHP=HpChange.MaxHp and clamps Min(Max(0,hp), maxHP).
            Assert.Equal(0, LiveHpFormula.Apply(priorHp: 1, priorMaxHp: 0, realHp: 0, realChangeHp: 1, reportedMaxHp: 0));
            Assert.Equal(0, LiveHpFormula.Apply(priorHp: 5, priorMaxHp: 10, realHp: 0, realChangeHp: 20, reportedMaxHp: 0));

            // ClampedHpTransform matches per-record evaluation across (+20, max 0), (-12, max 30), 300x(0, max 30).
            var tf = default(LiveHpFormula.ClampedHpTransform);
            tf.Compose(0, 20, 0);
            tf.Compose(0, -12, 30);
            for (int i = 0; i < 300; i++) tf.Compose(0, 0, 30);
            Assert.Equal(0, tf.Evaluate(priorHp: 5, priorMaxHp: 10));
            Assert.False(tf.HasAbsoluteReset);

            // Explicit RealHp > 0 sets HasAbsoluteReset = true; relative-only chains leave HasAbsoluteReset = false.
            var tfAbs = default(LiveHpFormula.ClampedHpTransform);
            tfAbs.Compose(realHp: 9, realChangeHp: 0, reportedMaxHp: 10);
            tfAbs.Compose(realHp: 0, realChangeHp: -3, reportedMaxHp: 10);
            Assert.True(tfAbs.HasAbsoluteReset);
            Assert.Equal(6, tfAbs.Evaluate(0, 10));
        }

        [Fact]
        public void D6_H8_IncompleteRoster_ClearsFalseCertaintyForTeammateDependentAttacker_PreservesIndependentHit()
        {
            // Board: 4(CloseT2) - 1(1018) - 5 - 2(Local) - 3(MarkedT1)
            // When MarkedT1 is alive, 1018 chases MarkedT1 via 1->5->2(Local)->3 -> 100% hit on Local (step 2, +1 speed = 2..11).
            // When MarkedT1 is KO'd by an omitted earlier 1005, 1018 chases CloseT2 at 4 -> 0% hit on Local!
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(1, new[] { 4, 5 }),
                new LandNodeSnapshot(4, new[] { 1 }),
                new LandNodeSnapshot(5, new[] { 1, 2 }),
                new LandNodeSnapshot(2, new[] { 5, 3 }),
                new LandNodeSnapshot(3, new[] { 2 }),
            });

            var players = new List<TrackedPlayer>
            {
                MakePlayer(10, 0, "Local", 2),
                MakePlayer(20, 1, "MarkedT1", 3, markedProblemStudent: true),
                MakePlayer(30, 2, "CloseT2", 4),
            };
            // FromLandId=5 means without MarkedT1, 1018 continues forward 1->4(CloseT2) (0% hit on Local);
            // with MarkedT1 alive, 1018 locks onto MarkedT1 and U-turns 1->5->2(Local) (100% hit on Local)!
            var m1018 = MakeMonster(502, "学院安全官", 1018, 1, rank: 2, fromLandId: 5, addMove: 1, chasesProblemStudent: true);

            var incompleteRes = LandingThreatPredictor.EvaluateCandidates(
                board,
                new[] { m1018 },
                players,
                localPlayerId: 10,
                candidateLandIds: new[] { 2 },
                threatRosterIncomplete: true);

            var sInc = incompleteRes[0];
            Assert.True(sInc.HasUnresolvedThreats);
            Assert.False(sInc.IsAnyAttackExactCertain);
            Assert.Equal(0.0, sInc.MinAnyAttackProbability, 6);
            Assert.False(sInc.MinAnyAttackHasPositiveSupport);
            Assert.Equal(1.0, sInc.AnyAttackProbability, 6);
            Assert.True(sInc.BaselineAnyAttackIsExactCertain);
            Assert.False(sInc.Entries[0].IsExactCertain);

            // Control (non-crane difficulty 0): an independent guaranteed attacker preserves IsAnyAttackExactCertain=true and Min=1.0!
            var independentBoard = BuildLineBoard(3);
            var indepPlayers = new List<TrackedPlayer>
            {
                MakePlayer(10, 0, "Local", 1),
                MakePlayer(20, 1, "T1", 2)
            };
            var indepMonster = MakeMonster(505, "幽灵", 1005, 0, rank: 1);
            var indepRes = LandingThreatPredictor.EvaluateCandidates(
                independentBoard,
                new[] { indepMonster },
                indepPlayers,
                localPlayerId: 10,
                candidateLandIds: new[] { 1 },
                threatRosterIncomplete: true,
                context: new LandingEvaluationContext { Difficulty = 0 });
            Assert.True(indepRes[0].HasUnresolvedThreats);
            Assert.True(indepRes[0].IsAnyAttackExactCertain);
            Assert.Equal(1.0, indepRes[0].MinAnyAttackProbability, 6);

            // R1-H4: On crane-capable / unknown difficulty with incomplete roster, an omitted earlier crane could
            // teleport Local away from tile 1 -> MUST NOT certify IsAnyAttackExactCertain=true!
            var craneCapableIncompleteRes = LandingThreatPredictor.EvaluateCandidates(
                independentBoard,
                new[] { indepMonster },
                indepPlayers,
                localPlayerId: 10,
                candidateLandIds: new[] { 1 },
                threatRosterIncomplete: true,
                context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(craneCapableIncompleteRes[0].HasUnresolvedThreats);
            Assert.False(craneCapableIncompleteRes[0].IsAnyAttackExactCertain);
        }

        [Fact]
        public void D6_M1_ExclusiveFork_PreservesProbabilityMass_NoFalseEarlierCombatReduction()
        {
            // Board: 1(local) - 0(1005) - 2(teammate T)
            // One healthy 1005 has 2 equally likely first edges: 50% to local (step 1), 50% to teammate (step 1).
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 2 }),
                new LandNodeSnapshot(1, new[] { 0 }),
                new LandNodeSnapshot(2, new[] { 0 }),
            });
            var players = new List<TrackedPlayer>
            {
                MakePlayer(10, 0, "Local", 1),
                MakePlayer(20, 1, "T1", 2),
            };
            var m1005 = MakeMonster(601, "小怪", 1005, 0, rank: 1);

            var res = LandingThreatPredictor.EvaluateCandidates(
                board,
                new[] { m1005 },
                players,
                localPlayerId: 10,
                candidateLandIds: new[] { 1 });

            var s = res[0];
            Assert.Equal(0.5, s.AnyAttackProbability, 6);
            Assert.Equal(0.5, s.MinAnyAttackProbability, 6);
            Assert.True(s.MinAnyAttackHasPositiveSupport);
            Assert.False(s.HasEarlierCombatReduction);
        }

        [Fact]
        public void D6_M2_ConvergingAcyclicBranch_DoesNotSuppressValidLandingChoice()
        {
            // Exact Codex D6-M2 directed acyclic branch:
            //   0 -> 1 -> (2 or 3) -> 4 -> 5 (converging DAG dead end of max length 4!)
            //   0 -> 6 -> 7 -> 8 -> 9 -> 10  (valid terminal 10 at exact length 5!)
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 6 }),
                new LandNodeSnapshot(1, new[] { 2, 3 }),
                new LandNodeSnapshot(2, new[] { 4 }),
                new LandNodeSnapshot(3, new[] { 4 }),
                new LandNodeSnapshot(4, new[] { 5 }),
                new LandNodeSnapshot(5, Array.Empty<int>()),
                new LandNodeSnapshot(6, new[] { 7 }),
                new LandNodeSnapshot(7, new[] { 8 }),
                new LandNodeSnapshot(8, new[] { 9 }),
                new LandNodeSnapshot(9, new[] { 10 }),
                new LandNodeSnapshot(10, Array.Empty<int>()),
            });

            Assert.False(LandingChoiceResolver.HasAnyNonBacktrackingWalk(board, standLandId: 0, firstEdge: 1, canStep: 5));
            Assert.True(LandingChoiceResolver.HasAnyNonBacktrackingWalk(board, standLandId: 0, firstEdge: 6, canStep: 5));

            var leafPaths = new List<IReadOnlyList<int>>
            {
                new[] { 0, 6, 7, 8, 9, 10 }
            };
            var resolved = LandingChoiceResolver.ResolveFromSearchPaths(
                board,
                standLandId: 0,
                canStep: 5,
                enabledFirstEdges: new[] { 1, 6 },
                searchLeafPaths: leafPaths,
                out bool mismatchedGen);

            Assert.False(mismatchedGen);
            Assert.Single(resolved);
            Assert.Equal(10, resolved[0]);
        }

        [Fact]
        public void D6_L1_GuaranteedCombinedHitWithLaterRedirectedAttacker_SuppressesReductionWording()
        {
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0, 2, 6 }),
                new LandNodeSnapshot(2, new[] { 1, 3 }),
                new LandNodeSnapshot(3, new[] { 2 }),
                new LandNodeSnapshot(6, new[] { 1, 4 }),
                new LandNodeSnapshot(4, new[] { 6, 5 }),
                new LandNodeSnapshot(5, new[] { 4 }),
            });
            var players = new List<TrackedPlayer>
            {
                MakePlayer(10, 0, "Local", 1),
                MakePlayer(20, 1, "MarkedT1", 2, markedProblemStudent: true),
                MakePlayer(30, 2, "CloseT2", 5),
            };
            var m1 = MakeMonster(701, "守卫A", 1005, 0, rank: 1);
            var m2 = MakeMonster(702, "小怪B", 1005, 3, rank: 2);
            var m3 = MakeMonster(703, "学院安全官C", 1018, 4, rank: 3, fromLandId: 6, addMove: 1, chasesProblemStudent: true);

            var res = LandingThreatPredictor.EvaluateCandidates(
                board,
                new[] { m1, m2, m3 },
                players,
                localPlayerId: 10,
                candidateLandIds: new[] { 1 });

            var s = res[0];
            Assert.True(s.HasEarlierCombatReduction);
            Assert.True(s.IsAnyAttackExactCertain);
            Assert.Equal(1.0, s.MinAnyAttackProbability, 6);
            Assert.Contains("综合受击概率：100.00%", s.FormattedCardText);
            Assert.DoesNotContain(">99.99%", s.FormattedCardText);
            Assert.DoesNotContain("最低降至", s.FormattedCardText);
        }
    }
}
