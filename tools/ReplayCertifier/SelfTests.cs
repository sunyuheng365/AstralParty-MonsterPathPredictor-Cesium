using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.ReplayCertifier
{
    public static class SelfTests
    {
        private sealed class StubDecoder : IProtocolDecoder
        {
            private readonly Dictionary<int, object> _byToken = new();
            public int Register(object obj) { int tok = _byToken.Count + 1; _byToken[tok] = obj; return tok; }
            public dynamic TryDecode(string typeName, byte[] payload)
            {
                if (payload == null || payload.Length < 4) return null;
                int tok = BinaryPrimitives.ReadInt32BigEndian(payload);
                return _byToken.TryGetValue(tok, out var obj) ? obj : null;
            }
        }

        public sealed class StubHero
        {
            public int HeroId { get; set; }
            public int MonsterType { get; set; }
            public int NodeId { get; set; }
            public int BackNodeId { get; set; } = -1;
            public int[] FrontNodeIds { get; set; } = Array.Empty<int>();
            public int Hp { get; set; } = 10;
            public int MaxHp { get; set; } = 10;
            public int Gold { get; set; } = 10;
            public int CrimeNum { get; set; }
            public bool NotSelect { get; set; }
            public long BossTargetId { get; set; }
            public Dictionary<int, object> Buffs { get; set; }
        }

        public sealed class StubUnit { public long Id { get; set; } public int Slot { get; set; } public int ChangeSlot { get; set; } = -1; public StubHero Hero { get; set; } }
        public sealed class StubRoom { public long Id { get; set; } public long StartTime { get; set; } public int MapId { get; set; } = 82016; public int MapIndex { get; set; } public int Round { get; set; } = 1; public List<StubUnit> Players { get; set; } = new(); public List<StubUnit> Monsters { get; set; } = new(); }
        public sealed class StubRunning { public StubRoom Room { get; set; } }
        public sealed class StubFinish { public int Winner { get; set; } public string ReplayId { get; set; } public long RoomId { get; set; } public long FinishTime { get; set; } }
        public sealed class StubActionStart { public long PlayerId { get; set; } }
        public sealed class StubHp { public long PlayerId { get; set; } public int CurrHp { get; set; } public int ChangeHp { get; set; } public int RealHp { get; set; } public int RealChangeHp { get; set; } public int MaxHp { get; set; } }

        private sealed class StubHttpHandler : HttpMessageHandler
        {
            private readonly Func<string, HttpResponseMessage> _responder;
            public StubHttpHandler(Func<string, HttpResponseMessage> responder) => _responder = responder;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
                => Task.FromResult(_responder(request.RequestUri!.ToString()));
        }
        public sealed class StubThrowDice { public long PlayerId { get; set; } public bool ForceDir { get; set; } }
        public sealed class StubMove { public long PlayerId { get; set; } public int[] NodeIds { get; set; } public bool End { get; set; } }
        public sealed class StubGold { public int ChangeGold { get; set; } public int CurrGold { get; set; } }
        public sealed class StubPlaceInner { public int NodeId { get; set; } public int BackNodeId { get; set; } = -1; public int[] FrontNodeIds { get; set; } = Array.Empty<int>(); }
        public sealed class StubPlace { public StubPlaceInner Place { get; set; } }
        public sealed class StubNotSelect { public bool NotSelect { get; set; } }
        public sealed class StubEffect { public long PlayerId { get; set; } public object Hp { get; set; } public StubGold Gold { get; set; } public object CrimeNum { get; set; } public StubNotSelect NotSelect { get; set; } public object Disappear { get; set; } public object Buff { get; set; } public StubPlace Place { get; set; } }
        public sealed class StubCause { public long Id { get; set; } }
        public sealed class StubBuffSource { public int Id { get; set; } }
        public sealed class StubBuffInfo { public long UniqueId { get; set; } public int BuffId { get; set; } public int Progress { get; set; } public StubBuffSource Source { get; set; } }
        public sealed class StubBuffOp { public int Op { get; set; } public StubBuffInfo Buff { get; set; } public Dictionary<long, object> Buffs { get; set; } }
        public sealed class StubSnap { public long PlayerId { get; set; } public StubRoom Room { get; set; } }
        public sealed class StubMonsterRefresh { public StubUnit Monster { get; set; } }
        public sealed class StubBattleUnit { public long PlayerId { get; set; } }
        public sealed class StubBattleInner { public long BattleId { get; set; } public StubBattleUnit Attacker { get; set; } public StubBattleUnit Defender { get; set; } }
        public sealed class StubBattle { public StubBattleInner Battle { get; set; } }
        public sealed class StubRoundNotify { public int Round { get; set; } public long PlayerId { get; set; } }
        public sealed class StubPursuit { public long PlayerId { get; set; } public int NodeId { get; set; } public int BackId { get; set; } = -1; public int[] FrontIds { get; set; } = Array.Empty<int>(); public bool Exit { get; set; } }
        public sealed class StubAttr { public long PlayerId { get; set; } public StubCause Cause { get; set; } public List<StubEffect> EffectDatas { get; set; } = new(); }
        public sealed class StubMoveEffectBucket { public List<StubAttr> Effects { get; set; } = new(); }
        public sealed class StubSkillMoveEffect { public long PlayerId { get; set; } public Dictionary<int, StubMoveEffectBucket> EffectData { get; set; } = new(); }
        public sealed class StubMapIndexChange { public int MapId { get; set; } public int NewIndex { get; set; } }

        private static byte[] MakeFrame(short cmdId, int token)
        {
            var buf = new byte[10];
            BinaryPrimitives.WriteInt16BigEndian(buf.AsSpan(0, 2), cmdId);
            BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(2, 4), 4);
            BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(6, 4), token);
            return buf;
        }

        private static byte[] ConcatFrames(params byte[][] frames) => frames.SelectMany(f => f).ToArray();

        private static BoardCatalog BuildTestCatalog(int mapId, string nodesJson)
        {
            var catalog = new BoardCatalog();
            string tmpMap = Path.Combine(Path.GetTempPath(), "certifier-st-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(tmpMap, $"{{\"id\":{mapId},\"name\":\"Test\",\"nodes\":[{nodesJson}]}}");
                catalog.LoadJsonFile(tmpMap);
            }
            finally { try { if (File.Exists(tmpMap)) File.Delete(tmpMap); } catch { } }
            return catalog;
        }

        private static void PopulatePassingBaseline(CertificationSummary s)
        {
            s.Buckets["MidWalkFork"].Total = 200;
            s.Buckets["MidWalkFork"].DetTotal = 200;
            s.Buckets["MidWalkFork"].DetHits = 200;
            s.Buckets["ThiefFork"].Total = 20;
            s.Buckets["ThiefFork"].DetTotal = 20;
            s.Buckets["ThiefFork"].DetHits = 20;
        }

        public static int RunAll()
        {
            var t = new GateThresholds();

            // Test 1: 1/1 aggro, 0/0 thief, 0 bins -> MUST FAIL with InsufficientSample
            var emptyLike = new CertificationSummary { ReplaysAttempted = 1, ReplaysVerified = 1 };
            emptyLike.Buckets["MidWalkFork"].Total = 1;
            emptyLike.Buckets["MidWalkFork"].DetTotal = 1;
            emptyLike.Buckets["MidWalkFork"].DetHits = 1;
            var e1 = ReportWriter.EvaluateGates(emptyLike, t);
            if (e1.Passed || e1.AggroGate != GateStatus.InsufficientSample ||
                e1.ThiefGate != GateStatus.InsufficientSample || e1.CalibrationGate != GateStatus.InsufficientSample)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 1): empty-sample summary falsely passed.");
                return 1;
            }

            // Test 2: MissingPrediction > 0 -> CoverageGate MUST FAIL
            var missingPred = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10, MissingPredictions = 1 };
            PopulatePassingBaseline(missingPred);
            missingPred.ProbBins["50%"] = new ProbBin { Opp = 40, SumPred = 20.0, Chosen = 20 };
            var e2 = ReportWriter.EvaluateGates(missingPred, t);
            if (e2.Passed || e2.CoverageGate != GateStatus.Fail)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 2): MissingPredictions did not fail coverage gate.");
                return 1;
            }

            // Test 3: 50/50 directional Red bias MUST FAIL
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(23, new[] { 22, 55, 24 }),
                new LandNodeSnapshot(22, new[] { 23 }),
                new LandNodeSnapshot(55, new[] { 23 }),
                new LandNodeSnapshot(24, new[] { 23 })
            });
            var exits = new List<ForkExitPrediction>
            {
                new() { NextLandId = 22, ConditionalProbability = 0.5 },
                new() { NextLandId = 55, ConditionalProbability = 0.5 }
            };
            var biased = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
            PopulatePassingBaseline(biased);
            for (int i = 0; i < 40; i++) ReplayEvaluator.RecordMultiBranchCalibration(board, 23, exits, actualNext: 22, biased.ProbBins);
            var e3 = ReportWriter.EvaluateGates(biased, t);
            if (e3.Passed || e3.CalibrationGate != GateStatus.Fail || biased.ProbBins["50%"].Opp != 40 || biased.ProbBins["50%"].Chosen != 40)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 3): 50/50 Red bias went undetected.");
                return 1;
            }

            // Test 4: FrontAuditStats JSON serialization non-empty
            var fa = new FrontAuditStats { SpawnF1 = 5, SpawnF1Actual = 5, StopMulti = 3, StopMultiRedBlue = 3 };
            string json = System.Text.Json.JsonSerializer.Serialize(fa);
            if (!json.Contains("\"SpawnF1\":5", StringComparison.Ordinal) || !json.Contains("\"StopMultiRedBlue\":3", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 4): FrontAuditStats serialized empty: " + json);
                return 1;
            }

            // Test 5: BoardCatalog out-of-bounds mapIndex MUST return false
            var cat5 = BuildTestCatalog(82016, "{\"id\":1,\"neighbors\":[2]},{\"id\":2,\"neighbors\":[1]}");
            if (!cat5.TryGetGraph(82016, 0, out _) || cat5.TryGetGraph(82016, 1, out _) || cat5.TryGetGraph(82016, -1, out _))
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 5): BoardCatalog out-of-bounds mapIndex fell back.");
                return 1;
            }

            // Test 6: Out-of-support 50/50 MUST fail GATE 0
            var oos = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
            PopulatePassingBaseline(oos);
            for (int i = 0; i < 20; i++)
            {
                if (!ReplayEvaluator.RecordMultiBranchCalibration(board, 23, exits, actualNext: 22, oos.ProbBins)) oos.OutOfSupportPredictions++;
                if (!ReplayEvaluator.RecordMultiBranchCalibration(board, 23, exits, actualNext: 24, oos.ProbBins)) oos.OutOfSupportPredictions++;
            }
            var e6 = ReportWriter.EvaluateGates(oos, t);
            if (e6.Passed || e6.CoverageGate != GateStatus.Fail || oos.OutOfSupportPredictions != 20)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 6): Out-of-support 50/50 went undetected.");
                return 1;
            }

            // Test 7: 3-way symmetric 30/60/0 bias MUST fail GATE 3
            var board3 = new BoardGraph(new[]
            {
                new LandNodeSnapshot(1, new[] { 2, 3, 4, 5 }),
                new LandNodeSnapshot(2, new[] { 1 }),
                new LandNodeSnapshot(3, new[] { 1 }),
                new LandNodeSnapshot(4, new[] { 1 }),
                new LandNodeSnapshot(5, new[] { 1 })
            });
            var exits3 = new List<ForkExitPrediction>
            {
                new() { NextLandId = 2, ConditionalProbability = 1.0 / 3.0 },
                new() { NextLandId = 3, ConditionalProbability = 1.0 / 3.0 },
                new() { NextLandId = 4, ConditionalProbability = 1.0 / 3.0 }
            };
            var biased3 = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
            PopulatePassingBaseline(biased3);
            for (int i = 0; i < 30; i++) ReplayEvaluator.RecordMultiBranchCalibration(board3, 1, exits3, actualNext: 2, biased3.ProbBins);
            for (int i = 0; i < 60; i++) ReplayEvaluator.RecordMultiBranchCalibration(board3, 1, exits3, actualNext: 3, biased3.ProbBins);
            var e7 = ReportWriter.EvaluateGates(biased3, t);
            if (e7.Passed || e7.CalibrationGate != GateStatus.Fail)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 7): 3-way 30/60/0 bias went undetected.");
                return 1;
            }

            // Test 8: Nested & flat cache discovery + nested backfill path resolution
            string tmpCache = Path.Combine(Path.GetTempPath(), "certifier-cache-" + Guid.NewGuid().ToString("N"));
            try
            {
                string nestedDir = Path.Combine(tmpCache, "1788434495879811");
                string nestedFile = Path.Combine(nestedDir, "1788434495879811");
                Directory.CreateDirectory(nestedDir);
                File.WriteAllBytes(nestedFile, new byte[1200]);
                File.WriteAllBytes(Path.Combine(tmpCache, "1788434495879812"), new byte[1200]);
                var discovered = Program.DiscoverCachedReplayIds(tmpCache);
                string resolvedNested = Program.ResolveCachedReplayPath(tmpCache, "1788434495879811");
                string saveNested = Program.ResolveSaveCachePath(tmpCache, "1788434495879811", resolvedNested);
                string saveDirOnly = Program.ResolveSaveCachePath(tmpCache, "1788434495879811", null);
                if (!discovered.Contains("1788434495879811") || !discovered.Contains("1788434495879812") ||
                    resolvedNested != nestedFile || saveNested != nestedFile || saveDirOnly != nestedFile)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 8): Nested/flat cache discovery or backfill path failed.");
                    return 1;
                }
            }
            finally { try { if (Directory.Exists(tmpCache)) Directory.Delete(tmpCache, true); } catch { } }

            // Test 9: Zero-denominator accuracy formats as "N/A" and exports JSON null (not 0.0)
            if (ReportWriter.FormatAccuracy(0, 0) != "N/A" || ReportWriter.FormatAccuracy(1, 1, 3) != "100.000%")
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 9a): FormatAccuracy mismatch.");
                return 1;
            }
            string tmpJson = Path.Combine(Path.GetTempPath(), "certifier-zero-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                ReportWriter.PrintAndExport(new CertificationSummary(), cat5, 0.1, t, tmpJson, null);
                string exported = File.ReadAllText(tmpJson);
                using var doc = System.Text.Json.JsonDocument.Parse(exported);
                if (doc.RootElement.GetProperty("aggressiveDeterministic").GetProperty("accuracy").ValueKind != System.Text.Json.JsonValueKind.Null ||
                    doc.RootElement.GetProperty("thiefDeterministic").GetProperty("accuracy").ValueKind != System.Text.Json.JsonValueKind.Null)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 9b): Zero-denominator JSON accuracy was not null.");
                    return 1;
                }
            }
            finally { try { if (File.Exists(tmpJson)) File.Delete(tmpJson); } catch { } }

            // Test 10: IllegalMoveEdges > 0 AND inconsistent Bucket Total MUST fail GATE 0
            var illegal = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10, IllegalMoveEdges = 1 };
            PopulatePassingBaseline(illegal);
            illegal.ProbBins["50%"] = new ProbBin { Opp = 40, SumPred = 20.0, Chosen = 20 };
            if (ReportWriter.EvaluateGates(illegal, t).CoverageGate != GateStatus.Fail)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 10a): IllegalMoveEdges did not fail GATE 0.");
                return 1;
            }
            var badSum = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
            PopulatePassingBaseline(badSum);
            badSum.Buckets["ThiefFork"].Total = 25; // DetTotal=20 + ProbTotal=0 != 25
            badSum.ProbBins["50%"] = new ProbBin { Opp = 40, SumPred = 20.0, Chosen = 20 };
            if (ReportWriter.EvaluateGates(badSum, t).CoverageGate != GateStatus.Fail)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 10b): Bucket Total != DetTotal + ProbTotal did not fail GATE 0.");
                return 1;
            }

            // Test 11: Production EvaluateBytes stream lifecycle enforcement ([1003,1016] ok; [1016,1003], [1003,1016,1003], [1003] fail)
            var forkCatalog = BuildTestCatalog(82016,
                "{\"id\":1,\"neighbors\":[2]},{\"id\":2,\"neighbors\":[3,4,1]},{\"id\":3,\"neighbors\":[2]},{\"id\":4,\"neighbors\":[2]},{\"id\":5,\"neighbors\":[]}");
            var dec11 = new StubDecoder();
            int tokRun11 = dec11.Register(new StubRunning { Room = new StubRoom { MapId = 82016, MapIndex = 0, Round = 1 } });
            int tokFin11 = dec11.Register(new StubFinish());
            var ok11 = ReplayEvaluator.EvaluateBytes("ok", ConcatFrames(MakeFrame(1003, tokRun11), MakeFrame(1016, tokFin11)), dec11, forkCatalog);
            var rev11 = ReplayEvaluator.EvaluateBytes("rev", ConcatFrames(MakeFrame(1016, tokFin11), MakeFrame(1003, tokRun11)), dec11, forkCatalog);
            var dup11 = ReplayEvaluator.EvaluateBytes("dup", ConcatFrames(MakeFrame(1003, tokRun11), MakeFrame(1016, tokFin11), MakeFrame(1003, tokRun11)), dec11, forkCatalog);
            var trunc11 = ReplayEvaluator.EvaluateBytes("trunc", MakeFrame(1003, tokRun11), dec11, forkCatalog);
            if (ok11.ReplaysVerified != 1 || ok11.TruncatedOrCorrupt != 0 ||
                rev11.ReplaysVerified != 0 || rev11.TruncatedOrCorrupt != 1 ||
                dup11.ReplaysVerified != 0 || dup11.TruncatedOrCorrupt != 1 ||
                trunc11.ReplaysVerified != 0 || trunc11.TruncatedOrCorrupt != 1)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 11): Production EvaluateBytes lifecycle ordering check failed.");
                return 1;
            }

            // Test 12: Multi-subgroup equal-prob exits (1/3,1/3,1/6,1/6) with 40/60/20/0 AND 32/32/16/40 MUST fail GATE 3
            var board4 = new BoardGraph(new[]
            {
                new LandNodeSnapshot(1, new[] { 2, 3, 4, 5, 6 }),
                new LandNodeSnapshot(2, new[] { 1 }),
                new LandNodeSnapshot(3, new[] { 1 }),
                new LandNodeSnapshot(4, new[] { 1 }),
                new LandNodeSnapshot(5, new[] { 1 }),
                new LandNodeSnapshot(6, new[] { 1 })
            });
            var exits4 = new List<ForkExitPrediction>
            {
                new() { NextLandId = 2, ConditionalProbability = 1.0 / 3.0 },
                new() { NextLandId = 3, ConditionalProbability = 1.0 / 3.0 },
                new() { NextLandId = 4, ConditionalProbability = 1.0 / 6.0 },
                new() { NextLandId = 5, ConditionalProbability = 1.0 / 6.0 }
            };
            var subBiasA = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
            PopulatePassingBaseline(subBiasA);
            for (int i = 0; i < 40; i++) ReplayEvaluator.RecordMultiBranchCalibration(board4, 1, exits4, 2, subBiasA.ProbBins);
            for (int i = 0; i < 60; i++) ReplayEvaluator.RecordMultiBranchCalibration(board4, 1, exits4, 3, subBiasA.ProbBins);
            for (int i = 0; i < 20; i++) ReplayEvaluator.RecordMultiBranchCalibration(board4, 1, exits4, 4, subBiasA.ProbBins);
            if (ReportWriter.EvaluateGates(subBiasA, t).CalibrationGate != GateStatus.Fail)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 12a): 1/3,1/3,1/6,1/6 (40/60/20/0) subgroup bias went undetected.");
                return 1;
            }
            var subBiasB = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
            PopulatePassingBaseline(subBiasB);
            for (int i = 0; i < 32; i++) ReplayEvaluator.RecordMultiBranchCalibration(board4, 1, exits4, 2, subBiasB.ProbBins);
            for (int i = 0; i < 32; i++) ReplayEvaluator.RecordMultiBranchCalibration(board4, 1, exits4, 3, subBiasB.ProbBins);
            for (int i = 0; i < 16; i++) ReplayEvaluator.RecordMultiBranchCalibration(board4, 1, exits4, 4, subBiasB.ProbBins);
            for (int i = 0; i < 40; i++) ReplayEvaluator.RecordMultiBranchCalibration(board4, 1, exits4, 5, subBiasB.ProbBins);
            if (ReportWriter.EvaluateGates(subBiasB, t).CalibrationGate != GateStatus.Fail)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 12b): 1/3,1/3,1/6,1/6 (32/32/16/40) last-exit bias went undetected.");
                return 1;
            }

            // Test 13: Thief multi-branch out-of-support move (predicts 3/4 50/50, actually U-turns to 1) MUST fail GATE 0
            var dec13 = new StubDecoder();
            int tokRun13 = dec13.Register(new StubRunning
            {
                Room = new StubRoom
                {
                    MapId = 82016,
                    Monsters = new List<StubUnit> { new StubUnit { Id = 100, Hero = new StubHero { HeroId = 1001, MonsterType = 1, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 } } } }
                }
            });
            int tokRoll13 = dec13.Register(new StubThrowDice { PlayerId = 100 });
            int tokMove13 = dec13.Register(new StubMove { PlayerId = 100, NodeIds = new[] { 1, 2, 1 } });
            int tokFin13 = dec13.Register(new StubFinish());
            var res13 = ReplayEvaluator.EvaluateBytes("thief-oos",
                ConcatFrames(MakeFrame(1003, tokRun13), MakeFrame(5022, tokRoll13), MakeFrame(5028, tokMove13), MakeFrame(1016, tokFin13)),
                dec13, forkCatalog);
            if (res13.OutOfSupportPredictions != 1 || res13.Buckets["ThiefFork"].ProbTotal != 1 || res13.Buckets["ThiefFork"].Total != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 13): Thief out-of-support missed (oos={res13.OutOfSupportPredictions}, prob={res13.Buckets["ThiefFork"].ProbTotal}).");
                return 1;
            }

            // Test 14: End-to-end EvaluateBytes protocol state invariants:
            //   14a: Unreached 1096 effect on tile 3 must be discarded on next 5022 (never drain player gold).
            //   14b: Off-turn monster 5028 must NOT mutate active monster's stepped/startedOnFork state.
            //   14c: Normal 5028 [2, 5] after 1096.Place 1->2 MUST NOT swallow illegal edge 2->5.
            //   14d: Player illegal non-adjacent 5028 (1 -> 5) MUST increment IllegalMoveEdges.
            var dec14 = new StubDecoder();
            int tokRun14 = dec14.Register(new StubRunning
            {
                Room = new StubRoom
                {
                    MapId = 82016,
                    Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 4, Gold = 10 } } },
                    Monsters = new List<StubUnit>
                    {
                        new StubUnit { Id = 200, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 2, BackNodeId = 1, FrontNodeIds = new[] { 3 } } },
                        new StubUnit { Id = 201, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 } } }
                    }
                }
            });
            int tokRollP1 = dec14.Register(new StubThrowDice { PlayerId = 1 });
            int tokMoveP1Illegal = dec14.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 4, 5 } }); // 4->5 non-neighbor
            int tokRoll200 = dec14.Register(new StubThrowDice { PlayerId = 200 });
            // Off-turn monster 201 displaced 1->2 via 1096.Place, then illegally jumps 2->5 on 5028; MUST NOT clobber 200's ForkStart!
            int tokPlace201 = dec14.Register(new StubSkillMoveEffect
            {
                PlayerId = 201,
                EffectData = new Dictionary<int, StubMoveEffectBucket>
                {
                    [1] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 201, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2, BackNodeId = 1, FrontNodeIds = new[] { 3 } } } } } } } },
                    [3] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 201, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Gold = new StubGold { ChangeGold = -10, CurrGold = 0 } } } } } }
                }
            });
            int tokMove201Illegal = dec14.Register(new StubMove { PlayerId = 201, NodeIds = new[] { 2, 5 } }); // illegal after landing
            int tokMove200Start = dec14.Register(new StubMove { PlayerId = 200, NodeIds = new[] { 2, 3 } }); // ForkStart Front=[3] -> 3
            int tokFin14 = dec14.Register(new StubFinish());
            var res14 = ReplayEvaluator.EvaluateBytes("state-inv",
                ConcatFrames(
                    MakeFrame(1003, tokRun14),
                    MakeFrame(5022, tokRollP1), MakeFrame(5028, tokMoveP1Illegal),
                    MakeFrame(5022, tokRoll200), MakeFrame(1096, tokPlace201), MakeFrame(5028, tokMove201Illegal), MakeFrame(5028, tokMove200Start),
                    MakeFrame(1016, tokFin14)),
                dec14, forkCatalog);
            if (res14.IllegalMoveEdges != 2 || res14.Buckets["SpawnFork"].DetHits != 1 || res14.Buckets["SpawnFork"].DetTotal != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 14): state invariant failed (illegal={res14.IllegalMoveEdges}, spawnFork={res14.Buckets["SpawnFork"].DetHits}/{res14.Buckets["SpawnFork"].DetTotal}, midWalk={res14.Buckets["MidWalkFork"].Total}).");
                return 1;
            }

            // Test 15: Trailing --corpus without value MUST fail TryParseArgs instead of silently falling back to --cache-dir
            if (Program.TryParseArgs(new[] { "--protocol-dir", "p", "--maps", "m.json", "--cache-dir", "c", "--corpus" }, out _, out _) ||
                Program.TryParseArgs(new[] { "--protocol-dir", "p", "--maps", "m.json", "--corpus", "--cache-dir", "c" }, out _, out _) ||
                !Program.TryParseArgs(new[] { "--protocol-dir", "p", "--maps", "m.json", "--cache-dir", "c" }, out _, out _))
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 15): CLI option validation failed for missing --corpus value.");
                return 1;
            }

            // Test 16: Unreached 1096 effect discarded on next 5022 (must NOT mark P1 NotSelect=true and erase deterministic chase)
            var dec16 = new StubDecoder();
            int tokRun16 = dec16.Register(new StubRunning
            {
                Room = new StubRoom
                {
                    MapId = 82016,
                    Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 3, Gold = 10 } } },
                    Monsters = new List<StubUnit> { new StubUnit { Id = 300, Hero = new StubHero { HeroId = 1001, MonsterType = 1, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 } } } }
                }
            });
            int tokRollP16 = dec16.Register(new StubThrowDice { PlayerId = 1 });
            // Pending effect on unreached tile 4 would set P1 NotSelect=true if wrongly flushed on next 5022
            int tokUnreached16 = dec16.Register(new StubSkillMoveEffect
            {
                PlayerId = 1,
                EffectData = new Dictionary<int, StubMoveEffectBucket>
                {
                    [4] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, NotSelect = new StubNotSelect { NotSelect = true } } } } } }
                }
            });
            int tokRoll300 = dec16.Register(new StubThrowDice { PlayerId = 300 });
            int tokMove300 = dec16.Register(new StubMove { PlayerId = 300, NodeIds = new[] { 1, 2, 3 } }); // Chases targetable P1 to tile 3
            int tokFin16 = dec16.Register(new StubFinish());
            var res16 = ReplayEvaluator.EvaluateBytes("unreached-1096",
                ConcatFrames(MakeFrame(1003, tokRun16), MakeFrame(5022, tokRollP16), MakeFrame(1096, tokUnreached16), MakeFrame(5022, tokRoll300), MakeFrame(5028, tokMove300), MakeFrame(1016, tokFin16)),
                dec16, forkCatalog);
            if (res16.Buckets["ThiefFork"].DetHits != 1 || res16.Buckets["ThiefFork"].DetTotal != 1 || res16.Buckets["ThiefFork"].ProbTotal != 0 || res16.ReplaysVerified != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 16): Unreached 1096 effect was wrongly applied (det={res16.Buckets["ThiefFork"].DetHits}/{res16.Buckets["ThiefFork"].DetTotal}, prob={res16.Buckets["ThiefFork"].ProbTotal}).");
                return 1;
            }

            // Test 17: Sherry (30602) 1040.Place onto 3-neighbor fork:
            //   17a: When FrontNodeIds=[3] is transmitted (100% of real server casts), MUST predict 100% deterministic exit 3.
            //   17b: When FrontNodeIds is empty (fallback without arrows), falls back to 3-way multi-branch (0 OOS).
            var dec17 = new StubDecoder();
            int tokRun17 = dec17.Register(new StubRunning
            {
                Room = new StubRoom
                {
                    MapId = 82016,
                    Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 306, NodeId = 1 } } },
                    Monsters = new List<StubUnit> { new StubUnit { Id = 400, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 } } } }
                }
            });
            int tokPlace17a = dec17.Register(new StubAttr
            {
                PlayerId = 1,
                Cause = new StubCause { Id = 30602 },
                EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 400, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 3 } } } } }
            });
            int tokRoll17 = dec17.Register(new StubThrowDice { PlayerId = 400 });
            int tokMove17a = dec17.Register(new StubMove { PlayerId = 400, NodeIds = new[] { 2, 3 } });
            int tokFin17 = dec17.Register(new StubFinish());
            var res17a = ReplayEvaluator.EvaluateBytes("sherry-1040-known-front",
                ConcatFrames(MakeFrame(1003, tokRun17), MakeFrame(1040, tokPlace17a), MakeFrame(5022, tokRoll17), MakeFrame(5028, tokMove17a), MakeFrame(1016, tokFin17)),
                dec17, forkCatalog);
            if (res17a.ReplaysVerified != 1 || res17a.Buckets["ForkStart"].DetHits != 1 || res17a.Buckets["ForkStart"].DetTotal != 1 || res17a.Buckets["ForkStart"].ProbTotal != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 17a): Sherry known FrontNodeIds must be 100% deterministic (det={res17a.Buckets["ForkStart"].DetHits}/{res17a.Buckets["ForkStart"].DetTotal}, prob={res17a.Buckets["ForkStart"].ProbTotal}).");
                return 1;
            }
            int tokPlace17b = dec17.Register(new StubAttr
            {
                PlayerId = 1,
                Cause = new StubCause { Id = 30602 },
                EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 400, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2, BackNodeId = -1, FrontNodeIds = Array.Empty<int>() } } } }
            });
            int tokMove17b = dec17.Register(new StubMove { PlayerId = 400, NodeIds = new[] { 2, 4 } });
            var res17b = ReplayEvaluator.EvaluateBytes("sherry-1040-empty-front",
                ConcatFrames(MakeFrame(1003, tokRun17), MakeFrame(1040, tokPlace17b), MakeFrame(5022, tokRoll17), MakeFrame(5028, tokMove17b), MakeFrame(1016, tokFin17)),
                dec17, forkCatalog);
            if (res17b.ReplaysVerified != 1 || res17b.Buckets["ForkStart"].ProbTotal != 1 || res17b.Buckets["ForkStart"].DetTotal != 0 || res17b.OutOfSupportPredictions != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 17b): Sherry empty FrontNodeIds fallback broken (prob={res17b.Buckets["ForkStart"].ProbTotal}, det={res17b.Buckets["ForkStart"].DetTotal}, oos={res17b.OutOfSupportPredictions}).");
                return 1;
            }

            // Test 18: Off-turn 1096 deferred effect for actor B queued during actor A's turn MUST be discarded on 5022(B)
            var dec18 = new StubDecoder();
            int tokRun18 = dec18.Register(new StubRunning
            {
                Room = new StubRoom
                {
                    MapId = 82016,
                    Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 3 } } },
                    Monsters = new List<StubUnit> { new StubUnit { Id = 410, Hero = new StubHero { HeroId = 1001, MonsterType = 1, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 } } } }
                }
            });
            int tokRollA18 = dec18.Register(new StubThrowDice { PlayerId = 1 });
            int tokOffTurn1096 = dec18.Register(new StubSkillMoveEffect
            {
                PlayerId = 410,
                EffectData = new Dictionary<int, StubMoveEffectBucket>
                {
                    [2] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 410, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, NotSelect = new StubNotSelect { NotSelect = true } } } } } }
                }
            });
            int tokRollB18 = dec18.Register(new StubThrowDice { PlayerId = 410 });
            int tokMoveB18 = dec18.Register(new StubMove { PlayerId = 410, NodeIds = new[] { 1, 2, 3 } });
            int tokFin18 = dec18.Register(new StubFinish());
            var res18 = ReplayEvaluator.EvaluateBytes("offturn-1096",
                ConcatFrames(MakeFrame(1003, tokRun18), MakeFrame(5022, tokRollA18), MakeFrame(1096, tokOffTurn1096), MakeFrame(5022, tokRollB18), MakeFrame(5028, tokMoveB18), MakeFrame(1016, tokFin18)),
                dec18, forkCatalog);
            if (res18.Buckets["ThiefFork"].DetHits != 1 || res18.Buckets["ThiefFork"].DetTotal != 1 || res18.Buckets["ThiefFork"].ProbTotal != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 18): Off-turn 1096 effect bled across 5022(B) (det={res18.Buckets["ThiefFork"].DetTotal}, prob={res18.Buckets["ThiefFork"].ProbTotal}).");
                return 1;
            }

            // Test 19: (a) 1040.Place(1->4) + merged 5028[1,4,2] (non-adjacent echo + legal 4->2) -> 0 illegal edges;
            //          (b) Player 1096.Place(1->4) + 1113 snapshot at 4 + echo 5028[1,4] -> 0 illegal edges;
            //          (c) Friendly MonsterType=30 illegal edge 1->5 -> IllegalMoveEdges == 1!
            var dec19 = new StubDecoder();
            int tokRun19 = dec19.Register(new StubRunning
            {
                Room = new StubRoom
                {
                    MapId = 82016,
                    Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1 } } },
                    Monsters = new List<StubUnit>
                    {
                        new StubUnit { Id = 420, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 1 } },
                        new StubUnit { Id = 421, Hero = new StubHero { HeroId = 1099, MonsterType = 30, NodeId = 1 } }
                    }
                }
            });
            int tokPlaceM19 = dec19.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 420, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4, BackNodeId = -1, FrontNodeIds = new[] { 2 } } } } } });
            int tokMergedM19 = dec19.Register(new StubMove { PlayerId = 420, NodeIds = new[] { 1, 4, 2 } });
            int tokPlaceP19 = dec19.Register(new StubSkillMoveEffect
            {
                PlayerId = 1,
                EffectData = new Dictionary<int, StubMoveEffectBucket>
                {
                    [1] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4, BackNodeId = -1 } } } } } } }
                }
            });
            int tokSnap19 = dec19.Register(new StubSnap
            {
                PlayerId = 1,
                Room = new StubRoom
                {
                    MapId = 82016,
                    Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 4 } } },
                    Monsters = new List<StubUnit>
                    {
                        new StubUnit { Id = 420, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 2 } },
                        new StubUnit { Id = 421, Hero = new StubHero { HeroId = 1099, MonsterType = 30, NodeId = 1 } }
                    }
                }
            });
            int tokEchoP19 = dec19.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 4 } });
            int tokAllyIllegal19 = dec19.Register(new StubMove { PlayerId = 421, NodeIds = new[] { 1, 5 } });
            int tokFin19 = dec19.Register(new StubFinish());
            var res19 = ReplayEvaluator.EvaluateBytes("disp-echo-ally",
                ConcatFrames(MakeFrame(1003, tokRun19), MakeFrame(1040, tokPlaceM19), MakeFrame(5028, tokMergedM19),
                    MakeFrame(1096, tokPlaceP19), MakeFrame(1113, tokSnap19), MakeFrame(5028, tokEchoP19), MakeFrame(5028, tokAllyIllegal19), MakeFrame(1016, tokFin19)),
                dec19, forkCatalog);
            if (res19.ReplaysVerified != 1 || res19.IllegalMoveEdges != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 19): Expected exactly 1 illegal edge (ally 1->5), got illegal={res19.IllegalMoveEdges}, verified={res19.ReplaysVerified}.");
                return 1;
            }

            // Test 20: Buff 10013.Progress=1 with Hero.CrimeNum=0 MUST make Guard(1068) chase P1 deterministically onto Blue(4)
            var dec20 = new StubDecoder();
            int tokRun20 = dec20.Register(new StubRunning
            {
                Room = new StubRoom
                {
                    MapId = 82016,
                    Players = new List<StubUnit>
                    {
                        new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 4, CrimeNum = 0, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { BuffId = 10013, Progress = 1 } } } }
                    },
                    Monsters = new List<StubUnit> { new StubUnit { Id = 430, Hero = new StubHero { HeroId = 1068, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 } } } }
                }
            });
            int tokRoll20 = dec20.Register(new StubThrowDice { PlayerId = 430 });
            int tokMove20 = dec20.Register(new StubMove { PlayerId = 430, NodeIds = new[] { 1, 2, 4 } });
            int tokFin20 = dec20.Register(new StubFinish());
            var res20 = ReplayEvaluator.EvaluateBytes("crime-buff",
                ConcatFrames(MakeFrame(1003, tokRun20), MakeFrame(5022, tokRoll20), MakeFrame(5028, tokMove20), MakeFrame(1016, tokFin20)),
                dec20, forkCatalog);
            if (res20.Buckets["MidWalkFork"].DetHits != 1 || res20.Buckets["MidWalkFork"].DetTotal != 1 || res20.Buckets["MidWalkFork"].ProbTotal != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 20): Buff 10013.Progress crime tracking failed (det={res20.Buckets["MidWalkFork"].DetTotal}, prob={res20.Buckets["MidWalkFork"].ProbTotal}).");
                return 1;
            }

            // Test 21: (a) [1/2, 1/4, 1/4] MUST NOT mix into "50%" bin and 0.5004/0.4996 MUST NOT merge into "50%";
            //          (b) Out-of-support 30 A / 30 B / 40 C MUST NOT censor calibration denominator (Opp=100, Chosen=30, GATE 3 FAIL).
            var binMix = new Dictionary<string, ProbBin>();
            ReplayEvaluator.RecordMultiBranchCalibration(board3, 1, new List<ForkExitPrediction>
            {
                new() { NextLandId = 2, ConditionalProbability = 0.5 },
                new() { NextLandId = 3, ConditionalProbability = 0.25 },
                new() { NextLandId = 4, ConditionalProbability = 0.25 }
            }, actualNext: 2, binMix);
            ReplayEvaluator.RecordMultiBranchCalibration(board, 23, new List<ForkExitPrediction>
            {
                new() { NextLandId = 22, ConditionalProbability = 0.5004 },
                new() { NextLandId = 55, ConditionalProbability = 0.4996 }
            }, actualNext: 22, binMix);
            if (binMix.ContainsKey("50%") || !binMix.ContainsKey("50%(k=3)") || !binMix.ContainsKey("50.04%") || !binMix.ContainsKey("49.96%"))
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 21a): Non-2-way or near-50% exits polluted dedicated 50% bin: " + string.Join(",", binMix.Keys));
                return 1;
            }
            var uncensored = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
            PopulatePassingBaseline(uncensored);
            for (int i = 0; i < 30; i++) ReplayEvaluator.RecordMultiBranchCalibration(board, 23, exits, 22, uncensored.ProbBins);
            for (int i = 0; i < 30; i++) ReplayEvaluator.RecordMultiBranchCalibration(board, 23, exits, 55, uncensored.ProbBins);
            for (int i = 0; i < 40; i++) if (!ReplayEvaluator.RecordMultiBranchCalibration(board, 23, exits, 24, uncensored.ProbBins)) uncensored.OutOfSupportPredictions++;
            var e21 = ReportWriter.EvaluateGates(uncensored, t);
            if (uncensored.ProbBins["50%"].Opp != 100 || uncensored.ProbBins["50%"].Chosen != 30 || e21.CalibrationGate != GateStatus.Fail || e21.CoverageGate != GateStatus.Fail)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 21b): Out-of-support censored calibration (opp={uncensored.ProbBins["50%"].Opp}, chosen={uncensored.ProbBins["50%"].Chosen}, calibGate={e21.CalibrationGate}).");
                return 1;
            }

            // Test 22: Truncated replay prefix hits MUST NOT leak into verified corpus stats on merge
            var dec22 = new StubDecoder();
            int tokRun22 = dec22.Register(new StubRunning
            {
                Room = new StubRoom
                {
                    MapId = 82016,
                    Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 3 } } },
                    Monsters = new List<StubUnit> { new StubUnit { Id = 440, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 } } } }
                }
            });
            int tokRoll22 = dec22.Register(new StubThrowDice { PlayerId = 440 });
            int tokMove22 = dec22.Register(new StubMove { PlayerId = 440, NodeIds = new[] { 1, 2, 3 } });
            var truncWithHit = ReplayEvaluator.EvaluateBytes("trunc-hit",
                ConcatFrames(MakeFrame(1003, tokRun22), MakeFrame(5022, tokRoll22), MakeFrame(5028, tokMove22)), // Missing 1016!
                dec22, forkCatalog);
            var merged22 = new CertificationSummary();
            merged22.MergeFrom(ok11);
            merged22.MergeFrom(truncWithHit);
            if (merged22.ReplaysVerified != 1 || merged22.TruncatedOrCorrupt != 1 || merged22.Buckets["MidWalkFork"].DetTotal != 0 || merged22.Buckets["MidWalkFork"].DetHits != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 22): Truncated replay leaked prefix hits (verified={merged22.ReplaysVerified}, det={merged22.Buckets["MidWalkFork"].DetTotal}).");
                return 1;
            }

            // Test 23: Non-finite CLI thresholds (--max-abs-z NaN/Infinity, out-of-range rates) AND Int32.MaxValue frame length overflow
            if (Program.TryParseArgs(new[] { "--protocol-dir", "p", "--maps", "m.json", "--cache-dir", "c", "--max-abs-z", "NaN" }, out _, out _) ||
                Program.TryParseArgs(new[] { "--protocol-dir", "p", "--maps", "m.json", "--cache-dir", "c", "--max-abs-z", "Infinity" }, out _, out _) ||
                Program.TryParseArgs(new[] { "--protocol-dir", "p", "--maps", "m.json", "--cache-dir", "c", "--min-det-accuracy", "1.5" }, out _, out _))
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 23a): Non-finite or out-of-range CLI threshold was accepted.");
                return 1;
            }
            var nanGate = ReportWriter.EvaluateGates(biased, new GateThresholds { MaxAbsZ = double.NaN });
            if (nanGate.Passed || nanGate.CalibrationGate != GateStatus.Fail)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 23b): NaN MaxAbsZ bypassed calibration gate.");
                return 1;
            }
            var overflowFrame = new byte[10];
            BinaryPrimitives.WriteInt16BigEndian(overflowFrame.AsSpan(0, 2), 1003);
            BinaryPrimitives.WriteInt32BigEndian(overflowFrame.AsSpan(2, 4), int.MaxValue);
            var overflowRes = ReplayEvaluator.EvaluateBytes("overflow", overflowFrame, dec11, forkCatalog);
            if (overflowRes.TruncatedOrCorrupt != 1 || overflowRes.ParseErrors != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 23c): Int32.MaxValue frame length misclassified (corrupt={overflowRes.TruncatedOrCorrupt}, err={overflowRes.ParseErrors}).");
                return 1;
            }

            // Test 24 (Round 5 #1): Mismatched 1016.ReplayId fails as TruncatedOrCorrupt, and identical content under
            //          two different requested IDs is deduplicated (never double-counted) in DeduplicateAndMerge.
            var dec24 = new StubDecoder();
            int tokRun24 = dec24.Register(new StubRunning { Room = new StubRoom { MapId = 82016 } });
            int tokFinMatch24 = dec24.Register(new StubFinish { ReplayId = "1788434495879801" });
            int tokFinNoId24 = dec24.Register(new StubFinish());
            byte[] replayWithId24 = ConcatFrames(MakeFrame(1003, tokRun24), MakeFrame(1016, tokFinMatch24));
            var r24Ok = ReplayEvaluator.EvaluateBytes("1788434495879801", replayWithId24, dec24, forkCatalog);
            var r24Spoof = ReplayEvaluator.EvaluateBytes("1788434495879802", replayWithId24, dec24, forkCatalog);
            if (r24Ok.ReplaysVerified != 1 || r24Spoof.ReplaysVerified != 0 || r24Spoof.TruncatedOrCorrupt != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 24a): Mismatched 1016.ReplayId was not rejected (ok={r24Ok.ReplaysVerified}, spoofCorrupt={r24Spoof.TruncatedOrCorrupt}).");
                return 1;
            }
            byte[] legacyNoId24 = ConcatFrames(MakeFrame(1003, tokRun24), MakeFrame(1016, tokFinNoId24));
            var r24DupA = ReplayEvaluator.EvaluateBytes("1788434495879803", legacyNoId24, dec24, forkCatalog);
            var r24DupB = ReplayEvaluator.EvaluateBytes("1788434495879804", legacyNoId24, dec24, forkCatalog);
            var merged24 = Program.DeduplicateAndMerge(new[] { r24DupA, r24DupB });
            if (merged24.ReplaysVerified != 1 || merged24.TruncatedOrCorrupt != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 24b): Duplicate legacy replay was double-counted (verified={merged24.ReplaysVerified}, corrupt={merged24.TruncatedOrCorrupt}).");
                return 1;
            }

            // Test 25 (Round 5 #2): 0.50004 / 0.49996 repeated 30x always picking exit 1 MUST NOT merge into "50.00%" (z=0);
            //          precision must escalate to 3 decimals ("50.004%" / "49.996%") and FAIL GATE 3!
            var tightExits = new List<ForkExitPrediction>
            {
                new() { NextLandId = 22, ConditionalProbability = 0.50004 },
                new() { NextLandId = 55, ConditionalProbability = 0.49996 }
            };
            var tightBias = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
            PopulatePassingBaseline(tightBias);
            for (int i = 0; i < 30; i++) ReplayEvaluator.RecordMultiBranchCalibration(board, 23, tightExits, actualNext: 22, tightBias.ProbBins);
            var e25 = ReportWriter.EvaluateGates(tightBias, t);
            if (!tightBias.ProbBins.ContainsKey("50.004%") || !tightBias.ProbBins.ContainsKey("49.996%") ||
                tightBias.ProbBins.ContainsKey("50.00%") || e25.CalibrationGate != GateStatus.Fail)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 25): 0.50004/0.49996 collided and hid bias: " + string.Join(",", tightBias.ProbBins.Keys));
                return 1;
            }

            // Test 26 (Round 5 #3 & #4):
            //   26a: HTTP 200 7-byte corrupt body from all CDNs sets ReceivedCorruptPayload=true (NOT DownloadFailed).
            //   26b: HTTP 200 1001-byte corrupt body on primary CDN falls back to valid backup CDN.
            //   26c: Truncated stream with missing map MUST return TruncatedOrCorrupt=1 (NOT MissingMap=1).
            byte[] validSmall = ConcatFrames(MakeFrame(1003, tokRun11), MakeFrame(1016, tokFin11));
            using (var c26a = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[7]) })))
            {
                var (b26a, corrupt26a) = Program.DownloadReplayFromUrlsAsync(c26a, new[] { "http://cdn1/1", "http://cdn2/1" },
                    b => ReplayEvaluator.HasValidFrameStream(b, dec11), null, CancellationToken.None).GetAwaiter().GetResult();
                if (b26a != null || !corrupt26a)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 26a): 7-byte HTTP 200 corrupt body did not set ReceivedCorruptPayload (corrupt={corrupt26a}).");
                    return 1;
                }
            }
            using (var c26b = new HttpClient(new StubHttpHandler(url => url.Contains("cdn1")
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[1001]) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(validSmall) })))
            {
                var (b26b, corrupt26b) = Program.DownloadReplayFromUrlsAsync(c26b, new[] { "http://cdn1/1", "http://cdn2/1" },
                    b => ReplayEvaluator.HasValidFrameStream(b, dec11), null, CancellationToken.None).GetAwaiter().GetResult();
                if (b26b == null || corrupt26b)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 26b): 1001-byte corrupt primary did not fall back to valid backup CDN.");
                    return 1;
                }
            }
            int tokUnknownMap26 = dec11.Register(new StubRunning { Room = new StubRoom { MapId = 82999, MapIndex = 0 } });
            byte[] truncUnknownMap = MakeFrame(1003, tokUnknownMap26).Concat(new byte[7]).ToArray();
            var res26c = ReplayEvaluator.EvaluateBytes("trunc-miss", truncUnknownMap, dec11, forkCatalog);
            if (res26c.TruncatedOrCorrupt != 1 || res26c.MissingMap != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 26c): Truncated missing-map replay misclassified (corrupt={res26c.TruncatedOrCorrupt}, missing={res26c.MissingMap}).");
                return 1;
            }

            // Test 27 (Round 5 #5): Unknown mover 5028 [1, 5] (non-adjacent) MUST flag IllegalMoveEdges=1 AND TruncatedOrCorrupt=1
            var dec27 = new StubDecoder();
            int tokRun27 = dec27.Register(new StubRunning { Room = new StubRoom { MapId = 82016 } });
            int tokMoveUnk27 = dec27.Register(new StubMove { PlayerId = 999999, NodeIds = new[] { 1, 5 } });
            int tokFin27 = dec27.Register(new StubFinish());
            var res27 = ReplayEvaluator.EvaluateBytes("unk-mover",
                ConcatFrames(MakeFrame(1003, tokRun27), MakeFrame(5028, tokMoveUnk27), MakeFrame(1016, tokFin27)),
                dec27, forkCatalog);
            if (res27.IllegalMoveEdges != 1 || res27.TruncatedOrCorrupt != 1 || res27.ReplaysVerified != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 27): Unknown mover illegal move bypassed checks (illegal={res27.IllegalMoveEdges}, corrupt={res27.TruncatedOrCorrupt}, verified={res27.ReplaysVerified}).");
                return 1;
            }

            // Test 28 (Round 5 #6): Split [1,2]+[2,3,4] and merged [1,2,3,4] after 1096 deferred NotSelect on landing tile 2
            //          MUST yield identical multi-branch 50/50 predictions at Fork 3 (not 100% -> 4 on merged frame).
            var cat28 = BuildTestCatalog(82016,
                "{\"id\":1,\"neighbors\":[2]},{\"id\":2,\"neighbors\":[3,1]},{\"id\":3,\"neighbors\":[4,5,2]},{\"id\":4,\"neighbors\":[3]},{\"id\":5,\"neighbors\":[3]}");
            CertificationSummary RunCase28(bool mergedMove)
            {
                var d = new StubDecoder();
                int r = d.Register(new StubRunning
                {
                    Room = new StubRoom
                    {
                        MapId = 82016,
                        Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 4 } } },
                        Monsters = new List<StubUnit> { new StubUnit { Id = 500, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 } } } }
                    }
                });
                int roll = d.Register(new StubThrowDice { PlayerId = 500 });
                int sm = d.Register(new StubSkillMoveEffect
                {
                    PlayerId = 500,
                    EffectData = new Dictionary<int, StubMoveEffectBucket>
                    {
                        [2] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 500, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, NotSelect = new StubNotSelect { NotSelect = true } } } } } }
                    }
                });
                int pl = d.Register(new StubAttr
                {
                    PlayerId = 1,
                    EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 500, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2, BackNodeId = 1, FrontNodeIds = new[] { 3 } } } } }
                });
                int fin = d.Register(new StubFinish());
                if (mergedMove)
                {
                    int mv = d.Register(new StubMove { PlayerId = 500, NodeIds = new[] { 1, 2, 3, 4 } });
                    return ReplayEvaluator.EvaluateBytes("m28", ConcatFrames(MakeFrame(1003, r), MakeFrame(5022, roll), MakeFrame(1096, sm), MakeFrame(1040, pl), MakeFrame(5028, mv), MakeFrame(1016, fin)), d, cat28);
                }
                int mv1 = d.Register(new StubMove { PlayerId = 500, NodeIds = new[] { 1, 2 } });
                int mv2 = d.Register(new StubMove { PlayerId = 500, NodeIds = new[] { 2, 3, 4 } });
                return ReplayEvaluator.EvaluateBytes("s28", ConcatFrames(MakeFrame(1003, r), MakeFrame(5022, roll), MakeFrame(1096, sm), MakeFrame(1040, pl), MakeFrame(5028, mv1), MakeFrame(5028, mv2), MakeFrame(1016, fin)), d, cat28);
            }
            var split28 = RunCase28(false);
            var merged28 = RunCase28(true);
            if (split28.Buckets["MidWalkFork"].ProbTotal != 1 || merged28.Buckets["MidWalkFork"].ProbTotal != 1 ||
                split28.Buckets["MidWalkFork"].DetTotal != 0 || merged28.Buckets["MidWalkFork"].DetTotal != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 28): Merged vs split 1096 landing effect diverged (splitProb={split28.Buckets["MidWalkFork"].ProbTotal}, mergedProb={merged28.Buckets["MidWalkFork"].ProbTotal}).");
                return 1;
            }

            // Test 29 (Round 5 #7 & #8):
            //   29a: Duplicate same-tile Lingling (12801) 1040.Place MUST preserve PushFrom=3 so monster exits to 4 (not back to 3).
            //   29b: Normal Place changing tile 1->2 with FrontNodeIds=[] MUST NOT inherit stale tile-1 Front=[4]; must follow Red(3).
            var dec29 = new StubDecoder();
            int tokRun29 = dec29.Register(new StubRunning
            {
                Room = new StubRoom
                {
                    MapId = 82016,
                    Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 128, NodeId = 1 } } },
                    Monsters = new List<StubUnit>
                    {
                        new StubUnit { Id = 510, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 3, BackNodeId = -1, FrontNodeIds = new[] { 2 } } },
                        new StubUnit { Id = 511, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 4 } } }
                    }
                }
            });
            int tokLing1 = dec29.Register(new StubAttr
            {
                PlayerId = 1, Cause = new StubCause { Id = 12801 },
                EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 510, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2, BackNodeId = 3, FrontNodeIds = Array.Empty<int>() } } } }
            });
            int tokLingDup = dec29.Register(new StubAttr
            {
                PlayerId = 1, Cause = new StubCause { Id = 12801 },
                EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 510, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2, BackNodeId = 3, FrontNodeIds = Array.Empty<int>() } } } }
            });
            int tokRoll510 = dec29.Register(new StubThrowDice { PlayerId = 510 });
            int tokMove510 = dec29.Register(new StubMove { PlayerId = 510, NodeIds = new[] { 2, 4 } }); // Must predict 4 (not 3)!
            int tokEmptyFrontPlace = dec29.Register(new StubAttr
            {
                PlayerId = 1,
                EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 511, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2, BackNodeId = 1, FrontNodeIds = Array.Empty<int>() } } } }
            });
            int tokRoll511 = dec29.Register(new StubThrowDice { PlayerId = 511 });
            int tokMove511 = dec29.Register(new StubMove { PlayerId = 511, NodeIds = new[] { 2, 3 } }); // Must predict Red(3), NOT stale 4!
            int tokFin29 = dec29.Register(new StubFinish());
            var res29 = ReplayEvaluator.EvaluateBytes("ling-front",
                ConcatFrames(MakeFrame(1003, tokRun29), MakeFrame(1040, tokLing1), MakeFrame(1040, tokLingDup),
                    MakeFrame(5022, tokRoll510), MakeFrame(5028, tokMove510),
                    MakeFrame(1040, tokEmptyFrontPlace), MakeFrame(5022, tokRoll511), MakeFrame(5028, tokMove511), MakeFrame(1016, tokFin29)),
                dec29, forkCatalog);
            if (res29.Buckets["ForkStart"].DetHits != 2 || res29.Buckets["ForkStart"].DetTotal != 2)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 29): Duplicate Lingling Place or empty FrontNodeIds failed (hits={res29.Buckets["ForkStart"].DetHits}/{res29.Buckets["ForkStart"].DetTotal}).");
                return 1;
            }

            // Test 30 (Round 5 #12, #13, #14, #15):
            //   30a: Negative MinCalibratedBins=-1 fails EvaluateGates even with empty ProbBins (#12).
            //   30b: Bucket OutOfSupport exports consistent outOfSupportCount=1 & mismatchCount=1 in JSON (#13).
            //   30c: Same --json-out & --md-out path AND --save-cache without --cache-dir rejected by TryParseArgs (#14, #15).
            var negGate = ReportWriter.EvaluateGates(new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 },
                new GateThresholds { MinCalibratedBins = -1 });
            if (negGate.Passed || negGate.CalibrationGate != GateStatus.Fail)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 30a): Negative MinCalibratedBins bypassed EvaluateGates.");
                return 1;
            }
            string tmpJson30 = Path.Combine(Path.GetTempPath(), "certifier-oos-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                ReportWriter.PrintAndExport(res13, forkCatalog, 0.1, t, tmpJson30, null);
                using var doc30 = System.Text.Json.JsonDocument.Parse(File.ReadAllText(tmpJson30));
                var thiefElem = doc30.RootElement.GetProperty("buckets").EnumerateArray().First(b => b.GetProperty("Key").GetString() == "ThiefFork");
                if (thiefElem.GetProperty("outOfSupportCount").GetInt64() != 1 || thiefElem.GetProperty("mismatchCount").GetInt64() != 1)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 30b): Out-of-support JSON mismatchCount/outOfSupportCount inconsistent.");
                    return 1;
                }
            }
            finally { try { if (File.Exists(tmpJson30)) File.Delete(tmpJson30); } catch { } }
            if (Program.TryParseArgs(new[] { "--protocol-dir", "p", "--maps", "m.json", "--corpus", "ids.txt", "--save-cache" }, out _, out _) ||
                Program.TryParseArgs(new[] { "--protocol-dir", "p", "--maps", "m.json", "--cache-dir", "c", "--json-out", "rep.out", "--md-out", "./rep.out" }, out _, out _))
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 30c): --save-cache without --cache-dir or colliding output paths was accepted.");
                return 1;
            }

            // Test 31 (Round 6 #1, Round 7 #23, Round 8 #26): 1096.Place moving the mover itself (1-2, 3-4, 4->{5,6,3}, Place 2->3):
            //          split [1,2]+[2,3,4,5] and merged [1,2,3,4,5] MUST verify cleanly (ReplaysVerified=1, Corrupt=0, Err=0,
            //          Illegal=0) AND prove post-teleport steps 4->5 actually executed for BOTH monster AND player cases
            //          (player case follows with a monster walking 3->4->5 whose deterministic fork prediction depends on player reaching 5!).
            var cat31 = BuildTestCatalog(82016,
                "{\"id\":1,\"neighbors\":[2]},{\"id\":2,\"neighbors\":[1]},{\"id\":3,\"neighbors\":[4]},{\"id\":4,\"neighbors\":[5,6,3]},{\"id\":5,\"neighbors\":[4]},{\"id\":6,\"neighbors\":[4]}");
            CertificationSummary RunSelfTeleport31(bool isMonster, bool merged)
            {
                var d = new StubDecoder();
                long actor = isMonster ? 600 : 1;
                var room = new StubRoom { MapId = 82016 };
                if (isMonster)
                {
                    room.Players.Add(new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 5 } });
                    room.Monsters.Add(new StubUnit { Id = 600, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 1 } });
                }
                else
                {
                    room.Players.Add(new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1 } });
                    // Observer monster at 3: after player teleports 2->3 and walks 3->4->5, monster walks 3->4->5.
                    // Only if player truly executed steps 4->5 (standing at 5, not still at 3) does fork 4 deterministically predict 5!
                    room.Monsters.Add(new StubUnit { Id = 601, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 3, BackNodeId = -1, FrontNodeIds = new[] { 4 } } });
                }
                int r = d.Register(new StubRunning { Room = room });
                int roll = d.Register(new StubThrowDice { PlayerId = actor });
                int sm = d.Register(new StubSkillMoveEffect
                {
                    PlayerId = actor,
                    EffectData = new Dictionary<int, StubMoveEffectBucket>
                    {
                        [2] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = actor, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = actor, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3, BackNodeId = -1 } } } } } } }
                    }
                });
                int fin = d.Register(new StubFinish());
                var frameList = new List<byte[]> { MakeFrame(1003, r), MakeFrame(5022, roll), MakeFrame(1096, sm) };
                if (merged)
                {
                    int mv = d.Register(new StubMove { PlayerId = actor, NodeIds = new[] { 1, 2, 3, 4, 5 } });
                    frameList.Add(MakeFrame(5028, mv));
                }
                else
                {
                    int mv1 = d.Register(new StubMove { PlayerId = actor, NodeIds = new[] { 1, 2 } });
                    int mv2 = d.Register(new StubMove { PlayerId = actor, NodeIds = new[] { 2, 3, 4, 5 } });
                    frameList.Add(MakeFrame(5028, mv1));
                    frameList.Add(MakeFrame(5028, mv2));
                }
                if (!isMonster)
                {
                    int mRoll = d.Register(new StubThrowDice { PlayerId = 601 });
                    int mMv = d.Register(new StubMove { PlayerId = 601, NodeIds = new[] { 3, 4, 5 } });
                    frameList.Add(MakeFrame(5022, mRoll));
                    frameList.Add(MakeFrame(5028, mMv));
                }
                frameList.Add(MakeFrame(1016, fin));
                return ReplayEvaluator.EvaluateBytes(merged ? "m31" : "s31", ConcatFrames(frameList.ToArray()), d, cat31);
            }
            var r31PS = RunSelfTeleport31(false, false);
            var r31PM = RunSelfTeleport31(false, true);
            var r31MS = RunSelfTeleport31(true, false);
            var r31MM = RunSelfTeleport31(true, true);
            if (r31PS.ReplaysVerified != 1 || r31PS.TruncatedOrCorrupt != 0 || r31PS.ParseErrors != 0 || r31PS.IllegalMoveEdges != 0 || r31PS.Buckets["MidWalkFork"].DetHits != 1 || r31PS.Buckets["MidWalkFork"].ProbTotal != 0 ||
                r31PM.ReplaysVerified != 1 || r31PM.TruncatedOrCorrupt != 0 || r31PM.ParseErrors != 0 || r31PM.IllegalMoveEdges != 0 || r31PM.Buckets["MidWalkFork"].DetHits != 1 || r31PM.Buckets["MidWalkFork"].ProbTotal != 0 ||
                r31MS.ReplaysVerified != 1 || r31MS.TruncatedOrCorrupt != 0 || r31MS.ParseErrors != 0 || r31MS.IllegalMoveEdges != 0 || r31MS.Buckets["MidWalkFork"].DetHits != 1 ||
                r31MM.ReplaysVerified != 1 || r31MM.TruncatedOrCorrupt != 0 || r31MM.ParseErrors != 0 || r31MM.IllegalMoveEdges != 0 || r31MM.Buckets["MidWalkFork"].DetHits != 1)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 31): Merged vs split self-teleport 1096.Place diverged or failed post-teleport execution check.");
                return 1;
            }

            // Test 32 (Round 6 #2): Directed graph 0->1, 1->{2,3}, player at 2, monster actually moves [0,1,3]
            //          MUST be scored as DetTotal=1, DetHits=0 (NOT skipped as non-fork!).
            var cat32 = BuildTestCatalog(82016,
                "{\"id\":0,\"neighbors\":[1]},{\"id\":1,\"neighbors\":[2,3]},{\"id\":2,\"neighbors\":[]},{\"id\":3,\"neighbors\":[]}");
            var dec32 = new StubDecoder();
            int tokRun32 = dec32.Register(new StubRunning
            {
                Room = new StubRoom
                {
                    MapId = 82016,
                    Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2 } } },
                    Monsters = new List<StubUnit> { new StubUnit { Id = 610, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 } } } }
                }
            });
            int tokRoll32 = dec32.Register(new StubThrowDice { PlayerId = 610 });
            int tokMove32 = dec32.Register(new StubMove { PlayerId = 610, NodeIds = new[] { 0, 1, 3 } });
            int tokFin32 = dec32.Register(new StubFinish());
            var res32 = ReplayEvaluator.EvaluateBytes("dir-fork",
                ConcatFrames(MakeFrame(1003, tokRun32), MakeFrame(5022, tokRoll32), MakeFrame(5028, tokMove32), MakeFrame(1016, tokFin32)),
                dec32, cat32);
            if (res32.Buckets["MidWalkFork"].DetTotal != 1 || res32.Buckets["MidWalkFork"].DetHits != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 32): Directed fork was skipped (det={res32.Buckets["MidWalkFork"].DetHits}/{res32.Buckets["MidWalkFork"].DetTotal}).");
                return 1;
            }

            // Test 33 (Round 6 #3): Context-independent canonical calibration key:
            //          15x [0.25, 0.75] + 15x [0.25, 0.2502, 0.4998] all picking 0.25 MUST merge into "25%" (n=30) and FAIL GATE 3!
            var splitBias33 = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
            PopulatePassingBaseline(splitBias33);
            for (int i = 0; i < 15; i++)
            {
                ReplayEvaluator.RecordMultiBranchCalibration(board, 23, new List<ForkExitPrediction>
                {
                    new() { NextLandId = 22, ConditionalProbability = 0.25 },
                    new() { NextLandId = 55, ConditionalProbability = 0.75 }
                }, actualNext: 22, splitBias33.ProbBins);
                ReplayEvaluator.RecordMultiBranchCalibration(board3, 1, new List<ForkExitPrediction>
                {
                    new() { NextLandId = 2, ConditionalProbability = 0.25 },
                    new() { NextLandId = 3, ConditionalProbability = 0.2502 },
                    new() { NextLandId = 4, ConditionalProbability = 0.4998 }
                }, actualNext: 2, splitBias33.ProbBins);
            }
            for (int i = 0; i < 15; i++) ReplayEvaluator.RecordMultiBranchCalibration(board, 23, exits, actualNext: 22, splitBias33.ProbBins);
            for (int i = 0; i < 15; i++) ReplayEvaluator.RecordMultiBranchCalibration(board, 23, exits, actualNext: 55, splitBias33.ProbBins);
            var e33 = ReportWriter.EvaluateGates(splitBias33, t);
            if (!splitBias33.ProbBins.ContainsKey("25%") || splitBias33.ProbBins["25%"].Opp != 30 || e33.CalibrationGate != GateStatus.Fail)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 33): Context-dependent bin split hid 25% bias (keys={string.Join(",", splitBias33.ProbBins.Keys)}, gate={e33.CalibrationGate}).");
                return 1;
            }

            // Test 34 (Round 6 #4): Corrupt mid-stream 5028 between valid 1003 and 1016 MUST fail HasValidFrameStream
            //          (so primary CDN falls back to backup CDN) AND fail non-PVE / missing-map as TruncatedOrCorrupt=1.
            byte[] badMid5028 = MakeFrame(5028, 999999); // unregistered token => TryDecode returns null
            byte[] corruptMidStream = ConcatFrames(MakeFrame(1003, tokRun11), badMid5028, MakeFrame(1016, tokFin11));
            if (ReplayEvaluator.HasValidFrameStream(corruptMidStream, dec11))
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 34a): HasValidFrameStream accepted undecodable mid-stream 5028.");
                return 1;
            }
            int tokNonPve34 = dec11.Register(new StubRunning { Room = new StubRoom { MapId = 81001 } });
            var resNonPveBad = ReplayEvaluator.EvaluateBytes("npve-bad", ConcatFrames(MakeFrame(1003, tokNonPve34), badMid5028, MakeFrame(1016, tokFin11)), dec11, forkCatalog);
            if (resNonPveBad.TruncatedOrCorrupt != 1 || resNonPveBad.SkippedNonPve != 0)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 34b): Corrupt mid-stream 5028 hid under SkippedNonPve.");
                return 1;
            }

            // Test 35 (Round 6 #5): Duplicate non-PVE replays under different IDs MUST be deduplicated (never dilute DownloadFailRatio).
            byte[] validNonPve35 = ConcatFrames(MakeFrame(1003, tokNonPve34), MakeFrame(1016, tokFin11));
            var npveA = ReplayEvaluator.EvaluateBytes("1788434495879901", validNonPve35, dec11, forkCatalog);
            var npveB = ReplayEvaluator.EvaluateBytes("1788434495879902", validNonPve35, dec11, forkCatalog);
            var merged35 = Program.DeduplicateAndMerge(new[] { npveA, npveB });
            if (merged35.SkippedNonPve != 1 || merged35.TruncatedOrCorrupt != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 35): Duplicate non-PVE replay bypassed dedup (nonPve={merged35.SkippedNonPve}, corrupt={merged35.TruncatedOrCorrupt}).");
                return 1;
            }

            // Test 36 (Round 6 #6 & #22): Output overwriting --corpus/--maps rejected by TryParseArgs; missing --maps file throws.
            if (Program.TryParseArgs(new[] { "--protocol-dir", "p", "--maps", "m.json", "--corpus", "ids.txt", "--json-out", "ids.txt" }, out _, out _) ||
                Program.TryParseArgs(new[] { "--protocol-dir", "p", "--maps", "m.json", "--cache-dir", "c", "--md-out", "m.json" }, out _, out _))
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 36a): Output overwriting input file was accepted.");
                return 1;
            }
            bool threwMissingMap = false;
            try { new BoardCatalog().LoadJsonFile(Path.Combine(Path.GetTempPath(), "definitely-missing-map-" + Guid.NewGuid().ToString("N") + ".json")); }
            catch (FileNotFoundException) { threwMissingMap = true; }
            if (!threwMissingMap)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 36b): Missing map file was silently skipped by BoardCatalog.LoadJsonFile.");
                return 1;
            }

            // Test 37 (Round 6 #7, #8, #9, #10):
            //   37a: IllegalMoveEdges>0 needs cache recovery and is NOT cacheable; clean MissingMap adopted for diagnosis but NOT cacheable.
            //   37b: Empty 5028 with unknown mover MUST fail as TruncatedOrCorrupt=1 (not ReplaysVerified=1).
            var illegalSum = new CertificationSummary { ReplaysAttempted = 1, ReplaysVerified = 1, IllegalMoveEdges = 1 };
            var missingMapSum = new CertificationSummary { ReplaysAttempted = 1, MissingMap = 1 };
            if (!Program.NeedsCacheRecovery(illegalSum) || Program.IsCacheableAndClean(illegalSum) ||
                !Program.ShouldAdoptRecoveryResult(missingMapSum) || Program.IsCacheableAndClean(missingMapSum))
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 37a): Cache recovery / publish policy failed.");
                return 1;
            }
            var dec37 = new StubDecoder();
            int tokRun37 = dec37.Register(new StubRunning { Room = new StubRoom { MapId = 82016 } });
            int tokEmptyUnk37 = dec37.Register(new StubMove { PlayerId = 888888, NodeIds = Array.Empty<int>() });
            int tokFin37 = dec37.Register(new StubFinish());
            var res37 = ReplayEvaluator.EvaluateBytes("empty-unk",
                ConcatFrames(MakeFrame(1003, tokRun37), MakeFrame(5028, tokEmptyUnk37), MakeFrame(1016, tokFin37)),
                dec37, forkCatalog);
            if (res37.TruncatedOrCorrupt != 1 || res37.ReplaysVerified != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 37b): Empty 5028 unknown mover bypassed check (corrupt={res37.TruncatedOrCorrupt}, verified={res37.ReplaysVerified}).");
                return 1;
            }

            // Test 38 (Round 6 #11, #20, #21):
            //   38a: Sherry Place(->2), then ordinary Place(2->1), then ordinary Place(1->2, Front=[3]) MUST NOT reactivate ShirleyThrow.
            //   38b: Single corrupt replay (Attempted=1, Verified=0, Corrupt=1) MUST report CoverageGate == Fail (not InsufficientSample).
            //   38c: Spawn Front=[Blue(4)] when RedBlue=3 and actual move=3 MUST count SpawnF1Actual=0, SpawnF1RedBlue=1.
            var dec38 = new StubDecoder();
            int tokRun38 = dec38.Register(new StubRunning
            {
                Room = new StubRoom
                {
                    MapId = 82016,
                    Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 306, NodeId = 1 } } },
                    Monsters = new List<StubUnit>
                    {
                        new StubUnit { Id = 620, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 } } },
                        new StubUnit { Id = 621, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 2, BackNodeId = 1, FrontNodeIds = new[] { 4 } } }
                    }
                }
            });
            int tokSherry38 = dec38.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { Id = 30601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 620, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2, BackNodeId = 1, FrontNodeIds = new[] { 3 } } } } } });
            int tokLeave38 = dec38.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 620, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1, BackNodeId = 2, FrontNodeIds = new[] { 2 } } } } } });
            int tokReturn38 = dec38.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 620, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2, BackNodeId = 1, FrontNodeIds = new[] { 3 } } } } } });
            int tokRoll620 = dec38.Register(new StubThrowDice { PlayerId = 620 });
            int tokMove620 = dec38.Register(new StubMove { PlayerId = 620, NodeIds = new[] { 2, 3 } }); // Must be 100%-Det (Front=[3]), NOT ShirleyThrow!
            int tokRoll621 = dec38.Register(new StubThrowDice { PlayerId = 621 });
            int tokMove621 = dec38.Register(new StubMove { PlayerId = 621, NodeIds = new[] { 2, 3 } }); // Spawn Front=[4], RedBlue=3, actual=3!
            int tokFin38 = dec38.Register(new StubFinish());
            var res38 = ReplayEvaluator.EvaluateBytes("stale-tag-audit",
                ConcatFrames(MakeFrame(1003, tokRun38), MakeFrame(1040, tokSherry38), MakeFrame(1040, tokLeave38), MakeFrame(1040, tokReturn38),
                    MakeFrame(5022, tokRoll620), MakeFrame(5028, tokMove620),
                    MakeFrame(5022, tokRoll621), MakeFrame(5028, tokMove621), MakeFrame(1016, tokFin38)),
                dec38, forkCatalog);
            if (res38.Buckets["ForkStart"].DetHits != 1 || res38.Buckets["ForkStart"].DetTotal != 1 || res38.Buckets["ForkStart"].ProbTotal != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 38a): Old ShirleyThrow tag reactivated after F->B->F (det={res38.Buckets["ForkStart"].DetTotal}, prob={res38.Buckets["ForkStart"].ProbTotal}).");
                return 1;
            }
            var onlyCorruptGate = ReportWriter.EvaluateGates(new CertificationSummary { ReplaysAttempted = 1, ReplaysVerified = 0, TruncatedOrCorrupt = 1 }, t);
            if (onlyCorruptGate.CoverageGate != GateStatus.Fail)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 38b): All-corrupt corpus reported {onlyCorruptGate.CoverageGate} instead of Fail.");
                return 1;
            }
            if (res38.FrontAudit.SpawnF1 != 1 || res38.FrontAudit.SpawnF1Actual != 0 || res38.FrontAudit.SpawnF1RedBlue != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 38c): SpawnF1RedBlue did not compare nextTile==rbNext (f1={res38.FrontAudit.SpawnF1}, actual={res38.FrontAudit.SpawnF1Actual}, rb={res38.FrontAudit.SpawnF1RedBlue}).");
                return 1;
            }

            // Test 39 (Round 7 #1 & #16): Cache publish path colliding with --corpus file MUST be rejected;
            //          empty-node map JSON MUST be rejected by BoardCatalog.LoadJsonFile.
            string tmpDir39 = Path.Combine(Path.GetTempPath(), "certifier-r7-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tmpDir39);
                string corpusInCache = Path.Combine(tmpDir39, "1000000000");
                File.WriteAllText(corpusInCache, "1000000000\n");
                if (!Program.HasCacheInputPathConflict(new[] { "1000000000" }, tmpDir39, corpusInCache, Array.Empty<string>(), out _))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 39a): Cache path colliding with --corpus file was not rejected.");
                    return 1;
                }
                string emptyMapPath = Path.Combine(tmpDir39, "empty-map.json");
                File.WriteAllText(emptyMapPath, "{\"id\":82016,\"name\":\"Empty\",\"nodes\":[]}");
                bool rejectedEmpty = false;
                try { new BoardCatalog().LoadJsonFile(emptyMapPath); }
                catch (InvalidDataException) { rejectedEmpty = true; }
                if (!rejectedEmpty)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 39b): Empty-node map was accepted by BoardCatalog.");
                    return 1;
                }
            }
            finally { try { if (Directory.Exists(tmpDir39)) Directory.Delete(tmpDir39, true); } catch { } }

            // Test 40 (Round 7 #2 & #6):
            //   40a: Chained self-teleport 1096 (2->3, 3->4) with echo-omitted 5028 [1,2,5] MUST yield IllegalMoveEdges=0!
            //   40b: Multi-hop 1040.Place (1->2, 2->3) followed by 5028 [1,2,3] MUST strip both hops (IllegalMoveEdges=0)!
            var cat40 = BuildTestCatalog(82016,
                "{\"id\":1,\"neighbors\":[2]},{\"id\":2,\"neighbors\":[1]},{\"id\":3,\"neighbors\":[]},{\"id\":4,\"neighbors\":[5]},{\"id\":5,\"neighbors\":[4]}");
            var dec40 = new StubDecoder();
            int tokRun40 = dec40.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1 } } } } });
            int tokRoll40 = dec40.Register(new StubThrowDice { PlayerId = 1 });
            int tokChain40 = dec40.Register(new StubSkillMoveEffect
            {
                PlayerId = 1,
                EffectData = new Dictionary<int, StubMoveEffectBucket>
                {
                    [2] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3, BackNodeId = -1 } } } } } } },
                    [3] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4, BackNodeId = -1 } } } } } } }
                }
            });
            int tokNoEcho40 = dec40.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 2, 5 } });
            int tokFin40 = dec40.Register(new StubFinish());
            var res40a = ReplayEvaluator.EvaluateBytes("chain-noecho",
                ConcatFrames(MakeFrame(1003, tokRun40), MakeFrame(5022, tokRoll40), MakeFrame(1096, tokChain40), MakeFrame(5028, tokNoEcho40), MakeFrame(1016, tokFin40)),
                dec40, cat40);
            if (res40a.ReplaysVerified != 1 || res40a.IllegalMoveEdges != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 40a): Chained echo-omitted self-teleport failed (verified={res40a.ReplaysVerified}, illegal={res40a.IllegalMoveEdges}).");
                return 1;
            }
            var cat40b = BuildTestCatalog(82016, "{\"id\":1,\"neighbors\":[]},{\"id\":2,\"neighbors\":[]},{\"id\":3,\"neighbors\":[]},{\"id\":10,\"neighbors\":[11]},{\"id\":11,\"neighbors\":[10]}");
            var dec40b = new StubDecoder();
            int tokRun40b = dec40b.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1 } } } } });
            int tokPl1 = dec40b.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2 } } } } });
            int tokPl2 = dec40b.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3 } } } } });
            int tokEcho40b = dec40b.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 2, 3 } });
            int tokFin40b = dec40b.Register(new StubFinish());
            var res40b = ReplayEvaluator.EvaluateBytes("multi-place",
                ConcatFrames(MakeFrame(1003, tokRun40b), MakeFrame(1040, tokPl1), MakeFrame(1040, tokPl2), MakeFrame(5028, tokEcho40b), MakeFrame(1016, tokFin40b)),
                dec40b, cat40b);
            if (res40b.ReplaysVerified != 1 || res40b.IllegalMoveEdges != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 40b): Multi-hop 1040.Place echo failed (illegal={res40b.IllegalMoveEdges}).");
                return 1;
            }

            // Test 41 (Round 7 #3 & #4):
            //   41a: Mid-turn same-round same-actor 1113 snapshot preserves stepped=true (MidWalkFork chasing P1 at 4, NOT ForkStart Red(3)).
            //   41b: Directed 0->1, 1->[2,3] after combat on 1 (1007) MUST still score PostCombatFork (DetTotal=1, DetHits=1 for Red(2)).
            var dec41a = new StubDecoder();
            int tokRun41a = dec41a.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 4 } } }, Monsters = new List<StubUnit> { new StubUnit { Id = 700, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 } } } } } });
            int tokRoll41a = dec41a.Register(new StubThrowDice { PlayerId = 700 });
            int tokStep1 = dec41a.Register(new StubMove { PlayerId = 700, NodeIds = new[] { 1, 2 } });
            int tokSnap41a = dec41a.Register(new StubSnap { PlayerId = 700, Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 4 } } }, Monsters = new List<StubUnit> { new StubUnit { Id = 700, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 2, BackNodeId = 1, FrontNodeIds = new[] { 3, 4 } } } } } });
            int tokStep2 = dec41a.Register(new StubMove { PlayerId = 700, NodeIds = new[] { 2, 4 } });
            int tokFin41a = dec41a.Register(new StubFinish());
            var res41a = ReplayEvaluator.EvaluateBytes("mid-snap",
                ConcatFrames(MakeFrame(1003, tokRun41a), MakeFrame(5022, tokRoll41a), MakeFrame(5028, tokStep1), MakeFrame(1113, tokSnap41a), MakeFrame(5028, tokStep2), MakeFrame(1016, tokFin41a)),
                dec41a, forkCatalog);
            if (res41a.Buckets["MidWalkFork"].DetHits != 1 || res41a.Buckets["MidWalkFork"].DetTotal != 1 || res41a.Buckets["ForkStart"].Total != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 41a): Mid-turn 1113 snapshot clobbered stepped state (mid={res41a.Buckets["MidWalkFork"].DetHits}/{res41a.Buckets["MidWalkFork"].DetTotal}, start={res41a.Buckets["ForkStart"].Total}).");
                return 1;
            }
            var dec41b = new StubDecoder();
            int tokRun41b = dec41b.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1 } }, new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 3 } } }, Monsters = new List<StubUnit> { new StubUnit { Id = 701, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, FrontNodeIds = new[] { 1 } } } } } });
            int tokRoll41b = dec41b.Register(new StubThrowDice { PlayerId = 701 });
            int tokMv41b1 = dec41b.Register(new StubMove { PlayerId = 701, NodeIds = new[] { 0, 1 } });
            int tokBat41b = dec41b.Register(new StubBattle { Battle = new StubBattleInner { Attacker = new StubBattleUnit { PlayerId = 701 }, Defender = new StubBattleUnit { PlayerId = 1 } } });
            int tokMv41b2 = dec41b.Register(new StubMove { PlayerId = 701, NodeIds = new[] { 1, 2 } });
            int tokFin41b = dec41b.Register(new StubFinish());
            var res41b = ReplayEvaluator.EvaluateBytes("dir-postcombat",
                ConcatFrames(MakeFrame(1003, tokRun41b), MakeFrame(5022, tokRoll41b), MakeFrame(5028, tokMv41b1), MakeFrame(1007, tokBat41b), MakeFrame(5028, tokMv41b2), MakeFrame(1016, tokFin41b)),
                dec41b, cat32);
            if (res41b.Buckets["PostCombatFork"].DetHits != 1 || res41b.Buckets["PostCombatFork"].DetTotal != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 41b): Directed post-combat fork was not scored (hits={res41b.Buckets["PostCombatFork"].DetHits}/{res41b.Buckets["PostCombatFork"].DetTotal}).");
                return 1;
            }

            // Test 42 (Round 7 #5 & #14):
            //   42a: 30x exact [0.5,0.5] (all Red) + 30x near [0.5000000004, 0.4999999996] (all Blue) MUST NOT cancel in "50%" -> FAIL GATE 3!
            //   42b: Swapping exits 1 and 3 in [.2, .2000000002, .2000000004, .3999999994] keeps exit 2 in the SAME bin ("20.00000002%", n=30)!
            var nearMask42 = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
            PopulatePassingBaseline(nearMask42);
            var nearExits42 = new List<ForkExitPrediction>
            {
                new() { NextLandId = 22, ConditionalProbability = 0.5000000004 },
                new() { NextLandId = 55, ConditionalProbability = 0.4999999996 }
            };
            for (int i = 0; i < 30; i++)
            {
                ReplayEvaluator.RecordMultiBranchCalibration(board, 23, exits, actualNext: 22, nearMask42.ProbBins);
                ReplayEvaluator.RecordMultiBranchCalibration(board, 23, nearExits42, actualNext: 55, nearMask42.ProbBins);
            }
            var e42a = ReportWriter.EvaluateGates(nearMask42, t);
            if (nearMask42.ProbBins["50%"].Opp != 30 || nearMask42.ProbBins["50%"].Chosen != 30 || e42a.CalibrationGate != GateStatus.Fail)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 42a): Near-50/50 masked exact 50/50 bias (opp={nearMask42.ProbBins["50%"].Opp}, gate={e42a.CalibrationGate}).");
                return 1;
            }
            var permBins42 = new Dictionary<string, ProbBin>();
            var orderA42 = new List<ForkExitPrediction>
            {
                new() { NextLandId = 2, ConditionalProbability = 0.2 },
                new() { NextLandId = 3, ConditionalProbability = 0.2000000002 },
                new() { NextLandId = 4, ConditionalProbability = 0.2000000004 },
                new() { NextLandId = 5, ConditionalProbability = 0.3999999994 }
            };
            var orderB42 = new List<ForkExitPrediction>
            {
                new() { NextLandId = 2, ConditionalProbability = 0.2000000004 },
                new() { NextLandId = 3, ConditionalProbability = 0.2000000002 },
                new() { NextLandId = 4, ConditionalProbability = 0.2 },
                new() { NextLandId = 5, ConditionalProbability = 0.3999999994 }
            };
            for (int i = 0; i < 15; i++)
            {
                ReplayEvaluator.RecordMultiBranchCalibration(board4, 1, orderA42, actualNext: 3, permBins42);
                ReplayEvaluator.RecordMultiBranchCalibration(board4, 1, orderB42, actualNext: 3, permBins42);
            }
            if (!permBins42.TryGetValue("20.00000002%", out var midBin42) || midBin42.Opp != 30)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 42b): Exit 2 was split across bins on sibling permutation: " + string.Join(",", permBins42.Keys));
                return 1;
            }

            // Test 43 (Round 7 #11 & #12):
            //   43a: Primary CDN returning semantically corrupt replay (unknown mover empty 5028) falls back to healthy backup CDN!
            //   43b: Illegal edge on known layout followed by 1113 switching to unloaded MapIndex MUST preserve IllegalMoveEdges=1 on MissingMap!
            byte[] semCorrupt43 = ConcatFrames(MakeFrame(1003, tokRun37), MakeFrame(5028, tokEmptyUnk37), MakeFrame(1016, tokFin37));
            byte[] valid37 = ConcatFrames(MakeFrame(1003, tokRun37), MakeFrame(1016, tokFin37));
            using (var c43b = new HttpClient(new StubHttpHandler(url => url.Contains("cdn1")
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(semCorrupt43) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(valid37) })))
            {
                var (b43b, ev43b, corrupt43b) = Program.DownloadAndEvaluateFromUrlsAsync(
                    c43b,
                    new[] { "http://cdn1/1", "http://cdn2/1" },
                    b => Program.SafeEvaluateReplay("1", b, dec37, forkCatalog),
                    null,
                    CancellationToken.None).GetAwaiter().GetResult();
                if (b43b == null || ev43b == null || ev43b.ReplaysVerified != 1 || corrupt43b)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 43a): Semantically corrupt primary CDN blocked healthy backup CDN.");
                    return 1;
                }
            }
            var dec43c = new StubDecoder();
            int tokRun43c = dec43c.Register(new StubRunning { Room = new StubRoom { MapId = 82016, MapIndex = 0, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1 } } } } });
            int tokIll43c = dec43c.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 5 } });
            int tokSnapMiss43c = dec43c.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { MapId = 82016, MapIndex = 99 } });
            int tokFin43c = dec43c.Register(new StubFinish());
            var res43c = ReplayEvaluator.EvaluateBytes("ill-then-miss",
                ConcatFrames(MakeFrame(1003, tokRun43c), MakeFrame(5028, tokIll43c), MakeFrame(1113, tokSnapMiss43c), MakeFrame(1016, tokFin43c)),
                dec43c, forkCatalog);
            if (res43c.MissingMap != 1 || res43c.IllegalMoveEdges != 1 || !Program.NeedsCacheRecovery(res43c))
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 43b): Subsequent MissingMap erased prefix IllegalMoveEdges (miss={res43c.MissingMap}, illegal={res43c.IllegalMoveEdges}).");
                return 1;
            }

            // Test 44 (Round 7 #15 & #20):
            //   44a: ProbBin with SumPred=0, Chosen=1 (z=+Infinity) MUST fail GATE 3 AND serialize JSON + MD without throwing!
            //   44b: 1 DownloadFailed + 2 duplicate non-PVE requests MUST report DownloadFailRatio == 0.5 (1/2, NOT diluted to 1/3)!
            var infSum44 = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
            PopulatePassingBaseline(infSum44);
            infSum44.ProbBins["exp(-745.826)"] = new ProbBin { Opp = 30, SumPred = 0.0, Chosen = 1 };
            string tmpJson44 = Path.Combine(Path.GetTempPath(), "certifier-inf-" + Guid.NewGuid().ToString("N") + ".json");
            string tmpMd44 = Path.Combine(Path.GetTempPath(), "certifier-inf-" + Guid.NewGuid().ToString("N") + ".md");
            try
            {
                bool passed44 = ReportWriter.PrintAndExport(infSum44, forkCatalog, 0.1, t, tmpJson44, tmpMd44);
                if (passed44 || !File.Exists(tmpJson44) || !File.Exists(tmpMd44))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 44a): Infinite-z calibration failed to export JSON/MD cleanly.");
                    return 1;
                }
                using var doc44 = System.Text.Json.JsonDocument.Parse(File.ReadAllText(tmpJson44));
                var row44 = doc44.RootElement.GetProperty("calibration").EnumerateArray().First();
                if (row44.GetProperty("z").ValueKind != System.Text.Json.JsonValueKind.Null ||
                    row44.GetProperty("zStatus").GetString() != "+Infinity")
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 44a): Infinite-z JSON representation incorrect.");
                    return 1;
                }
            }
            finally
            {
                try { if (File.Exists(tmpJson44)) File.Delete(tmpJson44); } catch { }
                try { if (File.Exists(tmpMd44)) File.Delete(tmpMd44); } catch { }
            }
            var dlFail44 = new CertificationSummary { ReplaysAttempted = 1, RequestedReplayId = "1788434495879999", DownloadFailed = 1 };
            var merged44b = Program.DeduplicateAndMerge(new[] { dlFail44, npveA, npveB });
            var eval44b = ReportWriter.EvaluateGates(merged44b, t);
            if (eval44b.UniqueAttempted != 2 || Math.Abs(eval44b.DownloadFailRatio - 0.5) > 1e-9)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 44b): Duplicate non-PVE diluted DownloadFailRatio (unique={eval44b.UniqueAttempted}, ratio={eval44b.DownloadFailRatio}).");
                return 1;
            }

            // Test 45 (Round 8 #1 & #23):
            //   45a: Report output colliding with actual cache file path (even without --save-cache) MUST be rejected by HasCachePathConflict.
            //   45b: Unix root "/" containment check MUST recognize "/tmp/report.json" as inside "/".
            string tmpRoot45 = Path.Combine(Path.GetTempPath(), "certifier-r8-" + Guid.NewGuid().ToString("N"));
            try
            {
                string cache45 = Path.Combine(tmpRoot45, "cache");
                Directory.CreateDirectory(cache45);
                string replayFile45 = Path.Combine(cache45, "1000000000");
                File.WriteAllBytes(replayFile45, valid37);
                if (!Program.HasCachePathConflict(new[] { "1000000000" }, cache45, null, null, replayFile45, null, out _))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 45a): Report output colliding with cache replay path was not rejected.");
                    return 1;
                }
                if (!ReportWriter.IsNormalizedPathInsideDirectory("/tmp/report.json", "/", '/', StringComparison.Ordinal) ||
                    ReportWriter.IsNormalizedPathInsideDirectory("/tmp2/report.json", "/tmp", '/', StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 45b): Unix root '/' directory containment check failed.");
                    return 1;
                }
            }
            finally { try { if (Directory.Exists(tmpRoot45)) Directory.Delete(tmpRoot45, true); } catch { } }

            // Test 46 (Round 8 #2): 30 exact (0.5, 0.5) all-Red + 30 near-50/50 (0.5+2^-42, 0.5-2^-42) all-Blue
            //          MUST NOT merge into the exact "50%" bin; "50%" has Opp=30, Chosen=30 -> GATE 3 FAILS!
            var bins46 = new Dictionary<string, ProbBin>(StringComparer.Ordinal);
            double eps42 = Math.Pow(2.0, -42);
            var exactPair46 = new List<ForkExitPrediction>
            {
                new() { NextLandId = 2, ConditionalProbability = 0.5 },
                new() { NextLandId = 3, ConditionalProbability = 0.5 }
            };
            var nearPair46 = new List<ForkExitPrediction>
            {
                new() { NextLandId = 2, ConditionalProbability = 0.5 + eps42 },
                new() { NextLandId = 3, ConditionalProbability = 0.5 - eps42 }
            };
            for (int i = 0; i < 30; i++)
            {
                ReplayEvaluator.RecordMultiBranchCalibration(board4, 1, exactPair46, actualNext: 2, bins46);
                ReplayEvaluator.RecordMultiBranchCalibration(board4, 1, nearPair46, actualNext: 3, bins46);
            }
            var sum46 = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
            PopulatePassingBaseline(sum46);
            foreach (var kv in bins46) sum46.ProbBins[kv.Key] = kv.Value;
            var gate46 = ReportWriter.EvaluateGates(sum46, t);
            if (!bins46.TryGetValue("50%", out var b50_46) || b50_46.Opp != 30 || b50_46.Chosen != 30 || gate46.CalibrationGate != GateStatus.Fail)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 46): Near-50/50 contaminated exact 50% bin (opp={b50_46?.Opp}, chosen={b50_46?.Chosen}, gate3={gate46.CalibrationGate}).");
                return 1;
            }

            // Test 47 (Round 8 #3 & #9):
            //   47a: Ordered 1040.Place 1->2, 2->3 on isolated nodes: full [1,2,3], split [1,2]+[2,3], AND omitted-first [2,3] ALL have Illegal=0!
            //   47b: Real-replay regression: 1040.Place 1->2, 2->3 followed by 5022 dice roll and normal walk [2], [1] (on 3-2-1) has Illegal=0!
            //   47c: 33-hop chained deferred 1096.Place (1->2->...->34) followed by 5028[0,1,35] (edge 34->35) has Illegal=0!
            var cat47a = BuildTestCatalog(82016,
                "{\"id\":1,\"neighbors\":[]},{\"id\":2,\"neighbors\":[]},{\"id\":3,\"neighbors\":[]},{\"id\":10,\"neighbors\":[11]},{\"id\":11,\"neighbors\":[10]}");
            CertificationSummary RunDisp47a(int[][] echoFrames)
            {
                var d = new StubDecoder();
                int r = d.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1 } } } } });
                int p1 = d.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2, BackNodeId = -1 } } } } });
                int p2 = d.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3, BackNodeId = -1 } } } } });
                var fl = new List<byte[]> { MakeFrame(1003, r), MakeFrame(1040, p1), MakeFrame(1040, p2) };
                foreach (var ef in echoFrames) fl.Add(MakeFrame(5028, d.Register(new StubMove { PlayerId = 1, NodeIds = ef })));
                fl.Add(MakeFrame(1016, d.Register(new StubFinish())));
                return ReplayEvaluator.EvaluateBytes("d47a", ConcatFrames(fl.ToArray()), d, cat47a);
            }
            var r47Full = RunDisp47a(new[] { new[] { 1, 2, 3 } });
            var r47Split = RunDisp47a(new[] { new[] { 1, 2 }, new[] { 2, 3 } });
            var r47SingleNodeSplit = RunDisp47a(new[] { new[] { 2 }, new[] { 3 } });
            var r47Omit = RunDisp47a(new[] { new[] { 2, 3 } });
            if (r47Full.IllegalMoveEdges != 0 || r47Split.IllegalMoveEdges != 0 || r47SingleNodeSplit.IllegalMoveEdges != 0 || r47Omit.IllegalMoveEdges != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 47a): Split/single-node/omitted displacement echoes flagged illegal edges (full={r47Full.IllegalMoveEdges}, split={r47Split.IllegalMoveEdges}, single={r47SingleNodeSplit.IllegalMoveEdges}, omit={r47Omit.IllegalMoveEdges}).");
                return 1;
            }
            var nodes47c = new List<string> { "{\"id\":0,\"neighbors\":[1]}", "{\"id\":1,\"neighbors\":[0]}" };
            for (int n = 2; n <= 33; n++) nodes47c.Add($"{{\"id\":{n},\"neighbors\":[]}}");
            nodes47c.Add("{\"id\":34,\"neighbors\":[35]}");
            nodes47c.Add("{\"id\":35,\"neighbors\":[34]}");
            var cat47c = BuildTestCatalog(82016, string.Join(",", nodes47c));
            var dec47c = new StubDecoder();
            int run47c = dec47c.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0 } } } } });
            int roll47c = dec47c.Register(new StubThrowDice { PlayerId = 1 });
            var eff47c = new Dictionary<int, StubMoveEffectBucket>();
            for (int n = 1; n <= 33; n++)
            {
                eff47c[n] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = n + 1, BackNodeId = -1 } } } } } } };
            }
            int sm47c = dec47c.Register(new StubSkillMoveEffect { PlayerId = 1, EffectData = eff47c });
            int mv47c = dec47c.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1, 35 } });
            int fin47c = dec47c.Register(new StubFinish());
            var r47c = ReplayEvaluator.EvaluateBytes("chain33",
                ConcatFrames(MakeFrame(1003, run47c), MakeFrame(5022, roll47c), MakeFrame(1096, sm47c), MakeFrame(5028, mv47c), MakeFrame(1016, fin47c)),
                dec47c, cat47c);
            if (r47c.ReplaysVerified != 1 || r47c.IllegalMoveEdges != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 47c): 33-hop chained 1096.Place truncated at 32 hops (illegal={r47c.IllegalMoveEdges}).");
                return 1;
            }

            // Test 48 (Round 8 #4, #5, #6):
            //   48a (#4): 1096 EffectData in reverse key order [2: 2->3, 1: 1->2] with player at 1 followed by 5028[4] (3->4) -> Illegal=0!
            //   48b (#5): 1040.Place 1->999 (node 999 not on board) followed by 5028[1,999] -> IllegalMoveEdges > 0!
            //   48c (#6): 1003 (MapId=82016) followed by 1113 (MapId=82099) -> TruncatedOrCorrupt == 1!
            var cat48a = BuildTestCatalog(82016,
                "{\"id\":1,\"neighbors\":[]},{\"id\":2,\"neighbors\":[]},{\"id\":3,\"neighbors\":[4]},{\"id\":4,\"neighbors\":[3]}");
            var dec48a = new StubDecoder();
            int run48a = dec48a.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1 } } } } });
            int sm48a = dec48a.Register(new StubSkillMoveEffect
            {
                PlayerId = 1,
                EffectData = new Dictionary<int, StubMoveEffectBucket>
                {
                    [2] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3, BackNodeId = -1 } } } } } } },
                    [1] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2, BackNodeId = -1 } } } } } } }
                }
            });
            int mv48a = dec48a.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 4 } });
            int fin48a = dec48a.Register(new StubFinish());
            var r48a = ReplayEvaluator.EvaluateBytes("order1096",
                ConcatFrames(MakeFrame(1003, run48a), MakeFrame(1096, sm48a), MakeFrame(5028, mv48a), MakeFrame(1016, fin48a)),
                dec48a, cat48a);
            if (r48a.ReplaysVerified != 1 || r48a.IllegalMoveEdges != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 48a): 1096 EffectData depended on key enumeration order (illegal={r48a.IllegalMoveEdges}).");
                return 1;
            }
            var cat48b = BuildTestCatalog(82016, "{\"id\":1,\"neighbors\":[2]},{\"id\":2,\"neighbors\":[1]}");
            var dec48b = new StubDecoder();
            int run48b = dec48b.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1 } } } } });
            int place48b = dec48b.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 999, BackNodeId = -1 } } } } });
            int mv48b = dec48b.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 999 } });
            int fin48b = dec48b.Register(new StubFinish());
            var r48b = ReplayEvaluator.EvaluateBytes("oob-place",
                ConcatFrames(MakeFrame(1003, run48b), MakeFrame(1040, place48b), MakeFrame(5028, mv48b), MakeFrame(1016, fin48b)),
                dec48b, cat48b);
            if (r48b.IllegalMoveEdges == 0)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 48b): Out-of-board Place 1->999 bypassed GATE 0 illegal edge validation.");
                return 1;
            }
            var dec48c = new StubDecoder();
            int run48c = dec48c.Register(new StubRunning { Room = new StubRoom { MapId = 82016, MapIndex = 0 } });
            int snap48c = dec48c.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { MapId = 82099, MapIndex = 0 } });
            int fin48c = dec48c.Register(new StubFinish());
            var r48c = ReplayEvaluator.EvaluateBytes("bad-snap-map",
                ConcatFrames(MakeFrame(1003, run48c), MakeFrame(1113, snap48c), MakeFrame(1016, fin48c)),
                dec48c, cat48b);
            if (r48c.TruncatedOrCorrupt != 1 || r48c.ReplaysVerified != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 48c): 1113 switching to different MapId 82099 was not flagged corrupt (corrupt={r48c.TruncatedOrCorrupt}, verified={r48c.ReplaysVerified}).");
                return 1;
            }

            // Test 49 (Round 8 #7 & #8):
            //   49a (#7): Monster steps & fights at fork A (1), then same-round same-actor 1113 (and 1040.Place) relocates it to fork B (5, Front=[6,7], P1 at 7):
            //             leaving B MUST clear foughtOnTile (scoring in PostNormalCombatMidFork -> Blue 7, NOT PostCombatFork -> Red 6)!
            //   49b (#8): Deferred 1096 effect on layout 0 (1->3) MUST be cleared on same-actor same-round 1113 layout switch to layout 1 (0->1->2)!
            var cat49a = BuildTestCatalog(82016,
                "{\"id\":0,\"neighbors\":[1]},{\"id\":1,\"neighbors\":[2,3,0]},{\"id\":2,\"neighbors\":[1]},{\"id\":3,\"neighbors\":[1]}," +
                "{\"id\":4,\"neighbors\":[5]},{\"id\":5,\"neighbors\":[6,7,4]},{\"id\":6,\"neighbors\":[5]},{\"id\":7,\"neighbors\":[5]}");
            CertificationSummary RunReloc49a(bool viaPlace)
            {
                var d = new StubDecoder();
                var p1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 7 } };
                var p2 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 1 } };
                var m0 = new StubUnit { Id = 700, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 } } };
                int r = d.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1, p2 }, Monsters = new List<StubUnit> { m0 } } });
                int roll = d.Register(new StubThrowDice { PlayerId = 700 });
                int mv1 = d.Register(new StubMove { PlayerId = 700, NodeIds = new[] { 0, 1 } });
                int btl = d.Register(new StubBattle { Battle = new StubBattleInner { Attacker = new StubBattleUnit { PlayerId = 700 }, Defender = new StubBattleUnit { PlayerId = 2 } } });
                byte[] relocFrame;
                if (viaPlace)
                {
                    int pl = d.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 700, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 5, BackNodeId = 4, FrontNodeIds = new[] { 6, 7 } } } } } });
                    relocFrame = MakeFrame(1040, pl);
                }
                else
                {
                    var mB = new StubUnit { Id = 700, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 5, BackNodeId = 4, FrontNodeIds = new[] { 6, 7 } } };
                    int sn = d.Register(new StubSnap { PlayerId = 700, Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1, p2 }, Monsters = new List<StubUnit> { mB } } });
                    relocFrame = MakeFrame(1113, sn);
                }
                int mv2 = d.Register(new StubMove { PlayerId = 700, NodeIds = new[] { 5, 7 } });
                int fin = d.Register(new StubFinish());
                return ReplayEvaluator.EvaluateBytes("r49a", ConcatFrames(MakeFrame(1003, r), MakeFrame(5022, roll), MakeFrame(5028, mv1), MakeFrame(1007, btl), relocFrame, MakeFrame(5028, mv2), MakeFrame(1016, fin)), d, cat49a);
            }
            var r49Snap = RunReloc49a(false);
            var r49Place = RunReloc49a(true);
            if (r49Snap.Buckets["PostNormalCombatMidFork"].DetHits != 1 || r49Snap.Buckets["PostCombatFork"].Total != 0 ||
                r49Place.Buckets["PostNormalCombatMidFork"].DetHits != 1 || r49Place.Buckets["PostCombatFork"].Total != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 49a): Stale foughtOnTile leaked across 1113/Place relocation (snapPost={r49Snap.Buckets["PostCombatFork"].Total}, placePost={r49Place.Buckets["PostCombatFork"].Total}).");
                return 1;
            }
            var cat49b = new BoardCatalog();
            string json49b = "{\"maps\":[{\"id\":82016,\"name\":\"MultiLayout\",\"layouts\":{" +
                "\"0\":{\"nodes\":[{\"id\":0,\"neighbors\":[1]},{\"id\":1,\"neighbors\":[0]},{\"id\":3,\"neighbors\":[]}]}," +
                "\"1\":{\"nodes\":[{\"id\":0,\"neighbors\":[1]},{\"id\":1,\"neighbors\":[0,2]},{\"id\":2,\"neighbors\":[1]},{\"id\":3,\"neighbors\":[]}]}" +
                "}}]}";
            string tmpMap49b = Path.Combine(Path.GetTempPath(), "certifier-map49b-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(tmpMap49b, json49b);
                cat49b.LoadJsonFile(tmpMap49b);
            }
            finally { try { if (File.Exists(tmpMap49b)) File.Delete(tmpMap49b); } catch { } }
            var dec49b = new StubDecoder();
            var u49b = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0 } };
            int run49b = dec49b.Register(new StubRunning { Room = new StubRoom { MapId = 82016, MapIndex = 0, Round = 1, Players = new List<StubUnit> { u49b } } });
            int roll49b = dec49b.Register(new StubThrowDice { PlayerId = 1 });
            int sm49b = dec49b.Register(new StubSkillMoveEffect { PlayerId = 1, EffectData = new Dictionary<int, StubMoveEffectBucket> { [1] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3, BackNodeId = -1 } } } } } } } } });
            int snap49b = dec49b.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { MapId = 82016, MapIndex = 1, Round = 1, Players = new List<StubUnit> { u49b } } });
            int mv49b = dec49b.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1, 2 } });
            int fin49b = dec49b.Register(new StubFinish());
            var r49b = ReplayEvaluator.EvaluateBytes("layout-switch-1096",
                ConcatFrames(MakeFrame(1003, run49b), MakeFrame(5022, roll49b), MakeFrame(1096, sm49b), MakeFrame(1113, snap49b), MakeFrame(5028, mv49b), MakeFrame(1016, fin49b)),
                dec49b, cat49b);
            if (r49b.ReplaysVerified != 1 || r49b.IllegalMoveEdges != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 49b): Old-layout deferred 1096 leaked across 1113 layout switch (illegal={r49b.IllegalMoveEdges}).");
                return 1;
            }

            // Test 50 (Round 8 #10, #11, #12, #15, #16):
            //   50a (#10): PreregisterExternalCacheIdentity registers SHA of healthy legacy cache file A outside corpus [B].
            //   50b (#11): Verified A + corrupt ID-mismatch B (same SHA as A) + DownloadFailed C -> UniqueAttempted=2, DownloadFailRatio=0.5!
            //   50c (#12): Primary CDN returning MissingMap (layout 99) continues to backup CDN returning certifiable layout 0!
            //   50d (#15 & #16): Directed 0->1, 1->[2,3] Lingling push 0->1 scores Red(2); same-tile Lingling Place(F, Back=A) with caster at C uses Back=A -> picks B!
            string tmpRoot50 = Path.Combine(Path.GetTempPath(), "certifier-r50-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tmpRoot50);
                File.WriteAllBytes(Path.Combine(tmpRoot50, "1000000001"), valid37);
                var seenSha50 = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
                var seenId50 = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
                Program.PreregisterExternalCacheIdentity(tmpRoot50, new[] { "1000000002" }, dec37, seenSha50, seenId50);
                string expectedSha50 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(valid37));
                if (!seenSha50.ContainsKey(expectedSha50))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 50a): External cached replay SHA was not pre-registered.");
                    return 1;
                }
            }
            finally { try { if (Directory.Exists(tmpRoot50)) Directory.Delete(tmpRoot50, true); } catch { } }

            var ver50b = new CertificationSummary { ReplaysAttempted = 1, ReplaysVerified = 1, RequestedReplayId = "1000000001", VerifiedReplayId = "1000000001", ContentSha256 = "AAA111" };
            var dupCorrupt50b = new CertificationSummary { ReplaysAttempted = 1, TruncatedOrCorrupt = 1, RequestedReplayId = "1000000002", VerifiedReplayId = "1000000001", ContentSha256 = "AAA111" };
            var dlFail50b = new CertificationSummary { ReplaysAttempted = 1, DownloadFailed = 1, RequestedReplayId = "1000000003" };
            var merged50b = Program.DeduplicateAndMerge(new[] { dlFail50b, dupCorrupt50b, ver50b });
            var eval50b = ReportWriter.EvaluateGates(merged50b, t);
            if (merged50b.TruncatedOrCorrupt != 1 || merged50b.DuplicateReplays != 1 || eval50b.UniqueAttempted != 2 || Math.Abs(eval50b.DownloadFailRatio - 0.5) > 1e-9)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 50b): Corrupt duplicate SHA diluted DownloadFailRatio (dup={merged50b.DuplicateReplays}, unique={eval50b.UniqueAttempted}, ratio={eval50b.DownloadFailRatio}).");
                return 1;
            }

            byte[] missingMapPayload50c = ConcatFrames(MakeFrame(1003, tokRun43c), MakeFrame(1113, tokSnapMiss43c), MakeFrame(1016, tokFin43c));
            int backupHits50c = 0;
            CertificationSummary primaryEval50c = null;
            using (var c50c = new HttpClient(new StubHttpHandler(url =>
            {
                if (url.Contains("cdn1")) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(missingMapPayload50c) };
                backupHits50c++;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(valid37) };
            })))
            {
                var (b50c, ev50c, corrupt50c) = Program.DownloadAndEvaluateFromUrlsAsync(
                    c50c,
                    new[] { "http://cdn1/1", "http://cdn2/1" },
                    b =>
                    {
                        bool isPrimary = b.SequenceEqual(missingMapPayload50c);
                        var ev = Program.SafeEvaluateReplay("1", b, isPrimary ? dec43c : dec37, forkCatalog);
                        if (isPrimary) primaryEval50c = ev;
                        return ev;
                    },
                    null,
                    CancellationToken.None).GetAwaiter().GetResult();
                string expectedSha50c = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(valid37));
                if (primaryEval50c == null || primaryEval50c.MissingMap != 1 || primaryEval50c.ParseErrors != 0 || primaryEval50c.TruncatedOrCorrupt != 0 ||
                    backupHits50c == 0 || b50c == null || !b50c.SequenceEqual(valid37) ||
                    ev50c == null || ev50c.ReplaysVerified != 1 || ev50c.MissingMap != 0 ||
                    ev50c.ContentSha256 != expectedSha50c || corrupt50c)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 50c): MissingMap primary CDN check failed (primaryMiss={primaryEval50c?.MissingMap}, primaryErr={primaryEval50c?.ParseErrors}, backupHits={backupHits50c}, verified={ev50c?.ReplaysVerified}, bytesMatch={b50c?.SequenceEqual(valid37)}).");
                    return 1;
                }
            }

            // 50d (#15): Directed 0->1, 1->[2,3] Lingling push 0->1 scores Red(2) deterministically!
            var cat50d = BuildTestCatalog(82016, "{\"id\":0,\"neighbors\":[1]},{\"id\":1,\"neighbors\":[2,3]},{\"id\":2,\"neighbors\":[]},{\"id\":3,\"neighbors\":[]}");
            var dec50d = new StubDecoder();
            int run50d = dec50d.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 128, NodeId = 0 } } }, Monsters = new List<StubUnit> { new StubUnit { Id = 750, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1 } } } } });
            int push50d = dec50d.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { Id = 12801 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 750, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1, BackNodeId = 0 } } } } });
            int roll50d = dec50d.Register(new StubThrowDice { PlayerId = 750 });
            int mv50d = dec50d.Register(new StubMove { PlayerId = 750, NodeIds = new[] { 1, 2 } });
            int fin50d = dec50d.Register(new StubFinish());
            var r50d = ReplayEvaluator.EvaluateBytes("ling-dir2",
                ConcatFrames(MakeFrame(1003, run50d), MakeFrame(1040, push50d), MakeFrame(5022, roll50d), MakeFrame(5028, mv50d), MakeFrame(1016, fin50d)),
                dec50d, cat50d);
            if (r50d.Buckets["MidWalkFork"].DetHits != 1 || r50d.Buckets["MidWalkFork"].ProbTotal != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 50d-15): Lingling directed 2-exit push was not scored deterministically (hits={r50d.Buckets["MidWalkFork"].DetHits}, prob={r50d.Buckets["MidWalkFork"].ProbTotal}).");
                return 1;
            }

            // 50d (#16): Same-tile Lingling Place(F=1, Back=A=2) with caster at C=4, F exits [2,3,4] -> uses Back=2 -> picks B=3!
            var cat50e = BuildTestCatalog(82016, "{\"id\":1,\"neighbors\":[2,3,4]},{\"id\":2,\"neighbors\":[1]},{\"id\":3,\"neighbors\":[1]},{\"id\":4,\"neighbors\":[1]}");
            var dec50e = new StubDecoder();
            int run50e = dec50e.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 128, NodeId = 4 } } }, Monsters = new List<StubUnit> { new StubUnit { Id = 751, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 1, BackNodeId = -1 } } } } });
            int push50e = dec50e.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { Id = 12801 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 751, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1, BackNodeId = 2 } } } } });
            int roll50e = dec50e.Register(new StubThrowDice { PlayerId = 751 });
            int mv50e = dec50e.Register(new StubMove { PlayerId = 751, NodeIds = new[] { 1, 3 } });
            int fin50e = dec50e.Register(new StubFinish());
            var r50e = ReplayEvaluator.EvaluateBytes("ling-same-tile-back",
                ConcatFrames(MakeFrame(1003, run50e), MakeFrame(1040, push50e), MakeFrame(5022, roll50e), MakeFrame(5028, mv50e), MakeFrame(1016, fin50e)),
                dec50e, cat50e);
            if (r50e.Buckets["SpawnFork"].DetTotal != 1 || r50e.Buckets["SpawnFork"].DetHits != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 50d-16): Same-tile Lingling Place ignored valid BackNodeId=2 in favor of caster at 4 (hits={r50e.Buckets["SpawnFork"].DetHits}/{r50e.Buckets["SpawnFork"].DetTotal}).");
                return 1;
            }

            // Test 51 (Round 9 #1 & #5):
            //   51a (#1): Out-of-board non-negative unit placement in 1003, 1113, and 1018 MUST increment IllegalMoveEdges!
            //   51b (#5): Unregistered 5022 dice roller (PlayerId=999) MUST fail verification as TruncatedOrCorrupt!
            var dec51a = new StubDecoder();
            int run51a = dec51a.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1 } } } } });
            int snap51a = dec51a.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { MapId = 82016, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 999 } } } } });
            int fin51a = dec51a.Register(new StubFinish());
            var r51Snap = ReplayEvaluator.EvaluateBytes("oob-1113", ConcatFrames(MakeFrame(1003, run51a), MakeFrame(1113, snap51a), MakeFrame(1016, fin51a)), dec51a, cat48b);
            int run51Init = dec51a.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 999 } } } } });
            var r51Init = ReplayEvaluator.EvaluateBytes("oob-1003", ConcatFrames(MakeFrame(1003, run51Init), MakeFrame(1016, fin51a)), dec51a, cat48b);
            int ref51 = dec51a.Register(new StubMonsterRefresh { Monster = new StubUnit { Id = 888, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 999 } } });
            var r51Ref = ReplayEvaluator.EvaluateBytes("oob-1018", ConcatFrames(MakeFrame(1003, run51a), MakeFrame(1018, ref51), MakeFrame(1016, fin51a)), dec51a, cat48b);
            if (r51Snap.IllegalMoveEdges == 0 || r51Init.IllegalMoveEdges == 0 || r51Ref.IllegalMoveEdges == 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 51a): Out-of-board unit in 1003/1113/1018 bypassed IllegalMoveEdges ({r51Init.IllegalMoveEdges},{r51Snap.IllegalMoveEdges},{r51Ref.IllegalMoveEdges}).");
                return 1;
            }
            var dec51b = new StubDecoder();
            int run51b = dec51b.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Monsters = new List<StubUnit> { new StubUnit { Id = 800, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 1 } } } } });
            int roll51b = dec51b.Register(new StubThrowDice { PlayerId = 999 });
            int mv51b = dec51b.Register(new StubMove { PlayerId = 800, NodeIds = new[] { 1, 2 } });
            int fin51b = dec51b.Register(new StubFinish());
            var r51b = ReplayEvaluator.EvaluateBytes("unk-dice", ConcatFrames(MakeFrame(1003, run51b), MakeFrame(5022, roll51b), MakeFrame(5028, mv51b), MakeFrame(1016, fin51b)), dec51b, cat50e);
            if (r51b.TruncatedOrCorrupt != 1 || r51b.ReplaysVerified != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 51b): Unregistered 5022 dice roller was accepted (corrupt={r51b.TruncatedOrCorrupt}, verified={r51b.ReplaysVerified}).");
                return 1;
            }

            // Test 52 (Round 9 #4 & #6):
            //   52a (#4): Deferred 1096 2->3 registered while at 1, confirmed at 2 by same-turn 1113, followed by 5028[2,4] OR 5028[4] (edge 3->4) -> BOTH Illegal=0!
            //   52b (#6): Round 1 Place 1->2->3 (no echo), Round 2 1113 confirms unit at 3, then legal walk 3->1->2->4 via [1,2] + [4] -> Illegal=0!
            CertificationSummary RunSnapDeferred52a(int[] moveNodes)
            {
                var d = new StubDecoder();
                int r = d.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1 } } } } });
                int roll = d.Register(new StubThrowDice { PlayerId = 1 });
                int sm = d.Register(new StubSkillMoveEffect { PlayerId = 1, EffectData = new Dictionary<int, StubMoveEffectBucket> { [2] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3, BackNodeId = -1 } } } } } } } } });
                int sn = d.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2 } } } } });
                int mv = d.Register(new StubMove { PlayerId = 1, NodeIds = moveNodes });
                int fin = d.Register(new StubFinish());
                return ReplayEvaluator.EvaluateBytes("snap1096", ConcatFrames(MakeFrame(1003, r), MakeFrame(5022, roll), MakeFrame(1096, sm), MakeFrame(1113, sn), MakeFrame(5028, mv), MakeFrame(1016, fin)), d, cat48a);
            }
            var r52WithStart = RunSnapDeferred52a(new[] { 2, 4 });
            var r52OmitStart = RunSnapDeferred52a(new[] { 4 });
            if (r52WithStart.IllegalMoveEdges != 0 || r52OmitStart.IllegalMoveEdges != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 52a): 1113-confirmed deferred 1096 diverged between [2,4] and [4] ({r52WithStart.IllegalMoveEdges},{r52OmitStart.IllegalMoveEdges}).");
                return 1;
            }
            var cat52b = BuildTestCatalog(82016, "{\"id\":1,\"neighbors\":[2,3]},{\"id\":2,\"neighbors\":[1,4]},{\"id\":3,\"neighbors\":[1]},{\"id\":4,\"neighbors\":[2]}");
            var dec52b = new StubDecoder();
            int run52b = dec52b.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1 } } } } });
            int roll52b = dec52b.Register(new StubThrowDice { PlayerId = 1 });
            int pl52_1 = dec52b.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2, BackNodeId = -1 } } } } });
            int pl52_2 = dec52b.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3, BackNodeId = -1 } } } } });
            int snap52b = dec52b.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { MapId = 82016, Round = 2, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 3 } } } } });
            int mv52_1 = dec52b.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 2 } });
            int mv52_2 = dec52b.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 4 } });
            int fin52b = dec52b.Register(new StubFinish());
            var r52b = ReplayEvaluator.EvaluateBytes("snap-newturn-hops",
                ConcatFrames(MakeFrame(1003, run52b), MakeFrame(5022, roll52b), MakeFrame(1040, pl52_1), MakeFrame(1040, pl52_2), MakeFrame(1113, snap52b), MakeFrame(5028, mv52_1), MakeFrame(5028, mv52_2), MakeFrame(1016, fin52b)),
                dec52b, cat52b);
            if (r52b.ReplaysVerified != 1 || r52b.IllegalMoveEdges != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 52b): Stale prior-turn hops leaked across new-round 1113 (illegal={r52b.IllegalMoveEdges}).");
                return 1;
            }

            // Test 53 (Round 9 #7 & #8):
            //   53a (#7): Single 1040 containing two ordinary Places (F->G then G->F) after combat on F MUST clear foughtOnTile!
            //   53b (#8): 1047 starting on layout 0 tile 0, then switching to layout 1 via 1113 MUST NOT exclude marked P2 standing on layout 1 tile 0!
            var dec53a = new StubDecoder();
            var p1_53a = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 3 } };
            var p2_53a = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 1 } };
            var m53a = new StubUnit { Id = 810, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 } } };
            int run53a = dec53a.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_53a, p2_53a }, Monsters = new List<StubUnit> { m53a } } });
            int roll53a = dec53a.Register(new StubThrowDice { PlayerId = 810 });
            int mv1_53a = dec53a.Register(new StubMove { PlayerId = 810, NodeIds = new[] { 0, 1 } });
            int btl53a = dec53a.Register(new StubBattle { Battle = new StubBattleInner { Attacker = new StubBattleUnit { PlayerId = 810 }, Defender = new StubBattleUnit { PlayerId = 2 } } });
            int bounce53a = dec53a.Register(new StubAttr
            {
                PlayerId = 1,
                EffectDatas = new List<StubEffect>
                {
                    new StubEffect { PlayerId = 810, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2, BackNodeId = -1 } } },
                    new StubEffect { PlayerId = 810, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1, BackNodeId = 0, FrontNodeIds = new[] { 2, 3 } } } }
                }
            });
            int mv2_53a = dec53a.Register(new StubMove { PlayerId = 810, NodeIds = new[] { 1, 3 } });
            int fin53a = dec53a.Register(new StubFinish());
            var r53a = ReplayEvaluator.EvaluateBytes("bounce-f-g-f",
                ConcatFrames(MakeFrame(1003, run53a), MakeFrame(5022, roll53a), MakeFrame(5028, mv1_53a), MakeFrame(1007, btl53a), MakeFrame(1040, bounce53a), MakeFrame(5028, mv2_53a), MakeFrame(1016, fin53a)),
                dec53a, cat49a);
            if (r53a.Buckets["PostNormalCombatMidFork"].DetHits != 1 || r53a.Buckets["PostCombatFork"].Total != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 53a): Single-frame F->G->F Place resurrected PostCombatFork (post={r53a.Buckets["PostCombatFork"].Total}, mid={r53a.Buckets["PostNormalCombatMidFork"].DetHits}).");
                return 1;
            }
            var cat53b = new BoardCatalog();
            string json53b = "{\"maps\":[{\"id\":82016,\"name\":\"DuckLayout\",\"layouts\":{" +
                "\"0\":{\"nodes\":[{\"id\":0,\"neighbors\":[1]},{\"id\":1,\"neighbors\":[0]}]}," +
                "\"1\":{\"nodes\":[{\"id\":1,\"neighbors\":[2]},{\"id\":2,\"neighbors\":[3,0,1]},{\"id\":3,\"neighbors\":[2]},{\"id\":0,\"neighbors\":[2]}]}" +
                "}}]}";
            string tmpMap53b = Path.Combine(Path.GetTempPath(), "certifier-map53b-" + Guid.NewGuid().ToString("N") + ".json");
            try { File.WriteAllText(tmpMap53b, json53b); cat53b.LoadJsonFile(tmpMap53b); }
            finally { try { if (File.Exists(tmpMap53b)) File.Delete(tmpMap53b); } catch { } }
            var dec53b = new StubDecoder();
            var m53b0 = new StubUnit { Id = 811, Hero = new StubHero { HeroId = 1047, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 } } };
            int run53b = dec53b.Register(new StubRunning { Room = new StubRoom { MapId = 82016, MapIndex = 0, Round = 1, Monsters = new List<StubUnit> { m53b0 } } });
            int roll53b = dec53b.Register(new StubThrowDice { PlayerId = 811 });
            int mv1_53b = dec53b.Register(new StubMove { PlayerId = 811, NodeIds = new[] { 0, 1 } });
            var p1_53b = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 3 } };
            var p2_53b = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 0, Buffs = new Dictionary<int, object> { [10470101] = new StubBuffInfo { BuffId = 10470101 } } } };
            var m53b1 = new StubUnit { Id = 811, Hero = new StubHero { HeroId = 1047, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 } } };
            int snap53b = dec53b.Register(new StubSnap { PlayerId = 811, Room = new StubRoom { MapId = 82016, MapIndex = 1, Round = 1, Players = new List<StubUnit> { p1_53b, p2_53b }, Monsters = new List<StubUnit> { m53b1 } } });
            int mv2_53b = dec53b.Register(new StubMove { PlayerId = 811, NodeIds = new[] { 1, 2, 0 } });
            int fin53b = dec53b.Register(new StubFinish());
            var r53b = ReplayEvaluator.EvaluateBytes("layout-switch-turnstart",
                ConcatFrames(MakeFrame(1003, run53b), MakeFrame(5022, roll53b), MakeFrame(5028, mv1_53b), MakeFrame(1113, snap53b), MakeFrame(5028, mv2_53b), MakeFrame(1016, fin53b)),
                dec53b, cat53b);
            if (r53b.Buckets["MidWalkFork"].DetTotal != 1 || r53b.Buckets["MidWalkFork"].DetHits != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 53b): Old-layout turnStartLandId=0 excluded marked target on new layout tile 0 (hits={r53b.Buckets["MidWalkFork"].DetHits}/{r53b.Buckets["MidWalkFork"].DetTotal}).");
                return 1;
            }

            // Test 54 (Round 9 #11 & #12):
            //   54a (#11): Non-PVE ID mismatch preserves VerifiedReplayId so Pass 2 deduplication excludes it from DownloadFailRatio!
            //   54b (#12): Failed cache publish on target A (blocked by directory) does NOT lock dedup identity; target B succeeds!
            var dec54a = new StubDecoder();
            int npRun54a = dec54a.Register(new StubRunning { Room = new StubRoom { MapId = 10001 } });
            int npFin54a = dec54a.Register(new StubFinish { ReplayId = "1000000010" });
            int npAttr54a = dec54a.Register(new StubAttr { PlayerId = 1 });
            byte[] npBytesA = ConcatFrames(MakeFrame(1003, npRun54a), MakeFrame(1016, npFin54a));
            byte[] npBytesB = ConcatFrames(MakeFrame(1003, npRun54a), MakeFrame(1016, npFin54a), MakeFrame(1040, npAttr54a));
            var sum54A = ReplayEvaluator.EvaluateBytes("1000000010", npBytesA, dec54a, forkCatalog);
            var sum54B = ReplayEvaluator.EvaluateBytes("1000000011", npBytesB, dec54a, forkCatalog);
            var sum54C = new CertificationSummary { ReplaysAttempted = 1, RequestedReplayId = "1000000012", DownloadFailed = 1 };
            var merged54a = Program.DeduplicateAndMerge(new[] { sum54C, sum54B, sum54A });
            var eval54a = ReportWriter.EvaluateGates(merged54a, t);
            if (sum54B.VerifiedReplayId != "1000000010" || merged54a.DuplicateReplays != 1 || eval54a.UniqueAttempted != 2 || Math.Abs(eval54a.DownloadFailRatio - 0.5) > 1e-9)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 54a): Non-PVE ID mismatch lost VerifiedReplayId ({sum54B.VerifiedReplayId}, dup={merged54a.DuplicateReplays}, ratio={eval54a.DownloadFailRatio}).");
                return 1;
            }
            string tmpRoot54 = Path.Combine(Path.GetTempPath(), "certifier-r54-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tmpRoot54);
                string blockedPath = Path.Combine(tmpRoot54, "1000000020");
                Directory.CreateDirectory(blockedPath); // occupies target path as directory so atomic write to blockedPath fails
                string goodPath = Path.Combine(tmpRoot54, "1000000021");
                var seenSha54 = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
                var seenId54 = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
                var pubLock54 = new object();
                var cleanLegacy54 = new CertificationSummary { ReplaysAttempted = 1, ReplaysVerified = 1, ContentSha256 = "LEGACY_SHA_54" };
                bool pubA = Program.TryPublishCacheIfUnique(blockedPath, tmpRoot54, true, valid37, cleanLegacy54, seenSha54, seenId54, pubLock54);
                bool pubB = Program.TryPublishCacheIfUnique(goodPath, tmpRoot54, true, valid37, cleanLegacy54, seenSha54, seenId54, pubLock54);
                if (pubA || !pubB || !File.Exists(goodPath))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 54b): Failed cache write locked dedup identity (pubA={pubA}, pubB={pubB}, exists={File.Exists(goodPath)}).");
                    return 1;
                }
            }
            finally { try { if (Directory.Exists(tmpRoot54)) Directory.Delete(tmpRoot54, true); } catch { } }

            // Test 55 (Round 9 #3 & #21):
            //   55a (#3): TryWriteCacheAtomic / IsCacheTargetInsideCacheRoot refuse escaping cache root!
            //   55b (#21): Parent/child --json-out="report" & --md-out="report/result.md" MUST be rejected BEFORE creating either file!
            string tmpRoot55 = Path.Combine(Path.GetTempPath(), "certifier-r55-" + Guid.NewGuid().ToString("N"));
            try
            {
                string cache55 = Path.Combine(tmpRoot55, "cache");
                string outside55 = Path.Combine(tmpRoot55, "outside.bin");
                Directory.CreateDirectory(cache55);
                File.WriteAllText(outside55, "KEEP_ME");
                if (Program.IsCacheTargetInsideCacheRoot(outside55, cache55) ||
                    Program.TryWriteCacheAtomic(outside55, valid37, cache55) ||
                    File.ReadAllText(outside55) != "KEEP_ME")
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 55a): Cache atomic write escaped cache root.");
                    return 1;
                }
                string parentOut55 = Path.Combine(tmpRoot55, "report");
                string childOut55 = Path.Combine(parentOut55, "result.md");
                if (!ReportWriter.HaveConflictingOutputPaths(parentOut55, childOut55) ||
                    Program.TryParseArgs(new[] { "--protocol-dir", "p", "--maps", "m.json", "--cache-dir", "c", "--json-out", parentOut55, "--md-out", childOut55 }, out _, out _))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 55b): Parent/child JSON and MD output paths were accepted.");
                    return 1;
                }
                bool threw55b = false;
                try { ReportWriter.PrintAndExport(infSum44, forkCatalog, 0.1, t, parentOut55, childOut55); }
                catch (ArgumentException) { threw55b = true; }
                if (!threw55b || File.Exists(parentOut55) || File.Exists(childOut55))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 55b): PrintAndExport partially wrote conflicting parent/child report paths.");
                    return 1;
                }
            }
            finally { try { if (Directory.Exists(tmpRoot55)) Directory.Delete(tmpRoot55, true); } catch { } }

            // Test 56 (Round 10 #1, #2, #14, #17):
            //   56a (#1): Case-sensitive containment rejects sibling "CACHE" vs "cache" and non-existent case-mismatch!
            //   56b (#14): saveCache=true with savePath=null returns false WITHOUT claiming SHA/VerifiedId!
            //   56c (#17 & #2): Cross-process lock + in-lock disk re-scan prevents two independent instances sharing
            //                   cacheDir from publishing identical legacy no-1016-ID replays under different IDs!
            if (ReportWriter.IsNormalizedPathInsideDirectory("/tmp/CACHE/1000000001", "/tmp/cache", '/', StringComparison.Ordinal))
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 56a): Strict Ordinal containment matched different case.");
                return 1;
            }
            string tmpRoot56 = Path.Combine(Path.GetTempPath(), "certifier-r56-" + Guid.NewGuid().ToString("N"));
            try
            {
                string cache56 = Path.Combine(tmpRoot56, "cache");
                Directory.CreateDirectory(cache56);
                // Non-existent case-mismatched dir must fail closed
                string nonExistCacheA = Path.Combine(tmpRoot56, "noexist_cache");
                string nonExistCacheB = Path.Combine(tmpRoot56, "NOEXIST_CACHE", "1000000001");
                if (ReportWriter.IsPathInsideDirectory(nonExistCacheB, nonExistCacheA))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 56a): Non-existent case-mismatched directory falsely matched.");
                    return 1;
                }

                // 56b (#14): saveCache=true, savePath=null must return false and NOT lock SHA
                var seenSha56 = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
                var seenId56 = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
                var pubLock56 = new object();
                string sha56 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(valid37));
                var clean56 = new CertificationSummary { ReplaysAttempted = 1, ReplaysVerified = 1, ContentSha256 = sha56 };
                string validPath56A = Path.Combine(cache56, "1000000030");
                bool pubNull = Program.TryPublishCacheIfUnique(null, cache56, true, valid37, clean56, seenSha56, seenId56, pubLock56);
                bool pubValid = Program.TryPublishCacheIfUnique(validPath56A, cache56, true, valid37, clean56, seenSha56, seenId56, pubLock56);
                if (pubNull || !pubValid || !File.Exists(validPath56A))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 56b): savePath=null locked dedup identity (pubNull={pubNull}, pubValid={pubValid}).");
                    return 1;
                }

                // 56c (#17): Simulated second process with empty in-memory SHA set sharing cache56 MUST NOT publish duplicate!
                var proc2Sha = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
                var proc2Id = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
                var proc2Lock = new object();
                string validPath56B = Path.Combine(cache56, "1000000031");
                bool pubProc2 = Program.TryPublishCacheIfUnique(validPath56B, cache56, true, valid37, clean56, proc2Sha, proc2Id, proc2Lock);
                if (pubProc2 || File.Exists(validPath56B))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 56c): Second process published duplicate legacy replay into shared cache (pubProc2={pubProc2}, exists={File.Exists(validPath56B)}).");
                    return 1;
                }
            }
            finally { try { if (Directory.Exists(tmpRoot56)) Directory.Delete(tmpRoot56, true); } catch { } }

            // Test 57 (Round 10 #3 & #4):
            //   57a (#3): 1113 with unregistered non-zero PlayerId=999 MUST fail as TruncatedOrCorrupt!
            //   57b (#4): Partial displacement echo merged with walking [1,2,4] after 1040.Place 1->2, 2->3 (edge 3->4) -> Illegal=0!
            var dec57a = new StubDecoder();
            int run57a = dec57a.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Monsters = new List<StubUnit> { new StubUnit { Id = 820, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 1 } } } } });
            int roll57a = dec57a.Register(new StubThrowDice { PlayerId = 820 });
            int snap57a = dec57a.Register(new StubSnap { PlayerId = 999, Room = new StubRoom { MapId = 82016, Monsters = new List<StubUnit> { new StubUnit { Id = 820, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 1 } } } } });
            int mv57a = dec57a.Register(new StubMove { PlayerId = 820, NodeIds = new[] { 1, 2 } });
            int fin57a = dec57a.Register(new StubFinish());
            var r57a = ReplayEvaluator.EvaluateBytes("unk-1113-actor",
                ConcatFrames(MakeFrame(1003, run57a), MakeFrame(5022, roll57a), MakeFrame(1113, snap57a), MakeFrame(5028, mv57a), MakeFrame(1016, fin57a)),
                dec57a, cat50e);
            if (r57a.TruncatedOrCorrupt != 1 || r57a.ReplaysVerified != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 57a): Unregistered 1113 actor was accepted (corrupt={r57a.TruncatedOrCorrupt}, verified={r57a.ReplaysVerified}).");
                return 1;
            }
            var dec57b = new StubDecoder();
            int run57b = dec57b.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1 } } } } });
            int pl57_1 = dec57b.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2, BackNodeId = -1 } } } } });
            int pl57_2 = dec57b.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3, BackNodeId = -1 } } } } });
            int mv57b = dec57b.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 2, 4 } });
            int fin57b = dec57b.Register(new StubFinish());
            var r57b = ReplayEvaluator.EvaluateBytes("merged-partial-echo",
                ConcatFrames(MakeFrame(1003, run57b), MakeFrame(1040, pl57_1), MakeFrame(1040, pl57_2), MakeFrame(5028, mv57b), MakeFrame(1016, fin57b)),
                dec57b, cat48a);
            if (r57b.ReplaysVerified != 1 || r57b.IllegalMoveEdges != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 57b): Merged partial displacement echo [1,2,4] produced illegal edges ({r57b.IllegalMoveEdges}).");
                return 1;
            }

            // Test 58 (Round 10 #5 & #6):
            //   58a (#5): 1096 sets NotSelect(P)=true at fork F(2) -> 1113 confirms M at F & P.NotSelect=true -> 1040 restores
            //             P.NotSelect=false -> 5028 leaving F (both [2,4] and [4]) MUST see P at 4 as targetable (predict 4, NOT Red 3)!
            //   58b (#6): Directed 0->1, 1->{2,3}: M rolls at 0, same-turn 1113 confirms M at 1 (Back=0), then 5028[1,3] MUST score fork!
            CertificationSummary RunSnapNotSelect58a(int[] moveNodes)
            {
                var d = new StubDecoder();
                var p0 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 4, NotSelect = false } };
                var m0 = new StubUnit { Id = 821, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 } } };
                int run = d.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p0 }, Monsters = new List<StubUnit> { m0 } } });
                int roll = d.Register(new StubThrowDice { PlayerId = 821 });
                int sm = d.Register(new StubSkillMoveEffect
                {
                    PlayerId = 821,
                    EffectData = new Dictionary<int, StubMoveEffectBucket>
                    {
                        [2] = new StubMoveEffectBucket
                        {
                            Effects = new List<StubAttr>
                            {
                                new StubAttr { PlayerId = 821, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, NotSelect = new StubNotSelect { NotSelect = true } } } }
                            }
                        }
                    }
                });
                var pSnap = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 4, NotSelect = true } };
                var mSnap = new StubUnit { Id = 821, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 2, BackNodeId = 1, FrontNodeIds = new[] { 3, 4 } } };
                int snap = d.Register(new StubSnap { PlayerId = 821, Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { pSnap }, Monsters = new List<StubUnit> { mSnap } } });
                int restore = d.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, NotSelect = new StubNotSelect { NotSelect = false } } } });
                int mv = d.Register(new StubMove { PlayerId = 821, NodeIds = moveNodes });
                int fin = d.Register(new StubFinish());
                return ReplayEvaluator.EvaluateBytes("snap-1096-notselect",
                    ConcatFrames(MakeFrame(1003, run), MakeFrame(5022, roll), MakeFrame(1096, sm), MakeFrame(1113, snap), MakeFrame(1040, restore), MakeFrame(5028, mv), MakeFrame(1016, fin)),
                    d, forkCatalog);
            }
            var r58aRep = RunSnapNotSelect58a(new[] { 2, 4 });
            var r58aOmit = RunSnapNotSelect58a(new[] { 4 });
            if (r58aRep.Buckets["MidWalkFork"].DetTotal != 1 || r58aRep.Buckets["MidWalkFork"].DetHits != 1 ||
                r58aOmit.Buckets["MidWalkFork"].DetTotal != 1 || r58aOmit.Buckets["MidWalkFork"].DetHits != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 58a): Stale 1096 NotSelect overwrote post-1113 1040 ({r58aRep.Buckets["MidWalkFork"].DetHits}/{r58aRep.Buckets["MidWalkFork"].DetTotal}, {r58aOmit.Buckets["MidWalkFork"].DetHits}/{r58aOmit.Buckets["MidWalkFork"].DetTotal}).");
                return 1;
            }
            var dec58b = new StubDecoder();
            int run58b = dec58b.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 3 } } }, Monsters = new List<StubUnit> { new StubUnit { Id = 822, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1 } } } } });
            int roll58b = dec58b.Register(new StubThrowDice { PlayerId = 822 });
            int snap58b = dec58b.Register(new StubSnap { PlayerId = 822, Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 3 } } }, Monsters = new List<StubUnit> { new StubUnit { Id = 822, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 1, BackNodeId = 0, FrontNodeIds = new[] { 2, 3 } } } } } });
            int mv58b = dec58b.Register(new StubMove { PlayerId = 822, NodeIds = new[] { 1, 3 } });
            int fin58b = dec58b.Register(new StubFinish());
            var r58b = ReplayEvaluator.EvaluateBytes("snap-stepped-dir2",
                ConcatFrames(MakeFrame(1003, run58b), MakeFrame(5022, roll58b), MakeFrame(1113, snap58b), MakeFrame(5028, mv58b), MakeFrame(1016, fin58b)),
                dec58b, cat50d);
            if (r58b.Buckets["MidWalkFork"].DetTotal != 1 || r58b.Buckets["MidWalkFork"].DetHits != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 58b): Same-turn 1113 confirmation missed stepped=true on directed 2-exit fork ({r58b.Buckets["MidWalkFork"].DetHits}/{r58b.Buckets["MidWalkFork"].DetTotal}).");
                return 1;
            }

            // Test 59 (Round 10 #7 & #15):
            //   59a (#7): 1018 refreshing active monster from fork F(1) to fork G(4) MUST clear F's foughtOnTile immediately!
            //   59b (#15): Local MissingMap enters recovery queue, adopts clean remote verified result, and falls back to local MissingMap when offline!
            var cat59a = BuildTestCatalog(82016,
                "{\"id\":0,\"neighbors\":[1]},{\"id\":1,\"neighbors\":[2,3,0]},{\"id\":2,\"neighbors\":[1]},{\"id\":3,\"neighbors\":[1]}," +
                "{\"id\":4,\"neighbors\":[5,6,7]},{\"id\":5,\"neighbors\":[4]},{\"id\":6,\"neighbors\":[4]},{\"id\":7,\"neighbors\":[4]}");
            var dec59a = new StubDecoder();
            int run59a = dec59a.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1 } }, new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 6 } } }, Monsters = new List<StubUnit> { new StubUnit { Id = 823, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 } } } } } });
            int roll59a = dec59a.Register(new StubThrowDice { PlayerId = 823 });
            int mv1_59a = dec59a.Register(new StubMove { PlayerId = 823, NodeIds = new[] { 0, 1 } });
            int btl59a = dec59a.Register(new StubBattle { Battle = new StubBattleInner { Attacker = new StubBattleUnit { PlayerId = 823 }, Defender = new StubBattleUnit { PlayerId = 1 } } });
            int ref59a = dec59a.Register(new StubMonsterRefresh { Monster = new StubUnit { Id = 823, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 4, BackNodeId = 7, FrontNodeIds = new[] { 5, 6 } } } });
            int mv2_59a = dec59a.Register(new StubMove { PlayerId = 823, NodeIds = new[] { 4, 6 } });
            int fin59a = dec59a.Register(new StubFinish());
            var r59a = ReplayEvaluator.EvaluateBytes("refresh-clears-fought",
                ConcatFrames(MakeFrame(1003, run59a), MakeFrame(5022, roll59a), MakeFrame(5028, mv1_59a), MakeFrame(1007, btl59a), MakeFrame(1018, ref59a), MakeFrame(5028, mv2_59a), MakeFrame(1016, fin59a)),
                dec59a, cat59a);
            if (r59a.Buckets["PostCombatFork"].Total != 0 || r59a.Buckets["PostNormalCombatMidFork"].DetTotal != 1 || r59a.Buckets["PostNormalCombatMidFork"].DetHits != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 59a): 1018 refresh leaked prior fork's foughtOnTile (postCombat={r59a.Buckets["PostCombatFork"].Total}, postNormMid={r59a.Buckets["PostNormalCombatMidFork"].DetHits}/{r59a.Buckets["PostNormalCombatMidFork"].DetTotal}).");
                return 1;
            }
            var localMiss59b = new CertificationSummary { ReplaysAttempted = 1, RequestedReplayId = "1", MissingMap = 1 };
            var remoteOk59b = new CertificationSummary { ReplaysAttempted = 1, RequestedReplayId = "1", ReplaysVerified = 1 };
            var outRecOk = Program.SelectRecoveryOutcome("1", localMiss59b, valid37, remoteOk59b, false, out bool pub59Ok);
            var outRecFail = Program.SelectRecoveryOutcome("1", localMiss59b, null, null, false, out bool pub59Fail);
            if (!Program.ShouldEnterRecoveryPhase(localMiss59b) || !pub59Ok || outRecOk.ReplaysVerified != 1 ||
                pub59Fail || outRecFail.MissingMap != 1 || outRecFail.DownloadFailed != 0)
            {
                Console.Error.WriteLine("SELF-TEST FAILED (Test 59b): Local MissingMap recovery queue / fallback selection failed.");
                return 1;
            }

            // Test 60 (Round 10 #16): Unknown-layout ID mismatch preserves VerifiedReplayId so Pass 2 deduplication
            // records DuplicateReplays=1 and prevents diluting DownloadFailRatio!
            var dec60 = new StubDecoder();
            int run60Miss = dec60.Register(new StubRunning { Room = new StubRoom { MapId = 82016, MapIndex = 99 } });
            int fin60A = dec60.Register(new StubFinish { ReplayId = "1000000060" });
            byte[] missBytesB = ConcatFrames(MakeFrame(1003, run60Miss), MakeFrame(1016, fin60A));
            var sum60A = new CertificationSummary { ReplaysAttempted = 1, RequestedReplayId = "1000000060", VerifiedReplayId = "1000000060", ContentSha256 = "SHA_60_A", ReplaysVerified = 1 };
            var sum60B = ReplayEvaluator.EvaluateBytes("1000000061", missBytesB, dec60, forkCatalog);
            var sum60C = new CertificationSummary { ReplaysAttempted = 1, RequestedReplayId = "1000000062", DownloadFailed = 1 };
            var merged60 = Program.DeduplicateAndMerge(new[] { sum60C, sum60B, sum60A });
            var eval60 = ReportWriter.EvaluateGates(merged60, t);
            if (sum60B.TruncatedOrCorrupt != 1 || sum60B.VerifiedReplayId != "1000000060" ||
                merged60.DuplicateReplays != 1 || eval60.UniqueAttempted != 2 || Math.Abs(eval60.DownloadFailRatio - 0.5) > 1e-9)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 60): Unknown-layout ID mismatch dropped VerifiedReplayId (id={sum60B.VerifiedReplayId}, dup={merged60.DuplicateReplays}, ratio={eval60.DownloadFailRatio}).");
                return 1;
            }

            // Test 61: Dynamic-layout switch (map 82012): empty-cause 1040.Place onto new-layout tile -> non-state 1013 -> 1086
            //          MapIndexChangeS2C, plus dead monster (Hp=0) lingering on old-layout tile in 1113 -> 0 IllegalMoveEdges!
            var cat61 = new BoardCatalog();
            string tmpMap61 = Path.Combine(Path.GetTempPath(), "certifier-st61-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(tmpMap61,
                    "{\"maps\":[{\"id\":82012,\"name\":\"Academy\",\"layouts\":{" +
                    "\"12\":{\"nodes\":[{\"id\":1,\"neighbors\":[2]},{\"id\":2,\"neighbors\":[1]}]}," +
                    "\"13\":{\"nodes\":[{\"id\":46,\"neighbors\":[47]},{\"id\":47,\"neighbors\":[46]}]}" +
                    "}}]}");
                cat61.LoadJsonFile(tmpMap61);
            }
            finally { try { if (File.Exists(tmpMap61)) File.Delete(tmpMap61); } catch { } }
            var dec61 = new StubDecoder();
            int run61 = dec61.Register(new StubRunning
            {
                Room = new StubRoom
                {
                    MapId = 82012, MapIndex = 0, Round = 1,
                    Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1 } } },
                    Monsters = new List<StubUnit> { new StubUnit { Id = 900, Hero = new StubHero { HeroId = 1018, MonsterType = 10, NodeId = 2, Hp = 0 } } }
                }
            });
            int reloc61 = dec61.Register(new StubAttr
            {
                PlayerId = 1,
                EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 46, BackNodeId = -1, FrontNodeIds = new[] { 47 } } } } }
            });
            int uiGap61 = dec61.Register(new object());
            int switch61 = dec61.Register(new StubMapIndexChange { MapId = 82012, NewIndex = 1 });
            int snap61 = dec61.Register(new StubSnap
            {
                PlayerId = 1,
                Room = new StubRoom
                {
                    MapId = 82012, MapIndex = 1, Round = 2,
                    Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 46 } } },
                    Monsters = new List<StubUnit> { new StubUnit { Id = 900, Hero = new StubHero { HeroId = 1018, MonsterType = 10, NodeId = 2, Hp = 0 } } }
                }
            });
            int mv61 = dec61.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 46, 47 } });
            int fin61 = dec61.Register(new StubFinish());
            var r61 = ReplayEvaluator.EvaluateBytes("map-82012-switch",
                ConcatFrames(MakeFrame(1003, run61), MakeFrame(1040, reloc61), MakeFrame(1013, uiGap61), MakeFrame(1086, switch61), MakeFrame(1113, snap61), MakeFrame(5028, mv61), MakeFrame(1016, fin61)),
                dec61, cat61);
            if (r61.ReplaysVerified != 1 || r61.IllegalMoveEdges != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 61): 82012 cmd=1086 layout switch / dead monster snapshot produced illegal={r61.IllegalMoveEdges}, verified={r61.ReplaysVerified}.");
                return 1;
            }

            // Test 62: 1047 Hero.BossTargetId end-to-end:
            //   - Unmarked ForkStart obeys Red arrow (3), then at MidWalkFork (5) U-turns back (3) toward dead locked BossTargetId=P1@0.
            //   - Fighting unmarked P2 does NOT clear BossTargetId; fighting BossTargetId P1 DOES clear it for rest of turn.
            var cat62 = BuildTestCatalog(82015,
                "{\"id\":0,\"neighbors\":[1]},{\"id\":1,\"neighbors\":[2,0]},{\"id\":2,\"neighbors\":[3,4,1]}," +
                "{\"id\":3,\"neighbors\":[5,2]},{\"id\":4,\"neighbors\":[2]},{\"id\":5,\"neighbors\":[6,7,3]}," +
                "{\"id\":6,\"neighbors\":[5]},{\"id\":7,\"neighbors\":[5]}");
            var dec62 = new StubDecoder();
            int run62 = dec62.Register(new StubRunning
            {
                Room = new StubRoom
                {
                    MapId = 82015, MapIndex = 0, Round = 1,
                    Players = new List<StubUnit>
                    {
                        new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, Hp = 0 } },
                        new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 3, Hp = 10 } },
                        new StubUnit { Id = 3, Slot = 2, Hero = new StubHero { HeroId = 103, NodeId = 6, Hp = 10 } }
                    },
                    Monsters = new List<StubUnit>
                    {
                        new StubUnit { Id = 910, Hero = new StubHero { HeroId = 1047, MonsterType = 12, NodeId = 1, BackNodeId = 0, FrontNodeIds = new[] { 2 }, BossTargetId = 1 } }
                    }
                }
            });
            int roll62_0 = dec62.Register(new StubThrowDice { PlayerId = 910 });
            int mv62_0 = dec62.Register(new StubMove { PlayerId = 910, NodeIds = new[] { 1, 2 } }); // Walks onto fork 2 and stops
            int roll62 = dec62.Register(new StubThrowDice { PlayerId = 910 });
            int mv62a = dec62.Register(new StubMove { PlayerId = 910, NodeIds = new[] { 2, 3 } }); // ForkStart(2) -> Red(3) (not U-turn!)
            int btl62Unmarked = dec62.Register(new StubBattle { Battle = new StubBattleInner { Attacker = new StubBattleUnit { PlayerId = 910 }, Defender = new StubBattleUnit { PlayerId = 2 } } });
            int mv62b = dec62.Register(new StubMove { PlayerId = 910, NodeIds = new[] { 3, 5, 3 } }); // PostNormalCombatMidFork(5) -> U-turn to 3 toward dead BossTargetId P1@0!
            int fin62 = dec62.Register(new StubFinish());
            var r62 = ReplayEvaluator.EvaluateBytes("boss-target-1047",
                ConcatFrames(MakeFrame(1003, run62), MakeFrame(5022, roll62_0), MakeFrame(5028, mv62_0),
                    MakeFrame(5022, roll62), MakeFrame(5028, mv62a), MakeFrame(1007, btl62Unmarked), MakeFrame(5028, mv62b), MakeFrame(1016, fin62)),
                dec62, cat62);
            if (r62.ReplaysVerified != 1 || r62.IllegalMoveEdges != 0 ||
                r62.Buckets["ForkStart"].DetHits != 1 || r62.Buckets["ForkStart"].DetTotal != 1 ||
                r62.Buckets["PostNormalCombatMidFork"].DetHits != 1 || r62.Buckets["PostNormalCombatMidFork"].DetTotal != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 62): 1047 BossTargetId flow failed (fs={r62.Buckets["ForkStart"].DetHits}/{r62.Buckets["ForkStart"].DetTotal}, pnm={r62.Buckets["PostNormalCombatMidFork"].DetHits}/{r62.Buckets["PostNormalCombatMidFork"].DetTotal}).");
                return 1;
            }

            // Test 63: Official-server ForceDir=true post-teleport stale BackNodeId player quirk (1792249843201555 F3112):
            //   - Player walks 31 -> 30 (BackNodeId=31), event 1040.Place teleports 30 -> 8 (BackNodeId=-1),
            //     1113 snapshot preserves pre-teleport back=31, next turn ThrowDice(ForceDir=true) + Move [31] -> 0 IllegalMoveEdges.
            //   - Arbitrary non-matching destination (e.g. [32]) OR ForceDir=false MUST still fail with IllegalMoveEdges == 1!
            var cat63 = BuildTestCatalog(82017,
                "{\"id\":7,\"neighbors\":[8]},{\"id\":8,\"neighbors\":[7,9]},{\"id\":9,\"neighbors\":[8]}," +
                "{\"id\":30,\"neighbors\":[31]},{\"id\":31,\"neighbors\":[30,32]},{\"id\":32,\"neighbors\":[31]}");
            var dec63 = new StubDecoder();
            int run63 = dec63.Register(new StubRunning
            {
                Room = new StubRoom
                {
                    MapId = 82017, MapIndex = 0, Round = 8,
                    Players = new List<StubUnit> { new StubUnit { Id = 1377835, Slot = 2, Hero = new StubHero { HeroId = 119, NodeId = 31, BackNodeId = 32, Hp = 10 } } }
                }
            });
            int roll63_a = dec63.Register(new StubThrowDice { PlayerId = 1377835 });
            int mv63_a = dec63.Register(new StubMove { PlayerId = 1377835, NodeIds = new[] { 30 } });
            int place63 = dec63.Register(new StubAttr
            {
                PlayerId = 1377835, Cause = new StubCause { Id = 30013 },
                EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1377835, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 8, BackNodeId = -1, FrontNodeIds = new[] { 9 } } } } }
            });
            int snap63 = dec63.Register(new StubSnap
            {
                PlayerId = 1377835,
                Room = new StubRoom
                {
                    MapId = 82017, MapIndex = 0, Round = 9,
                    Players = new List<StubUnit> { new StubUnit { Id = 1377835, Slot = 2, Hero = new StubHero { HeroId = 119, NodeId = 8, BackNodeId = -1, FrontNodeIds = new[] { 9 }, Hp = 10 } } }
                }
            });
            int roll63_force = dec63.Register(new StubThrowDice { PlayerId = 1377835, ForceDir = true });
            int roll63_normal = dec63.Register(new StubThrowDice { PlayerId = 1377835, ForceDir = false });
            int mv63_quirk = dec63.Register(new StubMove { PlayerId = 1377835, NodeIds = new[] { 31 } });
            int mv63_follow = dec63.Register(new StubMove { PlayerId = 1377835, NodeIds = new[] { 32 } });
            int mv63_bogus = dec63.Register(new StubMove { PlayerId = 1377835, NodeIds = new[] { 32 } });
            int fin63 = dec63.Register(new StubFinish());
            var r63Ok = ReplayEvaluator.EvaluateBytes("forcedir-quirk-ok",
                ConcatFrames(MakeFrame(1003, run63), MakeFrame(5022, roll63_a), MakeFrame(5028, mv63_a),
                    MakeFrame(1040, place63), MakeFrame(1113, snap63), MakeFrame(5022, roll63_force),
                    MakeFrame(5028, mv63_quirk), MakeFrame(5028, mv63_follow), MakeFrame(1016, fin63)),
                dec63, cat63);
            var r63WrongTile = ReplayEvaluator.EvaluateBytes("forcedir-quirk-wrong-tile",
                ConcatFrames(MakeFrame(1003, run63), MakeFrame(5022, roll63_a), MakeFrame(5028, mv63_a),
                    MakeFrame(1040, place63), MakeFrame(1113, snap63), MakeFrame(5022, roll63_force),
                    MakeFrame(5028, mv63_bogus), MakeFrame(1016, fin63)),
                dec63, cat63);
            var r63NoForce = ReplayEvaluator.EvaluateBytes("forcedir-quirk-no-force",
                ConcatFrames(MakeFrame(1003, run63), MakeFrame(5022, roll63_a), MakeFrame(5028, mv63_a),
                    MakeFrame(1040, place63), MakeFrame(1113, snap63), MakeFrame(5022, roll63_normal),
                    MakeFrame(5028, mv63_quirk), MakeFrame(1016, fin63)),
                dec63, cat63);
            if (r63Ok.ReplaysVerified != 1 || r63Ok.IllegalMoveEdges != 0 ||
                r63WrongTile.IllegalMoveEdges != 1 || r63NoForce.IllegalMoveEdges != 1 ||
                r63WrongTile.IllegalMoveEdgeSamples.Count != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 63): ForceDir stale-back quirk failed (ok={r63Ok.IllegalMoveEdges}, wrongTile={r63WrongTile.IllegalMoveEdges}, noForce={r63NoForce.IllegalMoveEdges}).");
                return 1;
            }

            // Test 64 (R7-C1): Legacy empty-ReplayId replays varying only in ignored frames or post-finish trailer
            // MUST collapse via CanonicalStreamSha256 + LegacyMatchIdentity (99 duplicates, 1 unique!).
            var dec64 = new StubDecoder();
            int run64 = dec64.Register(new StubRunning { Room = new StubRoom { Id = 9001, StartTime = 1700000100, MapId = 82016, MapIndex = 0, Round = 1 } });
            int fin64 = dec64.Register(new StubFinish { RoomId = 9001, FinishTime = 1700000500, ReplayId = "" });
            var summaries64 = new List<CertificationSummary>();
            for (int i = 0; i < 100; i++)
            {
                int trailer = dec64.Register(new StubAttr { PlayerId = i + 1 });
                byte[] bytes64 = i == 0
                    ? ConcatFrames(MakeFrame(1003, run64), MakeFrame(1016, fin64))
                    : ConcatFrames(MakeFrame(1003, run64), MakeFrame(1013, trailer), MakeFrame(1016, fin64), MakeFrame(1040, trailer));
                summaries64.Add(ReplayEvaluator.EvaluateBytes((1000010000 + i).ToString(), bytes64, dec64, cat48b));
            }
            var merged64 = Program.DeduplicateAndMerge(summaries64);
            if (merged64.DuplicateReplays != 99 || merged64.ReplaysVerified != 1 ||
                string.IsNullOrEmpty(summaries64[0].CanonicalStreamSha256) ||
                summaries64[0].CanonicalStreamSha256 != summaries64[1].CanonicalStreamSha256 ||
                summaries64[0].LegacyMatchIdentity != "legacy:m82016:r9001:st1700000100:ft1700000500")
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 64): R7-C1 legacy/trailer dedup failed (dup={merged64.DuplicateReplays}, ver={merged64.ReplaysVerified}, id={summaries64[0].LegacyMatchIdentity}).");
                return 1;
            }

            // Test 65 (R7-C2): 1026 ActionStart sets curTurnActor + same-round 1113(PlayerId=0) preserves active actor;
            // unresolved actor on eligible monster fork MUST increment UnresolvedActorForks and fail GATE 0!
            var dec65 = new StubDecoder();
            var m65 = new StubUnit { Id = 850, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 } } };
            var p65 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 3, Hp = 10 } };
            int run65 = dec65.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p65 }, Monsters = new List<StubUnit> { m65 } } });
            int act65 = dec65.Register(new StubActionStart { PlayerId = 850 });
            int snap65Zero = dec65.Register(new StubSnap { PlayerId = 0, Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p65 }, Monsters = new List<StubUnit> { m65 } } });
            int mv65 = dec65.Register(new StubMove { PlayerId = 850, NodeIds = new[] { 0, 1, 3 } });
            int fin65 = dec65.Register(new StubFinish());
            var r65Ok = ReplayEvaluator.EvaluateBytes("act1026-ok",
                ConcatFrames(MakeFrame(1003, run65), MakeFrame(1026, act65), MakeFrame(1113, snap65Zero), MakeFrame(5028, mv65), MakeFrame(1016, fin65)),
                dec65, cat49a);
            var r65Unresolved = ReplayEvaluator.EvaluateBytes("act1026-missing",
                ConcatFrames(MakeFrame(1003, run65), MakeFrame(5028, mv65), MakeFrame(1016, fin65)),
                dec65, cat49a);
            var gate65Unresolved = ReportWriter.EvaluateGates(r65Unresolved, t);
            if (r65Ok.UnresolvedActorForks != 0 || r65Ok.Buckets["MidWalkFork"].DetHits != 1 ||
                r65Unresolved.UnresolvedActorForks != 1 || gate65Unresolved.CoverageGate != GateStatus.Fail)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 65): R7-C2 1026/unresolved actor fork failed (okUnres={r65Ok.UnresolvedActorForks}, okHits={r65Ok.Buckets["MidWalkFork"].DetHits}, badUnres={r65Unresolved.UnresolvedActorForks}, gate={gate65Unresolved.CoverageGate}).");
                return 1;
            }

            // Test 66 (R7-C3): BoardCatalog MUST reject duplicate node IDs and dangling neighbor references!
            bool dupRejected66 = false, dangleRejected66 = false;
            try { BuildTestCatalog(82016, "{\"id\":1,\"neighbors\":[2]},{\"id\":1,\"neighbors\":[2]},{\"id\":2,\"neighbors\":[1]}"); }
            catch (InvalidDataException) { dupRejected66 = true; }
            try { BuildTestCatalog(82016, "{\"id\":1,\"neighbors\":[2,999]},{\"id\":2,\"neighbors\":[1]}"); }
            catch (InvalidDataException) { dangleRejected66 = true; }
            if (!dupRejected66 || !dangleRejected66)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 66): R7-C3 BoardCatalog validation missed dup={dupRejected66}, dangle={dangleRejected66}.");
                return 1;
            }

            // Test 67 (R7-H1 + R7-H3 + R7-H4 + R7-H8):
            //   67a (R7-H1): RealHp=0, RealChangeHp=-2 on HP 3 -> HP 1 (alive via LiveHpFormula), nested Hp.PlayerId=2 kills P2, Disappear marks P2 absent!
            //   67b (R7-H3 + R7-H4): Explicit key 0 buff op=3 latches WardenRevealed and survives same-incarnation 1113!
            //   67c (R7-H8): MapId=0 at cmd=1003 -> TruncatedOrCorrupt (NOT SkippedNonPve)!
            var dec67 = new StubDecoder();
            var p1_67 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, Hp = 3, MaxHp = 10 } };
            var p2_67 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 3, Hp = 10, MaxHp = 10 } };
            var m67 = new StubUnit { Id = 860, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 } } };
            int run67 = dec67.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_67, p2_67 }, Monsters = new List<StubUnit> { m67 } } });
            int hpDelta67 = dec67.Register(new StubAttr
            {
                PlayerId = 1,
                EffectDatas = new List<StubEffect>
                {
                    // P1 takes -2 with RealHp=0 -> LiveHpFormula clamps to 1 (still alive at tile 2!)
                    new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, RealHp = 0, RealChangeHp = -2, MaxHp = 10 } },
                    // Nested Hp.PlayerId=2 kills P2 even though outer PlayerId=1!
                    new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 2, RealHp = 0, RealChangeHp = -10, MaxHp = 10 } },
                    // Disappear marks P2 confirmed absent
                    new StubEffect { PlayerId = 2, Disappear = new object() }
                }
            });
            int roll67 = dec67.Register(new StubThrowDice { PlayerId = 860 });
            // Since P1 is alive at 2 (HP=1) and P2 is dead/absent at 3, monster walks 0->1->2 (deterministic hit!)
            int mv67 = dec67.Register(new StubMove { PlayerId = 860, NodeIds = new[] { 0, 1, 2 } });
            int fin67 = dec67.Register(new StubFinish());
            var r67a = ReplayEvaluator.EvaluateBytes("r7-h1-hp",
                ConcatFrames(MakeFrame(1003, run67), MakeFrame(1040, hpDelta67), MakeFrame(5022, roll67), MakeFrame(5028, mv67), MakeFrame(1016, fin67)),
                dec67, cat49a);
            if (r67a.ReplaysVerified != 1 || r67a.Buckets["MidWalkFork"].DetHits != 1 || r67a.Buckets["MidWalkFork"].DetTotal != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 67a): R7-H1 LiveHpFormula / nested Hp.PlayerId failed (hits={r67a.Buckets["MidWalkFork"].DetHits}/{r67a.Buckets["MidWalkFork"].DetTotal}).");
                return 1;
            }
            // 67b: R7-H3 + R7-H4 — Warden 1067 starts with key=0 buff 10671301 progress=0 (requiresCrimeTarget=true);
            //   op=3 progress=1 on key=0 reveals Warden (R7-H3) -> same-incarnation 1113 omitting 10671301 preserves WardenRevealed (R7-H4)
            //   -> Warden chases crime-0 P1@3 deterministically! Without op=3, Warden stays in crime-only mode (ProbTotal=1, DetTotal=0)!
            var p1_67b = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 3, Hp = 10, CrimeNum = 0 } };
            var w67bInit = new StubUnit { Id = 861, Hero = new StubHero { HeroId = 1067, MonsterType = 12, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Buffs = new Dictionary<int, object> { [0] = new StubBuffInfo { UniqueId = 0, BuffId = 10671301, Progress = 0 } } } };
            var w67bSnap = new StubUnit { Id = 861, Hero = new StubHero { HeroId = 1067, MonsterType = 12, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 } } };
            int run67b = dec67.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_67b }, Monsters = new List<StubUnit> { w67bInit } } });
            int op3_67b = dec67.Register(new StubAttr
            {
                PlayerId = 861,
                EffectDatas = new List<StubEffect>
                {
                    new StubEffect { PlayerId = 861, Buff = new StubBuffOp { Op = 3, Buffs = new Dictionary<long, object> { [0L] = new StubBuffInfo { UniqueId = 0, BuffId = 10671301, Progress = 1 } } } }
                }
            });
            int snap67b = dec67.Register(new StubSnap { PlayerId = 861, Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_67b }, Monsters = new List<StubUnit> { w67bSnap } } });
            int roll67b = dec67.Register(new StubThrowDice { PlayerId = 861 });
            int mv67b = dec67.Register(new StubMove { PlayerId = 861, NodeIds = new[] { 0, 1, 3 } });
            var r67b = ReplayEvaluator.EvaluateBytes("r7-h3-h4-warden",
                ConcatFrames(MakeFrame(1003, run67b), MakeFrame(1040, op3_67b), MakeFrame(1113, snap67b), MakeFrame(5022, roll67b), MakeFrame(5028, mv67b), MakeFrame(1016, fin67)),
                dec67, cat49a);
            var r67bUnrevealed = ReplayEvaluator.EvaluateBytes("r7-h3-h4-warden-unrev",
                ConcatFrames(MakeFrame(1003, run67b), MakeFrame(1113, snap67b), MakeFrame(5022, roll67b), MakeFrame(5028, mv67b), MakeFrame(1016, fin67)),
                dec67, cat49a);
            if (r67b.ReplaysVerified != 1 || r67b.Buckets["MidWalkFork"].DetHits != 1 || r67b.Buckets["MidWalkFork"].DetTotal != 1 ||
                r67bUnrevealed.Buckets["MidWalkFork"].DetTotal != 0 || r67bUnrevealed.Buckets["MidWalkFork"].ProbTotal != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 67b): R7-H3/H4 key=0 op=3 or WardenRevealed across 1113 failed (rev={r67b.Buckets["MidWalkFork"].DetHits}/{r67b.Buckets["MidWalkFork"].DetTotal}, unrevDet={r67bUnrevealed.Buckets["MidWalkFork"].DetTotal}, unrevProb={r67bUnrevealed.Buckets["MidWalkFork"].ProbTotal}).");
                return 1;
            }
            // 67c: R7-H8 — MapId=0 -> TruncatedOrCorrupt == 1, SkippedNonPve == 0!
            int run67c = dec67.Register(new StubRunning { Room = new StubRoom { MapId = 0 } });
            var r67c = ReplayEvaluator.EvaluateBytes("r7-h8-map0", ConcatFrames(MakeFrame(1003, run67c), MakeFrame(1016, fin67)), dec67, cat49a);
            if (r67c.TruncatedOrCorrupt != 1 || r67c.SkippedNonPve != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 67c): R7-H8 MapId=0 misclassified (corrupt={r67c.TruncatedOrCorrupt}, nonPve={r67c.SkippedNonPve}).");
                return 1;
            }

            // Test 68 (R7-H2 + R8-H3 + R7-L1 + R7-M9):
            //   68a (R8-H3): Put P1@2 (Slot=0, otherwise-winning target!) and P2@3 (Slot=1).
            //                Mover 1 installs 1096 killing P1@2 on unvisited tile 99; Mover 2 sends EMPTY-BUCKET 1096 {88: []}.
            //                Also send negative-key 1096 {-1: kill P2} -> MUST be discarded!
            //                Monster walks BEFORE any 5022 (via 1026) and MUST chase P2@3 (DetHits=1)!
            //                Also verify Move(End=true) independently flushes Mover 1's unvisited 1096!
            //   68b (R7-L1): Calibration |z| > MaxAbsZ with EvaluatedBins < MinCalibratedBins MUST report Fail!
            //   68c (R7-M9): CacheWriteFailedReplays > 0 MUST fail CoverageGate!
            var dec68 = new StubDecoder();
            var p1_68 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, Hp = 10 } };
            var p2_68 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 3, Hp = 10 } };
            var m68 = new StubUnit { Id = 870, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 } } };
            int run68 = dec68.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_68, p2_68 }, Monsters = new List<StubUnit> { m68 } } });
            int sm68a = dec68.Register(new StubSkillMoveEffect
            {
                PlayerId = 1,
                EffectData = new Dictionary<int, StubMoveEffectBucket>
                {
                    [99] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, RealHp = 0, RealChangeHp = -10, MaxHp = 10 } } } } } }
                }
            });
            int sm68EmptyBucket = dec68.Register(new StubSkillMoveEffect { PlayerId = 2, EffectData = new Dictionary<int, StubMoveEffectBucket> { [88] = new StubMoveEffectBucket() } });
            int sm68NegKey = dec68.Register(new StubSkillMoveEffect
            {
                PlayerId = 2,
                EffectData = new Dictionary<int, StubMoveEffectBucket>
                {
                    [-1] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 2, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, RealHp = 0, RealChangeHp = -10, MaxHp = 10 } } } } } }
                }
            });
            int act68 = dec68.Register(new StubActionStart { PlayerId = 870 });
            int mv68ToP2 = dec68.Register(new StubMove { PlayerId = 870, NodeIds = new[] { 0, 1, 3 }, End = true });
            int mv68P1End = dec68.Register(new StubMove { PlayerId = 1, NodeIds = Array.Empty<int>(), End = true });
            int fin68 = dec68.Register(new StubFinish());
            var r68a = ReplayEvaluator.EvaluateBytes("r8-h3-empty-bucket-flush",
                ConcatFrames(MakeFrame(1003, run68), MakeFrame(1096, sm68a), MakeFrame(1096, sm68EmptyBucket), MakeFrame(1096, sm68NegKey), MakeFrame(1026, act68), MakeFrame(5028, mv68ToP2), MakeFrame(1016, fin68)),
                dec68, cat49a);
            var r68End = ReplayEvaluator.EvaluateBytes("r8-h3-move-end-flush",
                ConcatFrames(MakeFrame(1003, run68), MakeFrame(1096, sm68a), MakeFrame(5028, mv68P1End), MakeFrame(1026, act68), MakeFrame(5028, mv68ToP2), MakeFrame(1016, fin68)),
                dec68, cat49a);
            if (r68a.ReplaysVerified != 1 || r68a.Buckets["MidWalkFork"].DetHits != 1 || r68a.Buckets["MidWalkFork"].DetTotal != 1 ||
                r68End.ReplaysVerified != 1 || r68End.Buckets["MidWalkFork"].DetHits != 1 || r68End.Buckets["MidWalkFork"].DetTotal != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 68a): R8-H3 empty-bucket/neg-key/Move.End 1096 flush failed (empty={r68a.Buckets["MidWalkFork"].DetHits}/{r68a.Buckets["MidWalkFork"].DetTotal}, end={r68End.Buckets["MidWalkFork"].DetHits}/{r68End.Buckets["MidWalkFork"].DetTotal}).");
                return 1;
            }
            var sum68b = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
            PopulatePassingBaseline(sum68b);
            sum68b.ProbBins["50%"] = new ProbBin { Opp = 30, SumPred = 15.0, Chosen = 30 }; // 1 bin, |z| >> 3
            var t68b = new GateThresholds { MinCalibratedBins = 2 };
            var eval68b = ReportWriter.EvaluateGates(sum68b, t68b);
            if (eval68b.CalibrationGate != GateStatus.Fail)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 68b): R7-L1 |z|>3 masked by MinCalibratedBins={t68b.MinCalibratedBins} (got {eval68b.CalibrationGate}).");
                return 1;
            }
            var sum68c = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10, CacheWriteFailedReplays = 1 };
            PopulatePassingBaseline(sum68c);
            sum68c.ProbBins["50%"] = new ProbBin { Opp = 40, SumPred = 20.0, Chosen = 20 };
            var eval68c = ReportWriter.EvaluateGates(sum68c, t);
            if (eval68c.CoverageGate != GateStatus.Fail || eval68c.Passed)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 68c): R7-M9 CacheWriteFailedReplays did not fail CoverageGate ({eval68c.CoverageGate}).");
                return 1;
            }

            // Test 69 (R8-C1): Nonzero stale actor across 1015/1117 round change MUST record UnresolvedActorForks
            // and fail GATE 0 even when merged with other passing decisions!
            var dec69 = new StubDecoder();
            int run69 = dec69.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_68 }, Monsters = new List<StubUnit> { m68 } } });
            int act69P1 = dec69.Register(new StubActionStart { PlayerId = 1 });
            int rnd69 = dec69.Register(new StubRoundNotify { Round = 2 });
            int mv69Stale = dec69.Register(new StubMove { PlayerId = 870, NodeIds = new[] { 0, 1, 2 } });
            int fin69 = dec69.Register(new StubFinish());
            var r69 = ReplayEvaluator.EvaluateBytes("r8-c1-stale-nonzero",
                ConcatFrames(MakeFrame(1003, run69), MakeFrame(1026, act69P1), MakeFrame(1015, rnd69), MakeFrame(5028, mv69Stale), MakeFrame(1016, fin69)),
                dec69, cat49a);
            var merged69 = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
            PopulatePassingBaseline(merged69);
            merged69.ProbBins["50%"] = new ProbBin { Opp = 40, SumPred = 20.0, Chosen = 20 };
            merged69.MergeFrom(r69);
            var gate69 = ReportWriter.EvaluateGates(merged69, t);
            if (r69.UnresolvedActorForks != 1 || gate69.CoverageGate != GateStatus.Fail || gate69.Passed)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 69): R8-C1 nonzero stale actor across 1015 missed (unres={r69.UnresolvedActorForks}, gate={gate69.CoverageGate}).");
                return 1;
            }

            // Test 70 (R8-H1 + R8-H2): 1026(boss 1018) -> marked 1007 combat -> first owned 5022 (coalesced: preserves clear!)
            //   -> then positive authoritative 1113.BossTargetId overrides clear -> boss chases authoritative target!
            //   Also a second 5022 (extra turn) DOES reset turn state!
            var dec70 = new StubDecoder();
            var p1_70 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, Hp = 10, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 1, BuffId = 2101001, Progress = 1 } } } };
            var p2_70 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 3, Hp = 10 } };
            var b70 = new StubUnit { Id = 880, Hero = new StubHero { HeroId = 1018, MonsterType = 10, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, BossTargetId = 1 } };
            int run70 = dec70.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_70, p2_70 }, Monsters = new List<StubUnit> { b70 } } });
            int act70 = dec70.Register(new StubActionStart { PlayerId = 880 });
            int btl70 = dec70.Register(new StubBattle { Battle = new StubBattleInner { BattleId = 7001, Attacker = new StubBattleUnit { PlayerId = 880 }, Defender = new StubBattleUnit { PlayerId = 1 } } });
            int roll70First = dec70.Register(new StubThrowDice { PlayerId = 880 });
            // After fighting marked P1 before first 5022, coalesced 5022 MUST preserve BossTargetClearedThisTurn!
            // With P1 now unmarked and farther (or equal) vs P2@3: put P1@2 (now dead) & P2@3 -> boss walks 0->1->3;
            // better: send positive 1113.BossTargetId = 1 (dead P1@2) -> overrides clear and chases dead P1@2 deterministically!
            var p1_70Dead = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, Hp = 0 } };
            var b70Auth = new StubUnit { Id = 880, Hero = new StubHero { HeroId = 1018, MonsterType = 10, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, BossTargetId = 1 } };
            int snap70Auth = dec70.Register(new StubSnap { PlayerId = 880, Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_70Dead, p2_70 }, Monsters = new List<StubUnit> { b70Auth } } });
            int mv70ToP1 = dec70.Register(new StubMove { PlayerId = 880, NodeIds = new[] { 0, 1, 2 } });
            int mv70ToP2 = dec70.Register(new StubMove { PlayerId = 880, NodeIds = new[] { 0, 1, 3 } });
            int killP1_70 = dec70.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, RealHp = 0, RealChangeHp = -10, MaxHp = 10 } } } });
            int fin70 = dec70.Register(new StubFinish());
            // Branch A: 1026 -> marked battle -> kill P1 -> coalesced 5022 -> boss lock stays CLEARED so boss chases living P2@3!
            var r70Coalesced = ReplayEvaluator.EvaluateBytes("r8-h1-coalesce",
                ConcatFrames(MakeFrame(1003, run70), MakeFrame(1026, act70), MakeFrame(1007, btl70), MakeFrame(1040, killP1_70), MakeFrame(5022, roll70First), MakeFrame(5028, mv70ToP2), MakeFrame(1016, fin70)),
                dec70, cat49a);
            // Branch B: Same + positive 1113.BossTargetId=1 AFTER coalesced 5022 -> authoritative positive 1113 overrides clear -> chases dead P1@2!
            var r70AuthSnap = ReplayEvaluator.EvaluateBytes("r8-h2-auth-snap",
                ConcatFrames(MakeFrame(1003, run70), MakeFrame(1026, act70), MakeFrame(1007, btl70), MakeFrame(5022, roll70First), MakeFrame(1113, snap70Auth), MakeFrame(5028, mv70ToP1), MakeFrame(1016, fin70)),
                dec70, cat49a);
            if (r70Coalesced.ReplaysVerified != 1 || r70AuthSnap.ReplaysVerified != 1 ||
                r70Coalesced.Buckets["PostNormalCombatMidFork"].DetHits != 1 || r70AuthSnap.Buckets["PostNormalCombatMidFork"].DetHits != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 70): R8-H1/H2 coalesced 5022 or authoritative 1113 BossTargetId failed (coal={r70Coalesced.Buckets["PostNormalCombatMidFork"].DetHits}, auth={r70AuthSnap.Buckets["PostNormalCombatMidFork"].DetHits}).");
                return 1;
            }

            // Test 71 (R8-H4): 1018 replacement incarnation MUST retire old incarnation's pending 1096 effects!
            var dec71 = new StubDecoder();
            var m71Old = new StubUnit { Id = 885, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 } } };
            var m71New = new StubUnit { Id = 885, Hero = new StubHero { HeroId = 1003, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 } } };
            int run71 = dec71.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_68 }, Monsters = new List<StubUnit> { m71Old } } });
            int sm71Old = dec71.Register(new StubSkillMoveEffect
            {
                PlayerId = 885,
                EffectData = new Dictionary<int, StubMoveEffectBucket>
                {
                    [99] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, RealHp = 0, RealChangeHp = -10, MaxHp = 10 } } } } } }
                }
            });
            int ref71 = dec71.Register(new StubMonsterRefresh { Monster = m71New });
            int mv71End = dec71.Register(new StubMove { PlayerId = 885, NodeIds = Array.Empty<int>(), End = true });
            int roll71 = dec71.Register(new StubThrowDice { PlayerId = 885 });
            int mv71Walk = dec71.Register(new StubMove { PlayerId = 885, NodeIds = new[] { 0, 1, 2 } });
            int fin71 = dec71.Register(new StubFinish());
            var r71 = ReplayEvaluator.EvaluateBytes("r8-h4-incarnation",
                ConcatFrames(MakeFrame(1003, run71), MakeFrame(1096, sm71Old), MakeFrame(1018, ref71), MakeFrame(5028, mv71End), MakeFrame(5022, roll71), MakeFrame(5028, mv71Walk), MakeFrame(1016, fin71)),
                dec71, cat49a);
            if (r71.ReplaysVerified != 1 || r71.Buckets["MidWalkFork"].DetHits != 1 || r71.Buckets["MidWalkFork"].DetTotal != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 71): R8-H4 old incarnation 1096 leaked onto replacement Move.End (ver={r71.ReplaysVerified}, hits={r71.Buckets["MidWalkFork"].DetHits}/{r71.Buckets["MidWalkFork"].DetTotal}).");
                return 1;
            }

            // Test 72 (R8-H5 + R8-H6):
            //   72a (R8-H5): Disappear(P1) followed by positive HP update on P1 MUST keep P1 absent -> monster chases P2@3!
            //   72b (R8-H6): Max-HP-only update (RealHp=0, RealChangeHp=0, MaxHp=8, CurrHp=0) on living P1(Hp=5) MUST keep P1 alive -> monster chases P1@2!
            var dec72 = new StubDecoder();
            var p1_72 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, Hp = 5, MaxHp = 5 } };
            var p2_72 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 3, Hp = 10, MaxHp = 10 } };
            int run72 = dec72.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_72, p2_72 }, Monsters = new List<StubUnit> { m68 } } });
            int run72Single = dec72.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_72 }, Monsters = new List<StubUnit> { m68 } } });
            int disAndHeal72 = dec72.Register(new StubAttr
            {
                PlayerId = 1,
                EffectDatas = new List<StubEffect>
                {
                    new StubEffect { PlayerId = 1, Disappear = new object() },
                    new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, RealHp = 5, RealChangeHp = 5, MaxHp = 10 } }
                }
            });
            int maxHpOnly72 = dec72.Register(new StubAttr
            {
                PlayerId = 1,
                EffectDatas = new List<StubEffect>
                {
                    new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, RealHp = 0, RealChangeHp = 0, CurrHp = 0, MaxHp = 8 } }
                }
            });
            int roll72 = dec72.Register(new StubThrowDice { PlayerId = 870 });
            int mv72ToP1 = dec72.Register(new StubMove { PlayerId = 870, NodeIds = new[] { 0, 1, 2 } });
            int mv72ToP2 = dec72.Register(new StubMove { PlayerId = 870, NodeIds = new[] { 0, 1, 3 } });
            int fin72 = dec72.Register(new StubFinish());
            var r72a = ReplayEvaluator.EvaluateBytes("r8-h5-absent-hp",
                ConcatFrames(MakeFrame(1003, run72), MakeFrame(1040, disAndHeal72), MakeFrame(5022, roll72), MakeFrame(5028, mv72ToP2), MakeFrame(1016, fin72)),
                dec72, cat49a);
            var r72b = ReplayEvaluator.EvaluateBytes("r8-h6-maxhp-only",
                ConcatFrames(MakeFrame(1003, run72Single), MakeFrame(1040, maxHpOnly72), MakeFrame(5022, roll72), MakeFrame(5028, mv72ToP1), MakeFrame(1016, fin72)),
                dec72, cat49a);
            if (r72a.ReplaysVerified != 1 || r72b.ReplaysVerified != 1 || r72a.Buckets["MidWalkFork"].DetHits != 1 || r72b.Buckets["MidWalkFork"].DetHits != 1)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 72): R8-H5/H6 failed (absent={r72a.Buckets["MidWalkFork"].DetHits}, maxHpOnly={r72b.Buckets["MidWalkFork"].DetHits}).");
                return 1;
            }

            // Test 73 (R8-M1 + R8-M2):
            //   73a (R8-M1): Repeated 1007 phase with same BattleId after opponent gains mark MUST NOT falsely clear BossTargetId!
            //   73b (R8-M2): 5214 with NodeId=-1 MUST NOT overwrite monster facing!
            var dec73 = new StubDecoder();
            var p1_73Unmarked = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, Hp = 0 } };
            var b73 = new StubUnit { Id = 890, Hero = new StubHero { HeroId = 1018, MonsterType = 10, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, BossTargetId = 1 } };
            int run73 = dec73.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_73Unmarked, p2_72 }, Monsters = new List<StubUnit> { b73 } } });
            int roll73 = dec73.Register(new StubThrowDice { PlayerId = 890 });
            int btl73Phase1 = dec73.Register(new StubBattle { Battle = new StubBattleInner { BattleId = 9901, Attacker = new StubBattleUnit { PlayerId = 890 }, Defender = new StubBattleUnit { PlayerId = 1 } } });
            int addMark73 = dec73.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 55, BuffId = 2101001, Progress = 1 } } } } });
            int btl73Phase2 = dec73.Register(new StubBattle { Battle = new StubBattleInner { BattleId = 9901, Attacker = new StubBattleUnit { PlayerId = 890 }, Defender = new StubBattleUnit { PlayerId = 1 } } });
            int badPursuit73 = dec73.Register(new StubPursuit { PlayerId = 890, NodeId = -1, BackId = 99, FrontIds = new[] { 3 } });
            int mv73ToP1 = dec73.Register(new StubMove { PlayerId = 890, NodeIds = new[] { 0, 1, 2 } });
            int fin73 = dec73.Register(new StubFinish());
            var r73 = ReplayEvaluator.EvaluateBytes("r8-m1-m2",
                ConcatFrames(MakeFrame(1003, run73), MakeFrame(5022, roll73), MakeFrame(1007, btl73Phase1), MakeFrame(1040, addMark73), MakeFrame(1007, btl73Phase2), MakeFrame(5214, badPursuit73), MakeFrame(5028, mv73ToP1), MakeFrame(1016, fin73)),
                dec73, cat49a);
            if (r73.ReplaysVerified != 1 || r73.Buckets["PostNormalCombatMidFork"].DetHits != 1 || r73.IllegalMoveEdges != 0)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 73): R8-M1/M2 battle dedup or negative 5214 guard failed (hits={r73.Buckets["PostNormalCombatMidFork"].DetHits}, illegal={r73.IllegalMoveEdges}).");
                return 1;
            }

            // Test 74 (R8-M4 + R8-M6): Insufficient legacy metadata (roomId-only) returns null; BoardCatalog rejects negative node & edgeless scene!
            bool negNodeRejected74 = false, edgelessRejected74 = false;
            try { BuildTestCatalog(82016, "{\"id\":-1,\"neighbors\":[2]},{\"id\":2,\"neighbors\":[-1]}"); }
            catch (InvalidDataException) { negNodeRejected74 = true; }
            try { BuildTestCatalog(82016, "{\"id\":1,\"neighbors\":[]}"); }
            catch (InvalidDataException) { edgelessRejected74 = true; }
            if (ReplayEvaluator.TryBuildLegacyMatchIdentity(82016, roomId: 42, startTime: 0, finishTime: 0) != null ||
                ReplayEvaluator.TryBuildLegacyMatchIdentity(82016, roomId: 42, startTime: 1700000100, finishTime: 0) == null ||
                !negNodeRejected74 || !edgelessRejected74)
            {
                Console.Error.WriteLine($"SELF-TEST FAILED (Test 74): R8-M4/M6 legacy identity or board admission failed (neg={negNodeRejected74}, edgeless={edgelessRejected74}).");
                return 1;
            }

            // Test 75 (R8-H8 + R9-L2): Lock file validation MUST accept empty & valid 16-byte MPPLOCK1 ONLY,
            // and reject arbitrary 8-byte, malformed 16-byte, and longer sentinel files without modification!
            string tmpRoot75 = Path.Combine(Path.GetTempPath(), "certifier-r75-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tmpRoot75);
                string lockPath75 = Path.Combine(tmpRoot75, ".certifier-publish.lock");
                // 75a: Longer sentinel rejected untouched
                string sentinel75 = "DO_NOT_TRUNCATE_UNRELATED_USER_FILE_CONTENT";
                File.WriteAllText(lockPath75, sentinel75);
                var rejLong = SafeCacheWriter.AcquireCacheRootLock(tmpRoot75, timeoutMs: 200);
                if (rejLong != null || File.ReadAllText(lockPath75) != sentinel75)
                {
                    rejLong?.Dispose();
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 75a): AcquireCacheRootLock accepted or damaged long sentinel.");
                    return 1;
                }
                // 75b (R9-L2): Arbitrary 8-byte file MUST be rejected untouched (no legacy 8-byte bypass!)
                byte[] eightBytes = System.Text.Encoding.ASCII.GetBytes("12345678");
                File.WriteAllBytes(lockPath75, eightBytes);
                var rej8 = SafeCacheWriter.AcquireCacheRootLock(tmpRoot75, timeoutMs: 200);
                if (rej8 != null || !File.ReadAllBytes(lockPath75).SequenceEqual(eightBytes))
                {
                    rej8?.Dispose();
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 75b): R9-L2 arbitrary 8-byte lock file was not rejected untouched.");
                    return 1;
                }
                // 75c (R9-L2): Malformed 16-byte file (wrong magic) MUST be rejected untouched
                byte[] bad16 = System.Text.Encoding.ASCII.GetBytes("NOTMAGIC12345678");
                File.WriteAllBytes(lockPath75, bad16);
                var rej16 = SafeCacheWriter.AcquireCacheRootLock(tmpRoot75, timeoutMs: 200);
                if (rej16 != null || !File.ReadAllBytes(lockPath75).SequenceEqual(bad16))
                {
                    rej16?.Dispose();
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 75c): R9-L2 malformed 16-byte lock file was not rejected untouched.");
                    return 1;
                }
                // 75d: Empty 0-byte file IS accepted and upgraded to valid 16-byte MPPLOCK1 on increment!
                File.WriteAllBytes(lockPath75, Array.Empty<byte>());
                using (var okEmpty = SafeCacheWriter.AcquireCacheRootLock(tmpRoot75, timeoutMs: 500))
                {
                    if (okEmpty == null || SafeCacheWriter.IncrementLockGeneration(okEmpty.LockStream) != 1)
                    {
                        Console.Error.WriteLine("SELF-TEST FAILED (Test 75d): Empty lock file was not accepted/upgraded.");
                        return 1;
                    }
                }
                using (var okMagic = SafeCacheWriter.AcquireCacheRootLock(tmpRoot75, timeoutMs: 500))
                {
                    if (okMagic == null || SafeCacheWriter.ReadLockGeneration(okMagic.LockStream) != 1)
                    {
                        Console.Error.WriteLine("SELF-TEST FAILED (Test 75e): Valid 16-byte MPPLOCK1 lock file was not accepted.");
                        return 1;
                    }
                }
            }
            finally { try { if (Directory.Exists(tmpRoot75)) Directory.Delete(tmpRoot75, true); } catch { } }

            // Test 76 (R9-H5): 1026 ActionStart MUST retire prior-turn unreached 1096 bundles BEFORE coalesced 5022,
            // while preserving fresh 1096 bundles installed AFTER 1026!
            {
                var dec76 = new StubDecoder();
                var p1_76 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, Hp = 10 } };
                var p2_76 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 3, Hp = 10 } };
                var m76 = new StubUnit { Id = 891, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 } } };
                int run76 = dec76.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_76, p2_76 }, Monsters = new List<StubUnit> { m76 } } });
                int rollP1_76 = dec76.Register(new StubThrowDice { PlayerId = 1 });
                // Unreached prior-turn 1096 on tile 9 would kill P1 if falsely flushed on M's Move.End!
                int staleSm76 = dec76.Register(new StubSkillMoveEffect
                {
                    PlayerId = 891,
                    EffectData = new Dictionary<int, StubMoveEffectBucket>
                    {
                        [9] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 891, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, RealHp = 0, RealChangeHp = -10, MaxHp = 10 } } } } } }
                    }
                });
                int actM76 = dec76.Register(new StubActionStart { PlayerId = 891 });
                int rollM76 = dec76.Register(new StubThrowDice { PlayerId = 891 });
                // Fresh same-turn 1096 installed AFTER 1026 on tile 1 kills P2 on arrival at 1!
                int freshSm76 = dec76.Register(new StubSkillMoveEffect
                {
                    PlayerId = 891,
                    EffectData = new Dictionary<int, StubMoveEffectBucket>
                    {
                        [1] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 891, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, RealHp = 0, RealChangeHp = -10, MaxHp = 10 } } } } } }
                    }
                });
                int mvM76Part1 = dec76.Register(new StubMove { PlayerId = 891, NodeIds = new[] { 0, 1 }, End = true });
                int mvM76Part2 = dec76.Register(new StubMove { PlayerId = 891, NodeIds = new[] { 1, 2 } });
                int fin76 = dec76.Register(new StubFinish());
                // With staleSm76 retired by 1026, P1 stays alive at 2 and P2 dies at 1 via freshSm76 -> M chooses 2 deterministically (1/1 MidWalkFork)!
                var r76 = ReplayEvaluator.EvaluateBytes("r9-h5",
                    ConcatFrames(MakeFrame(1003, run76), MakeFrame(5022, rollP1_76), MakeFrame(1096, staleSm76),
                        MakeFrame(1026, actM76), MakeFrame(1096, freshSm76), MakeFrame(5022, rollM76),
                        MakeFrame(5028, mvM76Part1), MakeFrame(5028, mvM76Part2), MakeFrame(1016, fin76)),
                    dec76, cat49a);
                if (r76.ReplaysVerified != 1 || r76.Buckets["MidWalkFork"].DetTotal != 1 || r76.Buckets["MidWalkFork"].DetHits != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 76): R9-H5 1026 prior-turn 1096 retirement failed (det={r76.Buckets["MidWalkFork"].DetHits}/{r76.Buckets["MidWalkFork"].DetTotal}).");
                    return 1;
                }
            }

            // Test 77 (R9-H6): Identical duplicate 1018 between deferred 1096 and Move.End MUST preserve incarnation & bundle!
            {
                var dec77 = new StubDecoder();
                var p1_77 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, Hp = 10 } };
                var p2_77 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 3, Hp = 10 } };
                var m77 = new StubUnit { Id = 892, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, MaxHp = 10 } };
                int run77 = dec77.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_77, p2_77 }, Monsters = new List<StubUnit> { m77 } } });
                int roll77 = dec77.Register(new StubThrowDice { PlayerId = 892 });
                // Deferred 1096 kills P1 on tile 9 (flushed by Move.End on Part1 -> P2 at 3 becomes sole target -> 1->3 scores 1/1!)
                int sm77 = dec77.Register(new StubSkillMoveEffect
                {
                    PlayerId = 892,
                    EffectData = new Dictionary<int, StubMoveEffectBucket>
                    {
                        [9] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 892, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, RealHp = 0, RealChangeHp = -10, MaxHp = 10 } } } } } }
                    }
                });
                int dup1018_77 = dec77.Register(new StubMonsterRefresh { Monster = m77 });
                int mv77a = dec77.Register(new StubMove { PlayerId = 892, NodeIds = new[] { 0, 1 }, End = true });
                int mv77b = dec77.Register(new StubMove { PlayerId = 892, NodeIds = new[] { 1, 3 } });
                int fin77 = dec77.Register(new StubFinish());
                var r77 = ReplayEvaluator.EvaluateBytes("r9-h6",
                    ConcatFrames(MakeFrame(1003, run77), MakeFrame(5022, roll77), MakeFrame(1096, sm77),
                        MakeFrame(1018, dup1018_77), MakeFrame(5028, mv77a), MakeFrame(5028, mv77b), MakeFrame(1016, fin77)),
                    dec77, cat49a);
                if (r77.ReplaysVerified != 1 || r77.Buckets["MidWalkFork"].DetTotal != 1 || r77.Buckets["MidWalkFork"].DetHits != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 77): R9-H6 duplicate 1018 dropped deferred 1096 bundle (det={r77.Buckets["MidWalkFork"].DetHits}/{r77.Buckets["MidWalkFork"].DetTotal}).");
                    return 1;
                }
            }

            // Test 78 (R9-H7): After 1086 layout change, incoming 1096 matching mover's stale outgoing-layout NodeId
            // MUST NOT trigger immediately; after mover is placed on a different tile on layout 1, walk scores 1/1!
            {
                var cat78 = new BoardCatalog();
                string json78 = "{\"maps\":[{\"id\":82016,\"name\":\"Test78\",\"layouts\":{" +
                    "\"0\":{\"nodes\":[{\"id\":0,\"neighbors\":[1]},{\"id\":1,\"neighbors\":[2,3,0]},{\"id\":2,\"neighbors\":[1]},{\"id\":3,\"neighbors\":[1,4]},{\"id\":4,\"neighbors\":[3]}]}," +
                    "\"1\":{\"nodes\":[{\"id\":0,\"neighbors\":[1]},{\"id\":1,\"neighbors\":[2,3,0]},{\"id\":2,\"neighbors\":[1]},{\"id\":3,\"neighbors\":[1,4]},{\"id\":4,\"neighbors\":[3]}]}" +
                    "}}]}";
                string tmpMap78 = Path.Combine(Path.GetTempPath(), "certifier-map78-" + Guid.NewGuid().ToString("N") + ".json");
                try { File.WriteAllText(tmpMap78, json78); cat78.LoadJsonFile(tmpMap78); }
                finally { try { if (File.Exists(tmpMap78)) File.Delete(tmpMap78); } catch { } }
                var dec78 = new StubDecoder();
                // On layout 0, M starts at NodeId=2! After 1086 to layout 1, P1 is placed at 2 (dist 1) and P2 at 4 (dist 2).
                // Incoming 1096 has a lethal trap on tile 2 killing P1! Because M's NodeId=2 is from layout 0, 1096 MUST NOT
                // immediately fire (if it did, P1 would die and M would predict 3 -> 0/1!). M is placed at 0 on layout 1 and walks 0->1->2 (1/1)!
                var p1_78 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, Hp = 10 } };
                var p2_78 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 4, Hp = 10 } };
                var m78 = new StubUnit { Id = 893, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 2, BackNodeId = 1, FrontNodeIds = new[] { 1 }, Hp = 10, MaxHp = 10 } };
                int run78 = dec78.Register(new StubRunning { Room = new StubRoom { MapId = 82016, MapIndex = 0, Round = 1, Players = new List<StubUnit> { p1_78, p2_78 }, Monsters = new List<StubUnit> { m78 } } });
                int sw78 = dec78.Register(new StubMapIndexChange { MapId = 82016, NewIndex = 1 });
                int placeP1_78 = dec78.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2, BackNodeId = -1 } } } } });
                int placeP2_78 = dec78.Register(new StubAttr { PlayerId = 2, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4, BackNodeId = -1 } } } } });
                int sm78 = dec78.Register(new StubSkillMoveEffect
                {
                    PlayerId = 893,
                    EffectData = new Dictionary<int, StubMoveEffectBucket>
                    {
                        [2] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 893, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, RealHp = 0, RealChangeHp = -10, MaxHp = 10 } } } } } }
                    }
                });
                int placeM78 = dec78.Register(new StubAttr { PlayerId = 893, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 893, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 } } } } } });
                int roll78 = dec78.Register(new StubThrowDice { PlayerId = 893 });
                int mv78 = dec78.Register(new StubMove { PlayerId = 893, NodeIds = new[] { 0, 1, 2 } });
                int fin78 = dec78.Register(new StubFinish());
                var r78 = ReplayEvaluator.EvaluateBytes("r9-h7",
                    ConcatFrames(MakeFrame(1003, run78), MakeFrame(1086, sw78), MakeFrame(1040, placeP1_78), MakeFrame(1040, placeP2_78), MakeFrame(1096, sm78),
                        MakeFrame(1040, placeM78), MakeFrame(5022, roll78), MakeFrame(5028, mv78), MakeFrame(1016, fin78)),
                    dec78, cat78);
                if (r78.ReplaysVerified != 1 || r78.Buckets["MidWalkFork"].DetTotal != 1 || r78.Buckets["MidWalkFork"].DetHits != 1 || r78.IllegalMoveEdges != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 78): R9-H7 stale-layout 1096 triggered prematurely (det={r78.Buckets["MidWalkFork"].DetHits}/{r78.Buckets["MidWalkFork"].DetTotal}, illegal={r78.IllegalMoveEdges}).");
                    return 1;
                }
            }

            // Test 79 (R9-M1 + R9-M2):
            //   79a (R9-M1): Older 1117 (round 3) & 1015 (round 2) during round 4 MUST NOT invalidate active actor (1/1, 0 unresolved)!
            //   79b (R9-M2): Participant-free 1007 phase (atk=0, def=0) MUST NOT consume BattleId; populated second phase scores PostCombatFork!
            {
                var dec79a = new StubDecoder();
                var p1_79 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, Hp = 10 } };
                var m79a = new StubUnit { Id = 894, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 } } };
                int run79a = dec79a.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 4, Players = new List<StubUnit> { p1_79 }, Monsters = new List<StubUnit> { m79a } } });
                int roll79a = dec79a.Register(new StubThrowDice { PlayerId = 894 });
                int old1117 = dec79a.Register(new StubRoundNotify { Round = 3 });
                int old1015 = dec79a.Register(new StubRoundNotify { Round = 2 });
                int mv79a = dec79a.Register(new StubMove { PlayerId = 894, NodeIds = new[] { 0, 1, 2 } });
                int fin79a = dec79a.Register(new StubFinish());
                var r79a = ReplayEvaluator.EvaluateBytes("r9-m1",
                    ConcatFrames(MakeFrame(1003, run79a), MakeFrame(5022, roll79a), MakeFrame(1117, old1117), MakeFrame(1015, old1015), MakeFrame(5028, mv79a), MakeFrame(1016, fin79a)),
                    dec79a, cat49a);
                if (r79a.ReplaysVerified != 1 || r79a.UnresolvedActorForks != 0 || r79a.Buckets["MidWalkFork"].DetHits != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 79a): R9-M1 older 1117/1015 invalidated actor (unresolved={r79a.UnresolvedActorForks}, hits={r79a.Buckets["MidWalkFork"].DetHits}).");
                    return 1;
                }

                var dec79b = new StubDecoder();
                // P1 at fork 1 (triggers combat), P2 at Blue(3) so MidWalkFork would chase 3 while PostCombatFork chooses Red(2)!
                var p1_79b = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, Hp = 10 } };
                var p2_79b = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 3, Hp = 10 } };
                var m79b = new StubUnit { Id = 895, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 } } };
                int run79b = dec79b.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_79b, p2_79b }, Monsters = new List<StubUnit> { m79b } } });
                int roll79b = dec79b.Register(new StubThrowDice { PlayerId = 895 });
                int mv79b1 = dec79b.Register(new StubMove { PlayerId = 895, NodeIds = new[] { 0, 1 } });
                int emptyBtl79 = dec79b.Register(new StubBattle { Battle = new StubBattleInner { BattleId = 5555 } });
                int realBtl79 = dec79b.Register(new StubBattle { Battle = new StubBattleInner { BattleId = 5555, Attacker = new StubBattleUnit { PlayerId = 895 }, Defender = new StubBattleUnit { PlayerId = 1 } } });
                int mv79b2 = dec79b.Register(new StubMove { PlayerId = 895, NodeIds = new[] { 1, 2 } }); // Red(2) = PostCombatFork!
                int fin79b = dec79b.Register(new StubFinish());
                var r79b = ReplayEvaluator.EvaluateBytes("r9-m2",
                    ConcatFrames(MakeFrame(1003, run79b), MakeFrame(5022, roll79b), MakeFrame(5028, mv79b1),
                        MakeFrame(1007, emptyBtl79), MakeFrame(1007, realBtl79), MakeFrame(5028, mv79b2), MakeFrame(1016, fin79b)),
                    dec79b, cat49a);
                if (r79b.ReplaysVerified != 1 || r79b.Buckets["PostCombatFork"].DetHits != 1 || r79b.Buckets["MidWalkFork"].Total != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 79b): R9-M2 empty 1007 consumed BattleId (postCombat={r79b.Buckets["PostCombatFork"].DetHits}, midWalk={r79b.Buckets["MidWalkFork"].Total}).");
                    return 1;
                }
            }

            // Test 80 (R9-H10): Report rollback MUST preserve an external writer's update to JSON when Markdown publish fails!
            string tmpDir80 = Path.Combine(Path.GetTempPath(), "certifier-r80-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tmpDir80);
                string json80 = Path.Combine(tmpDir80, "report.json");
                string md80 = Path.Combine(tmpDir80, "report.md");
                // Block MD destination ONLY after JSON commits, and also overwrite JSON with an external writer's payload!
                string extUpdate80 = "{\"externalWriter\":\"must-not-be-erased-by-rollback\"}";
                var sum80 = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
                PopulatePassingBaseline(sum80);

                // Case 80a: JSON freshly created -> external writer updates JSON -> MD fails -> rollback MUST NOT delete JSON!
                ReportWriter.TestHookAfterFirstReportCommit = committedJsonPath =>
                {
                    File.WriteAllText(committedJsonPath, extUpdate80);
                    Directory.CreateDirectory(md80); // Cause MD publish to fail!
                };
                bool threw80a = false;
                try { ReportWriter.PrintAndExport(sum80, cat49a, 0.1, t, json80, md80); }
                catch { threw80a = true; }
                finally { ReportWriter.TestHookAfterFirstReportCommit = null; }
                if (!threw80a || !File.Exists(json80) || File.ReadAllText(json80) != extUpdate80)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 80a): R9-H10 rollback deleted external JSON update (threw={threw80a}, exists={File.Exists(json80)}).");
                    return 1;
                }

                // Case 80b: JSON already existed -> external writer updates JSON after primary replace -> MD fails -> rollback MUST preserve external update!
                Directory.Delete(md80);
                File.WriteAllText(json80, "{\"prior\":\"v1\"}");
                string extUpdate80b = "{\"externalWriter\":\"v3-must-survive\"}";
                ReportWriter.TestHookAfterFirstReportCommit = committedJsonPath =>
                {
                    File.WriteAllText(committedJsonPath, extUpdate80b);
                    Directory.CreateDirectory(md80);
                };
                bool threw80b = false;
                try { ReportWriter.PrintAndExport(sum80, cat49a, 0.1, t, json80, md80); }
                catch { threw80b = true; }
                finally { ReportWriter.TestHookAfterFirstReportCommit = null; }
                if (!threw80b || !File.Exists(json80) || File.ReadAllText(json80) != extUpdate80b)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 80b): R9-H10 rollback overwrote external JSON update (threw={threw80b}, content={(File.Exists(json80) ? File.ReadAllText(json80) : "<missing>")}).");
                    return 1;
                }
            }
            finally
            {
                ReportWriter.TestHookAfterFirstReportCommit = null;
                try { if (Directory.Exists(tmpDir80)) Directory.Delete(tmpDir80, true); } catch { }
            }

            // Test 81 (R9-M6): Flat-cache per-path inventory MUST detect in-place overwrite (even with unchanged root mtime)
            // AND retire deleted disk-only identities so subsequent unique publishes are NOT suppressed!
            string tmpRoot81 = Path.Combine(Path.GetTempPath(), "certifier-r81-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tmpRoot81);
                var dec81 = new StubDecoder();
                // Legacy replays (empty 1016.ReplayId, distinct RoomId+StartTime+FinishTime) are valid at any replay filename
                // and carry distinct RawSha256, CanonicalStreamSha256, and LegacyMatchIdentity keys!
                int run81A = dec81.Register(new StubRunning { Room = new StubRoom { Id = 8101, StartTime = 1700008101, MapId = 82016, Round = 1 } });
                int fin81A = dec81.Register(new StubFinish { ReplayId = "", RoomId = 8101, FinishTime = 1700008109 });
                int run81B = dec81.Register(new StubRunning { Room = new StubRoom { Id = 8102, StartTime = 1700008102, MapId = 82016, Round = 1 } });
                int fin81B = dec81.Register(new StubFinish { ReplayId = "", RoomId = 8102, FinishTime = 1700008110 });
                int run81C = dec81.Register(new StubRunning { Room = new StubRoom { Id = 8103, StartTime = 1700008103, MapId = 82016, Round = 1 } });
                int fin81C = dec81.Register(new StubFinish { ReplayId = "1000008103", RoomId = 8103, FinishTime = 1700008111 });
                byte[] bytes81A = ConcatFrames(MakeFrame(1003, run81A), MakeFrame(1016, fin81A));
                byte[] bytes81B = ConcatFrames(MakeFrame(1003, run81B), MakeFrame(1016, fin81B));
                byte[] bytes81C = ConcatFrames(MakeFrame(1003, run81C), MakeFrame(1016, fin81C));

                string extPath81 = Path.Combine(tmpRoot81, "1000008101");
                File.WriteAllBytes(extPath81, bytes81A);
                var seenSha81 = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
                var seenVid81 = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
                var lock81 = new object();

                // Initial publish of C populates invState with extPath81 -> A.
                var evalC81 = ReplayEvaluator.EvaluateBytes("1000008103", bytes81C, dec81, cat49a);
                bool pubC = Program.TryPublishCacheIfUnique(Path.Combine(tmpRoot81, "1000008103"), tmpRoot81, true, bytes81C, evalC81, seenSha81, seenVid81, lock81, dec81, out bool wfC);
                if (!pubC || wfC)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 81 setup): Initial publish of C failed (pub={pubC}, wf={wfC}).");
                    return 1;
                }

                // 81a: External writer overwrites extPath81 IN PLACE with bytes81B while keeping root mtime unchanged!
                DateTime origRootMtime = Directory.GetLastWriteTimeUtc(tmpRoot81);
                File.WriteAllBytes(extPath81, bytes81B);
                File.SetLastWriteTimeUtc(extPath81, DateTime.UtcNow.AddSeconds(5));
                Directory.SetLastWriteTimeUtc(tmpRoot81, origRootMtime);
                var evalB81 = ReplayEvaluator.EvaluateBytes("1000008102", bytes81B, dec81, cat49a);
                // Must detect B on disk via per-path re-stat and deduplicate!
                bool pubBDup = Program.TryPublishCacheIfUnique(Path.Combine(tmpRoot81, "1000008102"), tmpRoot81, true, bytes81B, evalB81, seenSha81, seenVid81, lock81, dec81, out bool wfB);
                if (pubBDup || wfB)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 81a): R9-M6 in-place flat overwrite was not detected (pubBDup={pubBDup}, wfB={wfB}).");
                    return 1;
                }

                // 81b: Replaced identity A was retired when extPath81 was overwritten with B -> publishing A succeeds!
                var evalA81 = ReplayEvaluator.EvaluateBytes("1000008109", bytes81A, dec81, cat49a);
                bool pubAAfterReplace = Program.TryPublishCacheIfUnique(Path.Combine(tmpRoot81, "1000008109"), tmpRoot81, true, bytes81A, evalA81, seenSha81, seenVid81, lock81, dec81, out bool wfA);
                if (!pubAAfterReplace || wfA)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 81b): R9-M6 replaced disk identity A was not retired (pubA={pubAAfterReplace}, wfA={wfA}).");
                    return 1;
                }

                // 81c: External writer DELETES extPath81 (which held B) -> B's disk identity MUST be retired so publishing B succeeds!
                File.Delete(extPath81);
                bool pubBAfterDel = Program.TryPublishCacheIfUnique(Path.Combine(tmpRoot81, "1000008102"), tmpRoot81, true, bytes81B, evalB81, seenSha81, seenVid81, lock81, dec81, out bool wfBDel);
                if (!pubBAfterDel || wfBDel)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 81c): R9-M6 deleted disk identity B was not retired (pubB={pubBAfterDel}, wfB={wfBDel}).");
                    return 1;
                }
            }
            finally { try { if (Directory.Exists(tmpRoot81)) Directory.Delete(tmpRoot81, true); } catch { } }

            // Test 82 (R9-M7): Two known-bad recovery destinations (valid framing + VerifiedReplayId, illegal move edge)
            // MUST NOT suppress each other's repair when the first recovery runs its disk inventory scan!
            string tmpRoot82 = Path.Combine(Path.GetTempPath(), "certifier-r82-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tmpRoot82);
                var dec82 = new StubDecoder();
                var m82Bad = new StubUnit { Id = 896, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0 } };
                int run82A = dec82.Register(new StubRunning { Room = new StubRoom { Id = 8201, StartTime = 1700008201, MapId = 82016, Round = 1, Monsters = new List<StubUnit> { m82Bad } } });
                int run82B = dec82.Register(new StubRunning { Room = new StubRoom { Id = 8202, StartTime = 1700008202, MapId = 82016, Round = 1, Monsters = new List<StubUnit> { m82Bad } } });
                int badMv82 = dec82.Register(new StubMove { PlayerId = 896, NodeIds = new[] { 0, 99 } }); // illegal edge, valid framing!
                int fin82A = dec82.Register(new StubFinish { ReplayId = "1000008201", RoomId = 8201, FinishTime = 1700008211 });
                int fin82B = dec82.Register(new StubFinish { ReplayId = "1000008202", RoomId = 8202, FinishTime = 1700008212 });
                byte[] badA = ConcatFrames(MakeFrame(1003, run82A), MakeFrame(5028, badMv82), MakeFrame(1016, fin82A));
                byte[] badB = ConcatFrames(MakeFrame(1003, run82B), MakeFrame(5028, badMv82), MakeFrame(1016, fin82B));
                byte[] goodA = ConcatFrames(MakeFrame(1003, run82A), MakeFrame(1016, fin82A));
                byte[] goodB = ConcatFrames(MakeFrame(1003, run82B), MakeFrame(1016, fin82B));

                string pathA82 = Path.Combine(tmpRoot82, "1000008201");
                string pathB82 = Path.Combine(tmpRoot82, "1000008202");
                File.WriteAllBytes(pathA82, badA);
                File.WriteAllBytes(pathB82, badB);
                var fiA82 = new FileInfo(pathA82);
                var fiB82 = new FileInfo(pathB82);
                var knownBad82 = new Dictionary<string, (long Length, long LastWriteTicks, string RawSha256)>(StringComparer.Ordinal)
                {
                    [ReportWriter.ResolveCanonicalPath(pathA82)] = (fiA82.Length, fiA82.LastWriteTimeUtc.Ticks, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(badA))),
                    [ReportWriter.ResolveCanonicalPath(pathB82)] = (fiB82.Length, fiB82.LastWriteTimeUtc.Ticks, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(badB)))
                };
                var seenSha82 = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
                var seenVid82 = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
                var lock82 = new object();

                var evalGoodA = ReplayEvaluator.EvaluateBytes("1000008201", goodA, dec82, cat49a);
                var evalGoodB = ReplayEvaluator.EvaluateBytes("1000008202", goodB, dec82, cat49a);
                bool pubA82 = Program.TryPublishCacheIfUnique(pathA82, tmpRoot82, true, goodA, evalGoodA, seenSha82, seenVid82, lock82, dec82, out bool wfA82, knownBad82);
                bool pubB82 = Program.TryPublishCacheIfUnique(pathB82, tmpRoot82, true, goodB, evalGoodB, seenSha82, seenVid82, lock82, dec82, out bool wfB82, knownBad82);
                if (!pubA82 || wfA82 || !pubB82 || wfB82 || !File.ReadAllBytes(pathB82).SequenceEqual(goodB))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 82): R9-M7 first recovery suppressed second recovery (pubA={pubA82}, pubB={pubB82}, wfB={wfB82}).");
                    return 1;
                }
            }
            finally { try { if (Directory.Exists(tmpRoot82)) Directory.Delete(tmpRoot82, true); } catch { } }

            // Test 83 (R10-H1 — Reproduced Bug #1): Same-turn HP change (10->9) + same-incarnation 1113 room snapshot
            // BEFORE a retransmitted original 1018 MUST preserve the original spawn fingerprint & pending 1096 effects!
            {
                var dec83 = new StubDecoder();
                var p1_83 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, Hp = 10 } };
                var p2_83 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 3, Hp = 10 } };
                var m83Spawn = new StubUnit { Id = 897, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, MaxHp = 10 } };
                var m83AfterDmg = new StubUnit { Id = 897, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 9, MaxHp = 10 } };
                int run83 = dec83.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_83, p2_83 }, Monsters = new List<StubUnit> { m83Spawn } } });
                int roll83 = dec83.Register(new StubThrowDice { PlayerId = 897 });
                int dmg83 = dec83.Register(new StubAttr { PlayerId = 897, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 897, Hp = new StubHp { PlayerId = 897, RealHp = 9, RealChangeHp = -1, MaxHp = 10 } } } });
                int sm83 = dec83.Register(new StubSkillMoveEffect
                {
                    PlayerId = 897,
                    EffectData = new Dictionary<int, StubMoveEffectBucket>
                    {
                        [9] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 897, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, RealHp = 0, RealChangeHp = -10, MaxHp = 10 } } } } } }
                    }
                });
                int snap1113_83 = dec83.Register(new StubSnap { PlayerId = 897, Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_83, p2_83 }, Monsters = new List<StubUnit> { m83AfterDmg } } });
                int dup1018_83 = dec83.Register(new StubMonsterRefresh { Monster = m83Spawn });
                int mv83a = dec83.Register(new StubMove { PlayerId = 897, NodeIds = new[] { 0, 1 }, End = true });
                int mv83b = dec83.Register(new StubMove { PlayerId = 897, NodeIds = new[] { 1, 3 } });
                int fin83 = dec83.Register(new StubFinish());
                var r83 = ReplayEvaluator.EvaluateBytes("r10-h1",
                    ConcatFrames(MakeFrame(1003, run83), MakeFrame(5022, roll83), MakeFrame(1040, dmg83),
                        MakeFrame(1096, sm83), MakeFrame(1113, snap1113_83), MakeFrame(1018, dup1018_83),
                        MakeFrame(5028, mv83a), MakeFrame(5028, mv83b), MakeFrame(1016, fin83)),
                    dec83, cat49a);
                if (r83.ReplaysVerified != 1 || r83.Buckets["MidWalkFork"].DetTotal != 1 || r83.Buckets["MidWalkFork"].DetHits != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 83): R10-H1 1113 overwrote original spawn fingerprint (det={r83.Buckets["MidWalkFork"].DetHits}/{r83.Buckets["MidWalkFork"].DetTotal}).");
                    return 1;
                }
            }

            // Test 84 (R10-H9 — Reproduced Bug #6 replay side): 1096 buckets received as tile 3 (HP=0 on P1) then
            // tile 2 (HP=10 on P1) MUST flush in packet order (3 -> 2), leaving P1 alive so monster chooses tile 2 (1/1)!
            {
                var dec84 = new StubDecoder();
                var p1_84 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, Hp = 10 } };
                var p2_84 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 3, Hp = 10 } };
                var m84 = new StubUnit { Id = 898, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, MaxHp = 10 } };
                int run84 = dec84.Register(new StubRunning { Room = new StubRoom { MapId = 82016, Round = 1, Players = new List<StubUnit> { p1_84, p2_84 }, Monsters = new List<StubUnit> { m84 } } });
                int roll84 = dec84.Register(new StubThrowDice { PlayerId = 898 });
                // Kill P2 outright so P1 vs P2 tie is broken ONLY by whether P1 survived the 3->2 flush!
                // Wait: even sharper — put P1 at tile 2 (dist 1) and P2 at tile 3 (dist 1, with higher slot). Actually on cat49a
                // (0-1, 1-[2,3,0], 2-1, 3-1): if P1(tile 2) is ALIVE and P2(tile 3) is DEAD -> monster MUST pick 2 deterministically (1/1)!
                int killP2_84 = dec84.Register(new StubAttr { PlayerId = 2, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, RealHp = 0, RealChangeHp = -10, MaxHp = 10 } } } });
                var effMap84 = new Dictionary<int, StubMoveEffectBucket>
                {
                    [3] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 898, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, RealHp = 0, RealChangeHp = -10, MaxHp = 10 } } } } } },
                    [2] = new StubMoveEffectBucket { Effects = new List<StubAttr> { new StubAttr { PlayerId = 898, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, RealHp = 10, RealChangeHp = 10, MaxHp = 10 } } } } } }
                };
                int sm84a = dec84.Register(new StubSkillMoveEffect { PlayerId = 898, EffectData = effMap84 });
                int sm84Flush = dec84.Register(new StubSkillMoveEffect { PlayerId = 898, EffectData = new Dictionary<int, StubMoveEffectBucket> { [9] = new StubMoveEffectBucket() } });
                int mv84 = dec84.Register(new StubMove { PlayerId = 898, NodeIds = new[] { 0, 1, 2 } });
                int fin84 = dec84.Register(new StubFinish());
                var r84 = ReplayEvaluator.EvaluateBytes("r10-h9",
                    ConcatFrames(MakeFrame(1003, run84), MakeFrame(5022, roll84), MakeFrame(1040, killP2_84),
                        MakeFrame(1096, sm84a), MakeFrame(1096, sm84Flush), MakeFrame(5028, mv84), MakeFrame(1016, fin84)),
                    dec84, cat49a);
                if (r84.ReplaysVerified != 1 || r84.Buckets["MidWalkFork"].DetTotal != 1 || r84.Buckets["MidWalkFork"].DetHits != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 84): R10-H9 deferred flush reversed 3->2 packet order (det={r84.Buckets["MidWalkFork"].DetHits}/{r84.Buckets["MidWalkFork"].DetTotal}).");
                    return 1;
                }
            }

            // Test 85 (R10-M3 + R10-M4):
            //   85a (R10-M3): External cache file discovered in inventory is retired when deleted so a requested legacy copy publishes!
            //   85b (R10-M4): Zero-length file retained as placeholder -> filled in place without bumping root mtime -> fast path detects & dedups!
            //                 Same-length same-mtime overwrite on full scan detected by SHA-256!
            string tmpRoot85 = Path.Combine(Path.GetTempPath(), "certifier-r85-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tmpRoot85);
                var dec85 = new StubDecoder();
                var m85 = new StubUnit { Id = 899, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, MaxHp = 10 } };
                int run85A = dec85.Register(new StubRunning { Room = new StubRoom { Id = 8501, StartTime = 1700008501, MapId = 82016, Round = 1, Monsters = new List<StubUnit> { m85 } } });
                int run85B = dec85.Register(new StubRunning { Room = new StubRoom { Id = 8502, StartTime = 1700008502, MapId = 82016, Round = 1, Monsters = new List<StubUnit> { m85 } } });
                int run85C = dec85.Register(new StubRunning { Room = new StubRoom { Id = 8503, StartTime = 1700008503, MapId = 82016, Round = 1, Monsters = new List<StubUnit> { m85 } } });
                int fin85 = dec85.Register(new StubFinish());
                byte[] b85A = ConcatFrames(MakeFrame(1003, run85A), MakeFrame(1016, fin85));
                byte[] b85B = ConcatFrames(MakeFrame(1003, run85B), MakeFrame(1016, fin85));
                byte[] b85C = ConcatFrames(MakeFrame(1003, run85C), MakeFrame(1016, fin85));

                string ext85A = Path.Combine(tmpRoot85, "1000008501");
                string zero85 = Path.Combine(tmpRoot85, "1000008502");
                File.WriteAllBytes(ext85A, b85A);
                File.WriteAllBytes(zero85, Array.Empty<byte>()); // 0-byte placeholder!

                var seenSha85 = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
                var seenVid85 = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
                var lock85 = new object();

                // First publish populates disk inventory (capturing ext85A AND 0-byte zero85 placeholder!)
                var evalC85 = ReplayEvaluator.EvaluateBytes("1000008503", b85C, dec85, cat49a);
                bool pubC85 = Program.TryPublishCacheIfUnique(Path.Combine(tmpRoot85, "1000008503"), tmpRoot85, true, b85C, evalC85, seenSha85, seenVid85, lock85, dec85, out bool wfC85);
                if (!pubC85 || wfC85)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 85): Initial publish C failed (pub={pubC85}, wf={wfC85}).");
                    return 1;
                }
                // R10-M4: Fill 0-byte file in place (root mtime unchanged -> fast path!) -> duplicate B MUST be detected!
                DateTime rootMtimeBefore = Directory.GetLastWriteTimeUtc(tmpRoot85);
                File.WriteAllBytes(zero85, b85B);
                Directory.SetLastWriteTimeUtc(tmpRoot85, rootMtimeBefore);
                var evalB85 = ReplayEvaluator.EvaluateBytes("1000008509", b85B, dec85, cat49a);
                bool pubB85Dup = Program.TryPublishCacheIfUnique(Path.Combine(tmpRoot85, "1000008509"), tmpRoot85, true, b85B, evalB85, seenSha85, seenVid85, lock85, dec85, out bool wfB85);
                if (pubB85Dup || wfB85)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 85b): R10-M4 in-place fill of 0-byte placeholder was missed on fast scan (pub={pubB85Dup}, wf={wfB85}).");
                    return 1;
                }
                // R10-M3: Delete external file A -> publishing A under new name MUST succeed (not permanently suppressed)!
                File.Delete(ext85A);
                var evalA85 = ReplayEvaluator.EvaluateBytes("1000008508", b85A, dec85, cat49a);
                bool pubA85 = Program.TryPublishCacheIfUnique(Path.Combine(tmpRoot85, "1000008508"), tmpRoot85, true, b85A, evalA85, seenSha85, seenVid85, lock85, dec85, out bool wfA85);
                if (!pubA85 || wfA85)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 85a): R10-M3 deleted external file still suppressed publication (pub={pubA85}, wf={wfA85}).");
                    return 1;
                }
            }
            finally { try { if (Directory.Exists(tmpRoot85)) Directory.Delete(tmpRoot85, true); } catch { } }

            // Test 86 (R10-M5 + R10-L5 + R10-L6):
            //   86a (R10-M5): Same-length same-mtime external repair of a known-bad recovery path MUST NOT be skipped!
            //   86b (R10-L5): MPPLOCK1 + long.MaxValue rolls over to positive generation 1 (never negative!).
            //   86c (R10-L6): DownloadAndEvaluateFromUrlsAsync counts every actual HTTP GetAsync call (4 across 2 URLs x 2 attempts)!
            string tmpRoot86 = Path.Combine(Path.GetTempPath(), "certifier-r86-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tmpRoot86);
                var dec86 = new StubDecoder();
                var m86 = new StubUnit { Id = 899, Hero = new StubHero { HeroId = 1002, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, MaxHp = 10 } };
                int run86 = dec86.Register(new StubRunning { Room = new StubRoom { Id = 8601, StartTime = 1700008601, MapId = 82016, Round = 1, Monsters = new List<StubUnit> { m86 } } });
                int fin86 = dec86.Register(new StubFinish { ReplayId = "1000008601", RoomId = 8601, FinishTime = 1700008611 });
                byte[] good86 = ConcatFrames(MakeFrame(1003, run86), MakeFrame(1016, fin86));
                byte[] badSameLen86 = new byte[good86.Length];
                Array.Fill(badSameLen86, (byte)0xAB);

                string repairedPath86 = Path.Combine(tmpRoot86, "1000008601");
                File.WriteAllBytes(repairedPath86, good86); // Externally repaired to valid bytes BEFORE publish!
                var fi86 = new FileInfo(repairedPath86);
                // Known-bad signature captured earlier with SAME length & mtime, but DIFFERENT badSha!
                var knownBad86 = new Dictionary<string, (long Length, long LastWriteTicks, string RawSha256)>(StringComparer.Ordinal)
                {
                    [ReportWriter.ResolveCanonicalPath(repairedPath86)] = (fi86.Length, fi86.LastWriteTimeUtc.Ticks, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(badSameLen86)))
                };
                var evalGood86 = ReplayEvaluator.EvaluateBytes("1000008602", good86, dec86, cat49a);
                bool pubDup86 = Program.TryPublishCacheIfUnique(
                    Path.Combine(tmpRoot86, "1000008602"), tmpRoot86, true, good86, evalGood86,
                    new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal),
                    new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal),
                    new object(), dec86, out bool wf86, knownBad86);
                if (pubDup86 || wf86 || File.Exists(Path.Combine(tmpRoot86, "1000008602")))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 86a): R10-M5 skipped externally repaired file despite SHA-256 mismatch (pub={pubDup86}, wf={wf86}).");
                    return 1;
                }

                // 86b (R10-L5): long.MaxValue lock generation rollover -> 1!
                string lockTestPath86 = Path.Combine(tmpRoot86, "rollover.lock");
                using (var fs86 = new FileStream(lockTestPath86, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                {
                    byte[] maxHdr = new byte[16];
                    System.Text.Encoding.ASCII.GetBytes("MPPLOCK1").CopyTo(maxHdr, 0);
                    System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(maxHdr.AsSpan(8, 8), long.MaxValue);
                    fs86.Write(maxHdr, 0, 16);
                    fs86.Flush();
                    if (SafeCacheWriter.ReadLockGeneration(fs86) != long.MaxValue)
                    {
                        Console.Error.WriteLine("SELF-TEST FAILED (Test 86b): Failed to read long.MaxValue lock generation.");
                        return 1;
                    }
                    long rolled = SafeCacheWriter.IncrementLockGeneration(fs86);
                    if (rolled != 1L || SafeCacheWriter.ReadLockGeneration(fs86) != 1L)
                    {
                        Console.Error.WriteLine($"SELF-TEST FAILED (Test 86b): R10-L5 long.MaxValue rollover produced {rolled} instead of 1.");
                        return 1;
                    }
                }

                // 86c (R10-L6): Actual HTTP request counter fires once per GetAsync call (2 URLs * 2 attempts = 4).
                int httpCalls86 = 0;
                using var hc86 = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError)));
                _ = Program.DownloadAndEvaluateFromUrlsAsync(
                    hc86,
                    new[] { "http://cdn1.local/1", "http://cdn2.local/1" },
                    _ => new CertificationSummary { ReplaysAttempted = 1, TruncatedOrCorrupt = 1 },
                    null,
                    CancellationToken.None,
                    onHttpAttempt: () => Interlocked.Increment(ref httpCalls86)).GetAwaiter().GetResult();
                if (httpCalls86 != 4)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 86c): R10-L6 expected 4 HTTP attempts across 2 URLs x 2 retries, got {httpCalls86}.");
                    return 1;
                }
            }
            finally { try { if (Directory.Exists(tmpRoot86)) Directory.Delete(tmpRoot86, true); } catch { } }

            // Test 87 (R10-M8 + R10-L2 + R10-M9):
            //   87a (R10-M8): External deletion of already-committed JSON before MD fails MUST NOT be recreated from .bak!
            //   87b (R10-L2): External UTF-8 BOM encoding-only edit of newly committed JSON before MD fails MUST NOT be deleted!
            //   87c (R10-M9): Simulated hard process termination right after JSON commit -> ReconcileReportPairJournalIfPresent
            //                 restores prior JSON so JSON and MD remain from the same run and removes .pair.tx!
            string tmpRoot87 = Path.Combine(Path.GetTempPath(), "certifier-r87-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tmpRoot87);
                var sum87 = new CertificationSummary { ReplaysAttempted = 1, ReplaysVerified = 1 };
                var thr87 = new GateThresholds();

                // 87a (R10-M8): Existing JSON -> hook deletes committed JSON and blocks MD with a directory -> rollback MUST keep JSON deleted!
                string dir87a = Path.Combine(tmpRoot87, "a");
                Directory.CreateDirectory(dir87a);
                string json87a = Path.Combine(dir87a, "report.json");
                string md87a = Path.Combine(dir87a, "report.md");
                File.WriteAllText(json87a, "{\"old\":1}");
                ReportWriter.TestHookAfterFirstReportCommit = firstPath =>
                {
                    File.Delete(firstPath);
                    Directory.CreateDirectory(md87a); // Portable cross-OS failure for MD commit!
                };
                bool threw87a = false;
                try { ReportWriter.PrintAndExport(sum87, cat49a, 0.1, thr87, json87a, md87a); }
                catch { threw87a = true; }
                finally { ReportWriter.TestHookAfterFirstReportCommit = null; }
                if (!threw87a || File.Exists(json87a))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 87a): R10-M8 rollback recreated externally deleted JSON (threw={threw87a}, exists={File.Exists(json87a)}).");
                    return 1;
                }

                // 87b (R10-L2): New JSON -> hook rewrites JSON with identical text + UTF-8 BOM and blocks MD with a directory -> rollback MUST preserve it!
                string dir87b = Path.Combine(tmpRoot87, "b");
                Directory.CreateDirectory(dir87b);
                string json87b = Path.Combine(dir87b, "report.json");
                string md87b = Path.Combine(dir87b, "report.md");
                byte[] bomWritten87b = null;
                ReportWriter.TestHookAfterFirstReportCommit = firstPath =>
                {
                    string text = File.ReadAllText(firstPath, new System.Text.UTF8Encoding(false));
                    bomWritten87b = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble()
                        .Concat(new System.Text.UTF8Encoding(false).GetBytes(text)).ToArray();
                    File.WriteAllBytes(firstPath, bomWritten87b);
                    Directory.CreateDirectory(md87b); // Portable cross-OS failure for MD commit!
                };
                bool threw87b = false;
                try { ReportWriter.PrintAndExport(sum87, cat49a, 0.1, thr87, json87b, md87b); }
                catch { threw87b = true; }
                finally { ReportWriter.TestHookAfterFirstReportCommit = null; }
                if (!threw87b || !File.Exists(json87b) || !File.ReadAllBytes(json87b).SequenceEqual(bomWritten87b))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 87b): R10-L2 rollback deleted BOM-edited JSON (threw={threw87b}, exists={File.Exists(json87b)}).");
                    return 1;
                }

                // 87c (R10-M9): Snapshot exact mid-commit state (json + .bak + .pair.tx + old md) right after target 0 commits
                // to simulate hard process termination, then run ReconcileReportPairJournalIfPresent on the crashed pair!
                string dir87cLive = Path.Combine(tmpRoot87, "c_live");
                string dir87cCrash = Path.Combine(tmpRoot87, "c_crash");
                Directory.CreateDirectory(dir87cLive);
                Directory.CreateDirectory(dir87cCrash);
                string jsonLive = Path.Combine(dir87cLive, "report.json");
                string mdLive = Path.Combine(dir87cLive, "report.md");
                File.WriteAllText(jsonLive, "{\"run\":1}");
                File.WriteAllText(mdLive, "# run 1");
                bool capturedJournal87c = false;
                ReportWriter.TestHookAfterFirstReportCommit = firstPath =>
                {
                    string jSrc = firstPath + ".pair.tx";
                    if (File.Exists(jSrc))
                    {
                        capturedJournal87c = true;
                        // Copy EVERY file in dir87cLive to dir87cCrash and remap paths in .pair.tx to simulate exact crash dir!
                        foreach (string f in Directory.GetFiles(dir87cLive))
                        {
                            string dest = Path.Combine(dir87cCrash, Path.GetFileName(f));
                            if (f.EndsWith(".pair.tx", StringComparison.OrdinalIgnoreCase))
                            {
                                string rawJ = File.ReadAllText(f, new System.Text.UTF8Encoding(false));
                                string remapped = rawJ.Replace(dir87cLive.Replace("\\", "\\\\"), dir87cCrash.Replace("\\", "\\\\"));
                                File.WriteAllText(dest, remapped, new System.Text.UTF8Encoding(false));
                            }
                            else
                            {
                                File.Copy(f, dest, overwrite: true);
                            }
                        }
                    }
                };
                try { ReportWriter.PrintAndExport(sum87, cat49a, 0.1, thr87, jsonLive, mdLive); }
                finally { ReportWriter.TestHookAfterFirstReportCommit = null; }
                string crashJson = Path.Combine(dir87cCrash, "report.json");
                string crashMd = Path.Combine(dir87cCrash, "report.md");
                if (!capturedJournal87c || File.Exists(jsonLive + ".pair.tx"))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 87c): R10-M9 pair journal was not written during commit or not cleaned after success.");
                    return 1;
                }
                bool reconciled87c = ReportWriter.ReconcileReportPairJournalIfPresent(crashJson, crashMd);
                if (!reconciled87c || File.ReadAllText(crashJson) != "{\"run\":1}" || File.ReadAllText(crashMd) != "# run 1" || File.Exists(crashJson + ".pair.tx"))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 87c): R10-M9 crash journal reconciliation failed (reconciled={reconciled87c}, json={File.ReadAllText(crashJson)}).");
                    return 1;
                }
            }
            finally { try { if (Directory.Exists(tmpRoot87)) Directory.Delete(tmpRoot87, true); } catch { } }

            // Test 88 (R10-H8): Cache-root junction/symlink retargeted from A to B while A still exists ->
            // VerifyPinnedRootUnchanged() MUST return false AND TryWriteAtomicallyInsideRoot MUST abort leaving B empty!
            string tmpRoot88 = Path.Combine(Path.GetTempPath(), "certifier-r88-" + Guid.NewGuid().ToString("N"));
            string link88 = Path.Combine(tmpRoot88, "active_root");
            try
            {
                string dirA88 = Path.Combine(tmpRoot88, "rootA");
                string dirB88 = Path.Combine(tmpRoot88, "rootB");
                Directory.CreateDirectory(dirA88);
                Directory.CreateDirectory(dirB88);

                bool createdAlias88 = false;
                if (OperatingSystem.IsWindows())
                {
                    using var p1 = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/c mklink /J \"{link88}\" \"{dirA88}\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    });
                    p1?.WaitForExit(5000);
                    createdAlias88 = p1 != null && p1.ExitCode == 0 && Directory.Exists(link88);
                }
                else
                {
                    Directory.CreateSymbolicLink(link88, dirA88);
                    createdAlias88 = Directory.Exists(link88);
                }

                if (createdAlias88)
                {
                    using var pinned88 = SafeCacheWriter.AcquireCacheRootLock(link88);
                    if (pinned88 == null || !pinned88.VerifyPinnedRootUnchanged())
                    {
                        Console.Error.WriteLine("SELF-TEST FAILED (Test 88): Failed to acquire pinned cache root lock via alias A.");
                        return 1;
                    }
                    // Retarget alias from rootA -> rootB while rootA still exists!
                    if (OperatingSystem.IsWindows()) Directory.Delete(link88);
                    else File.Delete(link88);
                    if (OperatingSystem.IsWindows())
                    {
                        using var p2 = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = "cmd.exe",
                            Arguments = $"/c mklink /J \"{link88}\" \"{dirB88}\"",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true
                        });
                        p2?.WaitForExit(5000);
                    }
                    else
                    {
                        Directory.CreateSymbolicLink(link88, dirB88);
                    }

                    bool stillValid88 = pinned88.VerifyPinnedRootUnchanged();
                    bool wroteAfterRetarget88 = SafeCacheWriter.TryWriteAtomicallyInsideRoot(
                        Path.Combine(link88, "1000008801"),
                        new byte[] { 1, 2, 3, 4 },
                        link88,
                        pinned88);
                    if (stillValid88 || wroteAfterRetarget88 || File.Exists(Path.Combine(dirB88, "1000008801")))
                    {
                        Console.Error.WriteLine($"SELF-TEST FAILED (Test 88): R10-H8 retargeted cache root was not rejected (stillValid={stillValid88}, wrote={wroteAfterRetarget88}).");
                        return 1;
                    }
                }
            }
            finally
            {
                try
                {
                    if (OperatingSystem.IsWindows()) { if (Directory.Exists(link88)) Directory.Delete(link88); }
                    else { if (File.Exists(link88) || Directory.Exists(link88)) File.Delete(link88); }
                }
                catch { }
                try { if (Directory.Exists(tmpRoot88)) Directory.Delete(tmpRoot88, true); } catch { }
            }

            Console.WriteLine("ReplayCertifier self-tests PASSED (88/88).");
            return 0;
        }
    }
}
