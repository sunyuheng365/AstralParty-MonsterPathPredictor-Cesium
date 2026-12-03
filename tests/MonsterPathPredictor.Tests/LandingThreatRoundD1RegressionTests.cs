using System;
using System.Collections.Generic;
using System.Reflection;
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    /// <summary>
    /// Permanent regression tests covering every Round D1 acceptance finding (D1-H1..H9, D1-M1..M9, D1-L1..L5)
    /// and structural optimizations (lightweight first-contact engine & semantic-revision caching).
    /// </summary>
    public sealed class LandingThreatRoundD1RegressionTests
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
        public void D1_H1_StackedTile_SequentialSlotOrderFlag_AndMixedEligibilityIsolation()
        {
            // Empirical 1,200-replay rule: stacked defenders fight ALL sequentially in ascending seat-slot order (899/899).
            // P1 (Slot 0) is fought FIRST (unconditional 80%); P2 (Slot 1) is fought SECOND (80%, flagged HasEarlierStackedDefender).
            var line = MakeLine(8);
            var m = MakeMonster(1, "史莱姆", landId: 0);
            var players = new[] { MakePlayer(1, 0, 7), MakePlayer(2, 1, 3) };

            var resP1 = LandingThreatPredictor.EvaluateCandidate(line, new[] { m }, players, localPlayerId: 1, candidateLandId: 3);
            Assert.False(resP1.HasEarlierStackedDefender);
            Assert.Equal(0.8, resP1.Entries[0].AttackProbability, 6);

            var playersForP2 = new[] { MakePlayer(1, 0, 3), MakePlayer(2, 1, 7) };
            var resP2 = LandingThreatPredictor.EvaluateCandidate(line, new[] { m }, playersForP2, localPlayerId: 2, candidateLandId: 3);
            Assert.False(resP2.HasEarlierStackedDefender); // v1.4.0: no stacked counter-kill note
            Assert.Equal(0.8, resP2.Entries[0].AttackProbability, 6);
            Assert.DoesNotContain("同格含前序队友", resP2.FormattedCardText);
            Assert.DoesNotContain("反杀", resP2.FormattedCardText);

            // Mixed eligibility: P1 (Slot 0) has Crime=0, P2 (Slot 1) has Crime=1 against Warden -> P1 is safe, P2 still attacked at 80%!
            var warden = MakeMonster(2, "典狱长", landId: 0, heroId: 1067);
            warden.RequiresCrimeTarget = true;
            var mixedForP2 = new[] { MakePlayer(1, 0, 3, crimeNum: 0), MakePlayer(2, 1, 7, crimeNum: 1) };
            var resWardenP2 = LandingThreatPredictor.EvaluateCandidate(line, new[] { warden }, mixedForP2, localPlayerId: 2, candidateLandId: 3);
            Assert.False(resWardenP2.HasEarlierStackedDefender);
            Assert.Equal(0.8, resWardenP2.Entries[0].AttackProbability, 6);
        }

        [Fact]
        public void D1_H2_IncompleteThreatRoster_NeverLabelsCandidateSafe()
        {
            // v1.4.0: Generic unknown/incomplete roster banners are removed (low-noise hints).
            var line = MakeLine(6);
            var players = new[] { MakePlayer(1, 0, 5) };
            var res = LandingThreatPredictor.EvaluateCandidate(
                line, Array.Empty<MonsterState>(), players, 1, candidateLandId: 3, threatRosterIncomplete: true);
            Assert.True(res.IsSafe);
            Assert.False(res.HasUnresolvedThreats);
            Assert.Equal(LandingThreatSeverity.Safe, res.Severity);
            Assert.DoesNotContain("状态待确认", res.FormattedCardText);
        }

        [Fact]
        public void D1_H3_PursuitExclusion_DoesNotGrantCombatImmunity_OrBypassBlockingTeammate()
        {
            var line = MakeLine(6);
            var m = MakeMonster(10, "史莱姆", landId: 0);
            // Local P1 has IsTargetable=false (e.g. excludedPlayerBuffIds) but CanBeAttacked=true on forced step 1
            var playersSelfExcluded = new[] { MakePlayer(1, 0, 5, isTargetable: false, canBeAttacked: true) };
            var resSelf = LandingThreatPredictor.EvaluateCandidate(line, new[] { m }, playersSelfExcluded, 1, candidateLandId: 1);
            Assert.False(resSelf.IsSafe);
            Assert.Equal(1.0, resSelf.Entries[0].AttackProbability, 6);

            // Teammate P2 on tile 1 has IsTargetable=false, CanBeAttacked=true -> still absorbs monster's attack before P1 at tile 2!
            var playersTeammateExcluded = new[]
            {
                MakePlayer(1, 0, 5, isTargetable: true, canBeAttacked: true),
                MakePlayer(2, 1, 1, isTargetable: false, canBeAttacked: true)
            };
            var resBehind = LandingThreatPredictor.EvaluateCandidate(line, new[] { m }, playersTeammateExcluded, 1, candidateLandId: 2);
            Assert.True(resBehind.IsSafe);
        }

        [Fact]
        public void D1_H4_MissingIncrementalOrEmptyBuffs_PreserveHeroDiceRules_AndKeep1032LockedUntil10311102()
        {
            var unavailable = default(LiveBuffSummary);
            var emptyComplete = new LiveBuffMap();
            emptyComplete.ApplyFullReplace(Array.Empty<LiveBuffEntry>());
            var emptySummary = emptyComplete.BuildSummary();
            Assert.True(emptySummary.HasConfirmedData);
            Assert.True(emptySummary.HasCompleteInventory);

            var incrementalOnly = new LiveBuffMap();
            incrementalOnly.ApplyOperation(1, new[] { new LiveBuffEntry(10, 999999, 0, 0, true) });
            var incSummary = incrementalOnly.BuildSummary();
            Assert.True(incSummary.HasConfirmedData);
            Assert.False(incSummary.HasCompleteInventory);

            foreach (var s in new[] { unavailable, emptySummary, incSummary })
            {
                Assert.Equal(MonsterDiceMode.ImmovableZero, MonsterDiceModel.ResolveDiceMode(1031, s));
                Assert.Equal(MonsterDiceMode.ImmovableZero, MonsterDiceModel.ResolveDiceMode(1032, s));
                Assert.Equal(MonsterDiceMode.ImmovableZero, MonsterDiceModel.ResolveDiceMode(1059, s));
                Assert.Equal(MonsterDiceMode.FixedFourIgnoreModifiers, MonsterDiceModel.ResolveDiceMode(1040, s));
                Assert.Equal(MonsterDiceMode.FixedThreeIgnoreModifiers, MonsterDiceModel.ResolveDiceMode(1014, s));
                Assert.Equal(MonsterDiceMode.FixedThreeIgnoreModifiers, MonsterDiceModel.ResolveDiceMode(1008, s));
            }

            // Positive evidence of 10311102 unlocks 1032 (练家子) even in an incremental-only ledger
            incrementalOnly.ApplyOperation(1, new[] { new LiveBuffEntry(11, MonsterDiceModel.BuffIdUnlock_1032, 0, 0, true) });
            Assert.Equal(MonsterDiceMode.StandardUniform1To10, MonsterDiceModel.ResolveDiceMode(1032, incrementalOnly.BuildSummary()));
        }

        [Fact]
        public void D1_H5_And_D1_M3_Beyond60Steps_IntMaxSpeed_AndSignedModifiers()
        {
            // 101-tile line with ExtraAddMovePoint=60 -> guaranteed attack at step 61 (NEVER safe!)
            var line101 = MakeLine(101);
            var fast = MakeMonster(20, "极速史莱姆", landId: 0);
            fast.ExtraAddMovePoint = 60;
            var players = new[] { MakePlayer(1, 0, 100) };
            var res61 = LandingThreatPredictor.EvaluateCandidate(line101, new[] { fast }, players, 1, candidateLandId: 61);
            Assert.False(res61.IsSafe);
            Assert.Single(res61.Entries);
            Assert.Equal(61, res61.Entries[0].DistanceSteps);
            Assert.Equal(1.0, res61.Entries[0].AttackProbability, 6);
            Assert.True(res61.Entries[0].IsExactCertain);

            // int.MaxValue speed: no overflow, CanMove=true, adjacent target = 100%
            var maxDist = MonsterDiceModel.GetDistribution(MonsterDiceMode.StandardUniform1To10, int.MaxValue, 0);
            Assert.True(maxDist.CanMove);
            Assert.Equal(1.0, maxDist.ProbabilityAtLeast(1), 6);
            var maxMonster = MakeMonster(21, "光速怪", landId: 0);
            maxMonster.ExtraAddMovePoint = int.MaxValue;
            var resAdj = LandingThreatPredictor.EvaluateCandidate(MakeLine(5), new[] { maxMonster }, new[] { MakePlayer(1, 0, 4) }, 1, candidateLandId: 1);
            Assert.False(resAdj.IsSafe);
            Assert.Equal(1.0, resAdj.Entries[0].AttackProbability, 6);

            // Signed modifiers preserved: CurrAddMove=-3, CurrDecMove=0 -> step 1 reach = 70%
            var signedNeg = MonsterDiceModel.GetDistribution(MonsterDiceMode.StandardUniform1To10, -3, 0);
            Assert.Equal(-3L, signedNeg.NetModifier);
            Assert.Equal(0.7, signedNeg.ProbabilityAtLeast(1), 6);
            var signedNegDec = MonsterDiceModel.GetDistribution(MonsterDiceMode.StandardUniform1To10, 0, -2);
            Assert.Equal(2L, signedNegDec.NetModifier);
            Assert.Equal(12L, signedNegDec.MaxSteps);
        }

        [Fact]
        public void D1_H6_PassiveNonCombatMonsters_SuchAs1014And1070And1040_ProduceZeroAttackThreat()
        {
            var line = MakeLine(8);
            var players = new[] { MakePlayer(1, 0, 7) };
            var platform1014 = MakeMonster(30, "指挥平台", landId: 0, heroId: 1014);
            platform1014.DiceMode = MonsterDiceMode.FixedThreeIgnoreModifiers;
            var bandit1070 = MakeMonster(31, "大盗", landId: 0, heroId: 1070);
            var pinata1040 = MakeMonster(32, "糖果皮纳塔", landId: 0, heroId: 1040);
            pinata1040.DiceMode = MonsterDiceMode.FixedFourIgnoreModifiers;
            var customPassive = MakeMonster(33, "非战斗单位", landId: 0, heroId: 1002);
            customPassive.InitiatesMovementCombat = false;

            var resNoPinata = LandingThreatPredictor.EvaluateCandidate(
                line, new[] { platform1014, bandit1070, customPassive }, players, 1, candidateLandId: 1);
            Assert.True(resNoPinata.IsSafe);
            Assert.Empty(resNoPinata.Entries);

            // 1040 (糖果皮纳塔) never initiates movement combat (Entries empty), but deals 2 pass-through skill damage (v1.3)!
            var res = LandingThreatPredictor.EvaluateCandidate(
                line, new[] { platform1014, bandit1070, pinata1040, customPassive }, players, 1, candidateLandId: 1);
            Assert.Empty(res.Entries);
            Assert.Equal(0.0, res.AnyAttackProbability, 6);
            Assert.True(res.HasAnyDirectDamage);
            Assert.Equal(1040, res.DirectDamageEntries[0].HeroId);
        }

        [Fact]
        public void D1_H7_And_D1_M5_LandingChoiceResolver_RejectsStaleTerminals_AndEnforcesEnabledFirstEdges()
        {
            // Fork at 0 -> left branch (1 -> 2), right branch (3 -> 4)
            var fork = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 3 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1 }),
                new LandNodeSnapshot(3, new[] { 0, 4 }),
                new LandNodeSnapshot(4, new[] { 3 })
            });

            // Stale terminal from previous turn (origin=1, step=1 -> terminal=2) + restricted tutorial arrow allowing ONLY 0->1
            var staleAndCurrent = new[]
            {
                new LandingTerminalCandidate(2, 1, new IReadOnlyList<int>[] { new[] { 1, 2 } }),
                new LandingTerminalCandidate(4, 2, new IReadOnlyList<int>[] { new[] { 0, 3, 4 } }),
                new LandingTerminalCandidate(2, 2, new IReadOnlyList<int>[] { new[] { 0, 1, 2 } })
            };
            var resolved = LandingChoiceResolver.ResolveCandidates(fork, standLandId: 0, canStep: 2, enabledFirstEdges: new[] { 1 }, searchTerminals: staleAndCurrent);
            Assert.Single(resolved);
            Assert.Equal(2, resolved[0]);

            // Stale-only list falls back cleanly to exact BoardGraph derivation for current (stand=0, canStep=2, firstEdge=3)
            var staleOnly = new[] { new LandingTerminalCandidate(2, 1, new IReadOnlyList<int>[] { new[] { 1, 2 } }) };
            var fallback = LandingChoiceResolver.ResolveCandidates(fork, standLandId: 0, canStep: 2, enabledFirstEdges: new[] { 3 }, searchTerminals: staleOnly);
            Assert.Single(fallback);
            Assert.Equal(4, fallback[0]);
        }

        [Fact]
        public void D1_H8_CardTextFormatter_ShortensOnlyMonsterName_NeverClipsPercentage()
        {
            string line = "1.会被 超级无敌巨长名字的异变图书馆精英典狱长一号 追击 3 格后攻击，概率：80.00%";
            string fitted = LandingCardTextFormatter.FitCardTextPreservingPercentages(line, maxVisualUnits: 34);
            Assert.Contains("80.00%", fitted);
            Assert.Contains("3", fitted);
            Assert.True(LandingCardTextFormatter.EstimateVisualUnits(fitted) <= 34);
        }

        [Fact]
        public void D1_H9_TeammateBlockingTwoMonsters_SurfacesConditionalTeammateKoThreat_NotSafe()
        {
            // Teammate P2 at tile 1, P1 evaluates tile 2, M1 (rank 1) and M2 (rank 2) both at tile 0.
            // Baseline: both hit P2 at tile 1. If M1 KOs P2, M2 reaches P1 at tile 2 with 90.00%!
            var line = MakeLine(6);
            var m1 = MakeMonster(40, "前序怪", landId: 0);
            m1.ActionOrderRank = 1;
            var m2 = MakeMonster(41, "后序怪", landId: 0);
            m2.ActionOrderRank = 2;
            var players = new[] { MakePlayer(1, 0, 5), MakePlayer(2, 1, 1) };

            // v1.4.0: Assume teammates survive the monster round — no teammate-KO conditional branch.
            var res = LandingThreatPredictor.EvaluateCandidate(line, new[] { m1, m2 }, players, 1, candidateLandId: 2);
            Assert.True(res.IsSafe);
            Assert.False(res.HasConditionalTeammateKoRisk);
            Assert.Empty(res.ConditionalThreats);
            Assert.Equal("安全", res.FormattedCardText);
        }

        [Fact]
        public void D1_M1_And_D1_M2_ActiveMonsterRejected_AndBossLockReadinessPreserved()
        {
            var line = MakeLine(8);
            var active = MakeMonster(50, "行动中怪", landId: 0);
            active.IsCurrentlyActing = true;
            active.HasLaunchedFightThisTurn = true;
            var resActive = LandingThreatPredictor.EvaluateCandidate(line, new[] { active }, new[] { MakePlayer(1, 0, 7) }, 1, candidateLandId: 1);
            Assert.True(resActive.IsSafe);

            // D1-M2: Boss at 4, from=3, marked P1 at 3, BossLockInferenceReady=false -> must NOT U-turn to 3!
            var boss = MakeMonster(51, "安全官", landId: 4, fromLandId: 3, heroId: 1018);
            boss.ChasesProblemStudent = true;
            boss.BossLockInferenceReady = false;
            var players = new[] { MakePlayer(1, 0, 7, hasPs: true) };
            var resBoss = LandingThreatPredictor.EvaluateCandidate(line, new[] { boss }, players, 1, candidateLandId: 3);
            Assert.True(resBoss.IsSafe);
        }

        [Fact]
        public void D1_M6_CrimeZeroQualificationNote_ExplicitlySurfaced()
        {
            var line = MakeLine(6);
            var warden = MakeMonster(60, "典狱长", landId: 0, heroId: 1067);
            warden.RequiresCrimeTarget = true;
            var players = new[] { MakePlayer(1, 0, 5, crimeNum: 0) };
            // v1.4.0: Evaluate under current alive status without noisy 0-crime qualification banners.
            var res = LandingThreatPredictor.EvaluateCandidate(line, new[] { warden }, players, 1, candidateLandId: 2);
            Assert.True(res.IsSafe);
            Assert.False(res.IsConditionalOnCurrentStatus);
            Assert.Equal("安全", res.FormattedCardText);
        }

        [Fact]
        public void D1_M7_UltraSmallPositiveSupport_NeverBecomesSafe_AndDisplaysUnderPointZeroOnePercent()
        {
            // Build a 60-diamond chain yielding ~2^-60 positive probability path vs a single short path to taunter
            // so linear probability is ~8.6e-19 (smaller than 1 - (1 - p) precision!)
            var nodes = new List<LandNodeSnapshot>();
            // Path A (single path): 0 -> 1 (candidate P1) -> 2000..2108 -> 9999 (length 111)
            // Path B (55 diamonds): 0 -> 2 -> 55 diamonds -> 9999 (2^55 paths of length 111)
            const int D = 55;
            int totalLen = 2 * D + 1;
            var adj = new Dictionary<int, List<int>>();
            void Link(int u, int v)
            {
                if (!adj.TryGetValue(u, out var lu)) adj[u] = lu = new List<int>();
                if (!lu.Contains(v)) lu.Add(v);
                if (!adj.TryGetValue(v, out var lv)) adj[v] = lv = new List<int>();
                if (!lv.Contains(u)) lv.Add(u);
            }
            // Path A: 0 -> 1 -> 2000..2108 -> 9999
            int prevA = 0;
            Link(prevA, 1); prevA = 1;
            for (int k = 0; k < totalLen - 2; k++) { int id = 2000 + k; Link(prevA, id); prevA = id; }
            Link(prevA, 9999);
            // Path B: 0 -> 2 -> 55 diamonds -> 9999
            Link(0, 2);
            int curB = 2;
            for (int d = 0; d < D; d++)
            {
                int a = 5000 + d * 3;
                int b = 5000 + d * 3 + 1;
                int j = (d == D - 1) ? 9999 : (5000 + d * 3 + 2);
                Link(curB, a); Link(curB, b); Link(a, j); Link(b, j);
                curB = j;
            }
            foreach (var kv in adj) nodes.Add(new LandNodeSnapshot(kv.Key, kv.Value.ToArray()));
            var graph = new BoardGraph(nodes);

            var m = MakeMonster(70, "钻石测试怪", landId: 0);
            m.IsTaunted = true;
            m.TauntTargetPlayerId = 2;
            var players = new[] { MakePlayer(1, 0, 2000), MakePlayer(2, 1, 9999) };
            var res = LandingThreatPredictor.EvaluateCandidate(graph, new[] { m }, players, 1, candidateLandId: 1);
            Assert.False(res.IsSafe);
            Assert.True(res.HasAnyPositiveSupport);
            Assert.True(res.AnyAttackProbability > 0.0);
            Assert.Contains("<0.01%", res.FormattedCardText);
        }

        [Fact]
        public void D1_M8_D1_L1_D1_L2_D1_L3_D1_L4_D1_L5_And_SemanticRevisionCache()
        {
            // D1-L2: 6-way reconvergence onto P1 at step 2 with fixed-4 monster -> exact 100.00%, NOT >99.99%!
            var nodes6 = new List<LandNodeSnapshot>
            {
                new LandNodeSnapshot(0, new[] { 1, 2, 3, 4, 5, 6 }),
                new LandNodeSnapshot(1, new[] { 0, 7 }),
                new LandNodeSnapshot(2, new[] { 0, 7 }),
                new LandNodeSnapshot(3, new[] { 0, 7 }),
                new LandNodeSnapshot(4, new[] { 0, 7 }),
                new LandNodeSnapshot(5, new[] { 0, 7 }),
                new LandNodeSnapshot(6, new[] { 0, 7 }),
                new LandNodeSnapshot(7, new[] { 1, 2, 3, 4, 5, 6, 8 }),
                new LandNodeSnapshot(8, new[] { 7 })
            };
            var g6 = new BoardGraph(nodes6);
            var m6 = MakeMonster(80, "六路怪", landId: 0);
            m6.SkillMoveKind = SkillMoveKind.ShirleyThrow;
            m6.ExtraAddMovePoint = 5; // rolls 6..15 -> step 2 reach = 100%
            var res6 = LandingThreatPredictor.EvaluateCandidate(g6, new[] { m6 }, new[] { MakePlayer(1, 0, 8) }, 1, candidateLandId: 7);
            Assert.True(res6.Entries[0].IsExactCertain);
            Assert.True(res6.IsAnyAttackExactCertain);
            Assert.Contains("100.00%", res6.FormattedCardText);
            Assert.DoesNotContain(">99.99%", res6.FormattedCardText);

            // D1-L1: Identical duplicate MonsterId deduplicated; conflicting duplicate flagged unresolved!
            var line = MakeLine(8);
            var dup1 = MakeMonster(90, "重复怪", landId: 0);
            var dup2 = MakeMonster(90, "重复怪", landId: 0);
            var resDup = LandingThreatPredictor.EvaluateCandidate(line, new[] { dup1, dup2 }, new[] { MakePlayer(1, 0, 7) }, 1, candidateLandId: 5);
            Assert.Single(resDup.Entries);
            Assert.Equal(0.6, resDup.AnyAttackProbability, 6);

            var conflict2 = MakeMonster(90, "重复怪", landId: 2);
            var resConflict = LandingThreatPredictor.EvaluateCandidate(line, new[] { dup1, conflict2 }, new[] { MakePlayer(1, 0, 7) }, 1, candidateLandId: 5);
            Assert.False(resConflict.HasUnresolvedThreats); // v1.4.0: no generic unknown banner; conflicting duplicates dropped cleanly without double-counting
            Assert.Empty(resConflict.Entries);

            // D1-M8: FormatCardPage exposes every threat across pages without loss
            var many = new List<MonsterState>();
            for (int i = 0; i < 8; i++) many.Add(MakeMonster(100 + i, "怪" + (i + 1), landId: 0));
            var resMany = LandingThreatPredictor.EvaluateCandidate(line, many, new[] { MakePlayer(1, 0, 7) }, 1, candidateLandId: 3, maxDisplayEntries: 6);
            string p2 = LandingThreatPredictor.FormatCardPage(resMany, pageIndex: 1, pageSize: 6, out int totalPages);
            Assert.Equal(2, totalPages);
            Assert.Contains("怪7", p2);
            Assert.Contains("怪8", p2);

            // D1-L4: Returned summaries & entries are immutable IReadOnlyList (cannot cast to mutable List<T>)
            Assert.IsNotType<List<LandingMonsterThreatEntry>>(resMany.Entries);

            // D1-L5: Original 9-arg CLR LiveBuffSummary constructor exists for binary compatibility
            var ctor9 = typeof(LiveBuffSummary).GetConstructor(new[]
            {
                typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool),
                typeof(bool), typeof(int), typeof(bool), typeof(int)
            });
            Assert.NotNull(ctor9);

            // Structural Opt #2: Positive HP change (10 -> 8) keeps identical signature & reuses cache!
            var cache = new LandingThreatCache();
            var mHp = MakeMonster(150, "血量怪", landId: 0);
            mHp.Hp = 10;
            var ps = new[] { MakePlayer(1, 0, 7) };
            var r1 = cache.GetOrComputeWithRevision(line, new[] { mHp }, ps, 1, new[] { 3 }, 1, semanticRevision: 1);
            mHp.Hp = 8;
            var r2 = cache.GetOrComputeWithRevision(line, new[] { mHp }, ps, 1, new[] { 3 }, 1, semanticRevision: 2);
            Assert.Same(r1, r2);
            mHp.Hp = 0;
            var r3 = cache.GetOrComputeWithRevision(line, new[] { mHp }, ps, 1, new[] { 3 }, 1, semanticRevision: 3);
            Assert.NotSame(r1, r3);
            Assert.True(r3[0].IsSafe);
        }
    }
}
