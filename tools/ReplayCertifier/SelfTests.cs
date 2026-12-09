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
            public int BeBornNodeId { get; set; } = -1;
            public int AppendMovePoint1 { get; set; }
            public int MonsterIndex { get; set; }
            public int UniqueNum { get; set; }
            public int Attack { get; set; }
            public int ModityNum { get; set; }
            public List<int> Cards { get; set; }
            public Dictionary<int, int> SkillCds { get; set; }
            public Dictionary<int, object> Buffs { get; set; } = new();
        }

        public sealed class StubUnit { public long Id { get; set; } public int Slot { get; set; } public int ChangeSlot { get; set; } = -1; public StubHero Hero { get; set; } }
        public sealed class StubBuffArray { public Dictionary<long, StubBuffInfo> Buffs { get; set; } = new(); }
        public sealed class StubLandBuffsWrap { public int NodeId { get; set; } public StubBuffArray BuffArr { get; set; } }
        public sealed class StubLandBuffsS2C { public List<StubLandBuffsWrap> Buffs { get; set; } = new(); }
        public sealed class StubUseEffectCard { public long PlayerId { get; set; } public bool UseSkill { get; set; } public int SkillId { get; set; } public Dictionary<int, int> SkillCds { get; set; } }
        public sealed class StubRoom { public long Id { get; set; } public long StartTime { get; set; } public int MapId { get; set; } = 82016; public int MapIndex { get; set; } public int Difficulty { get; set; } = -1; public int MapDifficultyId { get; set; } = -1; public int Round { get; set; } = 1; public bool PveBossActive { get; set; } public Dictionary<int, int> LandTypeOverride { get; set; } public Dictionary<int, StubBuffArray> LandBuffs { get; set; } public List<StubUnit> Players { get; set; } = new(); public List<StubUnit> Monsters { get; set; } = new(); }
        public sealed class StubRunning { public StubRoom Room { get; set; } }
        public sealed class StubFinish { public int Winner { get; set; } public string ReplayId { get; set; } public long RoomId { get; set; } public long FinishTime { get; set; } }
        public sealed class StubActionStart { public long PlayerId { get; set; } }
        public sealed class StubHp { public long PlayerId { get; set; } public int OriHp { get; set; } public int CurrHp { get; set; } public int ChangeHp { get; set; } public int RealHp { get; set; } public int RealChangeHp { get; set; } public int MaxHp { get; set; } public int DamageType { get; set; } }
        public sealed class StubLegacyHp { public long PlayerId { get; set; } public int OriHp { get; set; } public int CurrHp { get; set; } public int ChangeHp { get; set; } public int MaxHp { get; set; } }

        private sealed class StubHttpHandler : HttpMessageHandler
        {
            private readonly Func<string, HttpResponseMessage> _responder;
            public StubHttpHandler(Func<string, HttpResponseMessage> responder) => _responder = responder;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
                => Task.FromResult(_responder(request.RequestUri!.ToString()));
        }
        public sealed class StubThrowDice { public long PlayerId { get; set; } public bool ForceDir { get; set; } public int MovePoint { get; set; } }
        public sealed class StubMove { public long PlayerId { get; set; } public int[] NodeIds { get; set; } public bool End { get; set; } }
        public sealed class StubGold { public int ChangeGold { get; set; } public int CurrGold { get; set; } }
        public sealed class StubPlaceInner { public int NodeId { get; set; } public int BackNodeId { get; set; } = -1; public int[] FrontNodeIds { get; set; } = Array.Empty<int>(); }
        public sealed class StubPlace { public long PlayerId { get; set; } public StubPlaceInner Place { get; set; } }
        public sealed class StubAddMove { public long PlayerId { get; set; } public int CurrAddMove { get; set; } }
        public sealed class StubLandTypeChange { public int NodeId { get; set; } public int OldLandType { get; set; } public int NewLandType { get; set; } }
        public sealed class StubAtk { public long PlayerId { get; set; } public int CurrAtk { get; set; } }
        public sealed class StubModifyNum { public long PlayerId { get; set; } public int CurrNum { get; set; } }
        public sealed class StubCard { public long PlayerId { get; set; } public int Op { get; set; } public List<int> Cards { get; set; } }
        public sealed class StubBossSleep { public long PlayerId { get; set; } }
        public sealed class StubMapEvent { public int EventId { get; set; } }
        public sealed class StubStopOrContinue { public long PlayerId { get; set; } public bool Stop { get; set; } = true; }
        public sealed class StubNotSelect { public bool NotSelect { get; set; } }
        public sealed class StubEffect { public long PlayerId { get; set; } public object Hp { get; set; } public StubGold Gold { get; set; } public object CrimeNum { get; set; } public StubNotSelect NotSelect { get; set; } public object Disappear { get; set; } public object Buff { get; set; } public StubPlace Place { get; set; } public StubAddMove AddMove { get; set; } public StubLandTypeChange LandTypeChange { get; set; } public StubAtk Atk { get; set; } public StubModifyNum ModifyNum { get; set; } public StubCard Card { get; set; } }
        public sealed class StubCause { public int S { get; set; } = 1; public long Id { get; set; } }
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
        public sealed class StubDie { public long PlayerId { get; set; } }

        private static byte[] MakeFrame(short cmdId, int token)
        {
            var buf = new byte[10];
            BinaryPrimitives.WriteInt16BigEndian(buf.AsSpan(0, 2), cmdId);
            BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(2, 4), 4);
            BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(6, 4), token);
            return buf;
        }

        private static byte[] MakeEmptyFrame(short cmdId)
        {
            var buf = new byte[6];
            BinaryPrimitives.WriteInt16BigEndian(buf.AsSpan(0, 2), cmdId);
            BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(2, 4), 0);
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

            // Test 89 (v1.2.0 Stratified Cells & Pre-Effect Mechanic Audit):
            // Verify ByMapDifficulty, ByMapVariantDifficulty, Swallow cast+haste receipt, Crane cast+tp+2-dmg receipt,
            // and 1013 roadblock stop audit with explicit Born/FillingStation land_types.
            var catV12 = BuildTestCatalog(82016,
                "{\"id\":0,\"land_type\":1,\"neighbors\":[1]}," +
                "{\"id\":1,\"land_type\":0,\"neighbors\":[0,2]}," +
                "{\"id\":2,\"land_type\":2,\"neighbors\":[1,3]}," +
                "{\"id\":3,\"land_type\":1,\"neighbors\":[2]}");
            {
                var dec89 = new StubDecoder();
                var p89 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var sw89 = new StubUnit { Id = 901, Hero = new StubHero { HeroId = 1043, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                var cr89 = new StubUnit { Id = 902, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                int run89 = dec89.Register(new StubRunning { Room = new StubRoom { Id = 8901, StartTime = 1700008901, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p89 }, Monsters = new List<StubUnit> { sw89, cr89 } } });
                int actSw89 = dec89.Register(new StubActionStart { PlayerId = 901 });
                int castSw89 = dec89.Register(new StubUseEffectCard { PlayerId = 901, UseSkill = true, SkillId = 104301 });
                int hasteSw89 = dec89.Register(new StubAttr { PlayerId = 901, Cause = new StubCause { Id = 104301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 902, AddMove = new StubAddMove { PlayerId = 902, CurrAddMove = 2 }, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 55, BuffId = 10430101 } } } } });
                int rollSw89 = dec89.Register(new StubThrowDice { PlayerId = 901 });
                int actCr89 = dec89.Register(new StubActionStart { PlayerId = 902 });
                int castCr89 = dec89.Register(new StubUseEffectCard { PlayerId = 902, UseSkill = true, SkillId = 104501 });
                int tpCr89 = dec89.Register(new StubAttr { PlayerId = 902, Cause = new StubCause { Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } }, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2 } } } });
                int rollCr89 = dec89.Register(new StubThrowDice { PlayerId = 902 });
                int lb89 = dec89.Register(new StubLandBuffsS2C { Buffs = new List<StubLandBuffsWrap> { new StubLandBuffsWrap { NodeId = 1, BuffArr = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [1] = new StubBuffInfo { UniqueId = 1, BuffId = 210001 } } } } } });
                int actP89 = dec89.Register(new StubActionStart { PlayerId = 1 });
                int rollP89 = dec89.Register(new StubThrowDice { PlayerId = 1, MovePoint = 3 });
                int mvP89 = dec89.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = true });
                int fin89 = dec89.Register(new StubFinish());

                var r89 = ReplayEvaluator.EvaluateBytes("v12-audit",
                    ConcatFrames(MakeFrame(1003, run89), MakeFrame(1026, actSw89), MakeFrame(5056, castSw89), MakeFrame(1040, hasteSw89), MakeFrame(5022, rollSw89),
                        MakeFrame(1026, actCr89), MakeFrame(5056, castCr89), MakeFrame(1040, tpCr89), MakeFrame(5022, rollCr89),
                        MakeFrame(1013, lb89), MakeFrame(1026, actP89), MakeFrame(5022, rollP89), MakeFrame(5028, mvP89), MakeFrame(1016, fin89)),
                    dec89, catV12);
                if (r89.ReplaysVerified != 1 ||
                    !r89.ByMapDifficulty.ContainsKey("82016:2") ||
                    !r89.ByMapVariantDifficulty.ContainsKey("82016:82016:2") ||
                    r89.MechanicAudit.Mechanics["swallow1043"].Matches < 2 ||
                    r89.MechanicAudit.Mechanics["crane1045"].Matches < 2 ||
                    r89.MechanicAudit.Mechanics["specialStopsHero"].Matches < 1 ||
                    r89.MechanicAudit.TotalMismatches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 89): v1.2.0 stratified/mechanic audit failed (verified={r89.ReplaysVerified}, mismatches={r89.MechanicAudit.TotalMismatches}).");
                    return 1;
                }
            }

            // Test 90 (R1-H7 & R1-L4): Mechanic mismatch fails EvaluateGates in all modes; Markdown emits sorted variant table.
            {
                var s90 = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
                PopulatePassingBaseline(s90);
                s90.ProbBins["50%"] = new ProbBin { Opp = 40, SumPred = 20.0, Chosen = 20 };
                s90.ByMap[82012] = new MapStats { Replays = 10, DetHits = 200, DetTotal = 200 };
                s90.ByMapDifficulty["82012:2"] = new MapStats { Replays = 10, DetHits = 200, DetTotal = 200 };
                s90.ByMapVariantDifficulty["82012:8201202:2"] = new MapStats { Replays = 5, DetHits = 100, DetTotal = 100 };
                s90.ByMapVariantDifficulty["82012:8201201:2"] = new MapStats { Replays = 5, DetHits = 100, DetTotal = 100 };

                var e90Partial = ReportWriter.EvaluateGates(s90, t);
                if (!e90Partial.Passed || e90Partial.MechanicGate != GateStatus.InsufficientSample)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 90a): expected InsufficientSample MechanicGate on partial corpus (got {e90Partial.MechanicGate}, passed={e90Partial.Passed}).");
                    return 1;
                }

                s90.MechanicAudit.Mechanics["swallow1043"].RecordMismatch("injected mismatch");
                var e90Fail = ReportWriter.EvaluateGates(s90, t);
                if (e90Fail.Passed || e90Fail.MechanicGate != GateStatus.Fail)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 90b): mechanic mismatch did not fail EvaluateGates (passed={e90Fail.Passed}, mechGate={e90Fail.MechanicGate}).");
                    return 1;
                }

                string tmpDir90 = Path.Combine(Path.GetTempPath(), "certifier-st90-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tmpDir90);
                try
                {
                    string j90 = Path.Combine(tmpDir90, "r90.json");
                    string m90 = Path.Combine(tmpDir90, "r90.md");
                    bool ok90 = ReportWriter.PrintAndExport(s90, catV12, 0.1, t, j90, m90);
                    string md90 = File.ReadAllText(m90);
                    string js90 = File.ReadAllText(j90);
                    int idx1 = md90.IndexOf("| 82012:8201201:2 |", StringComparison.Ordinal);
                    int idx2 = md90.IndexOf("| 82012:8201202:2 |", StringComparison.Ordinal);
                    if (ok90 || !js90.Contains("\"mechanicGate\": \"FAIL\"", StringComparison.Ordinal) ||
                        !md90.Contains("| Map:Variant:Difficulty |", StringComparison.Ordinal) || idx1 < 0 || idx2 <= idx1)
                    {
                        Console.Error.WriteLine("SELF-TEST FAILED (Test 90c): PrintAndExport failed H7/L4 checks.");
                        return 1;
                    }
                }
                finally { try { Directory.Delete(tmpDir90, true); } catch { } }
            }

            // Test 91 (R1-H8 negative fixtures): missing swallow haste receipt, missing crane damage receipt,
            // wrong modeled skill cast, unknown crane spawn (Unresolved, not Match), and missing 1048 expiry.
            {
                // 91a: Swallow casts 104301 with eligible ally but omits 10430101 receipt; Crane omits Hp damage receipt;
                // Swallow casts wrong skill (104501) on another turn.
                var dec91 = new StubDecoder();
                var p91 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10 } };
                var sw91 = new StubUnit { Id = 911, Hero = new StubHero { HeroId = 1043, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                var cr91 = new StubUnit { Id = 912, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                var ln91 = new StubUnit { Id = 913, Hero = new StubHero { HeroId = 1048, MonsterType = 11, NodeId = 3, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 10, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 7001, BuffId = 10481101 }, [2] = new StubBuffInfo { UniqueId = 7002, BuffId = 10481102 } } } };
                int run91 = dec91.Register(new StubRunning { Room = new StubRoom { Id = 9101, StartTime = 1700009101, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p91 }, Monsters = new List<StubUnit> { sw91, cr91, ln91 } } });
                int actSw = dec91.Register(new StubActionStart { PlayerId = 911 });
                int castSw = dec91.Register(new StubUseEffectCard { PlayerId = 911, UseSkill = true, SkillId = 104301 });
                int rollSw = dec91.Register(new StubThrowDice { PlayerId = 911 });
                int actCr = dec91.Register(new StubActionStart { PlayerId = 912 });
                int castCr = dec91.Register(new StubUseEffectCard { PlayerId = 912, UseSkill = true, SkillId = 104501 });
                int tpNoHp = dec91.Register(new StubAttr { PlayerId = 912, Cause = new StubCause { Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } } } });
                int rollCr = dec91.Register(new StubThrowDice { PlayerId = 912 });
                // 1048 held 10481102 from snapshot and starts turn WITHOUT prior -2 expiry!
                int actLn = dec91.Register(new StubActionStart { PlayerId = 913 });
                int rollLn = dec91.Register(new StubThrowDice { PlayerId = 913 });
                // Round 5: Swallow casts wrong modeled skill (104501)
                int r5 = dec91.Register(new StubRoundNotify { Round = 5 });
                int castWrong = dec91.Register(new StubUseEffectCard { PlayerId = 911, UseSkill = true, SkillId = 104501 });
                int fin91 = dec91.Register(new StubFinish());

                var res91 = ReplayEvaluator.EvaluateBytes("v12-h8-neg",
                    ConcatFrames(MakeFrame(1003, run91),
                        MakeFrame(1026, actSw), MakeFrame(5056, castSw), MakeFrame(5022, rollSw),
                        MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, tpNoHp), MakeFrame(5022, rollCr),
                        MakeFrame(1026, actLn), MakeFrame(5022, rollLn),
                        MakeFrame(1015, r5), MakeFrame(1026, actSw), MakeFrame(5056, castWrong), MakeFrame(5022, rollSw),
                        MakeFrame(1016, fin91)),
                    dec91, catV12);
                if (res91.MechanicAudit.Mechanics["swallow1043"].Mismatches < 2 ||
                    res91.MechanicAudit.Mechanics["crane1045"].Mismatches < 1 ||
                    res91.MechanicAudit.Mechanics["lonely1048"].Mismatches < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 91a): H8 negative audit missed failures (sw={res91.MechanicAudit.Mechanics["swallow1043"].Mismatches}, cr={res91.MechanicAudit.Mechanics["crane1045"].Mismatches}, ln={res91.MechanicAudit.Mechanics["lonely1048"].Mismatches}).");
                    return 1;
                }

                // 91b: Crane teleport with unknown/unset player BornNodeId must record Unresolved, NOT Match!
                var dec91b = new StubDecoder();
                var pUnk = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10 } }; // 0 is unset on cat49a (no land_type, single player)
                var cr91b = new StubUnit { Id = 914, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                int run91b = dec91b.Register(new StubRunning { Room = new StubRoom { Id = 9102, StartTime = 1700009102, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { pUnk }, Monsters = new List<StubUnit> { cr91b } } });
                int act91b = dec91b.Register(new StubActionStart { PlayerId = 914 });
                int cast91b = dec91b.Register(new StubUseEffectCard { PlayerId = 914, UseSkill = true, SkillId = 104501 });
                int tp91b = dec91b.Register(new StubAttr { PlayerId = 914, Cause = new StubCause { Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3 } }, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2 } } } });
                int roll91b = dec91b.Register(new StubThrowDice { PlayerId = 914 });
                int fin91b = dec91b.Register(new StubFinish());
                var res91b = ReplayEvaluator.EvaluateBytes("v12-h8-unkborn",
                    ConcatFrames(MakeFrame(1003, run91b), MakeFrame(1026, act91b), MakeFrame(5056, cast91b), MakeFrame(1040, tp91b), MakeFrame(5022, roll91b), MakeFrame(1016, fin91b)),
                    dec91b, cat49a);
                if (res91b.MechanicAudit.Mechanics["crane1045"].Unresolved < 1 || res91b.MechanicAudit.Mechanics["crane1045"].Matches != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 91b): unknown player spawn must record Unresolved on teleport (matches={res91b.MechanicAudit.Mechanics["crane1045"].Matches}, unresolved={res91b.MechanicAudit.Mechanics["crane1045"].Unresolved}).");
                    return 1;
                }
            }

            // Test 92 (R1-M17 Phoenix fixtures): missing burn fails; 1-HP burn KO, non-crossing burn, and same-batch
            // AddMove-before-Hp RealHp/RealChangeHp crossing all pass!
            {
                var dec92 = new StubDecoder();
                var p92 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var phCross = new StubUnit { Id = 921, Hero = new StubHero { HeroId = 1053, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 52, MaxHp = 100 } };
                var phMiss = new StubUnit { Id = 922, Hero = new StubHero { HeroId = 1053, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 3 }, Hp = 80, MaxHp = 100 } };
                var phOne = new StubUnit { Id = 923, Hero = new StubHero { HeroId = 1053, MonsterType = 11, NodeId = 3, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 1, MaxHp = 100 } };
                var phNonCross = new StubUnit { Id = 924, Hero = new StubHero { HeroId = 1053, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 100, MaxHp = 100 } };
                int run92 = dec92.Register(new StubRunning { Room = new StubRoom { Id = 9201, StartTime = 1700009201, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p92 }, Monsters = new List<StubUnit> { phCross, phMiss, phOne, phNonCross } } });
                // Combined batch: AddMove(+2) arrives BEFORE Hp(RealHp=46, RealChangeHp=-6, MaxHp=100, CurrHp=0!) in same EffectDatas
                int burnCross = dec92.Register(new StubAttr { PlayerId = 921, Cause = new StubCause { Id = 105311 }, EffectDatas = new List<StubEffect> {
                    new StubEffect { PlayerId = 921, AddMove = new StubAddMove { PlayerId = 921, CurrAddMove = 2 } },
                    new StubEffect { PlayerId = 921, Hp = new StubHp { PlayerId = 921, RealHp = 46, RealChangeHp = -6, MaxHp = 100, CurrHp = 0 } }
                } });
                int actCross = dec92.Register(new StubActionStart { PlayerId = 921 });
                int rollCross = dec92.Register(new StubThrowDice { PlayerId = 921 });
                // Living phMiss starts action WITHOUT burn -> must mismatch!
                int actMiss = dec92.Register(new StubActionStart { PlayerId = 922 });
                int rollMiss = dec92.Register(new StubThrowDice { PlayerId = 922 });
                // 1-HP burn KO -> Match!
                int burnOne = dec92.Register(new StubAttr { PlayerId = 923, Cause = new StubCause { Id = 105311 }, EffectDatas = new List<StubEffect> {
                    new StubEffect { PlayerId = 923, Hp = new StubHp { PlayerId = 923, RealHp = 0, RealChangeHp = -1, MaxHp = 100, CurrHp = 0 } }
                } });
                // Non-crossing burn (100 -> 90 / 100) -> Match!
                int burnNonCross = dec92.Register(new StubAttr { PlayerId = 924, Cause = new StubCause { Id = 105311 }, EffectDatas = new List<StubEffect> {
                    new StubEffect { PlayerId = 924, Hp = new StubHp { PlayerId = 924, RealHp = 90, RealChangeHp = -10, MaxHp = 100, CurrHp = 0 } }
                } });
                int actNonCross = dec92.Register(new StubActionStart { PlayerId = 924 });
                int rollNonCross = dec92.Register(new StubThrowDice { PlayerId = 924 });
                int fin92 = dec92.Register(new StubFinish());
                var res92 = ReplayEvaluator.EvaluateBytes("v12-m17-phx",
                    ConcatFrames(MakeFrame(1003, run92), MakeFrame(1040, burnCross), MakeFrame(1026, actCross), MakeFrame(5022, rollCross),
                        MakeFrame(1026, actMiss), MakeFrame(5022, rollMiss), MakeFrame(1040, burnOne),
                        MakeFrame(1040, burnNonCross), MakeFrame(1026, actNonCross), MakeFrame(5022, rollNonCross), MakeFrame(1016, fin92)),
                    dec92, catV12);
                var pc92 = res92.MechanicAudit.Mechanics["phoenix1053"];
                if (pc92.Matches != 3 || pc92.Mismatches != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 92): Phoenix M17 audit expected 3 matches & 1 mismatch (got matches={pc92.Matches}, mismatches={pc92.Mismatches}).");
                    return 1;
                }
            }

            // Test 93 (R1-M16 & R1-M18): undecodable 1013/5056 marks affected opportunities Unresolved;
            // 1113 room replacement closes unfinished cast as Unresolved and tracks replacement non-attacking actor.
            {
                var dec93 = new StubDecoder();
                var p93 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var sw93 = new StubUnit { Id = 931, Hero = new StubHero { HeroId = 1043, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 10 } };
                var bomb93 = new StubUnit { Id = 932, Hero = new StubHero { HeroId = 1016, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                int run93 = dec93.Register(new StubRunning { Room = new StubRoom { Id = 9301, StartTime = 1700009301, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p93 }, Monsters = new List<StubUnit> { sw93, bomb93 } } });
                int actSw93 = dec93.Register(new StubActionStart { PlayerId = 931 });
                // 1113 replaces actor mid-turn with bomb93 (1016) BEFORE sw93 rolls dice -> unfinished cast becomes Unresolved!
                int snap93 = dec93.Register(new StubSnap { PlayerId = 932, Room = new StubRoom { Id = 9301, StartTime = 1700009301, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p93 }, Monsters = new List<StubUnit> { sw93, bomb93 } } });
                int batBomb93 = dec93.Register(new StubBattle { Battle = new StubBattleInner { BattleId = 93001, Attacker = new StubBattleUnit { PlayerId = 932 }, Defender = new StubBattleUnit { PlayerId = 1 } } });
                // Malformed 1013 (unregistered token 999999 -> TryDecode returns null) followed by player move -> Unresolved!
                int actP93 = dec93.Register(new StubActionStart { PlayerId = 1 });
                int rollP93 = dec93.Register(new StubThrowDice { PlayerId = 1 });
                int mvP93 = dec93.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = true });
                int fin93 = dec93.Register(new StubFinish());

                var res93 = ReplayEvaluator.EvaluateBytes("v12-m16-m18",
                    ConcatFrames(MakeFrame(1003, run93), MakeFrame(1026, actSw93), MakeFrame(1113, snap93), MakeFrame(1007, batBomb93),
                        MakeFrame(1013, 999999), MakeFrame(1026, actP93), MakeFrame(5022, rollP93), MakeFrame(5028, mvP93), MakeFrame(1016, fin93)),
                    dec93, catV12);
                if (res93.ReplaysVerified != 1 ||
                    res93.MechanicAudit.Mechanics["swallow1043"].Unresolved < 1 ||
                    res93.MechanicAudit.Mechanics["nonAttackingMonsters"].Mismatches < 1 ||
                    res93.MechanicAudit.Mechanics["specialStopsHero"].Unresolved < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 93): M16/M18 failed (swUnres={res93.MechanicAudit.Mechanics["swallow1043"].Unresolved}, nonAtkMis={res93.MechanicAudit.Mechanics["nonAttackingMonsters"].Mismatches}, stopUnres={res93.MechanicAudit.Mechanics["specialStopsHero"].Unresolved}).");
                    return 1;
                }
            }

            // Test 94 (R1-M19): index-0 roadblock violation, End=false split continuation violation,
            // FillingStation/Born 5078 stops, and non-attacking empty corridor vs living player encounter.
            {
                var dec94 = new StubDecoder();
                var p1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var p2 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 3, BeBornNodeId = 3, Hp = 10 } };
                var bomb = new StubUnit { Id = 941, Hero = new StubHero { HeroId = 1016, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 10 } };
                int run94 = dec94.Register(new StubRunning { Room = new StubRoom { Id = 9401, StartTime = 1700009401, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1,
                    LandBuffs = new Dictionary<int, StubBuffArray> { [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [1] = new StubBuffInfo { UniqueId = 1, BuffId = 210001 } } } },
                    Players = new List<StubUnit> { p1, p2 }, Monsters = new List<StubUnit> { bomb } } });
                // 94a: Non-attacking bomb walks empty corridor 1->2 -> 0 observations!
                int actB1 = dec94.Register(new StubActionStart { PlayerId = 941 });
                int rollB1 = dec94.Register(new StubThrowDice { PlayerId = 941 });
                int mvB1 = dec94.Register(new StubMove { PlayerId = 941, NodeIds = new[] { 1, 2 }, End = true });
                // 94b: Bomb steps onto living player p2 at tile 3 without attacking -> 1 Match!
                int actB2 = dec94.Register(new StubActionStart { PlayerId = 941 });
                int rollB2 = dec94.Register(new StubThrowDice { PlayerId = 941 });
                int mvB2 = dec94.Register(new StubMove { PlayerId = 941, NodeIds = new[] { 2, 3 }, End = true });
                // 94c: Player p1 moves from 0 via [1,2] (roadblock at index 0!) -> 1 Mismatch!
                int actP1 = dec94.Register(new StubActionStart { PlayerId = 1 });
                int rollP1 = dec94.Register(new StubThrowDice { PlayerId = 1, MovePoint = 5 });
                int mvP1Idx0 = dec94.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 2 }, End = false });
                // 94d: Player p1 at tile 2 (FillingStation) with spare steps gets 5078 Stop=true -> fillingStationStop Match!
                int scFill = dec94.Register(new StubStopOrContinue { PlayerId = 1, Stop = true });
                // 94e: Player p1 moves back 2->1 (End=false) then continues 1->0 (End=false) across roadblock -> 1 Mismatch!
                int actP1b = dec94.Register(new StubActionStart { PlayerId = 1 });
                int rollP1b = dec94.Register(new StubThrowDice { PlayerId = 1, MovePoint = 5 });
                int mvSplit1 = dec94.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 2, 1 }, End = false });
                int mvSplit2 = dec94.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 0 }, End = false });
                // 94f: Player p1 at tile 0 (own Born) with spare steps gets 5078 Stop=true -> ownBornStop Match!
                int scOwnBorn = dec94.Register(new StubStopOrContinue { PlayerId = 1, Stop = true });
                int fin94 = dec94.Register(new StubFinish());

                var res94 = ReplayEvaluator.EvaluateBytes("v12-m19",
                    ConcatFrames(MakeFrame(1003, run94),
                        MakeFrame(1026, actB1), MakeFrame(5022, rollB1), MakeFrame(5028, mvB1),
                        MakeFrame(1026, actB2), MakeFrame(5022, rollB2), MakeFrame(5028, mvB2),
                        MakeFrame(1026, actP1), MakeFrame(5022, rollP1), MakeFrame(5028, mvP1Idx0), MakeFrame(5078, scFill),
                        MakeFrame(1026, actP1b), MakeFrame(5022, rollP1b), MakeFrame(5028, mvSplit1), MakeFrame(5028, mvSplit2), MakeFrame(5078, scOwnBorn),
                        MakeFrame(1016, fin94)),
                    dec94, catV12);
                var na94 = res94.MechanicAudit.Mechanics["nonAttackingMonsters"];
                var st94 = res94.MechanicAudit.Mechanics["specialStopsHero"];
                if (na94.Matches != 1 || na94.Mismatches != 0 ||
                    st94.Mismatches != 2 ||
                    !st94.SubMatches.TryGetValue("fillingStationStop", out long fs) || fs != 1 ||
                    !st94.SubMatches.TryGetValue("ownBornStop", out long ob) || ob != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 94): M19 audit mismatch (na={na94.Matches}/{na94.Mismatches}, stMis={st94.Mismatches}, stMat={st94.Matches}).");
                    return 1;
                }
            }

            // Test 95 (R2-H5): Stacked Swallow 10430101 (two distinct UIDs + net +4) fails Replace audit!
            {
                var dec95 = new StubDecoder();
                var p95 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var sw95 = new StubUnit { Id = 951, Hero = new StubHero { HeroId = 1043, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                var ally95 = new StubUnit { Id = 952, Hero = new StubHero { HeroId = 1003, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 10 } };
                int run95 = dec95.Register(new StubRunning { Room = new StubRoom { Id = 9501, StartTime = 1700009501, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p95 }, Monsters = new List<StubUnit> { sw95, ally95 } } });
                int act95 = dec95.Register(new StubActionStart { PlayerId = 951 });
                int cast95 = dec95.Register(new StubUseEffectCard { PlayerId = 951, UseSkill = true, SkillId = 104301 });
                int stack95 = dec95.Register(new StubAttr
                {
                    PlayerId = 951,
                    Cause = new StubCause { Id = 104301 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 952, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 5501, BuffId = 10430101 } } },
                        new StubEffect { PlayerId = 952, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 5502, BuffId = 10430101 } } },
                        new StubEffect { PlayerId = 952, AddMove = new StubAddMove { PlayerId = 952, CurrAddMove = 4 } }
                    }
                });
                int roll95 = dec95.Register(new StubThrowDice { PlayerId = 951 });
                int fin95 = dec95.Register(new StubFinish());
                var r95 = ReplayEvaluator.EvaluateBytes("v12-r2-h5",
                    ConcatFrames(MakeFrame(1003, run95), MakeFrame(1026, act95), MakeFrame(5056, cast95), MakeFrame(1040, stack95), MakeFrame(5022, roll95), MakeFrame(1016, fin95)),
                    dec95, catV12);
                if (r95.MechanicAudit.Mechanics["swallow1043"].Mismatches < 1 ||
                    (r95.MechanicAudit.Mechanics["swallow1043"].SubMatches.TryGetValue("hasteReceipt", out long hr95) && hr95 > 0))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 95): R2-H5 stacked Swallow haste passed! (mis={r95.MechanicAudit.Mechanics["swallow1043"].Mismatches})");
                    return 1;
                }
            }

            // Test 96 (R2-H6): Unmitigated -7 Crane damage fails 2-damage audit; empty Hp payload records Unresolved!
            {
                var dec96 = new StubDecoder();
                var p96 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var cr96 = new StubUnit { Id = 961, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                int run96 = dec96.Register(new StubRunning { Room = new StubRoom { Id = 9601, StartTime = 1700009601, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p96 }, Monsters = new List<StubUnit> { cr96 } } });
                int act96 = dec96.Register(new StubActionStart { PlayerId = 961 });
                int cast96 = dec96.Register(new StubUseEffectCard { PlayerId = 961, UseSkill = true, SkillId = 104501 });
                int dmg7 = dec96.Register(new StubAttr
                {
                    PlayerId = 961,
                    Cause = new StubCause { Id = 104501 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } }, Hp = new StubHp { PlayerId = 1, CurrHp = 3, ChangeHp = -7, RealHp = 3, RealChangeHp = -7, MaxHp = 10 } }
                    }
                });
                int roll96 = dec96.Register(new StubThrowDice { PlayerId = 961 });
                int fin96 = dec96.Register(new StubFinish());
                var r96 = ReplayEvaluator.EvaluateBytes("v12-r2-h6",
                    ConcatFrames(MakeFrame(1003, run96), MakeFrame(1026, act96), MakeFrame(5056, cast96), MakeFrame(1040, dmg7), MakeFrame(5022, roll96), MakeFrame(1016, fin96)),
                    dec96, catV12);
                if (r96.MechanicAudit.Mechanics["crane1045"].Mismatches < 1 ||
                    (r96.MechanicAudit.Mechanics["crane1045"].SubMatches.TryGetValue("tpAndDamage", out long td96) && td96 > 0))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 96): R2-H6 -7 Crane damage passed! (mis={r96.MechanicAudit.Mechanics["crane1045"].Mismatches})");
                    return 1;
                }

                // R3-L2: Explicitly exercise empty-HP Crane payload -> MUST record Unresolved (NOT tpAndDamage Match)!
                int emptyHp96 = dec96.Register(new StubAttr
                {
                    PlayerId = 961,
                    Cause = new StubCause { Id = 104501 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } }, Hp = new StubHp { PlayerId = 1 } }
                    }
                });
                var r96Empty = ReplayEvaluator.EvaluateBytes("v12-r2-h6-empty",
                    ConcatFrames(MakeFrame(1003, run96), MakeFrame(1026, act96), MakeFrame(5056, cast96), MakeFrame(1040, emptyHp96), MakeFrame(5022, roll96), MakeFrame(1016, fin96)),
                    dec96, catV12);
                if (r96Empty.MechanicAudit.Mechanics["crane1045"].Unresolved < 1 ||
                    r96Empty.MechanicAudit.Mechanics["crane1045"].Mismatches != 0 ||
                    (r96Empty.MechanicAudit.Mechanics["crane1045"].SubMatches.TryGetValue("tpAndDamage", out long td96e) && td96e > 0))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 96b): R3-L2 empty-HP Crane payload did not record Unresolved (unres={r96Empty.MechanicAudit.Mechanics["crane1045"].Unresolved}, mis={r96Empty.MechanicAudit.Mechanics["crane1045"].Mismatches}).");
                    return 1;
                }
            }

            // Test 97 (R2-H7): Unrelated -2 AddMove while 10481102 remains held MUST fail BOTH expiry AND diceAddMoveCheck!
            {
                var dec97 = new StubDecoder();
                var p97 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var ln97 = new StubUnit
                {
                    Id = 971,
                    Hero = new StubHero
                    {
                        HeroId = 1048,
                        MonsterType = 11,
                        NodeId = 2,
                        BackNodeId = -1,
                        FrontNodeIds = new[] { 1 },
                        Hp = 10,
                        AppendMovePoint1 = 5,
                        Buffs = new Dictionary<int, object>
                        {
                            [1] = new StubBuffInfo { UniqueId = 7701, BuffId = 10481101 },
                            [2] = new StubBuffInfo { UniqueId = 7702, BuffId = 10481102 }
                        }
                    }
                };
                int run97 = dec97.Register(new StubRunning { Room = new StubRoom { Id = 9701, StartTime = 1700009701, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p97 }, Monsters = new List<StubUnit> { ln97 } } });
                // Unrelated cause 88888 reduces total AddMove 5 -> 3 while 10481102 (uid=7702) stays held!
                int unrelatedDrop = dec97.Register(new StubAttr
                {
                    PlayerId = 971,
                    Cause = new StubCause { Id = 88888 },
                    EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 971, AddMove = new StubAddMove { PlayerId = 971, CurrAddMove = 3 } } }
                });
                int act97 = dec97.Register(new StubActionStart { PlayerId = 971 });
                int roll97 = dec97.Register(new StubThrowDice { PlayerId = 971 });
                int fin97 = dec97.Register(new StubFinish());
                var r97 = ReplayEvaluator.EvaluateBytes("v12-r2-h7",
                    ConcatFrames(MakeFrame(1003, run97), MakeFrame(1040, unrelatedDrop), MakeFrame(1026, act97), MakeFrame(5022, roll97), MakeFrame(1016, fin97)),
                    dec97, catV12);
                var lnM97 = r97.MechanicAudit.Mechanics["lonely1048"];
                if (lnM97.Mismatches < 2 ||
                    (lnM97.SubMatches.TryGetValue("expiry", out long ex97) && ex97 > 0) ||
                    (lnM97.SubMatches.TryGetValue("diceAddMoveCheck", out long dc97) && dc97 > 0))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 97): R2-H7 unrelated -2 certified Lonely expiry/dice! (mis={lnM97.Mismatches})");
                    return 1;
                }
            }

            // Test 98 (R2-H8): Unrelated +3 from cause 999 after Phoenix half-HP burn MUST fail halfHpCrossing!
            {
                var dec98 = new StubDecoder();
                var p98 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var ph98 = new StubUnit
                {
                    Id = 981,
                    Hero = new StubHero
                    {
                        HeroId = 1053,
                        MonsterType = 11,
                        NodeId = 2,
                        BackNodeId = -1,
                        FrontNodeIds = new[] { 1 },
                        Hp = 52,
                        MaxHp = 100,
                        Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 8801, BuffId = 10531101 } }
                    }
                };
                int run98 = dec98.Register(new StubRunning { Room = new StubRoom { Id = 9801, StartTime = 1700009801, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p98 }, Monsters = new List<StubUnit> { ph98 } } });
                int burn98 = dec98.Register(new StubAttr
                {
                    PlayerId = 981,
                    Cause = new StubCause { Id = 105311 },
                    EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 981, Hp = new StubHp { PlayerId = 981, RealHp = 46, RealChangeHp = -6, MaxHp = 100 } } }
                });
                int act98 = dec98.Register(new StubActionStart { PlayerId = 981 });
                int unrelatedGain = dec98.Register(new StubAttr
                {
                    PlayerId = 981,
                    Cause = new StubCause { Id = 999 },
                    EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 981, AddMove = new StubAddMove { PlayerId = 981, CurrAddMove = 3 } } }
                });
                int roll98 = dec98.Register(new StubThrowDice { PlayerId = 981 });
                int fin98 = dec98.Register(new StubFinish());
                var r98 = ReplayEvaluator.EvaluateBytes("v12-r2-h8",
                    ConcatFrames(MakeFrame(1003, run98), MakeFrame(1040, burn98), MakeFrame(1026, act98), MakeFrame(1040, unrelatedGain), MakeFrame(5022, roll98), MakeFrame(1016, fin98)),
                    dec98, catV12);
                if (r98.MechanicAudit.Mechanics["phoenix1053"].Mismatches < 1 ||
                    (r98.MechanicAudit.Mechanics["phoenix1053"].SubMatches.TryGetValue("halfHpCrossing", out long hc98) && hc98 > 0))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 98): R2-H8 unrelated +3 certified Phoenix crossing! (mis={r98.MechanicAudit.Mechanics["phoenix1053"].Mismatches})");
                    return 1;
                }
            }

            // Test 99 (R2-M12 & R2-M13): Fresh 1113 restores 5056 stream integrity; same-round 1113 replacing Crane 22 with Swallow 22 closes old turn & audits Swallow cleanly!
            {
                var dec99 = new StubDecoder();
                var p99 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var cr22 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                var sw22 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1043, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                var ally99 = new StubUnit { Id = 23, Hero = new StubHero { HeroId = 1003, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 0 }, Hp = 10 } };
                int run99 = dec99.Register(new StubRunning { Room = new StubRoom { Id = 9901, StartTime = 1700009901, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p99 }, Monsters = new List<StubUnit> { cr22, ally99 } } });
                int actCr22 = dec99.Register(new StubActionStart { PlayerId = 22 });
                // Corrupt 5056 precedes fresh 1113 replacing Crane 22 with Swallow 22 in same round/layout!
                int snap99 = dec99.Register(new StubSnap { PlayerId = 22, Room = new StubRoom { Id = 9901, StartTime = 1700009901, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p99 }, Monsters = new List<StubUnit> { sw22, ally99 } } });
                int castSw22 = dec99.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104301, SkillCds = new Dictionary<int, int> { [104301] = 2 } });
                int hasteSw22 = dec99.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 104301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 23, AddMove = new StubAddMove { PlayerId = 23, CurrAddMove = 2 }, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 9901, BuffId = 10430101 } } } } });
                int rollSw22 = dec99.Register(new StubThrowDice { PlayerId = 22 });
                // Subsequent round 5: Swallow 22 is ready again and omits required cast -> MUST record Mismatch (stream integrity restored by 1113)!
                int r5 = dec99.Register(new StubRoundNotify { Round = 5 });
                int actSw22b = dec99.Register(new StubActionStart { PlayerId = 22 });
                int rollSw22b = dec99.Register(new StubThrowDice { PlayerId = 22 });
                int fin99 = dec99.Register(new StubFinish());
                var r99 = ReplayEvaluator.EvaluateBytes("v12-r2-m12-m13",
                    ConcatFrames(MakeFrame(1003, run99), MakeFrame(1026, actCr22), MakeFrame(5056, 999999), MakeFrame(1113, snap99),
                        MakeFrame(5056, castSw22), MakeFrame(1040, hasteSw22), MakeFrame(5022, rollSw22),
                        MakeFrame(1015, r5), MakeFrame(1026, actSw22b), MakeFrame(5022, rollSw22b), MakeFrame(1016, fin99)),
                    dec99, catV12);
                if (r99.MechanicAudit.Mechanics["crane1045"].Unresolved < 1 ||
                    r99.MechanicAudit.Mechanics["crane1045"].Mismatches != 0 ||
                    !r99.MechanicAudit.Mechanics["swallow1043"].SubMatches.TryGetValue("hasteReceipt", out long hr99) || hr99 != 1 ||
                    r99.MechanicAudit.Mechanics["swallow1043"].Mismatches != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 99): R2-M12/M13 failed (crUnres={r99.MechanicAudit.Mechanics["crane1045"].Unresolved}, crMis={r99.MechanicAudit.Mechanics["crane1045"].Mismatches}, swMis={r99.MechanicAudit.Mechanics["swallow1043"].Mismatches}).");
                    return 1;
                }
            }

            // Test 100 (R2-M14): End=false roadblock at replay end records Unresolved (NOT Match); stealthed player (1270202) does NOT earn nonAttacking playerTileEncounter!
            {
                var dec100 = new StubDecoder();
                var pStealth = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, BeBornNodeId = 0, Hp = 10, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 1001, BuffId = 1270202 } } } };
                var bomb100 = new StubUnit { Id = 1001, Hero = new StubHero { HeroId = 1016, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 10 } };
                int run100 = dec100.Register(new StubRunning
                {
                    Room = new StubRoom
                    {
                        Id = 10001, StartTime = 1700010001, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1,
                        LandBuffs = new Dictionary<int, StubBuffArray> { [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [1] = new StubBuffInfo { UniqueId = 1, BuffId = 210001 } } } },
                        Players = new List<StubUnit> { pStealth }, Monsters = new List<StubUnit> { bomb100 }
                    }
                });
                int actB100 = dec100.Register(new StubActionStart { PlayerId = 1001 });
                int rollB100 = dec100.Register(new StubThrowDice { PlayerId = 1001 });
                int mvB100 = dec100.Register(new StubMove { PlayerId = 1001, NodeIds = new[] { 1, 2 }, End = true });
                int actP100 = dec100.Register(new StubActionStart { PlayerId = 1 });
                int rollP100 = dec100.Register(new StubThrowDice { PlayerId = 1 });
                int mvP100 = dec100.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 2, 1 }, End = false });
                int fin100 = dec100.Register(new StubFinish());
                var r100 = ReplayEvaluator.EvaluateBytes("v12-r2-m14",
                    ConcatFrames(MakeFrame(1003, run100), MakeFrame(1026, actB100), MakeFrame(5022, rollB100), MakeFrame(5028, mvB100),
                        MakeFrame(1026, actP100), MakeFrame(5022, rollP100), MakeFrame(5028, mvP100), MakeFrame(1016, fin100)),
                    dec100, catV12);
                if (r100.MechanicAudit.Mechanics["nonAttackingMonsters"].Matches != 0 ||
                    r100.MechanicAudit.Mechanics["specialStopsHero"].Matches != 0 ||
                    r100.MechanicAudit.Mechanics["specialStopsHero"].Unresolved < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 100): R2-M14 failed (naMat={r100.MechanicAudit.Mechanics["nonAttackingMonsters"].Matches}, stMat={r100.MechanicAudit.Mechanics["specialStopsHero"].Matches}, stUnres={r100.MechanicAudit.Mechanics["specialStopsHero"].Unresolved}).");
                    return 1;
                }
            }

            // Test 101 (R2-M15 & R2-L3): MechanicGate requires effect-level submatches (noCastGate-only => InsufficientSample); Markdown emits Effect Breakdown & Mismatch Samples!
            {
                var s101 = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
                PopulatePassingBaseline(s101);
                s101.ProbBins["50%"] = new ProbBin { Opp = 40, SumPred = 20.0, Chosen = 20 };
                s101.MechanicAudit.Mechanics["swallow1043"].RecordMatch("noCastGate");
                s101.MechanicAudit.Mechanics["crane1045"].RecordMatch("noCastGate");
                s101.MechanicAudit.Mechanics["lonely1048"].RecordMatch("noGrant");
                s101.MechanicAudit.Mechanics["phoenix1053"].RecordMatch("nonCrossingBurn");
                s101.MechanicAudit.Mechanics["nonAttackingMonsters"].RecordMatch("playerTileEncounter");
                s101.MechanicAudit.Mechanics["specialStopsHero"].RecordMatch("fillingStationStop");
                var e101NoEffect = ReportWriter.EvaluateGates(s101, t);
                if (e101NoEffect.MechanicGate != GateStatus.InsufficientSample)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 101a): R2-M15 noCastGate-only passed MechanicGate ({e101NoEffect.MechanicGate}).");
                    return 1;
                }

                s101.MechanicAudit.Mechanics["swallow1043"].RecordMatch("hasteReceipt");
                s101.MechanicAudit.Mechanics["crane1045"].RecordMatch("tpAndDamage");
                s101.MechanicAudit.Mechanics["lonely1048"].RecordMatch("grant");
                s101.MechanicAudit.Mechanics["lonely1048"].RecordMatch("expiry");
                s101.MechanicAudit.Mechanics["phoenix1053"].RecordMatch("halfHpCrossing");
                s101.MechanicAudit.Mechanics["specialStopsHero"].RecordMatch("roadblockForcedStop");
                s101.MechanicAudit.Mechanics["specialStopsHero"].RecordMatch("ownBornStop");
                // V13-R1-M23: Missing reinforced/gourd/immortal/floating stop sub-matches MUST remain InsufficientSample!
                var e101MissingV13Stops = ReportWriter.EvaluateGates(s101, t);
                if (e101MissingV13Stops.MechanicGate != GateStatus.InsufficientSample)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 101b-v13): M23 missing v1.3 stop sub-matches passed MechanicGate ({e101MissingV13Stops.MechanicGate}).");
                    return 1;
                }
                s101.MechanicAudit.Mechanics["specialStopsHero"].RecordMatch("reinforcedRoadblockForcedStop");
                s101.MechanicAudit.Mechanics["specialStopsHero"].RecordMatch("gourdDrinkForcedStop");
                s101.MechanicAudit.Mechanics["specialStopsHero"].RecordMatch("immortalBrewForcedStop");
                s101.MechanicAudit.Mechanics["specialStopsHero"].RecordMatch("roadblockFloatingBypass");
                var e101Full = ReportWriter.EvaluateGates(s101, t);
                if (e101Full.MechanicGate != GateStatus.Pass)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 101b): R2-M15/M23 full effect coverage did not pass MechanicGate ({e101Full.MechanicGate}).");
                    return 1;
                }

                s101.MechanicAudit.Mechanics["crane1045"].RecordMismatch("synthetic-r2-l3-sample");
                string tmpDir101 = Path.Combine(Path.GetTempPath(), "certifier-st101-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tmpDir101);
                try
                {
                    string j101 = Path.Combine(tmpDir101, "r101.json");
                    string m101 = Path.Combine(tmpDir101, "r101.md");
                    ReportWriter.PrintAndExport(s101, catV12, 0.1, t, j101, m101);
                    string md101 = File.ReadAllText(m101);
                    if (!md101.Contains("Effect Breakdown", StringComparison.Ordinal) ||
                        !md101.Contains("hasteReceipt=1", StringComparison.Ordinal) ||
                        !md101.Contains("## Mechanic Mismatch Samples", StringComparison.Ordinal) ||
                        !md101.Contains("synthetic-r2-l3-sample", StringComparison.Ordinal))
                    {
                        Console.Error.WriteLine("SELF-TEST FAILED (Test 101c): R2-L3 Markdown missing effect breakdown or mismatch samples.");
                        return 1;
                    }
                }
                finally { try { Directory.Delete(tmpDir101, true); } catch { } }
            }

            // Test 102 (R3-H5): Swallow hasteReceipt requires movement evidence (no-AddMove => Unresolved),
            // rejects unattributed stacked buffs outside an open cast, and accepts valid same-batch Replace (Remove 5500 + Add 5501 + AM +0)!
            {
                var dec102 = new StubDecoder();
                var p102 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var sw102 = new StubUnit { Id = 1021, Hero = new StubHero { HeroId = 1043, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                var allyFresh = new StubUnit { Id = 1022, Hero = new StubHero { HeroId = 1003, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 10 } };
                var allyPreHeld = new StubUnit
                {
                    Id = 1022,
                    Hero = new StubHero
                    {
                        HeroId = 1003, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 10,
                        AppendMovePoint1 = 2,
                        Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 5500, BuffId = 10430101 } }
                    }
                };
                int run102a = dec102.Register(new StubRunning { Room = new StubRoom { Id = 10201, StartTime = 1700010201, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p102 }, Monsters = new List<StubUnit> { sw102, allyFresh } } });
                int act102 = dec102.Register(new StubActionStart { PlayerId = 1021 });
                int cast102 = dec102.Register(new StubUseEffectCard { PlayerId = 1021, UseSkill = true, SkillId = 104301 });
                int noAm102 = dec102.Register(new StubAttr { PlayerId = 1021, Cause = new StubCause { Id = 104301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1022, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 5501, BuffId = 10430101 } } } } });
                int roll102 = dec102.Register(new StubThrowDice { PlayerId = 1021 });
                int fin102 = dec102.Register(new StubFinish());
                var r102a = ReplayEvaluator.EvaluateBytes("v12-r3-h5-noam",
                    ConcatFrames(MakeFrame(1003, run102a), MakeFrame(1026, act102), MakeFrame(5056, cast102), MakeFrame(1040, noAm102), MakeFrame(5022, roll102), MakeFrame(1016, fin102)),
                    dec102, catV12);
                if (r102a.MechanicAudit.Mechanics["swallow1043"].Unresolved < 1 ||
                    (r102a.MechanicAudit.Mechanics["swallow1043"].SubMatches.TryGetValue("hasteReceipt", out long hr102a) && hr102a > 0))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 102a): R3-H5 missing movement evidence still credited hasteReceipt!");
                    return 1;
                }

                // Part b: No open cast + two distinct UIDs + +4 -> Mismatch and 0 hasteReceipt Matches!
                int unattribStack = dec102.Register(new StubAttr
                {
                    PlayerId = 1021,
                    Cause = new StubCause { Id = 104301 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1022, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 5501, BuffId = 10430101 } } },
                        new StubEffect { PlayerId = 1022, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 5502, BuffId = 10430101 } } },
                        new StubEffect { PlayerId = 1022, AddMove = new StubAddMove { PlayerId = 1022, CurrAddMove = 4 } }
                    }
                });
                var r102b = ReplayEvaluator.EvaluateBytes("v12-r3-h5-nocast",
                    ConcatFrames(MakeFrame(1003, run102a), MakeFrame(1040, unattribStack), MakeFrame(1016, fin102)),
                    dec102, catV12);
                if (r102b.MechanicAudit.Mechanics["swallow1043"].Mismatches < 1 ||
                    (r102b.MechanicAudit.Mechanics["swallow1043"].SubMatches.TryGetValue("hasteReceipt", out long hr102b) && hr102b > 0))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 102b): R3-H5 unattributed stacked buff without open cast earned Match!");
                    return 1;
                }

                // Part c: Valid Replace removing UID 5500, adding UID 5501, retaining aggregate +2 -> hasteReceipt Match & 0 mismatches!
                int run102c = dec102.Register(new StubRunning { Room = new StubRoom { Id = 10203, StartTime = 1700010203, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p102 }, Monsters = new List<StubUnit> { sw102, allyPreHeld } } });
                int replace102 = dec102.Register(new StubAttr
                {
                    PlayerId = 1021,
                    Cause = new StubCause { Id = 104301 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1022, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 5500, BuffId = 10430101 } } },
                        new StubEffect { PlayerId = 1022, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 5501, BuffId = 10430101 } } },
                        new StubEffect { PlayerId = 1022, AddMove = new StubAddMove { PlayerId = 1022, CurrAddMove = 2 } }
                    }
                });
                var r102c = ReplayEvaluator.EvaluateBytes("v12-r3-h5-replace",
                    ConcatFrames(MakeFrame(1003, run102c), MakeFrame(1026, act102), MakeFrame(5056, cast102), MakeFrame(1040, replace102), MakeFrame(5022, roll102), MakeFrame(1016, fin102)),
                    dec102, catV12);
                if (r102c.MechanicAudit.Mechanics["swallow1043"].Mismatches != 0 ||
                    !r102c.MechanicAudit.Mechanics["swallow1043"].SubMatches.TryGetValue("hasteReceipt", out long hr102c) || hr102c != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 102c): R3-H5 valid same-batch Replace failed (mis={r102c.MechanicAudit.Mechanics["swallow1043"].Mismatches}).");
                    return 1;
                }
            }

            // Test 103 (R3-H6): Contradictory Crane HP (10->3 with ChangeHp=-2, RealChangeHp=-2) AND duplicate receipts (10->8->6) MUST record Mismatch!
            {
                var dec103 = new StubDecoder();
                var p103 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var cr103 = new StubUnit { Id = 1031, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                int run103 = dec103.Register(new StubRunning { Room = new StubRoom { Id = 10301, StartTime = 1700010301, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p103 }, Monsters = new List<StubUnit> { cr103 } } });
                int act103 = dec103.Register(new StubActionStart { PlayerId = 1031 });
                int cast103 = dec103.Register(new StubUseEffectCard { PlayerId = 1031, UseSkill = true, SkillId = 104501 });
                int contra103 = dec103.Register(new StubAttr
                {
                    PlayerId = 1031,
                    Cause = new StubCause { Id = 104501 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } }, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 3, RealHp = 3, MaxHp = 10 } }
                    }
                });
                int dup103 = dec103.Register(new StubAttr
                {
                    PlayerId = 1031,
                    Cause = new StubCause { Id = 104501 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } }, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } },
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 6, RealHp = 6, MaxHp = 10 } }
                    }
                });
                int roll103 = dec103.Register(new StubThrowDice { PlayerId = 1031 });
                int fin103 = dec103.Register(new StubFinish());
                var r103a = ReplayEvaluator.EvaluateBytes("v12-r3-h6-contra",
                    ConcatFrames(MakeFrame(1003, run103), MakeFrame(1026, act103), MakeFrame(5056, cast103), MakeFrame(1040, contra103), MakeFrame(5022, roll103), MakeFrame(1016, fin103)),
                    dec103, catV12);
                var r103b = ReplayEvaluator.EvaluateBytes("v12-r3-h6-dup",
                    ConcatFrames(MakeFrame(1003, run103), MakeFrame(1026, act103), MakeFrame(5056, cast103), MakeFrame(1040, dup103), MakeFrame(5022, roll103), MakeFrame(1016, fin103)),
                    dec103, catV12);
                if (r103a.MechanicAudit.Mechanics["crane1045"].Mismatches < 1 ||
                    (r103a.MechanicAudit.Mechanics["crane1045"].SubMatches.TryGetValue("tpAndDamage", out long td103a) && td103a > 0) ||
                    r103b.MechanicAudit.Mechanics["crane1045"].Mismatches < 1 ||
                    (r103b.MechanicAudit.Mechanics["crane1045"].SubMatches.TryGetValue("tpAndDamage", out long td103b) && td103b > 0))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 103): R3-H6 contradictory or duplicate Crane damage earned tpAndDamage!");
                    return 1;
                }
            }

            // Test 104 (R3-H7): After hidden Lonely grant (no known 10481102 UID), unknown cause 888888 reducing AM 2->0
            // MUST leave expiry unresolved and NOT credit expiry, noGrant, or turn-2 diceAddMoveCheck!
            {
                var dec104 = new StubDecoder();
                var pFar = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var ln104 = new StubUnit
                {
                    Id = 1041,
                    Hero = new StubHero
                    {
                        HeroId = 1048, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10,
                        Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 7701, BuffId = 10481101 } }
                    }
                };
                // Put player on tile 5 (>4 away from Lonely at 0) on a 6-node line so Turn 1 grants hidden +2,
                // then player moves to tile 2 (within 4) and cause 888888 drops AM 2->0 before Turn 2!
                var catLine6 = BuildTestCatalog(82016,
                    "{\"id\":0,\"land_type\":1,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":0,\"neighbors\":[0,2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[1,3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[2,4]}," +
                    "{\"id\":4,\"land_type\":0,\"neighbors\":[3,5]}," +
                    "{\"id\":5,\"land_type\":1,\"neighbors\":[4]}");
                pFar.Hero.NodeId = 5;
                ln104.Hero.NodeId = 0;
                int run104 = dec104.Register(new StubRunning { Room = new StubRoom { Id = 10401, StartTime = 1700010401, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { pFar }, Monsters = new List<StubUnit> { ln104 } } });
                int grant104 = dec104.Register(new StubAttr { PlayerId = 1041, Cause = new StubCause { S = 7, Id = 7701 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1041, AddMove = new StubAddMove { PlayerId = 1041, CurrAddMove = 2 } } } });
                int act104a = dec104.Register(new StubActionStart { PlayerId = 1041 });
                int roll104a = dec104.Register(new StubThrowDice { PlayerId = 1041 });
                int r2_104 = dec104.Register(new StubRoundNotify { Round = 2 });
                int movePIn = dec104.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { Id = 1 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2 } } } } });
                int unkDrop = dec104.Register(new StubAttr { PlayerId = 1041, Cause = new StubCause { Id = 888888 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1041, AddMove = new StubAddMove { PlayerId = 1041, CurrAddMove = 0 } } } });
                int act104b = dec104.Register(new StubActionStart { PlayerId = 1041 });
                int roll104b = dec104.Register(new StubThrowDice { PlayerId = 1041 });
                int fin104 = dec104.Register(new StubFinish());
                var r104 = ReplayEvaluator.EvaluateBytes("v12-r3-h7",
                    ConcatFrames(MakeFrame(1003, run104), MakeFrame(1040, grant104), MakeFrame(1026, act104a), MakeFrame(5022, roll104a),
                        MakeFrame(1015, r2_104), MakeFrame(1040, movePIn), MakeFrame(1040, unkDrop), MakeFrame(1026, act104b), MakeFrame(5022, roll104b), MakeFrame(1016, fin104)),
                    dec104, catLine6);
                var lnM104 = r104.MechanicAudit.Mechanics["lonely1048"];
                lnM104.SubMatches.TryGetValue("expiry", out long ex104);
                lnM104.SubMatches.TryGetValue("noGrant", out long ng104);
                lnM104.SubMatches.TryGetValue("diceAddMoveCheck", out long dc104);
                if (lnM104.Unresolved < 1 || ex104 != 0 || ng104 != 0 || dc104 != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 104): R3-H7 unexplained -2 credited turn-2 expiry/noGrant/dice (unres={lnM104.Unresolved}, ex={ex104}, ng={ng104}, dc={dc104}).");
                    return 1;
                }
            }

            // Test 105 (R3-H8): Phoenix half-HP burn + round advance BEFORE ThrowDice => Unresolved (0 halfHpCrossing);
            // another Phoenix supplying +2 with skill 105311 => Mismatch (0 halfHpCrossing)!
            {
                var dec105 = new StubDecoder();
                var p105 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var phA = new StubUnit { Id = 1051, Hero = new StubHero { HeroId = 1053, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 52, MaxHp = 100, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 8801, BuffId = 10531101 } } } };
                var phB = new StubUnit { Id = 1052, Hero = new StubHero { HeroId = 1053, MonsterType = 11, NodeId = 3, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 80, MaxHp = 100, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 8802, BuffId = 10531101 } } } };
                int run105 = dec105.Register(new StubRunning { Room = new StubRoom { Id = 10501, StartTime = 1700010501, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p105 }, Monsters = new List<StubUnit> { phA, phB } } });
                int burnOwn = dec105.Register(new StubAttr
                {
                    PlayerId = 1051, Cause = new StubCause { Id = 105311 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1051, Hp = new StubHp { PlayerId = 1051, RealHp = 46, RealChangeHp = -6, MaxHp = 100 } },
                        new StubEffect { PlayerId = 1051, AddMove = new StubAddMove { PlayerId = 1051, CurrAddMove = 2 } }
                    }
                });
                int act105 = dec105.Register(new StubActionStart { PlayerId = 1051 });
                int nextRound105 = dec105.Register(new StubRoundNotify { Round = 2 });
                int fin105 = dec105.Register(new StubFinish());
                var r105a = ReplayEvaluator.EvaluateBytes("v12-r3-h8-noroll",
                    ConcatFrames(MakeFrame(1003, run105), MakeFrame(1040, burnOwn), MakeFrame(1026, act105), MakeFrame(1015, nextRound105), MakeFrame(1016, fin105)),
                    dec105, catV12);
                if (r105a.MechanicAudit.Mechanics["phoenix1053"].Unresolved < 1 ||
                    (r105a.MechanicAudit.Mechanics["phoenix1053"].SubMatches.TryGetValue("halfHpCrossing", out long hc105a) && hc105a > 0))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 105a): R3-H8 round advance before ThrowDice still credited halfHpCrossing!");
                    return 1;
                }

                // Part b: Another Phoenix (PlayerId=1052) supplies +2 with skill 105311 to crossing Phoenix 1051 -> Mismatch!
                int burnHpOnly = dec105.Register(new StubAttr { PlayerId = 1051, Cause = new StubCause { Id = 105311 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1051, Hp = new StubHp { PlayerId = 1051, RealHp = 46, RealChangeHp = -6, MaxHp = 100 } } } });
                int otherPhoenixAm = dec105.Register(new StubAttr { PlayerId = 1052, Cause = new StubCause { Id = 105311 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1051, AddMove = new StubAddMove { PlayerId = 1051, CurrAddMove = 2 } } } });
                int roll105 = dec105.Register(new StubThrowDice { PlayerId = 1051 });
                var r105b = ReplayEvaluator.EvaluateBytes("v12-r3-h8-othercaster",
                    ConcatFrames(MakeFrame(1003, run105), MakeFrame(1040, burnHpOnly), MakeFrame(1026, act105), MakeFrame(1040, otherPhoenixAm), MakeFrame(5022, roll105), MakeFrame(1016, fin105)),
                    dec105, catV12);
                if (r105b.MechanicAudit.Mechanics["phoenix1053"].Mismatches < 1 ||
                    (r105b.MechanicAudit.Mechanics["phoenix1053"].SubMatches.TryGetValue("halfHpCrossing", out long hc105b) && hc105b > 0))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 105b): R3-H8 another Phoenix supplying +2 earned halfHpCrossing!");
                    return 1;
                }
            }

            // Test 106 (R3-M11): Same turn/layout/unit/hero 1045, 1113 replaces ready incarnation 77 with incarnation 78 at CD 2 ->
            // roll without cast closes 77 Unresolved and audits 78 as noCastGate Match (0 mismatches)!
            {
                var dec106 = new StubDecoder();
                var p106 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var cr77 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, UniqueNum = 77, MonsterIndex = 1 } };
                var cr78 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, UniqueNum = 78, MonsterIndex = 2, SkillCds = new Dictionary<int, int> { [104501] = 2 } } };
                int run106 = dec106.Register(new StubRunning { Room = new StubRoom { Id = 10601, StartTime = 1700010601, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p106 }, Monsters = new List<StubUnit> { cr77 } } });
                int act106 = dec106.Register(new StubActionStart { PlayerId = 22 });
                int snap106 = dec106.Register(new StubSnap { PlayerId = 22, Room = new StubRoom { Id = 10601, StartTime = 1700010601, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p106 }, Monsters = new List<StubUnit> { cr78 } } });
                int roll106 = dec106.Register(new StubThrowDice { PlayerId = 22 });
                int fin106 = dec106.Register(new StubFinish());
                var r106 = ReplayEvaluator.EvaluateBytes("v12-r3-m11",
                    ConcatFrames(MakeFrame(1003, run106), MakeFrame(1026, act106), MakeFrame(1113, snap106), MakeFrame(5022, roll106), MakeFrame(1016, fin106)),
                    dec106, catV12);
                var crM106 = r106.MechanicAudit.Mechanics["crane1045"];
                if (crM106.Mismatches != 0 || crM106.Unresolved < 1 || !crM106.SubMatches.TryGetValue("noCastGate", out long nc106) || nc106 != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 106): R3-M11 same-hero incarnation replacement failed (mis={crM106.Mismatches}, unres={crM106.Unresolved}).");
                    return 1;
                }
            }

            // Test 107 (R3-M12): Arrive roadblock 1 with End=false, corrupt 1013, same-turn 1113 with NO roadblock, then End=true at 1 ->
            // MUST record Unresolved and 0 roadblockForcedStop Matches!
            {
                var dec107 = new StubDecoder();
                var p107 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var p107At1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10 } };
                int run107 = dec107.Register(new StubRunning
                {
                    Room = new StubRoom
                    {
                        Id = 10701, StartTime = 1700010701, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1,
                        LandBuffs = new Dictionary<int, StubBuffArray> { [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [1] = new StubBuffInfo { UniqueId = 1, BuffId = 210001 } } } },
                        Players = new List<StubUnit> { p107 }
                    }
                });
                int act107 = dec107.Register(new StubActionStart { PlayerId = 1 });
                int roll107 = dec107.Register(new StubThrowDice { PlayerId = 1 });
                int mvArrive = dec107.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = false });
                int snapNoRb = dec107.Register(new StubSnap
                {
                    PlayerId = 1,
                    Room = new StubRoom { Id = 10701, StartTime = 1700010701, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = new Dictionary<int, StubBuffArray>(), Players = new List<StubUnit> { p107At1 } }
                });
                int mvEnd = dec107.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1 }, End = true });
                int fin107 = dec107.Register(new StubFinish());
                var r107 = ReplayEvaluator.EvaluateBytes("v12-r3-m12",
                    ConcatFrames(MakeFrame(1003, run107), MakeFrame(1026, act107), MakeFrame(5022, roll107), MakeFrame(5028, mvArrive),
                        MakeFrame(1013, 999999), MakeFrame(1113, snapNoRb), MakeFrame(5028, mvEnd), MakeFrame(1016, fin107)),
                    dec107, catV12);
                var spM107 = r107.MechanicAudit.Mechanics["specialStopsHero"];
                if (spM107.Unresolved < 1 || spM107.Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 107): R3-M12 stale roadblock arrival earned Match after corrupt 1013 + cleared 1113 (unres={spM107.Unresolved}, mat={spM107.Matches}).");
                    return 1;
                }
            }

            // Test 108 (R4-H6): Swallow cast + Op=3 Update on absent UID (+2 AM) => Mismatch (0 hasteReceipt);
            // valid Op=1 insert followed by Op=2 removal + AM->0 before ThrowDice => Mismatch (0 hasteReceipt)!
            {
                var dec108 = new StubDecoder();
                var p108 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var sw108 = new StubUnit { Id = 1081, Hero = new StubHero { HeroId = 1043, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                var ally108 = new StubUnit { Id = 1082, Hero = new StubHero { HeroId = 1003, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 10 } };
                int run108 = dec108.Register(new StubRunning { Room = new StubRoom { Id = 10801, StartTime = 1700010801, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p108 }, Monsters = new List<StubUnit> { sw108, ally108 } } });
                int act108 = dec108.Register(new StubActionStart { PlayerId = 1081 });
                int cast108 = dec108.Register(new StubUseEffectCard { PlayerId = 1081, UseSkill = true, SkillId = 104301, SkillCds = new Dictionary<int, int> { [104301] = 2 } });
                int updAbsent = dec108.Register(new StubAttr
                {
                    PlayerId = 1081, Cause = new StubCause { Id = 104301 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1082, Buff = new StubBuffOp { Op = 3, Buff = new StubBuffInfo { UniqueId = 5599, BuffId = 10430101 } }, AddMove = new StubAddMove { PlayerId = 1082, CurrAddMove = 2 } }
                    }
                });
                int ins108 = dec108.Register(new StubAttr
                {
                    PlayerId = 1081, Cause = new StubCause { Id = 104301 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1082, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 5501, BuffId = 10430101 } }, AddMove = new StubAddMove { PlayerId = 1082, CurrAddMove = 2 } }
                    }
                });
                int remBeforeRoll = dec108.Register(new StubAttr
                {
                    PlayerId = 1082, Cause = new StubCause { Id = 5501 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1082, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 5501, BuffId = 10430101 } }, AddMove = new StubAddMove { PlayerId = 1082, CurrAddMove = 0 } }
                    }
                });
                int roll108 = dec108.Register(new StubThrowDice { PlayerId = 1081 });
                int fin108 = dec108.Register(new StubFinish());
                var r108a = ReplayEvaluator.EvaluateBytes("v12-r4-h6-op3",
                    ConcatFrames(MakeFrame(1003, run108), MakeFrame(1026, act108), MakeFrame(5056, cast108), MakeFrame(1040, updAbsent), MakeFrame(5022, roll108), MakeFrame(1016, fin108)),
                    dec108, catV12);
                var r108b = ReplayEvaluator.EvaluateBytes("v12-r4-h6-rem",
                    ConcatFrames(MakeFrame(1003, run108), MakeFrame(1026, act108), MakeFrame(5056, cast108), MakeFrame(1040, ins108), MakeFrame(1040, remBeforeRoll), MakeFrame(5022, roll108), MakeFrame(1016, fin108)),
                    dec108, catV12);
                if (r108a.MechanicAudit.Mechanics["swallow1043"].Mismatches < 1 ||
                    (r108a.MechanicAudit.Mechanics["swallow1043"].SubMatches.TryGetValue("hasteReceipt", out long hr108a) && hr108a > 0) ||
                    r108b.MechanicAudit.Mechanics["swallow1043"].Mismatches < 1 ||
                    (r108b.MechanicAudit.Mechanics["swallow1043"].SubMatches.TryGetValue("hasteReceipt", out long hr108b) && hr108b > 0))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 108): R4-H6 absent-UID Op=3 or removed-before-roll Swallow buff earned hasteReceipt!");
                    return 1;
                }
            }

            // Test 109 (R4-H7 & R4-H8): 1-HP victim with ChangeHp=-2, RealChangeHp=-77 => Mismatch;
            // Crane cast damaging an out-of-range player (no Place receipt) alongside valid victim => Mismatch!
            {
                var catLine7 = BuildTestCatalog(82016,
                    "{\"id\":0,\"land_type\":1,\"neighbors\":[1]},{\"id\":1,\"land_type\":0,\"neighbors\":[0,2]},{\"id\":2,\"land_type\":0,\"neighbors\":[1,3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[2,4]},{\"id\":4,\"land_type\":0,\"neighbors\":[3,5]},{\"id\":5,\"land_type\":0,\"neighbors\":[4,6]},{\"id\":6,\"land_type\":1,\"neighbors\":[5]}");
                var dec109 = new StubDecoder();
                var p1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 1, MaxHp = 10 } };
                var p2 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 6, BeBornNodeId = 6, Hp = 10, MaxHp = 10 } };
                var cr109 = new StubUnit { Id = 1091, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                int run109 = dec109.Register(new StubRunning { Room = new StubRoom { Id = 10901, StartTime = 1700010901, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1, p2 }, Monsters = new List<StubUnit> { cr109 } } });
                int act109 = dec109.Register(new StubActionStart { PlayerId = 1091 });
                int cast109 = dec109.Register(new StubUseEffectCard { PlayerId = 1091, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int badClamp = dec109.Register(new StubAttr
                {
                    PlayerId = 1091, Cause = new StubCause { Id = 104501 },
                    EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } }, Hp = new StubHp { PlayerId = 1, CurrHp = 0, RealHp = 0, ChangeHp = -2, RealChangeHp = -77, MaxHp = 10 } } }
                });
                int extraVictim = dec109.Register(new StubAttr
                {
                    PlayerId = 1091, Cause = new StubCause { Id = 104501 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } }, Hp = new StubHp { PlayerId = 1, CurrHp = 0, RealHp = 0, ChangeHp = -2, RealChangeHp = -1, MaxHp = 10 } },
                        new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, CurrHp = 8, RealHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 10 } }
                    }
                });
                int roll109 = dec109.Register(new StubThrowDice { PlayerId = 1091 });
                int fin109 = dec109.Register(new StubFinish());
                var r109a = ReplayEvaluator.EvaluateBytes("v12-r4-h7",
                    ConcatFrames(MakeFrame(1003, run109), MakeFrame(1026, act109), MakeFrame(5056, cast109), MakeFrame(1040, badClamp), MakeFrame(5022, roll109), MakeFrame(1016, fin109)),
                    dec109, catLine7);
                var r109b = ReplayEvaluator.EvaluateBytes("v12-r4-h8",
                    ConcatFrames(MakeFrame(1003, run109), MakeFrame(1026, act109), MakeFrame(5056, cast109), MakeFrame(1040, extraVictim), MakeFrame(5022, roll109), MakeFrame(1016, fin109)),
                    dec109, catLine7);
                if (r109a.MechanicAudit.Mechanics["crane1045"].Mismatches < 1 ||
                    (r109a.MechanicAudit.Mechanics["crane1045"].SubMatches.TryGetValue("tpAndDamage", out long td109a) && td109a > 0) ||
                    r109b.MechanicAudit.Mechanics["crane1045"].Mismatches < 1)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 109): R4-H7 RealChangeHp=-77 or R4-H8 extra HP recipient failed!");
                    return 1;
                }
            }

            // Test 110 (R4-H9): Snapshot establishes Lonely haste UID 8800; Op=2 removes 10481102 with UID 8801 ->
            // MUST remain Unresolved and NOT credit expiry or noGrant!
            {
                var dec110 = new StubDecoder();
                var p110 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10 } };
                var ln110 = new StubUnit
                {
                    Id = 1101,
                    Hero = new StubHero
                    {
                        HeroId = 1048, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, AppendMovePoint1 = 2,
                        Buffs = new Dictionary<int, object>
                        {
                            [1] = new StubBuffInfo { UniqueId = 8799, BuffId = 10481101 },
                            [2] = new StubBuffInfo { UniqueId = 8800, BuffId = 10481102 }
                        }
                    }
                };
                int run110 = dec110.Register(new StubRunning { Room = new StubRoom { Id = 11001, StartTime = 1700011001, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p110 }, Monsters = new List<StubUnit> { ln110 } } });
                int wrongUidRem = dec110.Register(new StubAttr
                {
                    PlayerId = 1101, Cause = new StubCause { Id = 8801 },
                    EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1101, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 8801, BuffId = 10481102 } } } }
                });
                int act110 = dec110.Register(new StubActionStart { PlayerId = 1101 });
                int roll110 = dec110.Register(new StubThrowDice { PlayerId = 1101 });
                int fin110 = dec110.Register(new StubFinish());
                var r110 = ReplayEvaluator.EvaluateBytes("v12-r4-h9",
                    ConcatFrames(MakeFrame(1003, run110), MakeFrame(1040, wrongUidRem), MakeFrame(1026, act110), MakeFrame(5022, roll110), MakeFrame(1016, fin110)),
                    dec110, catV12);
                var lnM110 = r110.MechanicAudit.Mechanics["lonely1048"];
                lnM110.SubMatches.TryGetValue("expiry", out long ex110);
                lnM110.SubMatches.TryGetValue("noGrant", out long ng110);
                if (lnM110.Unresolved < 1 || ex110 != 0 || ng110 != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 110): R4-H9 wrong-UID removal earned expiry/noGrant (unres={lnM110.Unresolved}, ex={ex110}, ng={ng110}).");
                    return 1;
                }
            }

            // Test 111 (R4-H10): Phoenix burns 52->46/100 (+2), round advances BEFORE its ActionStart, then ActionStart + ThrowDice
            // in next round with NO new burn -> prior burn closes Unresolved, next turn mismatches, 0 halfHpCrossing!
            {
                var dec111 = new StubDecoder();
                var p111 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var ph111 = new StubUnit { Id = 1111, Hero = new StubHero { HeroId = 1053, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 52, MaxHp = 100 } };
                int run111 = dec111.Register(new StubRunning { Room = new StubRoom { Id = 11101, StartTime = 1700011101, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p111 }, Monsters = new List<StubUnit> { ph111 } } });
                int burn111 = dec111.Register(new StubAttr
                {
                    PlayerId = 1111, Cause = new StubCause { Id = 105311 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1111, Hp = new StubHp { PlayerId = 1111, RealHp = 46, RealChangeHp = -6, MaxHp = 100 } },
                        new StubEffect { PlayerId = 1111, AddMove = new StubAddMove { PlayerId = 1111, CurrAddMove = 2 } }
                    }
                });
                int r2_111 = dec111.Register(new StubRoundNotify { Round = 2 });
                int act111 = dec111.Register(new StubActionStart { PlayerId = 1111 });
                int roll111 = dec111.Register(new StubThrowDice { PlayerId = 1111 });
                int fin111 = dec111.Register(new StubFinish());
                var r111 = ReplayEvaluator.EvaluateBytes("v12-r4-h10",
                    ConcatFrames(MakeFrame(1003, run111), MakeFrame(1040, burn111), MakeFrame(1015, r2_111), MakeFrame(1026, act111), MakeFrame(5022, roll111), MakeFrame(1016, fin111)),
                    dec111, catV12);
                var phM111 = r111.MechanicAudit.Mechanics["phoenix1053"];
                if (phM111.Unresolved < 1 || phM111.Mismatches < 1 ||
                    (phM111.SubMatches.TryGetValue("halfHpCrossing", out long hc111) && hc111 > 0))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 111): R4-H10 stale pre-action burn carried across round boundary!");
                    return 1;
                }
            }

            // Test 112 (R4-H11): 64-bit Crane cause 4295071797 ((1L<<32)+104501) MUST NOT earn tpAndDamage;
            // two Phoenixes present + skill 105311 with caster 0 MUST record Unresolved (0 halfHpCrossing)!
            {
                var dec112 = new StubDecoder();
                var p112 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10 } };
                var cr112 = new StubUnit { Id = 1121, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                int run112a = dec112.Register(new StubRunning { Room = new StubRoom { Id = 11201, StartTime = 1700011201, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p112 }, Monsters = new List<StubUnit> { cr112 } } });
                int actCr = dec112.Register(new StubActionStart { PlayerId = 1121 });
                int castCr = dec112.Register(new StubUseEffectCard { PlayerId = 1121, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int cause64 = dec112.Register(new StubAttr
                {
                    PlayerId = 1121, Cause = new StubCause { Id = 4295071797L },
                    EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } }, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } } }
                });
                int rollCr = dec112.Register(new StubThrowDice { PlayerId = 1121 });
                int fin112 = dec112.Register(new StubFinish());
                var r112a = ReplayEvaluator.EvaluateBytes("v12-r4-h11-cr",
                    ConcatFrames(MakeFrame(1003, run112a), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, cause64), MakeFrame(5022, rollCr), MakeFrame(1016, fin112)),
                    dec112, catV12);
                if (r112a.MechanicAudit.Mechanics["crane1045"].Mismatches < 1 ||
                    (r112a.MechanicAudit.Mechanics["crane1045"].SubMatches.TryGetValue("tpAndDamage", out long td112) && td112 > 0))
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 112a): R4-H11 truncated 64-bit cause 4295071797 earned tpAndDamage!");
                    return 1;
                }

                var ph1 = new StubUnit { Id = 1122, Hero = new StubHero { HeroId = 1053, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 52, MaxHp = 100 } };
                var ph2 = new StubUnit { Id = 1123, Hero = new StubHero { HeroId = 1053, MonsterType = 11, NodeId = 3, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 80, MaxHp = 100 } };
                int run112b = dec112.Register(new StubRunning { Room = new StubRoom { Id = 11202, StartTime = 1700011202, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p112 }, Monsters = new List<StubUnit> { ph1, ph2 } } });
                int burnHp = dec112.Register(new StubAttr { PlayerId = 1122, Cause = new StubCause { Id = 105311 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1122, Hp = new StubHp { PlayerId = 1122, RealHp = 46, RealChangeHp = -6, MaxHp = 100 } } } });
                int actPh = dec112.Register(new StubActionStart { PlayerId = 1122 });
                int caster0Gain = dec112.Register(new StubAttr { PlayerId = 0, Cause = new StubCause { Id = 105311 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1122, AddMove = new StubAddMove { PlayerId = 1122, CurrAddMove = 2 } } } });
                int rollPh = dec112.Register(new StubThrowDice { PlayerId = 1122 });
                var r112b = ReplayEvaluator.EvaluateBytes("v12-r4-h11-ph",
                    ConcatFrames(MakeFrame(1003, run112b), MakeFrame(1040, burnHp), MakeFrame(1026, actPh), MakeFrame(1040, caster0Gain), MakeFrame(5022, rollPh), MakeFrame(1016, fin112)),
                    dec112, catV12);
                var phM112 = r112b.MechanicAudit.Mechanics["phoenix1053"];
                if (phM112.Unresolved < 1 || phM112.Mismatches != 0 ||
                    (phM112.SubMatches.TryGetValue("halfHpCrossing", out long hc112) && hc112 > 0))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 112b): R4-H11 caster-0 Phoenix bonus earned halfHpCrossing (unres={phM112.Unresolved}, mis={phM112.Mismatches}).");
                    return 1;
                }
            }

            // Test 113 (R4-H12): Hero 1016 starting a turn directly with 5022 ThrowDice (NO preceding 1026), moving onto a player,
            // and initiating 1007 battle MUST record nonAttackingMonsters Mismatch!
            {
                var dec113 = new StubDecoder();
                var p113 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10 } };
                var bomb113 = new StubUnit { Id = 1131, Hero = new StubHero { HeroId = 1016, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                int run113 = dec113.Register(new StubRunning { Room = new StubRoom { Id = 11301, StartTime = 1700011301, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p113 }, Monsters = new List<StubUnit> { bomb113 } } });
                int rollOnly = dec113.Register(new StubThrowDice { PlayerId = 1131 });
                int mvOnto = dec113.Register(new StubMove { PlayerId = 1131, NodeIds = new[] { 0, 1 }, End = true });
                int bat113 = dec113.Register(new StubBattle { Battle = new StubBattleInner { BattleId = 113001, Attacker = new StubBattleUnit { PlayerId = 1131 }, Defender = new StubBattleUnit { PlayerId = 1 } } });
                int fin113 = dec113.Register(new StubFinish());
                var r113 = ReplayEvaluator.EvaluateBytes("v12-r4-h12",
                    ConcatFrames(MakeFrame(1003, run113), MakeFrame(5022, rollOnly), MakeFrame(5028, mvOnto), MakeFrame(1007, bat113), MakeFrame(1016, fin113)),
                    dec113, catV12);
                if (r113.MechanicAudit.Mechanics["nonAttackingMonsters"].Mismatches < 1)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 113): R4-H12 dice-only 1016 turn missed forbidden battle!");
                    return 1;
                }
            }

            // Test 114 (R4-M9 & R4-M10):
            // - R4-M9: Same unit/hero across snapshots 0 -> 77 -> 78 (78 at CD 2) + no-cast roll => noCastGate Match & 0 mismatches!
            // - R4-M10: Fresh 1018 carrying Crane CD 2 + no-cast roll => noCastGate Match (0 mismatches);
            //           5056 with missing CD key + next-round no-cast roll => Unresolved (0 noCastGate Match, 0 mismatches)!
            {
                var dec114 = new StubDecoder();
                var p114 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10 } };
                var cr0 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, UniqueNum = 0 } };
                var cr77 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, UniqueNum = 77 } };
                var cr78 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, UniqueNum = 78, SkillCds = new Dictionary<int, int> { [104501] = 2 } } };
                int run114 = dec114.Register(new StubRunning { Room = new StubRoom { Id = 11401, StartTime = 1700011401, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p114 }, Monsters = new List<StubUnit> { cr0 } } });
                int snap77 = dec114.Register(new StubSnap { PlayerId = 22, Room = new StubRoom { Id = 11401, StartTime = 1700011401, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p114 }, Monsters = new List<StubUnit> { cr77 } } });
                int snap78 = dec114.Register(new StubSnap { PlayerId = 22, Room = new StubRoom { Id = 11401, StartTime = 1700011401, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p114 }, Monsters = new List<StubUnit> { cr78 } } });
                int roll22 = dec114.Register(new StubThrowDice { PlayerId = 22 });
                int fin114 = dec114.Register(new StubFinish());
                var r114a = ReplayEvaluator.EvaluateBytes("v12-r4-m9",
                    ConcatFrames(MakeFrame(1003, run114), MakeFrame(1113, snap77), MakeFrame(1113, snap78), MakeFrame(5022, roll22), MakeFrame(1016, fin114)),
                    dec114, catV12);
                var crM114a = r114a.MechanicAudit.Mechanics["crane1045"];
                if (crM114a.Mismatches != 0 || !crM114a.SubMatches.TryGetValue("noCastGate", out long nc114a) || nc114a != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 114a): R4-M9 0->77->78 identity chain failed (mis={crM114a.Mismatches}).");
                    return 1;
                }

                // R4-M10a: Fresh 1018 carrying CD 2 -> no-cast roll matches!
                int runEmpty = dec114.Register(new StubRunning { Room = new StubRoom { Id = 11402, StartTime = 1700011402, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p114 }, Monsters = new List<StubUnit>() } });
                int spawnCd2 = dec114.Register(new StubMonsterRefresh { Monster = cr78 });
                int act22 = dec114.Register(new StubActionStart { PlayerId = 22 });
                var r114b = ReplayEvaluator.EvaluateBytes("v12-r4-m10-spawn",
                    ConcatFrames(MakeFrame(1003, runEmpty), MakeFrame(1018, spawnCd2), MakeFrame(1026, act22), MakeFrame(5022, roll22), MakeFrame(1016, fin114)),
                    dec114, catV12);
                if (r114b.MechanicAudit.Mechanics["crane1045"].Mismatches != 0 ||
                    !r114b.MechanicAudit.Mechanics["crane1045"].SubMatches.TryGetValue("noCastGate", out long nc114b) || nc114b != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 114b): R4-M10 fresh 1018 with CD 2 failed (mis={r114b.MechanicAudit.Mechanics["crane1045"].Mismatches}).");
                    return 1;
                }

                // R4-M10b: 5056 with NO cooldown key -> next-round no-cast roll is Unresolved (NOT noCastGate Match)!
                int castNoKey = dec114.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = null });
                int tpOk = dec114.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } }, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } } } });
                int r2_114 = dec114.Register(new StubRoundNotify { Round = 2 });
                var r114c = ReplayEvaluator.EvaluateBytes("v12-r4-m10-nokey",
                    ConcatFrames(MakeFrame(1003, run114), MakeFrame(1026, act22), MakeFrame(5056, castNoKey), MakeFrame(1040, tpOk), MakeFrame(5022, roll22),
                        MakeFrame(1015, r2_114), MakeFrame(1026, act22), MakeFrame(5022, roll22), MakeFrame(1016, fin114)),
                    dec114, catV12);
                var crM114c = r114c.MechanicAudit.Mechanics["crane1045"];
                if (crM114c.Unresolved < 1 || crM114c.Mismatches != 0 ||
                    (crM114c.SubMatches.TryGetValue("noCastGate", out long nc114c) && nc114c > 0))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 114c): R4-M10 unkeyed 5056 earned noCastGate from guessed default (unres={crM114c.Unresolved}, mis={crM114c.Mismatches}).");
                    return 1;
                }
            }

            // Test 115 (R4-M11): Arrive roadblock 1 with End=false; same-turn 1113 retains block 1 but places player at 2;
            // empty End=true 5028 MUST record Unresolved and 0 roadblockForcedStop Matches!
            {
                var dec115 = new StubDecoder();
                var pAt0 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var pAt2 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, BeBornNodeId = 0, Hp = 10 } };
                var rbDict = new Dictionary<int, StubBuffArray> { [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [1] = new StubBuffInfo { UniqueId = 1, BuffId = 210001 } } } };
                int run115 = dec115.Register(new StubRunning { Room = new StubRoom { Id = 11501, StartTime = 1700011501, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rbDict, Players = new List<StubUnit> { pAt0 } } });
                int act115 = dec115.Register(new StubActionStart { PlayerId = 1 });
                int roll115 = dec115.Register(new StubThrowDice { PlayerId = 1 });
                int mvArr = dec115.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = false });
                int snapMoved = dec115.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { Id = 11501, StartTime = 1700011501, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rbDict, Players = new List<StubUnit> { pAt2 } } });
                int mvEmptyEnd = dec115.Register(new StubMove { PlayerId = 1, NodeIds = Array.Empty<int>(), End = true });
                int fin115 = dec115.Register(new StubFinish());
                var r115 = ReplayEvaluator.EvaluateBytes("v12-r4-m11",
                    ConcatFrames(MakeFrame(1003, run115), MakeFrame(1026, act115), MakeFrame(5022, roll115), MakeFrame(5028, mvArr),
                        MakeFrame(1113, snapMoved), MakeFrame(5028, mvEmptyEnd), MakeFrame(1016, fin115)),
                    dec115, catV12);
                var spM115 = r115.MechanicAudit.Mechanics["specialStopsHero"];
                if (spM115.Unresolved < 1 || spM115.Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 115): R4-M11 player-moved snapshot still earned roadblockForcedStop (unres={spM115.Unresolved}, mat={spM115.Matches}).");
                    return 1;
                }
            }

            // Test 116 (R5-H6 & R5-M10): Op=0 empty full buff replacement clears Swallow UID before roll => Mismatch (0 hasteReceipt);
            // signed negative baseline (-2 -> 0 with surviving UID) => hasteReceipt Match!
            {
                var dec116 = new StubDecoder();
                var p116 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 3, BeBornNodeId = 0, Hp = 10 } };
                var sw116 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1043, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                var recPos = new StubUnit { Id = 23, Hero = new StubHero { HeroId = 1003, MonsterType = 11, NodeId = 1, BackNodeId = 0, FrontNodeIds = new[] { 2 }, Hp = 10, AppendMovePoint1 = 0 } };
                int run116 = dec116.Register(new StubRunning { Room = new StubRoom { Id = 11601, StartTime = 1700011601, MapId = 82016, Difficulty = 1, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p116 }, Monsters = new List<StubUnit> { sw116, recPos } } });
                int actSw = dec116.Register(new StubActionStart { PlayerId = 22 });
                int castSw = dec116.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104301, SkillCds = new Dictionary<int, int> { [104301] = 2 } });
                int hstAdd = dec116.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 104301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 23, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 5501, BuffId = 10430101 } }, AddMove = new StubAddMove { PlayerId = 23, CurrAddMove = 2 } } } });
                int op0Empty = dec116.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { Id = 999 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 23, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int rollSw = dec116.Register(new StubThrowDice { PlayerId = 22 });
                int fin116 = dec116.Register(new StubFinish());
                var r116a = ReplayEvaluator.EvaluateBytes("v12-r5-h6",
                    ConcatFrames(MakeFrame(1003, run116), MakeFrame(1026, actSw), MakeFrame(5056, castSw), MakeFrame(1040, hstAdd), MakeFrame(1040, op0Empty), MakeFrame(5022, rollSw), MakeFrame(1016, fin116)),
                    dec116, catV12);
                var swM116a = r116a.MechanicAudit.Mechanics["swallow1043"];
                if (swM116a.Mismatches < 1 || (swM116a.SubMatches.TryGetValue("hasteReceipt", out long hr116a) && hr116a > 0))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 116a): R5-H6 Op=0 empty replace earned hasteReceipt (mis={swM116a.Mismatches}).");
                    return 1;
                }

                var recNeg = new StubUnit { Id = 23, Hero = new StubHero { HeroId = 1003, MonsterType = 11, NodeId = 1, BackNodeId = 0, FrontNodeIds = new[] { 2 }, Hp = 10, AppendMovePoint1 = -2 } };
                int runNeg = dec116.Register(new StubRunning { Room = new StubRoom { Id = 11602, StartTime = 1700011602, MapId = 82016, Difficulty = 1, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p116 }, Monsters = new List<StubUnit> { sw116, recNeg } } });
                int hstNegTo0 = dec116.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 104301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 23, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 5502, BuffId = 10430101 } }, AddMove = new StubAddMove { PlayerId = 23, CurrAddMove = 0 } } } });
                var r116b = ReplayEvaluator.EvaluateBytes("v12-r5-m10",
                    ConcatFrames(MakeFrame(1003, runNeg), MakeFrame(1026, actSw), MakeFrame(5056, castSw), MakeFrame(1040, hstNegTo0), MakeFrame(5022, rollSw), MakeFrame(1016, fin116)),
                    dec116, catV12);
                var swM116b = r116b.MechanicAudit.Mechanics["swallow1043"];
                if (swM116b.Mismatches != 0 || !swM116b.SubMatches.TryGetValue("hasteReceipt", out long hr116b) || hr116b != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 116b): R5-M10 signed -2->0 Swallow contribution rejected (mis={swM116b.Mismatches}).");
                    return 1;
                }
            }

            // Test 117 (R5-H7): Crane at CD 2 omits 5056 but delivers 104501 Place + HP => Mismatch (0 noCastGate)!
            {
                var dec117 = new StubDecoder();
                var p117 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var crCd2 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, SkillCds = new Dictionary<int, int> { [104501] = 2 } } };
                int run117 = dec117.Register(new StubRunning { Room = new StubRoom { Id = 11701, StartTime = 1700011701, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p117 }, Monsters = new List<StubUnit> { crCd2 } } });
                int actCr = dec117.Register(new StubActionStart { PlayerId = 22 });
                int tpNo5056 = dec117.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } }, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } } } });
                int rollCr = dec117.Register(new StubThrowDice { PlayerId = 22 });
                int fin117 = dec117.Register(new StubFinish());
                var r117 = ReplayEvaluator.EvaluateBytes("v12-r5-h7",
                    ConcatFrames(MakeFrame(1003, run117), MakeFrame(1026, actCr), MakeFrame(1040, tpNo5056), MakeFrame(5022, rollCr), MakeFrame(1016, fin117)),
                    dec117, catV12);
                var crM117 = r117.MechanicAudit.Mechanics["crane1045"];
                if (crM117.Mismatches < 1 || (crM117.SubMatches.TryGetValue("noCastGate", out long nc117) && nc117 > 0))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 117): R5-H7 omitted-5056 affirmative 104501 effects earned noCastGate (mis={crM117.Mismatches}).");
                    return 1;
                }
            }

            // Test 118 (R5-H8): Duplicate Place on victim (->3 then ->0) OR extra Place moving caster itself => Mismatch & 0 tpAndDamage!
            {
                var dec118 = new StubDecoder();
                var p118 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var cr118 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                int run118 = dec118.Register(new StubRunning { Room = new StubRoom { Id = 11801, StartTime = 1700011801, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p118 }, Monsters = new List<StubUnit> { cr118 } } });
                int actCr = dec118.Register(new StubActionStart { PlayerId = 22 });
                int castCr = dec118.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int dupPlace = dec118.Register(new StubAttr
                {
                    PlayerId = 22, Cause = new StubCause { Id = 104501 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3 } } },
                        new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } }, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } }
                    }
                });
                int rollCr = dec118.Register(new StubThrowDice { PlayerId = 22 });
                int fin118 = dec118.Register(new StubFinish());
                var r118a = ReplayEvaluator.EvaluateBytes("v12-r5-h8a",
                    ConcatFrames(MakeFrame(1003, run118), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, dupPlace), MakeFrame(5022, rollCr), MakeFrame(1016, fin118)),
                    dec118, catV12);
                var crM118a = r118a.MechanicAudit.Mechanics["crane1045"];
                if (crM118a.Mismatches < 1 || (crM118a.SubMatches.TryGetValue("tpAndDamage", out long td118a) && td118a > 0))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 118a): R5-H8 duplicate Place earned tpAndDamage (mis={crM118a.Mismatches}).");
                    return 1;
                }

                int run118b = dec118.Register(new StubRunning { Room = new StubRoom { Id = 11802, StartTime = 1700011802, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p118 }, Monsters = new List<StubUnit> { cr118 } } });
                int selfPlace = dec118.Register(new StubAttr
                {
                    PlayerId = 22, Cause = new StubCause { Id = 104501 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } }, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } },
                        new StubEffect { PlayerId = 22, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3 } } }
                    }
                });
                var r118b = ReplayEvaluator.EvaluateBytes("v12-r5-h8b",
                    ConcatFrames(MakeFrame(1003, run118b), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, selfPlace), MakeFrame(5022, rollCr), MakeFrame(1016, fin118)),
                    dec118, catV12);
                var crM118b = r118b.MechanicAudit.Mechanics["crane1045"];
                if (crM118b.Mismatches < 1 || (crM118b.SubMatches.TryGetValue("tpAndDamage", out long td118b) && td118b > 0))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 118b): R5-H8 caster Place earned tpAndDamage (mis={crM118b.Mismatches}).");
                    return 1;
                }
            }

            // Test 119 (R5-H9): Invulnerable victim (1071101) taking -2 damage (10->8) MUST Mismatch (0 tpAndDamage)!
            {
                var dec119 = new StubDecoder();
                var pInvuln = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 701, BuffId = 1071101 } } } };
                var cr119 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10 } };
                int run119 = dec119.Register(new StubRunning { Room = new StubRoom { Id = 11901, StartTime = 1700011901, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { pInvuln }, Monsters = new List<StubUnit> { cr119 } } });
                int actCr = dec119.Register(new StubActionStart { PlayerId = 22 });
                int castCr = dec119.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int badDmg = dec119.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } }, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } } } });
                int rollCr = dec119.Register(new StubThrowDice { PlayerId = 22 });
                int fin119 = dec119.Register(new StubFinish());
                var r119 = ReplayEvaluator.EvaluateBytes("v12-r5-h9",
                    ConcatFrames(MakeFrame(1003, run119), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, badDmg), MakeFrame(5022, rollCr), MakeFrame(1016, fin119)),
                    dec119, catV12);
                var crM119 = r119.MechanicAudit.Mechanics["crane1045"];
                if (crM119.Mismatches < 1 || (crM119.SubMatches.TryGetValue("tpAndDamage", out long td119) && td119 > 0))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 119): R5-H9 invulnerable victim taking -2 earned tpAndDamage (mis={crM119.Mismatches}).");
                    return 1;
                }
            }

            // Test 120 (R5-H10): Caster-0 burn (with two Phoenixes) OR retired passive UID 991 with caster 0 => Unresolved & 0 halfHpCrossing!
            {
                var dec120 = new StubDecoder();
                var p120 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 3, BeBornNodeId = 0, Hp = 10 } };
                var phA = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1053, MonsterType = 10, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 52, MaxHp = 100, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 991, BuffId = 10531101 } } } };
                var phB = new StubUnit { Id = 23, Hero = new StubHero { HeroId = 1053, MonsterType = 10, NodeId = 1, BackNodeId = 0, FrontNodeIds = new[] { 2 }, Hp = 80, MaxHp = 100 } };
                int run120a = dec120.Register(new StubRunning { Room = new StubRoom { Id = 12001, StartTime = 1700012001, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p120 }, Monsters = new List<StubUnit> { phA, phB } } });
                int burnC0 = dec120.Register(new StubAttr { PlayerId = 0, Cause = new StubCause { Id = 105311 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 22, Hp = new StubHp { PlayerId = 22, ChangeHp = -6, RealChangeHp = -6, CurrHp = 46, RealHp = 46, MaxHp = 100 } } } });
                int actPh = dec120.Register(new StubActionStart { PlayerId = 22 });
                int gainId = dec120.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 105311 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 22, AddMove = new StubAddMove { PlayerId = 22, CurrAddMove = 2 } } } });
                int rollPh = dec120.Register(new StubThrowDice { PlayerId = 22 });
                int fin120 = dec120.Register(new StubFinish());
                var r120a = ReplayEvaluator.EvaluateBytes("v12-r5-h10a",
                    ConcatFrames(MakeFrame(1003, run120a), MakeFrame(1040, burnC0), MakeFrame(1026, actPh), MakeFrame(1040, gainId), MakeFrame(5022, rollPh), MakeFrame(1016, fin120)),
                    dec120, catV12);
                var phM120a = r120a.MechanicAudit.Mechanics["phoenix1053"];
                if (phM120a.Unresolved < 1 || (phM120a.SubMatches.TryGetValue("halfHpCrossing", out long hc120a) && hc120a > 0))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 120a): R5-H10 caster-0 burn earned halfHpCrossing (unres={phM120a.Unresolved}).");
                    return 1;
                }

                int run120b = dec120.Register(new StubRunning { Room = new StubRoom { Id = 12002, StartTime = 1700012002, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p120 }, Monsters = new List<StubUnit> { phA } } });
                int rem991 = dec120.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 777 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 22, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 991, BuffId = 10531101 } } } } });
                int burnOk = dec120.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 105311 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 22, Hp = new StubHp { PlayerId = 22, ChangeHp = -6, RealChangeHp = -6, CurrHp = 46, RealHp = 46, MaxHp = 100 } } } });
                int gainRetired = dec120.Register(new StubAttr { PlayerId = 0, Cause = new StubCause { S = 7, Id = 991 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 22, AddMove = new StubAddMove { PlayerId = 22, CurrAddMove = 2 } } } });
                var r120b = ReplayEvaluator.EvaluateBytes("v12-r5-h10b",
                    ConcatFrames(MakeFrame(1003, run120b), MakeFrame(1040, rem991), MakeFrame(1040, burnOk), MakeFrame(1026, actPh), MakeFrame(1040, gainRetired), MakeFrame(5022, rollPh), MakeFrame(1016, fin120)),
                    dec120, catV12);
                var phM120b = r120b.MechanicAudit.Mechanics["phoenix1053"];
                if (phM120b.Unresolved < 1 || (phM120b.SubMatches.TryGetValue("halfHpCrossing", out long hc120b) && hc120b > 0))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 120b): R5-H10 retired passive UID 991 earned halfHpCrossing (unres={phM120b.Unresolved}).");
                    return 1;
                }
            }

            // Test 121 (R5-H11): Promoted Phoenix crossing (inc 77) replaced via 1018 (inc 78 at 90/100 HP) => Unresolved & 0 halfHpCrossing!
            {
                var dec121 = new StubDecoder();
                var p121 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 3, BeBornNodeId = 0, Hp = 10 } };
                var ph77 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1053, MonsterType = 10, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 52, MaxHp = 100, UniqueNum = 77 } };
                var ph78 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1053, MonsterType = 10, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 90, MaxHp = 100, UniqueNum = 78 } };
                int run121 = dec121.Register(new StubRunning { Room = new StubRoom { Id = 12101, StartTime = 1700012101, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p121 }, Monsters = new List<StubUnit> { ph77 } } });
                int burn77 = dec121.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 105311 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 22, Hp = new StubHp { PlayerId = 22, ChangeHp = -6, RealChangeHp = -6, CurrHp = 46, RealHp = 46, MaxHp = 100 } } } });
                int act22 = dec121.Register(new StubActionStart { PlayerId = 22 });
                int repl78 = dec121.Register(new StubMonsterRefresh { Monster = ph78 });
                int gain78 = dec121.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 105311 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 22, AddMove = new StubAddMove { PlayerId = 22, CurrAddMove = 2 } } } });
                int roll22 = dec121.Register(new StubThrowDice { PlayerId = 22 });
                int fin121 = dec121.Register(new StubFinish());
                var r121 = ReplayEvaluator.EvaluateBytes("v12-r5-h11",
                    ConcatFrames(MakeFrame(1003, run121), MakeFrame(1040, burn77), MakeFrame(1026, act22), MakeFrame(1018, repl78), MakeFrame(1040, gain78), MakeFrame(5022, roll22), MakeFrame(1016, fin121)),
                    dec121, catV12);
                var phM121 = r121.MechanicAudit.Mechanics["phoenix1053"];
                if (phM121.Unresolved < 1 || (phM121.SubMatches.TryGetValue("halfHpCrossing", out long hc121) && hc121 > 0))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 121): R5-H11 replaced Phoenix earned halfHpCrossing (unres={phM121.Unresolved}).");
                    return 1;
                }
            }

            // Test 122 (R5-H12 & R5-M8):
            // - R5-H12: Player on filling station 2 + 1115 death + unnumbered 5078 => Unresolved & 0 fillingStationStop!
            // - R5-M8: Arrive roadblock 1 with End=false + 1115 death + same-turn 1113 alive on 1 + empty End=true => Unresolved & 0 roadblockForcedStop!
            {
                var dec122 = new StubDecoder();
                var pOn2 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, BeBornNodeId = 0, Hp = 10 } };
                int run122a = dec122.Register(new StubRunning { Room = new StubRoom { Id = 12201, StartTime = 1700012201, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { pOn2 } } });
                int die1 = dec122.Register(new StubDie { PlayerId = 1 });
                int sc1 = dec122.Register(new StubStopOrContinue { PlayerId = 1 });
                int fin122 = dec122.Register(new StubFinish());
                var r122a = ReplayEvaluator.EvaluateBytes("v12-r5-h12",
                    ConcatFrames(MakeFrame(1003, run122a), MakeFrame(1115, die1), MakeFrame(5078, sc1), MakeFrame(1016, fin122)),
                    dec122, catV12);
                var spM122a = r122a.MechanicAudit.Mechanics["specialStopsHero"];
                if (spM122a.Unresolved < 1 || spM122a.Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 122a): R5-H12 dead unanchored 5078 earned fillingStationStop (mat={spM122a.Matches}).");
                    return 1;
                }

                var pAt0 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10 } };
                var pAlive1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10 } };
                var rbDict = new Dictionary<int, StubBuffArray> { [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [1] = new StubBuffInfo { UniqueId = 1, BuffId = 210001 } } } };
                int run122b = dec122.Register(new StubRunning { Room = new StubRoom { Id = 12202, StartTime = 1700012202, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rbDict, Players = new List<StubUnit> { pAt0 } } });
                int act1 = dec122.Register(new StubActionStart { PlayerId = 1 });
                int roll1 = dec122.Register(new StubThrowDice { PlayerId = 1 });
                int mvArr = dec122.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = false });
                int snapAlive1 = dec122.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { Id = 12202, StartTime = 1700012202, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rbDict, Players = new List<StubUnit> { pAlive1 } } });
                int mvEnd = dec122.Register(new StubMove { PlayerId = 1, NodeIds = Array.Empty<int>(), End = true });
                var r122b = ReplayEvaluator.EvaluateBytes("v12-r5-m8",
                    ConcatFrames(MakeFrame(1003, run122b), MakeFrame(1026, act1), MakeFrame(5022, roll1), MakeFrame(5028, mvArr),
                        MakeFrame(1115, die1), MakeFrame(1113, snapAlive1), MakeFrame(5028, mvEnd), MakeFrame(1016, fin122)),
                    dec122, catV12);
                var spM122b = r122b.MechanicAudit.Mechanics["specialStopsHero"];
                if (spM122b.Unresolved < 1 || spM122b.Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 122b): R5-M8 death-interrupted roadblock arrival earned roadblockForcedStop (mat={spM122b.Matches}).");
                    return 1;
                }
            }

            // Test 123 (R5-M5): Snapshot default-identity Crane at CD 0 + 1018 differing ONLY in explicit CD 2 => noCastGate Match (0 mismatches)!
            {
                var dec123 = new StubDecoder();
                var p123 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10 } };
                var crDef0 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, MaxHp = 10, MonsterIndex = 0, UniqueNum = 0 } };
                var crDef2 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, MaxHp = 10, MonsterIndex = 0, UniqueNum = 0, SkillCds = new Dictionary<int, int> { [104501] = 2 } } };
                int run123 = dec123.Register(new StubRunning { Room = new StubRoom { Id = 12301, StartTime = 1700012301, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p123 }, Monsters = new List<StubUnit> { crDef0 } } });
                int sp2 = dec123.Register(new StubMonsterRefresh { Monster = crDef2 });
                int act22 = dec123.Register(new StubActionStart { PlayerId = 22 });
                int roll22 = dec123.Register(new StubThrowDice { PlayerId = 22 });
                int fin123 = dec123.Register(new StubFinish());
                var r123 = ReplayEvaluator.EvaluateBytes("v12-r5-m5",
                    ConcatFrames(MakeFrame(1003, run123), MakeFrame(1018, sp2), MakeFrame(1026, act22), MakeFrame(5022, roll22), MakeFrame(1016, fin123)),
                    dec123, catV12);
                var crM123 = r123.MechanicAudit.Mechanics["crane1045"];
                if (crM123.Mismatches != 0 || !crM123.SubMatches.TryGetValue("noCastGate", out long nc123) || nc123 != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 123): R5-M5 CD-only 1018 update discarded as duplicate (mis={crM123.Mismatches}).");
                    return 1;
                }
            }

            // Test 124 (R6-H4): Post-roll identified 104501 effects invalidate noCastGate & withhold teleport; pre-roll caster-0 104501 keeps noCastGate unresolved!
            {
                var dec124 = new StubDecoder();
                var p124 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var crCd2 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, MaxHp = 10, SkillCds = new Dictionary<int, int> { [104501] = 2 } } };
                int run124a = dec124.Register(new StubRunning { Room = new StubRoom { Id = 12401, StartTime = 1700012401, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p124 }, Monsters = new List<StubUnit> { crCd2 } } });
                int act22 = dec124.Register(new StubActionStart { PlayerId = 22 });
                int roll22 = dec124.Register(new StubThrowDice { PlayerId = 22 });
                int postRollTp = dec124.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } }, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } } } });
                int fin124 = dec124.Register(new StubFinish());
                var r124a = ReplayEvaluator.EvaluateBytes("v12-r6-h4a",
                    ConcatFrames(MakeFrame(1003, run124a), MakeFrame(1026, act22), MakeFrame(5022, roll22), MakeFrame(1040, postRollTp), MakeFrame(1016, fin124)),
                    dec124, catV12);
                var crM124a = r124a.MechanicAudit.Mechanics["crane1045"];
                if (crM124a.Mismatches < 1 || crM124a.Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 124a): R6-H4 post-roll 104501 earned credit (mat={crM124a.Matches}, mis={crM124a.Mismatches}).");
                    return 1;
                }

                int run124b = dec124.Register(new StubRunning { Room = new StubRoom { Id = 12402, StartTime = 1700012402, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p124 }, Monsters = new List<StubUnit> { crCd2 } } });
                int preRollC0 = dec124.Register(new StubAttr { PlayerId = 0, Cause = new StubCause { Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } }, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } } } });
                var r124b = ReplayEvaluator.EvaluateBytes("v12-r6-h4b",
                    ConcatFrames(MakeFrame(1003, run124b), MakeFrame(1026, act22), MakeFrame(1040, preRollC0), MakeFrame(5022, roll22), MakeFrame(1016, fin124)),
                    dec124, catV12);
                var crM124b = r124b.MechanicAudit.Mechanics["crane1045"];
                if (crM124b.Unresolved < 1 || crM124b.Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 124b): R6-H4 unattributed 104501 earned noCastGate (mat={crM124b.Matches}, unres={crM124b.Unresolved}).");
                    return 1;
                }
            }

            // Test 125 (R6-H5 + v1.3 empirical parity): Whetstone <=50%, Crane POST-teleport Nancy dist > 2 vs <= 2, and Berserk 2000801 (+1)!
            {
                var cases125 = new (string Label, int PlayerNode, int StartHp, int MaxHp, Dictionary<int, object> Buffs, int ValidLoss)[]
                {
                    ("whetstone-5008201-50pct", 1, 5, 10, new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 801, BuffId = 5008201 } }, 1),
                    ("firewall-1201202-postTpDist3", 1, 10, 10, new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 801, BuffId = 1201202 }, [2] = new StubBuffInfo { UniqueId = 802, BuffId = 1201301 } }, 1),
                    ("berserk-2000801-vuln", 1, 10, 10, new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 803, BuffId = 2000801 } }, 3)
                };
                foreach (var (label, playerNode, startHp, maxHp, buffs, validLoss) in cases125)
                {
                    var dec125 = new StubDecoder();
                    var pMod = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 120, NodeId = playerNode, BeBornNodeId = 3, Hp = startHp, MaxHp = maxHp, Buffs = buffs } };
                    var cr125 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, MaxHp = 10 } };
                    int runBad = dec125.Register(new StubRunning { Room = new StubRoom { Id = 12501, StartTime = 1700012501, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { pMod }, Monsters = new List<StubUnit> { cr125 } } });
                    int act22 = dec125.Register(new StubActionStart { PlayerId = 22 });
                    int cast22 = dec125.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                    int nomDmg = dec125.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3 } }, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = startHp - 2, RealHp = startHp - 2, MaxHp = maxHp } } } });
                    int roll22 = dec125.Register(new StubThrowDice { PlayerId = 22 });
                    int fin125 = dec125.Register(new StubFinish());
                    var rBad = ReplayEvaluator.EvaluateBytes("v12-r6-h5-bad",
                        ConcatFrames(MakeFrame(1003, runBad), MakeFrame(1026, act22), MakeFrame(5056, cast22), MakeFrame(1040, nomDmg), MakeFrame(5022, roll22), MakeFrame(1016, fin125)),
                        dec125, catV12);
                    var crBad = rBad.MechanicAudit.Mechanics["crane1045"];
                    if (crBad.Mismatches < 1 || (crBad.SubMatches.TryGetValue("tpAndDamage", out long tdBad) && tdBad > 0))
                    {
                        Console.Error.WriteLine($"SELF-TEST FAILED (Test 125): R6-H5 nominal -2 accepted under {label}.");
                        return 1;
                    }

                    int runGood = dec125.Register(new StubRunning { Room = new StubRoom { Id = 12502, StartTime = 1700012502, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { pMod }, Monsters = new List<StubUnit> { cr125 } } });
                    int okDmg = dec125.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3 } }, Hp = new StubHp { PlayerId = 1, ChangeHp = -validLoss, RealChangeHp = -validLoss, CurrHp = startHp - validLoss, RealHp = startHp - validLoss, MaxHp = maxHp } } } });
                    var rGood = ReplayEvaluator.EvaluateBytes("v12-r6-h5-good",
                        ConcatFrames(MakeFrame(1003, runGood), MakeFrame(1026, act22), MakeFrame(5056, cast22), MakeFrame(1040, okDmg), MakeFrame(5022, roll22), MakeFrame(1016, fin125)),
                        dec125, catV12);
                    var crGood = rGood.MechanicAudit.Mechanics["crane1045"];
                    if (crGood.Mismatches != 0 || !crGood.SubMatches.TryGetValue("tpAndDamage", out long tdGood) || tdGood != 1)
                    {
                        Console.Error.WriteLine($"SELF-TEST FAILED (Test 125): R6-H5 valid -{validLoss} rejected under {label}.");
                        return 1;
                    }
                }

                // Also verify Nancy starting at dist == 3 but teleported to Born == 0 (post-TP dist == 0 <= 2) takes nominal -2 (NO -1 reduction)!
                var dec125c = new StubDecoder();
                var pNancyClose = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 120, NodeId = 3, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 801, BuffId = 1201202 }, [2] = new StubBuffInfo { UniqueId = 802, BuffId = 1201301 } } } };
                var pOtherBorn3 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 3, BeBornNodeId = 3, Hp = 10, MaxHp = 10 } };
                var cr125c = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, MaxHp = 10 } };
                int runClose = dec125c.Register(new StubRunning { Room = new StubRoom { Id = 12503, StartTime = 1700012503, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { pNancyClose, pOtherBorn3 }, Monsters = new List<StubUnit> { cr125c } } });
                int actC = dec125c.Register(new StubActionStart { PlayerId = 22 });
                int castC = dec125c.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int dmg2 = dec125c.Register(new StubAttr
                {
                    PlayerId = 22, Cause = new StubCause { Id = 104501 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } }, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } },
                        new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3 } }, Hp = new StubHp { PlayerId = 2, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } }
                    }
                });
                int rollC = dec125c.Register(new StubThrowDice { PlayerId = 22 });
                int finC = dec125c.Register(new StubFinish());
                var rClose = ReplayEvaluator.EvaluateBytes("v13-nancy-posttp-close",
                    ConcatFrames(MakeFrame(1003, runClose), MakeFrame(1026, actC), MakeFrame(5056, castC), MakeFrame(1040, dmg2), MakeFrame(5022, rollC), MakeFrame(1016, finC)),
                    dec125c, catV12);
                if (rClose.MechanicAudit.Mechanics["crane1045"].Mismatches != 0 ||
                    !rClose.MechanicAudit.Mechanics["crane1045"].SubMatches.TryGetValue("tpAndDamage", out long tdC) || tdC != 2)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 125c): Nancy post-TP dist 0 (<=2) should take nominal -2 (mis={rClose.MechanicAudit.Mechanics["crane1045"].Mismatches}).");
                    return 1;
                }
            }

            // Test 126 (R6-H6 & R6-H7): Phoenix caster/UID conflict rejected; nested Hp.PlayerId & AddMove.PlayerId resolved identically to ApplyAttr!
            {
                var dec126 = new StubDecoder();
                var p126 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 3, BeBornNodeId = 0, Hp = 60, MaxHp = 100 } };
                var ph22 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1053, MonsterType = 10, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 52, MaxHp = 100, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 991, BuffId = 10531101 } } } };
                var ph23 = new StubUnit { Id = 23, Hero = new StubHero { HeroId = 1053, MonsterType = 10, NodeId = 1, BackNodeId = 0, FrontNodeIds = new[] { 2 }, Hp = 80, MaxHp = 100 } };
                int run126 = dec126.Register(new StubRunning { Room = new StubRoom { Id = 12601, StartTime = 1700012601, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p126 }, Monsters = new List<StubUnit> { ph22, ph23 } } });
                int burnConf = dec126.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { S = 7, Id = 991 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 22, Hp = new StubHp { PlayerId = 22, ChangeHp = -6, RealChangeHp = -6, CurrHp = 46, RealHp = 46, MaxHp = 100 } } } });
                int burnOk = dec126.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 7, Id = 991 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 22, Hp = new StubHp { PlayerId = 22, ChangeHp = -6, RealChangeHp = -6, CurrHp = 46, RealHp = 46, MaxHp = 100 } } } });
                int gainConf = dec126.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { S = 7, Id = 991 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 22, AddMove = new StubAddMove { PlayerId = 22, CurrAddMove = 2 } } } });
                int gainOk = dec126.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 7, Id = 991 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 22, AddMove = new StubAddMove { PlayerId = 22, CurrAddMove = 2 } } } });
                int act22 = dec126.Register(new StubActionStart { PlayerId = 22 });
                int roll22 = dec126.Register(new StubThrowDice { PlayerId = 22 });
                int fin126 = dec126.Register(new StubFinish());

                var r126a = ReplayEvaluator.EvaluateBytes("v12-r6-h6a",
                    ConcatFrames(MakeFrame(1003, run126), MakeFrame(1040, burnConf), MakeFrame(1026, act22), MakeFrame(1040, gainOk), MakeFrame(5022, roll22), MakeFrame(1016, fin126)),
                    dec126, catV12);
                var r126b = ReplayEvaluator.EvaluateBytes("v12-r6-h6b",
                    ConcatFrames(MakeFrame(1003, run126), MakeFrame(1040, burnOk), MakeFrame(1026, act22), MakeFrame(1040, gainConf), MakeFrame(5022, roll22), MakeFrame(1016, fin126)),
                    dec126, catV12);
                if (r126a.MechanicAudit.Mechanics["phoenix1053"].Mismatches < 1 || r126a.MechanicAudit.Mechanics["phoenix1053"].Matches != 0 ||
                    r126b.MechanicAudit.Mechanics["phoenix1053"].Mismatches < 1 || r126b.MechanicAudit.Mechanics["phoenix1053"].Matches != 0)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 126a): R6-H6 cross-Phoenix caster/UID conflict earned credit.");
                    return 1;
                }

                int burnNested22 = dec126.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 7, Id = 991 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 22, ChangeHp = -6, RealChangeHp = -6, CurrHp = 46, RealHp = 46, MaxHp = 100 } } } });
                int gainNested22 = dec126.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 7, Id = 991 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, AddMove = new StubAddMove { PlayerId = 22, CurrAddMove = 2 } } } });
                var r126c = ReplayEvaluator.EvaluateBytes("v12-r6-h7-ok",
                    ConcatFrames(MakeFrame(1003, run126), MakeFrame(1040, burnNested22), MakeFrame(1026, act22), MakeFrame(1040, gainNested22), MakeFrame(5022, roll22), MakeFrame(1016, fin126)),
                    dec126, catV12);
                var ph126c = r126c.MechanicAudit.Mechanics["phoenix1053"];
                if (ph126c.Mismatches != 0 || !ph126c.SubMatches.TryGetValue("halfHpCrossing", out long hc126c) || hc126c != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 126b): R6-H7 valid nested Phoenix Hp/AddMove rejected (mis={ph126c.Mismatches}).");
                    return 1;
                }

                int burnRevToP1 = dec126.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 7, Id = 991 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 22, Hp = new StubHp { PlayerId = 1, ChangeHp = -6, RealChangeHp = -6, CurrHp = 54, RealHp = 54, MaxHp = 100 } } } });
                var r126d = ReplayEvaluator.EvaluateBytes("v12-r6-h7-rev",
                    ConcatFrames(MakeFrame(1003, run126), MakeFrame(1040, burnRevToP1), MakeFrame(1026, act22), MakeFrame(1040, gainOk), MakeFrame(5022, roll22), MakeFrame(1016, fin126)),
                    dec126, catV12);
                if (r126d.MechanicAudit.Mechanics["phoenix1053"].Mismatches < 1 || r126d.MechanicAudit.Mechanics["phoenix1053"].Matches != 0)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 126c): R6-H7 reversed nested burn targeting Player 1 earned Phoenix credit.");
                    return 1;
                }

                // AoE passive 10531101 burn hitting a non-Phoenix unit alongside Phoenix's own self-burn (caster == owner == 22) produces 0 false mismatches!
                int burnAoeAndSelf = dec126.Register(new StubAttr
                {
                    PlayerId = 22,
                    Cause = new StubCause { S = 7, Id = 991 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 58, RealHp = 58, MaxHp = 100 } },
                        new StubEffect { PlayerId = 22, Hp = new StubHp { PlayerId = 22, ChangeHp = -6, RealChangeHp = -6, CurrHp = 46, RealHp = 46, MaxHp = 100 } }
                    }
                });
                var r126e = ReplayEvaluator.EvaluateBytes("v12-r6-h6-aoe-ok",
                    ConcatFrames(MakeFrame(1003, run126), MakeFrame(1040, burnAoeAndSelf), MakeFrame(1026, act22), MakeFrame(1040, gainOk), MakeFrame(5022, roll22), MakeFrame(1016, fin126)),
                    dec126, catV12);
                var ph126e = r126e.MechanicAudit.Mechanics["phoenix1053"];
                if (ph126e.Mismatches != 0 || !ph126e.SubMatches.TryGetValue("halfHpCrossing", out long hc126e) || hc126e != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 126d): Phoenix AoE passive burn alongside self-burn failed (mis={ph126e.Mismatches}).");
                    return 1;
                }
            }

            // Test 127 (R6-H8 & R6-H9): Zero-hop 5028 [2] does not open fillingStationStop; dead mover single terminal 5028 [0,1] does not earn roadblockForcedStop!
            {
                var dec127 = new StubDecoder();
                var pOn2 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                int run127a = dec127.Register(new StubRunning { Room = new StubRoom { Id = 12701, StartTime = 1700012701, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { pOn2 } } });
                int act1 = dec127.Register(new StubActionStart { PlayerId = 1 });
                int roll1 = dec127.Register(new StubThrowDice { PlayerId = 1 });
                int mvZeroHop = dec127.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 2 }, End = false });
                int sc1 = dec127.Register(new StubStopOrContinue { PlayerId = 1 });
                int fin127 = dec127.Register(new StubFinish());
                var r127a = ReplayEvaluator.EvaluateBytes("v12-r6-h8",
                    ConcatFrames(MakeFrame(1003, run127a), MakeFrame(1026, act1), MakeFrame(5022, roll1), MakeFrame(5028, mvZeroHop), MakeFrame(5078, sc1), MakeFrame(1016, fin127)),
                    dec127, catV12);
                var sp127a = r127a.MechanicAudit.Mechanics["specialStopsHero"];
                if (sp127a.Matches != 0 || sp127a.Unresolved < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 127a): R6-H8 zero-hop 5028 earned fillingStationStop (mat={sp127a.Matches}, unres={sp127a.Unresolved}).");
                    return 1;
                }

                var pAt0 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var rbDict = new Dictionary<int, StubBuffArray> { [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [1] = new StubBuffInfo { UniqueId = 1, BuffId = 210001 } } } };
                int run127b = dec127.Register(new StubRunning { Room = new StubRoom { Id = 12702, StartTime = 1700012702, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rbDict, Players = new List<StubUnit> { pAt0 } } });
                int die1 = dec127.Register(new StubDie { PlayerId = 1 });
                int mvTerm = dec127.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = true });
                var r127b = ReplayEvaluator.EvaluateBytes("v12-r6-h9",
                    ConcatFrames(MakeFrame(1003, run127b), MakeFrame(1026, act1), MakeFrame(5022, roll1), MakeFrame(1115, die1), MakeFrame(5028, mvTerm), MakeFrame(1016, fin127)),
                    dec127, catV12);
                var sp127b = r127b.MechanicAudit.Mechanics["specialStopsHero"];
                if (sp127b.Matches != 0 || sp127b.Unresolved < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 127b): R6-H9 dead mover terminal 5028 earned roadblockForcedStop (mat={sp127b.Matches}, unres={sp127b.Unresolved}).");
                    return 1;
                }
            }

            // Test 128 (R6-H10): Friendly MonsterType=30 HeroId 1048 initiating 1007 battle records nonAttackingMonsters mismatch; peaceful pass matches!
            {
                var dec128 = new StubDecoder();
                var p128 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var f1048 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1048, MonsterType = 30, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, MaxHp = 10 } };
                int run128 = dec128.Register(new StubRunning { Room = new StubRoom { Id = 12801, StartTime = 1700012801, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p128 }, Monsters = new List<StubUnit> { f1048 } } });
                int act22 = dec128.Register(new StubActionStart { PlayerId = 22 });
                int roll22 = dec128.Register(new StubThrowDice { PlayerId = 22 });
                int mvOnto = dec128.Register(new StubMove { PlayerId = 22, NodeIds = new[] { 0, 1 }, End = true });
                int bat22 = dec128.Register(new StubBattle { Battle = new StubBattleInner { BattleId = 128001, Attacker = new StubBattleUnit { PlayerId = 22 }, Defender = new StubBattleUnit { PlayerId = 1 } } });
                int fin128 = dec128.Register(new StubFinish());
                var r128a = ReplayEvaluator.EvaluateBytes("v12-r6-h10a",
                    ConcatFrames(MakeFrame(1003, run128), MakeFrame(1026, act22), MakeFrame(5022, roll22), MakeFrame(5028, mvOnto), MakeFrame(1007, bat22), MakeFrame(1016, fin128)),
                    dec128, catV12);
                var na128a = r128a.MechanicAudit.Mechanics["nonAttackingMonsters"];
                if (na128a.Mismatches != 1 || na128a.Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 128a): R6-H10 friendly 1048 attack did not record mismatch (mis={na128a.Mismatches}).");
                    return 1;
                }

                var r128b = ReplayEvaluator.EvaluateBytes("v12-r6-h10b",
                    ConcatFrames(MakeFrame(1003, run128), MakeFrame(1026, act22), MakeFrame(5022, roll22), MakeFrame(5028, mvOnto), MakeFrame(1016, fin128)),
                    dec128, catV12);
                var na128b = r128b.MechanicAudit.Mechanics["nonAttackingMonsters"];
                if (na128b.Mismatches != 0 || na128b.Matches != 1 || r128b.MechanicAudit.Mechanics["lonely1048"].Mismatches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 128b): R6-H10 friendly 1048 peaceful encounter failed (mat={na128b.Matches}, mis={na128b.Mismatches}).");
                    return 1;
                }
            }

            // Test 129 (R6-H11, R6-H12, R6-M5): Swallow Op=0 newly installed UID grant, self-AddMove rejection, and 0-delta surviving UID preservation!
            {
                var dec129 = new StubDecoder();
                var p129 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 3, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var sw22 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1043, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 10, MaxHp = 10 } };
                var ally23 = new StubUnit { Id = 23, Hero = new StubHero { HeroId = 1003, MonsterType = 11, NodeId = 1, BackNodeId = 0, FrontNodeIds = new[] { 2 }, Hp = 10, MaxHp = 10 } };
                int run129a = dec129.Register(new StubRunning { Room = new StubRoom { Id = 12901, StartTime = 1700012901, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p129 }, Monsters = new List<StubUnit> { sw22, ally23 } } });
                int act22 = dec129.Register(new StubActionStart { PlayerId = 22 });
                int cast22 = dec129.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104301, SkillCds = new Dictionary<int, int> { [104301] = 2 } });
                int op0Grant = dec129.Register(new StubAttr
                {
                    PlayerId = 22, Cause = new StubCause { Id = 104301 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect
                        {
                            PlayerId = 23,
                            AddMove = new StubAddMove { PlayerId = 23, CurrAddMove = 2 },
                            Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [5501] = new StubBuffInfo { UniqueId = 5501, BuffId = 10430101 } } }
                        }
                    }
                });
                int roll22 = dec129.Register(new StubThrowDice { PlayerId = 22 });
                int fin129 = dec129.Register(new StubFinish());
                var r129a = ReplayEvaluator.EvaluateBytes("v12-r6-h11",
                    ConcatFrames(MakeFrame(1003, run129a), MakeFrame(1026, act22), MakeFrame(5056, cast22), MakeFrame(1040, op0Grant), MakeFrame(5022, roll22), MakeFrame(1016, fin129)),
                    dec129, catV12);
                var swM129a = r129a.MechanicAudit.Mechanics["swallow1043"];
                if (swM129a.Mismatches != 0 || !swM129a.SubMatches.TryGetValue("hasteReceipt", out long hr129a) || hr129a != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 129a): R6-H11 Op=0 Swallow grant rejected (mis={swM129a.Mismatches}).");
                    return 1;
                }

                int selfAmExtra = dec129.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 104301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 22, AddMove = new StubAddMove { PlayerId = 22, CurrAddMove = 2 } } } });
                var r129b = ReplayEvaluator.EvaluateBytes("v12-r6-h12",
                    ConcatFrames(MakeFrame(1003, run129a), MakeFrame(1026, act22), MakeFrame(5056, cast22), MakeFrame(1040, op0Grant), MakeFrame(1040, selfAmExtra), MakeFrame(5022, roll22), MakeFrame(1016, fin129)),
                    dec129, catV12);
                var swM129b = r129b.MechanicAudit.Mechanics["swallow1043"];
                if (swM129b.Mismatches < 1 || swM129b.Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 129b): R6-H12 Swallow self-AddMove earned credit (mat={swM129b.Matches}, mis={swM129b.Mismatches}).");
                    return 1;
                }

                var allyNeg2 = new StubUnit { Id = 23, Hero = new StubHero { HeroId = 1003, MonsterType = 11, NodeId = 1, BackNodeId = 0, FrontNodeIds = new[] { 2 }, Hp = 10, MaxHp = 10 } };
                int run129c = dec129.Register(new StubRunning { Room = new StubRoom { Id = 12903, StartTime = 1700012903, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p129 }, Monsters = new List<StubUnit> { sw22, allyNeg2 } } });
                int setNeg2 = dec129.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { Id = 999 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 23, AddMove = new StubAddMove { PlayerId = 23, CurrAddMove = -2 } } } });
                int grantTo0 = dec129.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 104301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 23, AddMove = new StubAddMove { PlayerId = 23, CurrAddMove = 0 }, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 5501, BuffId = 10430101 } } } } });
                int repeat0 = dec129.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { Id = 5501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 23, AddMove = new StubAddMove { PlayerId = 23, CurrAddMove = 0 } } } });
                var r129c = ReplayEvaluator.EvaluateBytes("v12-r6-m5",
                    ConcatFrames(MakeFrame(1003, run129c), MakeFrame(1040, setNeg2), MakeFrame(1026, act22), MakeFrame(5056, cast22), MakeFrame(1040, grantTo0), MakeFrame(1040, repeat0), MakeFrame(5022, roll22), MakeFrame(1016, fin129)),
                    dec129, catV12);
                var swM129c = r129c.MechanicAudit.Mechanics["swallow1043"];
                if (swM129c.Mismatches != 0 || !swM129c.SubMatches.TryGetValue("hasteReceipt", out long hr129c) || hr129c != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 129c): R6-M5 zero-delta surviving UID repeat rejected (mis={swM129c.Mismatches}).");
                    return 1;
                }
            }

            // Test 130 (v1.3 Dynamic FillingStations via 1040 eff.LandTypeChange & 1119 LandTypeChangeS2C):
            {
                var dec130 = new StubDecoder();
                var p130 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                int run130 = dec130.Register(new StubRunning { Room = new StubRoom { Id = 13001, StartTime = 1700013001, MapId = 82016, Difficulty = 1, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p130 } } });
                int ltc1040 = dec130.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { Id = 21027 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, LandTypeChange = new StubLandTypeChange { NodeId = 1, OldLandType = 0, NewLandType = 2 } } } });
                int ltc1119 = dec130.Register(new StubLandTypeChange { NodeId = 3, OldLandType = 1, NewLandType = 2 });
                int actP = dec130.Register(new StubActionStart { PlayerId = 1 });
                int rollP = dec130.Register(new StubThrowDice { PlayerId = 1, MovePoint = 4 });
                int mv1 = dec130.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = false });
                int stop1 = dec130.Register(new StubStopOrContinue { PlayerId = 1 });
                int mv2 = dec130.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 2, 3 }, End = false });
                int stop3 = dec130.Register(new StubStopOrContinue { PlayerId = 1 });
                int fin130 = dec130.Register(new StubFinish());
                var r130 = ReplayEvaluator.EvaluateBytes("v13-dynamic-filling",
                    ConcatFrames(MakeFrame(1003, run130), MakeFrame(1040, ltc1040), MakeFrame(1119, ltc1119),
                        MakeFrame(1026, actP), MakeFrame(5022, rollP), MakeFrame(5028, mv1), MakeFrame(5078, stop1),
                        MakeFrame(5028, mv2), MakeFrame(5078, stop3), MakeFrame(1016, fin130)),
                    dec130, catV12);
                var ss130 = r130.MechanicAudit.Mechanics["specialStopsHero"];
                if (ss130.Mismatches != 0 || !ss130.SubMatches.TryGetValue("fillingStationStop", out long fs130) || fs130 != 2)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 130): dynamic FillingStations not certified (mis={ss130.Mismatches}, sub={string.Join(",", ss130.SubMatches)}).");
                    return 1;
                }
            }

            // Test 131 (v1.3 All 4 Distinct Forced-Stop Buffs + Codex #8 Last-Step Guard):
            {
                var cases131 = new (int BuffId, string ExpectedSubKey)[]
                {
                    (210001, "roadblockForcedStop"),
                    (210101, "reinforcedRoadblockForcedStop"),
                    (1301204, "gourdDrinkForcedStop"),
                    (1301206, "immortalBrewForcedStop")
                };
                foreach (var (buffId, expectedSub) in cases131)
                {
                    var dec131 = new StubDecoder();
                    var p131 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                    int run131 = dec131.Register(new StubRunning { Room = new StubRoom { Id = 13100 + buffId, StartTime = 1700013100, MapId = 82016, Difficulty = 1, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p131 } } });
                    int lb = dec131.Register(new StubLandBuffsS2C { Buffs = new List<StubLandBuffsWrap> { new StubLandBuffsWrap { NodeId = 1, BuffArr = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [1] = new StubBuffInfo { UniqueId = 1, BuffId = buffId } } } } } });
                    int actP = dec131.Register(new StubActionStart { PlayerId = 1 });
                    int rollMore = dec131.Register(new StubThrowDice { PlayerId = 1, MovePoint = 3 });
                    int mvStop = dec131.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = true });
                    int fin131 = dec131.Register(new StubFinish());
                    var rOk = ReplayEvaluator.EvaluateBytes("v13-stop-ok",
                        ConcatFrames(MakeFrame(1003, run131), MakeFrame(1013, lb), MakeFrame(1026, actP), MakeFrame(5022, rollMore), MakeFrame(5028, mvStop), MakeFrame(1016, fin131)),
                        dec131, catV12);
                    var ssOk = rOk.MechanicAudit.Mechanics["specialStopsHero"];
                    if (ssOk.Mismatches != 0 || !ssOk.SubMatches.TryGetValue(expectedSub, out long cntOk) || cntOk != 1)
                    {
                        Console.Error.WriteLine($"SELF-TEST FAILED (Test 131): buff {buffId} expected {expectedSub}=1, got mis={ssOk.Mismatches}, subs={string.Join(",", ssOk.SubMatches)}.");
                        return 1;
                    }

                    // Codex #8 last-step guard: MovePoint == 1 arriving on step 1 MUST NOT credit forced stop!
                    int rollExact1 = dec131.Register(new StubThrowDice { PlayerId = 1, MovePoint = 1 });
                    var rLast = ReplayEvaluator.EvaluateBytes("v13-stop-last",
                        ConcatFrames(MakeFrame(1003, run131), MakeFrame(1013, lb), MakeFrame(1026, actP), MakeFrame(5022, rollExact1), MakeFrame(5028, mvStop), MakeFrame(1016, fin131)),
                        dec131, catV12);
                    if (rLast.MechanicAudit.Mechanics["specialStopsHero"].Matches != 0 || rLast.MechanicAudit.TotalMismatches != 0)
                    {
                        Console.Error.WriteLine($"SELF-TEST FAILED (Test 131-last): Codex #8 last-step arrival credited forced stop for buff {buffId}.");
                        return 1;
                    }
                }
            }

            // Test 132 (v1.3 Gate 5 Gawu 1071 60% HP boundary + pre-1026 passive + 1073->1071 chain):
            {
                var dec132 = new StubDecoder();
                var p1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var g84 = new StubUnit { Id = 71, Hero = new StubHero { HeroId = 1071, MonsterType = 10, NodeId = 0, Hp = 84, MaxHp = 140, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 711, BuffId = 10711301 } } } };
                int run84 = dec132.Register(new StubRunning { Room = new StubRoom { Id = 13201, StartTime = 1700013201, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1 }, Monsters = new List<StubUnit> { g84 } } });
                // Pre-1026 107113 passive fires BEFORE ActionStart!
                int preHit = dec132.Register(new StubAttr { PlayerId = 71, Cause = new StubCause { Id = 107113 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -3, RealChangeHp = -3, CurrHp = 7, RealHp = 7, MaxHp = 10 } } } });
                int act71 = dec132.Register(new StubActionStart { PlayerId = 71 });
                int rollG71 = dec132.Register(new StubThrowDice { PlayerId = 71 });
                int fin132 = dec132.Register(new StubFinish());
                var r84 = ReplayEvaluator.EvaluateBytes("v13-gawu-84",
                    ConcatFrames(MakeFrame(1003, run84), MakeFrame(1040, preHit), MakeFrame(1026, act71), MakeFrame(5022, rollG71), MakeFrame(1016, fin132)),
                    dec132, catV12);
                var g84Audit = r84.DirectDamageAudit.Skills["gawu1071"];
                if (g84Audit.Mismatches != 0 || !g84Audit.SubMatches.TryGetValue("hitUncondLowHp", out long u84) || u84 != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 132a): 1071 84/140 pre-1026 unconditional hit failed (mis={g84Audit.Mismatches}, subs={string.Join(",", g84Audit.SubMatches)}).");
                    return 1;
                }

                // 85/140 (60.71% > 60%) unmarked MUST NOT damage -> negHighHpUnmarked!
                var g85 = new StubUnit { Id = 71, Hero = new StubHero { HeroId = 1071, MonsterType = 10, NodeId = 0, Hp = 85, MaxHp = 140, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 711, BuffId = 10711301 } } } };
                int run85 = dec132.Register(new StubRunning { Room = new StubRoom { Id = 13202, StartTime = 1700013202, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1 }, Monsters = new List<StubUnit> { g85 } } });
                var r85 = ReplayEvaluator.EvaluateBytes("v13-gawu-85",
                    ConcatFrames(MakeFrame(1003, run85), MakeFrame(1026, act71), MakeFrame(5022, rollG71), MakeFrame(1016, fin132)),
                    dec132, catV12);
                var g85Audit = r85.DirectDamageAudit.Skills["gawu1071"];
                if (g85Audit.Mismatches != 0 || !g85Audit.SubMatches.TryGetValue("negHighHpUnmarked", out long n85) || n85 != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 132b): 1071 85/140 unmarked negative control failed (mis={g85Audit.Mismatches}, subs={string.Join(",", g85Audit.SubMatches)}).");
                    return 1;
                }
            }

            // Test 133 (v1.3 Gate 5 Conditional/Difficulty/Sleep Direct-Damage Skills: 1022 >5, 1038 Diff 0/1, 1004 Sleep/CD, 1026 Hand/Disable):
            {
                var catLine8 = BuildTestCatalog(82012,
                    "{\"id\":0,\"land_type\":1,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":0,\"neighbors\":[0,2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[1,3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[2,4]}," +
                    "{\"id\":4,\"land_type\":0,\"neighbors\":[3,5]}," +
                    "{\"id\":5,\"land_type\":0,\"neighbors\":[4,6]}," +
                    "{\"id\":6,\"land_type\":0,\"neighbors\":[5,7]}," +
                    "{\"id\":7,\"land_type\":0,\"neighbors\":[6]}");
                var dec133 = new StubDecoder();
                var pClose = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 5, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Cards = new List<int> { 1, 2, 3, 4 } } };
                var pFar = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 6, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Cards = new List<int> { 1, 2 }, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 9001, BuffId = 10009 } } } };
                var jelly = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1022, MonsterType = 11, NodeId = 0, Hp = 10, MaxHp = 10 } };
                var omen = new StubUnit { Id = 38, Hero = new StubHero { HeroId = 1038, MonsterType = 11, NodeId = 0, Hp = 10, MaxHp = 10 } };
                var pirate = new StubUnit { Id = 4, Hero = new StubHero { HeroId = 1004, MonsterType = 10, NodeId = 0, Hp = 80, MaxHp = 80 } };
                var azusa = new StubUnit { Id = 26, Hero = new StubHero { HeroId = 1026, MonsterType = 10, NodeId = 4, Hp = 100, MaxHp = 100 } };

                int run133 = dec133.Register(new StubRunning { Room = new StubRoom { Id = 13301, StartTime = 1700013301, MapId = 82012, Difficulty = 0, MapDifficultyId = 82012, Round = 1, PveBossActive = false, Players = new List<StubUnit> { pClose, pFar }, Monsters = new List<StubUnit> { jelly, omen, pirate, azusa } } });
                // 1022 hits pFar (dist=6 > 5) for 3 dmg (ignoring pClose at dist=5)
                int actJ = dec133.Register(new StubActionStart { PlayerId = 22 });
                int castJ = dec133.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 102201, SkillCds = new Dictionary<int, int> { [102201] = 1 } });
                int dmgJ = dec133.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 102201 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, ChangeHp = -3, RealChangeHp = -3, CurrHp = 7, RealHp = 7, MaxHp = 10 } } } });
                int rollJ = dec133.Register(new StubThrowDice { PlayerId = 22 });
                // 1038 Diff 0 does NOT cast -> negDiff0NoCast
                int actO = dec133.Register(new StubActionStart { PlayerId = 38 });
                int rollO = dec133.Register(new StubThrowDice { PlayerId = 38 });
                // 1004 sleeping -> negSleepOrCd; then MapEvent 32004 wakes it!
                int actP = dec133.Register(new StubActionStart { PlayerId = 4 });
                int wakeEvt = dec133.Register(new StubMapEvent { EventId = 32004 });
                // 1026 with pClose (dist=1, hand=4 >= 4) and pFar (dist=2, hand=2 < 4) -> hits pFar only (3 dmg)
                int actA = dec133.Register(new StubActionStart { PlayerId = 26 });
                int castA = dec133.Register(new StubUseEffectCard { PlayerId = 26, UseSkill = true, SkillId = 102601, SkillCds = new Dictionary<int, int> { [102601] = 1 } });
                int dmgA = dec133.Register(new StubAttr { PlayerId = 26, Cause = new StubCause { Id = 102601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, ChangeHp = -3, RealChangeHp = -3, CurrHp = 4, RealHp = 4, MaxHp = 10 } } } });
                int rollA = dec133.Register(new StubThrowDice { PlayerId = 26 });
                // Round 2: 1004 awake hits pClose (highest HP = 10 vs pFar = 4) for 4 dmg with empty SkillCds (omitted key -> CD=3)
                int r2Start = dec133.Register(new StubRoundNotify { Round = 2 });
                int castP = dec133.Register(new StubUseEffectCard { PlayerId = 4, UseSkill = true, SkillId = 100401, SkillCds = new Dictionary<int, int>() });
                int dmgP = dec133.Register(new StubAttr { PlayerId = 4, Cause = new StubCause { Id = 100401 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -4, RealChangeHp = -4, CurrHp = 6, RealHp = 6, MaxHp = 10 } } } });
                int rollP = dec133.Register(new StubThrowDice { PlayerId = 4 });
                // 1026 takes >20 single-hit dmg in Round 2 -> disabled this round -> negHighHandOrDisabled!
                int bigHitA = dec133.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { Id = 999 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 26, Hp = new StubHp { PlayerId = 26, ChangeHp = -25, RealChangeHp = -25, CurrHp = 75, RealHp = 75, MaxHp = 100 } } } });
                int fin133 = dec133.Register(new StubFinish());

                var r133 = ReplayEvaluator.EvaluateBytes("v13-dd-cond",
                    ConcatFrames(MakeFrame(1003, run133),
                        MakeFrame(1026, actJ), MakeFrame(5056, castJ), MakeFrame(1040, dmgJ), MakeFrame(5022, rollJ),
                        MakeFrame(1026, actO), MakeFrame(5022, rollO),
                        MakeFrame(1026, actP), MakeFrame(1055, wakeEvt),
                        MakeFrame(1026, actA), MakeFrame(5056, castA), MakeFrame(1040, dmgA), MakeFrame(5022, rollA),
                        MakeFrame(1015, r2Start),
                        MakeFrame(1026, actP), MakeFrame(5056, castP), MakeFrame(1040, dmgP), MakeFrame(5022, rollP),
                        MakeFrame(1040, bigHitA), MakeFrame(1026, actA), MakeFrame(5022, rollA),
                        MakeFrame(1016, fin133)),
                    dec133, catLine8);
                var dd133 = r133.DirectDamageAudit;
                if (dd133.TotalMismatches != 0 ||
                    !dd133.Skills["jelly1022"].SubMatches.TryGetValue("hitMatch", out long jh) || jh != 1 ||
                    !dd133.Skills["omen1038"].SubMatches.TryGetValue("negDiff0NoCast", out long on) || on != 1 ||
                    !dd133.Skills["pirate1004"].SubMatches.TryGetValue("negSleepOrCd", out long pn) || pn != 1 ||
                    !dd133.Skills["pirate1004"].SubMatches.TryGetValue("hitMatch", out long ph) || ph != 1 ||
                    !dd133.Skills["azusa1026"].SubMatches.TryGetValue("hitMatch", out long ah) || ah != 1 ||
                    !dd133.Skills["azusa1026"].SubMatches.TryGetValue("negHighHandOrDisabled", out long an) || an != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 133): conditional direct-damage audit failed (mis={dd133.TotalMismatches}).");
                    return 1;
                }
            }

            // Test 134 (v1.3 Gate 5 Pinata 1040 pass-through: step 0 safe + step 1..4 1096 hit + unexpected step-0 hit mismatch):
            {
                var dec134 = new StubDecoder();
                var p0 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var p2 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 2, BeBornNodeId = 3, Hp = 10, MaxHp = 10 } };
                var pin = new StubUnit { Id = 40, Hero = new StubHero { HeroId = 1040, MonsterType = 11, NodeId = 0, Hp = 20, MaxHp = 20 } };
                int run134 = dec134.Register(new StubRunning { Room = new StubRoom { Id = 13401, StartTime = 1700013401, MapId = 82016, Difficulty = 1, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p0, p2 }, Monsters = new List<StubUnit> { pin } } });
                int act40 = dec134.Register(new StubActionStart { PlayerId = 40 });
                int roll40 = dec134.Register(new StubThrowDice { PlayerId = 40 });
                int sm40 = dec134.Register(new StubSkillMoveEffect
                {
                    PlayerId = 40,
                    EffectData = new Dictionary<int, StubMoveEffectBucket>
                    {
                        [2] = new StubMoveEffectBucket
                        {
                            Effects = new List<StubAttr>
                            {
                                new StubAttr { PlayerId = 40, Cause = new StubCause { Id = 104011 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } } } }
                            }
                        }
                    }
                });
                int mv40 = dec134.Register(new StubMove { PlayerId = 40, NodeIds = new[] { 0, 1, 2, 3 }, End = true });
                int fin134 = dec134.Register(new StubFinish());
                var r134Ok = ReplayEvaluator.EvaluateBytes("v13-pinata-ok",
                    ConcatFrames(MakeFrame(1003, run134), MakeFrame(1026, act40), MakeFrame(5022, roll40), MakeFrame(1096, sm40), MakeFrame(5028, mv40), MakeFrame(1016, fin134)),
                    dec134, catV12);
                var p134 = r134Ok.DirectDamageAudit.Skills["pinata1040"];
                if (p134.Mismatches != 0 ||
                    !p134.SubMatches.TryGetValue("hitMatch", out long ph134) || ph134 != 1 ||
                    !p134.SubMatches.TryGetValue("negStep0Safe", out long ps134) || ps134 != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 134a): Pinata pass-through failed (mis={p134.Mismatches}, subs={string.Join(",", p134.SubMatches)}).");
                    return 1;
                }

                // Missing 1096 hit on step 2 MUST mismatch!
                var r134Bad = ReplayEvaluator.EvaluateBytes("v13-pinata-miss",
                    ConcatFrames(MakeFrame(1003, run134), MakeFrame(1026, act40), MakeFrame(5022, roll40), MakeFrame(5028, mv40), MakeFrame(1016, fin134)),
                    dec134, catV12);
                if (r134Bad.DirectDamageAudit.Skills["pinata1040"].Mismatches < 1)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 134b): Missing Pinata pass-through damage did not mismatch.");
                    return 1;
                }
            }

            // Test 135 (v1.3 Gate 5 EvaluateGates Pass & Fail):
            {
                var s135 = new CertificationSummary { ReplaysAttempted = 10, ReplaysVerified = 10 };
                PopulatePassingBaseline(s135);
                s135.ProbBins["50%"] = new ProbBin { Opp = 40, SumPred = 20.0, Chosen = 20 };
                s135.DirectDamageAudit.Skills["pirate1004"].RecordMatch("hitMatch");
                s135.DirectDamageAudit.Skills["pirate1004"].RecordMatch("negSleepOrCd");
                s135.DirectDamageAudit.Skills["halberd1010"].RecordMatch("hitMatch");
                s135.DirectDamageAudit.Skills["firecracker1016"].RecordMatch("hitMatch");
                s135.DirectDamageAudit.Skills["jelly1022"].RecordMatch("hitMatch");
                s135.DirectDamageAudit.Skills["jelly1022"].RecordMatch("negInRange5Safe");
                s135.DirectDamageAudit.Skills["azusa1026"].RecordMatch("hitMatch");
                s135.DirectDamageAudit.Skills["azusa1026"].RecordMatch("negHighHandOrDisabled");
                s135.DirectDamageAudit.Skills["loudmouth1031"].RecordMatch("hitMatch");
                s135.DirectDamageAudit.Skills["omen1038"].RecordMatch("hitMatch");
                s135.DirectDamageAudit.Skills["omen1038"].RecordMatch("negDiff0NoCast");
                s135.DirectDamageAudit.Skills["omen1038"].RecordMatch("negNoRemoldTarget");
                s135.DirectDamageAudit.Skills["chaos1039"].RecordMatch("hitMatch");
                s135.DirectDamageAudit.Skills["chaos1039"].RecordMatch("negNoRemoldTarget");
                s135.DirectDamageAudit.Skills["pinata1040"].RecordMatch("hitMatch");
                s135.DirectDamageAudit.Skills["pinata1040"].RecordMatch("negStep0Safe");
                s135.DirectDamageAudit.Skills["gawu1071"].RecordMatch("hitMarked");
                s135.DirectDamageAudit.Skills["gawu1071"].RecordMatch("negUnmarkedOrRange");
                s135.DirectDamageAudit.Skills["dino1072"].RecordMatch("hitMatch");
                s135.DirectDamageAudit.Skills["bear1073"].RecordMatch("hitMatch");
                s135.DirectDamageAudit.Skills["bear1073"].RecordMatch("negCd");
                // V13-R1-M23: Missing Gawu <=60% HP unconditional & high-HP unmarked branches MUST keep Gate 5 InsufficientSample and AllGatesPassed=false!
                var evMissingLowHp = ReportWriter.EvaluateGates(s135, new GateThresholds { RequireAllGates = true });
                if (evMissingLowHp.DirectDamageGate != GateStatus.InsufficientSample || evMissingLowHp.AllGatesPassed || evMissingLowHp.Passed)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 135-m23): Gate 5 passed without hitUncondLowHp/negHighHpUnmarked ({evMissingLowHp.DirectDamageGate}, all={evMissingLowHp.AllGatesPassed}).");
                    return 1;
                }
                s135.DirectDamageAudit.Skills["gawu1071"].RecordMatch("hitUncondLowHp");
                s135.DirectDamageAudit.Skills["gawu1071"].RecordMatch("negHighHpUnmarked");
                // Also populate Gate 4 for AllGatesPassed=true check:
                s135.MechanicAudit.Mechanics["swallow1043"].RecordMatch("hasteReceipt");
                s135.MechanicAudit.Mechanics["crane1045"].RecordMatch("tpAndDamage");
                s135.MechanicAudit.Mechanics["lonely1048"].RecordMatch("grant");
                s135.MechanicAudit.Mechanics["lonely1048"].RecordMatch("expiry");
                s135.MechanicAudit.Mechanics["phoenix1053"].RecordMatch("halfHpCrossing");
                s135.MechanicAudit.Mechanics["nonAttackingMonsters"].RecordMatch("playerTileEncounter");
                s135.MechanicAudit.Mechanics["specialStopsHero"].RecordMatch("roadblockForcedStop");
                s135.MechanicAudit.Mechanics["specialStopsHero"].RecordMatch("reinforcedRoadblockForcedStop");
                s135.MechanicAudit.Mechanics["specialStopsHero"].RecordMatch("gourdDrinkForcedStop");
                s135.MechanicAudit.Mechanics["specialStopsHero"].RecordMatch("immortalBrewForcedStop");
                s135.MechanicAudit.Mechanics["specialStopsHero"].RecordMatch("roadblockFloatingBypass");
                s135.MechanicAudit.Mechanics["specialStopsHero"].RecordMatch("fillingStationStop");
                s135.MechanicAudit.Mechanics["specialStopsHero"].RecordMatch("ownBornStop");
                // Astra v1.4.5 R1 #8: Missing trendy1076 submatches MUST keep Gate 5 InsufficientSample and AllGatesPassed=false!
                var evMissing1076 = ReportWriter.EvaluateGates(s135, new GateThresholds { RequireAllGates = true });
                if (evMissing1076.DirectDamageGate != GateStatus.InsufficientSample || evMissing1076.AllGatesPassed || evMissing1076.Passed)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 135-1076): Gate 5 passed without trendy1076 coverage ({evMissing1076.DirectDamageGate}, all={evMissing1076.AllGatesPassed}).");
                    return 1;
                }
                s135.DirectDamageAudit.Skills["trendy1076"].RecordMatch("hitMatch");
                s135.DirectDamageAudit.Skills["trendy1076"].RecordMatch("hitTieMatch");
                s135.DirectDamageAudit.Skills["trendy1076"].RecordMatch("negInRange6Safe");
                var evPass = ReportWriter.EvaluateGates(s135, new GateThresholds { RequireAllGates = true });
                if (evPass.DirectDamageGate != GateStatus.Pass || !evPass.AllGatesPassed || !evPass.Passed)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 135a): Gate 5 + Strict All-Gates should PASS with complete coverage, got dd={evPass.DirectDamageGate}, all={evPass.AllGatesPassed}.");
                    return 1;
                }
                s135.DirectDamageAudit.Skills["jelly1022"].RecordMismatch("injected dd mismatch");
                var evFail = ReportWriter.EvaluateGates(s135, new GateThresholds());
                if (evFail.DirectDamageGate != GateStatus.Fail || evFail.Passed)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 135b): Gate 5 mismatch must FAIL overall evaluation.");
                    return 1;
                }
            }

            // Test 136 (v1.3 Empirical Calibration: ModityNum 1038/1039, 3061301 d<=4, 2000801 2-stack, 5006001/5007002/1060101,
            //           1016 1113 ATK preservation + 10150101 purify dispel, 1026 cross-round >20 disable, Alana stale-Op=0 10711103):
            {
                var catLine8 = BuildTestCatalog(82014,
                    "{\"id\":0,\"land_type\":1,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":0,\"neighbors\":[0,2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[1,3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[2,4]}," +
                    "{\"id\":4,\"land_type\":0,\"neighbors\":[3,5]}," +
                    "{\"id\":5,\"land_type\":0,\"neighbors\":[4,6]}," +
                    "{\"id\":6,\"land_type\":0,\"neighbors\":[5,7]}," +
                    "{\"id\":7,\"land_type\":0,\"neighbors\":[6]}");
                var dec136 = new StubDecoder();
                var pHannah = new StubUnit
                {
                    Id = 1, Slot = 0,
                    Hero = new StubHero
                    {
                        HeroId = 305, NodeId = 2, BeBornNodeId = 0, Hp = 12, MaxHp = 12, ModityNum = 0,
                        Buffs = new Dictionary<int, object>
                        {
                            [1] = new StubBuffInfo { UniqueId = 3061, BuffId = 3061301 },
                            [2] = new StubBuffInfo { UniqueId = 2001, BuffId = 2000801 },
                            [3] = new StubBuffInfo { UniqueId = 2002, BuffId = 2000801 }
                        }
                    }
                };
                var pPartner306 = new StubUnit
                {
                    Id = 2, Slot = 1,
                    Hero = new StubHero
                    {
                        HeroId = 306, NodeId = 6, BeBornNodeId = 0, Hp = 10, MaxHp = 10, ModityNum = 1,
                        Buffs = new Dictionary<int, object>
                        {
                            [1] = new StubBuffInfo { UniqueId = 5006, BuffId = 5006001, Progress = 1 }
                        }
                    }
                };
                var pAlana = new StubUnit
                {
                    Id = 3, Slot = 2,
                    Hero = new StubHero
                    {
                        HeroId = 107, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10,
                        Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 1071, BuffId = 1071101 } }
                    }
                };
                var chaos = new StubUnit { Id = 39, Hero = new StubHero { HeroId = 1039, MonsterType = 11, NodeId = 0, Hp = 20, MaxHp = 20 } };
                var fc = new StubUnit { Id = 16, Hero = new StubHero { HeroId = 1016, MonsterType = 11, NodeId = 1, Hp = 20, MaxHp = 20, Attack = 1 } };
                var az = new StubUnit { Id = 26, Hero = new StubHero { HeroId = 1026, MonsterType = 10, NodeId = 1, Hp = 100, MaxHp = 100 } };
                var gawu = new StubUnit { Id = 71, Hero = new StubHero { HeroId = 1071, MonsterType = 10, NodeId = 0, Hp = 100, MaxHp = 100 } };

                int run136 = dec136.Register(new StubRunning { Room = new StubRoom { Id = 13601, StartTime = 1700013601, MapId = 82014, Difficulty = 2, MapDifficultyId = 82014, Round = 1, Players = new List<StubUnit> { pHannah, pPartner306, pAlana }, Monsters = new List<StubUnit> { chaos, fc, az, gawu } } });
                // 1) ModifyNum grants pHannah ModityNum=1 -> 1039 hits pHannah (base 2 -1 partner306[d=4] +2 2x2000801 = 3 dmg!) AND pPartner306 (base 2 -1 5007002 -1 1060101 = 0 dmg!)
                int grantMod = dec136.Register(new StubAttr { PlayerId = 39, Cause = new StubCause { Id = 103902 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, ModifyNum = new StubModifyNum { PlayerId = 1, CurrNum = 1 } } } });
                int act39 = dec136.Register(new StubActionStart { PlayerId = 39 });
                int cast39 = dec136.Register(new StubUseEffectCard { PlayerId = 39, UseSkill = true, SkillId = 103701, SkillCds = new Dictionary<int, int> { [103701] = 2 } });
                int dmg39 = dec136.Register(new StubAttr
                {
                    PlayerId = 39, Cause = new StubCause { Id = 103701 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -3, RealChangeHp = -3, CurrHp = 9, RealHp = 9, MaxHp = 12 } },
                        new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, ChangeHp = 0, RealChangeHp = 0, CurrHp = 10, RealHp = 10, MaxHp = 10 } }
                    }
                });
                int roll39 = dec136.Register(new StubThrowDice { PlayerId = 39 });
                // 2) Firecracker 1016 gains 10150101 + CurrAtk=3, then 1113 snapshot arrives with base Attack=1, then 21009 dispels 10150101 without eff.Atk -> LiveAttack becomes 2!
                int fcBuff = dec136.Register(new StubAttr
                {
                    PlayerId = 16, Cause = new StubCause { Id = 101501 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 16, Atk = new StubAtk { PlayerId = 16, CurrAtk = 3 }, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 161, BuffId = 10150101 } } }
                    }
                });
                // Azusa takes -25 single hit in R1 BEFORE 1113 + R2 -> must stay disabled into R2!
                int azBigHit = dec136.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { Id = 999 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 26, Hp = new StubHp { PlayerId = 26, ChangeHp = -25, RealChangeHp = -25, CurrHp = 75, RealHp = 75, MaxHp = 100 } } } });
                var pAlanaSnap = new StubUnit { Id = 3, Slot = 2, Hero = new StubHero { HeroId = 107, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 1071, BuffId = 1071101 } } } };
                var pHannahSnap = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 305, NodeId = 2, BeBornNodeId = 0, Hp = 9, MaxHp = 12 } };
                var p306Snap = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 306, NodeId = 6, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var fcSnap = new StubUnit { Id = 16, Hero = new StubHero { HeroId = 1016, MonsterType = 11, NodeId = 1, Hp = 20, MaxHp = 20, Attack = 1, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 161, BuffId = 10150101 } } } };
                var azSnap = new StubUnit { Id = 26, Hero = new StubHero { HeroId = 1026, MonsterType = 10, NodeId = 1, Hp = 75, MaxHp = 100 } };
                int snap136 = dec136.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { Id = 13601, StartTime = 1700013601, MapId = 82014, Difficulty = 2, MapDifficultyId = 82014, Round = 1, Players = new List<StubUnit> { pHannahSnap, p306Snap, pAlanaSnap }, Monsters = new List<StubUnit> { chaos, fcSnap, azSnap, gawu } } });
                // Card 21009 dispels 10150101 from 1016 without eff.Atk -> LiveAttack drops 3 -> 2; hits pAlana (highest HP=10 in range 4, holding 1071101 -> 0 dmg!) — wait, give pHannah 11 HP? Better: hit pAlana after Alana's shield is popped by 1073!
                int fcPurify = dec136.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { Id = 21009 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 16, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 161, BuffId = 10150101 } } } } });
                // Alana receives 10711103 from 107301, then stale Op=0 clears 1071101 and omits 10711103 -> 10711103 MUST survive!
                int bearMark = dec136.Register(new StubAttr { PlayerId = 73, Cause = new StubCause { Id = 107301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 3, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 731, BuffId = 10711103, Source = new StubBuffSource { Id = 107301 } } } } } });
                int staleOp0 = dec136.Register(new StubAttr { PlayerId = 3, Cause = new StubCause { Id = 0 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 3, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                // Round 2: 1016 hits pAlana (highest HP=10 in range 4, shield cleared) for 2 dmg (3 - 1 purify = 2!)
                int r2_136 = dec136.Register(new StubRoundNotify { Round = 2 });
                int act16 = dec136.Register(new StubActionStart { PlayerId = 16 });
                int cast16 = dec136.Register(new StubUseEffectCard { PlayerId = 16, UseSkill = true, SkillId = 101601, SkillCds = new Dictionary<int, int> { [101601] = 1 } });
                int dmg16 = dec136.Register(new StubAttr { PlayerId = 16, Cause = new StubCause { Id = 101601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } } } });
                int roll16 = dec136.Register(new StubThrowDice { PlayerId = 16 });
                // Azusa R2: still disabled from R1 >20 hit -> negHighHandOrDisabled, then 5022 clears disable!
                int act26 = dec136.Register(new StubActionStart { PlayerId = 26 });
                int roll26 = dec136.Register(new StubThrowDice { PlayerId = 26 });
                // Gawu 1071 hits pAlana (preserved 10711103!) for 3 dmg and consumes 10711103 (Op=2) -> hitMarked!
                int gawuHit = dec136.Register(new StubAttr
                {
                    PlayerId = 71, Cause = new StubCause { Id = 107111 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, ChangeHp = -3, RealChangeHp = -3, CurrHp = 5, RealHp = 5, MaxHp = 10 } },
                        new StubEffect { PlayerId = 3, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 731, BuffId = 10711103 } } }
                    }
                });
                int act71_136 = dec136.Register(new StubActionStart { PlayerId = 71 });
                int roll71_136 = dec136.Register(new StubThrowDice { PlayerId = 71 });
                int fin136 = dec136.Register(new StubFinish());

                var r136 = ReplayEvaluator.EvaluateBytes("v13-empirical-136",
                    ConcatFrames(MakeFrame(1003, run136),
                        MakeFrame(1040, grantMod), MakeFrame(1026, act39), MakeFrame(5056, cast39), MakeFrame(1040, dmg39), MakeFrame(5022, roll39),
                        MakeFrame(1040, fcBuff), MakeFrame(1040, azBigHit), MakeFrame(1113, snap136),
                        MakeFrame(1040, fcPurify), MakeFrame(1040, bearMark), MakeFrame(1040, staleOp0),
                        MakeFrame(1015, r2_136),
                        MakeFrame(1026, act16), MakeFrame(5056, cast16), MakeFrame(1040, dmg16), MakeFrame(5022, roll16),
                        MakeFrame(1026, act26), MakeFrame(5022, roll26),
                        MakeFrame(1040, gawuHit), MakeFrame(1026, act71_136), MakeFrame(5022, roll71_136),
                        MakeFrame(1016, fin136)),
                    dec136, catLine8);
                var dd136 = r136.DirectDamageAudit;
                if (dd136.TotalMismatches != 0 ||
                    !dd136.Skills["chaos1039"].SubMatches.TryGetValue("hitMatch", out long ch136) || ch136 != 2 ||
                    !dd136.Skills["firecracker1016"].SubMatches.TryGetValue("hitMatch", out long fc136) || fc136 != 1 ||
                    !dd136.Skills["azusa1026"].SubMatches.TryGetValue("negHighHandOrDisabled", out long az136) || az136 != 1 ||
                    !dd136.Skills["gawu1071"].SubMatches.TryGetValue("hitMarked", out long gw136) || gw136 != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 136): empirical calibration suite failed (mis={dd136.TotalMismatches}, samples={string.Join(" | ", dd136.Skills.Values.SelectMany(s => s.Samples))}).");
                    return 1;
                }
            }

            // Test 137 (V13-R1-H11 & V13-R1-H12): Post-roll late damage contradicts negative expectation; EOF before 5022 stays Unresolved;
            // contradictory RealHp vs CurrHp fails Gate 5 HP consistency check!
            {
                var dec137 = new StubDecoder();
                var p137 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var j137 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1022, MonsterType = 11, NodeId = 0, Hp = 10, MaxHp = 10 } };
                var h137 = new StubUnit { Id = 10, Hero = new StubHero { HeroId = 1010, MonsterType = 11, NodeId = 0, Hp = 10, MaxHp = 10 } };
                int run137 = dec137.Register(new StubRunning { Room = new StubRoom { Id = 13701, StartTime = 1700013701, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p137 }, Monsters = new List<StubUnit> { j137, h137 } } });
                int actJ = dec137.Register(new StubActionStart { PlayerId = 22 });
                int rollJ = dec137.Register(new StubThrowDice { PlayerId = 22 });
                int lateDmgJ = dec137.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { Id = 102201 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -3, RealChangeHp = -3, CurrHp = 7, RealHp = 7, MaxHp = 10 } } } });
                int fin137 = dec137.Register(new StubFinish());
                // 137a: Post-roll late 102201 damage MUST mismatch (0 negInRange5Safe)!
                var r137a = ReplayEvaluator.EvaluateBytes("v13-h11-late",
                    ConcatFrames(MakeFrame(1003, run137), MakeFrame(1026, actJ), MakeFrame(5022, rollJ), MakeFrame(1040, lateDmgJ), MakeFrame(1016, fin137)),
                    dec137, catV12);
                var jAuditA = r137a.DirectDamageAudit.Skills["jelly1022"];
                if (jAuditA.Mismatches < 1 || jAuditA.Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 137a): H11 post-roll late damage missed (mis={jAuditA.Mismatches}, mat={jAuditA.Matches}).");
                    return 1;
                }
                // 137b: EOF/1016 right after ActionStart (before 5022) MUST be Unresolved (0 Matches)!
                var r137b = ReplayEvaluator.EvaluateBytes("v13-h11-eof",
                    ConcatFrames(MakeFrame(1003, run137), MakeFrame(1026, actJ), MakeFrame(1016, fin137)),
                    dec137, catV12);
                var jAuditB = r137b.DirectDamageAudit.Skills["jelly1022"];
                if (jAuditB.Unresolved < 1 || jAuditB.Matches != 0 || jAuditB.Mismatches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 137b): H11 pre-roll EOF credited Match (unres={jAuditB.Unresolved}, mat={jAuditB.Matches}).");
                    return 1;
                }
                // 137c: H12 contradictory RealHp=7 vs CurrHp=8 MUST mismatch!
                int actH = dec137.Register(new StubActionStart { PlayerId = 10 });
                int castH = dec137.Register(new StubUseEffectCard { PlayerId = 10, UseSkill = true, SkillId = 101001, SkillCds = new Dictionary<int, int> { [101001] = 1 } });
                int badHpH = dec137.Register(new StubAttr { PlayerId = 10, Cause = new StubCause { Id = 101001 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 7, MaxHp = 10 } } } });
                int rollH = dec137.Register(new StubThrowDice { PlayerId = 10 });
                var r137c = ReplayEvaluator.EvaluateBytes("v13-h12-hp",
                    ConcatFrames(MakeFrame(1003, run137), MakeFrame(1026, actH), MakeFrame(5056, castH), MakeFrame(1040, badHpH), MakeFrame(5022, rollH), MakeFrame(1016, fin137)),
                    dec137, catV12);
                if (r137c.DirectDamageAudit.Skills["halberd1010"].Mismatches < 1)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 137c): H12 contradictory RealHp/CurrHp did not mismatch.");
                    return 1;
                }
            }

            // Test 138 (V13-R1-H13 & V13-R1-M20): Pinata step-5/wrong-caster/off-route mismatch;
            // Gawu wrong skill variant / missing 10711103 consume / Bear missing 10711103 grant mismatch!
            {
                var dec138 = new StubDecoder();
                var p1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 2, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var pin = new StubUnit { Id = 40, Hero = new StubHero { HeroId = 1040, MonsterType = 11, NodeId = 0, Hp = 20, MaxHp = 20 } };
                int runPin = dec138.Register(new StubRunning { Room = new StubRoom { Id = 13801, StartTime = 1700013801, MapId = 82016, Difficulty = 1, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1 }, Monsters = new List<StubUnit> { pin } } });
                int actPin = dec138.Register(new StubActionStart { PlayerId = 40 });
                int rollPin = dec138.Register(new StubThrowDice { PlayerId = 40 });
                int mvPinStep = dec138.Register(new StubMove { PlayerId = 40, NodeIds = new[] { 0, 1, 2 }, End = false });
                int wrongCaster1040 = dec138.Register(new StubAttr { PlayerId = 999, Cause = new StubCause { Id = 104011 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } } } });
                int fin138 = dec138.Register(new StubFinish());
                var rPinWrong = ReplayEvaluator.EvaluateBytes("v13-h13-caster",
                    ConcatFrames(MakeFrame(1003, runPin), MakeFrame(1026, actPin), MakeFrame(5022, rollPin), MakeFrame(5028, mvPinStep), MakeFrame(1040, wrongCaster1040), MakeFrame(1016, fin138)),
                    dec138, catV12);
                if (rPinWrong.DirectDamageAudit.Skills["pinata1040"].Mismatches < 1)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 138a): H13 wrong caster 104011 did not mismatch.");
                    return 1;
                }

                // M20a: Gawu high-diff (10711301) firing wrong cause 107111 MUST mismatch!
                var gHigh = new StubUnit { Id = 71, Hero = new StubHero { HeroId = 1071, MonsterType = 10, NodeId = 0, Hp = 80, MaxHp = 140, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 711, BuffId = 10711301 } } } };
                var bear = new StubUnit { Id = 73, Hero = new StubHero { HeroId = 1073, MonsterType = 11, NodeId = 0, Hp = 20, MaxHp = 20 } };
                int runM20 = dec138.Register(new StubRunning { Room = new StubRoom { Id = 13802, StartTime = 1700013802, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1 }, Monsters = new List<StubUnit> { gHigh, bear } } });
                int wrongGawu = dec138.Register(new StubAttr { PlayerId = 71, Cause = new StubCause { Id = 107111 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -3, RealChangeHp = -3, CurrHp = 7, RealHp = 7, MaxHp = 10 } } } });
                int act71 = dec138.Register(new StubActionStart { PlayerId = 71 });
                int roll138_71 = dec138.Register(new StubThrowDice { PlayerId = 71 });
                // Bear hits unmarked p1 WITHOUT granting 10711103 -> MUST mismatch!
                int act73 = dec138.Register(new StubActionStart { PlayerId = 73 });
                int cast73 = dec138.Register(new StubUseEffectCard { PlayerId = 73, UseSkill = true, SkillId = 107301, SkillCds = new Dictionary<int, int> { [107301] = 2 } });
                int bearNoMark = dec138.Register(new StubAttr { PlayerId = 73, Cause = new StubCause { Id = 107301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 5, RealHp = 5, MaxHp = 10 } } } });
                int roll138_73 = dec138.Register(new StubThrowDice { PlayerId = 73 });
                var rM20 = ReplayEvaluator.EvaluateBytes("v13-m20",
                    ConcatFrames(MakeFrame(1003, runM20), MakeFrame(1040, wrongGawu), MakeFrame(1026, act71), MakeFrame(5022, roll138_71),
                        MakeFrame(1026, act73), MakeFrame(5056, cast73), MakeFrame(1040, bearNoMark), MakeFrame(5022, roll138_73), MakeFrame(1016, fin138)),
                    dec138, catV12);
                if (rM20.DirectDamageAudit.Skills["gawu1071"].Mismatches < 1 || rM20.DirectDamageAudit.Skills["bear1073"].Mismatches < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 138b): M20 wrong Gawu skill or missing Bear mark grant missed (gawuMis={rM20.DirectDamageAudit.Skills["gawu1071"].Mismatches}, bearMis={rM20.DirectDamageAudit.Skills["bear1073"].Mismatches}).");
                    return 1;
                }
            }

            // Test 139 (V13-R1-M21, M22, M23 CLI): Two-target Loudmouth mismatch beats unresolved; corrupt 5056 invalidates open DD turn;
            // M22 split-packet last-step roadblock & unknown-budget roadblock never earn Match; --strict-all-gates CLI parsed!
            {
                var dec139 = new StubDecoder();
                var p1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var p2 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var lm = new StubUnit { Id = 31, Hero = new StubHero { HeroId = 1031, MonsterType = 11, NodeId = 0, Hp = 20, MaxHp = 20 } };
                var rbDict = new Dictionary<int, StubBuffArray> { [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [1] = new StubBuffInfo { UniqueId = 1, BuffId = 210001 } } } };
                int run139 = dec139.Register(new StubRunning { Room = new StubRoom { Id = 13901, StartTime = 1700013901, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rbDict, Players = new List<StubUnit> { p1, p2 }, Monsters = new List<StubUnit> { lm } } });
                int actLm = dec139.Register(new StubActionStart { PlayerId = 31 });
                int castLm = dec139.Register(new StubUseEffectCard { PlayerId = 31, UseSkill = true, SkillId = 103101, SkillCds = new Dictionary<int, int> { [103101] = 1 } });
                // Victim 1 has empty-HP (Unresolved), Victim 2 has definite wrong damage (-4 instead of -2) -> Mismatch MUST win!
                int dmgLm = dec139.Register(new StubAttr
                {
                    PlayerId = 31, Cause = new StubCause { Id = 103101 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1 } },
                        new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, ChangeHp = -4, RealChangeHp = -4, CurrHp = 6, RealHp = 6, MaxHp = 10 } }
                    }
                });
                // M22: Split-packet natural last step (MovePoint=1, [0,1] End=false, then [] End=true) -> 0 roadblockForcedStop Matches!
                int actP1 = dec139.Register(new StubActionStart { PlayerId = 1 });
                int rollP1_1 = dec139.Register(new StubThrowDice { PlayerId = 1, MovePoint = 1 });
                int mvSplitArr = dec139.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = false });
                int mvSplitEnd = dec139.Register(new StubMove { PlayerId = 1, NodeIds = Array.Empty<int>(), End = true });
                int fin139 = dec139.Register(new StubFinish());
                var r139 = ReplayEvaluator.EvaluateBytes("v13-m21-m22",
                    ConcatFrames(MakeFrame(1003, run139), MakeFrame(1026, actLm), MakeFrame(5056, castLm), MakeFrame(1040, dmgLm),
                        MakeFrame(1026, actP1), MakeFrame(5022, rollP1_1), MakeFrame(5028, mvSplitArr), MakeFrame(5028, mvSplitEnd), MakeFrame(1016, fin139)),
                    dec139, catV12);
                if (r139.DirectDamageAudit.Skills["loudmouth1031"].Mismatches < 1 ||
                    r139.MechanicAudit.Mechanics["specialStopsHero"].Matches != 0 ||
                    r139.MechanicAudit.Mechanics["specialStopsHero"].Mismatches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 139a): M21/M22 failed (lmMis={r139.DirectDamageAudit.Skills["loudmouth1031"].Mismatches}, rbMat={r139.MechanicAudit.Mechanics["specialStopsHero"].Matches}).");
                    return 1;
                }
                if (!Program.TryParseArgs(new[] { "--self-test", "--strict-all-gates" }, out var cliStrict, out string cliErr) || !cliStrict.Thresholds.RequireAllGates)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 139b): --strict-all-gates CLI parse failed ({cliErr}).");
                    return 1;
                }
            }

            // Test 140 (V13-R1-H10 Replay, M13 Replay, M14, M18 Replay): Backward seek clears live ATK/Azusa/CD;
            // mid-match 1003 (Round=5) does NOT seed omitted 1004 CD ready; 1113 PveBossActive wakes 1004; nested eff.Card.PlayerId wins!
            {
                var dec140 = new StubDecoder();
                var p1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Cards = new List<int> { 1, 2, 3, 4 } } };
                var p2 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Cards = new List<int> { 1, 2, 3, 4 } } };
                var pirate = new StubUnit { Id = 4, Hero = new StubHero { HeroId = 1004, MonsterType = 10, NodeId = 2, Hp = 80, MaxHp = 80 } };
                var az = new StubUnit { Id = 26, Hero = new StubHero { HeroId = 1026, MonsterType = 10, NodeId = 0, Hp = 100, MaxHp = 100 } };
                // 140a (M13 Replay): Mid-match 1003 at Round=5 with PveBossActive=true & omitted 1004 CD key MUST stay Unresolved (NOT ready)!
                int runMid = dec140.Register(new StubRunning { Room = new StubRoom { Id = 14001, StartTime = 1700014001, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 5, PveBossActive = true, Players = new List<StubUnit> { p1, p2 }, Monsters = new List<StubUnit> { pirate } } });
                int actP4 = dec140.Register(new StubActionStart { PlayerId = 4 });
                int rollP4 = dec140.Register(new StubThrowDice { PlayerId = 4 });
                int fin140 = dec140.Register(new StubFinish());
                var r140Mid = ReplayEvaluator.EvaluateBytes("v13-m13-mid",
                    ConcatFrames(MakeFrame(1003, runMid), MakeFrame(1026, actP4), MakeFrame(5022, rollP4), MakeFrame(1016, fin140)),
                    dec140, catV12);
                if (r140Mid.DirectDamageAudit.Skills["pirate1004"].Unresolved < 1 || r140Mid.DirectDamageAudit.Skills["pirate1004"].Mismatches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 140a): M13 mid-match omitted 1004 CD was seeded ready (unres={r140Mid.DirectDamageAudit.Skills["pirate1004"].Unresolved}, mis={r140Mid.DirectDamageAudit.Skills["pirate1004"].Mismatches}).");
                    return 1;
                }
                // 140b (M14 + M18 Replay + H10 Replay): Round 1 sleeping -> 1113 Round 2 PveBossActive=true wakes 1004;
                // eff.Card nested PlayerId=2 drops p2 hand to 2 (<4) while outer eff.PlayerId=1 keeps p1 at 4 -> Azusa hits ONLY p2!
                int runR1 = dec140.Register(new StubRunning { Room = new StubRoom { Id = 14002, StartTime = 1700014002, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, PveBossActive = false, Players = new List<StubUnit> { p1, p2 }, Monsters = new List<StubUnit> { pirate, az } } });
                int snapWake = dec140.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { Id = 14002, StartTime = 1700014002, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 2, PveBossActive = true, Players = new List<StubUnit> { p1, p2 }, Monsters = new List<StubUnit> { pirate, az } } });
                int cardNested = dec140.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { Id = 999 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Card = new StubCard { PlayerId = 2, Op = 0, Cards = new List<int> { 1, 2 } } } } });
                int actAz = dec140.Register(new StubActionStart { PlayerId = 26 });
                int castAz = dec140.Register(new StubUseEffectCard { PlayerId = 26, UseSkill = true, SkillId = 102601, SkillCds = new Dictionary<int, int> { [102601] = 1 } });
                int dmgAzP2 = dec140.Register(new StubAttr { PlayerId = 26, Cause = new StubCause { Id = 102601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, ChangeHp = -3, RealChangeHp = -3, CurrHp = 7, RealHp = 7, MaxHp = 10 } } } });
                int rollAz = dec140.Register(new StubThrowDice { PlayerId = 26 });
                int castP4 = dec140.Register(new StubUseEffectCard { PlayerId = 4, UseSkill = true, SkillId = 100401, SkillCds = new Dictionary<int, int>() });
                int dmgP4 = dec140.Register(new StubAttr { PlayerId = 4, Cause = new StubCause { Id = 100401 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -4, RealChangeHp = -4, CurrHp = 6, RealHp = 6, MaxHp = 10 } } } });
                var r140b = ReplayEvaluator.EvaluateBytes("v13-m14-m18",
                    ConcatFrames(MakeFrame(1003, runR1), MakeFrame(1113, snapWake), MakeFrame(1040, cardNested),
                        MakeFrame(1026, actAz), MakeFrame(5056, castAz), MakeFrame(1040, dmgAzP2), MakeFrame(5022, rollAz),
                        MakeFrame(1026, actP4), MakeFrame(5056, castP4), MakeFrame(1040, dmgP4), MakeFrame(5022, rollP4), MakeFrame(1016, fin140)),
                    dec140, catV12);
                if (r140b.DirectDamageAudit.TotalMismatches != 0 ||
                    !r140b.DirectDamageAudit.Skills["azusa1026"].SubMatches.TryGetValue("hitMatch", out long az140) || az140 != 1 ||
                    !r140b.DirectDamageAudit.Skills["pirate1004"].SubMatches.TryGetValue("hitMatch", out long p4_140) || p4_140 != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 140b): M14/M18 failed (mis={r140b.DirectDamageAudit.TotalMismatches}, samples={string.Join(" | ", r140b.DirectDamageAudit.Skills.Values.SelectMany(s => s.Samples))}).");
                    return 1;
                }
            }

            // Test 141 (V13-R1-Recheck Batch 4 — H10 Replay, H11, H12, H13, M20, M21, M22, M23):
            {
                var cat141 = BuildTestCatalog(82016,
                    "{\"id\":0,\"neighbors\":[1]},{\"id\":1,\"neighbors\":[0,2]},{\"id\":2,\"neighbors\":[1,3]}," +
                    "{\"id\":3,\"neighbors\":[2,4]},{\"id\":4,\"neighbors\":[3,5]},{\"id\":5,\"neighbors\":[4,6]}," +
                    "{\"id\":6,\"neighbors\":[5,7]},{\"id\":7,\"neighbors\":[6]}");
                var dec141 = new StubDecoder();
                int fin141 = dec141.Register(new StubFinish());

                // 141a (H10 Replay): Same-round rewind in Round 5 MUST NOT copy later LiveAttack=7 or Azusa >20 hit back!
                var p1_141 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Cards = new List<int> { 1, 2 } } };
                var fc141 = new StubUnit { Id = 16, Hero = new StubHero { HeroId = 1016, MonsterType = 11, NodeId = 0, Hp = 20, MaxHp = 20, Attack = 1 } };
                var az141 = new StubUnit { Id = 26, Hero = new StubHero { HeroId = 1026, MonsterType = 10, NodeId = 0, Hp = 100, MaxHp = 100 } };
                int runH10 = dec141.Register(new StubRunning { Room = new StubRoom { Id = 14101, StartTime = 1700014101, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 5, Players = new List<StubUnit> { p1_141 }, Monsters = new List<StubUnit> { fc141, az141 } } });
                int actP1_141 = dec141.Register(new StubActionStart { PlayerId = 1 });
                int mutHints = dec141.Register(new StubAttr
                {
                    PlayerId = 1,
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 16, Atk = new StubAtk { PlayerId = 16, CurrAtk = 7 } },
                        new StubEffect { PlayerId = 26, Hp = new StubHp { PlayerId = 26, ChangeHp = -25, RealChangeHp = -25, CurrHp = 75, RealHp = 75, MaxHp = 100 } }
                    }
                });
                int rewindR5 = dec141.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { Id = 14101, StartTime = 1700014101, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 5, Players = new List<StubUnit> { p1_141 }, Monsters = new List<StubUnit> { fc141, az141 } } });
                int actFc141 = dec141.Register(new StubActionStart { PlayerId = 16 });
                int dmgFc1 = dec141.Register(new StubAttr { PlayerId = 16, Cause = new StubCause { Id = 101601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -1, RealChangeHp = -1, CurrHp = 9, RealHp = 9, MaxHp = 10 } } } });
                int rollFc141 = dec141.Register(new StubThrowDice { PlayerId = 16 });
                int actAz141 = dec141.Register(new StubActionStart { PlayerId = 26 });
                int dmgAz3 = dec141.Register(new StubAttr { PlayerId = 26, Cause = new StubCause { Id = 102601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -3, RealChangeHp = -3, CurrHp = 6, RealHp = 6, MaxHp = 10 } } } });
                int rollAz141 = dec141.Register(new StubThrowDice { PlayerId = 26 });
                var r141a = ReplayEvaluator.EvaluateBytes("v13-r1-h10-sameround",
                    ConcatFrames(MakeFrame(1003, runH10), MakeFrame(1026, actP1_141), MakeFrame(1040, mutHints), MakeFrame(1113, rewindR5),
                        MakeFrame(1026, actFc141), MakeFrame(1040, dmgFc1), MakeFrame(5022, rollFc141),
                        MakeFrame(1026, actAz141), MakeFrame(1040, dmgAz3), MakeFrame(5022, rollAz141), MakeFrame(1016, fin141)),
                    dec141, cat141);
                if (r141a.DirectDamageAudit.TotalMismatches != 0 ||
                    r141a.DirectDamageAudit.Skills["firecracker1016"].Matches != 1 ||
                    r141a.DirectDamageAudit.Skills["azusa1026"].Matches != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 141a): H10 same-round rewind leaked future ATK/Azusa hints (mis={r141a.DirectDamageAudit.TotalMismatches}, fc={r141a.DirectDamageAudit.Skills["firecracker1016"].Matches}, az={r141a.DirectDamageAudit.Skills["azusa1026"].Matches}).");
                    return 1;
                }

                // 141b (H11): Retransmitted same-actor 5022 MUST NOT close Azusa negative expectation;
                // aborted positive expectation after valid HP receipt MUST record Unresolved (NOT Match)!
                var r141bDup = ReplayEvaluator.EvaluateBytes("v13-r1-h11-dup5022",
                    ConcatFrames(MakeFrame(1003, runH10), MakeFrame(1026, actP1_141), MakeFrame(1040, mutHints),
                        MakeFrame(1026, actAz141), MakeFrame(5022, rollAz141), MakeFrame(5022, rollAz141),
                        MakeFrame(1040, dmgAz3), MakeFrame(1016, fin141)),
                    dec141, cat141);
                if (r141bDup.DirectDamageAudit.Skills["azusa1026"].Mismatches < 1)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 141b-1): H11 retransmitted 5022 closed negative Azusa expectation prematurely.");
                    return 1;
                }
                int snapReplace = dec141.Register(new StubSnap { PlayerId = 16, Room = new StubRoom { Id = 14101, StartTime = 1700014101, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 4, Players = new List<StubUnit> { p1_141 }, Monsters = new List<StubUnit> { fc141 } } });
                var r141bAbort = ReplayEvaluator.EvaluateBytes("v13-r1-h11-abort",
                    ConcatFrames(MakeFrame(1003, runH10), MakeFrame(1026, actFc141), MakeFrame(1040, dmgFc1), MakeFrame(1113, snapReplace), MakeFrame(1016, fin141)),
                    dec141, cat141);
                if (r141bAbort.DirectDamageAudit.Skills["firecracker1016"].Matches != 0 || r141bAbort.DirectDamageAudit.Skills["firecracker1016"].Unresolved < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 141b-2): H11 aborted positive expectation earned Match (m={r141bAbort.DirectDamageAudit.Skills["firecracker1016"].Matches}, u={r141bAbort.DirectDamageAudit.Skills["firecracker1016"].Unresolved}).");
                    return 1;
                }

                // 141c (H12): Shielded victim with RealHp=CurrHp=10, RealChangeHp=0, ChangeHp=-99 MUST mismatch Gate 5!
                var p1Shield = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 101, BuffId = 1071101 } } } };
                int runH12 = dec141.Register(new StubRunning { Room = new StubRoom { Id = 14102, StartTime = 1700014102, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1Shield }, Monsters = new List<StubUnit> { fc141 } } });
                int badShieldHp = dec141.Register(new StubAttr { PlayerId = 16, Cause = new StubCause { Id = 101601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -99, RealChangeHp = 0, CurrHp = 10, RealHp = 10, MaxHp = 10 } } } });
                var r141c = ReplayEvaluator.EvaluateBytes("v13-r1-h12-shield",
                    ConcatFrames(MakeFrame(1003, runH12), MakeFrame(1026, actFc141), MakeFrame(1040, badShieldHp), MakeFrame(5022, rollFc141), MakeFrame(1016, fin141)),
                    dec141, cat141);
                if (r141c.DirectDamageAudit.Skills["firecracker1016"].Mismatches < 1)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 141c): H12 shielded victim with ChangeHp=-99 did not mismatch.");
                    return 1;
                }

                // 141d (H13): Piñata 5th edge without receipt mismatches; standalone 104011 casterId=0 withholds Match credit!
                var pin141 = new StubUnit { Id = 40, Hero = new StubHero { HeroId = 1040, MonsterType = 11, NodeId = 0, Hp = 20, MaxHp = 20 } };
                int runPin141 = dec141.Register(new StubRunning { Room = new StubRoom { Id = 14103, StartTime = 1700014103, MapId = 82016, Difficulty = 1, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1_141 }, Monsters = new List<StubUnit> { pin141 } } });
                int actPin141 = dec141.Register(new StubActionStart { PlayerId = 40 });
                int rollPin141 = dec141.Register(new StubThrowDice { PlayerId = 40 });
                int mvPin5Steps = dec141.Register(new StubMove { PlayerId = 40, NodeIds = new[] { 0, 1, 2, 3, 4, 5 }, End = true });
                var r141dEdge5 = ReplayEvaluator.EvaluateBytes("v13-r1-h13-edge5",
                    ConcatFrames(MakeFrame(1003, runPin141), MakeFrame(1026, actPin141), MakeFrame(5022, rollPin141), MakeFrame(5028, mvPin5Steps), MakeFrame(1016, fin141)),
                    dec141, cat141);
                if (r141dEdge5.DirectDamageAudit.Skills["pinata1040"].Mismatches < 1)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 141d-1): H13 Piñata 5th movement edge without receipt did not mismatch.");
                    return 1;
                }
                int mvPinStep1 = dec141.Register(new StubMove { PlayerId = 40, NodeIds = new[] { 0, 1 }, End = false });
                int unattr104011 = dec141.Register(new StubAttr { PlayerId = 0, Cause = new StubCause { Id = 104011 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } } } });
                var r141dZeroCaster = ReplayEvaluator.EvaluateBytes("v13-r1-h13-caster0",
                    ConcatFrames(MakeFrame(1003, runPin141), MakeFrame(1026, actPin141), MakeFrame(5022, rollPin141), MakeFrame(5028, mvPinStep1), MakeFrame(1040, unattr104011), MakeFrame(1016, fin141)),
                    dec141, cat141);
                if (r141dZeroCaster.DirectDamageAudit.Skills["pinata1040"].Matches != 0 || r141dZeroCaster.DirectDamageAudit.Skills["pinata1040"].Unresolved < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 141d-2): H13 standalone casterId=0 earned Match (m={r141dZeroCaster.DirectDamageAudit.Skills["pinata1040"].Matches}, u={r141dZeroCaster.DirectDamageAudit.Skills["pinata1040"].Unresolved}).");
                    return 1;
                }

                // 141e (M20): Unrelated caster granting 10711103 MUST NOT satisfy Bear; pre-1026 Gawu stays open across its own ActionStart!
                var p2_141 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 2, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var bear141 = new StubUnit { Id = 73, Hero = new StubHero { HeroId = 1073, MonsterType = 11, NodeId = 0, Hp = 20, MaxHp = 20 } };
                var gawu141 = new StubUnit { Id = 71, Hero = new StubHero { HeroId = 1071, MonsterType = 10, NodeId = 0, Hp = 80, MaxHp = 140, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 711, BuffId = 10711301 } } } };
                int runM20_141 = dec141.Register(new StubRunning { Room = new StubRoom { Id = 14104, StartTime = 1700014104, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1_141, p2_141 }, Monsters = new List<StubUnit> { bear141, gawu141 } } });
                int actBear141 = dec141.Register(new StubActionStart { PlayerId = 73 });
                int castBear141 = dec141.Register(new StubUseEffectCard { PlayerId = 73, UseSkill = true, SkillId = 107301, SkillCds = new Dictionary<int, int> { [107301] = 2 } });
                int dmgBear141 = dec141.Register(new StubAttr { PlayerId = 73, Cause = new StubCause { Id = 107301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } } } });
                int foreignMark = dec141.Register(new StubAttr { PlayerId = 999, Cause = new StubCause { Id = 99999 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 888, BuffId = 10711103 } } } } });
                int rollBear141 = dec141.Register(new StubThrowDice { PlayerId = 73 });
                var r141eBear = ReplayEvaluator.EvaluateBytes("v13-r1-m20-bear",
                    ConcatFrames(MakeFrame(1003, runM20_141), MakeFrame(1026, actBear141), MakeFrame(5056, castBear141), MakeFrame(1040, dmgBear141), MakeFrame(1040, foreignMark), MakeFrame(5022, rollBear141), MakeFrame(1016, fin141)),
                    dec141, cat141);
                if (r141eBear.DirectDamageAudit.Skills["bear1073"].Mismatches < 1)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 141e-1): M20 foreign caster buff op granted Bear 1073 credit.");
                    return 1;
                }
                int gawuHitP1 = dec141.Register(new StubAttr { PlayerId = 71, Cause = new StubCause { Id = 107113 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -3, RealChangeHp = -3, CurrHp = 7, RealHp = 7, MaxHp = 10 } } } });
                int actGawu141 = dec141.Register(new StubActionStart { PlayerId = 71 });
                int gawuHitP2 = dec141.Register(new StubAttr { PlayerId = 71, Cause = new StubCause { Id = 107113 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, ChangeHp = -3, RealChangeHp = -3, CurrHp = 7, RealHp = 7, MaxHp = 10 } } } });
                int rollGawu141 = dec141.Register(new StubThrowDice { PlayerId = 71 });
                var r141eGawu = ReplayEvaluator.EvaluateBytes("v13-r1-m20-gawu",
                    ConcatFrames(MakeFrame(1003, runM20_141), MakeFrame(1040, gawuHitP1), MakeFrame(1026, actGawu141), MakeFrame(1040, gawuHitP2), MakeFrame(5022, rollGawu141), MakeFrame(1016, fin141)),
                    dec141, cat141);
                if (r141eGawu.DirectDamageAudit.Skills["gawu1071"].Mismatches != 0 || r141eGawu.DirectDamageAudit.Skills["gawu1071"].Matches != 2)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 141e-2): M20 pre-1026 Gawu split across ActionStart failed (mis={r141eGawu.DirectDamageAudit.Skills["gawu1071"].Mismatches}, mat={r141eGawu.DirectDamageAudit.Skills["gawu1071"].Matches}).");
                    return 1;
                }

                // 141f (M21): Definite bad HP receipt followed by undecodable 5056 MUST STILL mismatch (never masked into Unresolved)!
                int badFcHp = dec141.Register(new StubAttr { PlayerId = 16, Cause = new StubCause { Id = 101601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -5, RealChangeHp = -5, CurrHp = 5, RealHp = 5, MaxHp = 10 } } } });
                var r141f = ReplayEvaluator.EvaluateBytes("v13-r1-m21-corrupt5056",
                    ConcatFrames(MakeFrame(1003, runH10), MakeFrame(1026, actFc141), MakeFrame(1040, badFcHp), MakeFrame(5056, 999999), MakeFrame(5022, rollFc141), MakeFrame(1016, fin141)),
                    dec141, cat141);
                if (r141f.DirectDamageAudit.Skills["firecracker1016"].Mismatches < 1)
                {
                    Console.Error.WriteLine("SELF-TEST FAILED (Test 141f): M21 later undecodable 5056 masked earlier definite bad HP receipt.");
                    return 1;
                }

                // 141g (M22): Roll 2, move 1 edge (End=false), retransmit 5022(2), end on roadblock 1 edge later -> 0 forced-stop Matches!
                var p0_141 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 7, Hp = 10, MaxHp = 10 } };
                var rbTile2 = new Dictionary<int, StubBuffArray> { [2] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [1] = new StubBuffInfo { UniqueId = 1, BuffId = 210001 } } } };
                int runM22 = dec141.Register(new StubRunning { Room = new StubRoom { Id = 14105, StartTime = 1700014105, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rbTile2, Players = new List<StubUnit> { p0_141 }, Monsters = new List<StubUnit>() } });
                int rollP1_2 = dec141.Register(new StubThrowDice { PlayerId = 1, MovePoint = 2 });
                int mv01 = dec141.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = false });
                int mv12End = dec141.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 2 }, End = true });
                var r141g = ReplayEvaluator.EvaluateBytes("v13-r1-m22-dup5022",
                    ConcatFrames(MakeFrame(1003, runM22), MakeFrame(1026, actP1_141), MakeFrame(5022, rollP1_2), MakeFrame(5028, mv01), MakeFrame(5022, rollP1_2), MakeFrame(5028, mv12End), MakeFrame(1016, fin141)),
                    dec141, cat141);
                if (r141g.MechanicAudit.Mechanics["specialStopsHero"].Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 141g): M22 retransmitted 5022 reset remaining steps and credited natural final step (mat={r141g.MechanicAudit.Mechanics["specialStopsHero"].Matches}).");
                    return 1;
                }

                // 141h (M23): Low-HP high-variant Gawu with every player outside range (>5) MUST earn negUnmarkedOrRange (NOT negHighHpUnmarked)!
                var pFar = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 7, BeBornNodeId = 7, Hp = 10, MaxHp = 10 } };
                int runM23 = dec141.Register(new StubRunning { Room = new StubRoom { Id = 14106, StartTime = 1700014106, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { pFar }, Monsters = new List<StubUnit> { gawu141 } } });
                var r141h = ReplayEvaluator.EvaluateBytes("v13-r1-m23-lowhp-oor",
                    ConcatFrames(MakeFrame(1003, runM23), MakeFrame(1026, actGawu141), MakeFrame(5022, rollGawu141), MakeFrame(1016, fin141)),
                    dec141, cat141);
                var gawuSub = r141h.DirectDamageAudit.Skills["gawu1071"].SubMatches;
                if (gawuSub.ContainsKey("negHighHpUnmarked") || !gawuSub.TryGetValue("negUnmarkedOrRange", out long oorCnt) || oorCnt != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 141h): M23 low-HP out-of-range Gawu earned wrong submatch ({string.Join(",", gawuSub.Select(k => $"{k.Key}={k.Value}"))}).");
                    return 1;
                }
            }

            // Test 142 (V13-R1 Recheck #2 Wave D: H10, H11, H13, M20, M21, M22, M23):
            {
                var cat142 = BuildTestCatalog(82016,
                    "{\"id\":0,\"neighbors\":[1]},{\"id\":1,\"neighbors\":[0,2]},{\"id\":2,\"neighbors\":[1,3]}," +
                    "{\"id\":3,\"neighbors\":[2,4]},{\"id\":4,\"neighbors\":[3,5]},{\"id\":5,\"neighbors\":[4,6]}," +
                    "{\"id\":6,\"neighbors\":[5,7]},{\"id\":7,\"neighbors\":[6]}");
                var dec142 = new StubDecoder();
                int fin142 = dec142.Register(new StubFinish());

                // 142a (H10): R5 -> 1015(R6) -> 1026(P1) -> 1040 raises Firecracker ATK 1->7 & hits Azusa >20 ->
                // first 1113 of R6 restores P1 pre-hit R6 state -> ensuing 1-dmg Firecracker & 3-dmg Azusa MUST match!
                var p1_142 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Cards = new List<int> { 1, 2 } } };
                var fc142 = new StubUnit { Id = 16, Hero = new StubHero { HeroId = 1016, MonsterType = 11, NodeId = 0, Hp = 50, MaxHp = 50, Attack = 1 } };
                var az142 = new StubUnit { Id = 26, Hero = new StubHero { HeroId = 1026, MonsterType = 11, NodeId = 0, Hp = 100, MaxHp = 100 } };
                int runR5_142 = dec142.Register(new StubRunning { Room = new StubRoom { Id = 14201, StartTime = 1700014201, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 5, Players = new List<StubUnit> { p1_142 }, Monsters = new List<StubUnit> { fc142, az142 } } });
                int r6Start = dec142.Register(new StubRoundNotify { Round = 6 });
                int actP1_142 = dec142.Register(new StubActionStart { PlayerId = 1 });
                int mutHints142 = dec142.Register(new StubAttr
                {
                    PlayerId = 1,
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 16, Atk = new StubAtk { PlayerId = 16, CurrAtk = 7 } },
                        new StubEffect { PlayerId = 26, Hp = new StubHp { PlayerId = 26, ChangeHp = -25, RealChangeHp = -25, CurrHp = 75, RealHp = 75, MaxHp = 100 } }
                    }
                });
                int snapR6P1 = dec142.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { Id = 14201, StartTime = 1700014201, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 6, Players = new List<StubUnit> { p1_142 }, Monsters = new List<StubUnit> { fc142, az142 } } });
                int actFc142 = dec142.Register(new StubActionStart { PlayerId = 16 });
                int dmgFc1_142 = dec142.Register(new StubAttr { PlayerId = 16, Cause = new StubCause { Id = 101601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -1, RealChangeHp = -1, CurrHp = 9, RealHp = 9, MaxHp = 10 } } } });
                int rollFc142 = dec142.Register(new StubThrowDice { PlayerId = 16 });
                int actAz142 = dec142.Register(new StubActionStart { PlayerId = 26 });
                int dmgAz3_142 = dec142.Register(new StubAttr { PlayerId = 26, Cause = new StubCause { Id = 102601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -3, RealChangeHp = -3, CurrHp = 6, RealHp = 6, MaxHp = 10 } } } });
                int rollAz142 = dec142.Register(new StubThrowDice { PlayerId = 26 });
                var r142a = ReplayEvaluator.EvaluateBytes("v13-r1-r2-h10",
                    ConcatFrames(MakeFrame(1003, runR5_142), MakeFrame(1015, r6Start), MakeFrame(1026, actP1_142), MakeFrame(1040, mutHints142),
                        MakeFrame(1113, snapR6P1), MakeFrame(1026, actFc142), MakeFrame(1040, dmgFc1_142), MakeFrame(5022, rollFc142),
                        MakeFrame(1026, actAz142), MakeFrame(1040, dmgAz3_142), MakeFrame(5022, rollAz142), MakeFrame(1016, fin142)),
                    dec142, cat142);
                if (r142a.DirectDamageAudit.TotalMismatches != 0 ||
                    r142a.DirectDamageAudit.Skills["firecracker1016"].Matches != 1 ||
                    r142a.DirectDamageAudit.Skills["azusa1026"].Matches != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 142a): H10 R5->R6 first 1113 leaked mutated hints (mis={r142a.DirectDamageAudit.TotalMismatches}, fc={r142a.DirectDamageAudit.Skills["firecracker1016"].Matches}, az={r142a.DirectDamageAudit.Skills["azusa1026"].Matches}).");
                    return 1;
                }

                // 142b (H11): Save R5 1113(P1), start Firecracker, valid 1040 + 5022, restore SAME R5 1113(P1), finish -> 0 Matches, >=1 Unresolved!
                int snapR5P1 = dec142.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { Id = 14201, StartTime = 1700014201, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 5, Players = new List<StubUnit> { p1_142 }, Monsters = new List<StubUnit> { fc142 } } });
                var r142b = ReplayEvaluator.EvaluateBytes("v13-r1-r2-h11",
                    ConcatFrames(MakeFrame(1003, runR5_142), MakeFrame(1113, snapR5P1), MakeFrame(1026, actFc142),
                        MakeFrame(1040, dmgFc1_142), MakeFrame(5022, rollFc142), MakeFrame(1113, snapR5P1), MakeFrame(1016, fin142)),
                    dec142, cat142);
                if (r142b.DirectDamageAudit.Skills["firecracker1016"].Matches != 0 ||
                    r142b.DirectDamageAudit.Skills["firecracker1016"].Unresolved < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 142b): H11 same-round rewind earned Match (m={r142b.DirectDamageAudit.Skills["firecracker1016"].Matches}, u={r142b.DirectDamageAudit.Skills["firecracker1016"].Unresolved}).");
                    return 1;
                }

                // 142c (H13): Piñata on 0, player on 1, 5028 [0,1] End=true + valid 104011 + next player's 1026 -> Mismatch & 0 Matches (1 of 4 edges)!
                var pin142 = new StubUnit { Id = 40, Hero = new StubHero { HeroId = 1040, MonsterType = 11, NodeId = 0, Hp = 20, MaxHp = 20 } };
                int runPin142 = dec142.Register(new StubRunning { Room = new StubRoom { Id = 14202, StartTime = 1700014202, MapId = 82016, Difficulty = 1, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1_142 }, Monsters = new List<StubUnit> { pin142 } } });
                int actPin142 = dec142.Register(new StubActionStart { PlayerId = 40 });
                int rollPin142 = dec142.Register(new StubThrowDice { PlayerId = 40 });
                int mvPinShort = dec142.Register(new StubMove { PlayerId = 40, NodeIds = new[] { 0, 1 }, End = true });
                int hitPin142 = dec142.Register(new StubAttr { PlayerId = 40, Cause = new StubCause { Id = 104011 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } } } });
                var r142c = ReplayEvaluator.EvaluateBytes("v13-r1-r2-h13",
                    ConcatFrames(MakeFrame(1003, runPin142), MakeFrame(1026, actPin142), MakeFrame(5022, rollPin142),
                        MakeFrame(5028, mvPinShort), MakeFrame(1040, hitPin142), MakeFrame(1026, actP1_142), MakeFrame(1016, fin142)),
                    dec142, cat142);
                if (r142c.DirectDamageAudit.Skills["pinata1040"].Mismatches < 1 || r142c.DirectDamageAudit.Skills["pinata1040"].Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 142c): H13 truncated 1-of-4 Piñata route earned Match (mis={r142c.DirectDamageAudit.Skills["pinata1040"].Mismatches}, m={r142c.DirectDamageAudit.Skills["pinata1040"].Matches}).");
                    return 1;
                }

                // 142d (M20): Gawu foreign-cause 99999 Op=2 remove & Bear conflicting Buff.Source.Id=99999 grant MUST both mismatch!
                var p1Marked = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 501, BuffId = 10711103 } } } };
                var gawuHigh142 = new StubUnit { Id = 71, Hero = new StubHero { HeroId = 1071, MonsterType = 10, NodeId = 0, Hp = 120, MaxHp = 140, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 711, BuffId = 10711301 } } } };
                int runGawu142 = dec142.Register(new StubRunning { Room = new StubRoom { Id = 14203, StartTime = 1700014203, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1Marked }, Monsters = new List<StubUnit> { gawuHigh142 } } });
                int actGawu142 = dec142.Register(new StubActionStart { PlayerId = 71 });
                int hitGawu142 = dec142.Register(new StubAttr { PlayerId = 71, Cause = new StubCause { Id = 107113 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -3, RealChangeHp = -3, CurrHp = 7, RealHp = 7, MaxHp = 10 } } } });
                int foreignDel = dec142.Register(new StubAttr { PlayerId = 0, Cause = new StubCause { Id = 99999 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 501, BuffId = 10711103 } } } } });
                int rollGawu142 = dec142.Register(new StubThrowDice { PlayerId = 71 });
                var r142dGawu = ReplayEvaluator.EvaluateBytes("v13-r1-r2-m20-gawu",
                    ConcatFrames(MakeFrame(1003, runGawu142), MakeFrame(1026, actGawu142), MakeFrame(1040, hitGawu142), MakeFrame(1040, foreignDel), MakeFrame(5022, rollGawu142), MakeFrame(1016, fin142)),
                    dec142, cat142);
                if (r142dGawu.DirectDamageAudit.Skills["gawu1071"].Mismatches < 1 || r142dGawu.DirectDamageAudit.Skills["gawu1071"].Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 142d-1): M20 Gawu foreign cause 99999 Op=2 credited consume.");
                    return 1;
                }
                var bear142 = new StubUnit { Id = 73, Hero = new StubHero { HeroId = 1073, MonsterType = 11, NodeId = 0, Hp = 20, MaxHp = 20 } };
                int runBear142 = dec142.Register(new StubRunning { Room = new StubRoom { Id = 14204, StartTime = 1700014204, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1_142 }, Monsters = new List<StubUnit> { bear142 } } });
                int actBear142 = dec142.Register(new StubActionStart { PlayerId = 73 });
                int castBear142 = dec142.Register(new StubUseEffectCard { PlayerId = 73, UseSkill = true, SkillId = 107301, SkillCds = new Dictionary<int, int> { [107301] = 2 } });
                int dmgBear142 = dec142.Register(new StubAttr
                {
                    PlayerId = 73, Cause = new StubCause { Id = 107301 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } },
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 601, BuffId = 10711103, Source = new StubBuffSource { Id = 99999 } } } }
                    }
                });
                int rollBear142 = dec142.Register(new StubThrowDice { PlayerId = 73 });
                var r142dBear = ReplayEvaluator.EvaluateBytes("v13-r1-r2-m20-bear",
                    ConcatFrames(MakeFrame(1003, runBear142), MakeFrame(1026, actBear142), MakeFrame(5056, castBear142), MakeFrame(1040, dmgBear142), MakeFrame(5022, rollBear142), MakeFrame(1016, fin142)),
                    dec142, cat142);
                if (r142dBear.DirectDamageAudit.Skills["bear1073"].Mismatches < 1 || r142dBear.DirectDamageAudit.Skills["bear1073"].Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 142d-2): M20 Bear conflicting Buff.Source.Id=99999 earned Match.");
                    return 1;
                }

                // 142e (M21): Two players in Azusa range: P1 (10 HP, 2 known cards), P2 (unknown hand); P1 gets 8-dmg receipt -> Mismatch >= 1!
                var p2UnkHand = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 2, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Cards = null } };
                int runAz142 = dec142.Register(new StubRunning { Room = new StubRoom { Id = 14205, StartTime = 1700014205, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1_142, p2UnkHand }, Monsters = new List<StubUnit> { az142 } } });
                int badAz8 = dec142.Register(new StubAttr { PlayerId = 26, Cause = new StubCause { Id = 102601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -8, RealChangeHp = -8, CurrHp = 2, RealHp = 2, MaxHp = 10 } } } });
                var r142e = ReplayEvaluator.EvaluateBytes("v13-r1-r2-m21",
                    ConcatFrames(MakeFrame(1003, runAz142), MakeFrame(1026, actAz142), MakeFrame(1040, badAz8), MakeFrame(5022, rollAz142), MakeFrame(1016, fin142)),
                    dec142, cat142);
                if (r142e.DirectDamageAudit.Skills["azusa1026"].Mismatches < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 142e): M21 P2 unknown hand masked P1 definite 8-dmg contradiction (mis={r142e.DirectDamageAudit.Skills["azusa1026"].Mismatches}, u={r142e.DirectDamageAudit.Skills["azusa1026"].Unresolved}).");
                    return 1;
                }

                // 142f (M22): Roadblock on 2; P1 rolls 3, moves 0->1 End=false; start P2, start P1 without new roll, move 1->2 End=true -> 0 forced-stop Matches!
                var p0_142 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 7, Hp = 10, MaxHp = 10 } };
                var p2_142 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 5, BeBornNodeId = 7, Hp = 10, MaxHp = 10 } };
                var rb2_142 = new Dictionary<int, StubBuffArray> { [2] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [1] = new StubBuffInfo { UniqueId = 1, BuffId = 210001 } } } };
                int runM22_142 = dec142.Register(new StubRunning { Room = new StubRoom { Id = 14206, StartTime = 1700014206, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rb2_142, Players = new List<StubUnit> { p0_142, p2_142 }, Monsters = new List<StubUnit>() } });
                int rollP1_3 = dec142.Register(new StubThrowDice { PlayerId = 1, MovePoint = 3 });
                int mv01_142 = dec142.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = false });
                int actP2_142 = dec142.Register(new StubActionStart { PlayerId = 2 });
                int mv12_142 = dec142.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 2 }, End = true });
                var r142f = ReplayEvaluator.EvaluateBytes("v13-r1-r2-m22",
                    ConcatFrames(MakeFrame(1003, runM22_142), MakeFrame(1026, actP1_142), MakeFrame(5022, rollP1_3), MakeFrame(5028, mv01_142),
                        MakeFrame(1026, actP2_142), MakeFrame(1026, actP1_142), MakeFrame(5028, mv12_142), MakeFrame(1016, fin142)),
                    dec142, cat142);
                if (r142f.MechanicAudit.Mechanics["specialStopsHero"].Matches != 0 || r142f.MechanicAudit.Mechanics["specialStopsHero"].Unresolved < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 142f): M22 stale prior-turn RemainingRollSteps earned roadblockForcedStop (m={r142f.MechanicAudit.Mechanics["specialStopsHero"].Matches}, u={r142f.MechanicAudit.Mechanics["specialStopsHero"].Unresolved}).");
                    return 1;
                }

                // 142g (M23): Gawu 10711301 with Hp=80, MaxHp=0 and in-range unmarked player -> Unresolved (0 negHighHpUnmarked)!
                var gawuNoMax = new StubUnit { Id = 71, Hero = new StubHero { HeroId = 1071, MonsterType = 10, NodeId = 0, Hp = 80, MaxHp = 0, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 711, BuffId = 10711301 } } } };
                int runM23_142 = dec142.Register(new StubRunning { Room = new StubRoom { Id = 14207, StartTime = 1700014207, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1_142 }, Monsters = new List<StubUnit> { gawuNoMax } } });
                var r142g = ReplayEvaluator.EvaluateBytes("v13-r1-r2-m23",
                    ConcatFrames(MakeFrame(1003, runM23_142), MakeFrame(1026, actGawu142), MakeFrame(5022, rollGawu142), MakeFrame(1016, fin142)),
                    dec142, cat142);
                if (r142g.DirectDamageAudit.Skills["gawu1071"].Matches != 0 || r142g.DirectDamageAudit.Skills["gawu1071"].Unresolved < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 142g): M23 Gawu MaxHp=0 earned Match instead of Unresolved (m={r142g.DirectDamageAudit.Skills["gawu1071"].Matches}, u={r142g.DirectDamageAudit.Skills["gawu1071"].Unresolved}).");
                    return 1;
                }
            }

            // Test 143 (V13-R1 Recheck #3 Wave R3-2: M22, H10/H11, H13, M19, M20, M21):
            {
                var cat143 = BuildTestCatalog(82016,
                    "{\"id\":0,\"neighbors\":[1]},{\"id\":1,\"neighbors\":[0,2]},{\"id\":2,\"neighbors\":[1,3]}," +
                    "{\"id\":3,\"neighbors\":[2,4]},{\"id\":4,\"neighbors\":[3,5]},{\"id\":5,\"neighbors\":[4,6]}," +
                    "{\"id\":6,\"neighbors\":[5,7]},{\"id\":7,\"neighbors\":[6]}");
                var dec143 = new StubDecoder();
                int fin143 = dec143.Register(new StubFinish());

                // 143a (M22): Roadblock on 2; P1 rolls 2, moves 0->1, retransmits 1026(P1) & 5022(2), ends on 2 -> 0 forced-stop Matches!
                var p0_143 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 7, Hp = 10, MaxHp = 10, Cards = new List<int> { 1, 2 } } };
                var rb2_143 = new Dictionary<int, StubBuffArray> { [2] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [1] = new StubBuffInfo { UniqueId = 1, BuffId = 210001 } } } };
                int runM22_143 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 14301, StartTime = 1700014301, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rb2_143, Players = new List<StubUnit> { p0_143 }, Monsters = new List<StubUnit>() } });
                int actP1_143 = dec143.Register(new StubActionStart { PlayerId = 1 });
                int rollP1_2 = dec143.Register(new StubThrowDice { PlayerId = 1, MovePoint = 2 });
                int mv01_143 = dec143.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = false });
                int mv12_143 = dec143.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 2 }, End = true });
                var r143a = ReplayEvaluator.EvaluateBytes("v13-r1-r3-m22",
                    ConcatFrames(MakeFrame(1003, runM22_143), MakeFrame(1026, actP1_143), MakeFrame(5022, rollP1_2), MakeFrame(5028, mv01_143),
                        MakeFrame(1026, actP1_143), MakeFrame(5022, rollP1_2), MakeFrame(5028, mv12_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r143a.MechanicAudit.Mechanics["specialStopsHero"].Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 143a): M22 retransmitted 1026+5022 credited natural last step (m={r143a.MechanicAudit.Mechanics["specialStopsHero"].Matches}).");
                    return 1;
                }

                // 143b (H10/H11): R5 -> 1015(6) -> P1 -> Fc (valid 1-dmg + roll + ATK->7) -> restore P1 via FIRST R6 1113 -> Fc valid 1-dmg -> 1 match, 0 mismatches, 1 unresolved!
                var p1_143 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Cards = new List<int> { 1, 2 } } };
                var fc143 = new StubUnit { Id = 16, Hero = new StubHero { HeroId = 1016, MonsterType = 11, NodeId = 0, Hp = 50, MaxHp = 50, Attack = 1 } };
                int runR5_143 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 14302, StartTime = 1700014302, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 5, Players = new List<StubUnit> { p1_143 }, Monsters = new List<StubUnit> { fc143 } } });
                int r6_143 = dec143.Register(new StubRoundNotify { Round = 6 });
                int actFc143 = dec143.Register(new StubActionStart { PlayerId = 16 });
                int dmgFc1_143 = dec143.Register(new StubAttr { PlayerId = 16, Cause = new StubCause { Id = 101601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -1, RealChangeHp = -1, CurrHp = 9, RealHp = 9, MaxHp = 10 } } } });
                int rollFc143 = dec143.Register(new StubThrowDice { PlayerId = 16 });
                int atk7_143 = dec143.Register(new StubAttr { PlayerId = 16, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 16, Atk = new StubAtk { PlayerId = 16, CurrAtk = 7 } } } });
                int snapR6P1_143 = dec143.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { Id = 14302, StartTime = 1700014302, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 6, Players = new List<StubUnit> { p1_143 }, Monsters = new List<StubUnit> { fc143 } } });
                var r143b = ReplayEvaluator.EvaluateBytes("v13-r1-r3-h10h11",
                    ConcatFrames(MakeFrame(1003, runR5_143), MakeFrame(1015, r6_143), MakeFrame(1026, actP1_143),
                        MakeFrame(1026, actFc143), MakeFrame(1040, dmgFc1_143), MakeFrame(5022, rollFc143), MakeFrame(1040, atk7_143),
                        MakeFrame(1113, snapR6P1_143), MakeFrame(1026, actFc143), MakeFrame(1040, dmgFc1_143), MakeFrame(5022, rollFc143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                var fcRes143 = r143b.DirectDamageAudit.Skills["firecracker1016"];
                if (fcRes143.Matches != 1 || fcRes143.Mismatches != 0 || fcRes143.Unresolved < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 143b): H10/H11 R6 rewind before first R6 1113 failed (m={fcRes143.Matches}, mis={fcRes143.Mismatches}, u={fcRes143.Unresolved}).");
                    return 1;
                }

                // 143c (H13): Piñata on 0, roll, 5028 [0] End=true, next player's 1026 -> Mismatch >= 1 (0 of 4 edges)!
                var pin143 = new StubUnit { Id = 40, Hero = new StubHero { HeroId = 1040, MonsterType = 11, NodeId = 0, Hp = 20, MaxHp = 20 } };
                int runPin143 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 14303, StartTime = 1700014303, MapId = 82016, Difficulty = 1, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1_143 }, Monsters = new List<StubUnit> { pin143 } } });
                int actPin143 = dec143.Register(new StubActionStart { PlayerId = 40 });
                int rollPin143 = dec143.Register(new StubThrowDice { PlayerId = 40 });
                int mvPinZero = dec143.Register(new StubMove { PlayerId = 40, NodeIds = new[] { 0 }, End = true });
                var r143c = ReplayEvaluator.EvaluateBytes("v13-r1-r3-h13",
                    ConcatFrames(MakeFrame(1003, runPin143), MakeFrame(1026, actPin143), MakeFrame(5022, rollPin143),
                        MakeFrame(5028, mvPinZero), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r143c.DirectDamageAudit.Skills["pinata1040"].Mismatches < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 143c): H13 zero-edge Piñata turn missed Mismatch (mis={r143c.DirectDamageAudit.Skills["pinata1040"].Mismatches}).");
                    return 1;
                }

                // 143d (Empirical Azusa 10261101 rule, 89/89 real replays):
                // 1) >20 hit DURING Azusa's own turn (R1) is cleared at end of Azusa's turn -> R2 Azusa casts 102601 (0 mismatches)!
                // 2) >20 hit DURING P1's turn AFTER Azusa's turn (R2) persists across R3 RoundStart -> R3 Azusa disabled (0 mismatches)!
                var az143 = new StubUnit { Id = 26, Hero = new StubHero { HeroId = 1026, MonsterType = 11, NodeId = 0, Hp = 100, MaxHp = 100 } };
                int runAz143 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 14304, StartTime = 1700014304, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1_143 }, Monsters = new List<StubUnit> { az143 } } });
                int actAz143 = dec143.Register(new StubActionStart { PlayerId = 26 });
                int dmgAz3_143 = dec143.Register(new StubAttr { PlayerId = 26, Cause = new StubCause { Id = 102601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -3, RealChangeHp = -3, CurrHp = 7, RealHp = 7, MaxHp = 10 } } } });
                int dmgAz3_r2_143 = dec143.Register(new StubAttr { PlayerId = 26, Cause = new StubCause { Id = 102601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -3, RealChangeHp = -3, CurrHp = 4, RealHp = 4, MaxHp = 10 } } } });
                int rollAz143 = dec143.Register(new StubThrowDice { PlayerId = 26 });
                int counterAz25 = dec143.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 26, Hp = new StubHp { PlayerId = 26, ChangeHp = -25, RealChangeHp = -25, CurrHp = 75, RealHp = 75, MaxHp = 100 } } } });
                int counterAz25_r2 = dec143.Register(new StubAttr { PlayerId = 1, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 26, Hp = new StubHp { PlayerId = 26, ChangeHp = -25, RealChangeHp = -25, CurrHp = 50, RealHp = 50, MaxHp = 100 } } } });
                int r2_143 = dec143.Register(new StubRoundNotify { Round = 2 });
                int r3_143 = dec143.Register(new StubRoundNotify { Round = 3 });
                var r143d = ReplayEvaluator.EvaluateBytes("v13-r1-r3-m19",
                    ConcatFrames(MakeFrame(1003, runAz143),
                        MakeFrame(1026, actAz143), MakeFrame(1040, dmgAz3_143), MakeFrame(5022, rollAz143), MakeFrame(1040, counterAz25),
                        MakeFrame(1026, actP1_143),
                        MakeFrame(1015, r2_143), MakeFrame(1026, actAz143), MakeFrame(1040, dmgAz3_r2_143), MakeFrame(5022, rollAz143),
                        MakeFrame(1026, actP1_143), MakeFrame(1040, counterAz25_r2),
                        MakeFrame(1015, r3_143), MakeFrame(1026, actAz143), MakeFrame(5022, rollAz143),
                        MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r143d.DirectDamageAudit.Skills["azusa1026"].Mismatches != 0 || r143d.DirectDamageAudit.Skills["azusa1026"].Matches != 3)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 143d): Empirical Azusa 1026 own-turn clear / cross-round disable mismatch (m={r143d.DirectDamageAudit.Skills["azusa1026"].Matches}, mis={r143d.DirectDamageAudit.Skills["azusa1026"].Mismatches}).");
                    return 1;
                }

                // 143e (M20): Gawu hits victim holding UID 501; Op=2 with buffId=10711103 but nonexistent UID 99999 MUST mismatch!
                var p1Mk143 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 501, BuffId = 10711103 } } } };
                var gawu143 = new StubUnit { Id = 71, Hero = new StubHero { HeroId = 1071, MonsterType = 10, NodeId = 0, Hp = 120, MaxHp = 140, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 711, BuffId = 10711301 } } } };
                int runGawu143 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 14305, StartTime = 1700014305, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1Mk143 }, Monsters = new List<StubUnit> { gawu143 } } });
                int actGawu143 = dec143.Register(new StubActionStart { PlayerId = 71 });
                int hitGawu143 = dec143.Register(new StubAttr { PlayerId = 71, Cause = new StubCause { Id = 107113 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -3, RealChangeHp = -3, CurrHp = 7, RealHp = 7, MaxHp = 10 } } } });
                int wrongUidDel = dec143.Register(new StubAttr { PlayerId = 71, Cause = new StubCause { Id = 107113 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 99999, BuffId = 10711103 } } } } });
                int rollGawu143 = dec143.Register(new StubThrowDice { PlayerId = 71 });
                var r143e = ReplayEvaluator.EvaluateBytes("v13-r1-r3-m20",
                    ConcatFrames(MakeFrame(1003, runGawu143), MakeFrame(1026, actGawu143), MakeFrame(1040, hitGawu143), MakeFrame(1040, wrongUidDel), MakeFrame(5022, rollGawu143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r143e.DirectDamageAudit.Skills["gawu1071"].Mismatches < 1 || r143e.DirectDamageAudit.Skills["gawu1071"].Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 143e): M20 nonexistent UID 99999 Op=2 credited Gawu consume.");
                    return 1;
                }

                // 143f (M21): Known-hand P1 valid 3-dmg Azusa receipt + unknown-hand P2 impossible 8-dmg receipt (empty complete buffs) -> Mismatch >= 1!
                var p2Unk143 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 2, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Cards = null } };
                int runM21_143 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 14306, StartTime = 1700014306, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1_143, p2Unk143 }, Monsters = new List<StubUnit> { az143 } } });
                int p2Bad8 = dec143.Register(new StubAttr { PlayerId = 26, Cause = new StubCause { Id = 102601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, ChangeHp = -8, RealChangeHp = -8, CurrHp = 2, RealHp = 2, MaxHp = 10 } } } });
                var r143f = ReplayEvaluator.EvaluateBytes("v13-r1-r3-m21",
                    ConcatFrames(MakeFrame(1003, runM21_143), MakeFrame(1026, actAz143), MakeFrame(1040, dmgAz3_143), MakeFrame(1040, p2Bad8), MakeFrame(5022, rollAz143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r143f.DirectDamageAudit.Skills["azusa1026"].Mismatches < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 143f): M21 impossible 8-dmg receipt on unknown-hand P2 did not mismatch (mis={r143f.DirectDamageAudit.Skills["azusa1026"].Mismatches}, u={r143f.DirectDamageAudit.Skills["azusa1026"].Unresolved}).");
                    return 1;
                }

                // Test 144 (V13-R1 Recheck #4: H11 same-actor Firecracker rewind, M19 forward 1113 Azusa handoff, M20 delete map key 99999):
                // 144a (H11): Enter R6 via 1015 -> Firecracker deals 1 dmg -> rewind Firecracker to start of its OWN turn via first R6 1113 restoring P1 HP -> replay valid 1-dmg receipt -> 1 match, 0 mismatches, 1 unresolved!
                var fc144 = new StubUnit { Id = 16, Hero = new StubHero { HeroId = 1016, MonsterType = 10, NodeId = 0, Hp = 50, MaxHp = 50, Attack = 1 } };
                var p1_144 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                int runFc144 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 14401, StartTime = 1700014401, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 5, Players = new List<StubUnit> { p1_144 }, Monsters = new List<StubUnit> { fc144 } } });
                int r6_144 = dec143.Register(new StubRoundNotify { Round = 6 });
                int actFc144 = dec143.Register(new StubActionStart { PlayerId = 16 });
                int dmgFc1_144 = dec143.Register(new StubAttr { PlayerId = 16, Cause = new StubCause { Id = 101601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -1, RealChangeHp = -1, CurrHp = 9, RealHp = 9, MaxHp = 10 } } } });
                int snapFcRewind144 = dec143.Register(new StubSnap { PlayerId = 16, Room = new StubRoom { Id = 14401, StartTime = 1700014401, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 6, Players = new List<StubUnit> { p1_144 }, Monsters = new List<StubUnit> { fc144 } } });
                int rollFc144 = dec143.Register(new StubThrowDice { PlayerId = 16 });
                var r144a = ReplayEvaluator.EvaluateBytes("v13-r1-r4-h11",
                    ConcatFrames(MakeFrame(1003, runFc144), MakeFrame(1015, r6_144), MakeFrame(1026, actFc144), MakeFrame(1040, dmgFc1_144),
                        MakeFrame(1113, snapFcRewind144), MakeFrame(1040, dmgFc1_144), MakeFrame(5022, rollFc144), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r144a.DirectDamageAudit.Skills["firecracker1016"].Matches != 1 ||
                    r144a.DirectDamageAudit.Skills["firecracker1016"].Mismatches != 0 ||
                    r144a.DirectDamageAudit.Skills["firecracker1016"].Unresolved != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 144a): H11 same-actor Firecracker rewind mismatch (m={r144a.DirectDamageAudit.Skills["firecracker1016"].Matches}, mis={r144a.DirectDamageAudit.Skills["firecracker1016"].Mismatches}, u={r144a.DirectDamageAudit.Skills["firecracker1016"].Unresolved}).");
                    return 1;
                }

                // 144b (M19): Azusa takes 25 on her own turn -> forward handoff directly via 1113(P1) (no 1026(P1)!) -> R2 Azusa valid cast MUST match (0 mismatches)!
                var az144 = new StubUnit { Id = 26, Hero = new StubHero { HeroId = 1026, MonsterType = 11, NodeId = 0, Hp = 75, MaxHp = 100 } };
                var p1Post144 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 7, MaxHp = 10, Cards = new List<int> { 1, 2 } } };
                int snapHandoffP1_144 = dec143.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { Id = 14304, StartTime = 1700014304, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1Post144 }, Monsters = new List<StubUnit> { az144 } } });
                var r144b = ReplayEvaluator.EvaluateBytes("v13-r1-r4-m19",
                    ConcatFrames(MakeFrame(1003, runAz143), MakeFrame(1026, actAz143), MakeFrame(1040, dmgAz3_143), MakeFrame(5022, rollAz143), MakeFrame(1040, counterAz25),
                        MakeFrame(1113, snapHandoffP1_144),
                        MakeFrame(1015, r2_143), MakeFrame(1026, actAz143), MakeFrame(1040, dmgAz3_r2_143), MakeFrame(5022, rollAz143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r144b.DirectDamageAudit.Skills["azusa1026"].Mismatches != 0 || r144b.DirectDamageAudit.Skills["azusa1026"].Matches != 2)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 144b): M19 forward 1113(P1) handoff kept Azusa own-turn disable (m={r144b.DirectDamageAudit.Skills["azusa1026"].Matches}, mis={r144b.DirectDamageAudit.Skills["azusa1026"].Mismatches}).");
                    return 1;
                }

                // 144c (M20): Gawu Op=2 delete map has key 99999 with nested UniqueId=0 while victim holds UID 501 -> MUST mismatch!
                int wrongMapKeyDel = dec143.Register(new StubAttr
                {
                    PlayerId = 71,
                    Cause = new StubCause { Id = 107113 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect
                        {
                            PlayerId = 1,
                            Buff = new StubBuffOp
                            {
                                Op = 2,
                                Buffs = new Dictionary<long, object> { [99999L] = new StubBuffInfo { UniqueId = 0, BuffId = 10711103 } }
                            }
                        }
                    }
                });
                var r144c = ReplayEvaluator.EvaluateBytes("v13-r1-r4-m20",
                    ConcatFrames(MakeFrame(1003, runGawu143), MakeFrame(1026, actGawu143), MakeFrame(1040, hitGawu143), MakeFrame(1040, wrongMapKeyDel), MakeFrame(5022, rollGawu143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r144c.DirectDamageAudit.Skills["gawu1071"].Mismatches < 1 || r144c.DirectDamageAudit.Skills["gawu1071"].Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 144c): M20 delete map key 99999 with nested UID=0 credited Gawu consume (m={r144c.DirectDamageAudit.Skills["gawu1071"].Matches}, mis={r144c.DirectDamageAudit.Skills["gawu1071"].Mismatches}).");
                    return 1;
                }

                // Test 145 (V13-R1 Recheck #5: H11 forward same-actor 1113 with missing damage keeps mismatch; M20 map key 0 rejects held UID 501):
                // 145a (H11): Firecracker casts 5056 and rolls WITHOUT damage receipt; inserting a forward same-actor 1113 with unchanged victim HP MUST still record 1 mismatch on handoff!
                int castFc145 = dec143.Register(new StubUseEffectCard { PlayerId = 16, SkillId = 101601, UseSkill = true });
                var r145a = ReplayEvaluator.EvaluateBytes("v13-r1-r5-h11",
                    ConcatFrames(MakeFrame(1003, runFc144), MakeFrame(1015, r6_144), MakeFrame(1026, actFc144), MakeFrame(5056, castFc145),
                        MakeFrame(5022, rollFc144), MakeFrame(1113, snapFcRewind144), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r145a.DirectDamageAudit.Skills["firecracker1016"].Mismatches < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 145a): H11 forward same-actor 1113 after missing-damage cast+roll hid mismatch (m={r145a.DirectDamageAudit.Skills["firecracker1016"].Matches}, mis={r145a.DirectDamageAudit.Skills["firecracker1016"].Mismatches}, u={r145a.DirectDamageAudit.Skills["firecracker1016"].Unresolved}).");
                    return 1;
                }

                // 145b (M20): Gawu Op=2 delete map has explicit key 0 with nested UniqueId=0 while victim holds UID 501 -> MUST mismatch!
                int zeroMapKeyDel = dec143.Register(new StubAttr
                {
                    PlayerId = 71,
                    Cause = new StubCause { Id = 107113 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect
                        {
                            PlayerId = 1,
                            Buff = new StubBuffOp
                            {
                                Op = 2,
                                Buffs = new Dictionary<long, object> { [0L] = new StubBuffInfo { UniqueId = 0, BuffId = 10711103 } }
                            }
                        }
                    }
                });
                var r145b = ReplayEvaluator.EvaluateBytes("v13-r1-r5-m20",
                    ConcatFrames(MakeFrame(1003, runGawu143), MakeFrame(1026, actGawu143), MakeFrame(1040, hitGawu143), MakeFrame(1040, zeroMapKeyDel), MakeFrame(5022, rollGawu143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r145b.DirectDamageAudit.Skills["gawu1071"].Mismatches < 1 || r145b.DirectDamageAudit.Skills["gawu1071"].Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 145b): M20 delete map key 0 with nested UID=0 credited Gawu consume (m={r145b.DirectDamageAudit.Skills["gawu1071"].Matches}, mis={r145b.DirectDamageAudit.Skills["gawu1071"].Mismatches}).");
                    return 1;
                }

                // Test 146 (V13-R1 Recheck #6: H11 forward same-actor 1113 with matching ATK 7 keeps mismatch; M20 explicit held key 0 rejects delete key 99999):
                // 146a (H11): Firecracker casts+rolls without damage receipt, receives ATK->7, then forward same-actor 1113 ALSO showing Attack=7 & unchanged victim HP -> handoff MUST record 1 mismatch!
                int fcAtkTo7_146 = dec143.Register(new StubAttr
                {
                    PlayerId = 16,
                    EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 16, Atk = new StubAtk { PlayerId = 16, CurrAtk = 7 } } }
                });
                var fcSnapAtk7 = new StubUnit { Id = 16, Hero = new StubHero { HeroId = 1016, MonsterType = 11, NodeId = 0, Hp = 50, MaxHp = 50, Attack = 7 } };
                var p1Unch146 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                int snapFcFwdAtk7 = dec143.Register(new StubSnap
                {
                    PlayerId = 16,
                    Room = new StubRoom { Id = 14306, StartTime = 1700014306, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 6, Players = new List<StubUnit> { p1Unch146 }, Monsters = new List<StubUnit> { fcSnapAtk7 } }
                });
                var r146a = ReplayEvaluator.EvaluateBytes("v13-r1-r6-h11-fwd",
                    ConcatFrames(MakeFrame(1003, runFc144), MakeFrame(1015, r6_144), MakeFrame(1026, actFc144), MakeFrame(5056, castFc145),
                        MakeFrame(5022, rollFc144), MakeFrame(1040, fcAtkTo7_146), MakeFrame(1113, snapFcFwdAtk7), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r146a.DirectDamageAudit.Skills["firecracker1016"].Mismatches < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 146a): H11 forward same-actor 1113 with matching Attack=7 hid mismatch (m={r146a.DirectDamageAudit.Skills["firecracker1016"].Matches}, mis={r146a.DirectDamageAudit.Skills["firecracker1016"].Mismatches}, u={r146a.DirectDamageAudit.Skills["firecracker1016"].Unresolved}).");
                    return 1;
                }
                // Also confirm genuine rewind same-actor 1113 restoring Attack=1 still aborts cleanly as Unresolved!
                var fcSnapAtk1 = new StubUnit { Id = 16, Hero = new StubHero { HeroId = 1016, MonsterType = 11, NodeId = 0, Hp = 50, MaxHp = 50, Attack = 1 } };
                int snapFcRewAtk1 = dec143.Register(new StubSnap
                {
                    PlayerId = 16,
                    Room = new StubRoom { Id = 14306, StartTime = 1700014306, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 6, Players = new List<StubUnit> { p1Unch146 }, Monsters = new List<StubUnit> { fcSnapAtk1 } }
                });
                var r146aRew = ReplayEvaluator.EvaluateBytes("v13-r1-r6-h11-rew",
                    ConcatFrames(MakeFrame(1003, runFc144), MakeFrame(1015, r6_144), MakeFrame(1026, actFc144), MakeFrame(5056, castFc145),
                        MakeFrame(5022, rollFc144), MakeFrame(1040, fcAtkTo7_146), MakeFrame(1113, snapFcRewAtk1), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r146aRew.DirectDamageAudit.Skills["firecracker1016"].Mismatches != 0 || r146aRew.DirectDamageAudit.Skills["firecracker1016"].Unresolved < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 146a-rew): H11 rewind same-actor 1113 restoring Attack=1 failed (mis={r146aRew.DirectDamageAudit.Skills["firecracker1016"].Mismatches}, u={r146aRew.DirectDamageAudit.Skills["firecracker1016"].Unresolved}).");
                    return 1;
                }

                // 146b (M20): Gawu attention held under explicit key 0 -> Op=2 delete map key 99999 MUST mismatch, while key 0 MUST match!
                var p1Key0 = new StubUnit
                {
                    Id = 1,
                    Slot = 0,
                    Hero = new StubHero
                    {
                        HeroId = 101,
                        NodeId = 1,
                        BeBornNodeId = 0,
                        Hp = 10,
                        MaxHp = 10,
                        Buffs = new Dictionary<int, object> { [0] = new StubBuffInfo { UniqueId = 0, BuffId = 10711103 } }
                    }
                };
                var gawu146 = new StubUnit
                {
                    Id = 71,
                    Hero = new StubHero { HeroId = 1071, MonsterType = 10, NodeId = 0, Hp = 80, MaxHp = 100, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 711, BuffId = 10711301 } } }
                };
                int runGawuKey0 = dec143.Register(new StubRunning
                {
                    Room = new StubRoom { Id = 14307, StartTime = 1700014307, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1Key0 }, Monsters = new List<StubUnit> { gawu146 } }
                });
                var r146bBad = ReplayEvaluator.EvaluateBytes("v13-r1-r6-m20-bad",
                    ConcatFrames(MakeFrame(1003, runGawuKey0), MakeFrame(1026, actGawu143), MakeFrame(1040, hitGawu143), MakeFrame(1040, wrongMapKeyDel), MakeFrame(5022, rollGawu143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r146bBad.DirectDamageAudit.Skills["gawu1071"].Mismatches < 1 || r146bBad.DirectDamageAudit.Skills["gawu1071"].Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 146b-bad): M20 explicit held key 0 accepted delete map key 99999 (m={r146bBad.DirectDamageAudit.Skills["gawu1071"].Matches}, mis={r146bBad.DirectDamageAudit.Skills["gawu1071"].Mismatches}).");
                    return 1;
                }
                var r146bGood = ReplayEvaluator.EvaluateBytes("v13-r1-r6-m20-good",
                    ConcatFrames(MakeFrame(1003, runGawuKey0), MakeFrame(1026, actGawu143), MakeFrame(1040, hitGawu143), MakeFrame(1040, zeroMapKeyDel), MakeFrame(5022, rollGawu143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r146bGood.DirectDamageAudit.Skills["gawu1071"].Mismatches != 0 || r146bGood.DirectDamageAudit.Skills["gawu1071"].Matches != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 146b-good): M20 explicit held key 0 rejected delete map key 0 (m={r146bGood.DirectDamageAudit.Skills["gawu1071"].Matches}, mis={r146bGood.DirectDamageAudit.Skills["gawu1071"].Mismatches}).");
                    return 1;
                }

                // Test 147 (V13-R1 Recheck #7: H11 duplicate forward 1113 keeps mismatch; M20 ineffective buff ops rejected):
                // 147a (H11): Deliver the identical forward ATK-7 1113 TWICE consecutively before handoff -> STILL 1 mismatch, 0 unresolved!
                var r147aDup = ReplayEvaluator.EvaluateBytes("v13-r1-r7-h11-dup",
                    ConcatFrames(MakeFrame(1003, runFc144), MakeFrame(1015, r6_144), MakeFrame(1026, actFc144), MakeFrame(5056, castFc145),
                        MakeFrame(5022, rollFc144), MakeFrame(1040, fcAtkTo7_146),
                        MakeFrame(1113, snapFcFwdAtk7), MakeFrame(1113, snapFcFwdAtk7),
                        MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r147aDup.DirectDamageAudit.Skills["firecracker1016"].Mismatches < 1 || r147aDup.DirectDamageAudit.Skills["firecracker1016"].Unresolved != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 147a-dup): H11 duplicate identical forward 1113 hid mismatch (mis={r147aDup.DirectDamageAudit.Skills["firecracker1016"].Mismatches}, u={r147aDup.DirectDamageAudit.Skills["firecracker1016"].Unresolved}).");
                    return 1;
                }
                // Forward ATK-7 followed by rewind ATK-1 STILL classifies as rewind -> Unresolved, 0 mismatches!
                var r147aFwdThenRew = ReplayEvaluator.EvaluateBytes("v13-r1-r7-h11-fwd-rew",
                    ConcatFrames(MakeFrame(1003, runFc144), MakeFrame(1015, r6_144), MakeFrame(1026, actFc144), MakeFrame(5056, castFc145),
                        MakeFrame(5022, rollFc144), MakeFrame(1040, fcAtkTo7_146),
                        MakeFrame(1113, snapFcFwdAtk7), MakeFrame(1113, snapFcRewAtk1),
                        MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r147aFwdThenRew.DirectDamageAudit.Skills["firecracker1016"].Mismatches != 0 || r147aFwdThenRew.DirectDamageAudit.Skills["firecracker1016"].Unresolved < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 147a-rew): H11 forward+rewind 1113 failed (mis={r147aFwdThenRew.DirectDamageAudit.Skills["firecracker1016"].Mismatches}, u={r147aFwdThenRew.DirectDamageAudit.Skills["firecracker1016"].Unresolved}).");
                    return 1;
                }

                // 147b (M20): Held UID 501 + singular Op=2 delete carrying UID 0 -> MUST mismatch (0 matches)!
                int singOp2Uid0 = dec143.Register(new StubAttr
                {
                    PlayerId = 71,
                    Cause = new StubCause { Id = 107113 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 0, BuffId = 10711103 } } }
                    }
                });
                var r147b = ReplayEvaluator.EvaluateBytes("v13-r1-r7-m20-sing-op2",
                    ConcatFrames(MakeFrame(1003, runGawu143), MakeFrame(1026, actGawu143), MakeFrame(1040, hitGawu143), MakeFrame(1040, singOp2Uid0), MakeFrame(5022, rollGawu143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r147b.DirectDamageAudit.Skills["gawu1071"].Mismatches < 1 || r147b.DirectDamageAudit.Skills["gawu1071"].Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 147b): M20 singular Op=2 UID=0 credited Gawu consume against held UID 501 (m={r147b.DirectDamageAudit.Skills["gawu1071"].Matches}, mis={r147b.DirectDamageAudit.Skills["gawu1071"].Mismatches}).");
                    return 1;
                }

                // 147c (M20): Full Op=0 whose Buffs map RETAINS UID 501 while singular Buff names unrelated buff -> MUST mismatch!
                int op0RetainMapWithUnrelSing = dec143.Register(new StubAttr
                {
                    PlayerId = 71,
                    Cause = new StubCause { Id = 107113 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect
                        {
                            PlayerId = 1,
                            Buff = new StubBuffOp
                            {
                                Op = 0,
                                Buff = new StubBuffInfo { UniqueId = 777, BuffId = 999999 },
                                Buffs = new Dictionary<long, object> { [501L] = new StubBuffInfo { UniqueId = 501, BuffId = 10711103 } }
                            }
                        }
                    }
                });
                var r147c = ReplayEvaluator.EvaluateBytes("v13-r1-r7-m20-op0-retain",
                    ConcatFrames(MakeFrame(1003, runGawu143), MakeFrame(1026, actGawu143), MakeFrame(1040, hitGawu143), MakeFrame(1040, op0RetainMapWithUnrelSing), MakeFrame(5022, rollGawu143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r147c.DirectDamageAudit.Skills["gawu1071"].Mismatches < 1 || r147c.DirectDamageAudit.Skills["gawu1071"].Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 147c): M20 Op=0 retaining UID 501 in Buffs map credited Gawu consume (m={r147c.DirectDamageAudit.Skills["gawu1071"].Matches}, mis={r147c.DirectDamageAudit.Skills["gawu1071"].Mismatches}).");
                    return 1;
                }

                // 147d (M20): Collector Bear Op=3 changing ABSENT UID 601 -> MUST mismatch (0 matches)!
                var p1Clean147 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var bear147 = new StubUnit { Id = 73, Hero = new StubHero { HeroId = 1073, MonsterType = 11, NodeId = 0, Hp = 20, MaxHp = 20 } };
                int runBear147 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 14308, StartTime = 1700014308, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1Clean147 }, Monsters = new List<StubUnit> { bear147 } } });
                int actBear147 = dec143.Register(new StubActionStart { PlayerId = 73 });
                int castBear147 = dec143.Register(new StubUseEffectCard { PlayerId = 73, UseSkill = true, SkillId = 107301, SkillCds = new Dictionary<int, int> { [107301] = 2 } });
                int dmgBear147 = dec143.Register(new StubAttr { PlayerId = 73, Cause = new StubCause { Id = 107301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -2, RealChangeHp = -2, CurrHp = 8, RealHp = 8, MaxHp = 10 } } } });
                int op3Absent601 = dec143.Register(new StubAttr
                {
                    PlayerId = 73,
                    Cause = new StubCause { Id = 107301 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 3, Buff = new StubBuffInfo { UniqueId = 601, BuffId = 10711103 } } }
                    }
                });
                int rollBear147 = dec143.Register(new StubThrowDice { PlayerId = 73 });
                var r147d = ReplayEvaluator.EvaluateBytes("v13-r1-r7-m20-op3-absent",
                    ConcatFrames(MakeFrame(1003, runBear147), MakeFrame(1026, actBear147), MakeFrame(5056, castBear147), MakeFrame(1040, dmgBear147), MakeFrame(1040, op3Absent601), MakeFrame(5022, rollBear147), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r147d.DirectDamageAudit.Skills["bear1073"].Mismatches < 1 || r147d.DirectDamageAudit.Skills["bear1073"].Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 147d): M20 Bear Op=3 on absent UID 601 credited grant (m={r147d.DirectDamageAudit.Skills["bear1073"].Matches}, mis={r147d.DirectDamageAudit.Skills["bear1073"].Mismatches}).");
                    return 1;
                }

                // Test 148 (V13-R1 Recheck #8: M20 intra-packet Op=2+Op=3 rejection; H11 PlayerId=0 rewind & intermediate ATK-4 rewind):
                // 148a (M20): Foreign source grants attention UID 601, then Bear sends Op=2(601) followed by Op=3(601) in ONE 1040 -> 0 matches, >=1 mismatch!
                int foreignGrant601 = dec143.Register(new StubAttr
                {
                    PlayerId = 999,
                    Cause = new StubCause { Id = 999999 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 601, BuffId = 10711103 } } }
                    }
                });
                int bearDelThenChg601 = dec143.Register(new StubAttr
                {
                    PlayerId = 73,
                    Cause = new StubCause { Id = 107301 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 601, BuffId = 10711103 } } },
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 3, Buff = new StubBuffInfo { UniqueId = 601, BuffId = 10711103 } } }
                    }
                });
                var r148a = ReplayEvaluator.EvaluateBytes("v13-r1-r8-m20-intra-op2-op3",
                    ConcatFrames(MakeFrame(1003, runBear147),
                        MakeFrame(1026, actBear147), MakeFrame(5056, castBear147), MakeFrame(1040, dmgBear147),
                        MakeFrame(1040, foreignGrant601),
                        MakeFrame(1040, bearDelThenChg601), MakeFrame(5022, rollBear147), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r148a.DirectDamageAudit.Skills["bear1073"].Mismatches < 1 || r148a.DirectDamageAudit.Skills["bear1073"].Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 148a): M20 intra-packet Op=2(601)+Op=3(601) credited Bear grant (m={r148a.DirectDamageAudit.Skills["bear1073"].Matches}, mis={r148a.DirectDamageAudit.Skills["bear1073"].Mismatches}).");
                    return 1;
                }
                // Positive control: Bear Op=1(601) followed by Op=3(601) in ONE 1040 still matches cleanly!
                int bearAddThenChg601 = dec143.Register(new StubAttr
                {
                    PlayerId = 73,
                    Cause = new StubCause { Id = 107301 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 601, BuffId = 10711103 } } },
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 3, Buff = new StubBuffInfo { UniqueId = 601, BuffId = 10711103 } } }
                    }
                });
                var r148aPos = ReplayEvaluator.EvaluateBytes("v13-r1-r8-m20-intra-op1-op3",
                    ConcatFrames(MakeFrame(1003, runBear147),
                        MakeFrame(1026, actBear147), MakeFrame(5056, castBear147), MakeFrame(1040, dmgBear147),
                        MakeFrame(1040, bearAddThenChg601), MakeFrame(5022, rollBear147), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r148aPos.DirectDamageAudit.Skills["bear1073"].Mismatches != 0 || r148aPos.DirectDamageAudit.Skills["bear1073"].Matches != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 148a-pos): M20 intra-packet Op=1(601)+Op=3(601) failed (m={r148aPos.DirectDamageAudit.Skills["bear1073"].Matches}, mis={r148aPos.DirectDamageAudit.Skills["bear1073"].Mismatches}).");
                    return 1;
                }

                // 148b (H11): Restoring ATK-1 snapshot after forward ATK-7 snapshot with PlayerId=0 -> 0 mismatches, >=1 unresolved!
                int snapFcRewAtk1Pid0 = dec143.Register(new StubSnap
                {
                    PlayerId = 0,
                    Room = new StubRoom { Id = 14306, StartTime = 1700014306, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 6, Players = new List<StubUnit> { p1Unch146 }, Monsters = new List<StubUnit> { fcSnapAtk1 } }
                });
                var r148b = ReplayEvaluator.EvaluateBytes("v13-r1-r8-h11-pid0",
                    ConcatFrames(MakeFrame(1003, runFc144), MakeFrame(1015, r6_144), MakeFrame(1026, actFc144), MakeFrame(5056, castFc145),
                        MakeFrame(5022, rollFc144), MakeFrame(1040, fcAtkTo7_146),
                        MakeFrame(1113, snapFcFwdAtk7), MakeFrame(1113, snapFcRewAtk1Pid0), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r148b.DirectDamageAudit.Skills["firecracker1016"].Mismatches != 0 || r148b.DirectDamageAudit.Skills["firecracker1016"].Unresolved < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 148b): H11 PlayerId=0 rewind snapshot failed (mis={r148b.DirectDamageAudit.Skills["firecracker1016"].Mismatches}, u={r148b.DirectDamageAudit.Skills["firecracker1016"].Unresolved}).");
                    return 1;
                }

                // 148c (H11): 1 -> 4 -> 7 then restoring intermediate ATK-4 checkpoint snapshot -> 0 mismatches, >=1 unresolved!
                int fcAtkTo4_148 = dec143.Register(new StubAttr
                {
                    PlayerId = 16,
                    EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 16, Atk = new StubAtk { PlayerId = 16, CurrAtk = 4 } } }
                });
                var fcSnapAtk4 = new StubUnit { Id = 16, Hero = new StubHero { HeroId = 1016, MonsterType = 11, NodeId = 0, Hp = 50, MaxHp = 50, Attack = 4 } };
                int snapFcRewAtk4 = dec143.Register(new StubSnap
                {
                    PlayerId = 16,
                    Room = new StubRoom { Id = 14306, StartTime = 1700014306, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 6, Players = new List<StubUnit> { p1Unch146 }, Monsters = new List<StubUnit> { fcSnapAtk4 } }
                });
                var r148c = ReplayEvaluator.EvaluateBytes("v13-r1-r8-h11-mid-atk4",
                    ConcatFrames(MakeFrame(1003, runFc144), MakeFrame(1015, r6_144), MakeFrame(1026, actFc144), MakeFrame(5056, castFc145),
                        MakeFrame(5022, rollFc144), MakeFrame(1040, fcAtkTo4_148), MakeFrame(1040, fcAtkTo7_146),
                        MakeFrame(1113, snapFcFwdAtk7), MakeFrame(1113, snapFcRewAtk4), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r148c.DirectDamageAudit.Skills["firecracker1016"].Mismatches != 0 || r148c.DirectDamageAudit.Skills["firecracker1016"].Unresolved < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 148c): H11 intermediate ATK-4 rewind snapshot failed (mis={r148c.DirectDamageAudit.Skills["firecracker1016"].Mismatches}, u={r148c.DirectDamageAudit.Skills["firecracker1016"].Unresolved}).");
                    return 1;
                }

                // Test 149 (V13-R1 Recheck #9: M20 Alana shield clone parity; H11 chained 7->4->1 rewind & intra-1040 multi-ATK):
                // 149a (M20): P1 holds Alana shield 1071101; foreign Bear inserts attention 601 under shield; then ONE 1040
                // contains empty Op=0 followed by Bear-sourced Op=3(601) -> MUST match identically to split packets (1 match, 0 mismatches)!
                var p1Alana149 = new StubUnit
                {
                    Id = 1,
                    Slot = 0,
                    Hero = new StubHero
                    {
                        HeroId = 101,
                        NodeId = 1,
                        BeBornNodeId = 0,
                        Hp = 10,
                        MaxHp = 10,
                        Buffs = new Dictionary<int, object> { [10] = new StubBuffInfo { UniqueId = 10, BuffId = 1071101 } }
                    }
                };
                int runBearAlana149 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 14309, StartTime = 1700014309, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1Alana149 }, Monsters = new List<StubUnit> { bear147 } } });
                int bearZeroDmg149 = dec143.Register(new StubAttr { PlayerId = 73, Cause = new StubCause { Id = 107301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = 0, RealChangeHp = 0, CurrHp = 10, RealHp = 10, MaxHp = 10 } } } });
                int secondBearGrant601 = dec143.Register(new StubAttr
                {
                    PlayerId = 74,
                    Cause = new StubCause { Id = 107301 },
                    EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 601, BuffId = 10711103, Source = new StubBuffSource { Id = 107301 } } } } }
                });
                int joinedOp0ThenOp3 = dec143.Register(new StubAttr
                {
                    PlayerId = 0,
                    Cause = new StubCause { Id = 0 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } },
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 3, Buff = new StubBuffInfo { UniqueId = 601, BuffId = 10711103, Source = new StubBuffSource { Id = 107301 } } } }
                    }
                });
                var r149a = ReplayEvaluator.EvaluateBytes("v13-r1-r9-m20-alana-clone",
                    ConcatFrames(MakeFrame(1003, runBearAlana149), MakeFrame(1026, actBear147), MakeFrame(5056, castBear147),
                        MakeFrame(1040, bearZeroDmg149), MakeFrame(1040, secondBearGrant601), MakeFrame(1040, joinedOp0ThenOp3),
                        MakeFrame(5022, rollBear147), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r149a.DirectDamageAudit.Skills["bear1073"].Mismatches != 0 || r149a.DirectDamageAudit.Skills["bear1073"].Matches != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 149a): M20 joined Op=0+Op=3 under Alana shield mismatched split behavior (m={r149a.DirectDamageAudit.Skills["bear1073"].Matches}, mis={r149a.DirectDamageAudit.Skills["bear1073"].Mismatches}).");
                    return 1;
                }

                // 149b (H11): Firecracker ATK 1->4->7 -> rewind to 4 -> rewind to 1 -> valid 1-dmg receipt MUST match (1 match, 0 mismatches)!
                var r149b = ReplayEvaluator.EvaluateBytes("v13-r1-r9-h11-chained-rew",
                    ConcatFrames(MakeFrame(1003, runFc144), MakeFrame(1015, r6_144), MakeFrame(1026, actFc144), MakeFrame(5056, castFc145),
                        MakeFrame(5022, rollFc144), MakeFrame(1040, fcAtkTo4_148), MakeFrame(1040, fcAtkTo7_146),
                        MakeFrame(1113, snapFcFwdAtk7), MakeFrame(1113, snapFcRewAtk4), MakeFrame(1113, snapFcRewAtk1),
                        MakeFrame(1040, dmgFc1_144), MakeFrame(5022, rollFc144), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r149b.DirectDamageAudit.Skills["firecracker1016"].Mismatches != 0 || r149b.DirectDamageAudit.Skills["firecracker1016"].Matches != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 149b): H11 chained 7->4->1 rewind failed (m={r149b.DirectDamageAudit.Skills["firecracker1016"].Matches}, mis={r149b.DirectDamageAudit.Skills["firecracker1016"].Mismatches}, u={r149b.DirectDamageAudit.Skills["firecracker1016"].Unresolved}).");
                    return 1;
                }

                // 149c (H11): Pack ATK=4 and ATK=7 into ONE 1040 -> rewind to ATK=4 -> 0 mismatches, >=1 unresolved!
                int fcAtk4Then7OnePkt = dec143.Register(new StubAttr
                {
                    PlayerId = 16,
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 16, Atk = new StubAtk { PlayerId = 16, CurrAtk = 4 } },
                        new StubEffect { PlayerId = 16, Atk = new StubAtk { PlayerId = 16, CurrAtk = 7 } }
                    }
                });
                var r149c = ReplayEvaluator.EvaluateBytes("v13-r1-r9-h11-intra-atk",
                    ConcatFrames(MakeFrame(1003, runFc144), MakeFrame(1015, r6_144), MakeFrame(1026, actFc144), MakeFrame(5056, castFc145),
                        MakeFrame(5022, rollFc144), MakeFrame(1040, fcAtk4Then7OnePkt),
                        MakeFrame(1113, snapFcFwdAtk7), MakeFrame(1113, snapFcRewAtk4), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r149c.DirectDamageAudit.Skills["firecracker1016"].Mismatches != 0 || r149c.DirectDamageAudit.Skills["firecracker1016"].Unresolved < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 149c): H11 intra-1040 ATK 4+7 then rewind to 4 failed (mis={r149c.DirectDamageAudit.Skills["firecracker1016"].Mismatches}, u={r149c.DirectDamageAudit.Skills["firecracker1016"].Unresolved}).");
                    return 1;
                }

                // Test 150 (V13-R2 Batch 2C: R2-H6, R2-H9, R2-M1, R2-M2, R2-M4, R2-M5, R2-M9):
                // 150a (R2-H6): ATK 1->4->7, direct rewind to 1 truncates abandoned 4; replayed turn casts/rolls
                // without damage receipt and emits forward 1113 at ATK 4 -> MUST NOT hide missing receipt (mis >= 1)!
                var r150a = ReplayEvaluator.EvaluateBytes("v13-r2-h6-trunc-atk-hist",
                    ConcatFrames(MakeFrame(1003, runFc144), MakeFrame(1015, r6_144), MakeFrame(1026, actFc144), MakeFrame(5056, castFc145),
                        MakeFrame(5022, rollFc144), MakeFrame(1040, fcAtkTo4_148), MakeFrame(1040, fcAtkTo7_146),
                        MakeFrame(1113, snapFcFwdAtk7), MakeFrame(1113, snapFcRewAtk1),
                        MakeFrame(5056, castFc145), MakeFrame(5022, rollFc144), MakeFrame(1113, snapFcRewAtk4),
                        MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r150a.DirectDamageAudit.Skills["firecracker1016"].Mismatches < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 150a): R2-H6 forward ATK-4 snapshot after direct 7->1 rewind hid mismatch (mis={r150a.DirectDamageAudit.Skills["firecracker1016"].Mismatches}, u={r150a.DirectDamageAudit.Skills["firecracker1016"].Unresolved}).");
                    return 1;
                }

                // 150b (R2-H9): Loudmouth 1031 emitting contradictory 5056 (101601 or 104301) MUST mismatch (0 matches)!
                var p1_150 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 8, MaxHp = 10 } };
                var loud150 = new StubUnit { Id = 31, Hero = new StubHero { HeroId = 1031, MonsterType = 11, NodeId = 0, Hp = 20, MaxHp = 20 } };
                int runLoud150 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15001, StartTime = 1700015001, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1_150 }, Monsters = new List<StubUnit> { loud150 } } });
                int actLoud150 = dec143.Register(new StubActionStart { PlayerId = 31 });
                int wrongCast1016On31 = dec143.Register(new StubUseEffectCard { PlayerId = 31, UseSkill = true, SkillId = 101601 });
                int wrongCast1043On31 = dec143.Register(new StubUseEffectCard { PlayerId = 31, UseSkill = true, SkillId = 104301 });
                int dmgLoud150 = dec143.Register(new StubAttr { PlayerId = 31, Cause = new StubCause { Id = 103101 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealHp = 6, RealChangeHp = -2, MaxHp = 10 } } } });
                var r150b1 = ReplayEvaluator.EvaluateBytes("v13-r2-h9-wrong-1016",
                    ConcatFrames(MakeFrame(1003, runLoud150), MakeFrame(1026, actLoud150), MakeFrame(5056, wrongCast1016On31), MakeFrame(1040, dmgLoud150), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                var r150b2 = ReplayEvaluator.EvaluateBytes("v13-r2-h9-wrong-1043",
                    ConcatFrames(MakeFrame(1003, runLoud150), MakeFrame(1026, actLoud150), MakeFrame(5056, wrongCast1043On31), MakeFrame(1040, dmgLoud150), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r150b1.DirectDamageAudit.Skills["loudmouth1031"].Mismatches < 1 || r150b1.DirectDamageAudit.Skills["loudmouth1031"].Matches != 0 ||
                    r150b2.DirectDamageAudit.Skills["loudmouth1031"].Mismatches < 1 || r150b2.DirectDamageAudit.Skills["loudmouth1031"].Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 150b): R2-H9 contradictory 5056 skillId credited loudmouth1031 (m1={r150b1.DirectDamageAudit.Skills["loudmouth1031"].Matches}, mis1={r150b1.DirectDamageAudit.Skills["loudmouth1031"].Mismatches}, m2={r150b2.DirectDamageAudit.Skills["loudmouth1031"].Matches}, mis2={r150b2.DirectDamageAudit.Skills["loudmouth1031"].Mismatches}).");
                    return 1;
                }

                // 150c (R2-M1): Same-packet dmgType=7 heal (8->9) followed by 2-dmg Loudmouth hit (9->7) MUST match!
                int castLoud150 = dec143.Register(new StubUseEffectCard { PlayerId = 31, UseSkill = true, SkillId = 103101, SkillCds = new Dictionary<int, int> { [103101] = 2 } });
                int healThenDmg150 = dec143.Register(new StubAttr
                {
                    PlayerId = 31,
                    Cause = new StubCause { Id = 103101 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 8, CurrHp = 9, ChangeHp = 1, RealHp = 9, RealChangeHp = 1, MaxHp = 10, DamageType = 7 } },
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealHp = 7, RealChangeHp = -2, MaxHp = 10, DamageType = 0 } }
                    }
                });
                var r150c = ReplayEvaluator.EvaluateBytes("v13-r2-m1-heal-then-dmg",
                    ConcatFrames(MakeFrame(1003, runLoud150), MakeFrame(1026, actLoud150), MakeFrame(5056, castLoud150), MakeFrame(1040, healThenDmg150), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r150c.DirectDamageAudit.Skills["loudmouth1031"].Mismatches != 0 || r150c.DirectDamageAudit.Skills["loudmouth1031"].Matches != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 150c): R2-M1 intra-packet heal+dmg mismatched (m={r150c.DirectDamageAudit.Skills["loudmouth1031"].Matches}, mis={r150c.DirectDamageAudit.Skills["loudmouth1031"].Mismatches}).");
                    return 1;
                }

                // 150d (R2-M2): Same-packet eff.Atk(4) followed by eff.Buff(delete 10150101) decrements Firecracker LiveAttack to 3!
                var fc150 = new StubUnit
                {
                    Id = 16,
                    Hero = new StubHero
                    {
                        HeroId = 1016,
                        MonsterType = 11,
                        NodeId = 0,
                        Hp = 50,
                        MaxHp = 50,
                        Attack = 4,
                        Buffs = new Dictionary<int, object> { [415] = new StubBuffInfo { UniqueId = 415, BuffId = 10150101 } }
                    }
                };
                int runFc150 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15002, StartTime = 1700015002, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1_150 }, Monsters = new List<StubUnit> { fc150 } } });
                int fcAtk4ThenDel1015 = dec143.Register(new StubAttr
                {
                    PlayerId = 1,
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 16, Atk = new StubAtk { PlayerId = 16, CurrAtk = 4 } },
                        new StubEffect { PlayerId = 16, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 415, BuffId = 10150101 } } }
                    }
                });
                int dmgFc3_150 = dec143.Register(new StubAttr { PlayerId = 16, Cause = new StubCause { Id = 101601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 8, CurrHp = 5, ChangeHp = -3, RealHp = 5, RealChangeHp = -3, MaxHp = 10 } } } });
                var r150d = ReplayEvaluator.EvaluateBytes("v13-r2-m2-samepkt-1015-del",
                    ConcatFrames(MakeFrame(1003, runFc150), MakeFrame(1040, fcAtk4ThenDel1015), MakeFrame(1026, actFc144), MakeFrame(5056, castFc145), MakeFrame(1040, dmgFc3_150), MakeFrame(5022, rollFc144), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r150d.DirectDamageAudit.Skills["firecracker1016"].Mismatches != 0 || r150d.DirectDamageAudit.Skills["firecracker1016"].Matches != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 150d): R2-M2 same-packet eff.Atk+delete(10150101) did not drop ATK to 3 (m={r150d.DirectDamageAudit.Skills["firecracker1016"].Matches}, mis={r150d.DirectDamageAudit.Skills["firecracker1016"].Mismatches}).");
                    return 1;
                }

                // 150e (R2-M4) & 150f (R2-M5): Repeated terminal roadblock node [0,1,1] is NOT a bypass (matches forced stop;
                // floating gets 0 bypasses); continuous forward same-actor 1113 preserves RemainingRollSteps=4!
                var p1At0_150 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var p1Float150 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Buffs = new Dictionary<int, object> { [9] = new StubBuffInfo { UniqueId = 9, BuffId = MonsterDiceModel.BuffIdFloatingPass_305 } } } };
                var rbMap150 = new Dictionary<int, StubBuffArray> { [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [1] = new StubBuffInfo { UniqueId = 1, BuffId = 210001 } } } };
                int runRb150 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15003, StartTime = 1700015003, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rbMap150, Players = new List<StubUnit> { p1At0_150 } } });
                int runRbFloat150 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15004, StartTime = 1700015004, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rbMap150, Players = new List<StubUnit> { p1Float150 } } });
                int snapRbFwd150 = dec143.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { Id = 15003, StartTime = 1700015003, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rbMap150, Players = new List<StubUnit> { p1At0_150 } } });
                int rollP1_4_150 = dec143.Register(new StubThrowDice { PlayerId = 1, MovePoint = 4 });
                int mvDup1_150 = dec143.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1, 1 }, End = true });
                int mvStop1_150 = dec143.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = true });
                var r150eNonFloat = ReplayEvaluator.EvaluateBytes("v13-r2-m4-dup-term",
                    ConcatFrames(MakeFrame(1003, runRb150), MakeFrame(1026, actP1_143), MakeFrame(5022, rollP1_4_150), MakeFrame(5028, mvDup1_150), MakeFrame(1016, fin143)),
                    dec143, cat143);
                var r150eFloat = ReplayEvaluator.EvaluateBytes("v13-r2-m4-float-dup-term",
                    ConcatFrames(MakeFrame(1003, runRbFloat150), MakeFrame(1026, actP1_143), MakeFrame(5022, rollP1_4_150), MakeFrame(5028, mvDup1_150), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r150eNonFloat.MechanicAudit.Mechanics["specialStopsHero"].Mismatches != 0 || r150eNonFloat.MechanicAudit.Mechanics["specialStopsHero"].Matches != 1 ||
                    r150eFloat.MechanicAudit.Mechanics["specialStopsHero"].Matches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 150e): R2-M4 repeated terminal node [0,1,1] misclassified (nfM={r150eNonFloat.MechanicAudit.Mechanics["specialStopsHero"].Matches}, nfMis={r150eNonFloat.MechanicAudit.Mechanics["specialStopsHero"].Mismatches}, fM={r150eFloat.MechanicAudit.Mechanics["specialStopsHero"].Matches}).");
                    return 1;
                }
                var r150f = ReplayEvaluator.EvaluateBytes("v13-r2-m5-snap-roll-budget",
                    ConcatFrames(MakeFrame(1003, runRb150), MakeFrame(1026, actP1_143), MakeFrame(5022, rollP1_4_150), MakeFrame(1113, snapRbFwd150), MakeFrame(5028, mvStop1_150), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r150f.MechanicAudit.Mechanics["specialStopsHero"].Mismatches != 0 || r150f.MechanicAudit.Mechanics["specialStopsHero"].Matches != 1 || r150f.MechanicAudit.Mechanics["specialStopsHero"].Unresolved != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 150f): R2-M5 continuous 1113 wiped RemainingRollSteps (m={r150f.MechanicAudit.Mechanics["specialStopsHero"].Matches}, mis={r150f.MechanicAudit.Mechanics["specialStopsHero"].Mismatches}, u={r150f.MechanicAudit.Mechanics["specialStopsHero"].Unresolved}).");
                    return 1;
                }

                // 150g (R2-M9): Jelly 1022 with ONLY NotSelect player at d=1 MUST NOT earn negInRange5Safe; eligible player at d=1 DOES!
                var jelly150 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1022, MonsterType = 11, NodeId = 0, Hp = 30, MaxHp = 30 } };
                var p1NotSel150 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10, NotSelect = true } };
                int runJellyNotSel150 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15005, StartTime = 1700015005, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1NotSel150 }, Monsters = new List<StubUnit> { jelly150 } } });
                int runJellyElig150 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15006, StartTime = 1700015006, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1_150 }, Monsters = new List<StubUnit> { jelly150 } } });
                int actJelly150 = dec143.Register(new StubActionStart { PlayerId = 22 });
                int rollJelly150 = dec143.Register(new StubThrowDice { PlayerId = 22 });
                var r150gNoElig = ReplayEvaluator.EvaluateBytes("v13-r2-m9-jelly-notsel",
                    ConcatFrames(MakeFrame(1003, runJellyNotSel150), MakeFrame(1026, actJelly150), MakeFrame(5022, rollJelly150), MakeFrame(1016, fin143)),
                    dec143, cat143);
                var r150gElig = ReplayEvaluator.EvaluateBytes("v13-r2-m9-jelly-elig",
                    ConcatFrames(MakeFrame(1003, runJellyElig150), MakeFrame(1026, actJelly150), MakeFrame(5022, rollJelly150), MakeFrame(1016, fin143)),
                    dec143, cat143);
                r150gNoElig.DirectDamageAudit.Skills["jelly1022"].SubMatches.TryGetValue("negInRange5Safe", out long noEligSafeCnt);
                r150gElig.DirectDamageAudit.Skills["jelly1022"].SubMatches.TryGetValue("negInRange5Safe", out long eligSafeCnt);
                if (noEligSafeCnt != 0 || eligSafeCnt != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 150g): R2-M9 Jelly negInRange5Safe gating wrong (noElig={noEligSafeCnt}, elig={eligSafeCnt}).");
                    return 1;
                }

                // Test 151 (V13-R2 Recheck #1 Blockers: R2-H6 unknown initial ATK, R2-H9 103701/107113 & unknown-ATK Firecracker,
                // R2-M1 same-packet heal crossing Whetstone 50% threshold, R2-M4 starting ON roadblock [1,1,1]):
                // 151a (R2-H6): Unknown initial ATK (Attack=0) -> 1 -> 4 -> 7 -> rewind to 1 -> replay without receipt + forward ATK-4 -> Mismatch >= 1!
                var fcUnkAtk151 = new StubUnit { Id = 16, Hero = new StubHero { HeroId = 1016, MonsterType = 11, NodeId = 0, Hp = 50, MaxHp = 50, Attack = 0 } };
                int runFcUnk151 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 14306, StartTime = 1700014306, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1Unch146 }, Monsters = new List<StubUnit> { fcUnkAtk151 } } });
                int fcAtkTo1_151 = dec143.Register(new StubAttr { PlayerId = 16, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 16, Atk = new StubAtk { PlayerId = 16, CurrAtk = 1 } } } });
                var r151a = ReplayEvaluator.EvaluateBytes("v13-r2-rc1-h6-unk-init",
                    ConcatFrames(MakeFrame(1003, runFcUnk151), MakeFrame(1015, r6_144), MakeFrame(1026, actFc144),
                        MakeFrame(1040, fcAtkTo1_151), MakeFrame(1040, fcAtkTo4_148), MakeFrame(1040, fcAtkTo7_146),
                        MakeFrame(1113, snapFcRewAtk1), MakeFrame(5056, castFc145), MakeFrame(5022, rollFc144),
                        MakeFrame(1113, snapFcRewAtk4), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r151a.DirectDamageAudit.Skills["firecracker1016"].Mismatches < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 151a): R2-H6 unknown initial ATK + 1->4->7->1 + forward ATK-4 hid mismatch (mis={r151a.DirectDamageAudit.Skills["firecracker1016"].Mismatches}, u={r151a.DirectDamageAudit.Skills["firecracker1016"].Unresolved}).");
                    return 1;
                }

                // 151b (R2-H9): Loudmouth casting shared 103701 or Gawu 107113 -> mismatch (0 matches);
                // Firecracker with unknown ATK (Attack=0) casting Loudmouth 103101 -> mismatch (NOT unresolved)!
                int wrongCast1037On31 = dec143.Register(new StubUseEffectCard { PlayerId = 31, UseSkill = true, SkillId = 103701 });
                int wrongCast107113On31 = dec143.Register(new StubUseEffectCard { PlayerId = 31, UseSkill = true, SkillId = 107113 });
                int wrongCast1031On16 = dec143.Register(new StubUseEffectCard { PlayerId = 16, UseSkill = true, SkillId = 103101 });
                var r151b1 = ReplayEvaluator.EvaluateBytes("v13-r2-rc1-h9-103701",
                    ConcatFrames(MakeFrame(1003, runLoud150), MakeFrame(1026, actLoud150), MakeFrame(5056, wrongCast1037On31), MakeFrame(1040, dmgLoud150), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                var r151b2 = ReplayEvaluator.EvaluateBytes("v13-r2-rc1-h9-107113",
                    ConcatFrames(MakeFrame(1003, runLoud150), MakeFrame(1026, actLoud150), MakeFrame(5056, wrongCast107113On31), MakeFrame(1040, dmgLoud150), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                var r151b3 = ReplayEvaluator.EvaluateBytes("v13-r2-rc1-h9-unk-atk-fc",
                    ConcatFrames(MakeFrame(1003, runFcUnk151), MakeFrame(1026, actFc144), MakeFrame(5056, wrongCast1031On16), MakeFrame(5022, rollFc144), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r151b1.DirectDamageAudit.Skills["loudmouth1031"].Mismatches < 1 || r151b1.DirectDamageAudit.Skills["loudmouth1031"].Matches != 0 ||
                    r151b2.DirectDamageAudit.Skills["loudmouth1031"].Mismatches < 1 || r151b2.DirectDamageAudit.Skills["loudmouth1031"].Matches != 0 ||
                    r151b3.DirectDamageAudit.Skills["firecracker1016"].Mismatches < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 151b): R2-H9 contradictory 5056 slipped through (b1={r151b1.DirectDamageAudit.Skills["loudmouth1031"].Mismatches}, b2={r151b2.DirectDamageAudit.Skills["loudmouth1031"].Mismatches}, b3={r151b3.DirectDamageAudit.Skills["firecracker1016"].Mismatches}).");
                    return 1;
                }

                // 151c (R2-M1): Whetstone victim at 5/10 HP -> ONE 1040 heals 5->6 (dmgType=7) then deals 2 dmg (6->4) -> Match (0 mismatches)!
                var p1Whet5 = new StubUnit
                {
                    Id = 1,
                    Slot = 0,
                    Hero = new StubHero
                    {
                        HeroId = 101,
                        NodeId = 1,
                        BeBornNodeId = 0,
                        Hp = 5,
                        MaxHp = 10,
                        Buffs = new Dictionary<int, object> { [55] = new StubBuffInfo { UniqueId = 55, BuffId = MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082 } }
                    }
                };
                int runLoudWhet151 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15101, StartTime = 1700015101, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1Whet5 }, Monsters = new List<StubUnit> { loud150 } } });
                int healWhetThenDmg151 = dec143.Register(new StubAttr
                {
                    PlayerId = 31,
                    Cause = new StubCause { Id = 103101 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 5, CurrHp = 6, ChangeHp = 1, RealHp = 6, RealChangeHp = 1, MaxHp = 10, DamageType = 7 } },
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 6, CurrHp = 4, ChangeHp = -2, RealHp = 4, RealChangeHp = -2, MaxHp = 10, DamageType = 0 } }
                    }
                });
                var r151c = ReplayEvaluator.EvaluateBytes("v13-r2-rc1-m1-whetstone-heal",
                    ConcatFrames(MakeFrame(1003, runLoudWhet151), MakeFrame(1026, actLoud150), MakeFrame(5056, castLoud150), MakeFrame(1040, healWhetThenDmg151), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r151c.DirectDamageAudit.Skills["loudmouth1031"].Mismatches != 0 || r151c.DirectDamageAudit.Skills["loudmouth1031"].Matches != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 151c): R2-M1 Whetstone heal 5->6 then 2 dmg mismatched (m={r151c.DirectDamageAudit.Skills["loudmouth1031"].Matches}, mis={r151c.DirectDamageAudit.Skills["loudmouth1031"].Mismatches}).");
                    return 1;
                }

                // 151d (R2-M4): Starting ON roadblock tile 1 and sending MoveS2C [1,1,1] End=true MUST earn 0 forced-stop matches!
                var p1StartOnRb151 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                int runStartOnRb151 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15102, StartTime = 1700015102, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rbMap150, Players = new List<StubUnit> { p1StartOnRb151 } } });
                int mvZeroStep111 = dec143.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 1, 1 }, End = true });
                var r151d = ReplayEvaluator.EvaluateBytes("v13-r2-rc1-m4-start-on-rb",
                    ConcatFrames(MakeFrame(1003, runStartOnRb151), MakeFrame(1026, actP1_143), MakeFrame(5022, rollP1_4_150), MakeFrame(5028, mvZeroStep111), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r151d.MechanicAudit.Mechanics["specialStopsHero"].Matches != 0 || r151d.MechanicAudit.Mechanics["specialStopsHero"].Mismatches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 151d): R2-M4 zero-movement [1,1,1] on roadblock credited match (m={r151d.MechanicAudit.Mechanics["specialStopsHero"].Matches}, mis={r151d.MechanicAudit.Mechanics["specialStopsHero"].Mismatches}).");
                    return 1;
                }

                // Test 152 (V13-R2 Recheck #2: R2-H9 unknown-ATK Firecracker announcing its OWN 101601 and hitting 10->9
                // MUST stay Unresolved with 0 mismatches, NEVER false-mismatched as unexpected victim!):
                var r152 = ReplayEvaluator.EvaluateBytes("v13-r2-rc2-h9-unk-atk-valid-1016",
                    ConcatFrames(MakeFrame(1003, runFcUnk151), MakeFrame(1026, actFc144), MakeFrame(5056, castFc145),
                        MakeFrame(1040, dmgFc1_144), MakeFrame(5022, rollFc144), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r152.DirectDamageAudit.Skills["firecracker1016"].Mismatches != 0 || r152.DirectDamageAudit.Skills["firecracker1016"].Unresolved != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 152): R2-H9 unknown-ATK Firecracker plausible 101601 receipt rejected (m={r152.DirectDamageAudit.Skills["firecracker1016"].Matches}, mis={r152.DirectDamageAudit.Skills["firecracker1016"].Mismatches}, u={r152.DirectDamageAudit.Skills["firecracker1016"].Unresolved}).");
                    return 1;
                }
                // Test 153 (V13-R3 Batch 3C): Known #1, R3-H4, R3-M6, R3-M7, Known #2 & R3-H3 in ReplayCertifier!
                // 153a (Known #1): Friendly 1048 [1,1,1] MUST earn 0 encounters; genuine return [1,2,1] earns 1 encounter!
                var p1At1_153 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var ally1048_153 = new StubUnit { Id = 48, Hero = new StubHero { HeroId = 1048, MonsterType = 30, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 100, MaxHp = 100 } };
                int runAlly153 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15301, StartTime = 1700015301, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1At1_153 }, Monsters = new List<StubUnit> { ally1048_153 } } });
                int actAlly153 = dec143.Register(new StubActionStart { PlayerId = 48 });
                int rollAlly153 = dec143.Register(new StubThrowDice { PlayerId = 48, MovePoint = 2 });
                int mvAllyStay153 = dec143.Register(new StubMove { PlayerId = 48, NodeIds = new[] { 1, 1, 1 }, End = true });
                int mvAllyReturn153 = dec143.Register(new StubMove { PlayerId = 48, NodeIds = new[] { 1, 2, 1 }, End = true });
                var r153a1 = ReplayEvaluator.EvaluateBytes("v13-r3-k1-stay",
                    ConcatFrames(MakeFrame(1003, runAlly153), MakeFrame(1026, actAlly153), MakeFrame(5022, rollAlly153), MakeFrame(5028, mvAllyStay153), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r153a1.MechanicAudit.Mechanics["nonAttackingMonsters"].Matches != 0 || r153a1.MechanicAudit.Mechanics["nonAttackingMonsters"].Mismatches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 153a1): Known #1 stationary [1,1,1] credited encounter (m={r153a1.MechanicAudit.Mechanics["nonAttackingMonsters"].Matches}).");
                    return 1;
                }
                var r153a2 = ReplayEvaluator.EvaluateBytes("v13-r3-k1-return",
                    ConcatFrames(MakeFrame(1003, runAlly153), MakeFrame(1026, actAlly153), MakeFrame(5022, rollAlly153), MakeFrame(5028, mvAllyReturn153), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r153a2.MechanicAudit.Mechanics["nonAttackingMonsters"].Matches != 1 || r153a2.MechanicAudit.Mechanics["nonAttackingMonsters"].Mismatches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 153a2): Known #1 genuine return [1,2,1] missed encounter (m={r153a2.MechanicAudit.Mechanics["nonAttackingMonsters"].Matches}).");
                    return 1;
                }

                // 153b (R3-H4): Battle/103101 MUST NOT credit Loudmouth skill hit; extra Skill/101601 MUST mismatch!
                int dmgBattleLoud153 = dec143.Register(new StubAttr
                {
                    PlayerId = 31,
                    Cause = new StubCause { S = 12, Id = 103101 },
                    EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealHp = 8, RealChangeHp = -2, MaxHp = 10 } } }
                });
                int dmgWrongSkill153 = dec143.Register(new StubAttr
                {
                    PlayerId = 31,
                    Cause = new StubCause { S = 1, Id = 101601 },
                    EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealHp = 6, RealChangeHp = -2, MaxHp = 10 } } }
                });
                var p1Hp10_153 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                var loud31_153 = new StubUnit { Id = 31, Hero = new StubHero { HeroId = 1031, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 100, MaxHp = 100 } };
                int runLoud153 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15302, StartTime = 1700015302, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1Hp10_153 }, Monsters = new List<StubUnit> { loud31_153 } } });
                var r153b1 = ReplayEvaluator.EvaluateBytes("v13-r3-h4-battle-cause",
                    ConcatFrames(MakeFrame(1003, runLoud153), MakeFrame(1026, actLoud150), MakeFrame(5056, castLoud150), MakeFrame(1040, dmgBattleLoud153), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r153b1.DirectDamageAudit.Skills["loudmouth1031"].Matches != 0 || r153b1.DirectDamageAudit.Skills["loudmouth1031"].Mismatches < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 153b1): R3-H4 Battle/103101 credited Loudmouth hit (m={r153b1.DirectDamageAudit.Skills["loudmouth1031"].Matches}, mis={r153b1.DirectDamageAudit.Skills["loudmouth1031"].Mismatches}).");
                    return 1;
                }
                var r153b2 = ReplayEvaluator.EvaluateBytes("v13-r3-h4-extra-wrong-skill",
                    ConcatFrames(MakeFrame(1003, runLoud153), MakeFrame(1026, actLoud150), MakeFrame(5056, castLoud150), MakeFrame(1040, dmgLoud150), MakeFrame(1040, dmgWrongSkill153), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r153b2.DirectDamageAudit.Skills["loudmouth1031"].Matches != 0 || r153b2.DirectDamageAudit.Skills["loudmouth1031"].Mismatches < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 153b2): R3-H4 extra Skill/101601 receipt not flagged as mismatch (m={r153b2.DirectDamageAudit.Skills["loudmouth1031"].Matches}, mis={r153b2.DirectDamageAudit.Skills["loudmouth1031"].Mismatches}).");
                    return 1;
                }

                // 153c (R3-M6): Split floating roadblock bypass [0,1],End=false -> [1,2],End=true earns roadblockFloatingBypass!
                var p1Float153 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 901, BuffId = 3050101 } } } };
                int runFloat153 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15303, StartTime = 1700015303, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rbMap150, Players = new List<StubUnit> { p1Float153 } } });
                int mvFloat1_153 = dec143.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = false });
                int mvFloat2_153 = dec143.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 2 }, End = true });
                var r153c = ReplayEvaluator.EvaluateBytes("v13-r3-m6-split-float",
                    ConcatFrames(MakeFrame(1003, runFloat153), MakeFrame(1026, actP1_143), MakeFrame(5022, rollP1_4_150), MakeFrame(5028, mvFloat1_153), MakeFrame(5028, mvFloat2_153), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r153c.MechanicAudit.Mechanics["specialStopsHero"].Mismatches != 0 ||
                    !r153c.MechanicAudit.Mechanics["specialStopsHero"].SubMatches.TryGetValue("roadblockFloatingBypass", out long fb153) || fb153 != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 153c): R3-M6 split floating bypass missed (m={r153c.MechanicAudit.Mechanics["specialStopsHero"].Matches}, mis={r153c.MechanicAudit.Mechanics["specialStopsHero"].Mismatches}).");
                    return 1;
                }

                // 153d (R3-M7): Optional FillingStation stop rejected on step exhaustion (End=true / roll 1) and on Stop=false, accepted on spare steps + Stop=true!
                int ltcFill1_153 = dec143.Register(new StubLandTypeChange { NodeId = 1, NewLandType = BoardCatalog.LandTypeFillingStation });
                int rollP1_1_153 = dec143.Register(new StubThrowDice { PlayerId = 1, MovePoint = 1 });
                int mv01End_153 = dec143.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = true });
                int scTrue153 = dec143.Register(new StubStopOrContinue { PlayerId = 1, Stop = true });
                int scFalse153 = dec143.Register(new StubStopOrContinue { PlayerId = 1, Stop = false });
                var r153d1 = ReplayEvaluator.EvaluateBytes("v13-r3-m7-exhausted",
                    ConcatFrames(MakeFrame(1003, runLoud153), MakeFrame(1119, ltcFill1_153), MakeFrame(1026, actP1_143), MakeFrame(5022, rollP1_1_153), MakeFrame(5028, mv01End_153), MakeFrame(5078, scTrue153), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r153d1.MechanicAudit.Mechanics["specialStopsHero"].SubMatches.TryGetValue("fillingStationStop", out long fsEx) && fsEx > 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 153d1): R3-M7 step-exhausted roll credited fillingStationStop ({fsEx}).");
                    return 1;
                }
                var r153d2 = ReplayEvaluator.EvaluateBytes("v13-r3-m7-continue",
                    ConcatFrames(MakeFrame(1003, runLoud153), MakeFrame(1119, ltcFill1_153), MakeFrame(1026, actP1_143), MakeFrame(5022, rollP1_4_150), MakeFrame(5028, mvFloat1_153), MakeFrame(5078, scFalse153), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if ((r153d2.MechanicAudit.Mechanics["specialStopsHero"].SubMatches.TryGetValue("fillingStationStop", out long fsCont) && fsCont > 0) ||
                    !r153d2.MechanicAudit.Mechanics["specialStopsHero"].SubMatches.TryGetValue("fillingStationContinue", out long fsContOk) || fsContOk != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 153d2): R3-M7 Stop=false misclassified as fillingStationStop.");
                    return 1;
                }
                var r153d3 = ReplayEvaluator.EvaluateBytes("v13-r3-m7-stop",
                    ConcatFrames(MakeFrame(1003, runLoud153), MakeFrame(1119, ltcFill1_153), MakeFrame(1026, actP1_143), MakeFrame(5022, rollP1_4_150), MakeFrame(5028, mvFloat1_153), MakeFrame(5078, scTrue153), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (!r153d3.MechanicAudit.Mechanics["specialStopsHero"].SubMatches.TryGetValue("fillingStationStop", out long fsOk) || fsOk != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 153d3): R3-M7 spare-step Stop=true did not credit fillingStationStop.");
                    return 1;
                }

                // 153e (Known #2 + R3-H3 in ReplayCertifier): Pirate explicit 5056 CD=1 followed by empty 5056 in R1 stays CD=1 (ready in R2!),
                // and Battle/100401 in R1 does NOT put Pirate on CD!
                var pirate44_153 = new StubUnit { Id = 44, Hero = new StubHero { HeroId = 1004, MonsterType = 20, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 100, MaxHp = 100, SkillCds = new Dictionary<int, int> { [100401] = 0 } } };
                int runPir153 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15305, StartTime = 1700015305, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, PveBossActive = true, Players = new List<StubUnit> { p1Hp10_153 }, Monsters = new List<StubUnit> { pirate44_153 } } });
                int actPir153 = dec143.Register(new StubActionStart { PlayerId = 44 });
                int rollPir153 = dec143.Register(new StubThrowDice { PlayerId = 44, MovePoint = 1 });
                int castPirCd1 = dec143.Register(new StubUseEffectCard { PlayerId = 44, UseSkill = true, SkillId = 100401, SkillCds = new Dictionary<int, int> { [100401] = 1 } });
                int castPirEmpty = dec143.Register(new StubUseEffectCard { PlayerId = 44, UseSkill = true, SkillId = 100401 });
                int dmgPir153 = dec143.Register(new StubAttr { PlayerId = 44, Cause = new StubCause { S = 1, Id = 100401 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 6, ChangeHp = -4, RealHp = 6, RealChangeHp = -4, MaxHp = 10 } } } });
                int dmgPirR2_153 = dec143.Register(new StubAttr { PlayerId = 44, Cause = new StubCause { S = 1, Id = 100401 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 6, CurrHp = 2, ChangeHp = -4, RealHp = 2, RealChangeHp = -4, MaxHp = 10 } } } });
                int battlePir153 = dec143.Register(new StubAttr { PlayerId = 44, Cause = new StubCause { S = 12, Id = 100401 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 6, ChangeHp = -4, RealHp = 6, RealChangeHp = -4, MaxHp = 10 } } } });
                int rs2_153 = dec143.Register(new StubRoundNotify { Round = 2 });
                var r153e1 = ReplayEvaluator.EvaluateBytes("v13-r3-k2-pirate-cd1",
                    ConcatFrames(MakeFrame(1003, runPir153), MakeFrame(1026, actPir153), MakeFrame(5056, castPirCd1), MakeFrame(1040, dmgPir153), MakeFrame(5056, castPirEmpty), MakeFrame(5022, rollPir153), MakeFrame(1026, actP1_143),
                        MakeFrame(1015, rs2_153), MakeFrame(1026, actPir153), MakeFrame(5056, castPirCd1), MakeFrame(1040, dmgPirR2_153), MakeFrame(5022, rollPir153), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r153e1.DirectDamageAudit.Skills["pirate1004"].Mismatches != 0 || r153e1.DirectDamageAudit.Skills["pirate1004"].Matches != 2)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 153e1): Known #2 Pirate CD=1 overwritten by empty 5056 (m={r153e1.DirectDamageAudit.Skills["pirate1004"].Matches}, mis={r153e1.DirectDamageAudit.Skills["pirate1004"].Mismatches}).");
                    return 1;
                }
                var r153e2 = ReplayEvaluator.EvaluateBytes("v13-r3-h3-pirate-battle-1040",
                    ConcatFrames(MakeFrame(1003, runPir153), MakeFrame(1040, battlePir153), MakeFrame(1015, rs2_153), MakeFrame(1026, actPir153), MakeFrame(5056, castPirCd1), MakeFrame(1040, dmgPirR2_153), MakeFrame(5022, rollPir153), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r153e2.DirectDamageAudit.Skills["pirate1004"].Mismatches != 0 || r153e2.DirectDamageAudit.Skills["pirate1004"].Matches != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 153e2): R3-H3 Battle/100401 put Pirate on CD (m={r153e2.DirectDamageAudit.Skills["pirate1004"].Matches}, mis={r153e2.DirectDamageAudit.Skills["pirate1004"].Mismatches}).");
                    return 1;
                }

                // Test 154 (V13-R3 Recheck Batch 2):
                // 154a (Known #2 across 1113 snapshot in ReplayCertifier): Pirate R1 explicit CD=1 -> 1113 CD=1 -> empty 5056 -> R2 casts -> 2 matches, 0 mismatches!
                var pir44Cd1Snap154 = new StubUnit { Id = 44, Hero = new StubHero { HeroId = 1004, MonsterType = 20, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 100, MaxHp = 100, SkillCds = new Dictionary<int, int> { [100401] = 1 } } };
                var p1Hp6_154 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 6, MaxHp = 10 } };
                int snapPir154 = dec143.Register(new StubSnap { PlayerId = 44, Room = new StubRoom { Id = 15305, StartTime = 1700015305, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, PveBossActive = true, Players = new List<StubUnit> { p1Hp6_154 }, Monsters = new List<StubUnit> { pir44Cd1Snap154 } } });
                var r154a = ReplayEvaluator.EvaluateBytes("v13-r3-rc-k2-snap-cd1",
                    ConcatFrames(MakeFrame(1003, runPir153), MakeFrame(1026, actPir153), MakeFrame(5056, castPirCd1), MakeFrame(1040, dmgPir153),
                        MakeFrame(1113, snapPir154), MakeFrame(5056, castPirEmpty), MakeFrame(5022, rollPir153), MakeFrame(1026, actP1_143),
                        MakeFrame(1015, rs2_153), MakeFrame(1026, actPir153), MakeFrame(5056, castPirCd1), MakeFrame(1040, dmgPirR2_153), MakeFrame(5022, rollPir153), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r154a.DirectDamageAudit.Skills["pirate1004"].Mismatches != 0 || r154a.DirectDamageAudit.Skills["pirate1004"].Matches != 2)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 154a): Known #2 snapshot CD=1 lost provenance (m={r154a.DirectDamageAudit.Skills["pirate1004"].Matches}, mis={r154a.DirectDamageAudit.Skills["pirate1004"].Mismatches}).");
                    return 1;
                }

                // 154b (R3-H4 Piñata incompatible Skill/101601 during Piñata turn -> 0 matches, >=1 mismatch!):
                var pin154 = new StubUnit { Id = 40, Hero = new StubHero { HeroId = 1040, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 100, MaxHp = 100 } };
                var p1At1Pin154 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10 } };
                int runPin154 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15401, StartTime = 1700015401, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1At1Pin154 }, Monsters = new List<StubUnit> { pin154 } } });
                int actPin154 = dec143.Register(new StubActionStart { PlayerId = 40 });
                int rollPin154 = dec143.Register(new StubThrowDice { PlayerId = 40, MovePoint = 4 });
                int mvPinStep1 = dec143.Register(new StubMove { PlayerId = 40, NodeIds = new[] { 0, 1 }, End = false });
                int dmgPinOk = dec143.Register(new StubAttr { PlayerId = 40, Cause = new StubCause { S = 1, Id = 104011 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealHp = 8, RealChangeHp = -2, MaxHp = 10 } } } });
                int mvPinRest = dec143.Register(new StubMove { PlayerId = 40, NodeIds = new[] { 1, 2, 3, 4 }, End = true });
                int dmgPinWrong = dec143.Register(new StubAttr { PlayerId = 40, Cause = new StubCause { S = 1, Id = 101601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealHp = 6, RealChangeHp = -2, MaxHp = 10 } } } });
                var r154b = ReplayEvaluator.EvaluateBytes("v13-r3-rc-h4-pinata-extra",
                    ConcatFrames(MakeFrame(1003, runPin154), MakeFrame(1026, actPin154), MakeFrame(5022, rollPin154), MakeFrame(5028, mvPinStep1), MakeFrame(1040, dmgPinOk), MakeFrame(5028, mvPinRest), MakeFrame(1040, dmgPinWrong), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r154b.DirectDamageAudit.Skills["pinata1040"].Matches != 0 || r154b.DirectDamageAudit.Skills["pinata1040"].Mismatches < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 154b): R3-H4 Piñata extra Skill/101601 credited match (m={r154b.DirectDamageAudit.Skills["pinata1040"].Matches}, mis={r154b.DirectDamageAudit.Skills["pinata1040"].Mismatches}).");
                    return 1;
                }

                // 154c (R3-H4 Collector Bear Battle/107301 attention grant rejected -> 0 matches, >=1 mismatch!):
                var bear154 = new StubUnit { Id = 73, Hero = new StubHero { HeroId = 1073, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 100, MaxHp = 100 } };
                int runBear154 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15402, StartTime = 1700015402, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1Hp10_153 }, Monsters = new List<StubUnit> { bear154 } } });
                int actBear154 = dec143.Register(new StubActionStart { PlayerId = 73 });
                int castBear154 = dec143.Register(new StubUseEffectCard { PlayerId = 73, UseSkill = true, SkillId = 107301, SkillCds = new Dictionary<int, int> { [107301] = 2 } });
                int dmgBear154 = dec143.Register(new StubAttr { PlayerId = 73, Cause = new StubCause { S = 1, Id = 107301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealHp = 8, RealChangeHp = -2, MaxHp = 10 } } } });
                int battleAttn154 = dec143.Register(new StubAttr { PlayerId = 73, Cause = new StubCause { S = 12, Id = 107301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 7731, BuffId = 10711103 } } } } });
                int rollBear154 = dec143.Register(new StubThrowDice { PlayerId = 73, MovePoint = 1 });
                var r154c = ReplayEvaluator.EvaluateBytes("v13-r3-rc-h4-bear-battle-attn",
                    ConcatFrames(MakeFrame(1003, runBear154), MakeFrame(1026, actBear154), MakeFrame(5056, castBear154), MakeFrame(1040, dmgBear154), MakeFrame(1040, battleAttn154), MakeFrame(5022, rollBear154), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r154c.DirectDamageAudit.Skills["bear1073"].Matches != 0 || r154c.DirectDamageAudit.Skills["bear1073"].Mismatches < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 154c): R3-H4 Bear Battle/107301 attention grant accepted (m={r154c.DirectDamageAudit.Skills["bear1073"].Matches}, mis={r154c.DirectDamageAudit.Skills["bear1073"].Mismatches}).");
                    return 1;
                }

                // 154d (R3-M6 multi-roadblock continuous walk [0,1,2,3] == split [0,1]+[1,2,3] == 2 bypasses; obstacle UID replace -> 0 bypasses!):
                var twoRbMap154 = new Dictionary<int, StubBuffArray>
                {
                    [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [101] = new StubBuffInfo { UniqueId = 101, BuffId = 210001 } } },
                    [2] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [102] = new StubBuffInfo { UniqueId = 102, BuffId = 210001 } } }
                };
                int runTwoRb154 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15403, StartTime = 1700015403, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = twoRbMap154, Players = new List<StubUnit> { p1Float153 } } });
                int mvFloat0123 = dec143.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1, 2, 3 }, End = true });
                var r154d1 = ReplayEvaluator.EvaluateBytes("v13-r3-rc-m6-multi-rb",
                    ConcatFrames(MakeFrame(1003, runTwoRb154), MakeFrame(1026, actP1_143), MakeFrame(5022, rollP1_4_150), MakeFrame(5028, mvFloat0123), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (!r154d1.MechanicAudit.Mechanics["specialStopsHero"].SubMatches.TryGetValue("roadblockFloatingBypass", out long fbMulti) || fbMulti != 2)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 154d1): R3-M6 continuous [0,1,2,3] across 2 roadblocks gave {fbMulti} bypasses (expected 2).");
                    return 1;
                }
                int lbClear1 = dec143.Register(new StubLandBuffsS2C { Buffs = new List<StubLandBuffsWrap> { new StubLandBuffsWrap { NodeId = 1, BuffArr = new StubBuffArray() } } });
                int lbNew1 = dec143.Register(new StubLandBuffsS2C { Buffs = new List<StubLandBuffsWrap> { new StubLandBuffsWrap { NodeId = 1, BuffArr = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [999] = new StubBuffInfo { UniqueId = 999, BuffId = 210001 } } } } } });
                var r154d2 = ReplayEvaluator.EvaluateBytes("v13-r3-rc-m6-replaced-uid",
                    ConcatFrames(MakeFrame(1003, runFloat153), MakeFrame(1026, actP1_143), MakeFrame(5022, rollP1_4_150), MakeFrame(5028, mvFloat1_153), MakeFrame(1013, lbClear1), MakeFrame(1013, lbNew1), MakeFrame(5028, mvFloat2_153), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r154d2.MechanicAudit.Mechanics["specialStopsHero"].SubMatches.TryGetValue("roadblockFloatingBypass", out long fbRep) && fbRep > 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 154d2): R3-M6 replaced roadblock UID credited stale pending arrival ({fbRep}).");
                    return 1;
                }

                // 154e (R3-M7 empty terminal packet [], End=true closes open optional stop opportunity BEFORE 5078!):
                int mvEmptyEnd154 = dec143.Register(new StubMove { PlayerId = 1, NodeIds = Array.Empty<int>(), End = true });
                var r154e = ReplayEvaluator.EvaluateBytes("v13-r3-rc-m7-empty-end",
                    ConcatFrames(MakeFrame(1003, runLoud153), MakeFrame(1119, ltcFill1_153), MakeFrame(1026, actP1_143), MakeFrame(5022, rollP1_4_150), MakeFrame(5028, mvFloat1_153), MakeFrame(5028, mvEmptyEnd154), MakeFrame(5078, scTrue153), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r154e.MechanicAudit.Mechanics["specialStopsHero"].SubMatches.TryGetValue("fillingStationStop", out long fsEmptyEnd) && fsEmptyEnd > 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 154e): R3-M7 empty terminal MoveS2C [],End=true left optional stop open ({fsEmptyEnd}).");
                    return 1;
                }

                // 154f (Recheck #2 Finding 4 — Known #2 off-turn Pirate replacement UniqueNum 1->2 in 1113 MUST NOT inherit provenance!):
                var pir44U1_154 = new StubUnit { Id = 44, Hero = new StubHero { HeroId = 1004, MonsterType = 20, UniqueNum = 1, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 100, MaxHp = 100, SkillCds = new Dictionary<int, int> { [100401] = 0 } } };
                var pir44U2Cd1_154 = new StubUnit { Id = 44, Hero = new StubHero { HeroId = 1004, MonsterType = 20, UniqueNum = 2, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 100, MaxHp = 100, SkillCds = new Dictionary<int, int> { [100401] = 1 } } };
                int runPirU1_154 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15406, StartTime = 1700015406, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, PveBossActive = true, Players = new List<StubUnit> { p1Hp10_153 }, Monsters = new List<StubUnit> { pir44U1_154 } } });
                int snapPirU2OffTurn = dec143.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { Id = 15406, StartTime = 1700015406, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, PveBossActive = true, Players = new List<StubUnit> { p1Hp6_154 }, Monsters = new List<StubUnit> { pir44U2Cd1_154 } } });
                var r154f = ReplayEvaluator.EvaluateBytes("v13-r3-rc2-k2-offturn-replace",
                    ConcatFrames(MakeFrame(1003, runPirU1_154), MakeFrame(1026, actPir153), MakeFrame(5056, castPirCd1), MakeFrame(1040, dmgPir153),
                        MakeFrame(5022, rollPir153), MakeFrame(1026, actP1_143), MakeFrame(1113, snapPirU2OffTurn), MakeFrame(5056, castPirEmpty),
                        MakeFrame(1015, rs2_153), MakeFrame(1026, actPir153), MakeFrame(5056, castPirCd1), MakeFrame(1040, dmgPirR2_153), MakeFrame(5022, rollPir153), MakeFrame(1026, actP1_143), MakeFrame(1016, fin143)),
                    dec143, cat143);
                if (r154f.DirectDamageAudit.Skills["pirate1004"].Mismatches < 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 154f): Known #2 off-turn Pirate replacement UniqueNum 1->2 inherited old CD provenance (m={r154f.DirectDamageAudit.Skills["pirate1004"].Matches}, mis={r154f.DirectDamageAudit.Skills["pirate1004"].Mismatches}).");
                    return 1;
                }

                // 154g (Recheck #2 Finding 7 — R3-M6 floating roadblock {101}->{101,999} via 1013 & 1113 preserves bypass;
                //       subsequent removal of 101 leaving {999} drops pending arrival -> 0 bypasses!):
                var oneRb101Map = new Dictionary<int, StubBuffArray>
                {
                    [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [101] = new StubBuffInfo { UniqueId = 101, BuffId = 210001 } } }
                };
                var twoUidRbMap = new Dictionary<int, StubBuffArray>
                {
                    [1] = new StubBuffArray
                    {
                        Buffs = new Dictionary<long, StubBuffInfo>
                        {
                            [101] = new StubBuffInfo { UniqueId = 101, BuffId = 210001 },
                            [999] = new StubBuffInfo { UniqueId = 999, BuffId = 210001 }
                        }
                    }
                };
                int runFloat101 = dec143.Register(new StubRunning { Room = new StubRoom { Id = 15407, StartTime = 1700015407, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = oneRb101Map, Players = new List<StubUnit> { p1Float153 } } });
                int lbExpand101_999 = dec143.Register(new StubLandBuffsS2C { Buffs = new List<StubLandBuffsWrap> { new StubLandBuffsWrap { NodeId = 1, BuffArr = twoUidRbMap[1] } } });
                var p1FloatAt1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 10, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 901, BuffId = 3050101 } } } };
                int snapFloatExpand = dec143.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { Id = 15407, StartTime = 1700015407, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = twoUidRbMap, Players = new List<StubUnit> { p1FloatAt1 } } });
                var r154g1 = ReplayEvaluator.EvaluateBytes("v13-r3-rc2-m6-expand-1013",
                    ConcatFrames(MakeFrame(1003, runFloat101), MakeFrame(1026, actP1_143), MakeFrame(5022, rollP1_4_150), MakeFrame(5028, mvFloat1_153), MakeFrame(1013, lbExpand101_999), MakeFrame(5028, mvFloat2_153), MakeFrame(1016, fin143)),
                    dec143, cat143);
                var r154g2 = ReplayEvaluator.EvaluateBytes("v13-r3-rc2-m6-expand-1113",
                    ConcatFrames(MakeFrame(1003, runFloat101), MakeFrame(1026, actP1_143), MakeFrame(5022, rollP1_4_150), MakeFrame(5028, mvFloat1_153), MakeFrame(1113, snapFloatExpand), MakeFrame(5028, mvFloat2_153), MakeFrame(1016, fin143)),
                    dec143, cat143);
                var r154g3 = ReplayEvaluator.EvaluateBytes("v13-r3-rc2-m6-expand-then-drop-101",
                    ConcatFrames(MakeFrame(1003, runFloat101), MakeFrame(1026, actP1_143), MakeFrame(5022, rollP1_4_150), MakeFrame(5028, mvFloat1_153), MakeFrame(1013, lbExpand101_999), MakeFrame(1013, lbNew1), MakeFrame(5028, mvFloat2_153), MakeFrame(1016, fin143)),
                    dec143, cat143);
                r154g1.MechanicAudit.Mechanics["specialStopsHero"].SubMatches.TryGetValue("roadblockFloatingBypass", out long fbExp1013);
                r154g2.MechanicAudit.Mechanics["specialStopsHero"].SubMatches.TryGetValue("roadblockFloatingBypass", out long fbExp1113);
                r154g3.MechanicAudit.Mechanics["specialStopsHero"].SubMatches.TryGetValue("roadblockFloatingBypass", out long fbDrop101);
                if (fbExp1013 != 1 || fbExp1113 != 1 || fbDrop101 != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 154g): R3-M6 surviving UID set intersection wrong (exp1013={fbExp1013}, exp1113={fbExp1113}, drop101={fbDrop101}).");
                    return 1;
                }

                // Test 155 (V13-R4 Batch 4C — R4-M1, R4-M2, R4-M7, R4-M8):
                // 155a (R4-M1): Wrong Cause.S (Battle=12, Unknown=0, HeroBuff=7 on Skills; Battle=12 on Lonely HeroBuffs)
                //               MUST earn ZERO affirmative credits across Crane, Swallow, Lonely, and Phoenix!
                {
                    var cat155 = BuildTestCatalog(82016,
                        "{\"id\":0,\"land_type\":0,\"neighbors\":[1]}," +
                        "{\"id\":1,\"land_type\":0,\"neighbors\":[0,2]}," +
                        "{\"id\":2,\"land_type\":0,\"neighbors\":[1,3]}," +
                        "{\"id\":3,\"land_type\":1,\"neighbors\":[2,4]}," +
                        "{\"id\":4,\"land_type\":0,\"neighbors\":[3,5]}," +
                        "{\"id\":5,\"land_type\":0,\"neighbors\":[4]}");
                    var dec155 = new StubDecoder();
                    int fin155 = dec155.Register(new StubFinish());

                    // Crane 1045: Battle/104501 vs Skill/104501
                    var p1Cr = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 3, Hp = 10, MaxHp = 10 } };
                    var cr22 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 100, MaxHp = 100 } };
                    int runCr = dec155.Register(new StubRunning { Room = new StubRoom { Id = 15501, StartTime = 1700015501, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1Cr }, Monsters = new List<StubUnit> { cr22 } } });
                    int act22 = dec155.Register(new StubActionStart { PlayerId = 22 });
                    int castCr = dec155.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                    int roll22 = dec155.Register(new StubThrowDice { PlayerId = 22, MovePoint = 1 });
                    int crAttrBattle = dec155.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 12, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3 } }, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealHp = 8, RealChangeHp = -2, MaxHp = 10 } } } });
                    int crAttrUnknown = dec155.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 0, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3 } }, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealHp = 8, RealChangeHp = -2, MaxHp = 10 } } } });
                    int crAttrSkill = dec155.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 3 } }, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealHp = 8, RealChangeHp = -2, MaxHp = 10 } } } });
                    var rCrBat = ReplayEvaluator.EvaluateBytes("v13-r4-m1-crane-battle", ConcatFrames(MakeFrame(1003, runCr), MakeFrame(1026, act22), MakeFrame(5056, castCr), MakeFrame(1040, crAttrBattle), MakeFrame(5022, roll22), MakeFrame(1016, fin155)), dec155, cat155);
                    var rCrUnk = ReplayEvaluator.EvaluateBytes("v13-r4-m1-crane-unk", ConcatFrames(MakeFrame(1003, runCr), MakeFrame(1026, act22), MakeFrame(5056, castCr), MakeFrame(1040, crAttrUnknown), MakeFrame(5022, roll22), MakeFrame(1016, fin155)), dec155, cat155);
                    var rCrOk = ReplayEvaluator.EvaluateBytes("v13-r4-m1-crane-skill", ConcatFrames(MakeFrame(1003, runCr), MakeFrame(1026, act22), MakeFrame(5056, castCr), MakeFrame(1040, crAttrSkill), MakeFrame(5022, roll22), MakeFrame(1016, fin155)), dec155, cat155);
                    if (rCrBat.MechanicAudit.Mechanics["crane1045"].Matches != 0 || rCrBat.MechanicAudit.Mechanics["crane1045"].Mismatches < 1 ||
                        rCrUnk.MechanicAudit.Mechanics["crane1045"].Matches != 0 || rCrUnk.MechanicAudit.Mechanics["crane1045"].Mismatches < 1 ||
                        rCrOk.MechanicAudit.Mechanics["crane1045"].Mismatches != 0 || rCrOk.MechanicAudit.Mechanics["crane1045"].Matches != 2)
                    {
                        Console.Error.WriteLine($"SELF-TEST FAILED (Test 155a-crane): R4-M1 Crane Cause.S check failed.");
                        return 1;
                    }

                    // Swallow 1043: Battle/104301 vs Skill/104301
                    var sw23 = new StubUnit { Id = 23, Hero = new StubHero { HeroId = 1043, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 100, MaxHp = 100 } };
                    int runSw = dec155.Register(new StubRunning { Room = new StubRoom { Id = 15502, StartTime = 1700015502, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p1Cr }, Monsters = new List<StubUnit> { sw23, cr22 } } });
                    int act23 = dec155.Register(new StubActionStart { PlayerId = 23 });
                    int castSw = dec155.Register(new StubUseEffectCard { PlayerId = 23, UseSkill = true, SkillId = 104301, SkillCds = new Dictionary<int, int> { [104301] = 2 } });
                    int roll23 = dec155.Register(new StubThrowDice { PlayerId = 23, MovePoint = 1 });
                    int swBat = dec155.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { S = 12, Id = 104301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 22, AddMove = new StubAddMove { PlayerId = 22, CurrAddMove = 2 }, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 55, BuffId = 10430101 } } } } });
                    int swOk = dec155.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { S = 1, Id = 104301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 22, AddMove = new StubAddMove { PlayerId = 22, CurrAddMove = 2 }, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 55, BuffId = 10430101 } } } } });
                    var rSwBat = ReplayEvaluator.EvaluateBytes("v13-r4-m1-swallow-battle", ConcatFrames(MakeFrame(1003, runSw), MakeFrame(1026, act23), MakeFrame(5056, castSw), MakeFrame(1040, swBat), MakeFrame(5022, roll23), MakeFrame(1016, fin155)), dec155, cat155);
                    var rSwOk = ReplayEvaluator.EvaluateBytes("v13-r4-m1-swallow-skill", ConcatFrames(MakeFrame(1003, runSw), MakeFrame(1026, act23), MakeFrame(5056, castSw), MakeFrame(1040, swOk), MakeFrame(5022, roll23), MakeFrame(1016, fin155)), dec155, cat155);
                    if (rSwBat.MechanicAudit.Mechanics["swallow1043"].Matches != 0 || rSwBat.MechanicAudit.Mechanics["swallow1043"].Mismatches < 1 ||
                        rSwOk.MechanicAudit.Mechanics["swallow1043"].Mismatches != 0 || rSwOk.MechanicAudit.Mechanics["swallow1043"].Matches != 2)
                    {
                        Console.Error.WriteLine($"SELF-TEST FAILED (Test 155a-swallow): R4-M1 Swallow Cause.S check failed.");
                        return 1;
                    }

                    // Lonely 1048 (grant + expiry) & Phoenix 1053: Battle vs HeroBuff/Skill
                    var pFar155 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 5, BeBornNodeId = 3, Hp = 10, MaxHp = 10 } };
                    var pNear155 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 3, Hp = 10, MaxHp = 10 } };
                    var lnGrant = new StubUnit { Id = 25, Hero = new StubHero { HeroId = 1048, MonsterType = 11, UniqueNum = 1, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 100, MaxHp = 100, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 7701, BuffId = 10481101 } } } };
                    var lnExp = new StubUnit { Id = 25, Hero = new StubHero { HeroId = 1048, MonsterType = 11, UniqueNum = 1, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 100, MaxHp = 100, AppendMovePoint1 = 2, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 7701, BuffId = 10481101 }, [2] = new StubBuffInfo { UniqueId = 7702, BuffId = 10481102 } } } };
                    int runLnG = dec155.Register(new StubRunning { Room = new StubRoom { Id = 15503, StartTime = 1700015503, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { pFar155 }, Monsters = new List<StubUnit> { lnGrant } } });
                    int runLnE = dec155.Register(new StubRunning { Room = new StubRoom { Id = 15504, StartTime = 1700015504, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { pNear155 }, Monsters = new List<StubUnit> { lnExp } } });
                    int act25 = dec155.Register(new StubActionStart { PlayerId = 25 });
                    int roll25 = dec155.Register(new StubThrowDice { PlayerId = 25, MovePoint = 3 });
                    int lnGBat = dec155.Register(new StubAttr { PlayerId = 25, Cause = new StubCause { S = 12, Id = 7701 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 25, AddMove = new StubAddMove { PlayerId = 25, CurrAddMove = 2 } } } });
                    int lnGOk = dec155.Register(new StubAttr { PlayerId = 25, Cause = new StubCause { S = 7, Id = 7701 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 25, AddMove = new StubAddMove { PlayerId = 25, CurrAddMove = 2 } } } });
                    int lnEBat = dec155.Register(new StubAttr { PlayerId = 25, Cause = new StubCause { S = 12, Id = 7702 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 25, AddMove = new StubAddMove { PlayerId = 25, CurrAddMove = 0 } } } });
                    int lnEOk = dec155.Register(new StubAttr { PlayerId = 25, Cause = new StubCause { S = 7, Id = 7702 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 25, AddMove = new StubAddMove { PlayerId = 25, CurrAddMove = 0 } } } });
                    var rLnGBat = ReplayEvaluator.EvaluateBytes("v13-r4-m1-lonely-g-bat", ConcatFrames(MakeFrame(1003, runLnG), MakeFrame(1040, lnGBat), MakeFrame(1026, act25), MakeFrame(5022, roll25), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["lonely1048"];
                    var rLnGOk = ReplayEvaluator.EvaluateBytes("v13-r4-m1-lonely-g-ok", ConcatFrames(MakeFrame(1003, runLnG), MakeFrame(1040, lnGOk), MakeFrame(1026, act25), MakeFrame(5022, roll25), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["lonely1048"];
                    var rLnEBat = ReplayEvaluator.EvaluateBytes("v13-r4-m1-lonely-e-bat", ConcatFrames(MakeFrame(1003, runLnE), MakeFrame(1040, lnEBat), MakeFrame(1026, act25), MakeFrame(5022, roll25), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["lonely1048"];
                    var rLnEOk = ReplayEvaluator.EvaluateBytes("v13-r4-m1-lonely-e-ok", ConcatFrames(MakeFrame(1003, runLnE), MakeFrame(1040, lnEOk), MakeFrame(1026, act25), MakeFrame(5022, roll25), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["lonely1048"];
                    rLnGBat.SubMatches.TryGetValue("grant", out long gBat);
                    rLnGBat.SubMatches.TryGetValue("diceAddMoveCheck", out long gdBat);
                    rLnGOk.SubMatches.TryGetValue("grant", out long gOk);
                    rLnGOk.SubMatches.TryGetValue("diceAddMoveCheck", out long gdOk);
                    rLnEBat.SubMatches.TryGetValue("expiry", out long eBat);
                    rLnEBat.SubMatches.TryGetValue("diceAddMoveCheck", out long edBat);
                    rLnEOk.SubMatches.TryGetValue("expiry", out long eOk);
                    rLnEOk.SubMatches.TryGetValue("diceAddMoveCheck", out long edOk);
                    if (gBat != 0 || gdBat != 0 || rLnGBat.Mismatches < 1 ||
                        gOk != 1 || gdOk != 1 || rLnGOk.Mismatches != 0 ||
                        eBat != 0 || edBat != 0 || rLnEBat.Mismatches < 1 ||
                        eOk != 1 || edOk != 1 || rLnEOk.Mismatches != 0)
                    {
                        Console.Error.WriteLine($"SELF-TEST FAILED (Test 155a-lonely): R4-M1 Lonely Cause.S check failed (gBat={gBat}/{gdBat}, gOk={gOk}/{gdOk}, eBat={eBat}/{edBat}, eOk={eOk}/{edOk}).");
                        return 1;
                    }

                    var ph24 = new StubUnit { Id = 24, Hero = new StubHero { HeroId = 1053, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 52, MaxHp = 100 } };
                    int runPh = dec155.Register(new StubRunning { Room = new StubRoom { Id = 15505, StartTime = 1700015505, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { pNear155 }, Monsters = new List<StubUnit> { ph24 } } });
                    int act24 = dec155.Register(new StubActionStart { PlayerId = 24 });
                    int roll24 = dec155.Register(new StubThrowDice { PlayerId = 24, MovePoint = 3 });
                    int phBat = dec155.Register(new StubAttr { PlayerId = 24, Cause = new StubCause { S = 12, Id = 105311 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 24, Hp = new StubHp { PlayerId = 24, ChangeHp = -6, RealChangeHp = -6, CurrHp = 46, RealHp = 46, MaxHp = 100 } }, new StubEffect { PlayerId = 24, AddMove = new StubAddMove { PlayerId = 24, CurrAddMove = 2 } } } });
                    int phOk = dec155.Register(new StubAttr { PlayerId = 24, Cause = new StubCause { S = 1, Id = 105311 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 24, Hp = new StubHp { PlayerId = 24, ChangeHp = -6, RealChangeHp = -6, CurrHp = 46, RealHp = 46, MaxHp = 100 } }, new StubEffect { PlayerId = 24, AddMove = new StubAddMove { PlayerId = 24, CurrAddMove = 2 } } } });
                    var rPhBat = ReplayEvaluator.EvaluateBytes("v13-r4-m1-ph-bat", ConcatFrames(MakeFrame(1003, runPh), MakeFrame(1040, phBat), MakeFrame(1026, act24), MakeFrame(5022, roll24), MakeFrame(1016, fin155)), dec155, cat155);
                    var rPhOk = ReplayEvaluator.EvaluateBytes("v13-r4-m1-ph-ok", ConcatFrames(MakeFrame(1003, runPh), MakeFrame(1040, phOk), MakeFrame(1026, act24), MakeFrame(5022, roll24), MakeFrame(1016, fin155)), dec155, cat155);
                    if (rPhBat.MechanicAudit.Mechanics["phoenix1053"].Matches != 0 ||
                        rPhOk.MechanicAudit.Mechanics["phoenix1053"].Mismatches != 0 ||
                        !rPhOk.MechanicAudit.Mechanics["phoenix1053"].SubMatches.TryGetValue("halfHpCrossing", out long hcPhOk) || hcPhOk != 1)
                    {
                        Console.Error.WriteLine($"SELF-TEST FAILED (Test 155a-phoenix): R4-M1 Phoenix Cause.S check failed.");
                        return 1;
                    }

                    // 155d (R4-M8): Lonely 25 UniqueNum 1 (passive UID 7701) replaced via 1018 by UniqueNum 2 WITHOUT passive ->
                    // HeroBuff/7701 CurrAddMove=2 MUST NOT earn grant credit!
                    var lnNoPassive = new StubUnit { Id = 25, Hero = new StubHero { HeroId = 1048, MonsterType = 11, UniqueNum = 2, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 100, MaxHp = 100 } };
                    int replLn = dec155.Register(new StubMonsterRefresh { Monster = lnNoPassive });
                    var rM8 = ReplayEvaluator.EvaluateBytes("v13-r4-m8-lonely-replace", ConcatFrames(MakeFrame(1003, runLnG), MakeFrame(1018, replLn), MakeFrame(1040, lnGOk), MakeFrame(1026, act25), MakeFrame(5022, roll25), MakeFrame(1016, fin155)), dec155, cat155);
                    if (rM8.MechanicAudit.Mechanics["lonely1048"].SubMatches.TryGetValue("grant", out long gM8) && gM8 > 0)
                    {
                        Console.Error.WriteLine($"SELF-TEST FAILED (Test 155d): R4-M8 stale Lonely passive UID 7701 survived 1018 replacement (grant={gM8}).");
                        return 1;
                    }
                    // 155d2 (Recheck Blocker 4): Pending Lonely diceAddMoveCheck MUST NOT cross a 1018 incarnation boundary!
                    // Nearby player: 1026 -> 1018 replacement -> 5022 => noGrant=1, diceAddMoveCheck=0, mismatches=0!
                    // Distant player + valid grant: 1040 -> 1026 -> 1018 replacement -> 5022 => grant=1, diceAddMoveCheck=0, mismatches=0!
                    var lnNearU1 = new StubUnit { Id = 25, Hero = new StubHero { HeroId = 1048, MonsterType = 11, UniqueNum = 1, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 100, MaxHp = 100, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 7701, BuffId = 10481101 } } } };
                    int runLnNear = dec155.Register(new StubRunning { Room = new StubRoom { Id = 15508, StartTime = 1700015508, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { pNear155 }, Monsters = new List<StubUnit> { lnNearU1 } } });
                    var rM8NearRoll = ReplayEvaluator.EvaluateBytes("v13-r4-m8-near-cross-roll", ConcatFrames(MakeFrame(1003, runLnNear), MakeFrame(1026, act25), MakeFrame(1018, replLn), MakeFrame(5022, roll25), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["lonely1048"];
                    var rM8FarRoll = ReplayEvaluator.EvaluateBytes("v13-r4-m8-far-cross-roll", ConcatFrames(MakeFrame(1003, runLnG), MakeFrame(1040, lnGOk), MakeFrame(1026, act25), MakeFrame(1018, replLn), MakeFrame(5022, roll25), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["lonely1048"];
                    rM8NearRoll.SubMatches.TryGetValue("noGrant", out long ngNearRoll);
                    rM8NearRoll.SubMatches.TryGetValue("diceAddMoveCheck", out long dcNearRoll);
                    rM8FarRoll.SubMatches.TryGetValue("grant", out long gFarRoll);
                    rM8FarRoll.SubMatches.TryGetValue("diceAddMoveCheck", out long dcFarRoll);
                    if (ngNearRoll != 1 || dcNearRoll != 0 || rM8NearRoll.Mismatches != 0 ||
                        gFarRoll != 1 || dcFarRoll != 0 || rM8FarRoll.Mismatches != 0)
                    {
                        Console.Error.WriteLine($"SELF-TEST FAILED (Test 155d2): R4-M8 pending Lonely dice check crossed 1018 boundary (near={ngNearRoll}/{dcNearRoll}/mis={rM8NearRoll.Mismatches}, far={gFarRoll}/{dcFarRoll}/mis={rM8FarRoll.Mismatches}).");
                        return 1;
                    }

                    // 155b (R4-M2): Non-floating forced-stop audit MUST be packetization-invariant across atomic & split UID replacement!
                    var p1Nf0 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 3, Hp = 10, MaxHp = 10 } };
                    var p1Nf1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 3, Hp = 10, MaxHp = 10 } };
                    var rb101 = new Dictionary<int, StubBuffArray> { [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [101] = new StubBuffInfo { UniqueId = 101, BuffId = 210001 } } } };
                    var rb999 = new Dictionary<int, StubBuffArray> { [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [999] = new StubBuffInfo { UniqueId = 999, BuffId = 210001 } } } };
                    var rbBoth = new Dictionary<int, StubBuffArray> { [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [101] = new StubBuffInfo { UniqueId = 101, BuffId = 210001 }, [999] = new StubBuffInfo { UniqueId = 999, BuffId = 210001 } } } };
                    var gourd101 = new Dictionary<int, StubBuffArray> { [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [101] = new StubBuffInfo { UniqueId = 101, BuffId = MonsterDiceModel.BuffIdGourdDrink_1301204 } } } };
                    int runNfRb = dec155.Register(new StubRunning { Room = new StubRoom { Id = 15506, StartTime = 1700015506, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rb101, Players = new List<StubUnit> { p1Nf0 } } });
                    int runNfGourd = dec155.Register(new StubRunning { Room = new StubRoom { Id = 15507, StartTime = 1700015507, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = gourd101, Players = new List<StubUnit> { p1Nf0 } } });
                    int actP1_155 = dec155.Register(new StubActionStart { PlayerId = 1 });
                    int rollP1_4_155 = dec155.Register(new StubThrowDice { PlayerId = 1, MovePoint = 4 });
                    int mv01_155 = dec155.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = false });
                    int mvEnd_155 = dec155.Register(new StubMove { PlayerId = 1, NodeIds = Array.Empty<int>(), End = true });
                    int mvDep12_155 = dec155.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 2 }, End = true });
                    int lbClear155 = dec155.Register(new StubLandBuffsS2C { Buffs = new List<StubLandBuffsWrap> { new StubLandBuffsWrap { NodeId = 1, BuffArr = new StubBuffArray() } } });
                    int lb999_155 = dec155.Register(new StubLandBuffsS2C { Buffs = new List<StubLandBuffsWrap> { new StubLandBuffsWrap { NodeId = 1, BuffArr = rb999[1] } } });
                    int lbBoth155 = dec155.Register(new StubLandBuffsS2C { Buffs = new List<StubLandBuffsWrap> { new StubLandBuffsWrap { NodeId = 1, BuffArr = rbBoth[1] } } });
                    int snap999_155 = dec155.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { Id = 15506, StartTime = 1700015506, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rb999, Players = new List<StubUnit> { p1Nf1 } } });

                    var rKeep = ReplayEvaluator.EvaluateBytes("v13-r4-m2-keep", ConcatFrames(MakeFrame(1003, runNfRb), MakeFrame(1026, actP1_155), MakeFrame(5022, rollP1_4_155), MakeFrame(5028, mv01_155), MakeFrame(5028, mvEnd_155), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["specialStopsHero"];
                    var rAtom1013 = ReplayEvaluator.EvaluateBytes("v13-r4-m2-atom1013", ConcatFrames(MakeFrame(1003, runNfRb), MakeFrame(1026, actP1_155), MakeFrame(5022, rollP1_4_155), MakeFrame(5028, mv01_155), MakeFrame(1013, lb999_155), MakeFrame(5028, mvEnd_155), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["specialStopsHero"];
                    var rSplit1013 = ReplayEvaluator.EvaluateBytes("v13-r4-m2-split1013", ConcatFrames(MakeFrame(1003, runNfRb), MakeFrame(1026, actP1_155), MakeFrame(5022, rollP1_4_155), MakeFrame(5028, mv01_155), MakeFrame(1013, lbClear155), MakeFrame(1013, lb999_155), MakeFrame(5028, mvEnd_155), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["specialStopsHero"];
                    var rAtom1113 = ReplayEvaluator.EvaluateBytes("v13-r4-m2-atom1113", ConcatFrames(MakeFrame(1003, runNfRb), MakeFrame(1026, actP1_155), MakeFrame(5022, rollP1_4_155), MakeFrame(5028, mv01_155), MakeFrame(1113, snap999_155), MakeFrame(5028, mvEnd_155), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["specialStopsHero"];
                    var rExpand = ReplayEvaluator.EvaluateBytes("v13-r4-m2-expand", ConcatFrames(MakeFrame(1003, runNfRb), MakeFrame(1026, actP1_155), MakeFrame(5022, rollP1_4_155), MakeFrame(5028, mv01_155), MakeFrame(1013, lbBoth155), MakeFrame(5028, mvEnd_155), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["specialStopsHero"];
                    var rExpDrop = ReplayEvaluator.EvaluateBytes("v13-r4-m2-exp-drop", ConcatFrames(MakeFrame(1003, runNfRb), MakeFrame(1026, actP1_155), MakeFrame(5022, rollP1_4_155), MakeFrame(5028, mv01_155), MakeFrame(1013, lbBoth155), MakeFrame(1013, lb999_155), MakeFrame(5028, mvEnd_155), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["specialStopsHero"];
                    var rAtomDep = ReplayEvaluator.EvaluateBytes("v13-r4-m2-atom-dep", ConcatFrames(MakeFrame(1003, runNfRb), MakeFrame(1026, actP1_155), MakeFrame(5022, rollP1_4_155), MakeFrame(5028, mv01_155), MakeFrame(1013, lb999_155), MakeFrame(5028, mvDep12_155), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["specialStopsHero"];
                    var rUnchDep = ReplayEvaluator.EvaluateBytes("v13-r4-m2-unch-dep", ConcatFrames(MakeFrame(1003, runNfRb), MakeFrame(1026, actP1_155), MakeFrame(5022, rollP1_4_155), MakeFrame(5028, mv01_155), MakeFrame(5028, mvDep12_155), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["specialStopsHero"];
                    var rGourdRep = ReplayEvaluator.EvaluateBytes("v13-r4-m2-gourd-rep", ConcatFrames(MakeFrame(1003, runNfGourd), MakeFrame(1026, actP1_155), MakeFrame(5022, rollP1_4_155), MakeFrame(5028, mv01_155), MakeFrame(1013, lb999_155), MakeFrame(5028, mvEnd_155), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["specialStopsHero"];
                    if (rKeep.Matches != 1 || rKeep.Unresolved != 0 ||
                        rAtom1013.Matches != 0 || rAtom1013.Mismatches != 0 || rAtom1013.Unresolved != 1 ||
                        rSplit1013.Matches != 0 || rSplit1013.Mismatches != 0 || rSplit1013.Unresolved != 1 ||
                        rAtom1113.Matches != 0 || rAtom1113.Mismatches != 0 || rAtom1113.Unresolved != 1 ||
                        rExpand.Matches != 1 || rExpand.Unresolved != 0 ||
                        rExpDrop.Matches != 0 || rExpDrop.Mismatches != 0 || rExpDrop.Unresolved != 1 ||
                        rAtomDep.Mismatches != 0 || rAtomDep.Unresolved != 1 ||
                        rUnchDep.Mismatches != 1 ||
                        rGourdRep.Matches != 0 || rGourdRep.Unresolved != 1)
                    {
                        Console.Error.WriteLine($"SELF-TEST FAILED (Test 155b): R4-M2 non-floating roadblock UID replacement audit failed.");
                        return 1;
                    }

                    // 155b2 (Recheck Blocker 3): Two original obstacle kinds {101: Reinforced, 202: Ordinary}, remove 101 leaving {202}
                    // via BOTH 1013 AND 1113, then close 5028([], End=true) => MUST credit roadblockForcedStop=1 (0 reinforcedRoadblockForcedStop)!
                    var mixedRb = new Dictionary<int, StubBuffArray>
                    {
                        [1] = new StubBuffArray
                        {
                            Buffs = new Dictionary<long, StubBuffInfo>
                            {
                                [101] = new StubBuffInfo { UniqueId = 101, BuffId = MonsterDiceModel.BuffIdReinforcedRoadblock_210101 },
                                [202] = new StubBuffInfo { UniqueId = 202, BuffId = MonsterDiceModel.BuffIdRoadblock_210001 }
                            }
                        }
                    };
                    var only202 = new Dictionary<int, StubBuffArray>
                    {
                        [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [202] = new StubBuffInfo { UniqueId = 202, BuffId = MonsterDiceModel.BuffIdRoadblock_210001 } } }
                    };
                    int runMixedRb = dec155.Register(new StubRunning { Room = new StubRoom { Id = 15509, StartTime = 1700015509, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = mixedRb, Players = new List<StubUnit> { p1Nf0 } } });
                    int lbOnly202 = dec155.Register(new StubLandBuffsS2C { Buffs = new List<StubLandBuffsWrap> { new StubLandBuffsWrap { NodeId = 1, BuffArr = only202[1] } } });
                    int snapOnly202 = dec155.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { Id = 15509, StartTime = 1700015509, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = only202, Players = new List<StubUnit> { p1Nf1 } } });
                    var rMix1013 = ReplayEvaluator.EvaluateBytes("v13-r4-m2-mix-1013", ConcatFrames(MakeFrame(1003, runMixedRb), MakeFrame(1026, actP1_155), MakeFrame(5022, rollP1_4_155), MakeFrame(5028, mv01_155), MakeFrame(1013, lbOnly202), MakeFrame(5028, mvEnd_155), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["specialStopsHero"];
                    var rMix1113 = ReplayEvaluator.EvaluateBytes("v13-r4-m2-mix-1113", ConcatFrames(MakeFrame(1003, runMixedRb), MakeFrame(1026, actP1_155), MakeFrame(5022, rollP1_4_155), MakeFrame(5028, mv01_155), MakeFrame(1113, snapOnly202), MakeFrame(5028, mvEnd_155), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["specialStopsHero"];
                    rMix1013.SubMatches.TryGetValue("roadblockForcedStop", out long ord1013);
                    rMix1013.SubMatches.TryGetValue("reinforcedRoadblockForcedStop", out long reinf1013);
                    rMix1113.SubMatches.TryGetValue("roadblockForcedStop", out long ord1113);
                    rMix1113.SubMatches.TryGetValue("reinforcedRoadblockForcedStop", out long reinf1113);
                    if (ord1013 != 1 || reinf1013 != 0 || rMix1013.Mismatches != 0 || rMix1013.Unresolved != 0 ||
                        ord1113 != 1 || reinf1113 != 0 || rMix1113.Mismatches != 0 || rMix1113.Unresolved != 0)
                    {
                        Console.Error.WriteLine($"SELF-TEST FAILED (Test 155b2): R4-M2 removed reinforced block credited instead of surviving ordinary block (1013={ord1013}/{reinf1013}, 1113={ord1113}/{reinf1113}).");
                        return 1;
                    }

                    // 155c (R4-M7): Non-floating arrival on FillingStation + roadblock UID 101 followed by 5078 (Stop=false/true)
                    // MUST earn ZERO fillingStationContinue / fillingStationStop matches!
                    int ltcFill1_155 = dec155.Register(new StubLandTypeChange { NodeId = 1, NewLandType = BoardCatalog.LandTypeFillingStation });
                    int scFalse155 = dec155.Register(new StubStopOrContinue { PlayerId = 1, Stop = false });
                    int scTrue155 = dec155.Register(new StubStopOrContinue { PlayerId = 1, Stop = true });
                    var rM7False = ReplayEvaluator.EvaluateBytes("v13-r4-m7-false", ConcatFrames(MakeFrame(1003, runNfRb), MakeFrame(1119, ltcFill1_155), MakeFrame(1026, actP1_155), MakeFrame(5022, rollP1_4_155), MakeFrame(5028, mv01_155), MakeFrame(5078, scFalse155), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["specialStopsHero"];
                    var rM7True = ReplayEvaluator.EvaluateBytes("v13-r4-m7-true", ConcatFrames(MakeFrame(1003, runNfRb), MakeFrame(1119, ltcFill1_155), MakeFrame(1026, actP1_155), MakeFrame(5022, rollP1_4_155), MakeFrame(5028, mv01_155), MakeFrame(5078, scTrue155), MakeFrame(1016, fin155)), dec155, cat155).MechanicAudit.Mechanics["specialStopsHero"];
                    if ((rM7False.SubMatches.TryGetValue("fillingStationContinue", out long fcF) && fcF > 0) ||
                        (rM7False.SubMatches.TryGetValue("fillingStationStop", out long fsF) && fsF > 0) ||
                        (rM7True.SubMatches.TryGetValue("fillingStationContinue", out long fcT) && fcT > 0) ||
                        (rM7True.SubMatches.TryGetValue("fillingStationStop", out long fsT) && fsT > 0))
                    {
                        Console.Error.WriteLine($"SELF-TEST FAILED (Test 155c): R4-M7 5078 credited optional stop on non-floating forced-stop tile.");
                        return 1;
                    }
                }
            }

            // Test 156 (R5-M4): Floating roadblock bypass MUST track BOTH UID AND obstacle kind across 1013 and 1113!
            // Replacing {101: Roadblock 210001} with {101: Gourd 1301204} (same UID 101, different kind!) must yield 0 roadblockFloatingBypass,
            // while keeping {101: Roadblock 210001} (or adding a second obstacle while preserving 101's Roadblock kind) yields 1!
            {
                var dec156 = new StubDecoder();
                var cat156 = BuildTestCatalog(82016,
                    "{\"id\":0,\"land_type\":1,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":0,\"neighbors\":[0,2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[1]}");
                var floatBuff = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = 3051, BuffId = MonsterDiceModel.BuffIdFloatingPass_305 } };
                var pFloat0 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 0, Hp = 10, Buffs = floatBuff } };
                var pFloat1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 0, Hp = 10, Buffs = floatBuff } };
                var rb101 = new Dictionary<int, StubBuffArray> { [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [101] = new StubBuffInfo { UniqueId = 101, BuffId = MonsterDiceModel.BuffIdRoadblock_210001 } } } };
                var gourd101 = new Dictionary<int, StubBuffArray> { [1] = new StubBuffArray { Buffs = new Dictionary<long, StubBuffInfo> { [101] = new StubBuffInfo { UniqueId = 101, BuffId = MonsterDiceModel.BuffIdGourdDrink_1301204 } } } };
                var rb101PlusGourd202 = new Dictionary<int, StubBuffArray>
                {
                    [1] = new StubBuffArray
                    {
                        Buffs = new Dictionary<long, StubBuffInfo>
                        {
                            [101] = new StubBuffInfo { UniqueId = 101, BuffId = MonsterDiceModel.BuffIdRoadblock_210001 },
                            [202] = new StubBuffInfo { UniqueId = 202, BuffId = MonsterDiceModel.BuffIdGourdDrink_1301204 }
                        }
                    }
                };
                int runF156 = dec156.Register(new StubRunning { Room = new StubRoom { Id = 15601, StartTime = 1700015601, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = rb101, Players = new List<StubUnit> { pFloat0 } } });
                int act156 = dec156.Register(new StubActionStart { PlayerId = 1 });
                int roll156 = dec156.Register(new StubThrowDice { PlayerId = 1, MovePoint = 4 });
                int mv01_156 = dec156.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 0, 1 }, End = false });
                int mv12_156 = dec156.Register(new StubMove { PlayerId = 1, NodeIds = new[] { 1, 2 }, End = true });
                int lbGourd101 = dec156.Register(new StubLandBuffsS2C { Buffs = new List<StubLandBuffsWrap> { new StubLandBuffsWrap { NodeId = 1, BuffArr = gourd101[1] } } });
                int snapGourd101 = dec156.Register(new StubSnap { PlayerId = 1, Room = new StubRoom { Id = 15601, StartTime = 1700015601, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, LandBuffs = gourd101, Players = new List<StubUnit> { pFloat1 } } });
                int lbKeep101 = dec156.Register(new StubLandBuffsS2C { Buffs = new List<StubLandBuffsWrap> { new StubLandBuffsWrap { NodeId = 1, BuffArr = rb101PlusGourd202[1] } } });
                int fin156 = dec156.Register(new StubFinish());

                var rF1013 = ReplayEvaluator.EvaluateBytes("v13-r5-m4-1013", ConcatFrames(MakeFrame(1003, runF156), MakeFrame(1026, act156), MakeFrame(5022, roll156), MakeFrame(5028, mv01_156), MakeFrame(1013, lbGourd101), MakeFrame(5028, mv12_156), MakeFrame(1016, fin156)), dec156, cat156).MechanicAudit.Mechanics["specialStopsHero"];
                var rF1113 = ReplayEvaluator.EvaluateBytes("v13-r5-m4-1113", ConcatFrames(MakeFrame(1003, runF156), MakeFrame(1026, act156), MakeFrame(5022, roll156), MakeFrame(5028, mv01_156), MakeFrame(1113, snapGourd101), MakeFrame(5028, mv12_156), MakeFrame(1016, fin156)), dec156, cat156).MechanicAudit.Mechanics["specialStopsHero"];
                var rFKeep = ReplayEvaluator.EvaluateBytes("v13-r5-m4-keep", ConcatFrames(MakeFrame(1003, runF156), MakeFrame(1026, act156), MakeFrame(5022, roll156), MakeFrame(5028, mv01_156), MakeFrame(1013, lbKeep101), MakeFrame(5028, mv12_156), MakeFrame(1016, fin156)), dec156, cat156).MechanicAudit.Mechanics["specialStopsHero"];
                rF1013.SubMatches.TryGetValue("roadblockFloatingBypass", out long bp1013);
                rF1113.SubMatches.TryGetValue("roadblockFloatingBypass", out long bp1113);
                rFKeep.SubMatches.TryGetValue("roadblockFloatingBypass", out long bpKeep);
                if (bp1013 != 0 || rF1013.Mismatches != 0 || bp1113 != 0 || rF1113.Mismatches != 0 || bpKeep != 1 || rFKeep.Mismatches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 156): R5-M4 floating UID+kind audit failed (1013={bp1013}, 1113={bp1113}, keep={bpKeep}).");
                    return 1;
                }
            }

            // Test 157 (v1.4.5): Trendy Mage (1076) 「暗影飞弹」(107601) audit:
            //   - 157a: dist=6 ignored even with higher HP; dist=7 hit for max(1, 6 - crime=2) = 4 dmg (hitMatch).
            //   - 157b: 1040 CrimeNum=8 clamps base dmg at floor 1, stacking +2 from True Culprit 10671302 -> 3 dmg.
            //   - 157c: Eligible player at dist=6 earns negInRange6Safe; NotSelect-only at dist=6 yields negNoEligibleTarget (0 negInRange6Safe).
            //   - 157d: Wrong damage (-6 vs expected -4 at crime=2) and late post-roll 107601 damage both mismatch.
            {
                var cat157 = BuildTestCatalog(82016,
                    "{\"id\":0,\"land_type\":0,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":0,\"neighbors\":[0,2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[1,3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[2,4]}," +
                    "{\"id\":4,\"land_type\":0,\"neighbors\":[3,5]}," +
                    "{\"id\":5,\"land_type\":0,\"neighbors\":[4,6]}," +
                    "{\"id\":6,\"land_type\":0,\"neighbors\":[5,7]}," +
                    "{\"id\":7,\"land_type\":0,\"neighbors\":[6]}");
                var dec157 = new StubDecoder();
                var p6 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 6, BeBornNodeId = 0, Hp = 12, MaxHp = 12, CrimeNum = 0 } };
                var p7 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 7, BeBornNodeId = 0, Hp = 10, MaxHp = 10, CrimeNum = 2 } };
                var tm = new StubUnit { Id = 76, Hero = new StubHero { HeroId = 1076, MonsterType = 11, NodeId = 0, Hp = 24, MaxHp = 24 } };
                int runAB = dec157.Register(new StubRunning { Room = new StubRoom { Id = 15701, StartTime = 1700015701, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p6, p7 }, Monsters = new List<StubUnit> { tm } } });
                int actTm = dec157.Register(new StubActionStart { PlayerId = 76 });
                int castTm = dec157.Register(new StubUseEffectCard { PlayerId = 76, UseSkill = true, SkillId = 107601, SkillCds = new Dictionary<int, int> { [107601] = 1 } });
                int dmg4 = dec157.Register(new StubAttr { PlayerId = 76, Cause = new StubCause { Id = 107601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, ChangeHp = -4, RealChangeHp = -4, CurrHp = 6, RealHp = 6, MaxHp = 10 } } } });
                int rollTm = dec157.Register(new StubThrowDice { PlayerId = 76 });
                int r2 = dec157.Register(new StubRoundNotify { Round = 2 });
                int crimeAndTc = dec157.Register(new StubAttr { PlayerId = 99, Cause = new StubCause { Id = 106702 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, CrimeNum = new StubModifyNum { PlayerId = 2, CurrNum = 8 }, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 7601, BuffId = MonsterDiceModel.BuffIdTrueCulpritVulnPlusTwo_1067 } } } } });
                int dmg3FloorTc = dec157.Register(new StubAttr { PlayerId = 76, Cause = new StubCause { Id = 107601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, ChangeHp = -3, RealChangeHp = -3, CurrHp = 3, RealHp = 3, MaxHp = 10 } } } });
                int dmg6Wrong = dec157.Register(new StubAttr { PlayerId = 76, Cause = new StubCause { Id = 107601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, ChangeHp = -6, RealChangeHp = -6, CurrHp = 4, RealHp = 4, MaxHp = 10 } } } });
                int p6NotSel = dec157.Register(new StubRunning { Room = new StubRoom { Id = 15702, StartTime = 1700015702, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 6, BeBornNodeId = 0, Hp = 12, MaxHp = 12, NotSelect = true } } }, Monsters = new List<StubUnit> { tm } } });
                int p6Only = dec157.Register(new StubRunning { Room = new StubRoom { Id = 15703, StartTime = 1700015703, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { p6 }, Monsters = new List<StubUnit> { tm } } });
                int lateDmg = dec157.Register(new StubAttr { PlayerId = 76, Cause = new StubCause { Id = 107601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -6, RealChangeHp = -6, CurrHp = 6, RealHp = 6, MaxHp = 12 } } } });
                int fin157 = dec157.Register(new StubFinish());

                var rAB = ReplayEvaluator.EvaluateBytes("v145-1076-ab",
                    ConcatFrames(MakeFrame(1003, runAB),
                        MakeFrame(1026, actTm), MakeFrame(5056, castTm), MakeFrame(1040, dmg4), MakeFrame(5022, rollTm),
                        MakeFrame(1015, r2), MakeFrame(1040, crimeAndTc),
                        MakeFrame(1026, actTm), MakeFrame(5056, castTm), MakeFrame(1040, dmg3FloorTc), MakeFrame(5022, rollTm),
                        MakeFrame(1016, fin157)), dec157, cat157).DirectDamageAudit.Skills["trendy1076"];
                var rSafe = ReplayEvaluator.EvaluateBytes("v145-1076-safe",
                    ConcatFrames(MakeFrame(1003, p6Only), MakeFrame(1026, actTm), MakeFrame(5022, rollTm), MakeFrame(1016, fin157)),
                    dec157, cat157).DirectDamageAudit.Skills["trendy1076"];
                var rNoElig = ReplayEvaluator.EvaluateBytes("v145-1076-noelig",
                    ConcatFrames(MakeFrame(1003, p6NotSel), MakeFrame(1026, actTm), MakeFrame(5022, rollTm), MakeFrame(1016, fin157)),
                    dec157, cat157).DirectDamageAudit.Skills["trendy1076"];
                var rWrong = ReplayEvaluator.EvaluateBytes("v145-1076-wrong",
                    ConcatFrames(MakeFrame(1003, runAB), MakeFrame(1026, actTm), MakeFrame(5056, castTm), MakeFrame(1040, dmg6Wrong), MakeFrame(5022, rollTm), MakeFrame(1016, fin157)),
                    dec157, cat157).DirectDamageAudit.Skills["trendy1076"];
                var rLate = ReplayEvaluator.EvaluateBytes("v145-1076-late",
                    ConcatFrames(MakeFrame(1003, p6Only), MakeFrame(1026, actTm), MakeFrame(5022, rollTm), MakeFrame(1040, lateDmg), MakeFrame(1016, fin157)),
                    dec157, cat157).DirectDamageAudit.Skills["trendy1076"];

                rAB.SubMatches.TryGetValue("hitMatch", out long hm157);
                rSafe.SubMatches.TryGetValue("negInRange6Safe", out long safe157);
                rNoElig.SubMatches.TryGetValue("negInRange6Safe", out long noEligSafe157);
                rNoElig.SubMatches.TryGetValue("negNoEligibleTarget", out long noElig157);
                if (rAB.Mismatches != 0 || hm157 != 2 ||
                    rSafe.Mismatches != 0 || safe157 != 1 ||
                    rNoElig.Mismatches != 0 || noEligSafe157 != 0 || noElig157 != 1 ||
                    rWrong.Mismatches == 0 || rLate.Mismatches == 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 157): Trendy Mage 1076 audit failed (hm={hm157}/mis={rAB.Mismatches}, safe={safe157}, noEligSafe={noEligSafe157}, noElig={noElig157}, wrongMis={rWrong.Mismatches}, lateMis={rLate.Mismatches}).");
                    return 1;
                }

                // 157e: Highest-HP tie (both dist=7, HP=10): later-slot P2 hit matches hitTieMatch; hitting both mismatches; hitting non-tied P3 mismatches!
                var pTie1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 101, NodeId = 7, BeBornNodeId = 0, Hp = 10, MaxHp = 10, CrimeNum = 0 } };
                var pTie2 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 102, NodeId = 7, BeBornNodeId = 0, Hp = 10, MaxHp = 10, CrimeNum = 2 } };
                var pLow3 = new StubUnit { Id = 3, Slot = 2, Hero = new StubHero { HeroId = 103, NodeId = 7, BeBornNodeId = 0, Hp = 9, MaxHp = 10, CrimeNum = 0 } };
                int runTie = dec157.Register(new StubRunning { Room = new StubRoom { Id = 15704, StartTime = 1700015704, MapId = 82016, Difficulty = 2, MapDifficultyId = 82016, Round = 1, Players = new List<StubUnit> { pTie1, pTie2, pLow3 }, Monsters = new List<StubUnit> { tm } } });
                int dmgBoth = dec157.Register(new StubAttr { PlayerId = 76, Cause = new StubCause { Id = 107601 }, EffectDatas = new List<StubEffect> {
                    new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, ChangeHp = -6, RealChangeHp = -6, CurrHp = 4, RealHp = 4, MaxHp = 10 } },
                    new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, ChangeHp = -4, RealChangeHp = -4, CurrHp = 6, RealHp = 6, MaxHp = 10 } }
                } });
                int dmgLow3 = dec157.Register(new StubAttr { PlayerId = 76, Cause = new StubCause { Id = 107601 }, EffectDatas = new List<StubEffect> {
                    new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, ChangeHp = -6, RealChangeHp = -6, CurrHp = 3, RealHp = 3, MaxHp = 10 } }
                } });
                var rTieOk = ReplayEvaluator.EvaluateBytes("v145-1076-tie-ok",
                    ConcatFrames(MakeFrame(1003, runTie), MakeFrame(1026, actTm), MakeFrame(5056, castTm), MakeFrame(1040, dmg4), MakeFrame(5022, rollTm), MakeFrame(1016, fin157)),
                    dec157, cat157).DirectDamageAudit.Skills["trendy1076"];
                var rTieBoth = ReplayEvaluator.EvaluateBytes("v145-1076-tie-both",
                    ConcatFrames(MakeFrame(1003, runTie), MakeFrame(1026, actTm), MakeFrame(5056, castTm), MakeFrame(1040, dmgBoth), MakeFrame(5022, rollTm), MakeFrame(1016, fin157)),
                    dec157, cat157).DirectDamageAudit.Skills["trendy1076"];
                var rTieLow = ReplayEvaluator.EvaluateBytes("v145-1076-tie-low",
                    ConcatFrames(MakeFrame(1003, runTie), MakeFrame(1026, actTm), MakeFrame(5056, castTm), MakeFrame(1040, dmgLow3), MakeFrame(5022, rollTm), MakeFrame(1016, fin157)),
                    dec157, cat157).DirectDamageAudit.Skills["trendy1076"];
                rTieOk.SubMatches.TryGetValue("hitTieMatch", out long tieHit157);
                if (rTieOk.Mismatches != 0 || tieHit157 != 1 || rTieBoth.Mismatches == 0 || rTieLow.Mismatches == 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 157e): Trendy Mage 1076 tie audit failed (tieHit={tieHit157}/mis={rTieOk.Mismatches}, bothMis={rTieBoth.Mismatches}, lowMis={rTieLow.Mismatches}).");
                    return 1;
                }
            }

            // Test 158: Crane 1045 re-entrant 10470101 Mandarin Duck reunion HP splice (1795533965521393 R9,
            // full-HP clamp, near-death 1->3->1, and lethal-after-heal 1->3->0 with intervening 1115+1071).
            {
                var cat158 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":1,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":0,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[0]}");
                var dec158 = new StubDecoder();
                var p1_10 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var p2_9 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 4, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var cr1 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 20, MaxHp = 20 } };
                var cr2 = new StubUnit { Id = 23, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20 } };
                int run158a = dec158.Register(new StubRunning { Room = new StubRoom { Id = 15801, StartTime = 1700015801, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1_10, p2_9 }, Monsters = new List<StubUnit> { cr1, cr2 } } });
                int actCr1 = dec158.Register(new StubActionStart { PlayerId = 22 });
                int castCr1 = dec158.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int cr1Attr = dec158.Register(new StubAttr
                {
                    PlayerId = 22,
                    Cause = new StubCause { S = 1, Id = 104501 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0, FrontNodeIds = new[] { 1 } } } },
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }
                    }
                });
                int interCard = dec158.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 0, Id = 0 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Card = new StubCard { PlayerId = 2, Cards = new List<int> { 1, 2 } } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 3, Buff = new StubBuffInfo { UniqueId = 99901, BuffId = 5001001 } } } } });
                int reunion158a = dec158.Register(new StubAttr
                {
                    PlayerId = 1,
                    Cause = new StubCause { S = 7, Id = 10471 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } },
                        new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } },
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } },
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }
                    }
                });
                int rollCr1 = dec158.Register(new StubThrowDice { PlayerId = 22 });
                int actCr2 = dec158.Register(new StubActionStart { PlayerId = 23 });
                int castCr2 = dec158.Register(new StubUseEffectCard { PlayerId = 23, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int cr2Attr = dec158.Register(new StubAttr
                {
                    PlayerId = 23,
                    Cause = new StubCause { S = 1, Id = 104501 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0, FrontNodeIds = new[] { 1 } } } },
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } },
                        new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4, FrontNodeIds = new[] { 0 } } } },
                        new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }
                    }
                });
                int rollCr2 = dec158.Register(new StubThrowDice { PlayerId = 23 });
                int fin158 = dec158.Register(new StubFinish());

                // 158a: Original 1795533965521393 R9 scenario (10->11->9) + intervening Unknown(0) + cmd 1109 + downstream Crane2 expecting P1=9, P2=11.
                var r158a = ReplayEvaluator.EvaluateBytes("crane1045-158a-orig",
                    ConcatFrames(MakeFrame(1003, run158a),
                        MakeFrame(1026, actCr1), MakeFrame(5056, castCr1), MakeFrame(1040, cr1Attr),
                        MakeFrame(1040, interCard), MakeFrame(1109, 0), MakeFrame(1040, reunion158a), MakeFrame(5022, rollCr1),
                        MakeFrame(1026, actCr2), MakeFrame(5056, castCr2), MakeFrame(1040, cr2Attr), MakeFrame(5022, rollCr2),
                        MakeFrame(1016, fin158)), dec158, cat158).MechanicAudit.Mechanics["crane1045"];
                r158a.SubMatches.TryGetValue("tpAndDamage", out long td158a);
                if (r158a.Mismatches != 0 || td158a != 3)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 158a): original 10->11->9 + downstream Crane2 failed (mis={r158a.Mismatches}, td={td158a}).");
                    return 1;
                }

                // 158b: Full-HP clamp (11/11 -> 11 -> 9) must skip duplicate reunion heal so Crane2 sees P1=9 (not 11).
                var p1_11 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 11, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                int run158b = dec158.Register(new StubRunning { Room = new StubRoom { Id = 15802, StartTime = 1700015802, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1_11, p2_9 }, Monsters = new List<StubUnit> { cr1, cr2 } } });
                int reunion158b = dec158.Register(new StubAttr
                {
                    PlayerId = 1,
                    Cause = new StubCause { S = 7, Id = 10471 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } },
                        new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } },
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } },
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }
                    }
                });
                var r158b = ReplayEvaluator.EvaluateBytes("crane1045-158b-fullhp",
                    ConcatFrames(MakeFrame(1003, run158b),
                        MakeFrame(1026, actCr1), MakeFrame(5056, castCr1), MakeFrame(1040, cr1Attr),
                        MakeFrame(1040, reunion158b), MakeFrame(5022, rollCr1),
                        MakeFrame(1026, actCr2), MakeFrame(5056, castCr2), MakeFrame(1040, cr2Attr), MakeFrame(5022, rollCr2),
                        MakeFrame(1016, fin158)), dec158, cat158).MechanicAudit.Mechanics["crane1045"];
                r158b.SubMatches.TryGetValue("tpAndDamage", out long td158b);
                if (r158b.Mismatches != 0 || td158b != 3)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 158b): full-HP 11->11->9 clamp reconstruction failed (mis={r158b.Mismatches}, td={td158b}).");
                    return 1;
                }

                // 158c: Near-death 1->3->1 survives for Crane2, AND lethal-after-heal 1->3->0 (vuln +1) with intervening 1115+1071 succeeds without resurrecting P1.
                var p1_1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 1, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var p1_1v = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 1, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 }, [20008] = new StubBuffInfo { UniqueId = 20008, BuffId = 2000801 } } } };
                int run158cLive = dec158.Register(new StubRunning { Room = new StubRoom { Id = 15803, StartTime = 1700015803, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1_1, p2_9 }, Monsters = new List<StubUnit> { cr1, cr2 } } });
                int run158cDead = dec158.Register(new StubRunning { Room = new StubRoom { Id = 15804, StartTime = 1700015804, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1_1v, p2_9 }, Monsters = new List<StubUnit> { cr1, cr2 } } });
                int cr1Live1 = dec158.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 3, CurrHp = 1, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int cr1Dead3 = dec158.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 3, CurrHp = 0, ChangeHp = -3, RealChangeHp = -3, MaxHp = 11, DamageType = 1 } } } });
                int reunion158c = dec158.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 1, CurrHp = 3, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [20008] = new StubBuffInfo { UniqueId = 20008, BuffId = 2000801 } } } } } });
                int reunion158cLive = dec158.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 1, CurrHp = 3, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int dieP1 = dec158.Register(new StubDie { PlayerId = 1 });
                int cr2AfterLive = dec158.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 1, CurrHp = 0, ChangeHp = -2, RealChangeHp = -1, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int cr2AfterDead = dec158.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                var r158cLive = ReplayEvaluator.EvaluateBytes("crane1045-158c-live",
                    ConcatFrames(MakeFrame(1003, run158cLive), MakeFrame(1026, actCr1), MakeFrame(5056, castCr1), MakeFrame(1040, cr1Live1), MakeFrame(1040, reunion158cLive), MakeFrame(5022, rollCr1),
                        MakeFrame(1026, actCr2), MakeFrame(5056, castCr2), MakeFrame(1040, cr2AfterLive), MakeFrame(5022, rollCr2), MakeFrame(1016, fin158)), dec158, cat158).MechanicAudit.Mechanics["crane1045"];
                var r158cDead = ReplayEvaluator.EvaluateBytes("crane1045-158c-dead",
                    ConcatFrames(MakeFrame(1003, run158cDead), MakeFrame(1026, actCr1), MakeFrame(5056, castCr1), MakeFrame(1040, cr1Dead3), MakeFrame(1115, dieP1), MakeFrame(1071, 0), MakeFrame(1040, reunion158c), MakeFrame(5022, rollCr1),
                        MakeFrame(1026, actCr2), MakeFrame(5056, castCr2), MakeFrame(1040, cr2AfterDead), MakeFrame(5022, rollCr2), MakeFrame(1016, fin158)), dec158, cat158).MechanicAudit.Mechanics["crane1045"];
                r158cLive.SubMatches.TryGetValue("tpAndDamage", out long td158cLive);
                r158cDead.SubMatches.TryGetValue("tpAndDamage", out long td158cDead);
                if (r158cLive.Mismatches != 0 || td158cLive != 3 || r158cDead.Mismatches != 0 || td158cDead != 2)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 158c): near-death / lethal-after-heal failed (liveMis={r158cLive.Mismatches}/td={td158cLive}, deadMis={r158cDead.Mismatches}/td={td158cDead}).");
                    return 1;
                }
            }

            // Test 159: Genuine Crane 1045 preHp contradictions MUST still report Mismatch across corrupted heals,
            // non-qualifying/late meetings, removed/morphed marks, and genuine 1086 layout switches.
            {
                var cat159 = new BoardCatalog();
                string tmpMap159 = Path.Combine(Path.GetTempPath(), "certifier-st159-" + Guid.NewGuid().ToString("N") + ".json");
                try
                {
                    File.WriteAllText(tmpMap159,
                        "{\"maps\":[{\"id\":82015,\"name\":\"Test\",\"layouts\":{" +
                        "\"0\":{\"nodes\":[{\"id\":0,\"land_type\":1,\"neighbors\":[1]},{\"id\":1,\"land_type\":0,\"neighbors\":[2]},{\"id\":2,\"land_type\":0,\"neighbors\":[3]},{\"id\":3,\"land_type\":0,\"neighbors\":[4]},{\"id\":4,\"land_type\":0,\"neighbors\":[5]},{\"id\":5,\"land_type\":1,\"neighbors\":[0]}]}," +
                        "\"1\":{\"nodes\":[{\"id\":46,\"land_type\":1,\"neighbors\":[47]},{\"id\":47,\"land_type\":1,\"neighbors\":[46]}]}" +
                        "}}]}");
                    cat159.LoadJsonFile(tmpMap159);
                }
                finally { try { if (File.Exists(tmpMap159)) File.Delete(tmpMap159); } catch { } }
                var dec159 = new StubDecoder();
                var p1_10 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var p1_5 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 5, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var p2_on0 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 5, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                // p2_off0 at tile 5 is distance 4 > 3 from cr1 (tile 1), so cr1 expects ONLY P1 (no P2 missing-tp confound).
                var p2_off0 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 5, BeBornNodeId = 5, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var cr1 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 20, MaxHp = 20 } };
                int runOn0 = dec159.Register(new StubRunning { Room = new StubRoom { Id = 15901, StartTime = 1700015901, MapId = 82015, MapIndex = 0, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1_10, p2_on0 }, Monsters = new List<StubUnit> { cr1 } } });
                int runHp5 = dec159.Register(new StubRunning { Room = new StubRoom { Id = 15902, StartTime = 1700015902, MapId = 82015, MapIndex = 0, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1_5, p2_on0 }, Monsters = new List<StubUnit> { cr1 } } });
                int runOff0 = dec159.Register(new StubRunning { Room = new StubRoom { Id = 15903, StartTime = 1700015903, MapId = 82015, MapIndex = 0, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1_10, p2_off0 }, Monsters = new List<StubUnit> { cr1 } } });
                int act = dec159.Register(new StubActionStart { PlayerId = 22 });
                int cast = dec159.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int crAttr = dec159.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crAttrDelFirst = dec159.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } }, new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int goodReunion = dec159.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int badDelta99 = dec159.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 99, RealChangeHp = 99, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int badDmgType1 = dec159.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int badCircularReal = dec159.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 5, CurrHp = 11, RealHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int lateMoveP2 = dec159.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 7777 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } } } });
                int morph1047 = dec159.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 7778 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 3, Buff = new StubBuffInfo { UniqueId = 10471, BuffId = 5001001 } } } } });
                int implicit1086Place = dec159.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 0, Id = 0 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 46, FrontNodeIds = new[] { 47 } } } } } });
                int mapIdx1086 = dec159.Register(new StubMapIndexChange { MapId = 82015, NewIndex = 1 });
                int roll = dec159.Register(new StubThrowDice { PlayerId = 22 });
                int fin = dec159.Register(new StubFinish());

                static bool CheckP1PreHpMismatch(MechanicAuditCounter c, string expPreDiag, bool outOfTurn = false)
                {
                    c.SubMatches.TryGetValue("tpAndDamage", out long td);
                    string pTok = outOfTurn ? "p=1" : "victim p=1";
                    return c.Mismatches == 1 && td == 0 && c.Samples.Count == 1 &&
                           c.Samples[0].Contains(pTok, StringComparison.Ordinal) &&
                           c.Samples[0].Contains(expPreDiag, StringComparison.Ordinal);
                }

                int actP2_159 = dec159.Register(new StubActionStart { PlayerId = 2 });
                var rBare = ReplayEvaluator.EvaluateBytes("crane1045-159-bare", ConcatFrames(MakeFrame(1003, runOn0), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crAttr), MakeFrame(5022, roll), MakeFrame(1016, fin)), dec159, cat159).MechanicAudit.Mechanics["crane1045"];
                var r99 = ReplayEvaluator.EvaluateBytes("crane1045-159-d99", ConcatFrames(MakeFrame(1003, runOn0), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crAttr), MakeFrame(1040, badDelta99), MakeFrame(5022, roll), MakeFrame(1016, fin)), dec159, cat159).MechanicAudit.Mechanics["crane1045"];
                var rDt1 = ReplayEvaluator.EvaluateBytes("crane1045-159-dt1", ConcatFrames(MakeFrame(1003, runOn0), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crAttr), MakeFrame(1040, badDmgType1), MakeFrame(5022, roll), MakeFrame(1016, fin)), dec159, cat159).MechanicAudit.Mechanics["crane1045"];
                var rCirc = ReplayEvaluator.EvaluateBytes("crane1045-159-circ", ConcatFrames(MakeFrame(1003, runHp5), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crAttr), MakeFrame(1040, badCircularReal), MakeFrame(5022, roll), MakeFrame(1016, fin)), dec159, cat159).MechanicAudit.Mechanics["crane1045"];
                var rOff0 = ReplayEvaluator.EvaluateBytes("crane1045-159-off0", ConcatFrames(MakeFrame(1003, runOff0), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crAttr), MakeFrame(1040, lateMoveP2), MakeFrame(1040, goodReunion), MakeFrame(5022, roll), MakeFrame(1016, fin)), dec159, cat159).MechanicAudit.Mechanics["crane1045"];
                var rDelFirst = ReplayEvaluator.EvaluateBytes("crane1045-159-delfirst", ConcatFrames(MakeFrame(1003, runOn0), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crAttrDelFirst), MakeFrame(1040, goodReunion), MakeFrame(5022, roll), MakeFrame(1016, fin)), dec159, cat159).MechanicAudit.Mechanics["crane1045"];
                var rMorph = ReplayEvaluator.EvaluateBytes("crane1045-159-morph", ConcatFrames(MakeFrame(1003, runOn0), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crAttr), MakeFrame(1040, morph1047), MakeFrame(1040, goodReunion), MakeFrame(5022, roll), MakeFrame(1016, fin)), dec159, cat159).MechanicAudit.Mechanics["crane1045"];
                var rOotOk = ReplayEvaluator.EvaluateBytes("crane1045-159-oot-ok", ConcatFrames(MakeFrame(1003, runOn0), MakeFrame(1026, actP2_159), MakeFrame(1040, crAttr), MakeFrame(1040, goodReunion), MakeFrame(1016, fin)), dec159, cat159).MechanicAudit.Mechanics["crane1045"];
                var rDir1086Sum = ReplayEvaluator.EvaluateBytes("crane1045-159-dir1086", ConcatFrames(MakeFrame(1003, runOn0), MakeFrame(1026, actP2_159), MakeFrame(1040, crAttr), MakeFrame(1086, mapIdx1086), MakeFrame(1040, goodReunion), MakeFrame(1016, fin)), dec159, cat159);
                var rImp1086Sum = ReplayEvaluator.EvaluateBytes("crane1045-159-imp1086", ConcatFrames(MakeFrame(1003, runOn0), MakeFrame(1026, actP2_159), MakeFrame(1040, crAttr), MakeFrame(1040, implicit1086Place), MakeFrame(1040, goodReunion), MakeFrame(1086, mapIdx1086), MakeFrame(1016, fin)), dec159, cat159);
                var rDir1086 = rDir1086Sum.MechanicAudit.Mechanics["crane1045"];
                var rImp1086 = rImp1086Sum.MechanicAudit.Mechanics["crane1045"];

                if (!CheckP1PreHpMismatch(rBare, "preHp contradiction victim=10 ori=11") ||
                    !CheckP1PreHpMismatch(r99, "preHp contradiction victim=10 ori=11") ||
                    !CheckP1PreHpMismatch(rDt1, "preHp contradiction victim=10 ori=11") ||
                    !CheckP1PreHpMismatch(rCirc, "preHp contradiction victim=5 ori=11") ||
                    !CheckP1PreHpMismatch(rOff0, "preHp contradiction victim=10 ori=11") ||
                    !CheckP1PreHpMismatch(rDelFirst, "preHp contradiction victim=10 ori=11") ||
                    !CheckP1PreHpMismatch(rMorph, "preHp contradiction victim=10 ori=11") ||
                    rOotOk.Mismatches != 0 ||
                    !CheckP1PreHpMismatch(rDir1086, "preHp contradiction victim=10 ori=11", outOfTurn: true) ||
                    !CheckP1PreHpMismatch(rImp1086, "preHp contradiction victim=10 ori=11", outOfTurn: true) ||
                    rImp1086Sum.IllegalMoveEdges != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 159): exact P1 preHp contradiction check failed (bare={rBare.Mismatches}, d99={r99.Mismatches}, dt1={rDt1.Mismatches}, circ={rCirc.Mismatches}, off0={rOff0.Mismatches}, delFirst={rDelFirst.Mismatches}, morph={rMorph.Mismatches}, ootOk={rOotOk.Mismatches}, dir1086={rDir1086.Mismatches}, imp1086={rImp1086.Mismatches}, impIllegal={rImp1086Sum.IllegalMoveEdges}).");
                    return 1;
                }
            }

            // Test 160: Same-round subsequent frames NEVER pollute Crane 1045 pre-cast HP; buff ordering preserves
            // Op=1 shield after Op=0 and deferred outer buff ops; multi-victim partner-UID reunion & Partner306 track effect order.
            {
                var cat160 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":1,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":0,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[0]}");
                var dec160 = new StubDecoder();
                var p1_10 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var p2_on0 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 4, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var cr1 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 20, MaxHp = 20 } };
                var cr2 = new StubUnit { Id = 23, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20 } };
                int run160 = dec160.Register(new StubRunning { Room = new StubRoom { Id = 16001, StartTime = 1700016001, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1_10, p2_on0 }, Monsters = new List<StubUnit> { cr1, cr2 } } });
                int actCr1 = dec160.Register(new StubActionStart { PlayerId = 22 });
                int castCr1 = dec160.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int crAttrBadOri = dec160.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crAttrNormal = dec160.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int reunionP1 = dec160.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int postRollHeal = dec160.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 8, CurrHp = 10, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int rollCr1 = dec160.Register(new StubThrowDice { PlayerId = 22 });
                int actCr2 = dec160.Register(new StubActionStart { PlayerId = 23 });
                int castCr2 = dec160.Register(new StubUseEffectCard { PlayerId = 23, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int cr2Check10 = dec160.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int rollCr2 = dec160.Register(new StubThrowDice { PlayerId = 23 });
                int fin160 = dec160.Register(new StubFinish());

                // 160a: Same-round post-5022 or next-actor 1026 (WITHOUT preceding 5022!) NEVER rescues preHp contradiction;
                // normal 10->8 followed by post-5022 heal 8->10 keeps both unpolluted.
                int actP2_160 = dec160.Register(new StubActionStart { PlayerId = 2 });
                int actP1_160 = dec160.Register(new StubActionStart { PlayerId = 1 });
                var rAfterRoll = ReplayEvaluator.EvaluateBytes("crane1045-160a-postroll", ConcatFrames(MakeFrame(1003, run160), MakeFrame(1026, actCr1), MakeFrame(5056, castCr1), MakeFrame(1040, crAttrBadOri), MakeFrame(5022, rollCr1), MakeFrame(1040, reunionP1), MakeFrame(1016, fin160)), dec160, cat160).MechanicAudit.Mechanics["crane1045"];
                var rNextActorNoRoll = ReplayEvaluator.EvaluateBytes("crane1045-160a-nextact", ConcatFrames(MakeFrame(1003, run160), MakeFrame(1026, actP2_160), MakeFrame(1040, crAttrBadOri), MakeFrame(1026, actP1_160), MakeFrame(1040, reunionP1), MakeFrame(1016, fin160)), dec160, cat160).MechanicAudit.Mechanics["crane1045"];
                var rNormalPost = ReplayEvaluator.EvaluateBytes("crane1045-160a-normal", ConcatFrames(MakeFrame(1003, run160), MakeFrame(1026, actCr1), MakeFrame(5056, castCr1), MakeFrame(1040, crAttrNormal), MakeFrame(5022, rollCr1), MakeFrame(1040, postRollHeal), MakeFrame(1026, actCr2), MakeFrame(5056, castCr2), MakeFrame(1040, cr2Check10), MakeFrame(5022, rollCr2), MakeFrame(1016, fin160)), dec160, cat160).MechanicAudit.Mechanics["crane1045"];
                rAfterRoll.SubMatches.TryGetValue("tpAndDamage", out long td160aRoll);
                rNextActorNoRoll.SubMatches.TryGetValue("tpAndDamage", out long td160aNext);
                rNormalPost.SubMatches.TryGetValue("tpAndDamage", out long td160a);
                if (rAfterRoll.Mismatches != 1 || td160aRoll != 0 || rAfterRoll.Samples.Count != 1 ||
                    !rAfterRoll.Samples[0].Contains("victim p=1", StringComparison.Ordinal) ||
                    !rAfterRoll.Samples[0].Contains("preHp contradiction victim=10 ori=11", StringComparison.Ordinal) ||
                    rNextActorNoRoll.Mismatches != 1 || td160aNext != 0 || rNextActorNoRoll.Samples.Count != 1 ||
                    !rNextActorNoRoll.Samples[0].Contains("p=1", StringComparison.Ordinal) ||
                    !rNextActorNoRoll.Samples[0].Contains("preHp contradiction victim=10 ori=11", StringComparison.Ordinal) ||
                    rNormalPost.Mismatches != 0 || td160a != 3)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 160a): same-round later-frame isolation failed (postRollMis={rAfterRoll.Mismatches}, nextActMis={rNextActorNoRoll.Mismatches}, normMis={rNormalPost.Mismatches}/td={td160a}).");
                    return 1;
                }

                // 160b: Op=1 shield 1071101 appended after Op=0 in F_1047 rejects -2 with exact shield diagnostic AND passes 0-dmg;
                // outer post-trigger Op=2 delete of shield is preserved past F_1047 Op=0.
                int reunionWithShield = dec160.Register(new StubAttr
                {
                    PlayerId = 1,
                    Cause = new StubCause { S = 7, Id = 10471 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } },
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } },
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 71101, BuffId = MonsterDiceModel.BuffIdSkillDamageInvuln_107 } } }
                    }
                });
                int crAttrZeroShield = dec160.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 11, ChangeHp = 0, RealChangeHp = 0, MaxHp = 11, DamageType = 1 } } } });
                var rShieldInsert = ReplayEvaluator.EvaluateBytes("crane1045-160b-shield", ConcatFrames(MakeFrame(1003, run160), MakeFrame(1026, actCr1), MakeFrame(5056, castCr1), MakeFrame(1040, crAttrBadOri), MakeFrame(1040, reunionWithShield), MakeFrame(5022, rollCr1), MakeFrame(1016, fin160)), dec160, cat160).MechanicAudit.Mechanics["crane1045"];
                var rShieldZeroOk = ReplayEvaluator.EvaluateBytes("crane1045-160b-shield-zero", ConcatFrames(MakeFrame(1003, run160), MakeFrame(1026, actCr1), MakeFrame(5056, castCr1), MakeFrame(1040, crAttrZeroShield), MakeFrame(1040, reunionWithShield), MakeFrame(5022, rollCr1), MakeFrame(1016, fin160)), dec160, cat160).MechanicAudit.Mechanics["crane1045"];

                var p1Shield = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 }, [71101] = new StubBuffInfo { UniqueId = 71101, BuffId = MonsterDiceModel.BuffIdSkillDamageInvuln_107 } } } };
                int runShield = dec160.Register(new StubRunning { Room = new StubRoom { Id = 16002, StartTime = 1700016002, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1Shield, p2_on0 }, Monsters = new List<StubUnit> { cr1, cr2 } } });
                int crAttrConsumeShield = dec160.Register(new StubAttr
                {
                    PlayerId = 22,
                    Cause = new StubCause { S = 1, Id = 104501 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } },
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 71101, BuffId = MonsterDiceModel.BuffIdSkillDamageInvuln_107 } } },
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }
                    }
                });
                int reunionKeepsShield = dec160.Register(new StubAttr
                {
                    PlayerId = 1,
                    Cause = new StubCause { S = 7, Id = 10471 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } },
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [71101] = new StubBuffInfo { UniqueId = 71101, BuffId = MonsterDiceModel.BuffIdSkillDamageInvuln_107 } } } }
                    }
                });
                int cr2AfterShieldGone = dec160.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                var rShieldConsumed = ReplayEvaluator.EvaluateBytes("crane1045-160b-del", ConcatFrames(MakeFrame(1003, runShield), MakeFrame(1026, actCr1), MakeFrame(5056, castCr1), MakeFrame(1040, crAttrConsumeShield), MakeFrame(1040, reunionKeepsShield), MakeFrame(5022, rollCr1), MakeFrame(1026, actCr2), MakeFrame(5056, castCr2), MakeFrame(1040, cr2AfterShieldGone), MakeFrame(5022, rollCr2), MakeFrame(1016, fin160)), dec160, cat160).MechanicAudit.Mechanics["crane1045"];
                rShieldInsert.SubMatches.TryGetValue("tpAndDamage", out long td160bIns);
                rShieldZeroOk.SubMatches.TryGetValue("tpAndDamage", out long td160bZero);
                rShieldConsumed.SubMatches.TryGetValue("tpAndDamage", out long td160b);
                if (rShieldInsert.Mismatches != 1 || td160bIns != 0 || rShieldInsert.Samples.Count != 1 ||
                    !rShieldInsert.Samples[0].Contains("victim p=1", StringComparison.Ordinal) ||
                    !rShieldInsert.Samples[0].Contains("invulnerable/zero-dmg victim took damage", StringComparison.Ordinal) ||
                    rShieldZeroOk.Mismatches != 0 || td160bZero != 1 ||
                    rShieldConsumed.Mismatches != 0 || td160b != 3)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 160b): buff-order shield audit failed (insMis={rShieldInsert.Mismatches}, zeroMis={rShieldZeroOk.Mismatches}/td={td160bZero}, delMis={rShieldConsumed.Mismatches}/td={td160b}).");
                    return 1;
                }

                // 160c: Multi-victim cast where victim A arrives on tile 0 occupied by marked partner B (whose UID is cause) BEFORE B is later teleported to tile 4.
                var pA_3 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 3, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var pB_8 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 4, Hp = 8, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var crBoth = new StubUnit { Id = 24, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20 } };
                int runMulti = dec160.Register(new StubRunning { Room = new StubRoom { Id = 16003, StartTime = 1700016003, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 7, Players = new List<StubUnit> { pA_3, pB_8 }, Monsters = new List<StubUnit> { crBoth } } });
                int actBoth = dec160.Register(new StubActionStart { PlayerId = 24 });
                int castBoth = dec160.Register(new StubUseEffectCard { PlayerId = 24, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int crBothAttr = dec160.Register(new StubAttr
                {
                    PlayerId = 24,
                    Cause = new StubCause { S = 1, Id = 104501 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } },
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 5, CurrHp = 3, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } },
                        new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } },
                        new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }
                    }
                });
                int reunionByPartnerUid = dec160.Register(new StubAttr
                {
                    PlayerId = 2,
                    Cause = new StubCause { S = 7, Id = 10472 },
                    EffectDatas = new List<StubEffect>
                    {
                        new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 3, CurrHp = 5, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } },
                        new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } },
                        new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 10, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } },
                        new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }
                    }
                });
                int rollBoth = dec160.Register(new StubThrowDice { PlayerId = 24 });
                var rMulti = ReplayEvaluator.EvaluateBytes("crane1045-160c-partneruid", ConcatFrames(MakeFrame(1003, runMulti), MakeFrame(1026, actBoth), MakeFrame(5056, castBoth), MakeFrame(1040, crBothAttr), MakeFrame(1040, reunionByPartnerUid), MakeFrame(5022, rollBoth), MakeFrame(1016, fin160)), dec160, cat160).MechanicAudit.Mechanics["crane1045"];
                rMulti.SubMatches.TryGetValue("tpAndDamage", out long td160c);
                if (rMulti.Mismatches != 0 || td160c != 2)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 160c): multi-victim partner-UID reunion failed (mis={rMulti.Mismatches}, td={td160c}).");
                    return 1;
                }
            }

            // Test 161 (R2-F1): Duplicate reunion heals for the same victim withhold Crane credit and mark
            // HasAmbiguousHp so downstream Gate 5 Halberd 101001 neither false-passes P1 nor false-fails P3.
            {
                var cat161 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":1,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":0,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":1,\"neighbors\":[0]}");
                var dec161 = new StubDecoder();
                var p1_10 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var p1_11 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 11, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var p2_8 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 4, Hp = 8, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var p3_10 = new StubUnit { Id = 3, Slot = 2, Hero = new StubHero { HeroId = 102, NodeId = 5, BeBornNodeId = 5, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object>() } };
                var cr1 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 20, MaxHp = 20 } };
                var halb = new StubUnit { Id = 30, Hero = new StubHero { HeroId = 1010, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20, SkillCds = new Dictionary<int, int> { [101001] = 0 } } };
                int run10 = dec161.Register(new StubRunning { Room = new StubRoom { Id = 16101, StartTime = 1700016101, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1_10, p2_8, p3_10 }, Monsters = new List<StubUnit> { cr1, halb } } });
                int run11 = dec161.Register(new StubRunning { Room = new StubRoom { Id = 16102, StartTime = 1700016102, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1_11, p2_8, p3_10 }, Monsters = new List<StubUnit> { cr1, halb } } });
                int actCr = dec161.Register(new StubActionStart { PlayerId = 22 });
                int castCr = dec161.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int crAttr = dec161.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int dupReunion = dec161.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int cleanReunion = dec161.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int dupReunion11 = dec161.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int rollCr = dec161.Register(new StubThrowDice { PlayerId = 22 });
                int actH = dec161.Register(new StubActionStart { PlayerId = 30 });
                int castH = dec161.Register(new StubUseEffectCard { PlayerId = 30, UseSkill = true, SkillId = 101001, SkillCds = new Dictionary<int, int> { [101001] = 2 } });
                int hitP1 = dec161.Register(new StubAttr { PlayerId = 30, Cause = new StubCause { S = 1, Id = 101001 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int hitP3 = dec161.Register(new StubAttr { PlayerId = 30, Cause = new StubCause { S = 1, Id = 101001 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int rollH = dec161.Register(new StubThrowDice { PlayerId = 30 });
                int fin161 = dec161.Register(new StubFinish());

                byte[] MakeSeq(int runTok, int reTok, int hitTok) => ConcatFrames(
                    MakeFrame(1003, runTok), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, reTok), MakeFrame(5022, rollCr),
                    MakeFrame(1026, actH), MakeFrame(5056, castH), MakeFrame(1040, hitTok), MakeFrame(5022, rollH), MakeFrame(1016, fin161));

                var sDupP1 = ReplayEvaluator.EvaluateBytes("crane1045-161-dup-p1", MakeSeq(run10, dupReunion, hitP1), dec161, cat161);
                var sDupP3 = ReplayEvaluator.EvaluateBytes("crane1045-161-dup-p3", MakeSeq(run10, dupReunion, hitP3), dec161, cat161);
                var sClnP3 = ReplayEvaluator.EvaluateBytes("crane1045-161-cln-p3", MakeSeq(run10, cleanReunion, hitP3), dec161, cat161);
                var sClnP1 = ReplayEvaluator.EvaluateBytes("crane1045-161-cln-p1", MakeSeq(run10, cleanReunion, hitP1), dec161, cat161);
                var sDup11 = ReplayEvaluator.EvaluateBytes("crane1045-161-dup11", MakeSeq(run11, dupReunion11, hitP1), dec161, cat161);

                var cDupP1 = sDupP1.MechanicAudit.Mechanics["crane1045"];
                var hDupP1 = sDupP1.DirectDamageAudit.Skills["halberd1010"];
                var hDupP3 = sDupP3.DirectDamageAudit.Skills["halberd1010"];
                var cClnP3 = sClnP3.MechanicAudit.Mechanics["crane1045"];
                var hClnP3 = sClnP3.DirectDamageAudit.Skills["halberd1010"];
                var hClnP1 = sClnP1.DirectDamageAudit.Skills["halberd1010"];
                var cDup11 = sDup11.MechanicAudit.Mechanics["crane1045"];
                var hDup11 = sDup11.DirectDamageAudit.Skills["halberd1010"];
                cDupP1.SubMatches.TryGetValue("tpAndDamage", out long tdDup1);
                cClnP3.SubMatches.TryGetValue("tpAndDamage", out long tdCln3);
                cDup11.SubMatches.TryGetValue("tpAndDamage", out long tdDup11);
                hDupP1.SubMatches.TryGetValue("hitMatch", out long hmDup1);
                hClnP3.SubMatches.TryGetValue("hitMatch", out long hmCln3);
                if (cDupP1.Mismatches != 0 || cDupP1.Unresolved != 1 || tdDup1 != 0 || hDupP1.Unresolved != 1 || hDupP1.Mismatches != 0 || hmDup1 != 0 ||
                    hDupP3.Unresolved != 1 || hDupP3.Mismatches != 0 ||
                    cClnP3.Mismatches != 0 || tdCln3 != 1 || hClnP3.Mismatches != 0 || hmCln3 != 1 ||
                    hClnP1.Mismatches != 1 ||
                    cDup11.Mismatches != 0 || cDup11.Unresolved != 1 || tdDup11 != 0 || hDup11.Unresolved != 1 || hDup11.Mismatches != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 161): duplicate-heal / Gate5 Halberd isolation failed (cDup={cDupP1.Mismatches}/{tdDup1}, hDupP1={hDupP1.Unresolved}/{hDupP1.Mismatches}, hDupP3={hDupP3.Unresolved}/{hDupP3.Mismatches}, clnP3={cClnP3.Mismatches}/{tdCln3}/{hmCln3}, hClnP1={hClnP1.Mismatches}, dup11={cDup11.Mismatches}/{cDup11.Unresolved}/{tdDup11}/{hDup11.Unresolved}).");
                    return 1;
                }
            }

            // Test 162 (R2-F2): Two reunions in one Crane cast track chained heals (8->10->11) AND apply
            // second-reunion Op=1 shield 1071101 even when both heals clamp at full HP (11->11->11).
            {
                var cat162 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":1,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":0,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":1,\"neighbors\":[0]}");
                var dec162 = new StubDecoder();
                var pA = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var pB8 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 4, Hp = 8, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var pB11 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 4, Hp = 11, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var pC = new StubUnit { Id = 3, Slot = 2, Hero = new StubHero { HeroId = 102, NodeId = 4, BeBornNodeId = 5, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10473] = new StubBuffInfo { UniqueId = 10473, BuffId = 10470101 } } } };
                var cr1 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20 } };
                var cr2 = new StubUnit { Id = 23, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 4, BackNodeId = -1, FrontNodeIds = new[] { 5 }, Hp = 20, MaxHp = 20 } };
                int runChain = dec162.Register(new StubRunning { Room = new StubRoom { Id = 16201, StartTime = 1700016201, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA, pB8, pC }, Monsters = new List<StubUnit> { cr1, cr2 } } });
                int runFull = dec162.Register(new StubRunning { Room = new StubRoom { Id = 16202, StartTime = 1700016202, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA, pB11, pC }, Monsters = new List<StubUnit> { cr1 } } });
                int act1 = dec162.Register(new StubActionStart { PlayerId = 22 });
                int cast1 = dec162.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int cr1DmgB = dec162.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int cr1ZeroB = dec162.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 11, CurrHp = 11, ChangeHp = 0, RealChangeHp = 0, MaxHp = 11, DamageType = 1 } } } });
                int re1Chain = dec162.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 10, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 10474, BuffId = 10470101 } } } } });
                int re2Chain = dec162.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 10474 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 3, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int re1Full = dec162.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 11, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 10474, BuffId = 10470101 } } } } });
                int re2FullShield = dec162.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 10474 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 11, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 71102, BuffId = MonsterDiceModel.BuffIdSkillDamageInvuln_107 } } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 3, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int roll1 = dec162.Register(new StubThrowDice { PlayerId = 22 });
                int act2 = dec162.Register(new StubActionStart { PlayerId = 23 });
                int cast2 = dec162.Register(new StubUseEffectCard { PlayerId = 23, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int cr2Check = dec162.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 3, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 5 } } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int roll2 = dec162.Register(new StubThrowDice { PlayerId = 23 });
                int fin162 = dec162.Register(new StubFinish());

                var rChain = ReplayEvaluator.EvaluateBytes("crane1045-162a-chain", ConcatFrames(MakeFrame(1003, runChain), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, cr1DmgB), MakeFrame(1040, re1Chain), MakeFrame(1040, re2Chain), MakeFrame(5022, roll1), MakeFrame(1026, act2), MakeFrame(5056, cast2), MakeFrame(1040, cr2Check), MakeFrame(5022, roll2), MakeFrame(1016, fin162)), dec162, cat162).MechanicAudit.Mechanics["crane1045"];
                var rFullBad = ReplayEvaluator.EvaluateBytes("crane1045-162b-bad", ConcatFrames(MakeFrame(1003, runFull), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, cr1DmgB), MakeFrame(1040, re1Full), MakeFrame(1040, re2FullShield), MakeFrame(5022, roll1), MakeFrame(1016, fin162)), dec162, cat162).MechanicAudit.Mechanics["crane1045"];
                var rFullOk = ReplayEvaluator.EvaluateBytes("crane1045-162b-ok", ConcatFrames(MakeFrame(1003, runFull), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, cr1ZeroB), MakeFrame(1040, re1Full), MakeFrame(1040, re2FullShield), MakeFrame(5022, roll1), MakeFrame(1016, fin162)), dec162, cat162).MechanicAudit.Mechanics["crane1045"];
                rChain.SubMatches.TryGetValue("tpAndDamage", out long tdChain);
                rFullBad.SubMatches.TryGetValue("tpAndDamage", out long tdFullBad);
                rFullOk.SubMatches.TryGetValue("tpAndDamage", out long tdFullOk);
                if (rChain.Mismatches != 0 || tdChain != 5 ||
                    rFullBad.Mismatches != 1 || tdFullBad != 1 || rFullBad.Samples.Count != 1 ||
                    !rFullBad.Samples[0].Contains("victim p=2", StringComparison.Ordinal) ||
                    !rFullBad.Samples[0].Contains("invulnerable/zero-dmg victim took damage", StringComparison.Ordinal) ||
                    rFullOk.Mismatches != 0 || tdFullOk != 2)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 162): two-reunion chain / second-reunion shield failed (chain={rChain.Mismatches}/{tdChain}, fullBad={rFullBad.Mismatches}/{tdFullBad}, fullOk={rFullOk.Mismatches}/{tdFullOk}).");
                    return 1;
                }
            }

            // Test 163 (R2-F3): Cap-only reduction clamps HP & cap together (rejects 11->9 at max 9, credits 9->7),
            // unknown prior/heal caps reject circular 5->6 clamp, and legacy schema cap-only increase preserves living HP.
            {
                var cat163 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":1,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":0,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":0,\"neighbors\":[0]}");
                var dec163 = new StubDecoder();
                var p1_10 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var p1_5unk = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 5, MaxHp = 0, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var p2_9 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 4, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var cr1 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 20, MaxHp = 20 } };
                var cr2 = new StubUnit { Id = 23, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20 } };
                int run10 = dec163.Register(new StubRunning { Room = new StubRoom { Id = 16301, StartTime = 1700016301, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1_10, p2_9 }, Monsters = new List<StubUnit> { cr1, cr2 } } });
                int runUnk = dec163.Register(new StubRunning { Room = new StubRoom { Id = 16302, StartTime = 1700016302, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1_5unk, p2_9 }, Monsters = new List<StubUnit> { cr1 } } });
                int act1 = dec163.Register(new StubActionStart { PlayerId = 22 });
                int cast1 = dec163.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int crBad11At9 = dec163.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 9, DamageType = 1 } } } });
                int crGood9At9 = dec163.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 9, DamageType = 1 } } } });
                int crCirc6At11 = dec163.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 6, CurrHp = 4, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crLeg11At13 = dec163.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubLegacyHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, MaxHp = 13 } } } });
                int re10to11 = dec163.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int capTo9 = dec163.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 70001 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, MaxHp = 9 } } } });
                int reCirc5to6 = dec163.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 5, CurrHp = 6, ChangeHp = 2, RealChangeHp = 2, MaxHp = 0, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int reLeg10to11 = dec163.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubLegacyHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, MaxHp = 11 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int capLegTo13 = dec163.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 70002 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubLegacyHp { PlayerId = 1, MaxHp = 13 } } } });
                int capLegTo15 = dec163.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 70003 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubLegacyHp { PlayerId = 1, MaxHp = 15 } } } });
                int roll1 = dec163.Register(new StubThrowDice { PlayerId = 22 });
                int act2 = dec163.Register(new StubActionStart { PlayerId = 23 });
                int cast2 = dec163.Register(new StubUseEffectCard { PlayerId = 23, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int cr2At9 = dec163.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 7, CurrHp = 5, ChangeHp = -2, RealChangeHp = -2, MaxHp = 9, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int cr2Leg15 = dec163.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubLegacyHp { PlayerId = 1, OriHp = 9, CurrHp = 7, ChangeHp = -2, MaxHp = 15 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubLegacyHp { PlayerId = 2, OriHp = 9, CurrHp = 7, ChangeHp = -2, MaxHp = 11 } } } });
                int roll2 = dec163.Register(new StubThrowDice { PlayerId = 23 });
                int fin163 = dec163.Register(new StubFinish());

                var rOverCap = ReplayEvaluator.EvaluateBytes("crane1045-163a-overcap", ConcatFrames(MakeFrame(1003, run10), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, crBad11At9), MakeFrame(1040, re10to11), MakeFrame(1040, capTo9), MakeFrame(5022, roll1), MakeFrame(1016, fin163)), dec163, cat163).MechanicAudit.Mechanics["crane1045"];
                var rClamped = ReplayEvaluator.EvaluateBytes("crane1045-163a-clamped", ConcatFrames(MakeFrame(1003, run10), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, crGood9At9), MakeFrame(1040, re10to11), MakeFrame(1040, capTo9), MakeFrame(5022, roll1), MakeFrame(1026, act2), MakeFrame(5056, cast2), MakeFrame(1040, cr2At9), MakeFrame(5022, roll2), MakeFrame(1016, fin163)), dec163, cat163).MechanicAudit.Mechanics["crane1045"];
                var rCircUnk = ReplayEvaluator.EvaluateBytes("crane1045-163b-circunk", ConcatFrames(MakeFrame(1003, runUnk), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, crCirc6At11), MakeFrame(1040, reCirc5to6), MakeFrame(5022, roll1), MakeFrame(1016, fin163)), dec163, cat163).MechanicAudit.Mechanics["crane1045"];
                var rLegacyCap = ReplayEvaluator.EvaluateBytes("crane1045-163c-legcap", ConcatFrames(MakeFrame(1003, run10), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, crLeg11At13), MakeFrame(1040, reLeg10to11), MakeFrame(1040, capLegTo13), MakeFrame(1040, capLegTo15), MakeFrame(5022, roll1), MakeFrame(1026, act2), MakeFrame(5056, cast2), MakeFrame(1040, cr2Leg15), MakeFrame(5022, roll2), MakeFrame(1016, fin163)), dec163, cat163).MechanicAudit.Mechanics["crane1045"];
                rOverCap.SubMatches.TryGetValue("tpAndDamage", out long tdOverCap);
                rClamped.SubMatches.TryGetValue("tpAndDamage", out long tdClamped);
                rCircUnk.SubMatches.TryGetValue("tpAndDamage", out long tdCircUnk);
                rLegacyCap.SubMatches.TryGetValue("tpAndDamage", out long tdLegCap);
                if (rOverCap.Mismatches != 1 || tdOverCap != 0 || !rOverCap.Samples[0].Contains("preHp contradiction victim=9 ori=11", StringComparison.Ordinal) ||
                    rClamped.Mismatches != 0 || tdClamped != 3 ||
                    rCircUnk.Mismatches != 1 || tdCircUnk != 0 || !rCircUnk.Samples[0].Contains("preHp contradiction victim=5 ori=6", StringComparison.Ordinal) ||
                    rLegacyCap.Mismatches != 0 || tdLegCap != 3)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 163): cap semantics / circular clamp / legacy cap-only failed (overCap={rOverCap.Mismatches}/{tdOverCap}, clamped={rClamped.Mismatches}/{tdClamped}, circUnk={rCircUnk.Mismatches}/{tdCircUnk}, legCap={rLegacyCap.Mismatches}/{tdLegCap}).");
                    return 1;
                }
            }

            // Test 164 (R2-F4): Nonlethal Crane receipt with omitted CurrHp=RealHp=0 (reducer computes 9 > 0)
            // MUST NOT open the 1115/1071 death exception (matching explicit CurrHp=9), while genuinely lethal 3-3=0 still passes.
            {
                var cat164 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":1,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":0,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":0,\"neighbors\":[0]}");
                var dec164 = new StubDecoder();
                var p1_10 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var p1_1v = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 1, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 }, [20008] = new StubBuffInfo { UniqueId = 20008, BuffId = 2000801 } } } };
                var p2_9 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 4, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var cr1 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 20, MaxHp = 20 } };
                int run10 = dec164.Register(new StubRunning { Room = new StubRoom { Id = 16401, StartTime = 1700016401, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1_10, p2_9 }, Monsters = new List<StubUnit> { cr1 } } });
                int run1v = dec164.Register(new StubRunning { Room = new StubRoom { Id = 16402, StartTime = 1700016402, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1_1v, p2_9 }, Monsters = new List<StubUnit> { cr1 } } });
                int act = dec164.Register(new StubActionStart { PlayerId = 22 });
                int cast = dec164.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int crNonLethalOmit = dec164.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 0, RealHp = 0, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crNonLethalExp = dec164.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, RealHp = 0, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crLethalOmit = dec164.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 3, CurrHp = 0, RealHp = 0, ChangeHp = -3, RealChangeHp = -3, MaxHp = 11, DamageType = 1 } } } });
                int dieP1 = dec164.Register(new StubDie { PlayerId = 1 });
                int re10 = dec164.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int re1v = dec164.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 1, CurrHp = 3, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [20008] = new StubBuffInfo { UniqueId = 20008, BuffId = 2000801 } } } } } });
                int roll = dec164.Register(new StubThrowDice { PlayerId = 22 });
                int fin164 = dec164.Register(new StubFinish());

                var rOmit = ReplayEvaluator.EvaluateBytes("crane1045-164-nonlethal-omit", ConcatFrames(MakeFrame(1003, run10), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crNonLethalOmit), MakeFrame(1115, dieP1), MakeFrame(1071, 0), MakeFrame(1040, re10), MakeFrame(5022, roll), MakeFrame(1016, fin164)), dec164, cat164).MechanicAudit.Mechanics["crane1045"];
                var rExp = ReplayEvaluator.EvaluateBytes("crane1045-164-nonlethal-exp", ConcatFrames(MakeFrame(1003, run10), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crNonLethalExp), MakeFrame(1115, dieP1), MakeFrame(1071, 0), MakeFrame(1040, re10), MakeFrame(5022, roll), MakeFrame(1016, fin164)), dec164, cat164).MechanicAudit.Mechanics["crane1045"];
                var rLethal = ReplayEvaluator.EvaluateBytes("crane1045-164-lethal-omit", ConcatFrames(MakeFrame(1003, run1v), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crLethalOmit), MakeFrame(1115, dieP1), MakeFrame(1071, 0), MakeFrame(1040, re1v), MakeFrame(5022, roll), MakeFrame(1016, fin164)), dec164, cat164).MechanicAudit.Mechanics["crane1045"];
                rOmit.SubMatches.TryGetValue("tpAndDamage", out long tdOmit);
                rExp.SubMatches.TryGetValue("tpAndDamage", out long tdExp);
                rLethal.SubMatches.TryGetValue("tpAndDamage", out long tdLethal);
                if (rOmit.Mismatches != 1 || tdOmit != 0 || !rOmit.Samples[0].Contains("preHp contradiction victim=10 ori=11", StringComparison.Ordinal) ||
                    rExp.Mismatches != 1 || tdExp != 0 || !rExp.Samples[0].Contains("preHp contradiction victim=10 ori=11", StringComparison.Ordinal) ||
                    rLethal.Mismatches != 0 || tdLethal != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 164): nonlethal 1115/1071 death-exception guard failed (omit={rOmit.Mismatches}/{tdOmit}, exp={rExp.Mismatches}/{tdExp}, lethal={rLethal.Mismatches}/{tdLethal}).");
                    return 1;
                }
            }

            // Test 165 (R2-F5 & R2-F10): Shield ordering & post-reunion HP work for full-HP B with omitted OriHp=0
            // (both with B's 11->11 heal and with B's buff-snapshot-only); 64-bit cause UID 4294967296 never narrows to 0.
            {
                var cat165 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":1,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":0,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":0,\"neighbors\":[0]}");
                var dec165 = new StubDecoder();
                // 165a: Two-victim cast where A proves reunion, full-HP B has OriHp=0 omitted, outer Op=2 deletes shield 71101.
                var pA = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var pB = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 4, Hp = 11, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 }, [71101] = new StubBuffInfo { UniqueId = 71101, BuffId = MonsterDiceModel.BuffIdSkillDamageInvuln_107 } } } };
                var cr1a = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20 } };
                var cr2a = new StubUnit { Id = 23, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 4, BackNodeId = -1, FrontNodeIds = new[] { 5 }, Hp = 20, MaxHp = 20 } };
                int run165a = dec165.Register(new StubRunning { Room = new StubRoom { Id = 16501, StartTime = 1700016501, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA, pB }, Monsters = new List<StubUnit> { cr1a, cr2a } } });
                int act1a = dec165.Register(new StubActionStart { PlayerId = 22 });
                int cast1a = dec165.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int cr1NoOriB = dec165.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 71101, BuffId = MonsterDiceModel.BuffIdSkillDamageInvuln_107 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 0, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int reWithHealB = dec165.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 11, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [71101] = new StubBuffInfo { UniqueId = 71101, BuffId = MonsterDiceModel.BuffIdSkillDamageInvuln_107 } } } } } });
                int reBuffOnlyB = dec165.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [71101] = new StubBuffInfo { UniqueId = 71101, BuffId = MonsterDiceModel.BuffIdSkillDamageInvuln_107 } } } } } });
                int roll1a = dec165.Register(new StubThrowDice { PlayerId = 22 });
                int act2a = dec165.Register(new StubActionStart { PlayerId = 23 });
                int cast2a = dec165.Register(new StubUseEffectCard { PlayerId = 23, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int cr2CheckB = dec165.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int roll2a = dec165.Register(new StubThrowDice { PlayerId = 23 });
                int fin165 = dec165.Register(new StubFinish());

                var rHealB = ReplayEvaluator.EvaluateBytes("crane1045-165a-healb", ConcatFrames(MakeFrame(1003, run165a), MakeFrame(1026, act1a), MakeFrame(5056, cast1a), MakeFrame(1040, cr1NoOriB), MakeFrame(1040, reWithHealB), MakeFrame(5022, roll1a), MakeFrame(1026, act2a), MakeFrame(5056, cast2a), MakeFrame(1040, cr2CheckB), MakeFrame(5022, roll2a), MakeFrame(1016, fin165)), dec165, cat165).MechanicAudit.Mechanics["crane1045"];
                var rBuffB = ReplayEvaluator.EvaluateBytes("crane1045-165a-buffb", ConcatFrames(MakeFrame(1003, run165a), MakeFrame(1026, act1a), MakeFrame(5056, cast1a), MakeFrame(1040, cr1NoOriB), MakeFrame(1040, reBuffOnlyB), MakeFrame(5022, roll1a), MakeFrame(1026, act2a), MakeFrame(5056, cast2a), MakeFrame(1040, cr2CheckB), MakeFrame(5022, roll2a), MakeFrame(1016, fin165)), dec165, cat165).MechanicAudit.Mechanics["crane1045"];
                rHealB.SubMatches.TryGetValue("tpAndDamage", out long tdHealB);
                rBuffB.SubMatches.TryGetValue("tpAndDamage", out long tdBuffB);

                // 165b: 64-bit cause UID 4294967296L clears armed Alana shield attention identically to 10471L.
                const long uid64 = 4294967296L;
                var p1_64 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [1] = new StubBuffInfo { UniqueId = uid64, BuffId = 10470101 }, [71101] = new StubBuffInfo { UniqueId = 71101, BuffId = MonsterDiceModel.BuffIdSkillDamageInvuln_107 } } } };
                var p1_32 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 }, [71101] = new StubBuffInfo { UniqueId = 71101, BuffId = MonsterDiceModel.BuffIdSkillDamageInvuln_107 } } } };
                var p2_165b = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 4, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var cr1b = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 20, MaxHp = 20 } };
                var gawu = new StubUnit { Id = 31, Hero = new StubHero { HeroId = 1071, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20, Buffs = new Dictionary<int, object>() } };
                int run165_64 = dec165.Register(new StubRunning { Room = new StubRoom { Id = 16502, StartTime = 1700016502, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1_64, p2_165b }, Monsters = new List<StubUnit> { cr1b, gawu } } });
                int run165_32 = dec165.Register(new StubRunning { Room = new StubRoom { Id = 16503, StartTime = 1700016503, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1_32, p2_165b }, Monsters = new List<StubUnit> { cr1b, gawu } } });
                int armAlana = dec165.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 1, Id = MonsterDiceModel.SkillIdCollectorBear_107301 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 73001, BuffId = MonsterDiceModel.BuffIdGawuAttention_10711103, Source = new StubBuffSource { Id = MonsterDiceModel.SkillIdCollectorBear_107301 } } } } } });
                int cr1bDmg2 = dec165.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int re64 = dec165.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = uid64 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int re32 = dec165.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int unattrOp0 = dec165.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 0, Id = 0 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int actG = dec165.Register(new StubActionStart { PlayerId = 31 });
                int rollG = dec165.Register(new StubThrowDice { PlayerId = 31 });

                // Place armAlana AFTER 1026/5056 so the Alana shield-attention latch is live when F_1047 Op=0 runs;
                // s0 proves the latch really fires on Cause.Id=0 (Gawu expects hitMarked and flags Mismatch when 0 dmg).
                var s64 = ReplayEvaluator.EvaluateBytes("crane1045-165b-uid64", ConcatFrames(MakeFrame(1003, run165_64), MakeFrame(1026, act1a), MakeFrame(5056, cast1a), MakeFrame(1040, armAlana), MakeFrame(1040, cr1bDmg2), MakeFrame(1040, re64), MakeFrame(5022, roll1a), MakeFrame(1026, actG), MakeFrame(5022, rollG), MakeFrame(1016, fin165)), dec165, cat165);
                var s32 = ReplayEvaluator.EvaluateBytes("crane1045-165b-uid32", ConcatFrames(MakeFrame(1003, run165_32), MakeFrame(1026, act1a), MakeFrame(5056, cast1a), MakeFrame(1040, armAlana), MakeFrame(1040, cr1bDmg2), MakeFrame(1040, re32), MakeFrame(5022, roll1a), MakeFrame(1026, actG), MakeFrame(5022, rollG), MakeFrame(1016, fin165)), dec165, cat165);
                var s0 = ReplayEvaluator.EvaluateBytes("crane1045-165b-uid0", ConcatFrames(MakeFrame(1003, run165_32), MakeFrame(1026, act1a), MakeFrame(1040, armAlana), MakeFrame(1040, unattrOp0), MakeFrame(1026, actG), MakeFrame(5022, rollG), MakeFrame(1016, fin165)), dec165, cat165);
                var c64 = s64.MechanicAudit.Mechanics["crane1045"];
                var c32 = s32.MechanicAudit.Mechanics["crane1045"];
                var g64 = s64.DirectDamageAudit.Skills["gawu1071"];
                var g32 = s32.DirectDamageAudit.Skills["gawu1071"];
                var g0 = s0.DirectDamageAudit.Skills["gawu1071"];
                c64.SubMatches.TryGetValue("tpAndDamage", out long td64);
                c32.SubMatches.TryGetValue("tpAndDamage", out long td32);
                g64.SubMatches.TryGetValue("negUnmarkedOrRange", out long neg64);
                g32.SubMatches.TryGetValue("negUnmarkedOrRange", out long neg32);
                if (rHealB.Mismatches != 0 || tdHealB != 4 || rBuffB.Mismatches != 0 || tdBuffB != 4 ||
                    c64.Mismatches != 0 || td64 != 1 || g64.Mismatches != 0 || neg64 != 1 ||
                    c32.Mismatches != 0 || td32 != 1 || g32.Mismatches != 0 || neg32 != 1 ||
                    g0.Mismatches != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 165): omitted-OriHp shield ordering / 64-bit cause UID failed (healB={rHealB.Mismatches}/{tdHealB}, buffB={rBuffB.Mismatches}/{tdBuffB}, c64={c64.Mismatches}/{td64}, g64={g64.Mismatches}/{neg64}, c32={c32.Mismatches}/{td32}, g32={g32.Mismatches}/{neg32}, g0={g0.Mismatches}).");
                    return 1;
                }
            }

            // Test 166 (R2-F6 & R2-F8): Uncorroborated incomplete-inventory partner stays Unresolved (corroboration
            // upgrades to Match); adjacent split-frame Crane Place + Hp splices cleanly and expires across non-Crane frames.
            {
                var cat166 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":1,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":0,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":0,\"neighbors\":[0]}");
                var dec166 = new StubDecoder();
                var p1Comp = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var p1Inc = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Buffs = null } };
                var p2Inc = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 4, Hp = 9, MaxHp = 11, Buffs = null } };
                var p2Comp = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 4, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var cr1 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 20, MaxHp = 20 } };
                var cr2 = new StubUnit { Id = 23, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20 } };
                int runP2Inc = dec166.Register(new StubRunning { Room = new StubRoom { Id = 16601, StartTime = 1700016601, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1Comp, p2Inc }, Monsters = new List<StubUnit> { cr1 } } });
                int runP1Inc = dec166.Register(new StubRunning { Room = new StubRoom { Id = 16602, StartTime = 1700016602, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1Inc, p2Comp }, Monsters = new List<StubUnit> { cr1 } } });
                int runSplit = dec166.Register(new StubRunning { Room = new StubRoom { Id = 16603, StartTime = 1700016603, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1Comp, p2Comp }, Monsters = new List<StubUnit> { cr1, cr2 } } });
                int giveP1Mark = dec166.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 1047 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } } });
                int act1 = dec166.Register(new StubActionStart { PlayerId = 22 });
                int cast1 = dec166.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int cr1Full = dec166.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int cr1Place = dec166.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } } } });
                int cr1Hp = dec166.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int foreign1040 = dec166.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 9999 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 3, Buff = new StubBuffInfo { UniqueId = 99901, BuffId = 5001001 } } } } });
                int reOwnerOnly = dec166.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int reOp2Only = dec166.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } } });
                int reCorrobOp2 = dec166.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } } });
                int reCorrobHeal = dec166.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } } } });
                int roll1 = dec166.Register(new StubThrowDice { PlayerId = 22 });
                int act2 = dec166.Register(new StubActionStart { PlayerId = 23 });
                int cast2 = dec166.Register(new StubUseEffectCard { PlayerId = 23, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int cr2Check = dec166.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int roll2 = dec166.Register(new StubThrowDice { PlayerId = 23 });
                int fin166 = dec166.Register(new StubFinish());

                var rUncorr = ReplayEvaluator.EvaluateBytes("crane1045-166a-uncorr", ConcatFrames(MakeFrame(1003, runP2Inc), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, cr1Full), MakeFrame(1040, reOwnerOnly), MakeFrame(5022, roll1), MakeFrame(1016, fin166)), dec166, cat166).MechanicAudit.Mechanics["crane1045"];
                var rCorrOp2 = ReplayEvaluator.EvaluateBytes("crane1045-166a-corrop2", ConcatFrames(MakeFrame(1003, runP2Inc), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, cr1Full), MakeFrame(1040, reCorrobOp2), MakeFrame(5022, roll1), MakeFrame(1016, fin166)), dec166, cat166).MechanicAudit.Mechanics["crane1045"];
                var rCorrHeal = ReplayEvaluator.EvaluateBytes("crane1045-166a-corrheal", ConcatFrames(MakeFrame(1003, runP2Inc), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, cr1Full), MakeFrame(1040, reCorrobHeal), MakeFrame(5022, roll1), MakeFrame(1016, fin166)), dec166, cat166).MechanicAudit.Mechanics["crane1045"];
                var rVicInc = ReplayEvaluator.EvaluateBytes("crane1045-166a-vicinc", ConcatFrames(MakeFrame(1003, runP1Inc), MakeFrame(1040, giveP1Mark), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, cr1Full), MakeFrame(1040, reOp2Only), MakeFrame(5022, roll1), MakeFrame(1016, fin166)), dec166, cat166).MechanicAudit.Mechanics["crane1045"];
                var rSplitOk = ReplayEvaluator.EvaluateBytes("crane1045-166b-splitok", ConcatFrames(MakeFrame(1003, runSplit), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, cr1Place), MakeFrame(1040, cr1Hp), MakeFrame(1040, reOwnerOnly), MakeFrame(5022, roll1), MakeFrame(1026, act2), MakeFrame(5056, cast2), MakeFrame(1040, cr2Check), MakeFrame(5022, roll2), MakeFrame(1016, fin166)), dec166, cat166).MechanicAudit.Mechanics["crane1045"];
                var rSplitBreak = ReplayEvaluator.EvaluateBytes("crane1045-166b-splitbrk", ConcatFrames(MakeFrame(1003, runSplit), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, cr1Place), MakeFrame(1040, foreign1040), MakeFrame(1040, cr1Hp), MakeFrame(1040, reOwnerOnly), MakeFrame(5022, roll1), MakeFrame(1016, fin166)), dec166, cat166).MechanicAudit.Mechanics["crane1045"];
                rUncorr.SubMatches.TryGetValue("tpAndDamage", out long tdUncorr);
                rCorrOp2.SubMatches.TryGetValue("tpAndDamage", out long tdCorrOp2);
                rCorrHeal.SubMatches.TryGetValue("tpAndDamage", out long tdCorrHeal);
                rVicInc.SubMatches.TryGetValue("tpAndDamage", out long tdVicInc);
                rSplitOk.SubMatches.TryGetValue("tpAndDamage", out long tdSplitOk);
                rSplitBreak.SubMatches.TryGetValue("tpAndDamage", out long tdSplitBrk);
                if (rUncorr.Mismatches != 0 || rUncorr.Unresolved != 1 || tdUncorr != 0 ||
                    rCorrOp2.Mismatches != 0 || rCorrOp2.Unresolved != 0 || tdCorrOp2 != 1 ||
                    rCorrHeal.Mismatches != 0 || rCorrHeal.Unresolved != 0 || tdCorrHeal != 1 ||
                    rVicInc.Mismatches != 0 || rVicInc.Unresolved != 1 || tdVicInc != 0 ||
                    rSplitOk.Mismatches != 0 || tdSplitOk != 3 ||
                    rSplitBreak.Mismatches != 1 || tdSplitBrk != 0 || !rSplitBreak.Samples[0].Contains("preHp contradiction victim=10 ori=11", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 166): partner corroboration / split-frame Crane failed (uncorr={rUncorr.Mismatches}/{rUncorr.Unresolved}/{tdUncorr}, op2={rCorrOp2.Mismatches}/{tdCorrOp2}, heal={rCorrHeal.Mismatches}/{tdCorrHeal}, vicInc={rVicInc.Mismatches}/{rVicInc.Unresolved}/{tdVicInc}, splitOk={rSplitOk.Mismatches}/{tdSplitOk}, splitBrk={rSplitBreak.Mismatches}/{tdSplitBrk}).");
                    return 1;
                }
            }

            // Test 167 (R2-F7): Partner306 resolves nested Place.PlayerId (with outer PlayerId=0) identically in Pass 3
            // and ApplyAttr across the 4-tile threshold + downstream Crane 2, and stops reducing damage if 306 dies first.
            {
                var cat167 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":0,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":1,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":1,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":0,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":0,\"neighbors\":[6]}," +
                    "{\"id\":6,\"land_type\":0,\"neighbors\":[7]}," +
                    "{\"id\":7,\"land_type\":1,\"neighbors\":[8]}," +
                    "{\"id\":8,\"land_type\":0,\"neighbors\":[9]}," +
                    "{\"id\":9,\"land_type\":0,\"neighbors\":[0]}");
                var dec167 = new StubDecoder();
                var p306Far = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = MonsterDiceModel.HeroIdPartner306, NodeId = 1, BeBornNodeId = 7, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object>() } };
                var p306Die = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = MonsterDiceModel.HeroIdPartner306, NodeId = 1, BeBornNodeId = 1, Hp = 2, MaxHp = 11, Buffs = new Dictionary<int, object>() } };
                var pVic = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 3, BeBornNodeId = 2, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [3061] = new StubBuffInfo { UniqueId = 3061, BuffId = MonsterDiceModel.BuffIdPartner306Reduce_3061301 } } } };
                var cr1 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 20, MaxHp = 20 } };
                var cr2 = new StubUnit { Id = 23, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20 } };
                int runNested = dec167.Register(new StubRunning { Room = new StubRoom { Id = 16701, StartTime = 1700016701, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p306Far, pVic }, Monsters = new List<StubUnit> { cr1, cr2 } } });
                int runDie306 = dec167.Register(new StubRunning { Room = new StubRoom { Id = 16702, StartTime = 1700016702, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p306Die, pVic }, Monsters = new List<StubUnit> { cr1 } } });
                int act1 = dec167.Register(new StubActionStart { PlayerId = 22 });
                int cast1 = dec167.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int cr1NestedOk = dec167.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 0, Place = new StubPlace { PlayerId = 1, Place = new StubPlaceInner { NodeId = 7 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int cr1NestedBad1 = dec167.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 0, Place = new StubPlace { PlayerId = 1, Place = new StubPlaceInner { NodeId = 7 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 9, ChangeHp = -1, RealChangeHp = -1, MaxHp = 11, DamageType = 1 } } } });
                int cr1Die306Ok = dec167.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 2, CurrHp = 0, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int cr1Die306Bad1 = dec167.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 2, CurrHp = 0, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 9, ChangeHp = -1, RealChangeHp = -1, MaxHp = 11, DamageType = 1 } } } });
                int roll1 = dec167.Register(new StubThrowDice { PlayerId = 22 });
                int act2 = dec167.Register(new StubActionStart { PlayerId = 23 });
                int cast2 = dec167.Register(new StubUseEffectCard { PlayerId = 23, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int cr2OnlyVic = dec167.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 2 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int roll2 = dec167.Register(new StubThrowDice { PlayerId = 23 });
                int fin167 = dec167.Register(new StubFinish());

                var rNestedOk = ReplayEvaluator.EvaluateBytes("crane1045-167a-nestedok", ConcatFrames(MakeFrame(1003, runNested), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, cr1NestedOk), MakeFrame(5022, roll1), MakeFrame(1026, act2), MakeFrame(5056, cast2), MakeFrame(1040, cr2OnlyVic), MakeFrame(5022, roll2), MakeFrame(1016, fin167)), dec167, cat167).MechanicAudit.Mechanics["crane1045"];
                var rNestedBad = ReplayEvaluator.EvaluateBytes("crane1045-167a-nestedbad", ConcatFrames(MakeFrame(1003, runNested), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, cr1NestedBad1), MakeFrame(5022, roll1), MakeFrame(1016, fin167)), dec167, cat167).MechanicAudit.Mechanics["crane1045"];
                var rDieOk = ReplayEvaluator.EvaluateBytes("crane1045-167b-dieok", ConcatFrames(MakeFrame(1003, runDie306), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, cr1Die306Ok), MakeFrame(5022, roll1), MakeFrame(1016, fin167)), dec167, cat167).MechanicAudit.Mechanics["crane1045"];
                var rDieBad = ReplayEvaluator.EvaluateBytes("crane1045-167b-diebad", ConcatFrames(MakeFrame(1003, runDie306), MakeFrame(1026, act1), MakeFrame(5056, cast1), MakeFrame(1040, cr1Die306Bad1), MakeFrame(5022, roll1), MakeFrame(1016, fin167)), dec167, cat167).MechanicAudit.Mechanics["crane1045"];
                rNestedOk.SubMatches.TryGetValue("tpAndDamage", out long tdNok);
                rNestedBad.SubMatches.TryGetValue("tpAndDamage", out long tdNbad);
                rDieOk.SubMatches.TryGetValue("tpAndDamage", out long tdDok);
                rDieBad.SubMatches.TryGetValue("tpAndDamage", out long tdDbad);
                if (rNestedOk.Mismatches != 0 || tdNok != 3 ||
                    rNestedBad.Mismatches != 1 || tdNbad != 1 || !rNestedBad.Samples[0].Contains("victim p=2", StringComparison.Ordinal) || !rNestedBad.Samples[0].Contains("expectedDmg=2", StringComparison.Ordinal) ||
                    rDieOk.Mismatches != 0 || tdDok != 2 ||
                    rDieBad.Mismatches != 1 || tdDbad != 1 || !rDieBad.Samples[0].Contains("victim p=2", StringComparison.Ordinal) || !rDieBad.Samples[0].Contains("expectedDmg=2", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 167): Partner306 nested Place / mid-cast death failed (nestedOk={rNestedOk.Mismatches}/{tdNok}, nestedBad={rNestedBad.Mismatches}/{tdNbad}, dieOk={rDieOk.Mismatches}/{tdDok}, dieBad={rDieBad.Mismatches}/{tdDbad}).");
                    return 1;
                }
            }

            // Test 168 (R3-F1, R3-F3, R3-F8): Cross-frame duplicate 1047 heal blocks credit & isolates Halberd;
            // later authoritative RealHp=CurrHp=9 clears HasAmbiguousHp; Azusa unknown-hand plausible 9->6 stays
            // Unresolved while Loudmouth still flags an independent P3 damage mismatch.
            {
                var cat168 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":1,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":0,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":1,\"neighbors\":[0]}");
                var dec168 = new StubDecoder();
                var p1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Cards = null, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var p2 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 4, Hp = 8, MaxHp = 11, Cards = new List<int> { 1, 2, 3, 4 }, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var p3 = new StubUnit { Id = 3, Slot = 2, Hero = new StubHero { HeroId = 102, NodeId = 5, BeBornNodeId = 5, Hp = 10, MaxHp = 11, Cards = new List<int> { 1, 2, 3, 4 }, Buffs = new Dictionary<int, object>() } };
                var cr1 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 20, MaxHp = 20 } };
                var halb = new StubUnit { Id = 30, Hero = new StubHero { HeroId = 1010, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20, SkillCds = new Dictionary<int, int> { [101001] = 0 } } };
                var azusa = new StubUnit { Id = 31, Hero = new StubHero { HeroId = 1026, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20, SkillCds = new Dictionary<int, int> { [102601] = 0 } } };
                var loud = new StubUnit { Id = 32, Hero = new StubHero { HeroId = 1031, MonsterType = 11, NodeId = 5, BackNodeId = -1, FrontNodeIds = new[] { 0 }, Hp = 20, MaxHp = 20, SkillCds = new Dictionary<int, int> { [103101] = 0 } } };
                int run168 = dec168.Register(new StubRunning { Room = new StubRoom { Id = 16801, StartTime = 1700016801, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1, p2, p3 }, Monsters = new List<StubUnit> { cr1, halb, azusa, loud } } });
                int actCr = dec168.Register(new StubActionStart { PlayerId = 22 });
                int castCr = dec168.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } });
                int crAttr = dec168.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int cleanRe = dec168.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int repeatReFrame = dec168.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } } } });
                int sameFrameDup = dec168.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int authHp9 = dec168.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 0, Id = 0 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 9, RealHp = 9, ChangeHp = 0, RealChangeHp = 0, MaxHp = 11 } } } });
                int rollCr = dec168.Register(new StubThrowDice { PlayerId = 22 });
                int actH = dec168.Register(new StubActionStart { PlayerId = 30 }), castH = dec168.Register(new StubUseEffectCard { PlayerId = 30, UseSkill = true, SkillId = 101001, SkillCds = new Dictionary<int, int> { [101001] = 2 } }), rollH = dec168.Register(new StubThrowDice { PlayerId = 30 });
                int hitHP1 = dec168.Register(new StubAttr { PlayerId = 30, Cause = new StubCause { S = 1, Id = 101001 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int hitHP3 = dec168.Register(new StubAttr { PlayerId = 30, Cause = new StubCause { S = 1, Id = 101001 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int actA = dec168.Register(new StubActionStart { PlayerId = 31 }), castA = dec168.Register(new StubUseEffectCard { PlayerId = 31, UseSkill = true, SkillId = 102601, SkillCds = new Dictionary<int, int> { [102601] = 2 } }), rollA = dec168.Register(new StubThrowDice { PlayerId = 31 });
                int hitAzP1 = dec168.Register(new StubAttr { PlayerId = 31, Cause = new StubCause { S = 1, Id = 102601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 6, ChangeHp = -3, RealChangeHp = -3, MaxHp = 11, DamageType = 1 } } } });
                int actL = dec168.Register(new StubActionStart { PlayerId = 32 }), castL = dec168.Register(new StubUseEffectCard { PlayerId = 32, UseSkill = true, SkillId = 103101, SkillCds = new Dictionary<int, int> { [103101] = 2 } }), rollL = dec168.Register(new StubThrowDice { PlayerId = 32 });
                int loudBadP3 = dec168.Register(new StubAttr { PlayerId = 32, Cause = new StubCause { S = 1, Id = 103101 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 2, ChangeHp = -8, RealChangeHp = -8, MaxHp = 11, DamageType = 1 } } } });
                int loudOkAll = dec168.Register(new StubAttr { PlayerId = 32, Cause = new StubCause { S = 1, Id = 103101 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int fin168 = dec168.Register(new StubFinish());

                var sCrossP1 = ReplayEvaluator.EvaluateBytes("crane1045-168a-cross-p1", ConcatFrames(MakeFrame(1003, run168), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, cleanRe), MakeFrame(1040, repeatReFrame), MakeFrame(5022, rollCr), MakeFrame(1026, actH), MakeFrame(5056, castH), MakeFrame(1040, hitHP1), MakeFrame(5022, rollH), MakeFrame(1016, fin168)), dec168, cat168);
                var sCrossP3 = ReplayEvaluator.EvaluateBytes("crane1045-168a-cross-p3", ConcatFrames(MakeFrame(1003, run168), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, cleanRe), MakeFrame(1040, repeatReFrame), MakeFrame(5022, rollCr), MakeFrame(1026, actH), MakeFrame(5056, castH), MakeFrame(1040, hitHP3), MakeFrame(5022, rollH), MakeFrame(1016, fin168)), dec168, cat168);
                var sAuthP3 = ReplayEvaluator.EvaluateBytes("crane1045-168b-auth-p3", ConcatFrames(MakeFrame(1003, run168), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameFrameDup), MakeFrame(5022, rollCr), MakeFrame(1040, authHp9), MakeFrame(1026, actH), MakeFrame(5056, castH), MakeFrame(1040, hitHP3), MakeFrame(5022, rollH), MakeFrame(1016, fin168)), dec168, cat168);
                var sAzusa = ReplayEvaluator.EvaluateBytes("crane1045-168c-azusa", ConcatFrames(MakeFrame(1003, run168), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameFrameDup), MakeFrame(5022, rollCr), MakeFrame(1026, actA), MakeFrame(5056, castA), MakeFrame(1040, hitAzP1), MakeFrame(5022, rollA), MakeFrame(1016, fin168)), dec168, cat168);
                var sLoudBad = ReplayEvaluator.EvaluateBytes("crane1045-168c-loudbad", ConcatFrames(MakeFrame(1003, run168), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameFrameDup), MakeFrame(5022, rollCr), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, loudBadP3), MakeFrame(5022, rollL), MakeFrame(1016, fin168)), dec168, cat168);
                var sLoudOk = ReplayEvaluator.EvaluateBytes("crane1045-168c-loudok", ConcatFrames(MakeFrame(1003, run168), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameFrameDup), MakeFrame(5022, rollCr), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, loudOkAll), MakeFrame(5022, rollL), MakeFrame(1016, fin168)), dec168, cat168);

                var cCross = sCrossP1.MechanicAudit.Mechanics["crane1045"];
                cCross.SubMatches.TryGetValue("tpAndDamage", out long tdCross);
                var hCrossP1 = sCrossP1.DirectDamageAudit.Skills["halberd1010"];
                var hCrossP3 = sCrossP3.DirectDamageAudit.Skills["halberd1010"];
                var hAuthP3 = sAuthP3.DirectDamageAudit.Skills["halberd1010"];
                hAuthP3.SubMatches.TryGetValue("hitMatch", out long hmAuthP3);
                var ddAz = sAzusa.DirectDamageAudit.Skills["azusa1026"];
                var ddLoudBad = sLoudBad.DirectDamageAudit.Skills["loudmouth1031"];
                var ddLoudOk = sLoudOk.DirectDamageAudit.Skills["loudmouth1031"];
                if (cCross.Mismatches != 0 || cCross.Unresolved != 1 || tdCross != 0 || hCrossP1.Unresolved != 1 || hCrossP1.Mismatches != 0 || hCrossP3.Unresolved != 1 || hCrossP3.Mismatches != 0 ||
                    hAuthP3.Mismatches != 0 || hmAuthP3 != 1 ||
                    ddAz.Mismatches != 0 || ddAz.Unresolved != 1 ||
                    ddLoudBad.Mismatches != 1 || !ddLoudBad.Samples[0].Contains("victim=3", StringComparison.Ordinal) ||
                    ddLoudOk.Mismatches != 0 || ddLoudOk.Unresolved != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 168): cross-frame dup / auth HP clear / Gate5 per-victim failed (cross={cCross.Mismatches}/{tdCross}/{hCrossP1.Unresolved}/{hCrossP3.Unresolved}, auth={hAuthP3.Mismatches}/{hmAuthP3}, az={ddAz.Mismatches}/{ddAz.Unresolved}, loudBad={ddLoudBad.Mismatches}, loudOk={ddLoudOk.Mismatches}/{ddLoudOk.Unresolved}).");
                    return 1;
                }
            }

            // Test 169 (R3-F2, R3-F4, R3-F9): Second confirmed reunion invalidates stale first-reunion BestMatch;
            // omitted-OriHp death check rejects nonlethal 1->3->5 -3 across 1115/1071 and admits split-frame 2/2 -2;
            // zero-length 1071/1055 expire split casts identically to nonempty packets while 1109 preserves at both lengths.
            {
                var cat169 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":0,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":1,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":1,\"neighbors\":[0]}");
                var dec169 = new StubDecoder();
                var pA9 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 2, BeBornNodeId = 1, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var pA10 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 2, BeBornNodeId = 1, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var pB8 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 4, Hp = 8, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var pB1v = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 4, Hp = 1, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 }, [20008] = new StubBuffInfo { UniqueId = 20008, BuffId = 2000801 } } } };
                var pB2 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 4, Hp = 2, MaxHp = 2, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var pC9 = new StubUnit { Id = 3, Slot = 2, Hero = new StubHero { HeroId = 102, NodeId = 4, BeBornNodeId = 5, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10473] = new StubBuffInfo { UniqueId = 10473, BuffId = 10470101 } } } };
                var crBoth = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20 } };
                var crOne = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 3 }, Hp = 20, MaxHp = 20 } };
                int runF2 = dec169.Register(new StubRunning { Room = new StubRoom { Id = 16901, StartTime = 1700016901, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA9, pB8, pC9 }, Monsters = new List<StubUnit> { crBoth } } });
                int runF4a = dec169.Register(new StubRunning { Room = new StubRoom { Id = 16902, StartTime = 1700016902, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA9, pB1v, pC9 }, Monsters = new List<StubUnit> { crBoth } } });
                int runF4b = dec169.Register(new StubRunning { Room = new StubRoom { Id = 16903, StartTime = 1700016903, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA10, pB2 }, Monsters = new List<StubUnit> { crBoth } } });
                int runF9 = dec169.Register(new StubRunning { Room = new StubRoom { Id = 16904, StartTime = 1700016904, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA10, pB8 }, Monsters = new List<StubUnit> { crOne } } });
                int act = dec169.Register(new StubActionStart { PlayerId = 22 }), cast = dec169.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } }), roll = dec169.Register(new StubThrowDice { PlayerId = 22 }), fin169 = dec169.Register(new StubFinish());
                int dieB = dec169.Register(new StubDie { PlayerId = 2 });
                int crF2BadB10 = dec169.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int re1F2 = dec169.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 10, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 10474, BuffId = 10470101 } } } } });
                int re2F2 = dec169.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 10474 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 3, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int crF4aZero = dec169.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 0, CurrHp = 0, RealHp = 0, ChangeHp = -3, RealChangeHp = -3, MaxHp = 11, DamageType = 1 } } } });
                int re1F4a = dec169.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 1, CurrHp = 3, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [20008] = new StubBuffInfo { UniqueId = 20008, BuffId = 2000801 } } } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 10474, BuffId = 10470101 } } } } });
                int re2F4a = dec169.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 10474 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 3, CurrHp = 5, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [20008] = new StubBuffInfo { UniqueId = 20008, BuffId = 2000801 } } } } } });
                int crF4bPartA = dec169.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crF4bPartB = dec169.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 0, CurrHp = 0, RealHp = 0, ChangeHp = -2, RealChangeHp = -2, MaxHp = 2, DamageType = 1 } } } });
                int reF4b = dec169.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 2, CurrHp = 2, ChangeHp = 2, RealChangeHp = 2, MaxHp = 2, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int crF9Place = dec169.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } } } });
                int crF9Hp = dec169.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int reF9 = dec169.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });

                var rF2 = ReplayEvaluator.EvaluateBytes("crane1045-169a-stale", ConcatFrames(MakeFrame(1003, runF2), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crF2BadB10), MakeFrame(1040, re1F2), MakeFrame(1040, re2F2), MakeFrame(5022, roll), MakeFrame(1016, fin169)), dec169, cat169).MechanicAudit.Mechanics["crane1045"];
                var rF4a = ReplayEvaluator.EvaluateBytes("crane1045-169b-survive", ConcatFrames(MakeFrame(1003, runF4a), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crF4aZero), MakeFrame(1115, dieB), MakeFrame(1071, 0), MakeFrame(1040, re1F4a), MakeFrame(1040, re2F4a), MakeFrame(5022, roll), MakeFrame(1016, fin169)), dec169, cat169).MechanicAudit.Mechanics["crane1045"];
                var rF4b = ReplayEvaluator.EvaluateBytes("crane1045-169b-splitdie", ConcatFrames(MakeFrame(1003, runF4b), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crF4bPartA), MakeFrame(1040, crF4bPartB), MakeFrame(1115, dieB), MakeFrame(1071, 0), MakeFrame(1040, reF4b), MakeFrame(5022, roll), MakeFrame(1016, fin169)), dec169, cat169).MechanicAudit.Mechanics["crane1045"];
                var rF9e1071 = ReplayEvaluator.EvaluateBytes("crane1045-169c-e1071", ConcatFrames(MakeFrame(1003, runF9), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crF9Place), MakeEmptyFrame(1071), MakeFrame(1040, crF9Hp), MakeFrame(1040, reF9), MakeFrame(5022, roll), MakeFrame(1016, fin169)), dec169, cat169).MechanicAudit.Mechanics["crane1045"];
                var rF9e1055 = ReplayEvaluator.EvaluateBytes("crane1045-169c-e1055", ConcatFrames(MakeFrame(1003, runF9), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crF9Place), MakeEmptyFrame(1055), MakeFrame(1040, crF9Hp), MakeFrame(1040, reF9), MakeFrame(5022, roll), MakeFrame(1016, fin169)), dec169, cat169).MechanicAudit.Mechanics["crane1045"];
                var rF9e1109 = ReplayEvaluator.EvaluateBytes("crane1045-169c-e1109", ConcatFrames(MakeFrame(1003, runF9), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crF9Place), MakeEmptyFrame(1109), MakeFrame(1040, crF9Hp), MakeFrame(1040, reF9), MakeFrame(5022, roll), MakeFrame(1016, fin169)), dec169, cat169).MechanicAudit.Mechanics["crane1045"];
                rF2.SubMatches.TryGetValue("tpAndDamage", out long tdF2);
                rF4a.SubMatches.TryGetValue("tpAndDamage", out long tdF4a);
                rF4b.SubMatches.TryGetValue("tpAndDamage", out long tdF4b);
                rF9e1071.SubMatches.TryGetValue("tpAndDamage", out long tdE71);
                rF9e1055.SubMatches.TryGetValue("tpAndDamage", out long tdE55);
                rF9e1109.SubMatches.TryGetValue("tpAndDamage", out long tdE09);
                if (rF2.Mismatches != 1 || tdF2 != 1 || !rF2.Samples[0].Contains("victim p=2", StringComparison.Ordinal) ||
                    rF4a.Mismatches != 1 || tdF4a != 0 ||
                    rF4b.Mismatches != 0 || tdF4b != 2 ||
                    rF9e1071.Mismatches != 1 || tdE71 != 0 ||
                    rF9e1055.Mismatches != 1 || tdE55 != 0 ||
                    rF9e1109.Mismatches != 0 || tdE09 != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 169): stale BestMatch / omitted-OriHp deaths / zero-length split expiry failed (f2={rF2.Mismatches}/{tdF2}, f4a={rF4a.Mismatches}/{tdF4a}, f4b={rF4b.Mismatches}/{tdF4b}, e71={rF9e1071.Mismatches}/{tdE71}, e55={rF9e1055.Mismatches}/{tdE55}, e09={rF9e1109.Mismatches}/{tdE09}).");
                    return 1;
                }
            }

            // Test 170 (R3-F5, R3-F6, R3-F7): Unmarked P3 on reunion tile is excluded from HP splice; partner heal
            // corroboration enforces tracked HP & cap; un-evidenced later cap-only 22 does not activate Whetstone;
            // same-reunion 10->11 heal + cap-only 9 is not misclassified as duplicate heal.
            {
                var cat170 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":0,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":1,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":1,\"neighbors\":[0]}");
                var dec170 = new StubDecoder();
                var pA10 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 2, BeBornNodeId = 1, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var pAWhet = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 2, BeBornNodeId = 1, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 }, [50082] = new StubBuffInfo { UniqueId = 50082, BuffId = MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082 } } } };
                var pB9 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 4, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var pBInc = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 4, Hp = 9, MaxHp = 11, Buffs = null } };
                var pCUnmarked = new StubUnit { Id = 3, Slot = 2, Hero = new StubHero { HeroId = 102, NodeId = 1, BeBornNodeId = 5, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object>() } };
                var cr3 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20 } };
                var cr1 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 3 }, Hp = 20, MaxHp = 20 } };
                int runUnm = dec170.Register(new StubRunning { Room = new StubRoom { Id = 17001, StartTime = 1700017001, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA10, pB9, pCUnmarked }, Monsters = new List<StubUnit> { cr3 } } });
                int runInc = dec170.Register(new StubRunning { Room = new StubRoom { Id = 17002, StartTime = 1700017002, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA10, pBInc }, Monsters = new List<StubUnit> { cr1 } } });
                int runWhet = dec170.Register(new StubRunning { Room = new StubRoom { Id = 17003, StartTime = 1700017003, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pAWhet, pB9 }, Monsters = new List<StubUnit> { cr1 } } });
                int runSame = dec170.Register(new StubRunning { Room = new StubRoom { Id = 17004, StartTime = 1700017004, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA10, pB9 }, Monsters = new List<StubUnit> { cr1 } } });
                int act = dec170.Register(new StubActionStart { PlayerId = 22 }), cast = dec170.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } }), roll = dec170.Register(new StubThrowDice { PlayerId = 22 }), fin170 = dec170.Register(new StubFinish());
                int crAll3 = dec170.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 3, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 5 } } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int reWithFakeP3 = dec170.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } } } });
                int crOne11 = dec170.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int reBadPartCap = dec170.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 10, ChangeHp = 2, RealChangeHp = 2, MaxHp = 0, DamageType = 8 } } } });
                int reBadPartOri = dec170.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 7, CurrHp = 9, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } } } });
                int crWhet2 = dec170.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 0, DamageType = 1 } } } });
                int crWhet1 = dec170.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 10, ChangeHp = -1, RealChangeHp = -1, MaxHp = 0, DamageType = 1 } } } });
                int reWhet = dec170.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [50082] = new StubBuffInfo { UniqueId = 50082, BuffId = MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082 } } } } } });
                int capTo22 = dec170.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 70022 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, MaxHp = 22 } } } });
                int crSame9 = dec170.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 9, DamageType = 1 } } } });
                int crSame11 = dec170.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 9, DamageType = 1 } } } });
                int reSameCap9 = dec170.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, MaxHp = 9 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });

                var rUnm = ReplayEvaluator.EvaluateBytes("crane1045-170a-unmarked", ConcatFrames(MakeFrame(1003, runUnm), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crAll3), MakeFrame(1040, reWithFakeP3), MakeFrame(5022, roll), MakeFrame(1016, fin170)), dec170, cat170).MechanicAudit.Mechanics["crane1045"];
                var rBadCap = ReplayEvaluator.EvaluateBytes("crane1045-170a-badcap", ConcatFrames(MakeFrame(1003, runInc), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crOne11), MakeFrame(1040, reBadPartCap), MakeFrame(5022, roll), MakeFrame(1016, fin170)), dec170, cat170).MechanicAudit.Mechanics["crane1045"];
                var rBadOri = ReplayEvaluator.EvaluateBytes("crane1045-170a-badori", ConcatFrames(MakeFrame(1003, runInc), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crOne11), MakeFrame(1040, reBadPartOri), MakeFrame(5022, roll), MakeFrame(1016, fin170)), dec170, cat170).MechanicAudit.Mechanics["crane1045"];
                var rWhet2 = ReplayEvaluator.EvaluateBytes("crane1045-170b-whet2", ConcatFrames(MakeFrame(1003, runWhet), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crWhet2), MakeFrame(1040, reWhet), MakeFrame(1040, capTo22), MakeFrame(5022, roll), MakeFrame(1016, fin170)), dec170, cat170).MechanicAudit.Mechanics["crane1045"];
                var rWhet1 = ReplayEvaluator.EvaluateBytes("crane1045-170b-whet1", ConcatFrames(MakeFrame(1003, runWhet), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crWhet1), MakeFrame(1040, reWhet), MakeFrame(1040, capTo22), MakeFrame(5022, roll), MakeFrame(1016, fin170)), dec170, cat170).MechanicAudit.Mechanics["crane1045"];
                var rSame9 = ReplayEvaluator.EvaluateBytes("crane1045-170c-same9", ConcatFrames(MakeFrame(1003, runSame), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crSame9), MakeFrame(1040, reSameCap9), MakeFrame(5022, roll), MakeFrame(1016, fin170)), dec170, cat170).MechanicAudit.Mechanics["crane1045"];
                var rSame11 = ReplayEvaluator.EvaluateBytes("crane1045-170c-same11", ConcatFrames(MakeFrame(1003, runSame), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crSame11), MakeFrame(1040, reSameCap9), MakeFrame(5022, roll), MakeFrame(1016, fin170)), dec170, cat170).MechanicAudit.Mechanics["crane1045"];
                rUnm.SubMatches.TryGetValue("tpAndDamage", out long tdUnm);
                rBadCap.SubMatches.TryGetValue("tpAndDamage", out long tdBadCap);
                rBadOri.SubMatches.TryGetValue("tpAndDamage", out long tdBadOri);
                rWhet2.SubMatches.TryGetValue("tpAndDamage", out long tdWhet2);
                rWhet1.SubMatches.TryGetValue("tpAndDamage", out long tdWhet1);
                rSame9.SubMatches.TryGetValue("tpAndDamage", out long tdSame9);
                rSame11.SubMatches.TryGetValue("tpAndDamage", out long tdSame11);
                if (rUnm.Mismatches != 1 || tdUnm != 2 || !rUnm.Samples[0].Contains("victim p=3", StringComparison.Ordinal) ||
                    rBadCap.Mismatches != 0 || rBadCap.Unresolved != 1 || tdBadCap != 0 ||
                    rBadOri.Mismatches != 0 || rBadOri.Unresolved != 1 || tdBadOri != 0 ||
                    rWhet2.Mismatches != 0 || tdWhet2 != 1 ||
                    rWhet1.Mismatches != 1 || tdWhet1 != 0 ||
                    rSame9.Mismatches != 0 || tdSame9 != 1 ||
                    rSame11.Mismatches != 1 || tdSame11 != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 170): unmarked P3 / partner check / Whetstone cap / same-reunion cap failed (unm={rUnm.Mismatches}/{tdUnm}, badCap={rBadCap.Unresolved}/{tdBadCap}, badOri={rBadOri.Unresolved}/{tdBadOri}, whet2={rWhet2.Mismatches}/{tdWhet2}, whet1={rWhet1.Mismatches}/{tdWhet1}, same9={rSame9.Mismatches}/{tdSame9}, same11={rSame11.Mismatches}/{tdSame11}).");
                    return 1;
                }
            }

            // Test 171 (R4-F1, R4-F2): Two confirmed reunions 8->10->11 reject pre-heal 8->6 as well as 10->8,
            // and intervening neutral 10->10 preserves 11->9 while rejecting 10->8 & 8->6 (non-neutral 10->9
            // invalidates stale Reunion 1); split outer Crane packets (forward & reverse) match combined packet
            // when disproving nonlethal 1->3->5 -3 across 1115(B)/1071 while lethal 1->3 -3 still credits both.
            {
                var cat171 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":0,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":1,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":1,\"neighbors\":[0]}");
                var dec171 = new StubDecoder();
                var pA9 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 2, BeBornNodeId = 1, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var pB8 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 4, Hp = 8, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var pB1v = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 4, Hp = 1, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 }, [20008] = new StubBuffInfo { UniqueId = 20008, BuffId = 2000801 } } } };
                var pC9 = new StubUnit { Id = 3, Slot = 2, Hero = new StubHero { HeroId = 102, NodeId = 4, BeBornNodeId = 5, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10473] = new StubBuffInfo { UniqueId = 10473, BuffId = 10470101 } } } };
                var crBoth = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20 } };
                int runF1 = dec171.Register(new StubRunning { Room = new StubRoom { Id = 17101, StartTime = 1700017101, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA9, pB8, pC9 }, Monsters = new List<StubUnit> { crBoth } } });
                int runF2 = dec171.Register(new StubRunning { Room = new StubRoom { Id = 17102, StartTime = 1700017102, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA9, pB1v, pC9 }, Monsters = new List<StubUnit> { crBoth } } });
                int act = dec171.Register(new StubActionStart { PlayerId = 22 }), cast = dec171.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } }), roll = dec171.Register(new StubThrowDice { PlayerId = 22 }), fin171 = dec171.Register(new StubFinish());
                int dieB = dec171.Register(new StubDie { PlayerId = 2 });

                int crOk11 = dec171.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crBad10 = dec171.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crBad8 = dec171.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int re1F1 = dec171.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 10, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 10474, BuffId = 10470101 } } } } });
                int neutralB10 = dec171.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 77701 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 10, RealHp = 10, ChangeHp = 0, RealChangeHp = 0, MaxHp = 11 } } } });
                int nonNeutralB9 = dec171.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 77702 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 9, RealHp = 9, ChangeHp = -1, RealChangeHp = -1, MaxHp = 11 } } } });
                int re2F1 = dec171.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 10474 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 3, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });

                int crCombF2 = dec171.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 0, CurrHp = 0, RealHp = 0, ChangeHp = -3, RealChangeHp = -3, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crSplit1B = dec171.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 0, CurrHp = 0, RealHp = 0, ChangeHp = -3, RealChangeHp = -3, MaxHp = 11, DamageType = 1 } } } });
                int crSplit2A = dec171.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crRevSplit1A = dec171.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crRevSplit2B = dec171.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 0, CurrHp = 0, RealHp = 0, ChangeHp = -3, RealChangeHp = -3, MaxHp = 11, DamageType = 1 } } } });
                int re1F2 = dec171.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 1, CurrHp = 3, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [20008] = new StubBuffInfo { UniqueId = 20008, BuffId = 2000801 } } } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 10474, BuffId = 10470101 } } } } });
                int re2F2 = dec171.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 10474 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 3, CurrHp = 5, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [20008] = new StubBuffInfo { UniqueId = 20008, BuffId = 2000801 } } } } } });

                var rBad8 = ReplayEvaluator.EvaluateBytes("crane1045-171a-bad8", ConcatFrames(MakeFrame(1003, runF1), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crBad8), MakeFrame(1040, re1F1), MakeFrame(1040, re2F1), MakeFrame(5022, roll), MakeFrame(1016, fin171)), dec171, cat171).MechanicAudit.Mechanics["crane1045"];
                var rNeuOk11 = ReplayEvaluator.EvaluateBytes("crane1045-171a-neu11", ConcatFrames(MakeFrame(1003, runF1), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crOk11), MakeFrame(1040, re1F1), MakeFrame(1040, neutralB10), MakeFrame(1040, re2F1), MakeFrame(5022, roll), MakeFrame(1016, fin171)), dec171, cat171).MechanicAudit.Mechanics["crane1045"];
                var rNeuBad10 = ReplayEvaluator.EvaluateBytes("crane1045-171a-neu10", ConcatFrames(MakeFrame(1003, runF1), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crBad10), MakeFrame(1040, re1F1), MakeFrame(1040, neutralB10), MakeFrame(1040, re2F1), MakeFrame(5022, roll), MakeFrame(1016, fin171)), dec171, cat171).MechanicAudit.Mechanics["crane1045"];
                var rNeuBad8 = ReplayEvaluator.EvaluateBytes("crane1045-171a-neu8", ConcatFrames(MakeFrame(1003, runF1), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crBad8), MakeFrame(1040, re1F1), MakeFrame(1040, neutralB10), MakeFrame(1040, re2F1), MakeFrame(5022, roll), MakeFrame(1016, fin171)), dec171, cat171).MechanicAudit.Mechanics["crane1045"];
                var rBlkBad10 = ReplayEvaluator.EvaluateBytes("crane1045-171a-blk10", ConcatFrames(MakeFrame(1003, runF1), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crBad10), MakeFrame(1040, re1F1), MakeFrame(1040, nonNeutralB9), MakeFrame(1040, re2F1), MakeFrame(5022, roll), MakeFrame(1016, fin171)), dec171, cat171).MechanicAudit.Mechanics["crane1045"];
                var rBlkBad8 = ReplayEvaluator.EvaluateBytes("crane1045-171a-blk8", ConcatFrames(MakeFrame(1003, runF1), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crBad8), MakeFrame(1040, re1F1), MakeFrame(1040, nonNeutralB9), MakeFrame(1040, re2F1), MakeFrame(5022, roll), MakeFrame(1016, fin171)), dec171, cat171).MechanicAudit.Mechanics["crane1045"];
                var rCombF2 = ReplayEvaluator.EvaluateBytes("crane1045-171b-comb", ConcatFrames(MakeFrame(1003, runF2), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crCombF2), MakeFrame(1115, dieB), MakeFrame(1071, 0), MakeFrame(1040, re1F2), MakeFrame(1040, re2F2), MakeFrame(5022, roll), MakeFrame(1016, fin171)), dec171, cat171).MechanicAudit.Mechanics["crane1045"];
                var rSplitF2 = ReplayEvaluator.EvaluateBytes("crane1045-171b-split", ConcatFrames(MakeFrame(1003, runF2), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crSplit1B), MakeFrame(1040, crSplit2A), MakeFrame(1115, dieB), MakeFrame(1071, 0), MakeFrame(1040, re1F2), MakeFrame(1040, re2F2), MakeFrame(5022, roll), MakeFrame(1016, fin171)), dec171, cat171).MechanicAudit.Mechanics["crane1045"];
                var rRevSplitF2 = ReplayEvaluator.EvaluateBytes("crane1045-171b-revsplit", ConcatFrames(MakeFrame(1003, runF2), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crRevSplit1A), MakeFrame(1040, crRevSplit2B), MakeFrame(1115, dieB), MakeFrame(1071, 0), MakeFrame(1040, re1F2), MakeFrame(1040, re2F2), MakeFrame(5022, roll), MakeFrame(1016, fin171)), dec171, cat171).MechanicAudit.Mechanics["crane1045"];
                var rLethalSplit = ReplayEvaluator.EvaluateBytes("crane1045-171b-lethalsplit", ConcatFrames(MakeFrame(1003, runF2), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crSplit1B), MakeFrame(1040, crSplit2A), MakeFrame(1115, dieB), MakeFrame(1071, 0), MakeFrame(1040, re1F2), MakeFrame(5022, roll), MakeFrame(1016, fin171)), dec171, cat171).MechanicAudit.Mechanics["crane1045"];

                rBad8.SubMatches.TryGetValue("tpAndDamage", out long tdBad8);
                rNeuOk11.SubMatches.TryGetValue("tpAndDamage", out long tdNeu11);
                rNeuBad10.SubMatches.TryGetValue("tpAndDamage", out long tdNeu10);
                rNeuBad8.SubMatches.TryGetValue("tpAndDamage", out long tdNeu8);
                rBlkBad10.SubMatches.TryGetValue("tpAndDamage", out long tdBlk10);
                rBlkBad8.SubMatches.TryGetValue("tpAndDamage", out long tdBlk8);
                rCombF2.SubMatches.TryGetValue("tpAndDamage", out long tdCombF2);
                rSplitF2.SubMatches.TryGetValue("tpAndDamage", out long tdSplitF2);
                rRevSplitF2.SubMatches.TryGetValue("tpAndDamage", out long tdRevF2);
                rLethalSplit.SubMatches.TryGetValue("tpAndDamage", out long tdLethal);
                if (rBad8.Mismatches != 1 || tdBad8 != 1 || !rBad8.Samples[0].Contains("victim=11 ori=8", StringComparison.Ordinal) ||
                    rNeuOk11.Mismatches != 0 || tdNeu11 != 2 ||
                    rNeuBad10.Mismatches != 1 || tdNeu10 != 1 ||
                    rNeuBad8.Mismatches != 1 || tdNeu8 != 1 ||
                    rBlkBad10.Mismatches != 0 || rBlkBad10.Unresolved != 1 || tdBlk10 != 1 ||
                    rBlkBad8.Mismatches != 0 || tdBlk8 != 1 || rBlkBad8.Unresolved != 1 ||
                    rCombF2.Mismatches != 1 || tdCombF2 != 0 ||
                    rSplitF2.Mismatches != 1 || tdSplitF2 != 0 ||
                    rRevSplitF2.Mismatches != 1 || tdRevF2 != 0 ||
                    rLethalSplit.Mismatches != 0 || tdLethal != 2)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 171): R4-F1/F2 failed (bad8={rBad8.Mismatches}/{tdBad8}, neu11={rNeuOk11.Mismatches}/{tdNeu11}, neu10={rNeuBad10.Mismatches}/{tdNeu10}, neu8={rNeuBad8.Mismatches}/{tdNeu8}, blk10={rBlkBad10.Mismatches}/{tdBlk10}, blk8={rBlkBad8.Mismatches}/{tdBlk8}/{rBlkBad8.Unresolved}, comb={rCombF2.Mismatches}/{tdCombF2}, split={rSplitF2.Mismatches}/{tdSplitF2}, rev={rRevSplitF2.Mismatches}/{tdRevF2}, lethal={rLethalSplit.Mismatches}/{tdLethal}).");
                    return 1;
                }
            }

            // Test 172 (R4-F3, R4-F4, R4-F5): Split reunion frames under same or partner cause UID credit
            // partner's first heal while still rejecting a subsequent duplicate; same-frame partner cap-only
            // reduction matches preceding-1040 corroboration; unevidenced cap-only 22 before delayed reunion
            // does not activate Whetstone when heal & Crane omit MaxHp (while explicit Crane MaxHp=22 does).
            {
                var cat172 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":0,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":1,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":0,\"neighbors\":[0]}");
                var dec172 = new StubDecoder();
                var pA9 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 2, BeBornNodeId = 1, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var pA10 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 2, BeBornNodeId = 1, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var pAWhet8 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 2, BeBornNodeId = 1, Hp = 8, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 }, [50082] = new StubBuffInfo { UniqueId = 50082, BuffId = MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082 } } } };
                var pB9 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 4, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var pBInc9 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 4, Hp = 9, MaxHp = 11, Buffs = null } };
                var crBoth = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20 } };
                var crOne = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 3 }, Hp = 20, MaxHp = 20 } };
                int runF3 = dec172.Register(new StubRunning { Room = new StubRoom { Id = 17201, StartTime = 1700017201, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA9, pB9 }, Monsters = new List<StubUnit> { crBoth } } });
                int runF4 = dec172.Register(new StubRunning { Room = new StubRoom { Id = 17202, StartTime = 1700017202, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA10, pBInc9 }, Monsters = new List<StubUnit> { crOne } } });
                int runF5 = dec172.Register(new StubRunning { Room = new StubRoom { Id = 17203, StartTime = 1700017203, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pAWhet8, pB9 }, Monsters = new List<StubUnit> { crOne } } });
                int act = dec172.Register(new StubActionStart { PlayerId = 22 }), cast = dec172.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } }), roll = dec172.Register(new StubThrowDice { PlayerId = 22 }), fin172 = dec172.Register(new StubFinish());

                int crAB = dec172.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int reComb = dec172.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } } });
                int reSplitA = dec172.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } } });
                int reSplitBSame = dec172.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } } });
                int reSplitBOwn = dec172.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 10472 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } } });
                int reDupB = dec172.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 10472 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } } } });

                int crOne11 = dec172.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int capB10 = dec172.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 70010 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, MaxHp = 10 } } } });
                int rePartEnd10 = dec172.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 10, ChangeHp = 2, RealChangeHp = 2, MaxHp = 0, DamageType = 8 } } } });
                int rePartEnd11 = dec172.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 0, DamageType = 8 } } } });
                int reSameCapEnd10 = dec172.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, MaxHp = 10 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 10, ChangeHp = 2, RealChangeHp = 2, MaxHp = 0, DamageType = 8 } } } });
                int reSameCapEnd11 = dec172.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, MaxHp = 10 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 0, DamageType = 8 } } } });

                int crWhet2 = dec172.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 0, DamageType = 1 } } } });
                int crWhet1 = dec172.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 9, ChangeHp = -1, RealChangeHp = -1, MaxHp = 0, DamageType = 1 } } } });
                int crWhet1Exp22 = dec172.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 9, ChangeHp = -1, RealChangeHp = -1, MaxHp = 22, DamageType = 1 } } } });
                int reWhet8to10 = dec172.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 8, CurrHp = 10, ChangeHp = 2, RealChangeHp = 2, MaxHp = 0, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [50082] = new StubBuffInfo { UniqueId = 50082, BuffId = MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082 } } } } } });
                int capA22 = dec172.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 70022 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, MaxHp = 22 } } } });

                var rF3Comb = ReplayEvaluator.EvaluateBytes("crane1045-172a-comb", ConcatFrames(MakeFrame(1003, runF3), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crAB), MakeFrame(1040, reComb), MakeFrame(5022, roll), MakeFrame(1016, fin172)), dec172, cat172).MechanicAudit.Mechanics["crane1045"];
                var rF3Same = ReplayEvaluator.EvaluateBytes("crane1045-172a-sameuid", ConcatFrames(MakeFrame(1003, runF3), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crAB), MakeFrame(1040, reSplitA), MakeFrame(1040, reSplitBSame), MakeFrame(5022, roll), MakeFrame(1016, fin172)), dec172, cat172).MechanicAudit.Mechanics["crane1045"];
                var rF3Own = ReplayEvaluator.EvaluateBytes("crane1045-172a-ownuid", ConcatFrames(MakeFrame(1003, runF3), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crAB), MakeFrame(1040, reSplitA), MakeFrame(1040, reSplitBOwn), MakeFrame(5022, roll), MakeFrame(1016, fin172)), dec172, cat172).MechanicAudit.Mechanics["crane1045"];
                var rF3DupB = ReplayEvaluator.EvaluateBytes("crane1045-172a-dupb", ConcatFrames(MakeFrame(1003, runF3), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crAB), MakeFrame(1040, reSplitA), MakeFrame(1040, reSplitBSame), MakeFrame(1040, reDupB), MakeFrame(5022, roll), MakeFrame(1016, fin172)), dec172, cat172).MechanicAudit.Mechanics["crane1045"];
                var rF4Pre10 = ReplayEvaluator.EvaluateBytes("crane1045-172b-pre10", ConcatFrames(MakeFrame(1003, runF4), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crOne11), MakeFrame(1040, capB10), MakeFrame(1040, rePartEnd10), MakeFrame(5022, roll), MakeFrame(1016, fin172)), dec172, cat172).MechanicAudit.Mechanics["crane1045"];
                var rF4Pre11 = ReplayEvaluator.EvaluateBytes("crane1045-172b-pre11", ConcatFrames(MakeFrame(1003, runF4), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crOne11), MakeFrame(1040, capB10), MakeFrame(1040, rePartEnd11), MakeFrame(5022, roll), MakeFrame(1016, fin172)), dec172, cat172).MechanicAudit.Mechanics["crane1045"];
                var rF4Same10 = ReplayEvaluator.EvaluateBytes("crane1045-172b-same10", ConcatFrames(MakeFrame(1003, runF4), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crOne11), MakeFrame(1040, reSameCapEnd10), MakeFrame(5022, roll), MakeFrame(1016, fin172)), dec172, cat172).MechanicAudit.Mechanics["crane1045"];
                var rF4Same11 = ReplayEvaluator.EvaluateBytes("crane1045-172b-same11", ConcatFrames(MakeFrame(1003, runF4), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crOne11), MakeFrame(1040, reSameCapEnd11), MakeFrame(5022, roll), MakeFrame(1016, fin172)), dec172, cat172).MechanicAudit.Mechanics["crane1045"];
                var rF5Aft2 = ReplayEvaluator.EvaluateBytes("crane1045-172c-aft2", ConcatFrames(MakeFrame(1003, runF5), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crWhet2), MakeFrame(1040, reWhet8to10), MakeFrame(1040, capA22), MakeFrame(5022, roll), MakeFrame(1016, fin172)), dec172, cat172).MechanicAudit.Mechanics["crane1045"];
                var rF5Aft1 = ReplayEvaluator.EvaluateBytes("crane1045-172c-aft1", ConcatFrames(MakeFrame(1003, runF5), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crWhet1), MakeFrame(1040, reWhet8to10), MakeFrame(1040, capA22), MakeFrame(5022, roll), MakeFrame(1016, fin172)), dec172, cat172).MechanicAudit.Mechanics["crane1045"];
                var rF5Pre2 = ReplayEvaluator.EvaluateBytes("crane1045-172c-pre2", ConcatFrames(MakeFrame(1003, runF5), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crWhet2), MakeFrame(1040, capA22), MakeFrame(1040, reWhet8to10), MakeFrame(5022, roll), MakeFrame(1016, fin172)), dec172, cat172).MechanicAudit.Mechanics["crane1045"];
                var rF5Pre1 = ReplayEvaluator.EvaluateBytes("crane1045-172c-pre1", ConcatFrames(MakeFrame(1003, runF5), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crWhet1), MakeFrame(1040, capA22), MakeFrame(1040, reWhet8to10), MakeFrame(5022, roll), MakeFrame(1016, fin172)), dec172, cat172).MechanicAudit.Mechanics["crane1045"];
                var rF5Exp22 = ReplayEvaluator.EvaluateBytes("crane1045-172c-exp22", ConcatFrames(MakeFrame(1003, runF5), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crWhet1Exp22), MakeFrame(1040, capA22), MakeFrame(1040, reWhet8to10), MakeFrame(5022, roll), MakeFrame(1016, fin172)), dec172, cat172).MechanicAudit.Mechanics["crane1045"];

                rF3Comb.SubMatches.TryGetValue("tpAndDamage", out long td3Comb);
                rF3Same.SubMatches.TryGetValue("tpAndDamage", out long td3Same);
                rF3Own.SubMatches.TryGetValue("tpAndDamage", out long td3Own);
                rF3DupB.SubMatches.TryGetValue("tpAndDamage", out long td3DupB);
                rF4Pre10.SubMatches.TryGetValue("tpAndDamage", out long td4Pre10);
                rF4Pre11.SubMatches.TryGetValue("tpAndDamage", out long td4Pre11);
                rF4Same10.SubMatches.TryGetValue("tpAndDamage", out long td4Same10);
                rF4Same11.SubMatches.TryGetValue("tpAndDamage", out long td4Same11);
                rF5Aft2.SubMatches.TryGetValue("tpAndDamage", out long td5Aft2);
                rF5Aft1.SubMatches.TryGetValue("tpAndDamage", out long td5Aft1);
                rF5Pre2.SubMatches.TryGetValue("tpAndDamage", out long td5Pre2);
                rF5Pre1.SubMatches.TryGetValue("tpAndDamage", out long td5Pre1);
                rF5Exp22.SubMatches.TryGetValue("tpAndDamage", out long td5Exp22);
                if (rF3Comb.Mismatches != 0 || td3Comb != 2 ||
                    rF3Same.Mismatches != 0 || td3Same != 2 ||
                    rF3Own.Mismatches != 0 || td3Own != 2 ||
                    rF3DupB.Mismatches != 0 || rF3DupB.Unresolved != 1 || td3DupB != 1 ||
                    rF4Pre10.Mismatches != 0 || td4Pre10 != 1 ||
                    rF4Pre11.Mismatches != 0 || rF4Pre11.Unresolved != 1 || td4Pre11 != 0 ||
                    rF4Same10.Mismatches != 0 || td4Same10 != 1 ||
                    rF4Same11.Mismatches != 0 || rF4Same11.Unresolved != 1 || td4Same11 != 0 ||
                    rF5Aft2.Mismatches != 0 || td5Aft2 != 1 ||
                    rF5Aft1.Mismatches != 1 || td5Aft1 != 0 ||
                    rF5Pre2.Mismatches != 0 || td5Pre2 != 1 ||
                    rF5Pre1.Mismatches != 1 || td5Pre1 != 0 ||
                    rF5Exp22.Mismatches != 0 || td5Exp22 != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 172): R4-F3/F4/F5 failed (f3={td3Comb}/{td3Same}/{td3Own}/{rF3DupB.Mismatches}:{td3DupB}, f4={td4Pre10}/{rF4Pre11.Unresolved}:{td4Pre11}/{td4Same10}/{rF4Same11.Unresolved}:{td4Same11}, f5={rF5Aft2.Mismatches}:{td5Aft2}/{rF5Aft1.Mismatches}:{td5Aft1}/{rF5Pre2.Mismatches}:{td5Pre2}/{rF5Pre1.Mismatches}:{td5Pre1}/{rF5Exp22.Mismatches}:{td5Exp22}).");
                    return 1;
                }
            }

            // Test 173 (R4-F6, R4-F7, R4-F8): Gate 5 omitted OriHp handles plausible unknown-hand Azusa RealHp=CurrHp=6
            // without false zero-loss mismatch while catching Whetstone Loudmouth CurrHp=8/-1 (inferred preHp=9) and
            // impossible Azusa RealHp=10; authoritative HP-9 after Loudmouth 5056 clears ambiguity and flags 11->9;
            // authoritative HP-9 delivered via 1096 (immediate or mover's current tile) clears ambiguity for Halberd.
            {
                var cat173 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":1,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":0,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":1,\"neighbors\":[0]}");
                var dec173 = new StubDecoder();
                var p1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Cards = null, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var p1Whet = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Cards = null, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 }, [50082] = new StubBuffInfo { UniqueId = 50082, BuffId = MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082 } } } };
                var p2 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 4, Hp = 8, MaxHp = 11, Cards = new List<int> { 1, 2, 3, 4 }, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var p3 = new StubUnit { Id = 3, Slot = 2, Hero = new StubHero { HeroId = 102, NodeId = 5, BeBornNodeId = 5, Hp = 10, MaxHp = 11, Cards = new List<int> { 1, 2, 3, 4 }, Buffs = new Dictionary<int, object>() } };
                var cr1 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 20, MaxHp = 20 } };
                var halb = new StubUnit { Id = 30, Hero = new StubHero { HeroId = 1010, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20, SkillCds = new Dictionary<int, int> { [101001] = 0 } } };
                var azusa = new StubUnit { Id = 31, Hero = new StubHero { HeroId = 1026, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20, SkillCds = new Dictionary<int, int> { [102601] = 0 } } };
                var loud = new StubUnit { Id = 32, Hero = new StubHero { HeroId = 1031, MonsterType = 11, NodeId = 5, BackNodeId = -1, FrontNodeIds = new[] { 0 }, Hp = 20, MaxHp = 20, SkillCds = new Dictionary<int, int> { [103101] = 0 } } };
                int run173 = dec173.Register(new StubRunning { Room = new StubRoom { Id = 17301, StartTime = 1700017301, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1, p2, p3 }, Monsters = new List<StubUnit> { cr1, halb, azusa, loud } } });
                int run173Whet = dec173.Register(new StubRunning { Room = new StubRoom { Id = 17302, StartTime = 1700017302, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1Whet, p2, p3 }, Monsters = new List<StubUnit> { cr1, loud } } });
                int actCr = dec173.Register(new StubActionStart { PlayerId = 22 }), castCr = dec173.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } }), rollCr = dec173.Register(new StubThrowDice { PlayerId = 22 });
                int crAttr = dec173.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int cleanRe = dec173.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int sameDup = dec173.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int sameDupWhet = dec173.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [50082] = new StubBuffInfo { UniqueId = 50082, BuffId = MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082 } } } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                var authHp9Obj = new StubAttr { PlayerId = 1, Cause = new StubCause { S = 0, Id = 0 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 9, RealHp = 9, ChangeHp = 0, RealChangeHp = 0, MaxHp = 11 } } } };
                int authHp9 = dec173.Register(authHp9Obj);
                int sm1096Imm = dec173.Register(new StubSkillMoveEffect { PlayerId = 0, EffectData = new Dictionary<int, StubMoveEffectBucket> { [0] = new StubMoveEffectBucket { Effects = new List<StubAttr> { authHp9Obj } } } });
                int sm1096CurTile = dec173.Register(new StubSkillMoveEffect { PlayerId = 1, EffectData = new Dictionary<int, StubMoveEffectBucket> { [0] = new StubMoveEffectBucket { Effects = new List<StubAttr> { authHp9Obj } } } });

                int actA = dec173.Register(new StubActionStart { PlayerId = 31 }), castA = dec173.Register(new StubUseEffectCard { PlayerId = 31, UseSkill = true, SkillId = 102601, SkillCds = new Dictionary<int, int> { [102601] = 2 } }), rollA = dec173.Register(new StubThrowDice { PlayerId = 31 });
                int azNoDelta6 = dec173.Register(new StubAttr { PlayerId = 31, Cause = new StubCause { S = 1, Id = 102601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 0, CurrHp = 6, RealHp = 6, ChangeHp = 0, RealChangeHp = 0, MaxHp = 11, DamageType = 1 } } } });
                int azNoDelta10 = dec173.Register(new StubAttr { PlayerId = 31, Cause = new StubCause { S = 1, Id = 102601 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 0, CurrHp = 10, RealHp = 10, ChangeHp = 0, RealChangeHp = 0, MaxHp = 11, DamageType = 1 } } } });
                int actL = dec173.Register(new StubActionStart { PlayerId = 32 }), castL = dec173.Register(new StubUseEffectCard { PlayerId = 32, UseSkill = true, SkillId = 103101, SkillCds = new Dictionary<int, int> { [103101] = 2 } }), rollL = dec173.Register(new StubThrowDice { PlayerId = 32 });
                int loudWhetExp9 = dec173.Register(new StubAttr { PlayerId = 32, Cause = new StubCause { S = 1, Id = 103101 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 8, RealHp = 8, ChangeHp = -1, RealChangeHp = -1, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int loudWhetOmit8 = dec173.Register(new StubAttr { PlayerId = 32, Cause = new StubCause { S = 1, Id = 103101 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 0, CurrHp = 8, RealHp = 8, ChangeHp = -1, RealChangeHp = -1, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int loudWhetOmit4 = dec173.Register(new StubAttr { PlayerId = 32, Cause = new StubCause { S = 1, Id = 103101 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 0, CurrHp = 4, RealHp = 4, ChangeHp = -1, RealChangeHp = -1, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int loudOkAll = dec173.Register(new StubAttr { PlayerId = 32, Cause = new StubCause { S = 1, Id = 103101 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int loudBadP1 = dec173.Register(new StubAttr { PlayerId = 32, Cause = new StubCause { S = 1, Id = 103101 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int actH = dec173.Register(new StubActionStart { PlayerId = 30 }), castH = dec173.Register(new StubUseEffectCard { PlayerId = 30, UseSkill = true, SkillId = 101001, SkillCds = new Dictionary<int, int> { [101001] = 2 } }), rollH = dec173.Register(new StubThrowDice { PlayerId = 30 });
                int hitHP3 = dec173.Register(new StubAttr { PlayerId = 30, Cause = new StubCause { S = 1, Id = 101001 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int fin173 = dec173.Register(new StubFinish());

                var dAzClean = ReplayEvaluator.EvaluateBytes("crane1045-173a-azclean", ConcatFrames(MakeFrame(1003, run173), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, cleanRe), MakeFrame(5022, rollCr), MakeFrame(1026, actA), MakeFrame(5056, castA), MakeFrame(1040, azNoDelta6), MakeFrame(5022, rollA), MakeFrame(1016, fin173)), dec173, cat173).DirectDamageAudit.Skills["azusa1026"];
                var dAzDup6 = ReplayEvaluator.EvaluateBytes("crane1045-173a-azdup6", ConcatFrames(MakeFrame(1003, run173), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDup), MakeFrame(5022, rollCr), MakeFrame(1026, actA), MakeFrame(5056, castA), MakeFrame(1040, azNoDelta6), MakeFrame(5022, rollA), MakeFrame(1016, fin173)), dec173, cat173).DirectDamageAudit.Skills["azusa1026"];
                var dAzDup10 = ReplayEvaluator.EvaluateBytes("crane1045-173a-azdup10", ConcatFrames(MakeFrame(1003, run173), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDup), MakeFrame(5022, rollCr), MakeFrame(1026, actA), MakeFrame(5056, castA), MakeFrame(1040, azNoDelta10), MakeFrame(5022, rollA), MakeFrame(1016, fin173)), dec173, cat173).DirectDamageAudit.Skills["azusa1026"];
                var dWhetExp = ReplayEvaluator.EvaluateBytes("crane1045-173b-whetexp", ConcatFrames(MakeFrame(1003, run173Whet), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDupWhet), MakeFrame(5022, rollCr), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, loudWhetExp9), MakeFrame(5022, rollL), MakeFrame(1016, fin173)), dec173, cat173).DirectDamageAudit.Skills["loudmouth1031"];
                var dWhetOmit8 = ReplayEvaluator.EvaluateBytes("crane1045-173b-whetomit8", ConcatFrames(MakeFrame(1003, run173Whet), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDupWhet), MakeFrame(5022, rollCr), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, loudWhetOmit8), MakeFrame(5022, rollL), MakeFrame(1016, fin173)), dec173, cat173).DirectDamageAudit.Skills["loudmouth1031"];
                var dWhetOmit4 = ReplayEvaluator.EvaluateBytes("crane1045-173b-whetomit4", ConcatFrames(MakeFrame(1003, run173Whet), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDupWhet), MakeFrame(5022, rollCr), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, loudWhetOmit4), MakeFrame(5022, rollL), MakeFrame(1016, fin173)), dec173, cat173).DirectDamageAudit.Skills["loudmouth1031"];
                var dPost5056Ok = ReplayEvaluator.EvaluateBytes("crane1045-173c-post5056ok", ConcatFrames(MakeFrame(1003, run173), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDup), MakeFrame(5022, rollCr), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, authHp9), MakeFrame(1040, loudOkAll), MakeFrame(5022, rollL), MakeFrame(1016, fin173)), dec173, cat173).DirectDamageAudit.Skills["loudmouth1031"];
                var dPost5056Bad = ReplayEvaluator.EvaluateBytes("crane1045-173c-post5056bad", ConcatFrames(MakeFrame(1003, run173), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDup), MakeFrame(5022, rollCr), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, authHp9), MakeFrame(1040, loudBadP1), MakeFrame(5022, rollL), MakeFrame(1016, fin173)), dec173, cat173).DirectDamageAudit.Skills["loudmouth1031"];
                var d1096Imm = ReplayEvaluator.EvaluateBytes("crane1045-173d-1096imm", ConcatFrames(MakeFrame(1003, run173), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDup), MakeFrame(5022, rollCr), MakeFrame(1096, sm1096Imm), MakeFrame(1026, actH), MakeFrame(5056, castH), MakeFrame(1040, hitHP3), MakeFrame(5022, rollH), MakeFrame(1016, fin173)), dec173, cat173).DirectDamageAudit.Skills["halberd1010"];
                var d1096Cur = ReplayEvaluator.EvaluateBytes("crane1045-173d-1096cur", ConcatFrames(MakeFrame(1003, run173), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDup), MakeFrame(5022, rollCr), MakeFrame(1096, sm1096CurTile), MakeFrame(1026, actH), MakeFrame(5056, castH), MakeFrame(1040, hitHP3), MakeFrame(5022, rollH), MakeFrame(1016, fin173)), dec173, cat173).DirectDamageAudit.Skills["halberd1010"];

                dPost5056Ok.SubMatches.TryGetValue("hitMatch", out long hmPost5056);
                d1096Imm.SubMatches.TryGetValue("hitMatch", out long hm1096Imm);
                d1096Cur.SubMatches.TryGetValue("hitMatch", out long hm1096Cur);
                if (dAzClean.Mismatches != 0 || dAzClean.Unresolved != 1 ||
                    dAzDup6.Mismatches != 0 || dAzDup6.Unresolved != 1 ||
                    dAzDup10.Mismatches != 1 ||
                    dWhetExp.Mismatches != 1 || !dWhetExp.Samples[0].Contains("victim=1", StringComparison.Ordinal) ||
                    dWhetOmit8.Mismatches != 1 || !dWhetOmit8.Samples[0].Contains("victim=1", StringComparison.Ordinal) ||
                    dWhetOmit4.Mismatches != 0 || dWhetOmit4.Unresolved != 1 ||
                    dPost5056Ok.Mismatches != 0 || hmPost5056 != 3 ||
                    dPost5056Bad.Mismatches != 1 || !dPost5056Bad.Samples[0].Contains("victim=1", StringComparison.Ordinal) ||
                    d1096Imm.Mismatches != 0 || hm1096Imm != 1 ||
                    d1096Cur.Mismatches != 0 || hm1096Cur != 1)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 173): R4-F6/F7/F8 failed (az={dAzClean.Mismatches}/{dAzClean.Unresolved}|{dAzDup6.Mismatches}/{dAzDup6.Unresolved}|{dAzDup10.Mismatches}, whet={dWhetExp.Mismatches}/{dWhetOmit8.Mismatches}/{dWhetOmit4.Mismatches}:{dWhetOmit4.Unresolved}, post5056={dPost5056Ok.Mismatches}:{hmPost5056}/{dPost5056Bad.Mismatches}, h1096={d1096Imm.Mismatches}:{hm1096Imm}/{d1096Cur.Mismatches}:{hm1096Cur}).");
                    return 1;
                }
            }

            // Test 174 (R5-F1, R5-F2): Unknown-cause ({S=0,Id=0} or null Cause) and missing-field neutral 10->10
            // receipts between reunions preserve 11->9 while rejecting stale 10->8 & 8->6 (and non-neutral 10->9
            // stays Unresolved); Gate 4 never raises hard preHp contradictions on ambiguous HP (both blocked chain
            // 8->10->9->11 and later Crane 2 after duplicate, with impossible-dmg & authHp9 paired controls).
            {
                var cat174 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":0,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":1,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":1,\"neighbors\":[0]}");
                var dec174 = new StubDecoder();
                var pA9 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 2, BeBornNodeId = 1, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var pB8 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 4, Hp = 8, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var pC9 = new StubUnit { Id = 3, Slot = 2, Hero = new StubHero { HeroId = 102, NodeId = 4, BeBornNodeId = 5, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10473] = new StubBuffInfo { UniqueId = 10473, BuffId = 10470101 } } } };
                var crBoth = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20 } };
                var pA10 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 2, BeBornNodeId = 1, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var pB8At1 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 4, Hp = 8, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var crOne1 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 3 }, Hp = 20, MaxHp = 20 } };
                var crOne2 = new StubUnit { Id = 23, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 20, MaxHp = 20 } };
                int runF1 = dec174.Register(new StubRunning { Room = new StubRoom { Id = 17401, StartTime = 1700017401, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA9, pB8, pC9 }, Monsters = new List<StubUnit> { crBoth } } });
                int runF2 = dec174.Register(new StubRunning { Room = new StubRoom { Id = 17402, StartTime = 1700017402, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA10, pB8At1 }, Monsters = new List<StubUnit> { crOne1, crOne2 } } });
                int act = dec174.Register(new StubActionStart { PlayerId = 22 }), cast = dec174.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } }), roll = dec174.Register(new StubThrowDice { PlayerId = 22 });
                int act2 = dec174.Register(new StubActionStart { PlayerId = 23 }), cast2 = dec174.Register(new StubUseEffectCard { PlayerId = 23, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } }), roll2 = dec174.Register(new StubThrowDice { PlayerId = 23 });
                int fin174 = dec174.Register(new StubFinish());

                int crOk11 = dec174.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crBad10 = dec174.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crImpDmg1 = dec174.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 11, CurrHp = 10, ChangeHp = -1, RealChangeHp = -1, MaxHp = 11, DamageType = 1 } } } });
                int re1 = dec174.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 10, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 10474, BuffId = 10470101 } } } } });
                int neuZero = dec174.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 0, Id = 0 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 10, RealHp = 10, ChangeHp = 0, RealChangeHp = 0, MaxHp = 11 } } } });
                int neuNull = dec174.Register(new StubAttr { PlayerId = 2, Cause = null, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 10, RealHp = 10, ChangeHp = 0, RealChangeHp = 0, MaxHp = 11 } } } });
                int neuMissing = dec174.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 0, Id = 0 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, RealHp = 10 } } } });
                int nonNeuZero9 = dec174.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 0, Id = 0 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 9, RealHp = 9, ChangeHp = -1, RealChangeHp = -1, MaxHp = 11 } } } });
                int re2From10 = dec174.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 10474 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 3, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int re2From9 = dec174.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 10474 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 3, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int cr1Dup = dec174.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int sameDup = dec174.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int authP1Hp9 = dec174.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 0, Id = 0 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 9, RealHp = 9, ChangeHp = 0, RealChangeHp = 0, MaxHp = 11 } } } });
                int cr2Plaus9 = dec174.Register(new StubAttr { PlayerId = 23, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 7, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });

                var rZ11 = ReplayEvaluator.EvaluateBytes("crane1045-174a-z11", ConcatFrames(MakeFrame(1003, runF1), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crOk11), MakeFrame(1040, re1), MakeFrame(1040, neuZero), MakeFrame(1040, re2From10), MakeFrame(5022, roll), MakeFrame(1016, fin174)), dec174, cat174).MechanicAudit.Mechanics["crane1045"];
                var rZ10 = ReplayEvaluator.EvaluateBytes("crane1045-174a-z10", ConcatFrames(MakeFrame(1003, runF1), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crBad10), MakeFrame(1040, re1), MakeFrame(1040, neuZero), MakeFrame(1040, re2From10), MakeFrame(5022, roll), MakeFrame(1016, fin174)), dec174, cat174).MechanicAudit.Mechanics["crane1045"];
                var rNull11 = ReplayEvaluator.EvaluateBytes("crane1045-174a-n11", ConcatFrames(MakeFrame(1003, runF1), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crOk11), MakeFrame(1040, re1), MakeFrame(1040, neuNull), MakeFrame(1040, re2From10), MakeFrame(5022, roll), MakeFrame(1016, fin174)), dec174, cat174).MechanicAudit.Mechanics["crane1045"];
                var rMiss11 = ReplayEvaluator.EvaluateBytes("crane1045-174a-m11", ConcatFrames(MakeFrame(1003, runF1), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crOk11), MakeFrame(1040, re1), MakeFrame(1040, neuMissing), MakeFrame(1040, re2From10), MakeFrame(5022, roll), MakeFrame(1016, fin174)), dec174, cat174).MechanicAudit.Mechanics["crane1045"];
                var rBlk11 = ReplayEvaluator.EvaluateBytes("crane1045-174b-blk11", ConcatFrames(MakeFrame(1003, runF1), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crOk11), MakeFrame(1040, re1), MakeFrame(1040, nonNeuZero9), MakeFrame(1040, re2From9), MakeFrame(5022, roll), MakeFrame(1016, fin174)), dec174, cat174).MechanicAudit.Mechanics["crane1045"];
                var rBlkImp = ReplayEvaluator.EvaluateBytes("crane1045-174b-blkimp", ConcatFrames(MakeFrame(1003, runF1), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crImpDmg1), MakeFrame(1040, re1), MakeFrame(1040, nonNeuZero9), MakeFrame(1040, re2From9), MakeFrame(5022, roll), MakeFrame(1016, fin174)), dec174, cat174).MechanicAudit.Mechanics["crane1045"];
                var rCr2Amb = ReplayEvaluator.EvaluateBytes("crane1045-174c-cr2amb", ConcatFrames(MakeFrame(1003, runF2), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, cr1Dup), MakeFrame(1040, sameDup), MakeFrame(5022, roll), MakeFrame(1026, act2), MakeFrame(5056, cast2), MakeFrame(1040, cr2Plaus9), MakeFrame(5022, roll2), MakeFrame(1016, fin174)), dec174, cat174).MechanicAudit.Mechanics["crane1045"];
                var rCr2Auth = ReplayEvaluator.EvaluateBytes("crane1045-174c-cr2auth", ConcatFrames(MakeFrame(1003, runF2), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, cr1Dup), MakeFrame(1040, sameDup), MakeFrame(5022, roll), MakeFrame(1040, authP1Hp9), MakeFrame(1026, act2), MakeFrame(5056, cast2), MakeFrame(1040, cr2Plaus9), MakeFrame(5022, roll2), MakeFrame(1016, fin174)), dec174, cat174).MechanicAudit.Mechanics["crane1045"];

                rZ11.SubMatches.TryGetValue("tpAndDamage", out long tdZ11);
                rZ10.SubMatches.TryGetValue("tpAndDamage", out long tdZ10);
                rNull11.SubMatches.TryGetValue("tpAndDamage", out long tdN11);
                rMiss11.SubMatches.TryGetValue("tpAndDamage", out long tdM11);
                rBlk11.SubMatches.TryGetValue("tpAndDamage", out long tdBlk11);
                rCr2Amb.SubMatches.TryGetValue("tpAndDamage", out long tdCr2Amb);
                rCr2Auth.SubMatches.TryGetValue("tpAndDamage", out long tdCr2Auth);
                if (rZ11.Mismatches != 0 || tdZ11 != 2 ||
                    rZ10.Mismatches != 1 || tdZ10 != 1 || !rZ10.Samples[0].Contains("victim=11 ori=10", StringComparison.Ordinal) ||
                    rNull11.Mismatches != 0 || tdN11 != 2 ||
                    rMiss11.Mismatches != 0 || tdM11 != 2 ||
                    rBlk11.Mismatches != 0 || rBlk11.Unresolved != 1 || tdBlk11 != 1 ||
                    rBlkImp.Mismatches != 1 ||
                    rCr2Amb.Mismatches != 0 || rCr2Amb.Unresolved != 2 || tdCr2Amb != 1 ||
                    rCr2Auth.Mismatches != 0 || rCr2Auth.Unresolved != 1 || tdCr2Auth != 2)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 174): R5-F1/F2 failed (z11={rZ11.Mismatches}/{tdZ11}, z10={rZ10.Mismatches}/{tdZ10}, n11={rNull11.Mismatches}/{tdN11}, m11={rMiss11.Mismatches}/{tdM11}, blk11={rBlk11.Mismatches}/{rBlk11.Unresolved}/{tdBlk11}, blkImp={rBlkImp.Mismatches}, cr2Amb={rCr2Amb.Mismatches}/{rCr2Amb.Unresolved}/{tdCr2Amb}, cr2Auth={rCr2Auth.Mismatches}/{rCr2Auth.Unresolved}/{tdCr2Auth}).");
                    return 1;
                }
            }

            // Test 175 (R5-F3, R5-F4): Unrelated HeroBuff heal (77701, no mark removal) after a confirmed lethal 1->3 -3
            // reunion never shifts death verification across combined (B-A / A-B) or split (B|A / A|B) outer packets;
            // explicit OriHp=3 (and legacy CurrHp=0) re-enters the exact lethal-boundary check on 1->3->5 -3 across
            // combined/split/revsplit (earning 0 credits identically to omitted OriHp), while lethal 1->3 -3 with OriHp=3 earns 2.
            {
                var cat175 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":0,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":1,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":1,\"neighbors\":[0]}");
                var dec175 = new StubDecoder();
                var pA9 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 2, BeBornNodeId = 1, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var pB1v = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 4, Hp = 1, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 }, [20008] = new StubBuffInfo { UniqueId = 20008, BuffId = 2000801 } } } };
                var pC9 = new StubUnit { Id = 3, Slot = 2, Hero = new StubHero { HeroId = 102, NodeId = 4, BeBornNodeId = 5, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10473] = new StubBuffInfo { UniqueId = 10473, BuffId = 10470101 } } } };
                var crBoth = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20 } };
                int run175 = dec175.Register(new StubRunning { Room = new StubRoom { Id = 17501, StartTime = 1700017501, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA9, pB1v, pC9 }, Monsters = new List<StubUnit> { crBoth } } });
                int act = dec175.Register(new StubActionStart { PlayerId = 22 }), cast = dec175.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } }), roll = dec175.Register(new StubThrowDice { PlayerId = 22 }), fin175 = dec175.Register(new StubFinish());
                int dieB = dec175.Register(new StubDie { PlayerId = 2 });

                int crCombBA = dec175.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 0, CurrHp = 0, RealHp = 0, ChangeHp = -3, RealChangeHp = -3, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crCombAB = dec175.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 0, CurrHp = 0, RealHp = 0, ChangeHp = -3, RealChangeHp = -3, MaxHp = 11, DamageType = 1 } } } });
                int crSp1B = dec175.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 0, CurrHp = 0, RealHp = 0, ChangeHp = -3, RealChangeHp = -3, MaxHp = 11, DamageType = 1 } } } });
                int crSp2A = dec175.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crRev1A = dec175.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crRev2B = dec175.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 0, CurrHp = 0, RealHp = 0, ChangeHp = -3, RealChangeHp = -3, MaxHp = 11, DamageType = 1 } } } });
                int crExp3Comb = dec175.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 3, CurrHp = 0, RealHp = 0, ChangeHp = -3, RealChangeHp = -3, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int crExp3Sp1B = dec175.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 3, CurrHp = 0, RealHp = 0, ChangeHp = -3, RealChangeHp = -3, MaxHp = 11, DamageType = 1 } } } });
                int crExp3Rev2B = dec175.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 3, CurrHp = 0, RealHp = 0, ChangeHp = -3, RealChangeHp = -3, MaxHp = 11, DamageType = 1 } } } });
                int crLegComb = dec175.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubLegacyHp { PlayerId = 2, OriHp = 0, CurrHp = 0, ChangeHp = -3, MaxHp = 11 } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int re1 = dec175.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 1, CurrHp = 3, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [20008] = new StubBuffInfo { UniqueId = 20008, BuffId = 2000801 } } } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 1, Buff = new StubBuffInfo { UniqueId = 10474, BuffId = 10470101 } } } } });
                int unrelatedHealB = dec175.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 77701 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 3, CurrHp = 5, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } } } });
                int re2 = dec175.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 10474 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 3, CurrHp = 5, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [20008] = new StubBuffInfo { UniqueId = 20008, BuffId = 2000801 } } } } } });

                var rF3BA = ReplayEvaluator.EvaluateBytes("crane1045-175a-ba", ConcatFrames(MakeFrame(1003, run175), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crCombBA), MakeFrame(1115, dieB), MakeFrame(1071, 0), MakeFrame(1040, re1), MakeFrame(1040, unrelatedHealB), MakeFrame(5022, roll), MakeFrame(1016, fin175)), dec175, cat175).MechanicAudit.Mechanics["crane1045"];
                var rF3AB = ReplayEvaluator.EvaluateBytes("crane1045-175a-ab", ConcatFrames(MakeFrame(1003, run175), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crCombAB), MakeFrame(1115, dieB), MakeFrame(1071, 0), MakeFrame(1040, re1), MakeFrame(1040, unrelatedHealB), MakeFrame(5022, roll), MakeFrame(1016, fin175)), dec175, cat175).MechanicAudit.Mechanics["crane1045"];
                var rF3Sp = ReplayEvaluator.EvaluateBytes("crane1045-175a-sp", ConcatFrames(MakeFrame(1003, run175), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crSp1B), MakeFrame(1040, crSp2A), MakeFrame(1115, dieB), MakeFrame(1071, 0), MakeFrame(1040, re1), MakeFrame(1040, unrelatedHealB), MakeFrame(5022, roll), MakeFrame(1016, fin175)), dec175, cat175).MechanicAudit.Mechanics["crane1045"];
                var rF3Rev = ReplayEvaluator.EvaluateBytes("crane1045-175a-rev", ConcatFrames(MakeFrame(1003, run175), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crRev1A), MakeFrame(1040, crRev2B), MakeFrame(1115, dieB), MakeFrame(1071, 0), MakeFrame(1040, re1), MakeFrame(1040, unrelatedHealB), MakeFrame(5022, roll), MakeFrame(1016, fin175)), dec175, cat175).MechanicAudit.Mechanics["crane1045"];
                var rF4Comb = ReplayEvaluator.EvaluateBytes("crane1045-175b-comb", ConcatFrames(MakeFrame(1003, run175), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crExp3Comb), MakeFrame(1115, dieB), MakeFrame(1071, 0), MakeFrame(1040, re1), MakeFrame(1040, re2), MakeFrame(5022, roll), MakeFrame(1016, fin175)), dec175, cat175).MechanicAudit.Mechanics["crane1045"];
                var rF4Sp = ReplayEvaluator.EvaluateBytes("crane1045-175b-sp", ConcatFrames(MakeFrame(1003, run175), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crExp3Sp1B), MakeFrame(1040, crSp2A), MakeFrame(1115, dieB), MakeFrame(1071, 0), MakeFrame(1040, re1), MakeFrame(1040, re2), MakeFrame(5022, roll), MakeFrame(1016, fin175)), dec175, cat175).MechanicAudit.Mechanics["crane1045"];
                var rF4Rev = ReplayEvaluator.EvaluateBytes("crane1045-175b-rev", ConcatFrames(MakeFrame(1003, run175), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crRev1A), MakeFrame(1040, crExp3Rev2B), MakeFrame(1115, dieB), MakeFrame(1071, 0), MakeFrame(1040, re1), MakeFrame(1040, re2), MakeFrame(5022, roll), MakeFrame(1016, fin175)), dec175, cat175).MechanicAudit.Mechanics["crane1045"];
                var rF4Lethal = ReplayEvaluator.EvaluateBytes("crane1045-175b-lethal", ConcatFrames(MakeFrame(1003, run175), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crExp3Comb), MakeFrame(1115, dieB), MakeFrame(1071, 0), MakeFrame(1040, re1), MakeFrame(5022, roll), MakeFrame(1016, fin175)), dec175, cat175).MechanicAudit.Mechanics["crane1045"];
                var rF4Leg = ReplayEvaluator.EvaluateBytes("crane1045-175b-leg", ConcatFrames(MakeFrame(1003, run175), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crLegComb), MakeFrame(1115, dieB), MakeFrame(1071, 0), MakeFrame(1040, re1), MakeFrame(1040, re2), MakeFrame(5022, roll), MakeFrame(1016, fin175)), dec175, cat175).MechanicAudit.Mechanics["crane1045"];

                rF3BA.SubMatches.TryGetValue("tpAndDamage", out long td3BA);
                rF3AB.SubMatches.TryGetValue("tpAndDamage", out long td3AB);
                rF3Sp.SubMatches.TryGetValue("tpAndDamage", out long td3Sp);
                rF3Rev.SubMatches.TryGetValue("tpAndDamage", out long td3Rev);
                rF4Comb.SubMatches.TryGetValue("tpAndDamage", out long td4Comb);
                rF4Sp.SubMatches.TryGetValue("tpAndDamage", out long td4Sp);
                rF4Rev.SubMatches.TryGetValue("tpAndDamage", out long td4Rev);
                rF4Lethal.SubMatches.TryGetValue("tpAndDamage", out long td4Lethal);
                rF4Leg.SubMatches.TryGetValue("tpAndDamage", out long td4Leg);
                if (rF3BA.Mismatches != 0 || td3BA != 2 ||
                    rF3AB.Mismatches != 0 || td3AB != 2 ||
                    rF3Sp.Mismatches != 0 || td3Sp != 2 ||
                    rF3Rev.Mismatches != 0 || td3Rev != 2 ||
                    rF4Comb.Mismatches != 2 || td4Comb != 0 ||
                    rF4Sp.Mismatches != 2 || td4Sp != 0 ||
                    rF4Rev.Mismatches != 2 || td4Rev != 0 ||
                    rF4Lethal.Mismatches != 0 || td4Lethal != 2 ||
                    rF4Leg.Mismatches != 1 || td4Leg != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 175): R5-F3/F4 failed (f3={td3BA}/{td3AB}/{td3Sp}/{td3Rev}, f4={rF4Comb.Mismatches}:{td4Comb}/{rF4Sp.Mismatches}:{td4Sp}/{rF4Rev.Mismatches}:{td4Rev}/lethal={rF4Lethal.Mismatches}:{td4Lethal}/leg={rF4Leg.Mismatches}:{td4Leg}).");
                    return 1;
                }
            }

            // Test 176 (R5-F5, R5-F6, R5-F7, R5-F11): Splitting immediately after A's heal (or 4-way) preserves both
            // credits; split duplicate of incomplete partner B's cap-clamped heal (contiguous or non-contiguous) revokes
            // partner corroboration; split same-reunion cap-only 22 under UID 10471 (contiguous or non-contiguous) matches
            // combined Whetstone damage; incomplete partner B's explicit Op=2 removal under its own UID 10472 credits A.
            {
                var cat176 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":0,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":1,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":0,\"neighbors\":[0]}");
                var dec176 = new StubDecoder();
                var pA9 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 2, BeBornNodeId = 1, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var pA10 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 2, BeBornNodeId = 1, Hp = 10, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var pAWhet8 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 2, BeBornNodeId = 1, Hp = 8, MaxHp = 11, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 }, [50082] = new StubBuffInfo { UniqueId = 50082, BuffId = MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082 } } } };
                var pB9 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 4, Hp = 9, MaxHp = 11, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var pBInc9 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 1, BeBornNodeId = 4, Hp = 9, MaxHp = 11, Buffs = null } };
                var crBoth = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20 } };
                var crOne = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 2, BackNodeId = -1, FrontNodeIds = new[] { 3 }, Hp = 20, MaxHp = 20 } };
                int runF5 = dec176.Register(new StubRunning { Room = new StubRoom { Id = 17601, StartTime = 1700017601, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA9, pB9 }, Monsters = new List<StubUnit> { crBoth } } });
                int runInc = dec176.Register(new StubRunning { Room = new StubRoom { Id = 17602, StartTime = 1700017602, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pA10, pBInc9 }, Monsters = new List<StubUnit> { crOne } } });
                int runF7 = dec176.Register(new StubRunning { Room = new StubRoom { Id = 17603, StartTime = 1700017603, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { pAWhet8, pB9 }, Monsters = new List<StubUnit> { crOne } } });
                int act = dec176.Register(new StubActionStart { PlayerId = 22 }), cast = dec176.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } }), roll = dec176.Register(new StubThrowDice { PlayerId = 22 }), fin176 = dec176.Register(new StubFinish());

                int crAB = dec176.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 4 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int reHealAOnly = dec176.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } } } });
                int reRestAfterHealA = dec176.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } } });
                int reRemAOnly = dec176.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } } });
                int reHealBOnly = dec176.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } } } });
                int reRemBOnly = dec176.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } } });

                int crOne11 = dec176.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int reF6CombDup = dec176.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, MaxHp = 10 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 10, ChangeHp = 2, RealChangeHp = 2, MaxHp = 0, DamageType = 8 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 10, ChangeHp = 2, RealChangeHp = 2, MaxHp = 0, DamageType = 8 } } } });
                int reF6First = dec176.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, MaxHp = 10 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 10, ChangeHp = 2, RealChangeHp = 2, MaxHp = 0, DamageType = 8 } } } });
                int reF6DupB = dec176.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 10, ChangeHp = 2, RealChangeHp = 2, MaxHp = 0, DamageType = 8 } } } });
                int neuA11 = dec176.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 0, Id = 0 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, RealHp = 11 } } } });

                int crWhet1 = dec176.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 9, ChangeHp = -1, RealChangeHp = -1, MaxHp = 0, DamageType = 1 } } } });
                int crWhet2 = dec176.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 1 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 0, DamageType = 1 } } } });
                int reF7Comb = dec176.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 8, CurrHp = 10, ChangeHp = 2, RealChangeHp = 2, MaxHp = 0, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [50082] = new StubBuffInfo { UniqueId = 50082, BuffId = MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082 } } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, MaxHp = 22 } } } });
                int reF7Heal = dec176.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 8, CurrHp = 10, ChangeHp = 2, RealChangeHp = 2, MaxHp = 0, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [50082] = new StubBuffInfo { UniqueId = 50082, BuffId = MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082 } } } } } });
                int reF7CapSameUid = dec176.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, MaxHp = 22 } } } });
                int reF7PartnerB = dec176.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 10472 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } } });

                int reF11A = dec176.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 2, Buff = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } } });
                int reF11BOwnNoOp2 = dec176.Register(new StubAttr { PlayerId = 2, Cause = new StubCause { S = 7, Id = 10472 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 9, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } } } });

                var rF5Sp = ReplayEvaluator.EvaluateBytes("crane1045-176a-sp", ConcatFrames(MakeFrame(1003, runF5), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crAB), MakeFrame(1040, reHealAOnly), MakeFrame(1040, reRestAfterHealA), MakeFrame(5022, roll), MakeFrame(1016, fin176)), dec176, cat176).MechanicAudit.Mechanics["crane1045"];
                var rF5Four = ReplayEvaluator.EvaluateBytes("crane1045-176a-4way", ConcatFrames(MakeFrame(1003, runF5), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crAB), MakeFrame(1040, reHealAOnly), MakeFrame(1040, reRemAOnly), MakeFrame(1040, reHealBOnly), MakeFrame(1040, reRemBOnly), MakeFrame(5022, roll), MakeFrame(1016, fin176)), dec176, cat176).MechanicAudit.Mechanics["crane1045"];
                var rF6Comb = ReplayEvaluator.EvaluateBytes("crane1045-176b-comb", ConcatFrames(MakeFrame(1003, runInc), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crOne11), MakeFrame(1040, reF6CombDup), MakeFrame(5022, roll), MakeFrame(1016, fin176)), dec176, cat176).MechanicAudit.Mechanics["crane1045"];
                var rF6Contig = ReplayEvaluator.EvaluateBytes("crane1045-176b-contig", ConcatFrames(MakeFrame(1003, runInc), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crOne11), MakeFrame(1040, reF6First), MakeFrame(1040, reF6DupB), MakeFrame(5022, roll), MakeFrame(1016, fin176)), dec176, cat176).MechanicAudit.Mechanics["crane1045"];
                var rF6NonCont = ReplayEvaluator.EvaluateBytes("crane1045-176b-noncont", ConcatFrames(MakeFrame(1003, runInc), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crOne11), MakeFrame(1040, reF6First), MakeFrame(1040, neuA11), MakeFrame(1040, reF6DupB), MakeFrame(5022, roll), MakeFrame(1016, fin176)), dec176, cat176).MechanicAudit.Mechanics["crane1045"];
                var rF7Comb1 = ReplayEvaluator.EvaluateBytes("crane1045-176c-comb1", ConcatFrames(MakeFrame(1003, runF7), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crWhet1), MakeFrame(1040, reF7Comb), MakeFrame(5022, roll), MakeFrame(1016, fin176)), dec176, cat176).MechanicAudit.Mechanics["crane1045"];
                var rF7Sp1 = ReplayEvaluator.EvaluateBytes("crane1045-176c-sp1", ConcatFrames(MakeFrame(1003, runF7), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crWhet1), MakeFrame(1040, reF7Heal), MakeFrame(1040, reF7CapSameUid), MakeFrame(5022, roll), MakeFrame(1016, fin176)), dec176, cat176).MechanicAudit.Mechanics["crane1045"];
                var rF7Sp2 = ReplayEvaluator.EvaluateBytes("crane1045-176c-sp2", ConcatFrames(MakeFrame(1003, runF7), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crWhet2), MakeFrame(1040, reF7Heal), MakeFrame(1040, reF7CapSameUid), MakeFrame(5022, roll), MakeFrame(1016, fin176)), dec176, cat176).MechanicAudit.Mechanics["crane1045"];
                var rF7NonCont1 = ReplayEvaluator.EvaluateBytes("crane1045-176c-nc1", ConcatFrames(MakeFrame(1003, runF7), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crWhet1), MakeFrame(1040, reF7Heal), MakeFrame(1040, reF7PartnerB), MakeFrame(1040, reF7CapSameUid), MakeFrame(5022, roll), MakeFrame(1016, fin176)), dec176, cat176).MechanicAudit.Mechanics["crane1045"];
                var rF11Own = ReplayEvaluator.EvaluateBytes("crane1045-176d-own", ConcatFrames(MakeFrame(1003, runInc), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crOne11), MakeFrame(1040, reF11A), MakeFrame(1040, reF7PartnerB), MakeFrame(5022, roll), MakeFrame(1016, fin176)), dec176, cat176).MechanicAudit.Mechanics["crane1045"];
                var rF11NoOp2 = ReplayEvaluator.EvaluateBytes("crane1045-176d-noop2", ConcatFrames(MakeFrame(1003, runInc), MakeFrame(1026, act), MakeFrame(5056, cast), MakeFrame(1040, crOne11), MakeFrame(1040, reF11A), MakeFrame(1040, reF11BOwnNoOp2), MakeFrame(5022, roll), MakeFrame(1016, fin176)), dec176, cat176).MechanicAudit.Mechanics["crane1045"];

                rF5Sp.SubMatches.TryGetValue("tpAndDamage", out long td5Sp);
                rF5Four.SubMatches.TryGetValue("tpAndDamage", out long td5Four);
                rF6Comb.SubMatches.TryGetValue("tpAndDamage", out long td6Comb);
                rF6Contig.SubMatches.TryGetValue("tpAndDamage", out long td6Contig);
                rF6NonCont.SubMatches.TryGetValue("tpAndDamage", out long td6NonCont);
                rF7Comb1.SubMatches.TryGetValue("tpAndDamage", out long td7Comb1);
                rF7Sp1.SubMatches.TryGetValue("tpAndDamage", out long td7Sp1);
                rF7Sp2.SubMatches.TryGetValue("tpAndDamage", out long td7Sp2);
                rF7NonCont1.SubMatches.TryGetValue("tpAndDamage", out long td7Nc1);
                rF11Own.SubMatches.TryGetValue("tpAndDamage", out long td11Own);
                rF11NoOp2.SubMatches.TryGetValue("tpAndDamage", out long td11NoOp2);
                if (rF5Sp.Mismatches != 0 || td5Sp != 2 ||
                    rF5Four.Mismatches != 0 || td5Four != 2 ||
                    rF6Comb.Mismatches != 0 || rF6Comb.Unresolved != 1 || td6Comb != 0 ||
                    rF6Contig.Mismatches != 0 || rF6Contig.Unresolved != 1 || td6Contig != 0 ||
                    rF6NonCont.Mismatches != 0 || rF6NonCont.Unresolved != 1 || td6NonCont != 0 ||
                    rF7Comb1.Mismatches != 0 || td7Comb1 != 1 ||
                    rF7Sp1.Mismatches != 0 || td7Sp1 != 1 ||
                    rF7Sp2.Mismatches != 1 || td7Sp2 != 0 ||
                    rF7NonCont1.Mismatches != 0 || td7Nc1 != 1 ||
                    rF11Own.Mismatches != 0 || td11Own != 1 ||
                    rF11NoOp2.Mismatches != 0 || rF11NoOp2.Unresolved != 1 || td11NoOp2 != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 176): R5-F5/F6/F7/F11 failed (f5={td5Sp}/{td5Four}, f6={rF6Comb.Unresolved}:{td6Comb}/{rF6Contig.Unresolved}:{td6Contig}/{rF6NonCont.Unresolved}:{td6NonCont}, f7={td7Comb1}/{td7Sp1}/{rF7Sp2.Mismatches}:{td7Sp2}/{td7Nc1}, f11={td11Own}/{rF11NoOp2.Unresolved}:{td11NoOp2}).");
                    return 1;
                }
            }

            // Test 177 (R5-F8, R5-F9, R5-F10, R5-F12): Gate 5 delta-only Whetstone hit (-2) tests surviving pre-hit HPs
            // (Unresolved under ambiguity, hitMatch=3 with authHp9, Mismatch on impossible -3); pre-hit HP > cap (12 > 11)
            // mismatches for both omitted & explicit OriHp; Loudmouth MaxHp=22 receipt matches consistently whether
            // authHp9 precedes 1026 or follows 5056; deferred 1096 queued before duplicate clears ambiguity at 5028 arrival.
            {
                var cat177 = BuildTestCatalog(82015,
                    "{\"id\":0,\"land_type\":1,\"neighbors\":[1]}," +
                    "{\"id\":1,\"land_type\":0,\"neighbors\":[2]}," +
                    "{\"id\":2,\"land_type\":0,\"neighbors\":[3]}," +
                    "{\"id\":3,\"land_type\":0,\"neighbors\":[4]}," +
                    "{\"id\":4,\"land_type\":1,\"neighbors\":[5]}," +
                    "{\"id\":5,\"land_type\":1,\"neighbors\":[0]}");
                var dec177 = new StubDecoder();
                var p1 = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Cards = null, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 } } } };
                var p1Whet = new StubUnit { Id = 1, Slot = 0, Hero = new StubHero { HeroId = 112, NodeId = 1, BeBornNodeId = 0, Hp = 10, MaxHp = 11, Cards = null, Buffs = new Dictionary<int, object> { [10471] = new StubBuffInfo { UniqueId = 10471, BuffId = 10470101 }, [50082] = new StubBuffInfo { UniqueId = 50082, BuffId = MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082 } } } };
                var p2 = new StubUnit { Id = 2, Slot = 1, Hero = new StubHero { HeroId = 101, NodeId = 0, BeBornNodeId = 4, Hp = 8, MaxHp = 11, Cards = new List<int> { 1, 2, 3, 4 }, Buffs = new Dictionary<int, object> { [10472] = new StubBuffInfo { UniqueId = 10472, BuffId = 10470101 } } } };
                var p3 = new StubUnit { Id = 3, Slot = 2, Hero = new StubHero { HeroId = 102, NodeId = 5, BeBornNodeId = 5, Hp = 10, MaxHp = 11, Cards = new List<int> { 1, 2, 3, 4 }, Buffs = new Dictionary<int, object>() } };
                var cr1 = new StubUnit { Id = 22, Hero = new StubHero { HeroId = 1045, MonsterType = 11, NodeId = 1, BackNodeId = -1, FrontNodeIds = new[] { 2 }, Hp = 20, MaxHp = 20 } };
                var halb = new StubUnit { Id = 30, Hero = new StubHero { HeroId = 1010, MonsterType = 11, NodeId = 0, BackNodeId = -1, FrontNodeIds = new[] { 1 }, Hp = 20, MaxHp = 20, SkillCds = new Dictionary<int, int> { [101001] = 0 } } };
                var loud = new StubUnit { Id = 32, Hero = new StubHero { HeroId = 1031, MonsterType = 11, NodeId = 5, BackNodeId = -1, FrontNodeIds = new[] { 0 }, Hp = 20, MaxHp = 20, SkillCds = new Dictionary<int, int> { [103101] = 0 } } };
                int runWhet = dec177.Register(new StubRunning { Room = new StubRoom { Id = 17701, StartTime = 1700017701, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1Whet, p2, p3 }, Monsters = new List<StubUnit> { cr1, loud } } });
                int runHalb = dec177.Register(new StubRunning { Room = new StubRoom { Id = 17702, StartTime = 1700017702, MapId = 82015, Difficulty = 2, MapDifficultyId = 82015, Round = 9, Players = new List<StubUnit> { p1, p2, p3 }, Monsters = new List<StubUnit> { cr1, halb } } });
                int actCr = dec177.Register(new StubActionStart { PlayerId = 22 }), castCr = dec177.Register(new StubUseEffectCard { PlayerId = 22, UseSkill = true, SkillId = 104501, SkillCds = new Dictionary<int, int> { [104501] = 2 } }), rollCr = dec177.Register(new StubThrowDice { PlayerId = 22, MovePoint = 1 });
                int crAttr = dec177.Register(new StubAttr { PlayerId = 22, Cause = new StubCause { S = 1, Id = 104501 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Place = new StubPlace { Place = new StubPlaceInner { NodeId = 0 } } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 11, CurrHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int sameDup = dec177.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                int sameDupWhet = dec177.Register(new StubAttr { PlayerId = 1, Cause = new StubCause { S = 7, Id = 10471 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 10, CurrHp = 11, ChangeHp = 2, RealChangeHp = 2, MaxHp = 11, DamageType = 8 } }, new StubEffect { PlayerId = 1, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object> { [50082] = new StubBuffInfo { UniqueId = 50082, BuffId = MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082 } } } }, new StubEffect { PlayerId = 2, Buff = new StubBuffOp { Op = 0, Buffs = new Dictionary<long, object>() } } } });
                var authHp9Obj = new StubAttr { PlayerId = 1, Cause = new StubCause { S = 0, Id = 0 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 9, RealHp = 9, ChangeHp = 0, RealChangeHp = 0, MaxHp = 11 } } } };
                int authHp9 = dec177.Register(authHp9Obj);
                int sm1096Tile2 = dec177.Register(new StubSkillMoveEffect { PlayerId = 22, EffectData = new Dictionary<int, StubMoveEffectBucket> { [2] = new StubMoveEffectBucket { Effects = new List<StubAttr> { authHp9Obj } } } });
                int moveCr1to2 = dec177.Register(new StubMove { PlayerId = 22, NodeIds = new[] { 1, 2 }, End = false });
                int actL = dec177.Register(new StubActionStart { PlayerId = 32 }), castL = dec177.Register(new StubUseEffectCard { PlayerId = 32, UseSkill = true, SkillId = 103101, SkillCds = new Dictionary<int, int> { [103101] = 2 } }), rollL = dec177.Register(new StubThrowDice { PlayerId = 32 });
                int loudDelta2 = dec177.Register(new StubAttr { PlayerId = 32, Cause = new StubCause { S = 1, Id = 103101 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 0, CurrHp = 0, RealHp = 0, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int loudDelta3 = dec177.Register(new StubAttr { PlayerId = 32, Cause = new StubCause { S = 1, Id = 103101 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 0, CurrHp = 0, RealHp = 0, ChangeHp = -3, RealChangeHp = -3, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int loudOverCapOmit = dec177.Register(new StubAttr { PlayerId = 32, Cause = new StubCause { S = 1, Id = 103101 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 0, CurrHp = 10, RealHp = 10, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int loudOverCapExp12 = dec177.Register(new StubAttr { PlayerId = 32, Cause = new StubCause { S = 1, Id = 103101 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 12, CurrHp = 10, RealHp = 10, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int loudCapOk11 = dec177.Register(new StubAttr { PlayerId = 32, Cause = new StubCause { S = 1, Id = 103101 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 0, CurrHp = 9, RealHp = 9, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int loudWhetCap22 = dec177.Register(new StubAttr { PlayerId = 32, Cause = new StubCause { S = 1, Id = 103101 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 8, RealHp = 8, ChangeHp = -1, RealChangeHp = -1, MaxHp = 22, DamageType = 1 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int loudWhetCap11 = dec177.Register(new StubAttr { PlayerId = 32, Cause = new StubCause { S = 1, Id = 103101 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 1, Hp = new StubHp { PlayerId = 1, OriHp = 9, CurrHp = 8, RealHp = 8, ChangeHp = -1, RealChangeHp = -1, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 2, Hp = new StubHp { PlayerId = 2, OriHp = 8, CurrHp = 6, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } }, new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int actH = dec177.Register(new StubActionStart { PlayerId = 30 }), castH = dec177.Register(new StubUseEffectCard { PlayerId = 30, UseSkill = true, SkillId = 101001, SkillCds = new Dictionary<int, int> { [101001] = 2 } }), rollH = dec177.Register(new StubThrowDice { PlayerId = 30 });
                int hitHP3 = dec177.Register(new StubAttr { PlayerId = 30, Cause = new StubCause { S = 1, Id = 101001 }, EffectDatas = new List<StubEffect> { new StubEffect { PlayerId = 3, Hp = new StubHp { PlayerId = 3, OriHp = 10, CurrHp = 8, ChangeHp = -2, RealChangeHp = -2, MaxHp = 11, DamageType = 1 } } } });
                int fin177 = dec177.Register(new StubFinish());

                var dF8Amb = ReplayEvaluator.EvaluateBytes("crane1045-177a-amb", ConcatFrames(MakeFrame(1003, runWhet), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDupWhet), MakeFrame(5022, rollCr), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, loudDelta2), MakeFrame(5022, rollL), MakeFrame(1016, fin177)), dec177, cat177).DirectDamageAudit.Skills["loudmouth1031"];
                var dF8Auth = ReplayEvaluator.EvaluateBytes("crane1045-177a-auth", ConcatFrames(MakeFrame(1003, runWhet), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDupWhet), MakeFrame(5022, rollCr), MakeFrame(1040, authHp9), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, loudDelta2), MakeFrame(5022, rollL), MakeFrame(1016, fin177)), dec177, cat177).DirectDamageAudit.Skills["loudmouth1031"];
                var dF8Imp = ReplayEvaluator.EvaluateBytes("crane1045-177a-imp", ConcatFrames(MakeFrame(1003, runWhet), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDupWhet), MakeFrame(5022, rollCr), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, loudDelta3), MakeFrame(5022, rollL), MakeFrame(1016, fin177)), dec177, cat177).DirectDamageAudit.Skills["loudmouth1031"];
                var dF9Omit = ReplayEvaluator.EvaluateBytes("crane1045-177b-omit", ConcatFrames(MakeFrame(1003, runWhet), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDupWhet), MakeFrame(5022, rollCr), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, loudOverCapOmit), MakeFrame(5022, rollL), MakeFrame(1016, fin177)), dec177, cat177).DirectDamageAudit.Skills["loudmouth1031"];
                var dF9Exp = ReplayEvaluator.EvaluateBytes("crane1045-177b-exp12", ConcatFrames(MakeFrame(1003, runWhet), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDupWhet), MakeFrame(5022, rollCr), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, loudOverCapExp12), MakeFrame(5022, rollL), MakeFrame(1016, fin177)), dec177, cat177).DirectDamageAudit.Skills["loudmouth1031"];
                var dF9Ok11 = ReplayEvaluator.EvaluateBytes("crane1045-177b-ok11", ConcatFrames(MakeFrame(1003, runWhet), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDupWhet), MakeFrame(5022, rollCr), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, loudCapOk11), MakeFrame(5022, rollL), MakeFrame(1016, fin177)), dec177, cat177).DirectDamageAudit.Skills["loudmouth1031"];
                var dF10Pre22 = ReplayEvaluator.EvaluateBytes("crane1045-177c-pre22", ConcatFrames(MakeFrame(1003, runWhet), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDupWhet), MakeFrame(5022, rollCr), MakeFrame(1040, authHp9), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, loudWhetCap22), MakeFrame(5022, rollL), MakeFrame(1016, fin177)), dec177, cat177).DirectDamageAudit.Skills["loudmouth1031"];
                var dF10Post22 = ReplayEvaluator.EvaluateBytes("crane1045-177c-post22", ConcatFrames(MakeFrame(1003, runWhet), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDupWhet), MakeFrame(5022, rollCr), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, authHp9), MakeFrame(1040, loudWhetCap22), MakeFrame(5022, rollL), MakeFrame(1016, fin177)), dec177, cat177).DirectDamageAudit.Skills["loudmouth1031"];
                var dF10Pre11 = ReplayEvaluator.EvaluateBytes("crane1045-177c-pre11", ConcatFrames(MakeFrame(1003, runWhet), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDupWhet), MakeFrame(5022, rollCr), MakeFrame(1040, authHp9), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, loudWhetCap11), MakeFrame(5022, rollL), MakeFrame(1016, fin177)), dec177, cat177).DirectDamageAudit.Skills["loudmouth1031"];
                var dF10Post11 = ReplayEvaluator.EvaluateBytes("crane1045-177c-post11", ConcatFrames(MakeFrame(1003, runWhet), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDupWhet), MakeFrame(5022, rollCr), MakeFrame(1026, actL), MakeFrame(5056, castL), MakeFrame(1040, authHp9), MakeFrame(1040, loudWhetCap11), MakeFrame(5022, rollL), MakeFrame(1016, fin177)), dec177, cat177).DirectDamageAudit.Skills["loudmouth1031"];
                var dF12PreQ = ReplayEvaluator.EvaluateBytes("crane1045-177d-preq", ConcatFrames(MakeFrame(1003, runHalb), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1096, sm1096Tile2), MakeFrame(1040, crAttr), MakeFrame(1040, sameDup), MakeFrame(5022, rollCr), MakeFrame(5028, moveCr1to2), MakeFrame(1026, actH), MakeFrame(5056, castH), MakeFrame(1040, hitHP3), MakeFrame(5022, rollH), MakeFrame(1016, fin177)), dec177, cat177).DirectDamageAudit.Skills["halberd1010"];
                var dF12PostQ = ReplayEvaluator.EvaluateBytes("crane1045-177d-postq", ConcatFrames(MakeFrame(1003, runHalb), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1040, crAttr), MakeFrame(1040, sameDup), MakeFrame(1096, sm1096Tile2), MakeFrame(5022, rollCr), MakeFrame(5028, moveCr1to2), MakeFrame(1026, actH), MakeFrame(5056, castH), MakeFrame(1040, hitHP3), MakeFrame(5022, rollH), MakeFrame(1016, fin177)), dec177, cat177).DirectDamageAudit.Skills["halberd1010"];
                var dF12NoMove = ReplayEvaluator.EvaluateBytes("crane1045-177d-nomove", ConcatFrames(MakeFrame(1003, runHalb), MakeFrame(1026, actCr), MakeFrame(5056, castCr), MakeFrame(1096, sm1096Tile2), MakeFrame(1040, crAttr), MakeFrame(1040, sameDup), MakeFrame(5022, rollCr), MakeFrame(1026, actH), MakeFrame(5056, castH), MakeFrame(1040, hitHP3), MakeFrame(5022, rollH), MakeFrame(1016, fin177)), dec177, cat177).DirectDamageAudit.Skills["halberd1010"];

                dF8Auth.SubMatches.TryGetValue("hitMatch", out long hm8Auth);
                dF10Pre22.SubMatches.TryGetValue("hitMatch", out long hm10Pre22);
                dF10Post22.SubMatches.TryGetValue("hitMatch", out long hm10Post22);
                dF12PreQ.SubMatches.TryGetValue("hitMatch", out long hm12PreQ);
                dF12PostQ.SubMatches.TryGetValue("hitMatch", out long hm12PostQ);
                dF12NoMove.SubMatches.TryGetValue("hitMatch", out long hm12NoMove);
                if (dF8Amb.Mismatches != 0 || dF8Amb.Unresolved != 1 ||
                    dF8Auth.Mismatches != 0 || hm8Auth != 3 ||
                    dF8Imp.Mismatches != 1 ||
                    dF9Omit.Mismatches != 1 ||
                    dF9Exp.Mismatches != 1 ||
                    dF9Ok11.Mismatches != 0 || dF9Ok11.Unresolved != 1 ||
                    dF10Pre22.Mismatches != 0 || hm10Pre22 != 3 ||
                    dF10Post22.Mismatches != 0 || hm10Post22 != 3 ||
                    dF10Pre11.Mismatches != 1 || dF10Post11.Mismatches != 1 ||
                    dF12PreQ.Mismatches != 0 || hm12PreQ != 1 ||
                    dF12PostQ.Mismatches != 0 || hm12PostQ != 1 ||
                    dF12NoMove.Mismatches != 0 || dF12NoMove.Unresolved != 1 || hm12NoMove != 0)
                {
                    Console.Error.WriteLine($"SELF-TEST FAILED (Test 177): R5-F8/F9/F10/F12 failed (f8={dF8Amb.Mismatches}:{dF8Amb.Unresolved}/{hm8Auth}/{dF8Imp.Mismatches}, f9={dF9Omit.Mismatches}/{dF9Exp.Mismatches}/{dF9Ok11.Unresolved}, f10={hm10Pre22}/{hm10Post22}/{dF10Pre11.Mismatches}/{dF10Post11.Mismatches}, f12={hm12PreQ}/{hm12PostQ}/{dF12NoMove.Unresolved}:{hm12NoMove}).");
                    return 1;
                }
            }

            Console.WriteLine("ReplayCertifier self-tests PASSED (177/177).");
            return 0;
        }
    }
}
