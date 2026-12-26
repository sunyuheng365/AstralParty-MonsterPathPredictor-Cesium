using System;
using System.Linq;
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    public class AuditR1PolishTests
    {
        private static BoardGraph Line(int count) => new BoardGraph(Enumerable.Range(0, count)
            .Select(i => new LandNodeSnapshot(i, new[] { i - 1, i + 1 }.Where(n => n >= 0 && n < count).ToArray())).ToArray());

        // From 0 the guard reaches 7 in seven steps or 11 in two. The other
        // entrances let the Teapot steal crime before the guard chooses at 1.
        private static BoardGraph Fork() => new BoardGraph(Enumerable.Range(0, 24)
            .Select(i => new LandNodeSnapshot(i, i switch
            {
                1 => new[] { 0, 2, 11 },
                >= 0 and < 7 => new[] { i + 1 },
                8 => new[] { 0 },
                16 => new[] { 17 },
                _ => Array.Empty<int>()
            })).ToArray());

        private static TrackedPlayer Player(int id, int tile, int crime = 0, int hp = 10) => new TrackedPlayer
        {
            PlayerId = id, Slot = id - 1, LandId = tile, BornLandId = 0, IsAlive = true,
            IsTargetable = true, CanBeAttacked = true, IsSkillTargetable = true,
            Hp = hp, MaxHp = hp, HasHp = true, HasModityNum = true,
            HasCrimeNum = true, CrimeNum = crime, HasCompleteBuffInventory = true
        };

        private static MonsterState Monster(int id, int hero, int tile, int front = -1, bool restricted = false) =>
            new MonsterState
            {
                MonsterId = id, HeroId = hero, CurrentLandId = tile, TurnStartLandId = tile, FromLandId = -1,
                FrontNodeIds = front >= 0 ? new[] { front } : Array.Empty<int>(),
                ActionOrderRank = id, ActionWeight = id, Hp = 24, MaxHp = 24, HasHp = true,
                IsNormalAggressive = true, InitiatesMovementCombat = front >= 0 && hero != 1040,
                RequiresCrimeTarget = restricted, ActiveSkillCooldownKnown = true, HasCompleteBuffInventory = true,
                DiceMode = front >= 0 ? MonsterDiceMode.StandardUniform1To10 : MonsterDiceMode.ImmovableZero
            };

        private static LandingTileThreatSummary Evaluate(BoardGraph board, MonsterState[] monsters,
            params TrackedPlayer[] party)
        {
            var actor = party.Last();
            return LandingThreatPredictor.EvaluateCandidate(board, monsters, party, actor.PlayerId, actor.LandId,
                8, false, new LandingEvaluationContext { Difficulty = 2, MapId = 82016 });
        }

        private static void AssertBounds(LandingTileThreatSummary s, double min, double max)
        {
            Assert.Equal(min, s.MinAnyAttackProbability, 10);
            Assert.Equal(max, s.AnyAttackProbability, 10);
            Assert.Equal(min, s.ExpectedAttackCountMin, 10);
            Assert.Equal(max, s.ExpectedAttackCount, 10);
        }

        [Fact]
        public void R1_1_CrimePlacementWideningReachesJointBounds()
        {
            var lure = Player(1, -1);
            lure.CanBeAttacked = false;
            var other = Player(2, -1);
            var actor = Player(3, 3);
            actor.IsTargetable = false;
            var monsters = new[] { Monster(10, 1067, 23), Monster(11, 1068, 0, 1, true) };
            var board = Fork();
            var unknown = Evaluate(board, monsters, lure, other, actor);
            lure.LandId = 2;
            other.LandId = 23;
            var placed = Evaluate(board, monsters, lure, other, actor);
            Assert.Equal(.8, placed.AnyAttackProbability, 10);
            Assert.Equal(.8, Assert.Single(unknown.Entries).AttackProbability, 10);
            AssertBounds(unknown, 0, .8);
        }

        [Fact]
        public void R1_2_StationaryGuardKeepsCrimeConditionedMiss()
        {
            var guard = Monster(12, 1068, 9, 8, true);
            guard.ExtraAddMovePoint = -10;
            var monsters = new[] { Monster(10, 1069, 3, 4), Monster(11, 1043, 11), guard };
            LandingTileThreatSummary Probe() => Evaluate(Line(13), monsters, Player(1, 8, 1));
            guard.HasSwallowHasteBuff = true;
            AssertBounds(Probe(), .6, .6);
            guard.HasSwallowHasteBuff = false;
            AssertBounds(Probe(), .68, .68);
            guard.HasCompleteBuffInventory = false;
            AssertBounds(Probe(), .6, .68);
        }

        [Fact]
        public void R1_3_GateQualifiesUnreadablePinataFacing()
        {
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(1, new[] { 2, 3, 4 }), new LandNodeSnapshot(2, Array.Empty<int>()),
                new LandNodeSnapshot(3, Array.Empty<int>()), new LandNodeSnapshot(4, Array.Empty<int>())
            });
            var pinata = Monster(10, 1040, 1, 3);
            var target = Monster(11, 1002, 3);
            target.HasActedThisRound = true;
            LandingTileThreatSummary Probe() => AssaultGateRiskPlanner.EvaluateMonsters(
                board, new[] { pinata, target }, new[] { Player(1, 4) }, 1, new long[] { 11 })[11];
            var facing = Probe();
            Assert.Equal(2, facing.TotalDirectDamageMin);
            Assert.Equal(LandingThreatSeverity.Medium, facing.Severity);
            pinata.FrontNodeIds = Array.Empty<int>();
            Assert.Equal(LandingThreatSeverity.Uncertain, Probe().Severity);
            pinata.FrontNodeIds = new[] { 2 };
            Assert.True(Probe().IsSafe);
        }

        [Fact]
        public void R1_5_UnreachableOriginalCrimeMaskLeavesEarlierUnionExact()
        {
            var a = Monster(10, 1068, 2, 3);
            var b = Monster(11, 1068, 2, 3);
            a.ExtraAddMovePoint = b.ExtraAddMovePoint = -2;
            var guard = Monster(13, 1068, 0, 1, true);
            var team = new[] { Player(1, 0, 1), Player(2, 11, 1), Player(3, 7, 1) };
            var board = Fork();
            Assert.NotEmpty(Evaluate(board, new[] { guard }, team).Entries);
            var s = Evaluate(board, new[] { a, b, Monster(12, 1069, 8, 0), guard }, team);
            Assert.Equal(2, s.Entries.Count);
            Assert.False(s.HasUnresolvedThreats);
            Assert.Equal(.64, s.MinAnyAttackProbability, 10);
            Assert.Equal(.64, s.AnyAttackProbability, 10);
            Assert.Equal(.8, s.ExpectedAttackCountMin, 10);
            Assert.Equal(.8, s.ExpectedAttackCount, 10);
            Assert.Equal(LandingThreatSeverity.Medium, s.Severity);
        }

        [Fact]
        public void R1_6_EarlierSeatPreservesSwallowLowerBound()
        {
            var guard = Monster(11, 1068, 1, 2);
            guard.ExtraAddMovePoint = 2;
            guard.HasCompleteBuffInventory = false;
            var s = Evaluate(Line(15), new[] { Monster(10, 1043, 0), guard }, Player(1, 11), Player(2, 11));
            var entry = Assert.Single(s.Entries);
            Assert.Equal(.3, entry.MinAttackProbabilityAcrossReachableStates, 10);
            Assert.Equal(.5, entry.AttackProbability, 10);
            AssertBounds(s, .3, .5);
        }

        [Theory]
        [InlineData(14, .8)]
        [InlineData(11, .5)]
        public void R1_7_UncertainTeapotHasteKeepsTheftOnHitOnly(int tile, double guardMin)
        {
            var pot = Monster(11, 1069, 1, 2);
            pot.ExtraAddMovePoint = 2;
            var monsters = new[] { Monster(10, 1043, 0), pot, Monster(12, 1068, tile - 1, tile, true) };
            LandingTileThreatSummary Probe() => Evaluate(Line(15), monsters, Player(1, tile, 1));
            pot.HasSwallowHasteBuff = true;
            AssertBounds(Probe(), 1, 1);
            pot.HasSwallowHasteBuff = false;
            AssertBounds(Probe(), 1, 1);
            pot.HasCompleteBuffInventory = false;
            var s = Probe();
            AssertBounds(s, 1, 1);
            Assert.True(s.IsAnyAttackExactCertain);
            Assert.Equal(guardMin, s.Entries.Single(e => e.MonsterId == 12).MinAttackProbabilityAcrossReachableStates, 10);
        }

        [Fact]
        public void R1_8_TeapotStealsFromEverySeatBeforeActor()
        {
            var team = new[] { Player(1, 17), Player(2, 17, 1), Player(3, 17, 2) };
            team[0].BornLandId = team[1].BornLandId = 11;
            team[2].BornLandId = 7;
            var s = Evaluate(Fork(), new[] { Monster(10, 1069, 16, 17), Monster(11, 1045, 17),
                Monster(12, 1068, 0, 1, true) }, team);
            var guard = s.Entries.Single(e => e.MonsterId == 12);
            Assert.Equal(.4, guard.AttackProbability, 10);
            Assert.Equal(.4, guard.MinAttackProbabilityAcrossReachableStates, 10);
            Assert.Equal(1.4, s.ExpectedAttackCountMin, 10);
            Assert.Equal(1.4, s.ExpectedAttackCount, 10);
        }

        [Fact]
        public void R1_9_GatePreservesDuelWarningAlongsideIndependentAttacker()
        {
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(1, new[] { 2, 3 }), new LandNodeSnapshot(2, new[] { 3, 1 }),
                new LandNodeSnapshot(3, new[] { 1, 2 }), new LandNodeSnapshot(4, new[] { 1 })
            });
            var guard = Monster(10, 1068, 1, 2, true);
            guard.FromLandId = 3;
            var attacker = Monster(11, 1068, 4, 1);
            attacker.ExtraAddMovePoint = -8;
            var blocker = Player(2, 2);
            LandingTileThreatSummary Probe() => AssaultGateRiskPlanner.EvaluateMonsters(board,
                new[] { guard, attacker }, new[] { Player(1, 3), blocker }, 1, new long[] { 10 })[10];
            Assert.False(Probe().HasUnresolvedThreats);
            blocker.HasCompleteBuffInventory = false;
            var s = Probe();
            Assert.Equal(.2, s.AnyAttackProbability, 10);
            Assert.True(s.HasUnresolvedThreats);
            blocker.HasCompleteBuffInventory = true;
            blocker.CanBeAttacked = false;
            guard.RequiresCrimeTarget = false;
            Assert.Equal(.84, Probe().AnyAttackProbability, 10);
        }

        [Fact]
        public void R1_10_UnknownBornIncludesPinataReverseTaunt()
        {
            var pinata = Monster(11, 1040, 100, 101);
            pinata.IsTaunted = true;
            pinata.TauntTargetPlayerId = 2;
            pinata.FromLandId = 99;
            var actor = Player(1, 1, hp: 20);
            var board = Line(257);
            var monsters = new[] { Monster(10, 1045, 0), pinata };
            actor.BornLandId = 99;
            var known = Evaluate(board, monsters, Player(2, 99), actor);
            Assert.Equal(4, known.TotalDirectDamageMax);
            actor.BornLandId = -1;
            var unknown = Evaluate(board, monsters, Player(2, 99), actor);
            Assert.Equal(known.TotalDirectDamageMax, unknown.TotalDirectDamageMax);
            Assert.Equal(2, unknown.TotalDirectDamageMin);
        }

        [Fact]
        public void R1_11_DistantCranesDoNotOverflowCrimeHistories()
        {
            var actor = Player(1, 8, 1, 17);
            var partner = Player(2, 9);
            partner.HeroId = 306;
            var monsters = new[] { Monster(10, 1069, 3, 4), Monster(11, 1045, 28),
                Monster(12, 1045, 29), Monster(13, 1068, 4, 5, true) };
            foreach (bool buff in new[] { false, true })
            {
                actor.HasPartner306ReduceBuff = buff;
                var s = Evaluate(Line(30), monsters, partner, actor);
                Assert.False(s.HasUnresolvedThreats);
                AssertBounds(s, .88, .88);
            }
        }

        [Theory]
        [InlineData(9, 12, 1)]  // Only the holders are hit.
        [InlineData(1, 2, 1)]   // Both partner positions grant the reduction.
        [InlineData(1, 12, 4)]  // Each holder can be hit before or after the partner.
        public void R1_11_CraneKeepsOnlyDistinctDamageOutcomes(int tile, int born, int expectedCount)
        {
            var actor = Player(1, 2);
            var other = Player(2, 3);
            actor.HasPartner306ReduceBuff = other.HasPartner306ReduceBuff = true;
            var partner = Player(3, tile);
            partner.HeroId = 306;
            partner.BornLandId = born;
            var ctx = LandingDirectDamageSimulator.CreateContext(Line(15), actor, 2, LandingCandidateKind.Terminal,
                new[] { other, partner }, 2, 82016, null, suppressLandTypeEffects: true);
            LandingDirectDamageSimulator.AdvanceOneMonster(ctx, 0, Monster(10, 1045, 0), "Crane",
                new[] { actor, other, partner });
            Assert.False(ctx.FrontierOverflowUnresolved);
            Assert.Equal(expectedCount, ctx.Frontier.Count);
            Assert.Equal(expectedCount, ctx.Frontier.Select(h => (h.Players[0].MinHp, h.Players[1].MinHp)).Distinct().Count());
            Assert.Equal(1, ctx.Frontier.Sum(h => h.ProbabilityWeight), 10);
            Assert.All(ctx.Frontier, h => Assert.Equal(1, h.StochasticProb));
        }

        [Fact]
        public void R1_11_OnlyHolderOrderRelativeToPartnerMatters()
        {
            // Five victims yield 120 permutations but only 16 different damage vectors.
            var partner = Player(1, 1);
            partner.HeroId = 306;
            partner.BornLandId = 12;
            var holders = Enumerable.Range(2, 4).Select(i => Player(i, 2)).ToArray();
            foreach (var holder in holders) holder.HasPartner306ReduceBuff = true;
            var ctx = LandingDirectDamageSimulator.CreateContext(Line(15), partner, 1, LandingCandidateKind.Terminal,
                holders, 2, 82016, null, suppressLandTypeEffects: true);
            LandingDirectDamageSimulator.AdvanceOneMonster(ctx, 0, Monster(10, 1045, 0), "Crane",
                holders.Prepend(partner).ToArray());
            Assert.False(ctx.FrontierOverflowUnresolved);
            Assert.Equal(16, ctx.Frontier.Count);
            Assert.Equal(16, ctx.Frontier.Select(h => (h.Players[1].MinHp, h.Players[2].MinHp,
                h.Players[3].MinHp, h.Players[4].MinHp)).Distinct().Count());
            Assert.Equal(1, ctx.Frontier.Sum(h => h.ProbabilityWeight), 10);
        }

        [Fact]
        public void R1_11_EquivalentPartnerReductionsShareOneOutcome()
        {
            var actor = Player(1, 3);
            actor.HasPartner306ReduceBuff = true;
            var partners = new[] { Player(2, 1), Player(3, 2) };
            foreach (var partner in partners)
            {
                partner.HeroId = 306;
                partner.BornLandId = 12;
            }
            var ctx = LandingDirectDamageSimulator.CreateContext(Line(15), actor, 3, LandingCandidateKind.Terminal,
                partners, 2, 82016, null, suppressLandTypeEffects: true);
            LandingDirectDamageSimulator.AdvanceOneMonster(ctx, 0, Monster(10, 1045, 0), "Crane",
                partners.Prepend(actor).ToArray());
            Assert.Equal(new[] { 8, 9 }, ctx.Frontier.Select(h => h.Players[0].MinHp).OrderBy(hp => hp));
            Assert.Equal(1, ctx.Frontier.Sum(h => h.ProbabilityWeight), 10);
            Assert.All(ctx.Frontier, h => Assert.Equal(1, h.StochasticProb));
        }
    }
}
