using System;
using System.Collections.Generic;
using System.Diagnostics;
using Xunit;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Tests
{
    /// <summary>
    /// Permanent Round D5 regression tests (Core-Only CI safe, cross-platform Windows + Linux).
    /// Covers D5-H4, D5-H8, D5-M1, D5-M3, D5-M4, D5-M7, and D5-L2.
    /// </summary>
    public sealed class LandingThreatRoundD5RegressionTests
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

        private sealed class MalformedInitConfigStore : IConfigStore
        {
            public bool SaveCalled;
            public long StoreRevision => 1;
            public ConfigReloadStatus ReloadIfChanged() => ConfigReloadStatus.Failed;
            public bool TrySaveIfRevisionMatches(long expectedRevision, bool onlyIfDirty, out bool conflict, out bool reloadFailed, out bool externalReloadedAfterSave)
            {
                SaveCalled = true;
                conflict = false;
                reloadFailed = true;
                externalReloadedAfterSave = false;
                return false;
            }
            public bool Has(string key) => string.Equals(key, "showLandingThreatHints", StringComparison.Ordinal);
            public bool TryGetInt(string key, out int value) { value = 0; return false; }
            public string GetString(string key, string fallback) => fallback;
            public int GetInt(string key, int fallback) => fallback;
            public float GetFloat(string key, float fallback) => fallback;
            // Simulates lenient SDK parsing {"showLandingThreatHints":false}junk even though strict JSON validation failed!
            public bool GetBool(string key, bool fallback) =>
                string.Equals(key, "showLandingThreatHints", StringComparison.Ordinal) ? false : fallback;
            public void Set(string key, bool value) { }
            public void Set(string key, int value) { }
            public void Set(string key, float value) { }
            public void Set(string key, string value) { }
            public void SetDescription(string key, string description) { }
        }

        [Fact]
        public void D5_H4_ChoiceGenerationGuard_RejectsMissingSerial_AndFirstObsWithoutRoadVisuals()
        {
            var guard = new LandingChoiceGenerationGuard();
            var r1 = new object();
            var r2 = new object();

            // Missing or zero serial MUST be rejected as unverified!
            Assert.False(guard.IsSearchFreshForChoice(0, hasConsistentActionSn: false, r1, r2, isDestroyedPriorGeneration: false, hasLiveRoadVisuals: true));
            Assert.False(guard.IsSearchFreshForChoice(0, hasConsistentActionSn: true, r1, r2, isDestroyedPriorGeneration: false, hasLiveRoadVisuals: true));

            // First observation with no prior closed/confirmed ref MUST require live road visuals (completed GeneratePath)!
            Assert.False(guard.IsSearchFreshForChoice(501, hasConsistentActionSn: true, r1, r2, isDestroyedPriorGeneration: false, hasLiveRoadVisuals: false));
            Assert.True(guard.IsSearchFreshForChoice(501, hasConsistentActionSn: true, r1, r2, isDestroyedPriorGeneration: false, hasLiveRoadVisuals: true));
        }

        [Fact]
        public void D5_H8_ClampedHpTransform_ExactAcrossZeroClamp_ZeroFlood_And770Heals()
        {
            // Case 1: 5/10 HP, -8, then 512 x 0 -> exact 0 HP!
            var tf1 = default(LiveHpFormula.ClampedHpTransform);
            tf1.Compose(realHp: 0, realChangeHp: -8, reportedMaxHp: 10);
            for (int i = 0; i < 512; i++)
                tf1.Compose(realHp: 0, realChangeHp: 0, reportedMaxHp: 10);
            Assert.Equal(0, tf1.Evaluate(priorHp: 5, priorMaxHp: 10));

            // Case 2: 5/10 HP, -8, +2 -> exact 2 HP (and starting from 10/10 -> 4 HP)!
            var tf2 = default(LiveHpFormula.ClampedHpTransform);
            tf2.Compose(0, -8, 10);
            tf2.Compose(0, 2, 10);
            Assert.Equal(2, tf2.Evaluate(5, 10));
            Assert.Equal(4, tf2.Evaluate(10, 10));

            // Case 3: 1 HP + 770 x (+1) with positive MaxHp=1000 -> exact 771 HP;
            // and with reportedMaxHp=0 -> 0 HP matching shipped BattleProperty.OnLifeChanged IL (D6-H7)!
            var tf3 = default(LiveHpFormula.ClampedHpTransform);
            for (int i = 0; i < 770; i++)
                tf3.Compose(0, 1, 1000);
            Assert.Equal(771, tf3.Evaluate(1, 1000));

            var tfZeroCap = default(LiveHpFormula.ClampedHpTransform);
            for (int i = 0; i < 770; i++)
                tfZeroCap.Compose(0, 1, 0);
            Assert.Equal(0, tfZeroCap.Evaluate(1, 0));
            Assert.Equal(0, LiveHpFormula.Apply(1, 0, 0, 1, 0));
        }

        [Fact]
        public void D5_M1_FailedInitialReload_ReturnsSafeDefaults_NotMalformedSdkValue()
        {
            var coord = new ConfigPersistenceCoordinator();
            var store = new MalformedInitConfigStore();
            var loaded = coord.Load(store, isInitial: true, k => k, null, out bool saveOk);

            Assert.False(saveOk);
            Assert.False(store.SaveCalled);
            // Must keep default true instead of adopting unvalidated false from {"showLandingThreatHints":false}junk!
            Assert.True(loaded.ShowLandingThreatHints);
        }

        [Fact]
        public void D5_M3_CardAndBadgeCombinedRiskAgree_BothStackedTwoAttackers_AndIndependentlyCertainPlusUnresolved1004()
        {
            var board = LinearBoard(4);

            // Case A: Two certain attackers + earlier stacked defender P1 on tile 1 (local P2 evaluates tile 1).
            // Minimum is 0.00%, baseline is 100.00% -> full card MUST display range 0.00%~100.00% (never >99.99%)!
            var playersA = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, Name = "P1", LandId = 1, IsAlive = true, IsTargetable = true, CanBeAttacked = true },
                new TrackedPlayer { PlayerId = 2, Slot = 1, Name = "P2", LandId = 3, IsAlive = true, IsTargetable = true, CanBeAttacked = true }
            };
            var m1 = new MonsterState { MonsterId = 10, Name = "猫头鹰1", DisplayName = "猫头鹰1", HeroId = 1005, Hp = 8, MaxHp = 8, HasHp = true, IsNormalAggressive = true, InitiatesMovementCombat = true, CurrentLandId = 0, ActionOrderRank = 1 };
            var m2 = new MonsterState { MonsterId = 11, Name = "猫头鹰2", DisplayName = "猫头鹰2", HeroId = 1005, Hp = 8, MaxHp = 8, HasHp = true, IsNormalAggressive = true, InitiatesMovementCombat = true, CurrentLandId = 0, ActionOrderRank = 2 };

            // v1.4.0: No stacked counter-kill reduction — two certain attackers yield exact 100.00% and expected 2.00!
            var sumA = LandingThreatPredictor.EvaluateCandidate(board, new[] { m1, m2 }, playersA, localPlayerId: 2, candidateLandId: 1);
            Assert.Equal(1.0, sumA.AnyAttackProbability, 6);
            Assert.Equal(2.0, sumA.ExpectedAttackCount, 6);
            Assert.True(sumA.BaselineAnyAttackIsExactCertain);
            Assert.True(sumA.IsAnyAttackExactCertain);
            Assert.Contains("受击率：100.00%，次数期望：2.00", sumA.FullCardText);
            Assert.DoesNotContain(">99.99%", sumA.FullCardText);

            // Case B: One independently certain attacker + awake-assumed 1004 (on skill CD so pre-move direct damage cannot KO P2) -> exact 100.00%, expected 2.00!
            var playersB = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 2, Slot = 1, Name = "P2", LandId = 3, Hp = 10, MaxHp = 10, HasHp = true, IsAlive = true, IsTargetable = true, CanBeAttacked = true }
            };
            var bossUnknownOnCd = new MonsterState { MonsterId = 12, Name = "海盗王嘎呜", DisplayName = "海盗王嘎呜", HeroId = 1004, Hp = 80, MaxHp = 80, HasHp = true, IsNormalAggressive = true, InitiatesMovementCombat = true, HasUnresolvedCombatState = true, ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 2, CurrentLandId = 0, ActionOrderRank = 2 };
            var sumB = LandingThreatPredictor.EvaluateCandidate(board, new[] { m1, bossUnknownOnCd }, playersB, localPlayerId: 2, candidateLandId: 1);
            Assert.Equal(1.0, sumB.AnyAttackProbability, 6);
            Assert.Equal(2.0, sumB.ExpectedAttackCount, 6);
            Assert.True(sumB.IsAnyAttackExactCertain);
            Assert.Contains("受击率：100.00%，次数期望：2.00", sumB.FullCardText);

            // Case B2: Even when 1004's pre-move direct-damage skill is ready (0~8 dmg), player KO during the round is not modeled -> exact 2.00 expected attacks and no lethal hint!
            var bossUnknownReady = new MonsterState { MonsterId = 12, Name = "海盗王嘎呜", DisplayName = "海盗王嘎呜", HeroId = 1004, Hp = 80, MaxHp = 80, HasHp = true, IsNormalAggressive = true, InitiatesMovementCombat = true, HasUnresolvedCombatState = true, CurrentLandId = 0, ActionOrderRank = 2 };
            var sumBReady = LandingThreatPredictor.EvaluateCandidate(board, new[] { m1, bossUnknownReady }, playersB, localPlayerId: 2, candidateLandId: 1);
            Assert.Equal(1.0, sumBReady.AnyAttackProbability, 6);
            Assert.Equal(2.0, sumBReady.ExpectedAttackCountMin, 6);
            Assert.Equal(2.0, sumBReady.ExpectedAttackCount, 6);
            Assert.True(sumBReady.IsAnyAttackExactCertain);
            Assert.False(sumBReady.DirectDamageLethalRisk);
            Assert.Contains("受击率：100.00%，次数期望：2.00", sumBReady.FullCardText);
            Assert.DoesNotContain("致死", sumBReady.FullCardText);
        }

        [Fact]
        public void D5_M4_KnownPassiveMonsterWithUnresolvedField_DoesNotMakeLandingUncertain()
        {
            var board = LinearBoard(4);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, Name = "P1", LandId = 3, IsAlive = true, IsTargetable = true, CanBeAttacked = true }
            };
            var passive1005 = new MonsterState
            {
                MonsterId = 30, Name = "友方召唤物", DisplayName = "友方召唤物", HeroId = 1005,
                Hp = 10, MaxHp = 10, HasHp = true,
                IsNormalAggressive = false, InitiatesMovementCombat = false,
                HasUnresolvedCombatState = true, CurrentLandId = 0, ActionOrderRank = 1
            };

            var summary = LandingThreatPredictor.EvaluateCandidate(board, new[] { passive1005 }, players, localPlayerId: 1, candidateLandId: 1);
            Assert.True(summary.IsSafe);
            Assert.False(summary.HasUnresolvedThreats);
        }

        [Fact]
        public void D5_M7_MissingEdgeOnCycle_With100000Steps_CompletesInstantlyWithMinimalAllocation()
        {
            // Exact Codex D5-M7 reproduction: triangle cycle 0-1-2-0 with missing search edge 2 and canStep=100000.
            var triangle = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 2 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 0, 1 })
            });
            var sw = Stopwatch.StartNew();
            Assert.True(LandingChoiceResolver.HasAnyNonBacktrackingWalk(triangle, 0, 2, 100000));
            var terminals = LandingChoiceResolver.ComputeGraphReachableTerminals(triangle, 0, 100000, new[] { 2 });
            sw.Stop();

            Assert.Single(terminals);
            Assert.True(sw.ElapsedMilliseconds < 200, "Cycle check should run in <200ms, took " + sw.ElapsedMilliseconds + "ms");
        }

        [Fact]
        public void D5_L2_LongNonPercentDigitRun_30000Digits_WrapsInLinearTime()
        {
            string input = new string('9', 30000);
            var sw = Stopwatch.StartNew();
            string wrapped = LandingCardTextFormatter.FitCardTextPreservingPercentages(input, 25);
            sw.Stop();

            Assert.True(wrapped.Length > 30000);
            Assert.True(sw.ElapsedMilliseconds < 100, "30,000-digit wrap should run in linear O(N) time (<100ms), took " + sw.ElapsedMilliseconds + "ms");
        }
    }
}
