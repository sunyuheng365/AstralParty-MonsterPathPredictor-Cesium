using System;
using System.Collections.Generic;
using System.Diagnostics;
using MonsterPathPredictor.Core;
using Xunit;
using Xunit.Abstractions;

namespace MonsterPathPredictor.Tests
{
    /// <summary>
    /// Round 2/6 (v1.4.1) targeted regression tests covering Astra initial audit findings
    /// S1–S6 (large-board / multi-unknown-teammate soundness &amp; computational uncertainty)
    /// and P1 (preview cache-miss latency / allocation regression guard).
    /// </summary>
    public sealed class LandingThreatRound2V141Tests
    {
        private readonly ITestOutputHelper _output;

        public LandingThreatRound2V141Tests(ITestOutputHelper output)
        {
            _output = output;
        }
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

        private static BoardGraph BuildDirectedChainBoard(int count)
        {
            var nodes = new LandNodeSnapshot[count];
            for (int i = 0; i < count; i++)
            {
                nodes[i] = i + 1 < count
                    ? new LandNodeSnapshot(i, new[] { i + 1 })
                    : new LandNodeSnapshot(i, Array.Empty<int>());
            }
            return new BoardGraph(nodes);
        }

        private static TrackedPlayer MakePlayer(
            long id, int slot, int landId,
            int hp = 10, int maxHp = 10, bool hasHp = true,
            bool targetable = true, bool attackable = true, bool skillTargetable = true,
            int bornLandId = -1, int crimeNum = 0)
        {
            return new TrackedPlayer
            {
                PlayerId = id,
                Slot = slot,
                Name = "P" + (slot + 1),
                LandId = landId,
                BornLandId = bornLandId,
                Hp = hp,
                MaxHp = maxHp,
                HasHp = hasHp,
                HasCompleteBuffInventory = true,
                IsAlive = true,
                IsTargetable = targetable,
                CanBeAttacked = attackable,
                IsSkillTargetable = skillTargetable,
                CrimeNum = crimeNum
            };
        }

        private static MonsterState MakeGuard(
            long id, int landId, int rank,
            int fromLandId = -1,
            MonsterDiceMode diceMode = MonsterDiceMode.StandardUniform1To10,
            int heroId = 1002,
            bool requiresCrime = false,
            int extraAddMove = 0)
        {
            return new MonsterState
            {
                MonsterId = id,
                HeroId = heroId,
                Name = "Guard" + id,
                DisplayName = "Guard" + id,
                CurrentLandId = landId,
                FromLandId = fromLandId,
                Hp = 10,
                MaxHp = 10,
                HasHp = true,
                HasCompleteBuffInventory = true,
                IsNormalAggressive = true,
                InitiatesMovementCombat = true,
                RequiresCrimeTarget = requiresCrime,
                DiceMode = diceMode,
                ExtraAddMovePoint = extraAddMove,
                ActionOrderRank = rank,
                ActionWeight = Math.Max(1, 100 - rank),
                SpawnSequence = rank
            };
        }

        [Fact]
        public void V14_R2_S6_PostCapReachableEncounterIsNeverMarkedSafe()
        {
            // S6: Directed chain 0 -> 1 -> ... -> 4097; Guard@0 with ExtraAddMovePoint=4096 reaches P1@4097 post-4096-step-cap.
            var chain = BuildDirectedChainBoard(4098);
            var p1 = MakePlayer(1, 0, 4097);
            var g0 = MakeGuard(2601, landId: 0, rank: 1, extraAddMove: 4096);

            var res = LandingThreatPredictor.EvaluateCandidate(
                chain, new[] { g0 }, new[] { p1 }, 1, candidateLandId: 4097,
                context: new LandingEvaluationContext { Difficulty = 4 });

            Assert.True(res.HasUnresolvedThreats);
            Assert.False(res.IsSafe);
            Assert.Equal(LandingThreatSeverity.Uncertain, res.Severity);
            Assert.DoesNotContain("安全", res.FormattedCardText);
            Assert.Contains("待确认", res.FormattedCardText);
            string badge = LandingBadgeFormatter.FormatCompactTileBadge(1, res);
            Assert.DoesNotContain("安全", badge);
            Assert.Contains("待确认", badge);

            // Also verify unresolved computational flag survives single-exit portal reprojection!
            var resPortal = LandingThreatPredictor.EvaluateCandidate(
                chain, new[] { g0 }, new[] { p1 }, 1, candidateLandId: 4096,
                context: new LandingEvaluationContext
                {
                    Difficulty = 4,
                    TileLandTypes = new Dictionary<int, int>
                    {
                        [4096] = LandingEvaluationContext.LandTypePortal,
                        [4097] = LandingEvaluationContext.LandTypePortal
                    }
                });
            Assert.True(resPortal.HasUnresolvedThreats);
            Assert.False(resPortal.IsSafe);
            Assert.DoesNotContain("安全", resPortal.FormattedCardText);
        }

        [Fact]
        public void V14_R2_P1_LargeBoardPreviewCacheMissAndCandidateSwitchAreFastAndLowAlloc()
        {
            // P1: Exact Astra benchmark fixture — 120-tile line, portals {4,6,8}, P1@5, P2 unplaced unknown HP (MaxHp=25),
            // P3 unplaced 4 HP, Firecracker@2 (ATK 2), Guard@0, Guard@8 (facing 7), Collector Bear@7.
            var line120 = BuildLineBoard(120);
            var p1 = MakePlayer(1, 0, 5, hp: 10, maxHp: 10);
            var p2 = MakePlayer(2, 1, -1, hp: 0, maxHp: 25, hasHp: false);
            var p3 = MakePlayer(3, 2, -1, hp: 4, maxHp: 10, hasHp: true);
            var fc2 = new MonsterState
            {
                MonsterId = 2701, HeroId = MonsterDiceModel.HeroIdFirecracker_1016, Name = "FC2", DisplayName = "FC2",
                CurrentLandId = 2, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                HasLiveAttack = true, LiveAttack = 2, ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = 1, ActionWeight = 40, SpawnSequence = 1
            };
            var g0 = MakeGuard(2702, landId: 0, rank: 2);
            var g8 = MakeGuard(2703, landId: 8, rank: 3, fromLandId: 7);
            var bear7 = new MonsterState
            {
                MonsterId = 2704, HeroId = MonsterDiceModel.HeroIdCollectorBear_1073, Name = "Bear7", DisplayName = "Bear7",
                CurrentLandId = 7, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = 4, ActionWeight = 10, SpawnSequence = 4
            };
            var monsters = new[] { fc2, g0, g8, bear7 };
            var players = new[] { p1, p2, p3 };
            var portals = new Dictionary<int, int>
            {
                [4] = LandingEvaluationContext.LandTypePortal,
                [6] = LandingEvaluationContext.LandTypePortal,
                [8] = LandingEvaluationContext.LandTypePortal
            };
            var ctx = new LandingEvaluationContext { Difficulty = 4, TileLandTypes = portals };

            // Warm-up JIT
            var warmCache = new LandingThreatCache();
            warmCache.GetOrComputeWithRevision(line120, monsters, players, 1, new[] { 4, 5, 6, 7 }, 1, 1, 6, false, ctx);

            // Cold snapshot evaluation of {4,5,6,7}
            var cache = new LandingThreatCache();
            long allocBeforeCold = GC.GetAllocatedBytesForCurrentThread();
            var swCold = Stopwatch.StartNew();
            var r4567 = cache.GetOrComputeWithRevision(line120, monsters, players, 1, new[] { 4, 5, 6, 7 }, 1, 1, 6, false, ctx);
            swCold.Stop();
            long allocCold = GC.GetAllocatedBytesForCurrentThread() - allocBeforeCold;
            Assert.Equal(4, r4567.Count);

            // Candidate switch to {4,5,6,8} on same semantic snapshot MUST reuse 4,5,6 AND portal destinations 4,6!
            long allocBeforeSwitch = GC.GetAllocatedBytesForCurrentThread();
            var swSwitch = Stopwatch.StartNew();
            var r4568 = cache.GetOrComputeWithRevision(line120, monsters, players, 1, new[] { 4, 5, 6, 8 }, 1, 1, 6, false, ctx);
            swSwitch.Stop();
            long allocSwitch = GC.GetAllocatedBytesForCurrentThread() - allocBeforeSwitch;
            Assert.Equal(4, r4568.Count);
            Assert.Same(r4567[0], r4568[0]);
            Assert.Same(r4567[1], r4568[1]);
            Assert.Same(r4567[2], r4568[2]);

            // Parity check: cached {4,5,6,8} MUST match a completely fresh cold EvaluateCandidates call!
            var fresh4568 = LandingThreatPredictor.EvaluateCandidates(line120, monsters, players, 1, new[] { 4, 5, 6, 8 }, 6, false, ctx);
            Assert.Equal(4, fresh4568.Count);
            for (int i = 0; i < 4; i++)
            {
                Assert.Equal(fresh4568[i].AnyAttackProbability, r4568[i].AnyAttackProbability, precision: 9);
                Assert.Equal(fresh4568[i].MinAnyAttackProbability, r4568[i].MinAnyAttackProbability, precision: 9);
                Assert.Equal(fresh4568[i].TotalDirectDamageMin, r4568[i].TotalDirectDamageMin);
                Assert.Equal(fresh4568[i].TotalDirectDamageMax, r4568[i].TotalDirectDamageMax);
                Assert.Equal(fresh4568[i].FormattedCardText, r4568[i].FormattedCardText);
            }

            // Additional Astra P1 matrix rows:
            // (a) {4,5,6,7} with P2 HP known at 10
            var playersKnownHp = new[] { p1, MakePlayer(2, 1, -1, hp: 10, maxHp: 25, hasHp: true), p3 };
            var cacheKnown = new LandingThreatCache();
            long allocBeforeKnown = GC.GetAllocatedBytesForCurrentThread();
            var swKnown = Stopwatch.StartNew();
            var rKnown = cacheKnown.GetOrComputeWithRevision(line120, monsters, playersKnownHp, 1, new[] { 4, 5, 6, 7 }, 1, 1, 6, false, ctx);
            swKnown.Stop();
            long allocKnown = GC.GetAllocatedBytesForCurrentThread() - allocBeforeKnown;
            Assert.Equal(4, rKnown.Count);

            // (b) {4,5,6,7} with unknown HP, portals removed
            var ctxNoPortals = new LandingEvaluationContext { Difficulty = 4 };
            var cacheNoPortals = new LandingThreatCache();
            long allocBeforeNoP = GC.GetAllocatedBytesForCurrentThread();
            var swNoP = Stopwatch.StartNew();
            var rNoP = cacheNoPortals.GetOrComputeWithRevision(line120, monsters, players, 1, new[] { 4, 5, 6, 7 }, 1, 1, 6, false, ctxNoPortals);
            swNoP.Stop();
            long allocNoP = GC.GetAllocatedBytesForCurrentThread() - allocBeforeNoP;
            Assert.Equal(4, rNoP.Count);

            // (c) One idle-style standing tile (5), landing effects suppressed
            var ctxIdle = new LandingEvaluationContext { Difficulty = 4, TileLandTypes = portals, SuppressLandingTileEffects = true };
            var cacheIdle = new LandingThreatCache();
            long allocBeforeIdle = GC.GetAllocatedBytesForCurrentThread();
            var swIdle = Stopwatch.StartNew();
            var rIdle = cacheIdle.GetOrComputeWithRevision(line120, monsters, players, 1, new[] { 5 }, 1, 1, 6, false, ctxIdle);
            swIdle.Stop();
            long allocIdle = GC.GetAllocatedBytesForCurrentThread() - allocBeforeIdle;
            Assert.Single(rIdle);

            // Hard regression budgets (baseline was 212-275 ms and 225-298 MB!):
            _output.WriteLine($"P1 Cold {{4,5,6,7}}: {swCold.Elapsed.TotalMilliseconds:F2} ms, {allocCold / (1024.0 * 1024.0):F2} MB");
            _output.WriteLine($"P1 Switch {{4,5,6,8}}: {swSwitch.Elapsed.TotalMilliseconds:F2} ms, {allocSwitch / (1024.0 * 1024.0):F2} MB");
            _output.WriteLine($"P1 KnownHP {{4,5,6,7}}: {swKnown.Elapsed.TotalMilliseconds:F2} ms, {allocKnown / (1024.0 * 1024.0):F2} MB");
            _output.WriteLine($"P1 NoPortals {{4,5,6,7}}: {swNoP.Elapsed.TotalMilliseconds:F2} ms, {allocNoP / (1024.0 * 1024.0):F2} MB");
            _output.WriteLine($"P1 Idle {{5}}: {swIdle.Elapsed.TotalMilliseconds:F2} ms, {allocIdle / (1024.0 * 1024.0):F2} MB");
            Assert.True(allocCold < 60L * 1024 * 1024, $"Cold {{4,5,6,7}} alloc {allocCold / (1024.0 * 1024.0):F2} MB ({swCold.Elapsed.TotalMilliseconds:F2} ms) exceeded budget!");
            Assert.True(allocSwitch < 5L * 1024 * 1024, $"Switch {{4,5,6,8}} alloc {allocSwitch / (1024.0 * 1024.0):F2} MB ({swSwitch.Elapsed.TotalMilliseconds:F2} ms) exceeded budget!");
        }

