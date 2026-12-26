using System;
using System.Collections.Generic;
using System.Linq;
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    public class AuditW6CoreThreatPathTests
    {
        private static BoardGraph Graph(params (int Id, int[] Next)[] nodes) =>
            new BoardGraph(nodes.Select(n => new LandNodeSnapshot(n.Id, n.Next)).ToArray());

        private static BoardGraph Line(int count) => new BoardGraph(Enumerable.Range(0, count)
            .Select(i => new LandNodeSnapshot(i, new[] { i - 1, i + 1 }.Where(n => n >= 0 && n < count).ToArray())).ToArray());

        private static TrackedPlayer Player(int id, int tile, int hp = 10, int crime = 0) => new TrackedPlayer
        {
            PlayerId = id, Slot = id - 1, LandId = tile, BornLandId = 0, IsAlive = true,
            IsTargetable = true, CanBeAttacked = true, IsSkillTargetable = true,
            Hp = hp, MaxHp = Math.Max(10, hp), HasHp = true, HasModityNum = true,
            HasCrimeNum = true, CrimeNum = crime, HasCompleteBuffInventory = true
        };

        private static MonsterState Monster(int id, int hero, int tile, int front = -1, bool restricted = false) =>
            new MonsterState
            {
                MonsterId = id, HeroId = hero, CurrentLandId = tile, TurnStartLandId = tile, FromLandId = -1,
                FrontNodeIds = front >= 0 ? new[] { front } : Array.Empty<int>(),
                ActionOrderRank = id, ActionWeight = id, Hp = 24, MaxHp = 24, HasHp = true,
                IsNormalAggressive = true, InitiatesMovementCombat = front >= 0, RequiresCrimeTarget = restricted,
                DiceMode = front >= 0 ? MonsterDiceMode.StandardUniform1To10 : MonsterDiceMode.ImmovableZero,
                ActiveSkillCooldownKnown = true, HasCompleteBuffInventory = true
            };

        [Fact]
        public void S01_5_StoppedDirectedForkRetainsRedPriority()
        {
            var board = Graph((0, new[] { 5 }), (5, new[] { 4, 6 }), (4, new[] { 5 }), (6, new[] { 5 }));
            var m = Monster(100, 1068, 5, 4);
            m.FromLandId = 0;
            m.FrontNodeIds = new[] { 4, 6 };
            var players = new[] { Player(1, 6) };
            var edge = Assert.Single(MonsterPathEngine.Plan(board, m, players, new PlanOptions { MaxSteps = 1 }).Edges);
            Assert.Equal(4, edge.ToLandId);
            Assert.Equal(1, edge.Probability);
            Assert.Empty(MonsterPathEngine.ComputeFirstContactForLanding(board, m, players, 1, 6, 1).TargetHits);
            m.FromLandId = -1;
            Assert.False(MonsterPathEngine.IsForkForFirstStep(board, m));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void S01_6_OrdinaryEncounterStopsOnRefresh(bool theft)
        {
            var m = Monster(100, 1068, 3, 4);
            m.IsThief = theft;
            var players = new[] { Player(1, 4) };
            players[0].Gold = 10;
            var options = new PlanOptions { MaxSteps = 3, PostCombatMode = PostCombatMode.StopAtFirstCombat };
            var board = Line(7);
            var approach = MonsterPathEngine.Plan(board, m, players, options);
            Assert.Equal(4, Assert.Single(approach.Endpoints).LandId);
            m.CurrentLandId = 4;
            m.FromLandId = 3;
            m.IsCurrentlyMovingMidTurn = true;
            var key = MonsterPathEngine.ComputeInputSignature(m, players, options, 1);
            m.HasLaunchedFightThisTurn = true;
            Assert.NotEqual(key, MonsterPathEngine.ComputeInputSignature(m, players, options, 1));
            var refreshed = MonsterPathEngine.Plan(board, m, players, options);
            Assert.Empty(refreshed.Edges);
            var stop = Assert.Single(refreshed.Endpoints);
            Assert.True(stop.StoppedAtCombat);
            Assert.Equal(4, stop.LandId);
            Assert.Equal(0, stop.StepIndex);

            m.HasLaunchedFightThisTurn = false;
            m.EncounterOnCurrentLand = true;
            Assert.Empty(MonsterPathEngine.Plan(board, m, players, options).Edges);
            Assert.NotEqual(key, MonsterPathEngine.ComputeInputSignature(m, players, options, 1));
            m.HasLaunchedFightThisTurn = true;
            m.EncounterOnCurrentLand = false;
            m.CurrentLandId = 5;
            m.FromLandId = 4;
            Assert.Equal(6, Assert.Single(MonsterPathEngine.Plan(board, m, players, options).Edges).ToLandId);
        }

        [Fact]
        public void S01_7_OnlyUnlocked1032Moves()
        {
            var board = Line(14);
            var options = new PlanOptions { MaxSteps = 12 };
            foreach (int hero in new[] { 1031, 1059, 1032 })
            {
                var m = Monster(100, hero, 0, 1);
                m.IsNormalAggressive = false;
                m.DiceMode = MonsterDiceModel.ResolveDiceMode(hero, default);
                Assert.Empty(MonsterPathEngine.Plan(board, m, null, options).Edges);
                if (hero != 1032) continue;
                var key = MonsterPathEngine.ComputeInputSignature(m, null, options, 1);
                var buffs = new LiveBuffMap();
                buffs.ApplyFullReplace(new[] { new LiveBuffEntry(1, 10311102, 0, 0) });
                m.DiceMode = MonsterDiceModel.ResolveDiceMode(hero, buffs.BuildSummary());
                Assert.NotEqual(key, MonsterPathEngine.ComputeInputSignature(m, null, options, 1));
                Assert.Equal(12, MonsterPathEngine.Plan(board, m, null, options).Edges.Count);
            }
        }

        [Fact]
        public void S01_8_PursuitExclusionDoesNotSuppressSteal()
        {
            var board = Graph((25, new[] { 24 }), (24, new[] { 25, 23 }), (23, new[] { 22, 55, 24 }),
                (22, new[] { 23 }), (55, new[] { 23 }));
            var thief = Monster(100, 1068, 24, 23);
            thief.FromLandId = 25;
            thief.IsThief = true;
            var players = new[] { Player(1, 23), Player(2, 55) };
            players[0].Gold = 10;
            players[0].IsTargetable = false;
            players[1].Gold = 15;
            var options = new PlanOptions { MaxSteps = 2, SimulateCombatOnFork = true };
            var plan = MonsterPathEngine.Plan(board, thief, players, options);
            Assert.True(Assert.Single(plan.Combats).IsSteal);
            Assert.Equal(22, Assert.Single(plan.Forks).Exits[0].NextLandId);
            var key = MonsterPathEngine.ComputeInputSignature(thief, players, options, 1);
            players[0].IsSkillTargetable = false;
            Assert.NotEqual(key, MonsterPathEngine.ComputeInputSignature(thief, players, options, 1));
            Assert.Equal(55, Assert.Single(MonsterPathEngine.Plan(board, thief, players, options).Forks).Exits[0].NextLandId);
            players[0].IsSkillTargetable = true;
            players[0].Gold = 0;
            Assert.Equal(55, Assert.Single(MonsterPathEngine.Plan(board, thief, players, options).Forks).Exits[0].NextLandId);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void S01_9_RoutingOverrideRecordsBothExits(bool taunt)
        {
            var board = Graph((0, new[] { 1, 2 }), (1, new[] { 3 }), (2, new[] { 3 }), (3, Array.Empty<int>()));
            var m = Monster(100, 1018, 0, 1);
            m.IsTaunted = taunt;
            m.TauntTargetPlayerId = taunt ? 1 : 0;
            m.ChasesProblemStudent = !taunt;
            var p = Player(1, 3);
            p.HasProblemStudentMark = !taunt;
            var plan = MonsterPathEngine.Plan(board, m, new[] { p }, new PlanOptions { MaxSteps = 1 });
            var exits = Assert.Single(plan.Forks).Exits;
            Assert.Equal(2, exits.Count);
            Assert.All(exits, e => Assert.Equal(.5, e.ConditionalProbability));
            Assert.Equal(1, exits.Sum(e => e.CumulativeProbability));
        }

        private static BoardGraph CrimeFork() => Graph(
            (0, new[] { 100 }), (100, new[] { 0, 2, 11 }), (2, new[] { 3 }), (3, new[] { 4 }),
            (4, new[] { 5 }), (5, new[] { 6 }), (6, new[] { 7 }), (7, Array.Empty<int>()), (11, Array.Empty<int>()),
            (20, new[] { 21 }), (21, new[] { 22 }), (22, new[] { 23 }), (23, new[] { 24 }), (24, new[] { 25 }),
            (25, new[] { 26 }), (26, new[] { 27 }), (27, new[] { 11 }),
            (30, new[] { 31, 41 }), (31, new[] { 32 }), (32, new[] { 33 }), (33, new[] { 34 }), (34, new[] { 7 }),
            (41, new[] { 42 }), (42, new[] { 43 }), (43, new[] { 44 }), (44, new[] { 45 }), (45, new[] { 46 }),
            (46, new[] { 11 }), (50, new[] { 51 }), (51, new[] { 50, 3, 11 }));

        private static LandingTileThreatSummary Evaluate(BoardGraph board, MonsterState[] monsters,
            TrackedPlayer[] players, int actor = 1, int difficulty = 2, LandingEvaluationContext context = null)
        {
            var summary = LandingThreatPredictor.EvaluateCandidate(board, monsters, players, actor,
                players.Single(p => p.PlayerId == actor).LandId, 8, false,
                context ?? new LandingEvaluationContext { Difficulty = difficulty, MapId = 82016 });
            Assert.InRange(summary.MinAnyAttackProbability, 0, summary.AnyAttackProbability + 1e-12);
            Assert.InRange(summary.AnyAttackProbability, 0, 1);
            Assert.True(summary.AnyAttackProbability <= summary.Entries.Sum(e => e.AttackProbability) + 1e-10);
            Assert.InRange(summary.ExpectedAttackCountMin, 0, summary.ExpectedAttackCount + 1e-10);
            foreach (var e in summary.Entries)
            {
                Assert.InRange(e.MinAttackProbabilityAcrossReachableStates, 0, e.AttackProbability + 1e-12);
                Assert.InRange(e.AttackProbability, 0, 1);
            }
            return summary;
        }

        [Fact]
        public void S02_3_GateChecksCrimeTogetherWithUnreadableFacing()
        {
            var board = Graph((1, new[] { 2, 3, 4 }), (2, Array.Empty<int>()), (3, Array.Empty<int>()), (4, Array.Empty<int>()));
            var m = Monster(10, 1068, 1, 2, true);
            m.FrontNodeIds = Array.Empty<int>();
            var target = Monster(11, 1002, 3);
            target.HasActedThisRound = true;
            var p = Player(1, 4);
            p.HasCrimeNum = false;
            LandingTileThreatSummary Probe() => AssaultGateRiskPlanner.EvaluateMonsters(
                board, new[] { m, target }, new[] { p }, 1, new long[] { 11 })[11];
            Assert.Equal(LandingThreatSeverity.Uncertain, Probe().Severity);
            p.HasCrimeNum = true;
            p.CrimeNum = 1;
            m.FrontNodeIds = new[] { 3 };
            Assert.Equal(LandingThreatSeverity.High, Probe().Severity);
        }

        [Fact]
        public void S02_4_StealthedTeammatesCrimeCanRedirectGuard()
        {
            var m = Monster(10, 1068, 50, 51, true);
            var target = Monster(11, 1002, 7);
            target.HasActedThisRound = true;
            var p = Player(1, 3);
            p.HasCrimeNum = false;
            p.CanBeAttacked = false;
            var party = new[] { p, Player(2, 7, crime: 1), Player(3, 11, crime: 1) };
            LandingTileThreatSummary Probe() => AssaultGateRiskPlanner.EvaluateMonsters(
                CrimeFork(), new[] { m, target }, party, 2, new long[] { 11 })[11];
            Assert.Equal(LandingThreatSeverity.Uncertain, Probe().Severity);
            p.HasCrimeNum = true;
            Assert.Equal(LandingThreatSeverity.Safe, Probe().Severity);
            p.CrimeNum = 1;
            Assert.Equal(.5, Probe().AnyAttackProbability, 10);
        }

        [Fact]
        public void S03_1_DuelUnlockRetainsBlockerUncertainty()
        {
            var board = Graph((1, new[] { 2, 3 }), (2, new[] { 3, 1 }), (3, new[] { 1, 2 }));
            var m = Monster(10, 1068, 1, 2, true);
            m.FromLandId = 3;
            var blocker = Player(2, 2);
            LandingTileThreatSummary Probe() => AssaultGateRiskPlanner.EvaluateMonsters(
                board, new[] { m }, new[] { Player(1, 3), blocker }, 1, new long[] { 10 })[10];
            Assert.Equal(LandingThreatSeverity.Safe, Probe().Severity);
            blocker.HasCompleteBuffInventory = false;
            Assert.Equal(LandingThreatSeverity.Uncertain, Probe().Severity);
        }

        [Fact]
        public void S03_2_UncertainSwallowHasteIncludesOnlyReachableBranch()
        {
            var guard = Monster(11, 1068, 1, 2);
            guard.ExtraAddMovePoint = 2;
            guard.HasCompleteBuffInventory = false;
            LandingTileThreatSummary Probe() => Evaluate(Line(15), new[] { Monster(10, 1043, 0), guard },
                new[] { Player(1, 14) }, difficulty: 1);
            var s = Probe();
            Assert.False(s.IsSafe);
            var entry = Assert.Single(s.Entries);
            Assert.Equal(0, entry.MinAttackProbabilityAcrossReachableStates);
            Assert.Equal(.20, entry.AttackProbability, 10);
            Assert.Equal(0, s.MinAnyAttackProbability);
            Assert.Equal(.20, s.AnyAttackProbability, 10);
            guard.HasCompleteBuffInventory = true;
            guard.HasSwallowHasteBuff = true;
            Assert.Empty(Probe().Entries);
            guard.HasSwallowHasteBuff = false;
            Assert.Equal(.20, Probe().MinAnyAttackProbability, 10);
        }

        [Fact]
        public void S04_2_CraneAndJellyOutcomesAreIndependentOfPerspective()
        {
            var board = Line(16);
            var partner = Player(1, 1);
            partner.HeroId = 306;
            partner.BornLandId = 12;
            var holder = Player(2, 2);
            holder.HasPartner306ReduceBuff = true;
            holder.BornLandId = 13;
            var crane = Monster(10, 1045, 0);
            var jelly = Monster(11, 1022, 1);
            foreach (var actor in new[] { partner, holder })
            {
                var other = actor == partner ? holder : partner;
                var ctx = LandingDirectDamageSimulator.CreateContext(board, actor, actor.LandId,
                    LandingCandidateKind.Terminal, new[] { other }, 2, 82016, null, suppressLandTypeEffects: true);
                var party = new[] { actor, other };
                LandingDirectDamageSimulator.AdvanceOneMonster(ctx, 0, crane, "Crane", party);
                int i = actor == partner ? 0 : 1;
                Assert.All(ctx.Frontier, h => Assert.Equal((8, 8), (h.Players[i].MinHp, h.Players[i].MaxHp)));
                Assert.Equal(new[] { 8, 9 }, ctx.Frontier.Select(h => h.Players[1 - i].MinHp).OrderBy(h => h));
                LandingDirectDamageSimulator.AdvanceOneMonster(ctx, 1, jelly, "Jelly", party);
                Assert.All(ctx.Frontier, h =>
                {
                    var hp = (h.Players[i].MaxHp, h.Players[1 - i].MaxHp);
                    Assert.Contains(hp, new[] { (5, 8), (8, 7) });
                });
                var entry = LandingDirectDamageSimulator.FinalizeResult(ctx).Entries.Single(e => e.MonsterId == 11);
                Assert.Equal(0, entry.HitProbabilityMin);
                Assert.Equal(1, entry.HitProbabilityMax);
            }
        }

        [Fact]
        public void S04_3_RepeatedMageHitsKeepCrimeAndRemainingHpCorrelated()
        {
            var board = Line(14);
            var mages = new[] { Monster(10, 1076, 0), Monster(11, 1076, 0) };
            var actor = Player(1, 12, 9);
            var party = new[] { actor, Player(2, 13, 8) };
            var known = Enumerable.Range(0, 7).Select(crime =>
            {
                actor.CrimeNum = crime;
                return Evaluate(board, mages, party);
            }).ToArray();
            actor.CrimeNum = 0;
            actor.HasCrimeNum = false;
            var s = Evaluate(board, mages, party);
            Assert.Equal(known.Min(r => r.TotalDirectDamageMin), s.TotalDirectDamageMin);
            Assert.Equal(known.Max(r => r.TotalDirectDamageMax), s.TotalDirectDamageMax);
            Assert.Equal(6, s.TotalDirectDamageMax);
            var second = s.DirectDamageEntries.Single(e => e.MonsterId == 11);
            Assert.Equal((1, 1), (second.MinDamage, second.MaxDamage));
            Assert.Equal(0, second.HitProbabilityMin);
            Assert.Equal(.5, second.HitProbabilityMax, 10);
        }

        [Fact]
        public void S04_6_ContestedHealHasOnlyTwoHpOutcomes()
        {
            var board = Line(14);
            var actor = Player(1, 12, 5);
            actor.SkillDamageExtraFlatReduction = 2;
            var other = Player(2, 13, 6);
            var context = new LandingEvaluationContext
            {
                Difficulty = 2, MapId = 82016,
                TileStops = new Dictionary<int, TileStopFlags> { [12] = TileStopFlags.ForcedRoadblock },
                TileLandTypes = new Dictionary<int, int> { [12] = LandingEvaluationContext.LandTypeHeal }
            };
            var ctx = LandingDirectDamageSimulator.CreateContext(board, actor, 12, LandingCandidateKind.Terminal,
                new[] { other }, 2, 82016, null, context.TileStops, tileLandTypes: context.TileLandTypes);
            Assert.Equal(new[] { 5, 7 }, ctx.Frontier.Select(h => h.Players[0].MinHp).OrderBy(h => h));
            var s = Evaluate(board, new[] { Monster(10, 1022, 0), Monster(11, 1022, 0) },
                new[] { actor, other }, context: context);
            var second = s.DirectDamageEntries.Single(e => e.MonsterId == 11);
            Assert.True(second.HasExactHitProbability);
            Assert.Equal(1, second.HitProbabilityMin);
        }

        [Fact]
        public void S04_7_MissedGawuCannotReuseAttentionWithoutBear()
        {
            var actor = Player(1, 4);
            actor.HasCompleteBuffInventory = false;
            var first = Monster(10, 1071, 0);
            var second = Monster(12, 1071, 0);
            var s = Evaluate(Line(6), new[] { first, second }, new[] { actor }, difficulty: 1);
            Assert.Equal(10, Assert.Single(s.DirectDamageEntries).MonsterId);
            var withBear = Evaluate(Line(6), new[] { first, Monster(11, 1073, 0), second },
                new[] { actor }, difficulty: 1);
            Assert.Contains(withBear.DirectDamageEntries, e => e.MonsterId == 12);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void S02_1_UnrelatedMageOverflowCannotDecoupleMovementHits(bool withMage)
        {
            var team = new[] { Player(1, 8, 11, 1), Player(2, 9, 12), Player(3, 9, 12), Player(4, 9, 12) };
            var monsters = new List<MonsterState> { Monster(10, 1069, 3, 4), Monster(11, 1068, 4, 5, true) };
            if (withMage) monsters.Add(Monster(12, 1076, 20));
            var s = Evaluate(Line(21), monsters.ToArray(), team);
            Assert.Equal(.60, s.Entries.Single(e => e.MonsterId == 10).AttackProbability, 10);
            Assert.Equal(.28, s.Entries.Single(e => e.MonsterId == 11).AttackProbability, 10);
            Assert.Equal(.88, s.AnyAttackProbability, 10);
            Assert.Equal(.88, s.MinAnyAttackProbability, 10);
            Assert.Equal(.88, s.ExpectedAttackCount, 10);
            Assert.Equal(.88, s.ExpectedAttackCountMin, 10);
            Assert.Equal(LandingThreatSeverity.High, s.Severity);
        }

        [Fact]
        public void S02_2_EarlierSeatDoesNotMakeActorsTheftOptional()
        {
            var s = Evaluate(Line(11), new[] { Monster(10, 1069, 7, 8), Monster(11, 1068, 9, 8, true) },
                new[] { Player(1, 8), Player(2, 8, crime: 1) }, actor: 2);
            Assert.Equal(10, Assert.Single(s.Entries).MonsterId);
            Assert.Equal(1, s.AnyAttackProbability);
            Assert.Equal(1, s.MinAnyAttackProbability);
            Assert.True(s.IsAnyAttackExactCertain);
            Assert.Equal(1, s.ExpectedAttackCount);
            Assert.Equal(1, s.ExpectedAttackCountMin);
        }

        [Fact]
        public void S02_5_CrimeWeightsOnlyApplyOncePerDistance()
        {
            var pot = Monster(10, 1069, 30, 31);
            pot.FrontNodeIds = Array.Empty<int>();
            var s = Evaluate(CrimeFork(), new[] { pot, Monster(11, 1068, 2, 3, true) },
                new[] { Player(2, 7, crime: 1), Player(3, 11, crime: 1) }, actor: 2);
            var guard = s.Entries.Single(e => e.MonsterId == 11);
            var d = Assert.Single(guard.DistanceBreakdowns);
            Assert.Equal(5, d.DistanceSteps);
            Assert.Equal(.7, d.PathProbability, 10);
            Assert.Equal(.6, d.RollReachProbability, 10);
            Assert.Equal(.42, d.AttackProbability, 10);
            Assert.Equal(d.PathProbability * d.RollReachProbability, d.AttackProbability, 10);
            Assert.Equal(d.PathProbability, guard.PathProbability, 10);
            Assert.Equal(d.RollReachProbability, guard.RollReachProbability, 10);
            Assert.Equal(d.AttackProbability, guard.AttackProbability, 10);
        }

        [Fact]
        public void S02_6_WardenUpperEndpointIsExactlyAttainable()
        {
            var s = Evaluate(Line(10), new[] { Monster(10, 1067, 1), Monster(11, 1068, 6, 7, true) },
                new[] { Player(1, 7) });
            var guard = Assert.Single(s.Entries);
            Assert.True(guard.BaselineIsExactCertain);
            Assert.False(guard.IsExactCertain);
            Assert.Contains("0.00%~100.00%", LandingThreatPredictor.FormatThreatLine(1, guard));
        }

        [Fact]
        public void S04_4_WardenOverflowKeepsCrimeSharedAcrossPlayers()
        {
            var actor = Player(2, 7, 17);
            actor.HasHp = false;
            var s = Evaluate(CrimeFork(), new[] { Monster(10, 1069, 20, 21), Monster(11, 1067, 20),
                Monster(12, 1068, 50, 51, true) }, new[] { actor, Player(3, 11) }, actor: 2);
            Assert.Empty(s.Entries);
            Assert.Equal(0, s.AnyAttackProbability);
        }

        [Fact]
        public void S04_5_FirstStackedDefenderLosesCrimeInSeatOrder()
        {
            var board = CrimeFork();
            var party = new[] { Player(2, 7, crime: 1), Player(4, 11), Player(3, 11, crime: 1) };
            var s = Evaluate(board, new[] { Monster(10, 1069, 27, 11), Monster(11, 1067, 0, 100, true) },
                party, actor: 2);
            var warden = Assert.Single(s.Entries);
            Assert.Equal(.40, warden.AttackProbability, 10);
            Assert.Equal(.40, warden.MinAttackProbabilityAcrossReachableStates, 10);
            var ctx = LandingDirectDamageSimulator.CreateContext(board, party[0], 7, LandingCandidateKind.Terminal,
                new[] { party[1], party[2] }, 2, 82016, null);
            var encounter = new LandingDirectDamageSimulator.ExternalCombatEncounter(false, 3, 1, firstTeammateMask: 2);
            var world = new LandingDirectDamageSimulator.ExternalCombatWorld(new[] { 7, 11, 11 }, new[] { encounter });
            LandingDirectDamageSimulator.ApplyExternalCombatUncertainty(ctx, new[] { world }, combatAttackerHeroId: 1069);
            var first = Assert.Single(ctx.Frontier).Players[2];
            Assert.Equal((0, 0), (first.CrimeMin, first.CrimeMax));
        }

        private static BoardGraph Ring(int shortcutFrom = 0)
        {
            var nodes = new List<LandNodeSnapshot>();
            for (int i = 0; i < 24; i++)
            {
                var exits = new List<int> { (i + 1) % 24, (i + 23) % 24 };
                if (i == shortcutFrom) exits.Add(12);
                if (i == 12) exits.Add(shortcutFrom);
                nodes.Add(new LandNodeSnapshot(i, exits.ToArray()));
            }
            return new BoardGraph(nodes);
        }

        private static (double Min, double Max) PlacementBounds(BoardGraph board, TrackedPlayer[] players,
            MonsterState[] monsters)
        {
            double lo = 1, hi = 0;
            for (int i = 0; i < board.Count; i++)
            for (int j = 0; j < board.Count; j++)
            {
                players[1].LandId = i;
                players[2].LandId = j;
                var s = Evaluate(board, monsters, players);
                lo = Math.Min(lo, s.MinAnyAttackProbability);
                hi = Math.Max(hi, s.AnyAttackProbability);
            }
            players[1].LandId = players[2].LandId = -1;
            return (lo, hi);
        }

        [Fact]
        public void S03_3_WardenCreatesNewBlockersAcrossAllPlacements()
        {
            var board = Line(24);
            var guard = Monster(11, 1068, 0, 1, true);
            var team = new[] { Player(1, 2, crime: 1), Player(2, -1), Player(3, -1) };
            var s = Evaluate(board, new[] { Monster(10, 1067, 23), guard }, team);
            var entry = Assert.Single(s.Entries);
            Assert.Equal(0, entry.MinAttackProbabilityAcrossReachableStates);
            Assert.Equal(.9, entry.AttackProbability, 10);
            var noCast = PlacementBounds(board, team, new[] { guard });
            foreach (var p in team) p.CrimeNum++;
            var cast = PlacementBounds(board, team, new[] { guard });
            Assert.Equal(Math.Min(noCast.Min, cast.Min), s.MinAnyAttackProbability, 10);
            Assert.Equal(Math.Max(noCast.Max, cast.Max), s.AnyAttackProbability, 10);
        }

        [Fact]
        public void S03_4_IneligibleActorCannotGainSupportFromPlacementBudget()
        {
            var board = Ring();
            var guard = Monster(10, 1068, 0, 1, true);
            guard.FromLandId = 23;
            var team = new[] { Player(1, 1), Player(2, -1, crime: 1), Player(3, -1, crime: 1) };
            var monsters = new[] { guard };
            Assert.Equal(0, PlacementBounds(board, team, monsters).Max);
            Assert.Empty(Evaluate(board, monsters, team).Entries);
            guard.IsTaunted = true;
            guard.TauntTargetPlayerId = 1;
            Assert.Equal(1, PlacementBounds(board, team, monsters).Max);
            Assert.Equal(1, Evaluate(board, monsters, team).AnyAttackProbability);
        }

        [Fact]
        public void S03_5_UnknownBornIncludesReverseHopToTaunter()
        {
            var board = Line(257);
            var actor = Player(1, 1, 20);
            var other = Player(2, 99);
            var guard = Monster(11, 1068, 100, 101);
            guard.IsTaunted = true;
            guard.TauntTargetPlayerId = 2;
            guard.FromLandId = 99;
            var monsters = new[] { Monster(10, 1045, 0), guard };
            double Probe(int born)
            {
                actor.BornLandId = born;
                var s = Evaluate(board, monsters, new[] { actor, other });
                return s.Entries.SingleOrDefault(e => e.MonsterId == 11)?.AttackProbability ?? 0;
            }
            double exactUpper = Enumerable.Range(0, 257).Max(Probe);
            Assert.Equal(1, exactUpper);
            Assert.Equal(exactUpper, Probe(-1));
        }

        [Fact]
        public void S03_6_ForcedFacingExcludesShortcutForEveryPlacement()
        {
            var guard = Monster(10, 1068, 0, 1);
            guard.FromLandId = 23;
            var team = new[] { Player(1, 15), Player(2, -1), Player(3, -1) };
            var monsters = new[] { guard };
            var board = Ring();
            Assert.Equal(0, PlacementBounds(board, team, monsters).Max);
            Assert.Empty(Evaluate(board, monsters, team).Entries);
        }

        [Fact]
        public void S03_6_SyntheticUpperBoundUsesFeasibleDistanceAndRollCeiling()
        {
            var board = Ring(1);
            var guard = Monster(10, 1068, 0, 1);
            guard.FromLandId = 23;
            var lure = Player(1, 2);
            lure.CanBeAttacked = false;
            var team = new[] { lure, Player(2, 15), Player(3, -1), Player(4, -1) };
            var s = Evaluate(board, new[] { guard }, team, actor: 2);
            var entry = Assert.Single(s.Entries);
            Assert.True(entry.HasUnresolvedCombatState);
            Assert.Equal(5, entry.DistanceSteps);
            Assert.Equal(.6, entry.AttackProbability, 10);
            Assert.Equal(entry.AttackProbability, entry.PathProbability * entry.RollReachProbability, 10);
            var bd = Assert.Single(entry.DistanceBreakdowns);
            Assert.Equal(entry.DistanceSteps, bd.DistanceSteps);
            Assert.Equal(entry.AttackProbability, bd.PathProbability * bd.RollReachProbability, 10);
        }

        private static BoardGraph PinataBoard(bool fork)
        {
            var nodes = new List<LandNodeSnapshot>
            {
                new LandNodeSnapshot(0, new[] { 1, 2, 3 }),
                new LandNodeSnapshot(1, Array.Empty<int>()),
                new LandNodeSnapshot(2, Array.Empty<int>())
            };
            for (int i = 3; i < 20; i++)
            {
                var exits = new List<int> { i == 3 ? 0 : i - 1 };
                if (i < 19) exits.Add(i + 1);
                if (fork && i == 5) exits.Add(7);
                nodes.Add(new LandNodeSnapshot(i, exits.ToArray()));
            }
            return new BoardGraph(nodes);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void S04_1_UnsampledPinataVictimCanExposeActorToPirate(bool fork)
        {
            var board = PinataBoard(fork);
            var pot = Monster(10, 1040, 0, 3);
            pot.DiceMode = MonsterDiceMode.FixedFourIgnoreModifiers;
            var monsters = new[] { pot, Monster(11, 1004, 0) };
            var party = new[] { Player(1, 19, 5), Player(2, -1, 1), Player(3, -1, 6) };
            var unknown = Evaluate(board, monsters, party);
            int max = 0, possible = 0;
            for (int i = 0; i < 20; i++)
            for (int j = 0; j < 20; j++)
            {
                party[1].LandId = i;
                party[2].LandId = j;
                var exact = Evaluate(board, monsters, party);
                max = Math.Max(max, exact.TotalDirectDamageMax);
                if (exact.TotalDirectDamageMax > 0) possible++;
            }
            if (!fork) Assert.Equal(80, possible);
            Assert.Equal(4, max);
            Assert.Equal(max, unknown.TotalDirectDamageMax);
            Assert.Contains(unknown.DirectDamageEntries, e => e.MonsterId == 11);
            Assert.False(unknown.IsSafe);
            if (fork) Assert.True(unknown.HasUnresolvedThreats);
        }

        [Fact]
        public void S04_1_PinataOverflowRetainsShieldConsumption()
        {
            var board = PinataBoard(true);
            var party = new[] { Player(1, 19, 5), Player(2, -1, 1), Player(3, -1, 6) };
            party[2].HasSkillDamageInvuln = true;
            var ctx = LandingDirectDamageSimulator.CreateContext(board, party[0], 19, LandingCandidateKind.Terminal,
                party.Skip(1).ToArray(), 2, 82016, null);
            LandingDirectDamageSimulator.AdvanceOneMonster(ctx, 0, Monster(10, 1040, 0, 3), "Pinata", party);
            Assert.True(ctx.FrontierOverflowUnresolved);
            Assert.Equal(1, ctx.Frontier.Sum(h => h.ProbabilityWeight), 10);
            Assert.Contains(ctx.Frontier, h => h.Players[2].ShieldActive);
            Assert.Contains(ctx.Frontier, h => h.Players[2].ShieldConsumed && h.Players[2].MinHp == 6);
        }

        [Fact]
        public void S02_1_MovementAfterOverflowBoundsTheUnionWithoutAssumingIndependence()
        {
            var team = new[] { Player(1, 8, 11, 1), Player(2, 9, 12), Player(3, 9, 12), Player(4, 9, 12) };
            var s = Evaluate(Line(21), new[] { Monster(10, 1069, 3, 4), Monster(11, 1068, 4, 5, true),
                Monster(12, 1076, 20), Monster(13, 1068, 0, 1) }, team);
            Assert.Equal(.3, s.Entries.Single(e => e.MonsterId == 13).AttackProbability, 10);
            Assert.Equal(.88, s.MinAnyAttackProbability, 10);
            Assert.Equal(1, s.AnyAttackProbability);
            Assert.False(s.IsAnyAttackExactCertain);
            Assert.False(s.BaselineAnyAttackIsExactCertain);
            Assert.Equal(1.18, s.ExpectedAttackCount, 10);
        }
    }
}