        [Fact]
        public void V14_R2_S1_MissedAttractionTileMatchesExhaustive121EnumerationAndLargeBoardFallback()
        {
            // S1: Chain 0..8 + spur 3-9-10; Guard@0 (d10), P1@8, P4@10, P2 & P3 unplaced (targetable, !attackable).
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1, 3 }),
                new LandNodeSnapshot(3, new[] { 2, 4, 9 }),
                new LandNodeSnapshot(4, new[] { 3, 5 }),
                new LandNodeSnapshot(5, new[] { 4, 6 }),
                new LandNodeSnapshot(6, new[] { 5, 7 }),
                new LandNodeSnapshot(7, new[] { 6, 8 }),
                new LandNodeSnapshot(8, new[] { 7 }),
                new LandNodeSnapshot(9, new[] { 3, 10 }),
                new LandNodeSnapshot(10, new[] { 9 })
            });
            var g0 = MakeGuard(2101, landId: 0, rank: 1);
            var p1 = MakePlayer(1, 0, 8);
            var p2 = MakePlayer(2, 1, -1, targetable: true, attackable: false);
            var p3 = MakePlayer(3, 2, -1, targetable: true, attackable: false);
            var p4 = MakePlayer(4, 3, 10);
            var ctx = new LandingEvaluationContext { Difficulty = 4 };

            // Independent exhaustive enumeration over all 11x11 = 121 concrete ordered placements (including stacks)
            double enumMinP = double.PositiveInfinity, enumMaxP = 0.0;
            double enumMinExp = double.PositiveInfinity, enumMaxExp = 0.0;
            int positiveCount = 0;
            for (int t2 = 0; t2 <= 10; t2++)
            {
                for (int t3 = 0; t3 <= 10; t3++)
                {
                    var r = LandingThreatPredictor.EvaluateCandidate(
                        board, new[] { g0 },
                        new[] { p1, MakePlayer(2, 1, t2, targetable: true, attackable: false), MakePlayer(3, 2, t3, targetable: true, attackable: false), p4 },
                        1, candidateLandId: 8, context: ctx);
                    enumMinP = Math.Min(enumMinP, r.MinAnyAttackProbability);
                    enumMaxP = Math.Max(enumMaxP, r.AnyAttackProbability);
                    enumMinExp = Math.Min(enumMinExp, r.ExpectedAttackCountMin);
                    enumMaxExp = Math.Max(enumMaxExp, r.ExpectedAttackCount);
                    if (r.AnyAttackProbability > 1e-12) positiveCount++;
                }
            }
            Assert.Equal(36, positiveCount);
            Assert.Equal(0.0, enumMinP, precision: 6);
            Assert.Equal(0.30, enumMaxP, precision: 6);

            var res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { g0 }, new[] { p1, p2, p3, p4 }, 1, candidateLandId: 8, context: ctx);
            Assert.False(res.IsSafe);
            Assert.Equal(enumMinP, res.MinAnyAttackProbability, precision: 6);
            Assert.Equal(enumMaxP, res.AnyAttackProbability, precision: 6);
            Assert.Equal(enumMinExp, res.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(enumMaxExp, res.ExpectedAttackCount, precision: 6);

            // Large-board control (122 tiles > exact quotient): ellipse priority STILL finds tile 4 -> exact 0..30%!
            var bigNodes = new LandNodeSnapshot[122];
            bigNodes[0] = new LandNodeSnapshot(0, new[] { 1 });
            bigNodes[1] = new LandNodeSnapshot(1, new[] { 0, 2 });
            bigNodes[2] = new LandNodeSnapshot(2, new[] { 1, 3 });
            bigNodes[3] = new LandNodeSnapshot(3, new[] { 2, 4, 120 });
            for (int i = 4; i <= 118; i++) bigNodes[i] = new LandNodeSnapshot(i, new[] { i - 1, i + 1 });
            bigNodes[119] = new LandNodeSnapshot(119, new[] { 118 });
            bigNodes[120] = new LandNodeSnapshot(120, new[] { 3, 121 });
            bigNodes[121] = new LandNodeSnapshot(121, new[] { 120 });
            var bigBoard = new BoardGraph(bigNodes);
            var p4Big = MakePlayer(4, 3, 121);
            var resBig = LandingThreatPredictor.EvaluateCandidate(
                bigBoard, new[] { g0 }, new[] { p1, p2, p3, p4Big }, 1, candidateLandId: 8, context: ctx);
            Assert.False(resBig.IsSafe);
            Assert.Equal(0.0, resBig.MinAnyAttackProbability, precision: 6);
            Assert.Equal(0.30, resBig.AnyAttackProbability, precision: 6);
        }

        [Fact]
        public void V14_R2_S2_DiamondMultiBlockerLowerBoundsAndExpectedCountMatchExhaustiveEnumeration()
        {
            // S2a: Diamond 0-1-3 / 0-2-3 + tail 3..9; FixedFour Guard@0, P1@3, P2 & P3 ordinary unplaced.
            BoardGraph BuildDiamond(int totalNodes)
            {
                var nodes = new LandNodeSnapshot[totalNodes];
                nodes[0] = new LandNodeSnapshot(0, new[] { 1, 2 });
                nodes[1] = new LandNodeSnapshot(1, new[] { 0, 3 });
                nodes[2] = new LandNodeSnapshot(2, new[] { 0, 3 });
                nodes[3] = totalNodes > 4
                    ? new LandNodeSnapshot(3, new[] { 1, 2, 4 })
                    : new LandNodeSnapshot(3, new[] { 1, 2 });
                for (int i = 4; i < totalNodes; i++)
                {
                    nodes[i] = i + 1 < totalNodes
                        ? new LandNodeSnapshot(i, new[] { i - 1, i + 1 })
                        : new LandNodeSnapshot(i, new[] { i - 1 });
                }
                return new BoardGraph(nodes);
            }

            var ctx = new LandingEvaluationContext { Difficulty = 4 };
            var gFixed = MakeGuard(2201, landId: 0, rank: 1, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers);
            var p1 = MakePlayer(1, 0, 3);
            var p2 = MakePlayer(2, 1, -1);
            var p3 = MakePlayer(3, 2, -1);

            // S2a: 10-tile diamond (100 ordered placements -> 2 safe pairs (1,2),(2,1))
            var d10 = BuildDiamond(10);
            var res10 = LandingThreatPredictor.EvaluateCandidate(d10, new[] { gFixed }, new[] { p1, p2, p3 }, 1, 3, context: ctx);
            Assert.Equal(0.0, res10.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, res10.AnyAttackProbability, precision: 6);
            Assert.Equal(0.0, res10.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(1.0, res10.ExpectedAttackCount, precision: 6);

            // S2b: 6-tile diamond with unknown HP capped at 25 (36 ordered placements)
            var d6 = BuildDiamond(6);
            var p2UnkHp = MakePlayer(2, 1, -1, hp: 0, maxHp: 25, hasHp: false);
            var res6UnkHp = LandingThreatPredictor.EvaluateCandidate(d6, new[] { gFixed }, new[] { p1, p2UnkHp, p3 }, 1, 3, context: ctx);
            Assert.Equal(0.0, res6UnkHp.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, res6UnkHp.AnyAttackProbability, precision: 6);
            Assert.Equal(0.0, res6UnkHp.ExpectedAttackCountMin, precision: 6);

            // S2c: 5-tile diamond with THREE unplaced blockers & THREE identical guards (125 ordered triples -> min expected 0.0)
            var d5 = BuildDiamond(5);
            var p4 = MakePlayer(4, 3, -1);
            var gA = MakeGuard(2202, 0, 1, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers);
            var gB = MakeGuard(2203, 0, 2, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers);
            var gC = MakeGuard(2204, 0, 3, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers);
            var res5x3 = LandingThreatPredictor.EvaluateCandidate(d5, new[] { gA, gB, gC }, new[] { p1, p2, p3, p4 }, 1, 3, context: ctx);
            Assert.Equal(0.0, res5x3.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, res5x3.AnyAttackProbability, precision: 6);
            Assert.Equal(0.0, res5x3.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(3.0, res5x3.ExpectedAttackCount, precision: 6);

            // Large-board 120-tile diamond (single entry + 2 ordinary unplaced blockers -> fallback MUST still reach 0..100% & 0..1!)
            var d120 = BuildDiamond(120);
            var res120 = LandingThreatPredictor.EvaluateCandidate(d120, new[] { gFixed }, new[] { p1, p2, p3 }, 1, 3, context: ctx);
            Assert.Equal(0.0, res120.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, res120.AnyAttackProbability, precision: 6);
            Assert.Equal(0.0, res120.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(1.0, res120.ExpectedAttackCount, precision: 6);
        }

        [Fact]
        public void V14_R2_S3_CrimeGreedyTrap_BfsDepthBottleneck_And16Plus1WitnessCapNeverCertifyAvoidableAttack()
        {
            var ctx = new LandingEvaluationContext { Difficulty = 4 };

            // S3a: 3 arms 4-1-0, 5-2-0, 6-3-0; P1@0 (crime=1), P2 unplaced (crime=1), P3 & P4 unplaced (crime=0).
            // FixedFour ordinary Guards at 4 & 5, FixedFour crime-restricted 1068 at 6. Exact: 0..100% (2 safe placements out of 343).
            var arms3 = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 2, 3 }),
                new LandNodeSnapshot(1, new[] { 0, 4 }),
                new LandNodeSnapshot(2, new[] { 0, 5 }),
                new LandNodeSnapshot(3, new[] { 0, 6 }),
                new LandNodeSnapshot(4, new[] { 1 }),
                new LandNodeSnapshot(5, new[] { 2 }),
                new LandNodeSnapshot(6, new[] { 3 })
            });
            var g4 = MakeGuard(2301, 4, 1, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers);
            var g5 = MakeGuard(2302, 5, 2, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers);
            var g6Crime = MakeGuard(2303, 6, 3, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers, heroId: 1068, requiresCrime: true);
            var p1Crime = MakePlayer(1, 0, 0, crimeNum: 1);
            var p2Crime = MakePlayer(2, 1, -1, crimeNum: 1);
            var p3NoCrime = MakePlayer(3, 2, -1, crimeNum: 0);
            var p4NoCrime = MakePlayer(4, 3, -1, crimeNum: 0);
            var resArms = LandingThreatPredictor.EvaluateCandidate(
                arms3, new[] { g4, g5, g6Crime }, new[] { p1Crime, p2Crime, p3NoCrime, p4NoCrime }, 1, 0, context: ctx);
            Assert.False(resArms.IsAnyAttackExactCertain);
            Assert.Equal(0.0, resArms.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, resArms.AnyAttackProbability, precision: 6);
            Assert.Equal(0.0, resArms.ExpectedAttackCountMin, precision: 6);

            // Large-board 120-tile variant of S3a (exceeds exact quotient -> MRV backtracking STILL finds P2@3, P3@1, P4@2!)
            var bigArmNodes = new LandNodeSnapshot[120];
            bigArmNodes[0] = new LandNodeSnapshot(0, new[] { 1, 2, 3 });
            bigArmNodes[1] = new LandNodeSnapshot(1, new[] { 0, 4 });
            bigArmNodes[2] = new LandNodeSnapshot(2, new[] { 0, 5 });
            bigArmNodes[3] = new LandNodeSnapshot(3, new[] { 0, 6 });
            bigArmNodes[4] = new LandNodeSnapshot(4, new[] { 1 });
            bigArmNodes[5] = new LandNodeSnapshot(5, new[] { 2 });
            bigArmNodes[6] = new LandNodeSnapshot(6, new[] { 3, 7 });
            for (int i = 7; i < 119; i++) bigArmNodes[i] = new LandNodeSnapshot(i, new[] { i - 1, i + 1 });
            bigArmNodes[119] = new LandNodeSnapshot(119, new[] { 118 });
            var bigArms = new BoardGraph(bigArmNodes);
            var resBigArms = LandingThreatPredictor.EvaluateCandidate(
                bigArms, new[] { g4, g5, g6Crime }, new[] { p1Crime, p2Crime, p3NoCrime, p4NoCrime }, 1, 0, context: ctx);
            Assert.False(resBigArms.IsAnyAttackExactCertain);
            Assert.Equal(0.0, resBigArms.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, resBigArms.AnyAttackProbability, precision: 6);

            // S3b: Directed paths 0->1->2->9->10, 3->4->5->9->10, 6->7->8->9->10; P1@10, FixedFour guards at 0,3,6;
            // two later-seat blockers unplaced. Blocker@9 stops all three -> 0..100%!
            var dirBoard = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 2 }),
                new LandNodeSnapshot(2, new[] { 9 }),
                new LandNodeSnapshot(3, new[] { 4 }),
                new LandNodeSnapshot(4, new[] { 5 }),
                new LandNodeSnapshot(5, new[] { 9 }),
                new LandNodeSnapshot(6, new[] { 7 }),
                new LandNodeSnapshot(7, new[] { 8 }),
                new LandNodeSnapshot(8, new[] { 9 }),
                new LandNodeSnapshot(9, new[] { 10 }),
                new LandNodeSnapshot(10, Array.Empty<int>())
            });
            var dG0 = MakeGuard(2304, 0, 1, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers);
            var dG3 = MakeGuard(2305, 3, 2, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers);
            var dG6 = MakeGuard(2306, 6, 3, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers);
            var p1At10 = MakePlayer(1, 0, 10);
            var b2 = MakePlayer(2, 1, -1, targetable: false, attackable: true, skillTargetable: false);
            var b3 = MakePlayer(3, 2, -1, targetable: false, attackable: true, skillTargetable: false);
            var resDir = LandingThreatPredictor.EvaluateCandidate(
                dirBoard, new[] { dG0, dG3, dG6 }, new[] { p1At10, b2, b3 }, 1, 10, context: ctx);
            Assert.False(resDir.IsAnyAttackExactCertain);
            Assert.Equal(0.0, resDir.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, resDir.AnyAttackProbability, precision: 6);

            // S3c: 48-witness cap regression — 16 FixedFour guards at 0 + 1 FixedFour guard at 8 facing 7 on 0..9 AND 0..119!
            var guards17 = new List<MonsterState>(17);
            for (int gi = 0; gi < 16; gi++)
                guards17.Add(MakeGuard(2310 + gi, 0, gi + 1, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers));
            guards17.Add(MakeGuard(2330, 8, 17, fromLandId: 7, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers));
            var p1At4 = MakePlayer(1, 0, 4);
            var res17Small = LandingThreatPredictor.EvaluateCandidate(
                BuildLineBoard(10), guards17, new[] { p1At4, MakePlayer(2, 1, -1), MakePlayer(3, 2, -1) }, 1, 4, context: ctx);
            Assert.False(res17Small.IsAnyAttackExactCertain);
            Assert.Equal(0.0, res17Small.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, res17Small.AnyAttackProbability, precision: 6);

            var res17Large = LandingThreatPredictor.EvaluateCandidate(
                BuildLineBoard(120), guards17, new[] { p1At4, MakePlayer(2, 1, -1), MakePlayer(3, 2, -1) }, 1, 4, context: ctx);
            Assert.False(res17Large.IsAnyAttackExactCertain);
            Assert.Equal(0.0, res17Large.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, res17Large.AnyAttackProbability, precision: 6);
        }

        [Fact]
        public void V14_R2_S4_ImpossibleGuardAttackAcrossAll144SurvivingWorldsIsEliminated()
        {
            // S4: Ring 0..11; P1 (4 HP)@8, P2 ordinary unplaced (5 HP), P3 skill-only unplaced (1 HP).
            // Order: Firecracker@0 (ATK 2), Pirate@8, FixedFour Guard@4 facing 5.
            // All 144 concrete placements yield 0 guard attacks (either P2@5/6/7 blocks Guard or P1 dies to Pirate!).
            var ringNodes = new LandNodeSnapshot[12];
            for (int i = 0; i < 12; i++)
                ringNodes[i] = new LandNodeSnapshot(i, new[] { (i + 11) % 12, (i + 1) % 12 });
            var ring12 = new BoardGraph(ringNodes);
            var fc0 = new MonsterState
            {
                MonsterId = 2401, HeroId = MonsterDiceModel.HeroIdFirecracker_1016, Name = "FC0", DisplayName = "FC0",
                CurrentLandId = 0, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                HasLiveAttack = true, LiveAttack = 2, ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = 1, ActionWeight = 30, SpawnSequence = 1
            };
            var pir8 = new MonsterState
            {
                MonsterId = 2402, HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, Name = "Pir8", DisplayName = "Pir8",
                CurrentLandId = 8, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = 2, ActionWeight = 20, SpawnSequence = 2
            };
            var g4 = MakeGuard(2403, 4, 3, fromLandId: 3, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers);
            var p1 = MakePlayer(1, 0, 8, hp: 4, maxHp: 10);
            var p2 = MakePlayer(2, 1, -1, hp: 5, maxHp: 10);
            var p3 = MakePlayer(3, 2, -1, hp: 1, maxHp: 10, targetable: false, attackable: false, skillTargetable: true);
            var ctx = new LandingEvaluationContext { Difficulty = 4 };

            // Independent verification across all 144 concrete placements (living players never KO during the round;
            // P2@5/6/7 blocks Guard (0%), while other placements allow Guard to hit P1 (100%)).
            double minExactAny = 1.0;
            double maxExactAny = 0.0;
            for (int t2 = 0; t2 < 12; t2++)
            {
                for (int t3 = 0; t3 < 12; t3++)
                {
                    var rc = LandingThreatPredictor.EvaluateCandidate(
                        ring12, new[] { fc0, pir8, g4 },
                        new[] { p1, MakePlayer(2, 1, t2, hp: 5, maxHp: 10), MakePlayer(3, 2, t3, hp: 1, maxHp: 10, targetable: false, attackable: false, skillTargetable: true) },
                        1, 8, context: ctx);
                    if (rc.AnyAttackProbability < minExactAny) minExactAny = rc.AnyAttackProbability;
                    if (rc.AnyAttackProbability > maxExactAny) maxExactAny = rc.AnyAttackProbability;
                    Assert.False(rc.DirectDamageLethalRisk);
                }
            }
            Assert.Equal(0.0, minExactAny, precision: 6);
            Assert.Equal(1.0, maxExactAny, precision: 6);

            var res = LandingThreatPredictor.EvaluateCandidate(ring12, new[] { fc0, pir8, g4 }, new[] { p1, p2, p3 }, 1, 8, context: ctx);
            Assert.Single(res.Entries);
            Assert.Equal(0.0, res.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, res.AnyAttackProbability, precision: 6);
            Assert.Equal(0.0, res.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(1.0, res.ExpectedAttackCount, precision: 6);
            Assert.Equal(2, res.TotalDirectDamageMin);
            Assert.Equal(4, res.TotalDirectDamageMax);
            Assert.False(res.DirectDamageLethalRisk);
            Assert.False(res.DirectDamageLethalCertain);
        }

        [Fact]
        public void V14_R2_S5_PostCraneTeammateBornSplitAndExpectedAttackMinInvariant()
        {
            // S5a: Post-Crane unknown teammate Born {1,5} on 0..9 with P1@3, P2@9, Crane@9, FixedFour Guards@0 & @6(from 7).
            // Both legal Born worlds yield exact 100% any-attack and exact 1.00 expected attack!
            var line10 = BuildLineBoard(10);
            var p1 = MakePlayer(1, 0, 3, bornLandId: 0);
            var p2 = MakePlayer(2, 1, 9, bornLandId: -1);
            var crane9 = new MonsterState
            {
                MonsterId = 2501, HeroId = MonsterDiceModel.HeroIdCrane_1045, Name = "Crane9", DisplayName = "Crane9",
                CurrentLandId = 9, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = 1, ActionWeight = 30, SpawnSequence = 1
            };
            var g0 = MakeGuard(2502, 0, 2, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers);
            var g6 = MakeGuard(2503, 6, 3, fromLandId: 7, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers);
            var bornCtx = new LandingEvaluationContext
            {
                Difficulty = 4,
                TileStops = new Dictionary<int, TileStopFlags>
                {
                    [1] = TileStopFlags.BornTile,
                    [5] = TileStopFlags.BornTile
                }
            };
            var resBorn = LandingThreatPredictor.EvaluateCandidate(
                line10, new[] { crane9, g0, g6 }, new[] { p1, p2 }, 1, 3, context: bornCtx);
            Assert.True(resBorn.IsAnyAttackExactCertain);
            Assert.Equal(1.0, resBorn.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, resBorn.AnyAttackProbability, precision: 6);
            Assert.Equal(1.0, resBorn.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(1.0, resBorn.ExpectedAttackCount, precision: 6);

            // S5b: Line 0..96, P1@3, one later-seat non-pursuit blocker unknown, standard d10 Guards@0 & @6 (from 7).
            // Attainable range: any-attack 80..96%, expected 0.80..1.60 (invariant: ExpectedAttackCountMin >= MinAnyAttackProbability!).
            var line97 = BuildLineBoard(97);
            var tmBlocker = MakePlayer(2, 1, -1, targetable: false, attackable: true, skillTargetable: false);
            var gd0 = MakeGuard(2504, 0, 1);
            var gd6 = MakeGuard(2505, 6, 2, fromLandId: 7);
            var resOpp = LandingThreatPredictor.EvaluateCandidate(
                line97, new[] { gd0, gd6 }, new[] { MakePlayer(1, 0, 3), tmBlocker }, 1, 3,
                context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.Equal(0.80, resOpp.MinAnyAttackProbability, precision: 6);
            Assert.Equal(0.96, resOpp.AnyAttackProbability, precision: 6);
            Assert.Equal(0.80, resOpp.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(1.60, resOpp.ExpectedAttackCount, precision: 6);
            Assert.True(resOpp.ExpectedAttackCountMin >= resOpp.MinAnyAttackProbability - 1e-9);
        }

        [Fact]
        public void V14_R2_S1_ForkUTurnCascadeToDistantAttractionTileIsNotPruned()
        {
            // Verify TryComputeExactActiveProbeZone does NOT prune distant attraction tiles when the only placed target
            // lies strictly behind a reachable mid-walk fork (causing EvaluateMidWalkFork to cascade past U-turn lots).
            // Topology: 0(P1) - 1(Guard, from 0) - 2(fork) -> arm A: 3 -> 4 -> 0(P1); arm B: 5..49 (dead-end spur).
            // Guard@1 (from 0, FixedFour) moves 1->2; at fork 2 (inc=1), P1@0 has shortest path via 1 (100% U-turn!),
            // so EvaluateMidWalkFork cascades to P2/P3! With P2 at 49 (far outside stepCap+d(2,0)=6!), Guard goes 2->5 (0% hit);
            // with P2 at 3, Guard goes 2->3->4->0 (100% hit)!
            var nodes = new List<LandNodeSnapshot>(50)
            {
                new LandNodeSnapshot(0, new[] { 1, 4 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1, 3, 5 }),
                new LandNodeSnapshot(3, new[] { 2, 4 }),
                new LandNodeSnapshot(4, new[] { 3, 0 }),
                new LandNodeSnapshot(5, new[] { 2, 6 })
            };
            for (int i = 6; i < 49; i++) nodes.Add(new LandNodeSnapshot(i, new[] { i - 1, i + 1 }));
            nodes.Add(new LandNodeSnapshot(49, new[] { 48 }));
            var board = new BoardGraph(nodes);

            var g1 = MakeGuard(2801, landId: 1, rank: 1, fromLandId: 0, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers);
            var p1 = MakePlayer(1, 0, 0);
            var p2 = MakePlayer(2, 1, -1, targetable: true, attackable: false);
            var p3 = MakePlayer(3, 2, -1, targetable: true, attackable: false);
            var ctx = new LandingEvaluationContext { Difficulty = 4 };

            var res = LandingThreatPredictor.EvaluateCandidate(board, new[] { g1 }, new[] { p1, p2, p3 }, 1, 0, context: ctx);
            Assert.Equal(0.0, res.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, res.AnyAttackProbability, precision: 6);
        }

        [Fact]
        public void V14_R2_P1_UnknownHpTeammateWithActorBrewHealMatchesExactEnumeration()
        {
            // Verify CollectCriticalPlayerHps preserves exact rival HP equivalence when actor has entrance brew heal (+3)
            // and teammate P2 has unknown HP (MaxHp=25) with Firecracker highest-HP targeting!
            var line = BuildLineBoard(10);
            var p1 = MakePlayer(1, 0, 3, hp: 5, maxHp: 10);
            var p2Unk = MakePlayer(2, 1, 4, hp: 0, maxHp: 25, hasHp: false);
            var fc0 = new MonsterState
            {
                MonsterId = 2802, HeroId = MonsterDiceModel.HeroIdFirecracker_1016, Name = "FC0", DisplayName = "FC0",
                CurrentLandId = 0, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                HasLiveAttack = true, LiveAttack = 2, ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = 1, ActionWeight = 30, SpawnSequence = 1
            };
            var ctx = new LandingEvaluationContext
            {
                Difficulty = 4,
                TileStops = new Dictionary<int, TileStopFlags> { [3] = TileStopFlags.ForcedImmortalBrew }
            };
            // P1 starts at 5 HP + 3 ImmortalBrew = 8 HP before Firecracker.
            // Exact over P2 HP in 1..25: P2<=8 -> P1 wins (2 dmg, P1 is Slot 0); P2>=9 -> P2 wins (0 dmg to P1).
            var res = LandingThreatPredictor.EvaluateCandidate(line, new[] { fc0 }, new[] { p1, p2Unk }, 1, 3, context: ctx);
            Assert.Equal(0, res.TotalDirectDamageMin);
            Assert.Equal(2, res.TotalDirectDamageMax);

            // Control: if P2 MaxHp=8, P1 (8 HP, Slot 0) ALWAYS beats P2 (1..8 HP, Slot 1) -> exact 2..2 dmg!
            var p2Cap8 = MakePlayer(2, 1, 4, hp: 0, maxHp: 8, hasHp: false);
            var resCap8 = LandingThreatPredictor.EvaluateCandidate(line, new[] { fc0 }, new[] { p1, p2Cap8 }, 1, 3, context: ctx);
            Assert.Equal(2, resCap8.TotalDirectDamageMin);
            Assert.Equal(2, resCap8.TotalDirectDamageMax);
        }

        [Fact]
        public void V14_R2_ReReview1_Partner306AuraUsesEffectiveLandingTileNotPreviousTile()
        {
            // Re-review #1: Line 0..7, P1 is Partner 306 (4 HP, LandId=0, previewing tile 2),
            // P2 unplaced skill-only (8 HP, HasPartner306ReduceBuff=true), two ready Pirates@0.
            // P2@7 is >4 steps from landing tile 2 -> loses aura -> 4 lethal damage to P1!
            var line8 = BuildLineBoard(8);
            var p1 = MakePlayer(1, 0, landId: 0, hp: 4, maxHp: 10);
            p1.HeroId = MonsterDiceModel.HeroIdPartner306;
            var p2 = MakePlayer(2, 1, landId: -1, hp: 8, maxHp: 10, targetable: false, attackable: false, skillTargetable: true);
            p2.HasPartner306ReduceBuff = true;
            MonsterState MakePirate(long id, int rank) => new MonsterState
            {
                MonsterId = id, HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, Name = "Pir" + id, DisplayName = "Pir" + id,
                CurrentLandId = 0, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = rank, ActionWeight = 50 - rank, SpawnSequence = rank
            };
            var res = LandingThreatPredictor.EvaluateCandidate(
                line8, new[] { MakePirate(2901, 1), MakePirate(2902, 2) }, new[] { p1, p2 }, 1, candidateLandId: 2,
                context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.False(res.IsSafe);
            Assert.Equal(0, res.TotalDirectDamageMin);
            Assert.Equal(4, res.TotalDirectDamageMax);
            Assert.False(res.DirectDamageLethalRisk);
            Assert.False(res.DirectDamageLethalCertain);
        }

        [Fact]
        public void V14_R2_ReReview2_SwallowSpeedBuffIncludedInBlockerOnlyCompression()
        {
            // Re-review #2: Line 0-1-2, P1@2, ready Swallow@0, d10 Guard@0 with ExtraMinusMovePoint=10,
            // 1 later-seat blocker-only teammate. Exact over 3 placements: 0..10%, expected 0..0.10.
            var line3 = BuildLineBoard(3);
            var p1 = MakePlayer(1, 0, 2);
            var p2 = MakePlayer(2, 1, -1, targetable: false, attackable: true, skillTargetable: false);
            var sw0 = new MonsterState
            {
                MonsterId = 2903, HeroId = MonsterDiceModel.HeroIdSwallow_1043, Name = "Sw0", DisplayName = "Sw0",
                CurrentLandId = 0, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = 1, ActionWeight = 40, SpawnSequence = 1
            };
            var g0 = MakeGuard(2904, 0, 2);
            g0.ExtraMinusMovePoint = 10;
            var res = LandingThreatPredictor.EvaluateCandidate(
                line3, new[] { sw0, g0 }, new[] { p1, p2 }, 1, candidateLandId: 2,
                context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.Equal(0.0, res.MinAnyAttackProbability, precision: 6);
            Assert.Equal(0.10, res.AnyAttackProbability, precision: 6);
            Assert.Equal(0.0, res.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(0.10, res.ExpectedAttackCount, precision: 6);
        }

        [Fact]
        public void V14_R2_ReReview3_SymmetryQuotientPreservesSeatOrderingOnReachablePursuitFork()
        {
            // Re-review #3: Cycle 0-1-2-3-0 + 0-4-3; P1@1, crime-restricted d10 1068@2,
            // unplaced pursuit-only P2 (Slot 1) and P3 (Slot 2), all CrimeNum=1. Exact 25 placements: 73.125..88.75%.
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 3, 4 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1, 3 }),
                new LandNodeSnapshot(3, new[] { 2, 0, 4 }),
                new LandNodeSnapshot(4, new[] { 0, 3 })
            });
            var m1068 = MakeGuard(2905, 2, 1, heroId: 1068, requiresCrime: true);
            var p1 = MakePlayer(1, 0, 1, crimeNum: 1);
            var p2 = MakePlayer(2, 1, -1, targetable: true, attackable: false, skillTargetable: false, crimeNum: 1);
            var p3 = MakePlayer(3, 2, -1, targetable: true, attackable: false, skillTargetable: false, crimeNum: 1);
            var res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { m1068 }, new[] { p1, p2, p3 }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.Equal(0.73125, res.MinAnyAttackProbability, precision: 6);
            Assert.Equal(0.8875, res.AnyAttackProbability, precision: 6);
        }

        [Fact]
        public void V14_R2_ReReview4_MultiTeammateForkLowerAndUpperBoundsMatchExactEnumeration()
        {
            var ctx = new LandingEvaluationContext { Difficulty = 4 };

            // Re-review #4a: Directed 0->{1,2}, 1->{0,2}, 2->{0,1,3}, 3->{4,5}, 4->0, tail 5..10 & 5->3;
            // P1@1, FixedFour 1068@4, P2 & P3 targetable, unattackable, unknown HP MaxHp=25, all CrimeNum=1.
            // Exact 121 placements: 75..100%, 0.75..1.00 ((0,2) -> 75%).
            var dirNodes = new List<LandNodeSnapshot>(11)
            {
                new LandNodeSnapshot(0, new[] { 1, 2 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 0, 1, 3 }),
                new LandNodeSnapshot(3, new[] { 4, 5 }),
                new LandNodeSnapshot(4, new[] { 0 }),
                new LandNodeSnapshot(5, new[] { 3, 6 }),
                new LandNodeSnapshot(6, new[] { 5, 7 }),
                new LandNodeSnapshot(7, new[] { 6, 8 }),
                new LandNodeSnapshot(8, new[] { 7, 9 }),
                new LandNodeSnapshot(9, new[] { 8, 10 }),
                new LandNodeSnapshot(10, new[] { 9 })
            };
            var b4a = new BoardGraph(dirNodes);
            var m4a = MakeGuard(2906, 4, 1, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers, heroId: 1068, requiresCrime: true);
            var p1a = MakePlayer(1, 0, 1, crimeNum: 1);
            var p2a = MakePlayer(2, 1, -1, hp: 0, maxHp: 25, hasHp: false, targetable: true, attackable: false, skillTargetable: false, crimeNum: 1);
            var p3a = MakePlayer(3, 2, -1, hp: 0, maxHp: 25, hasHp: false, targetable: true, attackable: false, skillTargetable: false, crimeNum: 1);
            var res4a = LandingThreatPredictor.EvaluateCandidate(b4a, new[] { m4a }, new[] { p1a, p2a, p3a }, 1, 1, context: ctx);
            Assert.False(res4a.IsAnyAttackExactCertain);
            Assert.Equal(0.75, res4a.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, res4a.AnyAttackProbability, precision: 6);
            Assert.Equal(0.75, res4a.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(1.0, res4a.ExpectedAttackCount, precision: 6);

            // Forced-fallback variant of #4a (add far Firecracker@10 so 121 > 64 triggers WidenEntry fallback!)
            var fcFar = new MonsterState
            {
                MonsterId = 2907, HeroId = MonsterDiceModel.HeroIdFirecracker_1016, Name = "FC10", DisplayName = "FC10",
                CurrentLandId = 10, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                HasLiveAttack = true, LiveAttack = 2, ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = 2, ActionWeight = 10, SpawnSequence = 2
            };
            var res4aFb = LandingThreatPredictor.EvaluateCandidate(b4a, new[] { m4a, fcFar }, new[] { p1a, p2a, p3a }, 1, 1, context: ctx);
            Assert.False(res4aFb.IsAnyAttackExactCertain);
            Assert.True(res4aFb.MinAnyAttackProbability <= 0.75 + 1e-6);
            Assert.Equal(1.0, res4aFb.AnyAttackProbability, precision: 6);

            // Re-review #4b: Square 0-1-2-3-0 + tail 3..10; P1@1, d10 Guard@1 (from 0),
            // two ordinary unplaced unknown-HP teammates (MaxHp=25). (1,1) gives 65.625%!
            var sqNodes = new List<LandNodeSnapshot>(11)
            {
                new LandNodeSnapshot(0, new[] { 1, 3 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1, 3 }),
                new LandNodeSnapshot(3, new[] { 2, 0, 4 })
            };
            for (int i = 4; i <= 9; i++) sqNodes.Add(new LandNodeSnapshot(i, new[] { i - 1, i + 1 }));
            sqNodes.Add(new LandNodeSnapshot(10, new[] { 9 }));
            var b4b = new BoardGraph(sqNodes);
            var g4b = MakeGuard(2908, 1, 1, fromLandId: 0);
            var p1b = MakePlayer(1, 0, 1);
            var p2b = MakePlayer(2, 1, -1, hp: 0, maxHp: 25, hasHp: false);
            var p3b = MakePlayer(3, 2, -1, hp: 0, maxHp: 25, hasHp: false);
            var res4b = LandingThreatPredictor.EvaluateCandidate(b4b, new[] { g4b }, new[] { p1b, p2b, p3b }, 1, 1, context: ctx);
            Assert.Equal(0.65625, res4b.AnyAttackProbability, precision: 6);

            // Forced-fallback variant of #4b (add far Firecracker@10 so fallback joint check runs!)
            var res4bFb = LandingThreatPredictor.EvaluateCandidate(b4b, new[] { g4b, fcFar }, new[] { p1b, p2b, p3b }, 1, 1, context: ctx);
            Assert.True(res4bFb.AnyAttackProbability >= 0.65625 - 1e-6);
        }

        [Fact]
        public void V14_R2_ReReview5_SharedBottleneckAndWitnessTruncationNeverPublishImpossibleFloor()
        {
            // Re-review #5: Directed chains 0->..->13->28 and 14->..->27->28, followed by 28->29->..->64.
            // P1@29, d10 Guards@0 and @14 (ExtraAddMovePoint=16), 1 ordinary unplaced teammate (unknown HP MaxHp=25).
            // Tile 28 stops both guards -> exact 0..100% and 0..2!
            var nodes = new LandNodeSnapshot[65];
            for (int i = 0; i <= 12; i++) nodes[i] = new LandNodeSnapshot(i, new[] { i + 1 });
            nodes[13] = new LandNodeSnapshot(13, new[] { 28 });
            for (int i = 14; i <= 26; i++) nodes[i] = new LandNodeSnapshot(i, new[] { i + 1 });
            nodes[27] = new LandNodeSnapshot(27, new[] { 28 });
            for (int i = 28; i <= 63; i++) nodes[i] = new LandNodeSnapshot(i, new[] { i + 1 });
            nodes[64] = new LandNodeSnapshot(64, Array.Empty<int>());
            var board = new BoardGraph(nodes);

            var g0 = MakeGuard(2909, 0, 1, extraAddMove: 16);
            var g14 = MakeGuard(2910, 14, 2, extraAddMove: 16);
            var p1 = MakePlayer(1, 0, 29);
            var p2 = MakePlayer(2, 1, -1, hp: 0, maxHp: 25, hasHp: false);
            var res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { g0, g14 }, new[] { p1, p2 }, 1, candidateLandId: 29,
                context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.False(res.IsAnyAttackExactCertain);
            Assert.Equal(0.0, res.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, res.AnyAttackProbability, precision: 6);
            Assert.Equal(0.0, res.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(2.0, res.ExpectedAttackCount, precision: 6);
        }

        [Fact]
        public void V14_R2_ReReview6_SurvivingConstraintOnP3DoesNotSuppressUnconstrainedP2Movement()
        {
            // Re-review #6: Bidirectional 0..8 + spur 3-9-10..16. P1 (2 HP)@8, P2 unplaced pursuit-only & skill-immune,
            // P3 unplaced 9 HP attackable & skill-targetable (non-pursuit), P4@10 (1 HP, skill-immune).
            // Ready ATK-2 Firecracker@8 acts before d10 Guard@0. P2@4 / P3@8 gives 30% -> exact 0..30%!
            var nodes = new List<LandNodeSnapshot>(17)
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1, 3 }),
                new LandNodeSnapshot(3, new[] { 2, 4, 9 }),
                new LandNodeSnapshot(4, new[] { 3, 5 }),
                new LandNodeSnapshot(5, new[] { 4, 6 }),
                new LandNodeSnapshot(6, new[] { 5, 7 }),
                new LandNodeSnapshot(7, new[] { 6, 8 }),
                new LandNodeSnapshot(8, new[] { 7 }),
                new LandNodeSnapshot(9, new[] { 3, 10 })
            };
            for (int i = 10; i <= 15; i++) nodes.Add(new LandNodeSnapshot(i, new[] { i - 1, i + 1 }));
            nodes.Add(new LandNodeSnapshot(16, new[] { 15 }));
            var board = new BoardGraph(nodes);

            var fc8 = new MonsterState
            {
                MonsterId = 2911, HeroId = MonsterDiceModel.HeroIdFirecracker_1016, Name = "FC8", DisplayName = "FC8",
                CurrentLandId = 8, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                HasLiveAttack = true, LiveAttack = 2, ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = 1, ActionWeight = 30, SpawnSequence = 1
            };
            var g0 = MakeGuard(2912, 0, 2);
            var p1 = MakePlayer(1, 0, 8, hp: 2, maxHp: 10);
            var p2 = MakePlayer(2, 1, -1, hp: 10, maxHp: 10, targetable: true, attackable: false, skillTargetable: false);
            var p3 = MakePlayer(3, 2, -1, hp: 9, maxHp: 10, targetable: false, attackable: true, skillTargetable: true);
            var p4 = MakePlayer(4, 3, 10, hp: 1, maxHp: 10, targetable: true, attackable: true, skillTargetable: false);

            var res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { fc8, g0 }, new[] { p1, p2, p3, p4 }, 1, candidateLandId: 8,
                context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.False(res.IsSafe);
            Assert.Equal(0.0, res.MinAnyAttackProbability, precision: 6);
            Assert.Equal(0.30, res.AnyAttackProbability, precision: 6);
        }

        [Fact]
        public void V14_R2_ReReview7_SkillOnlyCompressionOn1024TileGuardOnlyBoardIsLinearAndLowAlloc()
        {
            // Re-review #7: 1,024-tile fresh line board, FixedFour Guard@0, candidate@4, 1 unplaced skill-only teammate.
            // Must NOT construct O(N^2) per-tile shortest-path fields (was 371 MiB -> must be < 5 MiB!).
            var warmBoard = BuildLineBoard(32);
            var gWarm = MakeGuard(2913, 0, 1, diceMode: MonsterDiceMode.FixedFourIgnoreModifiers);
            var p1 = MakePlayer(1, 0, 4);
            var p2SkillOnly = MakePlayer(2, 1, -1, targetable: false, attackable: false, skillTargetable: true);
            var ctx = new LandingEvaluationContext { Difficulty = 4 };
            LandingThreatPredictor.EvaluateCandidate(warmBoard, new[] { gWarm }, new[] { p1, p2SkillOnly }, 1, 4, context: ctx);

            var board1024 = BuildLineBoard(1024);
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var sw = Stopwatch.StartNew();
            var res = LandingThreatPredictor.EvaluateCandidate(board1024, new[] { gWarm }, new[] { p1, p2SkillOnly }, 1, 4, context: ctx);
            sw.Stop();
            long alloc = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

            Assert.Equal(1.0, res.AnyAttackProbability, precision: 6);
            Assert.Equal(1.0, res.MinAnyAttackProbability, precision: 6);
            _output.WriteLine($"ReReview #7 1024-tile guard-only: {sw.Elapsed.TotalMilliseconds:F2} ms, {alloc / (1024.0 * 1024.0):F2} MB");
            Assert.True(alloc < 5L * 1024 * 1024, $"1024-tile guard-only alloc {alloc / (1024.0 * 1024.0):F2} MB exceeded 5 MB budget!");
        }

        [Fact]
        public void V14_R2_ReReview2_1_PlacedUnattackableTaunterDoesNotSuppressUpperBoundWidening()
        {
            // Re-review #2 (#1): Bidirectional square 0-1-2-3-0 + tail 3..16; P1 and d10 Guard@1 (from 0),
            // taunted by unattackable targetable P4@3; P2 & P3 ordinary unplaced.
            // Exact max across all 289 placements is 65.625% at (1,1); must not under-report 61.25%.
            var nodes = new List<LandNodeSnapshot>(17)
            {
                new LandNodeSnapshot(0, new[] { 1, 3 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1, 3 }),
                new LandNodeSnapshot(3, new[] { 2, 0, 4 })
            };
            for (int i = 4; i <= 15; i++) nodes.Add(new LandNodeSnapshot(i, new[] { i - 1, i + 1 }));
            nodes.Add(new LandNodeSnapshot(16, new[] { 15 }));
            var board = new BoardGraph(nodes);

            var guard = MakeGuard(2921, 1, 1, fromLandId: 0);
            guard.IsTaunted = true;
            guard.TauntTargetPlayerId = 4;
            var p1 = MakePlayer(1, 0, 1);
            var p2 = MakePlayer(2, 1, -1);
            var p3 = MakePlayer(3, 2, -1);
            var p4 = MakePlayer(4, 3, 3, targetable: true, attackable: false, skillTargetable: true);

            var res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { guard }, new[] { p1, p2, p3, p4 }, 1, candidateLandId: 1,
                context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.Equal(0.0, res.MinAnyAttackProbability, precision: 6);
            Assert.True(res.AnyAttackProbability >= 0.65625 - 1e-6, $"Expected >= 0.65625, got {res.AnyAttackProbability:F6}");
            Assert.True(res.HasUnresolvedThreats);
        }

        [Fact]
        public void V14_R2_ReReview2_2_TwoPureBlockersWithPhoenixUpdateGuardRowFloorAndExpectedCount()
        {
            // Re-review #2 (#2): Directed 0->{1,2}, {1,2}->3, 4->3, 3->5->6->...->22.
            // P1@3, d10 Guard@0 (+1 move), full-HP d10 Phoenix@4 acting second;
            // P2 & P3 unplaced attackable + skill-targetable pure blockers (!IsTargetable).
            // Exact across all 529 placements: Guard 0..100%, Phoenix 100%, total expected 1.00..2.00.
            var nodes = new List<LandNodeSnapshot>(23)
            {
                new LandNodeSnapshot(0, new[] { 1, 2 }),
                new LandNodeSnapshot(1, new[] { 3 }),
                new LandNodeSnapshot(2, new[] { 3 }),
                new LandNodeSnapshot(3, new[] { 5 }),
                new LandNodeSnapshot(4, new[] { 3 })
            };
            for (int i = 5; i <= 21; i++) nodes.Add(new LandNodeSnapshot(i, new[] { i + 1 }));
            nodes.Add(new LandNodeSnapshot(22, Array.Empty<int>()));
            var board = new BoardGraph(nodes);

            var guard = MakeGuard(2922, 0, 1, extraAddMove: 1);
            var phoenix = MakeGuard(2923, 4, 2, heroId: MonsterDiceModel.HeroIdPhoenix_1053);
            phoenix.ActiveSkillCooldownKnown = true;
            phoenix.ActiveSkillCooldownRemaining = 0;

            var p1 = MakePlayer(1, 0, 3);
            var p2 = MakePlayer(2, 1, -1, targetable: false, attackable: true, skillTargetable: true);
            var p3 = MakePlayer(3, 2, -1, targetable: false, attackable: true, skillTargetable: true);

            var res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { guard, phoenix }, new[] { p1, p2, p3 }, 1, candidateLandId: 3,
                context: new LandingEvaluationContext { Difficulty = 4 });

            Assert.Equal(2, res.Entries.Count);
            var guardEntry = Assert.Single(res.Entries, e => e.MonsterId == 2922);
            var phoenixEntry = Assert.Single(res.Entries, e => e.MonsterId == 2923);
            Assert.Equal(0.0, guardEntry.MinAttackProbabilityAcrossReachableStates, precision: 6);
            Assert.Equal(1.0, guardEntry.AttackProbability, precision: 6);
            Assert.Equal(1.0, phoenixEntry.MinAttackProbabilityAcrossReachableStates, precision: 6);
            Assert.Equal(1.0, phoenixEntry.AttackProbability, precision: 6);
            Assert.Equal(1.0, res.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, res.AnyAttackProbability, precision: 6);
            Assert.Equal(1.0, res.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(2.0, res.ExpectedAttackCount, precision: 6);
        }

        [Fact]
        public void V14_R2_ReReview2_3_IncompleteLowerBoundRelaxedToZeroStillFlagsHasUnresolvedThreats()
        {
            // Re-review #2 (#3): Directed 0->1, 1->{2,3,4,5}, {2,3,4,5}->6; FixedThree Guard@0, P1@6,
            // 3 unplaced pursuit-only later-seat teammates (343 > 256 joint fallback cap).
            // Must relax floor to 0, clear exact certainty, AND report HasUnresolvedThreats=true.
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 2, 3, 4, 5 }),
                new LandNodeSnapshot(2, new[] { 6 }),
                new LandNodeSnapshot(3, new[] { 6 }),
                new LandNodeSnapshot(4, new[] { 6 }),
                new LandNodeSnapshot(5, new[] { 6 }),
                new LandNodeSnapshot(6, Array.Empty<int>())
            });

            var guard = MakeGuard(2924, 0, 1, diceMode: MonsterDiceMode.FixedThreeIgnoreModifiers);
            var p1 = MakePlayer(1, 0, 6);
            var p2 = MakePlayer(2, 1, -1, targetable: true, attackable: false, skillTargetable: false);
            var p3 = MakePlayer(3, 2, -1, targetable: true, attackable: false, skillTargetable: false);
            var p4 = MakePlayer(4, 3, -1, targetable: true, attackable: false, skillTargetable: false);

            var res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { guard }, new[] { p1, p2, p3, p4 }, 1, candidateLandId: 6,
                context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.Equal(0.0, res.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, res.AnyAttackProbability, precision: 6);
            Assert.False(res.IsAnyAttackExactCertain);
            Assert.True(res.HasUnresolvedThreats);
        }

        [Fact]
        public void V14_R2_ReReview3_1_RetainedBossTargetIsNeverCompressedAsSkillOnly()
        {
            // Re-review #3 (#1): Directed 3->2, 2->{0,1}; P1@1, d10 1018@3 with ChasesProblemStudent=true and BossTargetPlayerId=2.
            // P2 alive, LandId=-1, IsTargetable=false, CanBeAttacked=false -> P2@1 gives 90.00%, must NOT return IsSafe=true!
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, Array.Empty<int>()),
                new LandNodeSnapshot(1, Array.Empty<int>()),
                new LandNodeSnapshot(2, new[] { 0, 1 }),
                new LandNodeSnapshot(3, new[] { 2 })
            });
            var m1018 = MakeGuard(2931, 3, 1, heroId: 1018);
            m1018.ChasesProblemStudent = true;
            m1018.BossTargetPlayerId = 2;
            var p1 = MakePlayer(1, 0, 1);
            var ctx = new LandingEvaluationContext { Difficulty = 4 };

            var p2SkillOnly = MakePlayer(2, 1, -1, targetable: false, attackable: false, skillTargetable: true);
            var res1 = LandingThreatPredictor.EvaluateCandidate(board, new[] { m1018 }, new[] { p1, p2SkillOnly }, 1, 1, context: ctx);
            Assert.False(res1.IsSafe);
            Assert.Single(res1.Entries);
            Assert.Equal(0.0, res1.MinAnyAttackProbability, precision: 6);
            Assert.Equal(0.90, res1.AnyAttackProbability, precision: 6);

            // Also verify completely untargetable retained boss target (IsSkillTargetable=false)
            var p2Untargetable = MakePlayer(2, 1, -1, targetable: false, attackable: false, skillTargetable: false);
            var res2 = LandingThreatPredictor.EvaluateCandidate(board, new[] { m1018 }, new[] { p1, p2Untargetable }, 1, 1, context: ctx);
            Assert.False(res2.IsSafe);
            Assert.Single(res2.Entries);
            Assert.Equal(0.0, res2.MinAnyAttackProbability, precision: 6);
            Assert.Equal(0.90, res2.AnyAttackProbability, precision: 6);
        }

        [Fact]
        public void V14_R2_ReReview3_2_CraneDisplacedAndUnplacedBlockersJointlyZeroGuardFloor()
        {
            // Re-review #3 (#2): 23-tile Guard/Phoenix fixture + ready immobile Crane@22 acting first.
            // P2@22 (unknown Born), P3 unplaced blocker, P4 unplaced pursuit-only, Born={1,2,12,13,14}, P1 Born=12.
            // P2 Born 1 + P3@2 blocks both diamond arms -> Guard 0..100%, Phoenix 100%, expected 1.00..2.00!
            var nodes = new List<LandNodeSnapshot>(23)
            {
                new LandNodeSnapshot(0, new[] { 1, 2 }),
                new LandNodeSnapshot(1, new[] { 3 }),
                new LandNodeSnapshot(2, new[] { 3 }),
                new LandNodeSnapshot(3, new[] { 5 }),
                new LandNodeSnapshot(4, new[] { 3 })
            };
            for (int i = 5; i <= 21; i++) nodes.Add(new LandNodeSnapshot(i, new[] { i + 1 }));
            nodes.Add(new LandNodeSnapshot(22, Array.Empty<int>()));
            var board = new BoardGraph(nodes);

            var crane = new MonsterState
            {
                MonsterId = 2932, HeroId = MonsterDiceModel.HeroIdCrane_1045, Name = "Crane22", DisplayName = "Crane22",
                CurrentLandId = 22, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = 1, ActionWeight = 50, SpawnSequence = 1
            };
            var guard = MakeGuard(2933, 0, 2, extraAddMove: 1);
            var phoenix = MakeGuard(2934, 4, 3, heroId: MonsterDiceModel.HeroIdPhoenix_1053);
            phoenix.ActiveSkillCooldownKnown = true;
            phoenix.ActiveSkillCooldownRemaining = 0;

            var p1 = MakePlayer(1, 0, 3, bornLandId: 12);
            var p2 = MakePlayer(2, 1, 22, targetable: false, attackable: true, skillTargetable: true, bornLandId: -1);
            var p3 = MakePlayer(3, 2, -1, targetable: false, attackable: true, skillTargetable: true, bornLandId: -1);
            var p4 = MakePlayer(4, 3, -1, targetable: true, attackable: false, skillTargetable: true, bornLandId: -1);

            var ctx = new LandingEvaluationContext
            {
                Difficulty = 4,
                TileStops = new Dictionary<int, TileStopFlags>
                {
                    [1] = TileStopFlags.BornTile,
                    [2] = TileStopFlags.BornTile,
                    [12] = TileStopFlags.BornTile,
                    [13] = TileStopFlags.BornTile,
                    [14] = TileStopFlags.BornTile
                }
            };
            var res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { crane, guard, phoenix }, new[] { p1, p2, p3, p4 }, 1, candidateLandId: 3, context: ctx);

            var guardEntry = Assert.Single(res.Entries, e => e.MonsterId == 2933);
            var phoenixEntry = Assert.Single(res.Entries, e => e.MonsterId == 2934);
            Assert.Equal(0.0, guardEntry.MinAttackProbabilityAcrossReachableStates, precision: 6);
            Assert.Equal(1.0, guardEntry.AttackProbability, precision: 6);
            Assert.Equal(1.0, phoenixEntry.MinAttackProbabilityAcrossReachableStates, precision: 6);
            Assert.Equal(1.0, res.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(2.0, res.ExpectedAttackCount, precision: 6);

            // Adjacent control: pure blocker P3 + pure attractor P4 on turn-start fork 0->{1,2}->3 (without Crane/P2).
            // P4@1 attracts Guard 100% onto arm 1 and P3@1 blocks it -> Guard 0..100%, expected 1.00..2.00!
            var resTurnFork = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { guard, phoenix }, new[] { p1, p3, p4 }, 1, candidateLandId: 3,
                context: new LandingEvaluationContext { Difficulty = 4 });
            var guardFork = Assert.Single(resTurnFork.Entries, e => e.MonsterId == 2933);
            Assert.Equal(0.0, guardFork.MinAttackProbabilityAcrossReachableStates, precision: 6);
            Assert.Equal(1.0, resTurnFork.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(2.0, resTurnFork.ExpectedAttackCount, precision: 6);
        }

        [Fact]
        public void V14_R2_ReReview3_3_LonelyHasteSuppressionByUnplacedTeammatesInFallback()
        {
            // Re-review #3 (#3): Directed chain 0->1->...->16, P1@6, d10 Lonely 1048@0 (+3 move, known-absent haste),
            // P2 (Crime=0) & P3 (Crime=1) unplaced targetable/skill-targetable/unattackable (289 > 256 -> fallback).
            // Both on 0 suppress +2 haste -> 80%; both on 5 keep +2 haste -> 100%. Must NOT certify 100%!
            var board = BuildDirectedChainBoard(17);
            var lonely = MakeGuard(2935, 0, 1, heroId: MonsterDiceModel.HeroIdLonelyBoss_1048, extraAddMove: 3);
            lonely.HasLonelyHasteKnown = true;
            lonely.HasLonelyHasteBuff = false;

            var p1 = MakePlayer(1, 0, 6);
            var p2 = MakePlayer(2, 1, -1, targetable: true, attackable: false, skillTargetable: true, crimeNum: 0);
            var p3 = MakePlayer(3, 2, -1, targetable: true, attackable: false, skillTargetable: true, crimeNum: 1);

            var res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { lonely }, new[] { p1, p2, p3 }, 1, candidateLandId: 6,
                context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.False(res.IsAnyAttackExactCertain);
            Assert.Equal(0.80, res.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.00, res.AnyAttackProbability, precision: 6);
            Assert.Equal(0.80, res.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(1.00, res.ExpectedAttackCount, precision: 6);
        }

        [Fact]
        public void V14_R2_ReReview4_1_RetainedBossTargetPreservedUnderSurvivingTeammateConstraint()
        {
            // Re-review #4 (#1): Bidirectional 0..8 + spur 3-9-10..16, ready ATK-2 Firecracker@8 before d10 boss@0.
            // P1 (2 HP)@8, P2 unplaced with all targetability/attackability flags false, P3 unplaced 9 HP attackable+skill-targetable,
            // P4@10 (1 HP, skill-immune). Both 1018 (ChasesProblemStudent) and 1047 (ChasesMandarinDuckMark) with BossTargetPlayerId=2
            // must preserve P2's retained chase under P3's surviving constraint (P2@4, P3@8 -> 30.00%, range 0.00%..30.00%).
            var nodes = new List<LandNodeSnapshot>(17)
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1, 3 }),
                new LandNodeSnapshot(3, new[] { 2, 4, 9 }),
                new LandNodeSnapshot(4, new[] { 3, 5 }),
                new LandNodeSnapshot(5, new[] { 4, 6 }),
                new LandNodeSnapshot(6, new[] { 5, 7 }),
                new LandNodeSnapshot(7, new[] { 6, 8 }),
                new LandNodeSnapshot(8, new[] { 7 }),
                new LandNodeSnapshot(9, new[] { 3, 10 })
            };
            for (int i = 10; i <= 15; i++) nodes.Add(new LandNodeSnapshot(i, new[] { i - 1, i + 1 }));
            nodes.Add(new LandNodeSnapshot(16, new[] { 15 }));
            var board = new BoardGraph(nodes);

            var fc8 = new MonsterState
            {
                MonsterId = 2941, HeroId = MonsterDiceModel.HeroIdFirecracker_1016, Name = "FC8", DisplayName = "FC8",
                CurrentLandId = 8, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                HasLiveAttack = true, LiveAttack = 2, ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = 1, ActionWeight = 30, SpawnSequence = 1
            };
            var p1 = MakePlayer(1, 0, 8, hp: 2, maxHp: 10);
            var p2 = MakePlayer(2, 1, -1, hp: 10, maxHp: 10, targetable: false, attackable: false, skillTargetable: false);
            var p3 = MakePlayer(3, 2, -1, hp: 9, maxHp: 10, targetable: false, attackable: true, skillTargetable: true);
            var p4 = MakePlayer(4, 3, 10, hp: 1, maxHp: 10, targetable: true, attackable: true, skillTargetable: false);
            var ctx = new LandingEvaluationContext { Difficulty = 4 };

            var m1018 = MakeGuard(2942, 0, 2, heroId: 1018);
            m1018.ChasesProblemStudent = true;
            m1018.BossTargetPlayerId = 2;
            var res1018 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { fc8, m1018 }, new[] { p1, p2, p3, p4 }, 1, candidateLandId: 8, context: ctx);
            Assert.False(res1018.IsSafe);
            Assert.Single(res1018.Entries);
            Assert.Equal(0.0, res1018.MinAnyAttackProbability, precision: 6);
            Assert.Equal(0.30, res1018.AnyAttackProbability, precision: 6);

            var m1047 = MakeGuard(2943, 0, 2, heroId: 1047);
            m1047.ChasesMandarinDuckMark = true;
            m1047.BossTargetPlayerId = 2;
            var res1047 = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { fc8, m1047 }, new[] { p1, p2, p3, p4 }, 1, candidateLandId: 8, context: ctx);
            Assert.False(res1047.IsSafe);
            Assert.Single(res1047.Entries);
            Assert.Equal(0.0, res1047.MinAnyAttackProbability, precision: 6);
            Assert.Equal(0.30, res1047.AnyAttackProbability, precision: 6);

            // Concrete witness P2@4, P3@8 must produce 30.00%
            var p2At4 = MakePlayer(2, 1, 4, hp: 10, maxHp: 10, targetable: false, attackable: false, skillTargetable: false);
            var p3At8 = MakePlayer(3, 2, 8, hp: 9, maxHp: 10, targetable: false, attackable: true, skillTargetable: true);
            var resWitness = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { fc8, m1018 }, new[] { p1, p2At4, p3At8, p4 }, 1, candidateLandId: 8, context: ctx);
            Assert.Equal(0.30, resWitness.AnyAttackProbability, precision: 6);
        }

        [Fact]
        public void V14_R2_ReReview4_2_CraneMissDoesNotExcludeSkillImmuneBlockerTile()
        {
            // Re-review #4 (#2): 23-tile Guard/Phoenix board with ready immobile Crane@1 acting first.
            // Skill-immune P1@3 (10 HP), unplaced skill-immune blocker P2 (10 HP), unplaced skill-targetable blocker P3 (Born=22, 10 HP).
            // P2@1 + P3@2 is legal (P2 is immune to Crane@1!) and blocks both diamond arms -> Guard 0..100%, Phoenix 100%, expected 1.00..2.00!
            var nodes = new List<LandNodeSnapshot>(23)
            {
                new LandNodeSnapshot(0, new[] { 1, 2 }),
                new LandNodeSnapshot(1, new[] { 3 }),
                new LandNodeSnapshot(2, new[] { 3 }),
                new LandNodeSnapshot(3, new[] { 5 }),
                new LandNodeSnapshot(4, new[] { 3 })
            };
            for (int i = 5; i <= 21; i++) nodes.Add(new LandNodeSnapshot(i, new[] { i + 1 }));
            nodes.Add(new LandNodeSnapshot(22, Array.Empty<int>()));
            var board = new BoardGraph(nodes);

            var crane = new MonsterState
            {
                MonsterId = 2944, HeroId = MonsterDiceModel.HeroIdCrane_1045, Name = "Crane1", DisplayName = "Crane1",
                CurrentLandId = 1, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = 1, ActionWeight = 50, SpawnSequence = 1
            };
            var guard = MakeGuard(2945, 0, 2, extraAddMove: 1);
            var phoenix = MakeGuard(2946, 4, 3, heroId: MonsterDiceModel.HeroIdPhoenix_1053);
            phoenix.ActiveSkillCooldownKnown = true;
            phoenix.ActiveSkillCooldownRemaining = 0;

            var p1 = MakePlayer(1, 0, 3, hp: 10, maxHp: 10, skillTargetable: false);
            var p2Immune = MakePlayer(2, 1, -1, hp: 10, maxHp: 10, targetable: false, attackable: true, skillTargetable: false);
            var p3Skill = MakePlayer(3, 2, -1, hp: 10, maxHp: 10, targetable: false, attackable: true, skillTargetable: true, bornLandId: 22);
            var ctx = new LandingEvaluationContext { Difficulty = 4 };

            var res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { crane, guard, phoenix }, new[] { p1, p2Immune, p3Skill }, 1, candidateLandId: 3, context: ctx);
            var guardEntry = Assert.Single(res.Entries, e => e.MonsterId == 2945);
            var phoenixEntry = Assert.Single(res.Entries, e => e.MonsterId == 2946);
            Assert.Equal(0.0, guardEntry.MinAttackProbabilityAcrossReachableStates, precision: 6);
            Assert.Equal(1.0, guardEntry.AttackProbability, precision: 6);
            Assert.Equal(1.0, phoenixEntry.MinAttackProbabilityAcrossReachableStates, precision: 6);
            Assert.Equal(1.0, res.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(2.0, res.ExpectedAttackCount, precision: 6);

            // Reversed teammate order control (skill-targetable before skill-immune): class dedup must NEVER collapse them!
            var p2SkillRev = MakePlayer(2, 1, -1, hp: 10, maxHp: 10, targetable: false, attackable: true, skillTargetable: true, bornLandId: 22);
            var p3ImmuneRev = MakePlayer(3, 2, -1, hp: 10, maxHp: 10, targetable: false, attackable: true, skillTargetable: false);
            var resRev = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { crane, guard, phoenix }, new[] { p1, p2SkillRev, p3ImmuneRev }, 1, candidateLandId: 3, context: ctx);
            var guardRev = Assert.Single(resRev.Entries, e => e.MonsterId == 2945);
            Assert.Equal(0.0, guardRev.MinAttackProbabilityAcrossReachableStates, precision: 6);
            Assert.Equal(1.0, resRev.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(2.0, resRev.ExpectedAttackCount, precision: 6);

            // Guard-only control (no Phoenix): P2@1 + P3@2 must yield 0.00% overall floor (100% survival)!
            var resGuardOnly = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { crane, guard }, new[] { p1, p2Immune, p3Skill }, 1, candidateLandId: 3, context: ctx);
            Assert.Equal(0.0, resGuardOnly.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, resGuardOnly.AnyAttackProbability, precision: 6);
        }

        [Fact]
        public void V14_R2_ReReview4_3_LonelyCraneMissOn512TileChainAvoidsQuadraticReverseSpfAllocations()
        {
            // Re-review #4 (#3): Directed chain 0->...->511, ready immobile Crane@0, then d10 Lonely@500 (+3 move,
            // known-absent haste), P1@506, one unplaced pursuit+skill-targetable unattackable P2 (BornLandId=0).
            // Previously allocated ~2,336 MiB per warmed call due to O(N^2) reverse SPFs inside missed-Crane checks.
            // Must now stay linear / low-allocation (< 8 MiB on 512 tiles, < 16 MiB on 1024 tiles) AND preserve exact 80%..100%!
            var ctx = new LandingEvaluationContext { Difficulty = 4 };
            MonsterState MakeCraneAt(long id, int landId, int rank) => new MonsterState
            {
                MonsterId = id, HeroId = MonsterDiceModel.HeroIdCrane_1045, Name = "Crane", DisplayName = "Crane",
                CurrentLandId = landId, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = rank, ActionWeight = 50, SpawnSequence = rank
            };
            MonsterState MakeLonelyAt(long id, int landId, int rank)
            {
                var l = MakeGuard(id, landId, rank, heroId: MonsterDiceModel.HeroIdLonelyBoss_1048, extraAddMove: 3);
                l.HasLonelyHasteKnown = true;
                l.HasLonelyHasteBuff = false;
                return l;
            }

            // Warmup on small chain
            var warmBoard = BuildDirectedChainBoard(32);
            LandingThreatPredictor.EvaluateCandidate(
                warmBoard,
                new[] { MakeCraneAt(2950, 0, 1), MakeLonelyAt(2951, 20, 2) },
                new[]
                {
                    MakePlayer(1, 0, 26),
                    MakePlayer(2, 1, -1, targetable: true, attackable: false, skillTargetable: true, bornLandId: 0)
                },
                1, candidateLandId: 26, context: ctx);

            for (int run = 0; run < 2; run++)
            {
                var board512 = BuildDirectedChainBoard(512);
                var monsters512 = new[] { MakeCraneAt(2952, 0, 1), MakeLonelyAt(2953, 500, 2) };
                var players512 = new[]
                {
                    MakePlayer(1, 0, 506),
                    MakePlayer(2, 1, -1, targetable: true, attackable: false, skillTargetable: true, bornLandId: 0)
                };
                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                var sw = Stopwatch.StartNew();
                var res512 = LandingThreatPredictor.EvaluateCandidate(board512, monsters512, players512, 1, candidateLandId: 506, context: ctx);
                sw.Stop();
                long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

                Assert.False(res512.IsAnyAttackExactCertain);
                Assert.Equal(0.80, res512.MinAnyAttackProbability, precision: 6);
                Assert.Equal(1.00, res512.AnyAttackProbability, precision: 6);
                Assert.True(allocBytes < 8L * 1024L * 1024L,
                    $"512-tile Lonely+Crane run {run} allocated {allocBytes / (1024.0 * 1024.0):F2} MiB in {sw.Elapsed.TotalMilliseconds:F2} ms (limit < 8 MiB)");
            }

            // 1,024-tile scaling control
            var board1024 = BuildDirectedChainBoard(1024);
            var monsters1024 = new[] { MakeCraneAt(2954, 0, 1), MakeLonelyAt(2955, 1012, 2) };
            var players1024 = new[]
            {
                MakePlayer(1, 0, 1018),
                MakePlayer(2, 1, -1, targetable: true, attackable: false, skillTargetable: true, bornLandId: 0)
            };
            long allocBefore1024 = GC.GetAllocatedBytesForCurrentThread();
            var res1024 = LandingThreatPredictor.EvaluateCandidate(board1024, monsters1024, players1024, 1, candidateLandId: 1018, context: ctx);
            long alloc1024 = GC.GetAllocatedBytesForCurrentThread() - allocBefore1024;
            Assert.Equal(0.80, res1024.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.00, res1024.AnyAttackProbability, precision: 6);
            Assert.True(alloc1024 < 16L * 1024L * 1024L,
                $"1024-tile Lonely+Crane allocated {alloc1024 / (1024.0 * 1024.0):F2} MiB (limit < 16 MiB)");

            // Skill-immune Lonely + missed-Crane control: Crane@0 covers {0..3} and Crane@4 covers {4..6};
            // on chain 0->...->16, P1@6 (skill-immune), P3 skill-targetable (Born=16) misses both Cranes so P3 is forced > 4,
            // while skill-immune P2 can STILL stand inside 0..4 and suppress Lonely@0's +2 haste (80%..100%, NOT certain 100%)!
            var chain17 = BuildDirectedChainBoard(17);
            var crane0 = MakeCraneAt(2956, 0, 1);
            var crane4 = MakeCraneAt(2957, 4, 2);
            var lonely0 = MakeLonelyAt(2958, 0, 3);
            var p1Imm = MakePlayer(1, 0, 6, skillTargetable: false);
            var p2Imm = MakePlayer(2, 1, -1, targetable: false, attackable: false, skillTargetable: false);
            var p3Sk = MakePlayer(3, 2, -1, targetable: false, attackable: false, skillTargetable: true, bornLandId: 16);
            var resImm = LandingThreatPredictor.EvaluateCandidate(
                chain17, new[] { crane0, crane4, lonely0 }, new[] { p1Imm, p2Imm, p3Sk }, 1, candidateLandId: 6, context: ctx);
            Assert.False(resImm.IsAnyAttackExactCertain);
            Assert.Equal(0.80, resImm.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.00, resImm.AnyAttackProbability, precision: 6);
        }

        [Fact]
        public void V14_R2_ReReview5_1_UnknownBornSkillTargetableBlockerNotFalselyExcludedByCraneMiss()
        {
            // Re-review #5 (#1): 23-tile Guard/Phoenix board + ready immobile Crane@1.
            // Skill-immune P1@3 (10 HP), unplaced skill-targetable blocker P2 (BornLandId=-1, 10 HP),
            // unplaced skill-targetable blocker P3 (BornLandId=22, 10 HP).
            // Witness P2@1 with Born=1 + P3@2: Crane hits P2 back to tile 1, misses P3@2 -> both Guard arms blocked!
            // Guard 0.00%..100.00%, expected 1.00..2.00 with Phoenix, and 0.00%..100.00% with Phoenix removed.
            var nodes = new List<LandNodeSnapshot>(23)
            {
                new LandNodeSnapshot(0, new[] { 1, 2 }),
                new LandNodeSnapshot(1, new[] { 3 }),
                new LandNodeSnapshot(2, new[] { 3 }),
                new LandNodeSnapshot(3, new[] { 5 }),
                new LandNodeSnapshot(4, new[] { 3 })
            };
            for (int i = 5; i <= 21; i++) nodes.Add(new LandNodeSnapshot(i, new[] { i + 1 }));
            nodes.Add(new LandNodeSnapshot(22, Array.Empty<int>()));
            var board = new BoardGraph(nodes);

            var crane = new MonsterState
            {
                MonsterId = 2961, HeroId = MonsterDiceModel.HeroIdCrane_1045, Name = "Crane1", DisplayName = "Crane1",
                CurrentLandId = 1, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = 1, ActionWeight = 50, SpawnSequence = 1
            };
            var guard = MakeGuard(2962, 0, 2, extraAddMove: 1);
            var phoenix = MakeGuard(2963, 4, 3, heroId: MonsterDiceModel.HeroIdPhoenix_1053);
            phoenix.ActiveSkillCooldownKnown = true;
            phoenix.ActiveSkillCooldownRemaining = 0;

            var p1 = MakePlayer(1, 0, 3, hp: 10, maxHp: 10, skillTargetable: false);
            var p2UnkBorn = MakePlayer(2, 1, -1, hp: 10, maxHp: 10, targetable: false, attackable: true, skillTargetable: true, bornLandId: -1);
            var p3Born22 = MakePlayer(3, 2, -1, hp: 10, maxHp: 10, targetable: false, attackable: true, skillTargetable: true, bornLandId: 22);
            var ctx = new LandingEvaluationContext { Difficulty = 4 };

            var res = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { crane, guard, phoenix }, new[] { p1, p2UnkBorn, p3Born22 }, 1, candidateLandId: 3, context: ctx);
            var guardEntry = Assert.Single(res.Entries, e => e.MonsterId == 2962);
            Assert.Equal(0.0, guardEntry.MinAttackProbabilityAcrossReachableStates, precision: 6);
            Assert.Equal(1.0, guardEntry.AttackProbability, precision: 6);
            Assert.Equal(1.0, res.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(2.0, res.ExpectedAttackCount, precision: 6);

            // Reversed teammate order control
            var p2Rev = MakePlayer(2, 1, -1, hp: 10, maxHp: 10, targetable: false, attackable: true, skillTargetable: true, bornLandId: 22);
            var p3Rev = MakePlayer(3, 2, -1, hp: 10, maxHp: 10, targetable: false, attackable: true, skillTargetable: true, bornLandId: -1);
            var resRev = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { crane, guard, phoenix }, new[] { p1, p2Rev, p3Rev }, 1, candidateLandId: 3, context: ctx);
            var guardRev = Assert.Single(resRev.Entries, e => e.MonsterId == 2962);
            Assert.Equal(0.0, guardRev.MinAttackProbabilityAcrossReachableStates, precision: 6);
            Assert.Equal(1.0, resRev.ExpectedAttackCountMin, precision: 6);
            Assert.Equal(2.0, resRev.ExpectedAttackCount, precision: 6);

            // Phoenix removed control -> 0.00%..100.00% any attack!
            var resGuardOnly = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { crane, guard }, new[] { p1, p2UnkBorn, p3Born22 }, 1, candidateLandId: 3, context: ctx);
            Assert.Equal(0.0, resGuardOnly.MinAnyAttackProbability, precision: 6);
            Assert.Equal(1.0, resGuardOnly.AnyAttackProbability, precision: 6);

            // Exactness control: when known Born tiles exclude tile 1 ({12, 13, 14}), P2 CANNOT return to tile 1 -> Guard floor stays 50.00%!
            var ctxBornFar = new LandingEvaluationContext
            {
                Difficulty = 4,
                TileStops = new Dictionary<int, TileStopFlags>
                {
                    [12] = TileStopFlags.BornTile,
                    [13] = TileStopFlags.BornTile,
                    [14] = TileStopFlags.BornTile
                }
            };
            var resFarBorn = LandingThreatPredictor.EvaluateCandidate(
                board, new[] { crane, guard, phoenix }, new[] { p1, p2UnkBorn, p3Born22 }, 1, candidateLandId: 3, context: ctxBornFar);
            var guardFar = Assert.Single(resFarBorn.Entries, e => e.MonsterId == 2962);
            Assert.Equal(0.50, guardFar.MinAttackProbabilityAcrossReachableStates, precision: 6);
            Assert.Equal(1.50, resFarBorn.ExpectedAttackCountMin, precision: 6);
        }

        [Fact]
        public void V14_R2_ReReview5_2_CraneLonely256TileChainSkipsUnreachableActorBornSplit()
        {
            // Re-review #5 (#2): Directed chain 0->...->N-1, Crane@0, Lonely@N-12 (+3, known-absent haste),
            // P1@N-6 with unknown Born (unreachable by Crane@0), P2 unplaced pursuit+skill-targetable unattackable (Born=0).
            // Previously enumerated 256 P2 placements x 256 P1 Born tiles at N=256 (~1,467 MiB / 380 ms).
            var ctx = new LandingEvaluationContext { Difficulty = 4 };
            MonsterState MakeCraneAt(long id, int landId, int rank) => new MonsterState
            {
                MonsterId = id, HeroId = MonsterDiceModel.HeroIdCrane_1045, Name = "Crane", DisplayName = "Crane",
                CurrentLandId = landId, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = rank, ActionWeight = 50, SpawnSequence = rank
            };
            MonsterState MakeLonelyAt(long id, int landId, int rank)
            {
                var l = MakeGuard(id, landId, rank, heroId: MonsterDiceModel.HeroIdLonelyBoss_1048, extraAddMove: 3);
                l.HasLonelyHasteKnown = true;
                l.HasLonelyHasteBuff = false;
                return l;
            }

            // Warmup JIT
            {
                var wb = BuildDirectedChainBoard(32);
                var wc = new LandingThreatCache();
                wc.GetOrComputeWithRevision(
                    wb, new[] { MakeCraneAt(2970, 0, 1), MakeLonelyAt(2971, 20, 2) },
                    new[]
                    {
                        MakePlayer(1, 0, 26, bornLandId: -1),
                        MakePlayer(2, 1, -1, targetable: true, attackable: false, skillTargetable: true, bornLandId: 0)
                    },
                    1, new[] { 26 }, 1, 1, 8, false, ctx);
            }

            foreach (var (n, maxMiB) in new[] { (128, 16.0), (256, 32.0), (257, 4.0), (512, 4.0), (1024, 4.0) })
            {
                var b = BuildDirectedChainBoard(n);
                var cache = new LandingThreatCache();
                int p1Tile = n - 6;
                var monsters = new[] { MakeCraneAt(2972, 0, 1), MakeLonelyAt(2973, n - 12, 2) };
                var players = new[]
                {
                    MakePlayer(1, 0, p1Tile, bornLandId: -1),
                    MakePlayer(2, 1, -1, targetable: true, attackable: false, skillTargetable: true, bornLandId: 0)
                };
                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                var resList = cache.GetOrComputeWithRevision(b, monsters, players, 1, new[] { p1Tile }, 1, 1, 8, false, ctx);
                long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                var res = Assert.Single(resList);
                Assert.False(res.IsAnyAttackExactCertain);
                Assert.Equal(0.80, res.MinAnyAttackProbability, precision: 6);
                Assert.Equal(1.00, res.AnyAttackProbability, precision: 6);
                double allocMiB = allocBytes / (1024.0 * 1024.0);
                Assert.True(allocMiB < maxMiB, $"N={n} allocated {allocMiB:F2} MiB (limit < {maxMiB:F1} MiB)");
            }

            // Reachable-actor control at N=256 (P1@2 with unknown Born IS inside Crane@0 range!):
            // Must avoid 256 x 256 nesting (< 64 MiB) while still exploring P1's Born destinations (0%..100%).
            {
                var b256 = BuildDirectedChainBoard(256);
                var cache = new LandingThreatCache();
                var monsters = new[] { MakeCraneAt(2974, 0, 1), MakeLonelyAt(2975, 244, 2) };
                var players = new[]
                {
                    MakePlayer(1, 0, 2, bornLandId: -1),
                    MakePlayer(2, 1, -1, targetable: true, attackable: false, skillTargetable: true, bornLandId: 0)
                };
                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                var resList = cache.GetOrComputeWithRevision(b256, monsters, players, 1, new[] { 2 }, 1, 1, 8, false, ctx);
                long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                var res = Assert.Single(resList);
                Assert.False(res.IsAnyAttackExactCertain);
                Assert.Equal(0.0, res.MinAnyAttackProbability, precision: 6);
                Assert.Equal(1.0, res.AnyAttackProbability, precision: 6);
                double allocMiB = allocBytes / (1024.0 * 1024.0);
                Assert.True(allocMiB < 64.0, $"Reachable P1@2 N=256 allocated {allocMiB:F2} MiB (limit < 64 MiB)");
            }

            // Portal-exit soundness control: P1 lands on portal@10 (far from Crane@0), teleports to portal@2 (in Crane@0 range)
            // with unknown Born; Crane@0 teleports P1 to Born (which could be tile 6 inside Lonely@5's attack range!).
            {
                var b20 = BuildDirectedChainBoard(20);
                var monsters = new[] { MakeCraneAt(2976, 0, 1), MakeGuard(2977, 5, 2) };
                var players = new[] { MakePlayer(1, 0, 10, bornLandId: -1) };
                var portalCtx = new LandingEvaluationContext
                {
                    Difficulty = 4,
                    TileLandTypes = new Dictionary<int, int>
                    {
                        [10] = LandingEvaluationContext.LandTypePortal,
                        [2] = LandingEvaluationContext.LandTypePortal
                    }
                };
                var resPortal = LandingThreatPredictor.EvaluateCandidate(b20, monsters, players, 1, candidateLandId: 10, context: portalCtx);
                Assert.False(resPortal.IsSafe);
                Assert.Equal(1.0, resPortal.AnyAttackProbability, precision: 6);
            }
        }

        [Fact]
        public void V14_R2_ReReview6_NestedTeammateAndActorBornBudgetAvoidsExplosion()
        {
            // Re-review #6: 256-tile directed chain, Crane@0, Lonely@244 (+3, known-absent haste), P1@2 (Born=-1).
            // (a) Marked Born {252..255} with unplaced unknown-Born P2-P4: previously 4^3 x 4 x 8 nested -> 167 MiB / 69 ms.
            // (b) 64 marked Born {192..255} with unplaced unknown-Born P2: previously 64 x 64 nested -> 278 MiB / 106 ms.
            // Both must stay well below budget while preserving exact probability bounds!
            MonsterState MakeCrane0() => new MonsterState
            {
                MonsterId = 2980, HeroId = MonsterDiceModel.HeroIdCrane_1045, Name = "Crane", DisplayName = "Crane",
                CurrentLandId = 0, FromLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero,
                ActionOrderRank = 1, ActionWeight = 50, SpawnSequence = 1
            };
            MonsterState MakeLonely244()
            {
                var l = MakeGuard(2981, 244, 2, heroId: MonsterDiceModel.HeroIdLonelyBoss_1048, extraAddMove: 3);
                l.HasLonelyHasteKnown = true;
                l.HasLonelyHasteBuff = false;
                return l;
            }

            // Warmup JIT
            {
                var wb = BuildDirectedChainBoard(256);
                var wStops = new Dictionary<int, TileStopFlags>
                {
                    [252] = TileStopFlags.BornTile, [253] = TileStopFlags.BornTile,
                    [254] = TileStopFlags.BornTile, [255] = TileStopFlags.BornTile
                };
                new LandingThreatCache().GetOrComputeWithRevision(
                    wb, new[] { MakeCrane0(), MakeLonely244() },
                    new[]
                    {
                        MakePlayer(1, 0, 2, bornLandId: -1),
                        MakePlayer(2, 1, -1, targetable: true, attackable: false, skillTargetable: true, bornLandId: 252)
                    },
                    1, new[] { 2 }, 1, 1, 8, false, new LandingEvaluationContext { Difficulty = 4, TileStops = wStops });
            }

            // (a) 3 unplaced unknown-Born teammates + 4 marked Born tiles {252..255} -> exact 30.00%..80.00%, < 24 MiB!
            {
                var b256 = BuildDirectedChainBoard(256);
                var stops4 = new Dictionary<int, TileStopFlags>
                {
                    [252] = TileStopFlags.BornTile, [253] = TileStopFlags.BornTile,
                    [254] = TileStopFlags.BornTile, [255] = TileStopFlags.BornTile
                };
                var players = new[]
                {
                    MakePlayer(1, 0, 2, bornLandId: -1),
                    MakePlayer(2, 1, -1, targetable: true, attackable: false, skillTargetable: true, bornLandId: -1),
                    MakePlayer(3, 2, -1, targetable: true, attackable: false, skillTargetable: true, bornLandId: -1),
                    MakePlayer(4, 3, -1, targetable: true, attackable: false, skillTargetable: true, bornLandId: -1)
                };
                var cache = new LandingThreatCache();
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                var list = cache.GetOrComputeWithRevision(
                    b256, new[] { MakeCrane0(), MakeLonely244() }, players, 1, new[] { 2 }, 1, 1, 8, false,
                    new LandingEvaluationContext { Difficulty = 4, TileStops = stops4 });
                double allocMiB = (GC.GetAllocatedBytesForCurrentThread() - a0) / (1024.0 * 1024.0);
                var res = Assert.Single(list);
                Assert.False(res.IsAnyAttackExactCertain);
                Assert.Equal(0.30, res.MinAnyAttackProbability, precision: 6);
                Assert.Equal(0.80, res.AnyAttackProbability, precision: 6);
                Assert.True(allocMiB < 24.0, $"3Tm 4Born allocated {allocMiB:F2} MiB (limit < 24 MiB)");
            }

            // (b) 1 unplaced unknown-Born teammate + 64 marked Born tiles {192..255} -> 0.00%..100.00%, < 40 MiB!
            {
                var b256 = BuildDirectedChainBoard(256);
                var stops64 = new Dictionary<int, TileStopFlags>(64);
                for (int t = 192; t <= 255; t++) stops64[t] = TileStopFlags.BornTile;
                var players = new[]
                {
                    MakePlayer(1, 0, 2, bornLandId: -1),
                    MakePlayer(2, 1, -1, targetable: true, attackable: false, skillTargetable: true, bornLandId: -1)
                };
                var cache = new LandingThreatCache();
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                var list = cache.GetOrComputeWithRevision(
                    b256, new[] { MakeCrane0(), MakeLonely244() }, players, 1, new[] { 2 }, 1, 1, 8, false,
                    new LandingEvaluationContext { Difficulty = 4, TileStops = stops64 });
                double allocMiB = (GC.GetAllocatedBytesForCurrentThread() - a0) / (1024.0 * 1024.0);
                var res = Assert.Single(list);
                Assert.False(res.IsAnyAttackExactCertain);
                Assert.Equal(0.0, res.MinAnyAttackProbability, precision: 6);
                Assert.Equal(1.0, res.AnyAttackProbability, precision: 6);
                Assert.True(allocMiB < 40.0, $"1Tm 64Born allocated {allocMiB:F2} MiB (limit < 40 MiB)");
            }
        }
    }
}
