using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace MonsterPathPredictor.ReplayCertifier
{
    internal sealed class CliOptions
    {
        public bool SelfTest;
        public string ProtocolDir;
        public List<string> MapFiles = new();
        public string CorpusFile;
        public string CacheDir;
        public string CdnBase = "https://sereplaycn.feimogames.com/prod/";
        public string JsonOut;
        public string MdOut;
        public int Concurrency = 24;
        public int Limit;
        public bool SaveCache;
        public bool Offline;
        public GateThresholds Thresholds = new();
    }

    internal static class Program
    {
        private const string UsageText =
            "Usage: ReplayCertifier --protocol-dir <dir> --maps <maps.json> [--maps <extra.json>] [--corpus <ids.txt>] [--cache-dir <dir>] [--save-cache] [--offline] [--strict-all-gates] [--concurrency 24] [--limit N] [--json-out report.json] [--md-out report.md] | --self-test";

        public static bool TryParseArgs(string[] args, out CliOptions opts, out string error)
        {
            opts = new CliOptions();
            error = null;
            if (args == null || args.Length == 0)
            {
                error = UsageText;
                return false;
            }

            string parseErr = null;
            for (int i = 0; i < args.Length; i++)
            {
                string tok = args[i];
                if (string.Equals(tok, "--self-test", StringComparison.OrdinalIgnoreCase))
                {
                    opts.SelfTest = true;
                    continue;
                }
                if (string.Equals(tok, "--save-cache", StringComparison.OrdinalIgnoreCase))
                {
                    opts.SaveCache = true;
                    continue;
                }
                if (string.Equals(tok, "--offline", StringComparison.OrdinalIgnoreCase))
                {
                    opts.Offline = true;
                    continue;
                }
                if (string.Equals(tok, "--strict-all-gates", StringComparison.OrdinalIgnoreCase))
                {
                    opts.Thresholds.RequireAllGates = true;
                    continue;
                }

                string ReadValue(string optName)
                {
                    if (i + 1 >= args.Length)
                    {
                        parseErr = $"ERROR: Option {optName} requires a non-empty value.";
                        return null;
                    }
                    string val = args[++i];
                    if (string.IsNullOrWhiteSpace(val) || val.StartsWith("--", StringComparison.Ordinal))
                    {
                        parseErr = $"ERROR: Option {optName} requires a non-empty value (got \"{val}\").";
                        return null;
                    }
                    return val;
                }

                if (string.Equals(tok, "--protocol-dir", StringComparison.OrdinalIgnoreCase))
                {
                    opts.ProtocolDir = ReadValue(tok);
                    if (parseErr != null) { error = parseErr; return false; }
                }
                else if (string.Equals(tok, "--maps", StringComparison.OrdinalIgnoreCase))
                {
                    string mf = ReadValue(tok);
                    if (parseErr != null) { error = parseErr; return false; }
                    opts.MapFiles.Add(mf);
                }
                else if (string.Equals(tok, "--corpus", StringComparison.OrdinalIgnoreCase))
                {
                    opts.CorpusFile = ReadValue(tok);
                    if (parseErr != null) { error = parseErr; return false; }
                }
                else if (string.Equals(tok, "--cache-dir", StringComparison.OrdinalIgnoreCase))
                {
                    opts.CacheDir = ReadValue(tok);
                    if (parseErr != null) { error = parseErr; return false; }
                }
                else if (string.Equals(tok, "--cdn", StringComparison.OrdinalIgnoreCase))
                {
                    opts.CdnBase = ReadValue(tok);
                    if (parseErr != null) { error = parseErr; return false; }
                }
                else if (string.Equals(tok, "--json-out", StringComparison.OrdinalIgnoreCase))
                {
                    opts.JsonOut = ReadValue(tok);
                    if (parseErr != null) { error = parseErr; return false; }
                }
                else if (string.Equals(tok, "--md-out", StringComparison.OrdinalIgnoreCase))
                {
                    opts.MdOut = ReadValue(tok);
                    if (parseErr != null) { error = parseErr; return false; }
                }
                else if (string.Equals(tok, "--concurrency", StringComparison.OrdinalIgnoreCase))
                {
                    string v = ReadValue(tok);
                    if (parseErr != null) { error = parseErr; return false; }
                    if (!int.TryParse(v, out int c)) { error = $"ERROR: Invalid integer for {tok}: \"{v}\""; return false; }
                    opts.Concurrency = Math.Clamp(c, 1, 64);
                }
                else if (string.Equals(tok, "--limit", StringComparison.OrdinalIgnoreCase))
                {
                    string v = ReadValue(tok);
                    if (parseErr != null) { error = parseErr; return false; }
                    if (!int.TryParse(v, out int lim) || lim < 0) { error = $"ERROR: Invalid non-negative integer for {tok}: \"{v}\""; return false; }
                    opts.Limit = lim;
                }
                else if (string.Equals(tok, "--min-det-accuracy", StringComparison.OrdinalIgnoreCase))
                {
                    string v = ReadValue(tok);
                    if (parseErr != null) { error = parseErr; return false; }
                    if (!double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) || !double.IsFinite(d) || d < 0.0 || d > 1.0)
                    {
                        error = $"ERROR: Invalid probability in [0, 1] for {tok}: \"{v}\"";
                        return false;
                    }
                    opts.Thresholds.MinDetAccuracy = d;
                }
                else if (string.Equals(tok, "--min-thief-accuracy", StringComparison.OrdinalIgnoreCase))
                {
                    string v = ReadValue(tok);
                    if (parseErr != null) { error = parseErr; return false; }
                    if (!double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) || !double.IsFinite(d) || d < 0.0 || d > 1.0)
                    {
                        error = $"ERROR: Invalid probability in [0, 1] for {tok}: \"{v}\"";
                        return false;
                    }
                    opts.Thresholds.MinThiefAccuracy = d;
                }
                else if (string.Equals(tok, "--max-abs-z", StringComparison.OrdinalIgnoreCase))
                {
                    string v = ReadValue(tok);
                    if (parseErr != null) { error = parseErr; return false; }
                    if (!double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) || !double.IsFinite(d) || d < 0.0)
                    {
                        error = $"ERROR: Invalid non-negative finite number for {tok}: \"{v}\"";
                        return false;
                    }
                    opts.Thresholds.MaxAbsZ = d;
                }
                else if (string.Equals(tok, "--min-aggro-samples", StringComparison.OrdinalIgnoreCase))
                {
                    string v = ReadValue(tok);
                    if (parseErr != null) { error = parseErr; return false; }
                    if (!long.TryParse(v, out long n) || n < 0) { error = $"ERROR: Invalid integer for {tok}: \"{v}\""; return false; }
                    opts.Thresholds.MinAggroSamples = n;
                }
                else if (string.Equals(tok, "--min-thief-samples", StringComparison.OrdinalIgnoreCase))
                {
                    string v = ReadValue(tok);
                    if (parseErr != null) { error = parseErr; return false; }
                    if (!long.TryParse(v, out long n) || n < 0) { error = $"ERROR: Invalid integer for {tok}: \"{v}\""; return false; }
                    opts.Thresholds.MinThiefSamples = n;
                }
                else if (string.Equals(tok, "--min-calib-bins", StringComparison.OrdinalIgnoreCase))
                {
                    string v = ReadValue(tok);
                    if (parseErr != null) { error = parseErr; return false; }
                    if (!int.TryParse(v, out int n) || n < 0) { error = $"ERROR: Invalid integer for {tok}: \"{v}\""; return false; }
                    opts.Thresholds.MinCalibratedBins = n;
                }
                else if (string.Equals(tok, "--max-download-fail-rate", StringComparison.OrdinalIgnoreCase))
                {
                    string v = ReadValue(tok);
                    if (parseErr != null) { error = parseErr; return false; }
                    if (!double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) || !double.IsFinite(d) || d < 0.0 || d > 1.0)
                    {
                        error = $"ERROR: Invalid rate in [0, 1] for {tok}: \"{v}\"";
                        return false;
                    }
                    opts.Thresholds.MaxDownloadFailRatio = d;
                }
                else
                {
                    error = $"ERROR: Unknown argument: \"{tok}\"";
                    return false;
                }
            }

            if (!opts.SelfTest &&
                (string.IsNullOrWhiteSpace(opts.ProtocolDir) ||
                 opts.MapFiles.Count == 0 ||
                 (string.IsNullOrWhiteSpace(opts.CorpusFile) && string.IsNullOrWhiteSpace(opts.CacheDir))))
            {
                error = UsageText;
                return false;
            }

            if (!opts.SelfTest && opts.SaveCache && string.IsNullOrWhiteSpace(opts.CacheDir))
            {
                error = "ERROR: --save-cache requires --cache-dir <dir>.";
                return false;
            }

            if (!opts.SelfTest && ReportWriter.HaveConflictingOutputPaths(opts.JsonOut, opts.MdOut))
            {
                error = "ERROR: --json-out and --md-out must not resolve to the same path or ancestor/descendant paths.";
                return false;
            }

            if (!opts.SelfTest && HasInputOutputPathConflict(opts, out string conflictErr))
            {
                error = conflictErr;
                return false;
            }

            return true;
        }

        private static bool HasInputOutputPathConflict(CliOptions opts, out string error)
        {
            error = null;
            string[] outputs = { opts.JsonOut, opts.MdOut };
            string[] outputFlags = { "--json-out", "--md-out" };
            for (int i = 0; i < outputs.Length; i++)
            {
                string outPath = outputs[i];
                if (string.IsNullOrWhiteSpace(outPath)) continue;
                if (ReportWriter.AreSameOutputPath(outPath, opts.CorpusFile))
                {
                    error = $"ERROR: {outputFlags[i]} must not overwrite --corpus file \"{opts.CorpusFile}\".";
                    return true;
                }
                for (int m = 0; m < opts.MapFiles.Count; m++)
                {
                    if (ReportWriter.AreSameOutputPath(outPath, opts.MapFiles[m]))
                    {
                        error = $"ERROR: {outputFlags[i]} must not overwrite --maps file \"{opts.MapFiles[m]}\".";
                        return true;
                    }
                }
                if (ReportWriter.IsPathInsideDirectory(outPath, opts.ProtocolDir))
                {
                    error = $"ERROR: {outputFlags[i]} must not write into --protocol-dir \"{opts.ProtocolDir}\".";
                    return true;
                }
                if (ReportWriter.IsPathInsideDirectory(outPath, opts.CacheDir))
                {
                    error = $"ERROR: {outputFlags[i]} must not write into --cache-dir \"{opts.CacheDir}\".";
                    return true;
                }
            }
            return false;
        }

        public static async Task<int> Main(string[] args)
        {
            try
            {
                return await RunMainAsync(args);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"FATAL: {ex}");
                return 1;
            }
        }

        private static async Task<int> RunMainAsync(string[] args)
        {
            if (!TryParseArgs(args, out var opts, out string parseError))
            {
                Console.Error.WriteLine(parseError);
                return 1;
            }

            if (opts.SelfTest)
            {
                return SelfTests.RunAll();
            }

            string protocolDir = opts.ProtocolDir;
            var mapFiles = opts.MapFiles;
            string corpusFile = opts.CorpusFile;
            string cacheDir = opts.CacheDir;
            string cdnBase = opts.CdnBase;
            string jsonOut = opts.JsonOut;
            string mdOut = opts.MdOut;
            int concurrency = opts.Concurrency;
            int limit = opts.Limit;
            bool saveCache = opts.SaveCache;
            bool offline = opts.Offline;
            var thresholds = opts.Thresholds;

            try
            {
                ReportWriter.ValidateWritableReportPath(jsonOut, "JSON");
                ReportWriter.ValidateWritableReportPath(mdOut, "Markdown");
                ReportWriter.ReconcileReportPairJournalIfPresent(jsonOut, mdOut);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"ERROR: {ex.Message}");
                return 1;
            }

            ProtocolDecoder decoder;
            try
            {
                decoder = new ProtocolDecoder(protocolDir);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"ERROR: Failed to initialize --protocol-dir \"{protocolDir}\": {ex.Message}");
                return 1;
            }
            var catalog = new BoardCatalog();
            foreach (var mf in mapFiles)
            {
                if (!File.Exists(mf))
                {
                    Console.Error.WriteLine("ERROR: Specified --maps file not found: " + mf);
                    return 1;
                }
                try
                {
                    int loaded = catalog.LoadJsonFile(mf);
                    if (loaded <= 0)
                    {
                        Console.Error.WriteLine("ERROR: Specified --maps file contained no valid map definitions: " + mf);
                        return 1;
                    }
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"ERROR: Failed to load --maps file \"{mf}\": {ex.Message}");
                    return 1;
                }
            }
            if (catalog.MapCount == 0)
            {
                Console.Error.WriteLine("ERROR: No maps loaded from --maps arguments: " + string.Join(", ", mapFiles));
                return 1;
            }

            var replayIds = new List<string>();
            if (!string.IsNullOrWhiteSpace(corpusFile))
            {
                if (!File.Exists(corpusFile))
                {
                    Console.Error.WriteLine("ERROR: Specified --corpus file not found: " + corpusFile);
                    return 1;
                }
                string[] lines;
                try
                {
                    lines = File.ReadAllLines(corpusFile);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"ERROR: Failed to read --corpus file \"{corpusFile}\": {ex.Message}");
                    return 1;
                }
                for (int li = 0; li < lines.Length; li++)
                {
                    string trimmed = lines[li].Trim();
                    if (trimmed.Length == 0 || trimmed.StartsWith("#", StringComparison.Ordinal)) continue;
                    if (!IsValidReplayId(trimmed))
                    {
                        Console.Error.WriteLine($"ERROR: Invalid replay ID at {corpusFile}:{li + 1}: \"{trimmed}\"");
                        return 1;
                    }
                    replayIds.Add(trimmed);
                }
            }
            else if (!string.IsNullOrWhiteSpace(cacheDir))
            {
                if (!Directory.Exists(cacheDir))
                {
                    Console.Error.WriteLine("ERROR: Specified --cache-dir not found: " + cacheDir);
                    return 1;
                }
                try
                {
                    replayIds.AddRange(DiscoverCachedReplayIds(cacheDir));
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"ERROR: Failed to scan --cache-dir \"{cacheDir}\": {ex.Message}");
                    return 1;
                }
            }

            replayIds = replayIds.Distinct(StringComparer.Ordinal).ToList();
            if (limit > 0 && replayIds.Count > limit) replayIds = replayIds.Take(limit).ToList();

            if (!string.IsNullOrWhiteSpace(cacheDir) &&
                HasCachePathConflict(replayIds, cacheDir, corpusFile, mapFiles, jsonOut, mdOut, out string cacheConflictErr))
            {
                Console.Error.WriteLine(cacheConflictErr);
                return 1;
            }

            if (saveCache && !string.IsNullOrWhiteSpace(cacheDir))
            {
                if (File.Exists(cacheDir))
                {
                    Console.Error.WriteLine($"ERROR: Specified --cache-dir \"{cacheDir}\" points to an existing file.");
                    return 1;
                }
                try
                {
                    Directory.CreateDirectory(cacheDir);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"ERROR: Failed to create --cache-dir \"{cacheDir}\": {ex.Message}");
                    return 1;
                }
            }

            Console.WriteLine($"Loaded {catalog.MapCount} official PVE maps. Certifying {replayIds.Count:N0} replays (concurrency={concurrency}, stream-only={!saveCache}, offline={offline})...");

            using var handler = offline ? null : new HttpClientHandler { UseProxy = false, MaxConnectionsPerServer = concurrency + 8 };
            using var client = offline ? null : new HttpClient(handler!) { Timeout = TimeSpan.FromSeconds(25) };

            var sw = Stopwatch.StartNew();
            var perReplay = new ConcurrentBag<CertificationSummary>();
            var cacheSeenSha = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
            var cacheSeenVerifiedId = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
            var cachePublishLock = new object();
            // R10-M3: External disk cache identities are owned strictly by PublishDiskInventoryState.EntriesByPath
            // (populated and retired per path under the cross-process cache root lock) instead of being copied
            // permanently into in-run cacheSeenSha / cacheSeenVerifiedId!
            var recoveryQueue = new ConcurrentBag<(string Id, string SavePath, CertificationSummary CorruptLocal)>();
            int processed = 0, cacheHits = 0, streamed = 0, networkAttempts = 0;

            Task<(byte[] Bytes, CertificationSummary Eval, bool ReceivedCorruptPayload)> DownloadAndEvalAsync(string id, CancellationToken ct)
            {
                if (offline || client == null)
                {
                    return Task.FromResult<(byte[], CertificationSummary, bool)>((null, null, false));
                }
                string[] urls = cdnBase.Contains("sereplaycn", StringComparison.OrdinalIgnoreCase)
                    ? new[] { cdnBase + id, "https://sereplayjp.feimogames.com/prod/" + id }
                    : new[] { cdnBase + id };
                return DownloadAndEvaluateFromUrlsAsync(
                    client,
                    urls,
                    fetched => SafeEvaluateReplay(id, fetched, decoder, catalog),
                    () => Interlocked.Increment(ref streamed),
                    ct,
                    onHttpAttempt: () => Interlocked.Increment(ref networkAttempts));
            }

            void ReportProgress()
            {
                int done = Interlocked.Increment(ref processed);
                if (done % 250 == 0 || done == replayIds.Count)
                    Console.WriteLine($"  progress: {done:N0}/{replayIds.Count:N0} ({sw.Elapsed.TotalSeconds:F1}s | cached={cacheHits:N0}, streamed={streamed:N0}, networkAttempts={networkAttempts:N0})");
            }

            // R10-M5: Key known-bad recovery paths by (Length, LastWriteTicks, RawSha256) captured directly
            // from the exact open FileStream whose bytes were evaluated (never re-statting by pathname later!).
            var knownBadRecoverySigs = new ConcurrentDictionary<string, (long Length, long LastWriteTicks, string RawSha256)>(StringComparer.Ordinal);
            void RecordKnownBadRecoverySignature(string targetPath, long length, long lastWriteTicks, string rawSha256)
            {
                if (string.IsNullOrWhiteSpace(targetPath)) return;
                try
                {
                    string canon = ReportWriter.ResolveCanonicalPath(targetPath);
                    if (string.IsNullOrEmpty(canon)) return;
                    knownBadRecoverySigs[canon] = (length, lastWriteTicks, rawSha256 ?? string.Empty);
                }
                catch { }
            }

            bool PublishCacheIfUnique(string savePath, byte[] bytes, CertificationSummary local, out bool writeFailed)
            {
                bool published = TryPublishCacheIfUnique(
                    savePath, cacheDir, saveCache, bytes, local,
                    cacheSeenSha, cacheSeenVerifiedId, cachePublishLock, decoder,
                    out writeFailed, knownBadRecoverySigs);
                if (published && !string.IsNullOrWhiteSpace(savePath))
                {
                    string canon = ReportWriter.ResolveCanonicalPath(savePath);
                    if (!string.IsNullOrEmpty(canon)) knownBadRecoverySigs.TryRemove(canon, out _);
                }
                return published;
            }

            // Phase 1: Read and register ALL existing local cached files first (no recovery writes yet),
            // so healthy local caches always register their SHA-256 / VerifiedReplayId BEFORE any corrupt
            // cache recovery or new download can publish a duplicate file to disk.
            async ValueTask ReadLocalCachePhaseAsync(string id, CancellationToken ct)
            {
                string cachedPath = ResolveCachedReplayPath(cacheDir, id);
                string savePath = ResolveSaveCachePath(cacheDir, id, cachedPath);
                byte[] bytes = null;
                bool hadCorruptLocalFile = false;
                bool capturedOpenedSig = false;
                long openedLen = 0;
                long openedTicks = 0;
                string openedSha = string.Empty;
                if (cachedPath != null)
                {
                    try
                    {
                        using (var fs = new FileStream(cachedPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true))
                        {
                            openedTicks = File.GetLastWriteTimeUtc(fs.SafeFileHandle).Ticks;
                            using var ms = new MemoryStream(fs.CanSeek && fs.Length > 0 && fs.Length <= int.MaxValue ? (int)fs.Length : 0);
                            await fs.CopyToAsync(ms, ct);
                            bytes = ms.ToArray();
                            openedLen = bytes.Length;
                            openedSha = bytes.Length > 0
                                ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))
                                : string.Empty;
                            capturedOpenedSig = true;
                        }
                        if (bytes.Length == 0)
                        {
                            bytes = null;
                            hadCorruptLocalFile = true;
                        }
                        else
                        {
                            Interlocked.Increment(ref cacheHits);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"WARN: Failed to read cache file {cachedPath}: {ex.Message}");
                        hadCorruptLocalFile = true;
                    }
                }

                if (bytes == null)
                {
                    if (hadCorruptLocalFile && capturedOpenedSig)
                        RecordKnownBadRecoverySignature(savePath, openedLen, openedTicks, openedSha);
                    var corruptLocal = hadCorruptLocalFile
                        ? new CertificationSummary { ReplaysAttempted = 1, RequestedReplayId = id, TruncatedOrCorrupt = 1 }
                        : null;
                    recoveryQueue.Add((id, savePath, corruptLocal));
                    return;
                }

                var local = SafeEvaluateReplay(id, bytes, decoder, catalog);
                if (ShouldEnterRecoveryPhase(local))
                {
                    if (capturedOpenedSig)
                        RecordKnownBadRecoverySignature(savePath, openedLen, openedTicks, openedSha);
                    recoveryQueue.Add((id, savePath, local));
                    return;
                }

                if (IsCacheableAndClean(local))
                {
                    RegisterCacheIdentityKeys(local.ContentSha256, local.CanonicalStreamSha256, local.VerifiedReplayId, local.LegacyMatchIdentity, cacheSeenSha, cacheSeenVerifiedId);
                }

                perReplay.Add(local);
                ReportProgress();
            }

            // Phase 2: Download uncached IDs and attempt ONE automatic CDN recovery for corrupt or MissingMap
            // cached files, with full semantic evaluation inside the CDN fallback loop and post-registration cache dedup.
            async ValueTask DownloadOrRecoverPhaseAsync((string Id, string SavePath, CertificationSummary CorruptLocal) item, CancellationToken ct)
            {
                CertificationSummary finalLocal;
                if (offline)
                {
                    finalLocal = item.CorruptLocal ?? new CertificationSummary
                    {
                        ReplaysAttempted = 1,
                        RequestedReplayId = item.Id,
                        DownloadFailed = 1
                    };
                }
                else
                {
                    var (bytes, eval, receivedCorruptRemote) = await DownloadAndEvalAsync(item.Id, ct);
                    finalLocal = SelectRecoveryOutcome(
                        item.Id, item.CorruptLocal, bytes, eval, receivedCorruptRemote, out bool shouldPublish);
                    if (shouldPublish)
                    {
                        PublishCacheIfUnique(item.SavePath, bytes, finalLocal, out bool writeFailed);
                        if (saveCache && writeFailed)
                        {
                            finalLocal.CacheWriteFailedReplays = 1;
                        }
                    }
                }

                perReplay.Add(finalLocal);
                ReportProgress();
            }

            var (cachedIds, uncachedIds) = PartitionByCachePresence(replayIds, cacheDir);
            if (cachedIds.Count > 0)
            {
                await Parallel.ForEachAsync(cachedIds, new ParallelOptions { MaxDegreeOfParallelism = concurrency }, ReadLocalCachePhaseAsync);
            }
            foreach (string id in uncachedIds)
            {
                recoveryQueue.Add((id, ResolveSaveCachePath(cacheDir, id, null), null));
            }
            if (!recoveryQueue.IsEmpty)
            {
                await Parallel.ForEachAsync(recoveryQueue, new ParallelOptions { MaxDegreeOfParallelism = concurrency }, DownloadOrRecoverPhaseAsync);
            }

            sw.Stop();
            var total = DeduplicateAndMerge(perReplay);

            try
            {
                bool passed = ReportWriter.PrintAndExport(total, catalog, sw.Elapsed.TotalSeconds, thresholds, jsonOut, mdOut);
                return passed ? 0 : 2;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"ERROR: Failed to write certification report: {ex.Message}");
                return 1;
            }
        }

        public static bool HasCacheInputPathConflict(
            IEnumerable<string> replayIds,
            string cacheDir,
            string corpusFile,
            IReadOnlyList<string> mapFiles,
            out string error)
        {
            return HasCachePathConflict(replayIds, cacheDir, corpusFile, mapFiles, null, null, out error);
        }

        public static bool HasCachePathConflict(
            IEnumerable<string> replayIds,
            string cacheDir,
            string corpusFile,
            IReadOnlyList<string> mapFiles,
            string jsonOut,
            string mdOut,
            out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(cacheDir) || replayIds == null) return false;

            var cmp = (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;

            var inputCanon = new HashSet<string>(cmp);
            if (!string.IsNullOrWhiteSpace(corpusFile))
            {
                string canon = ReportWriter.ResolveCanonicalPath(corpusFile);
                if (!string.IsNullOrEmpty(canon)) inputCanon.Add(canon);
            }
            if (mapFiles != null)
            {
                for (int i = 0; i < mapFiles.Count; i++)
                {
                    if (string.IsNullOrWhiteSpace(mapFiles[i])) continue;
                    string canon = ReportWriter.ResolveCanonicalPath(mapFiles[i]);
                    if (!string.IsNullOrEmpty(canon)) inputCanon.Add(canon);
                }
            }

            var outputCanon = new HashSet<string>(cmp);
            if (!string.IsNullOrWhiteSpace(jsonOut))
            {
                string canon = ReportWriter.ResolveCanonicalPath(jsonOut);
                if (!string.IsNullOrEmpty(canon)) outputCanon.Add(canon);
            }
            if (!string.IsNullOrWhiteSpace(mdOut))
            {
                string canon = ReportWriter.ResolveCanonicalPath(mdOut);
                if (!string.IsNullOrEmpty(canon)) outputCanon.Add(canon);
            }

            if (inputCanon.Count == 0 && outputCanon.Count == 0) return false;

            var allIds = new HashSet<string>(replayIds, StringComparer.Ordinal);
            if (outputCanon.Count > 0 && Directory.Exists(cacheDir))
            {
                foreach (string extId in DiscoverCachedReplayIds(cacheDir))
                {
                    allIds.Add(extId);
                }
            }
            var activeSet = new HashSet<string>(replayIds, StringComparer.Ordinal);

            foreach (string id in allIds)
            {
                string rawFlat = Path.Combine(cacheDir, id);
                string rawNested = Path.Combine(cacheDir, id, id);
                string existing = ResolveCachedReplayPath(cacheDir, id);
                string savePath = ResolveSaveCachePath(cacheDir, id, existing);
                string[] candidates = { rawFlat, rawNested, existing, savePath };
                for (int c = 0; c < candidates.Length; c++)
                {
                    if (string.IsNullOrEmpty(candidates[c])) continue;
                    string canon = ReportWriter.ResolveCanonicalPath(candidates[c]);
                    if (string.IsNullOrEmpty(canon)) continue;
                    if (activeSet.Contains(id) && inputCanon.Contains(canon))
                    {
                        error = $"ERROR: Replay cache path for ID \"{id}\" conflicts with an input file (--corpus / --maps).";
                        return true;
                    }
                    if (outputCanon.Contains(canon))
                    {
                        error = $"ERROR: Report output (--json-out / --md-out) conflicts with replay cache path for ID \"{id}\".";
                        return true;
                    }
                }
            }
            return false;
        }

        private static void RegisterCacheIdentityKeys(
            string contentSha,
            string canonicalStreamSha,
            string verifiedReplayId,
            string legacyMatchIdentity,
            ConcurrentDictionary<string, byte> cacheSeenSha,
            ConcurrentDictionary<string, byte> cacheSeenVerifiedId)
        {
            if (!string.IsNullOrEmpty(contentSha)) cacheSeenSha.TryAdd(contentSha, 0);
            if (!string.IsNullOrEmpty(canonicalStreamSha)) cacheSeenSha.TryAdd("canon:" + canonicalStreamSha, 0);
            if (!string.IsNullOrEmpty(verifiedReplayId)) cacheSeenVerifiedId.TryAdd(verifiedReplayId, 0);
            if (!string.IsNullOrEmpty(legacyMatchIdentity)) cacheSeenVerifiedId.TryAdd(legacyMatchIdentity, 0);
        }

        private static bool HasAnySeenCacheIdentity(
            string contentSha,
            string canonicalStreamSha,
            string verifiedReplayId,
            string legacyMatchIdentity,
            ConcurrentDictionary<string, byte> cacheSeenSha,
            ConcurrentDictionary<string, byte> cacheSeenVerifiedId)
        {
            return (!string.IsNullOrEmpty(contentSha) && cacheSeenSha.ContainsKey(contentSha)) ||
                   (!string.IsNullOrEmpty(canonicalStreamSha) && cacheSeenSha.ContainsKey("canon:" + canonicalStreamSha)) ||
                   (!string.IsNullOrEmpty(verifiedReplayId) && cacheSeenVerifiedId.ContainsKey(verifiedReplayId)) ||
                   (!string.IsNullOrEmpty(legacyMatchIdentity) && cacheSeenVerifiedId.ContainsKey(legacyMatchIdentity));
        }

        public static void PreregisterExternalCacheIdentity(
            string cacheDir,
            IEnumerable<string> activeReplayIds,
            IProtocolDecoder decoder,
            ConcurrentDictionary<string, byte> cacheSeenSha,
            ConcurrentDictionary<string, byte> cacheSeenVerifiedId)
        {
            if (string.IsNullOrWhiteSpace(cacheDir) || !Directory.Exists(cacheDir)) return;
            var activeSet = activeReplayIds != null
                ? new HashSet<string>(activeReplayIds, StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);

            var existingIds = DiscoverCachedReplayIds(cacheDir);
            for (int i = 0; i < existingIds.Count; i++)
            {
                string extId = existingIds[i];
                if (activeSet.Contains(extId)) continue;
                string extPath = ResolveCachedReplayPath(cacheDir, extId);
                if (extPath == null) continue;
                try
                {
                    byte[] bytes = File.ReadAllBytes(extPath);
                    if (bytes == null || bytes.Length == 0) continue;
                    if (!ReplayEvaluator.HasValidFrameStream(bytes, decoder, extId, out string extVerifiedId, out string extLegacyId, out string extCanonSha))
                        continue;
                    string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                    RegisterCacheIdentityKeys(sha, extCanonSha, extVerifiedId, extLegacyId, cacheSeenSha, cacheSeenVerifiedId);
                }
                catch { }
            }
        }

        public static bool NeedsCacheRecovery(CertificationSummary s)
        {
            return s != null && (s.TruncatedOrCorrupt > 0 || s.ParseErrors > 0 || s.IllegalMoveEdges > 0);
        }

        public static bool ShouldEnterRecoveryPhase(CertificationSummary s)
        {
            return NeedsCacheRecovery(s) || (s != null && s.MissingMap > 0);
        }

        public static CertificationSummary SelectRecoveryOutcome(
            string replayId,
            CertificationSummary localFallback,
            byte[] remoteBytes,
            CertificationSummary remoteEval,
            bool receivedCorruptRemote,
            out bool shouldPublish)
        {
            shouldPublish = false;
            bool localWasMissingMapOnly = localFallback != null && localFallback.MissingMap > 0 && !NeedsCacheRecovery(localFallback);
            bool adoptRemote = remoteBytes != null && remoteEval != null &&
                (localWasMissingMapOnly ? IsCacheableAndClean(remoteEval) : ShouldAdoptRecoveryResult(remoteEval));
            if (adoptRemote)
            {
                shouldPublish = true;
                return remoteEval;
            }
            if (localFallback != null) return localFallback;
            if (remoteEval != null) return remoteEval;
            return receivedCorruptRemote
                ? new CertificationSummary { ReplaysAttempted = 1, RequestedReplayId = replayId, TruncatedOrCorrupt = 1 }
                : new CertificationSummary { ReplaysAttempted = 1, RequestedReplayId = replayId, DownloadFailed = 1 };
        }

        public static bool ShouldAdoptRecoveryResult(CertificationSummary s)
        {
            return s != null && s.TruncatedOrCorrupt == 0 && s.ParseErrors == 0 && s.IllegalMoveEdges == 0 &&
                   (s.ReplaysVerified == 1 || s.SkippedNonPve == 1 || s.MissingMap == 1);
        }

        public static bool IsCacheableAndClean(CertificationSummary s)
        {
            return s != null && (s.ReplaysVerified == 1 || s.SkippedNonPve == 1) &&
                   s.TruncatedOrCorrupt == 0 && s.ParseErrors == 0 && s.IllegalMoveEdges == 0;
        }

        public static (List<string> CachedIds, List<string> UncachedIds) PartitionByCachePresence(IReadOnlyList<string> replayIds, string cacheDir)
        {
            var cached = new List<string>();
            var uncached = new List<string>();
            for (int i = 0; i < replayIds.Count; i++)
            {
                if (ResolveCachedReplayPath(cacheDir, replayIds[i]) != null) cached.Add(replayIds[i]);
                else uncached.Add(replayIds[i]);
            }
            return (cached, uncached);
        }

        public static async Task<(byte[] Bytes, CertificationSummary Eval, bool ReceivedCorruptPayload)> DownloadAndEvaluateFromUrlsAsync(
            HttpClient client,
            IReadOnlyList<string> urls,
            Func<byte[], CertificationSummary> evaluatePayload,
            Action onStreamedSuccess,
            CancellationToken ct,
            Action onHttpAttempt = null)
        {
            bool receivedCorrupt = false;
            CertificationSummary lastCorruptEval = null;
            byte[] bestMissingMapBytes = null;
            CertificationSummary bestMissingMapEval = null;

            for (int u = 0; u < urls.Count; u++)
            {
                string url = urls[u];
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        // R10-L6: Count each actual HTTP request issued (including retries and CDN fallback).
                        onHttpAttempt?.Invoke();
                        using var resp = await client.GetAsync(url, ct);
                        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                        {
                            break;
                        }
                        resp.EnsureSuccessStatusCode();
                        byte[] fetched = await resp.Content.ReadAsByteArrayAsync(ct);
                        var eval = evaluatePayload(fetched);
                        if (IsCacheableAndClean(eval))
                        {
                            onStreamedSuccess?.Invoke();
                            return (fetched, eval, false);
                        }
                        if (ShouldAdoptRecoveryResult(eval))
                        {
                            // Clean MissingMap diagnostic: retain as fallback diagnostic, but continue
                            // trying remaining backup CDNs in case another mirror serves a certifiable layout.
                            if (bestMissingMapEval == null)
                            {
                                bestMissingMapBytes = fetched;
                                bestMissingMapEval = eval;
                            }
                            break;
                        }
                        receivedCorrupt = true;
                        lastCorruptEval = eval;
                        if (attempt < 1) await Task.Delay(150 * (attempt + 1), ct);
                    }
                    catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
                    {
                        break;
                    }
                    catch
                    {
                        if (attempt < 1) await Task.Delay(250 * (attempt + 1), ct);
                    }
                }
            }

            if (bestMissingMapEval != null)
            {
                onStreamedSuccess?.Invoke();
                return (bestMissingMapBytes, bestMissingMapEval, false);
            }

            return (null, lastCorruptEval, receivedCorrupt);
        }

        public static async Task<(byte[] Bytes, bool ReceivedCorruptPayload)> DownloadReplayFromUrlsAsync(
            HttpClient client,
            IReadOnlyList<string> urls,
            Func<byte[], bool> isValidPayload,
            Action onStreamedSuccess,
            CancellationToken ct)
        {
            bool receivedCorrupt = false;
            for (int u = 0; u < urls.Count; u++)
            {
                string url = urls[u];
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        using var resp = await client.GetAsync(url, ct);
                        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                        {
                            break;
                        }
                        resp.EnsureSuccessStatusCode();
                        byte[] fetched = await resp.Content.ReadAsByteArrayAsync(ct);
                        if (isValidPayload(fetched))
                        {
                            onStreamedSuccess?.Invoke();
                            return (fetched, false);
                        }
                        receivedCorrupt = true;
                        if (attempt < 1) await Task.Delay(150 * (attempt + 1), ct);
                    }
                    catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
                    {
                        break;
                    }
                    catch
                    {
                        if (attempt < 1) await Task.Delay(250 * (attempt + 1), ct);
                    }
                }
            }
            return (null, receivedCorrupt);
        }

        public static CertificationSummary DeduplicateAndMerge(IEnumerable<CertificationSummary> items)
        {
            var total = new CertificationSummary();
            if (items == null) return total;

            var seenSha = new HashSet<string>(StringComparer.Ordinal);
            var seenCanonicalSha = new HashSet<string>(StringComparer.Ordinal);
            var seenVerifiedId = new HashSet<string>(StringComparer.Ordinal);
            var seenLegacyId = new HashSet<string>(StringComparer.Ordinal);

            var ordered = items
                .Select((item, idx) => (item, idx))
                .OrderBy(t => t.item?.RequestedReplayId ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(t => t.idx)
                .ToList();

            // Pass 1: Process all verified PVE & SkippedNonPve items first to establish canonical
            // SHA-256, canonical state-stream SHA-256, 1016.ReplayId, and legacy match identity sets
            // independent of requested replay ID sort order or ignored post-finish trailer bytes.
            var remaining = new List<CertificationSummary>();
            foreach (var (item, _) in ordered)
            {
                if (item == null) continue;
                if (item.ReplaysVerified > 0 || item.SkippedNonPve > 0)
                {
                    bool dupSha = !string.IsNullOrEmpty(item.ContentSha256) && !seenSha.Add(item.ContentSha256);
                    bool dupCanonical = !string.IsNullOrEmpty(item.CanonicalStreamSha256) && !seenCanonicalSha.Add(item.CanonicalStreamSha256);
                    bool dupId = !string.IsNullOrEmpty(item.VerifiedReplayId) && !seenVerifiedId.Add(item.VerifiedReplayId);
                    bool dupLegacy = !string.IsNullOrEmpty(item.LegacyMatchIdentity) && !seenLegacyId.Add(item.LegacyMatchIdentity);
                    if (dupSha || dupCanonical || dupId || dupLegacy)
                    {
                        total.MergeFrom(new CertificationSummary
                        {
                            ReplaysAttempted = item.ReplaysAttempted > 0 ? item.ReplaysAttempted : 1,
                            TruncatedOrCorrupt = 1,
                            DuplicateReplays = 1
                        });
                        continue;
                    }
                    total.MergeFrom(item);
                }
                else
                {
                    remaining.Add(item);
                }
            }

            // Pass 2: Merge remaining items (corrupt, download failed, missing map, parse error).
            // If a corrupt/ID-mismatch item carries the exact SHA-256, canonical state hash, verified ReplayId,
            // or legacy match identity of an already verified/non-PVE replay, preserve its TruncatedOrCorrupt
            // defect AND record DuplicateReplays=1 so it cannot dilute DownloadFailRatio's unique denominator.
            for (int i = 0; i < remaining.Count; i++)
            {
                var item = remaining[i];
                bool matchesVerifiedIdentity =
                    item.TruncatedOrCorrupt > 0 &&
                    ((!string.IsNullOrEmpty(item.ContentSha256) && seenSha.Contains(item.ContentSha256)) ||
                     (!string.IsNullOrEmpty(item.CanonicalStreamSha256) && seenCanonicalSha.Contains(item.CanonicalStreamSha256)) ||
                     (!string.IsNullOrEmpty(item.VerifiedReplayId) && seenVerifiedId.Contains(item.VerifiedReplayId)) ||
                     (!string.IsNullOrEmpty(item.LegacyMatchIdentity) && seenLegacyId.Contains(item.LegacyMatchIdentity)));

                if (matchesVerifiedIdentity && item.DuplicateReplays == 0)
                {
                    total.MergeFrom(new CertificationSummary
                    {
                        ReplaysAttempted = item.ReplaysAttempted > 0 ? item.ReplaysAttempted : 1,
                        TruncatedOrCorrupt = item.TruncatedOrCorrupt,
                        DuplicateReplays = 1,
                        MissingPredictions = item.MissingPredictions,
                        OutOfSupportPredictions = item.OutOfSupportPredictions,
                        IllegalMoveEdges = item.IllegalMoveEdges,
                        UnresolvedActorForks = item.UnresolvedActorForks
                    });
                }
                else
                {
                    total.MergeFrom(item);
                }
            }

            return total;
        }

        private static bool IsValidReplayId(string s)
        {
            return !string.IsNullOrWhiteSpace(s) && s.Length >= 10 && s.All(char.IsDigit);
        }

        public static List<string> DiscoverCachedReplayIds(string cacheDir)
        {
            var ids = new List<string>();
            if (string.IsNullOrWhiteSpace(cacheDir) || !Directory.Exists(cacheDir)) return ids;

            foreach (string file in Directory.GetFiles(cacheDir))
            {
                string name = Path.GetFileName(file);
                if (IsValidReplayId(name)) ids.Add(name);
            }

            // Also support official game & AstralParty.Toys nested layout: <root>/<id>/<id>
            foreach (string subDir in Directory.GetDirectories(cacheDir))
            {
                string dirName = Path.GetFileName(subDir);
                if (!IsValidReplayId(dirName)) continue;
                string nested = Path.Combine(subDir, dirName);
                if (File.Exists(nested)) ids.Add(dirName);
            }

            return ids.Distinct(StringComparer.Ordinal).ToList();
        }

        public static bool IsCacheTargetInsideCacheRoot(string targetPath, string cacheRootDir)
        {
            if (string.IsNullOrWhiteSpace(targetPath) || string.IsNullOrWhiteSpace(cacheRootDir)) return false;
            try
            {
                string fullTarget = Path.GetFullPath(targetPath);
                string parentDir = Path.GetDirectoryName(fullTarget);
                if (string.IsNullOrEmpty(parentDir)) return false;
                return ReportWriter.IsPathInsideDirectory(parentDir, cacheRootDir) &&
                       ReportWriter.IsPathInsideDirectory(fullTarget, cacheRootDir);
            }
            catch
            {
                return false;
            }
        }

        private sealed class DiskCacheFileEntry
        {
            public string ReplayId;
            public long Length;
            public long LastWriteTicks;
            public bool IsValid;
            public string RawSha256;
            public string CanonicalStreamSha256;
            public string VerifiedReplayId;
            public string LegacyMatchIdentity;
        }

        private sealed class PublishDiskInventoryState
        {
            public bool HasScanned;
            public long LastLockGen = -1;
            public long LastRootWriteTicks = -1;
            public bool HasNestedSubdirs;
            public readonly Dictionary<string, DiskCacheFileEntry> EntriesByPath = new(StringComparer.Ordinal);
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, PublishDiskInventoryState> _publishDiskScanCache = new();

        public static bool TryPublishCacheIfUnique(
            string savePath,
            string cacheRootDir,
            bool saveCache,
            byte[] bytes,
            CertificationSummary local,
            ConcurrentDictionary<string, byte> cacheSeenSha,
            ConcurrentDictionary<string, byte> cacheSeenVerifiedId,
            object publishLock,
            IProtocolDecoder decoder = null)
        {
            return TryPublishCacheIfUnique(savePath, cacheRootDir, saveCache, bytes, local, cacheSeenSha, cacheSeenVerifiedId, publishLock, decoder, out _, null);
        }

        public static bool TryPublishCacheIfUnique(
            string savePath,
            string cacheRootDir,
            bool saveCache,
            byte[] bytes,
            CertificationSummary local,
            ConcurrentDictionary<string, byte> cacheSeenSha,
            ConcurrentDictionary<string, byte> cacheSeenVerifiedId,
            object publishLock,
            IProtocolDecoder decoder,
            out bool writeFailed,
            IReadOnlyDictionary<string, (long Length, long LastWriteTicks, string RawSha256)> knownBadRecoverySigs = null)
        {
            writeFailed = false;
            if (!IsCacheableAndClean(local)) return false;
            if (saveCache && string.IsNullOrWhiteSpace(savePath))
            {
                writeFailed = true;
                return false;
            }

            lock (publishLock)
            {
                SafeCacheWriter.CacheRootLockHandle crossProcLock = null;
                try
                {
                    PublishDiskInventoryState invState = null;
                    string pinnedRoot = null;
                    string canonSave = !string.IsNullOrWhiteSpace(savePath) ? ReportWriter.ResolveCanonicalPath(savePath) : null;
                    if (saveCache && !string.IsNullOrWhiteSpace(cacheRootDir))
                    {
                        crossProcLock = SafeCacheWriter.AcquireCacheRootLock(cacheRootDir);
                        if (crossProcLock == null || !crossProcLock.VerifyPinnedRootUnchanged())
                        {
                            writeFailed = true;
                            return false;
                        }
                        // R10-H8: Bind target containment, inventory, and publication strictly to the acquired
                        // pinned root (never re-resolving cacheRootDir to a retargeted symlink B while locking A!).
                        pinnedRoot = crossProcLock.CanonicalRootPath;
                        if (string.IsNullOrEmpty(pinnedRoot) || !IsCacheTargetInsideCacheRoot(savePath, pinnedRoot))
                        {
                            writeFailed = true;
                            return false;
                        }

                        invState = _publishDiskScanCache.GetOrCreateValue(publishLock);
                        long diskGen = SafeCacheWriter.ReadLockGeneration(crossProcLock.LockStream);
                        long curRootTicks = Directory.Exists(pinnedRoot)
                            ? Directory.GetLastWriteTimeUtc(pinnedRoot).Ticks
                            : -1;

                        // R9-M6 + R10-M4: Full directory scan runs on first check, lock-gen/mtime change, or nested subdirs;
                        // even when skipped, re-stat tracked paths (including 0-byte placeholders!) and revalidate digests
                        // for known-bad recovery destinations under the publish lock!
                        bool needsFullScan = !invState.HasScanned ||
                                             invState.HasNestedSubdirs ||
                                             diskGen < 0 ||
                                             diskGen != invState.LastLockGen ||
                                             curRootTicks != invState.LastRootWriteTicks;
                        RefreshDiskCacheInventoryLocked(pinnedRoot, decoder, invState, needsFullScan, knownBadRecoverySigs);
                        if (!crossProcLock.VerifyPinnedRootUnchanged())
                        {
                            writeFailed = true;
                            return false;
                        }
                        invState.HasScanned = true;
                        invState.LastLockGen = diskGen;
                        invState.LastRootWriteTicks = curRootTicks;
                    }

                    // R8-M4 + R9-M6 + R9-M7 + R10-M5: Enforce 4-key identity policy against BOTH in-run seen identities
                    // AND live per-path disk inventory (skipping ONLY unchanged digest-verified known-bad recovery targets!).
                    if (HasAnySeenCacheIdentity(local.ContentSha256, local.CanonicalStreamSha256, local.VerifiedReplayId, local.LegacyMatchIdentity, cacheSeenSha, cacheSeenVerifiedId) ||
                        HasAnyDiskInventoryIdentity(local.ContentSha256, local.CanonicalStreamSha256, local.VerifiedReplayId, local.LegacyMatchIdentity, invState, canonSave, knownBadRecoverySigs))
                    {
                        return false;
                    }

                    if (saveCache)
                    {
                        string writeRoot = !string.IsNullOrEmpty(pinnedRoot) ? pinnedRoot : cacheRootDir;
                        if (!TryWriteCacheAtomic(savePath, bytes, writeRoot, crossProcLock))
                        {
                            writeFailed = true;
                            return false;
                        }

                        if (invState != null)
                        {
                            RecordPublishedFileScanStateLocked(invState, savePath, pinnedRoot, local);
                            long nextGen = SafeCacheWriter.IncrementLockGeneration(crossProcLock.LockStream);
                            if (nextGen < 0)
                            {
                                // R10-L5: Force full rescan on next publish and warn if lock generation failed to advance.
                                invState.LastLockGen = -1;
                                Console.Error.WriteLine($"WARN: Failed to advance cache lock generation after publishing {savePath}.");
                            }
                            else
                            {
                                invState.LastLockGen = nextGen;
                            }
                            invState.LastRootWriteTicks = (!string.IsNullOrEmpty(pinnedRoot) && Directory.Exists(pinnedRoot))
                                ? Directory.GetLastWriteTimeUtc(pinnedRoot).Ticks
                                : -1;
                        }
                    }

                    RegisterCacheIdentityKeys(local.ContentSha256, local.CanonicalStreamSha256, local.VerifiedReplayId, local.LegacyMatchIdentity, cacheSeenSha, cacheSeenVerifiedId);
                    return true;
                }
                catch (Exception ex)
                {
                    writeFailed = true;
                    Console.Error.WriteLine($"WARN: Cache publish aborted for {savePath}: {ex.Message}");
                    return false;
                }
                finally
                {
                    try { crossProcLock?.Dispose(); } catch { }
                }
            }
        }

        private static bool HasAnyDiskInventoryIdentity(
            string rawSha,
            string canonicalStreamSha,
            string verifiedReplayId,
            string legacyMatchIdentity,
            PublishDiskInventoryState invState,
            string canonCurrentSavePath,
            IReadOnlyDictionary<string, (long Length, long LastWriteTicks, string RawSha256)> knownBadRecoverySigs)
        {
            if (invState == null || invState.EntriesByPath.Count == 0) return false;
            foreach (var kv in invState.EntriesByPath)
            {
                string entryPath = kv.Key;
                var entry = kv.Value;
                if (entry == null || !entry.IsValid) continue;

                // R9-M7 + R10-M5: Permit replacement ONLY when the file on disk still matches the EXACT
                // (Length, LastWriteTicks, RawSha256) captured from the open handle of the evaluated known-bad bytes!
                if (knownBadRecoverySigs != null &&
                    knownBadRecoverySigs.TryGetValue(entryPath, out var badSig) &&
                    entry.Length == badSig.Length &&
                    entry.LastWriteTicks == badSig.LastWriteTicks &&
                    string.Equals(entry.RawSha256 ?? string.Empty, badSig.RawSha256 ?? string.Empty, StringComparison.Ordinal))
                {
                    continue;
                }
                if (knownBadRecoverySigs == null &&
                    !string.IsNullOrEmpty(canonCurrentSavePath) &&
                    string.Equals(entryPath, canonCurrentSavePath, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(rawSha) && string.Equals(entry.RawSha256, rawSha, StringComparison.Ordinal))
                    return true;
                if (!string.IsNullOrEmpty(canonicalStreamSha) && string.Equals(entry.CanonicalStreamSha256, canonicalStreamSha, StringComparison.Ordinal))
                    return true;
                if (!string.IsNullOrEmpty(verifiedReplayId) && string.Equals(entry.VerifiedReplayId, verifiedReplayId, StringComparison.Ordinal))
                    return true;
                if (!string.IsNullOrEmpty(legacyMatchIdentity) && string.Equals(entry.LegacyMatchIdentity, legacyMatchIdentity, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static void RecordPublishedFileScanStateLocked(
            PublishDiskInventoryState invState,
            string savePath,
            string canonRoot,
            CertificationSummary local)
        {
            try
            {
                string canon = ReportWriter.ResolveCanonicalPath(savePath);
                if (string.IsNullOrEmpty(canon)) return;
                var fi = new FileInfo(canon);
                if (!fi.Exists) return;
                invState.EntriesByPath[canon] = new DiskCacheFileEntry
                {
                    ReplayId = local?.RequestedReplayId ?? Path.GetFileName(canon),
                    Length = fi.Length,
                    LastWriteTicks = fi.LastWriteTimeUtc.Ticks,
                    IsValid = true,
                    RawSha256 = local?.ContentSha256,
                    CanonicalStreamSha256 = local?.CanonicalStreamSha256,
                    VerifiedReplayId = local?.VerifiedReplayId,
                    LegacyMatchIdentity = local?.LegacyMatchIdentity
                };
                if (!string.IsNullOrEmpty(canonRoot))
                {
                    string parent = Path.GetDirectoryName(canon);
                    if (!string.IsNullOrEmpty(parent) && !string.Equals(parent, canonRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        invState.HasNestedSubdirs = true;
                    }
                }
            }
            catch { }
        }

        private static DiskCacheFileEntry ComputeDiskCacheFileEntry(
            string canonPath,
            string replayId,
            IProtocolDecoder decoder,
            DiskCacheFileEntry previousIfUnchanged = null)
        {
            // R10-M4 + R10-M5: Read length, last-write timestamp, and bytes from ONE open FileStream so
            // metadata and SHA-256 digest come from the exact same file revision!
            using var fs = new FileStream(canonPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long ticks = File.GetLastWriteTimeUtc(fs.SafeFileHandle).Ticks;
            using var ms = new MemoryStream(fs.CanSeek && fs.Length > 0 && fs.Length <= int.MaxValue ? (int)fs.Length : 0);
            fs.CopyTo(ms);
            byte[] extBytes = ms.ToArray();
            var entry = new DiskCacheFileEntry
            {
                ReplayId = replayId,
                Length = extBytes.Length,
                LastWriteTicks = ticks,
                IsValid = false,
                RawSha256 = extBytes.Length > 0
                    ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(extBytes))
                    : string.Empty
            };
            if (extBytes.Length == 0) return entry;
            if (previousIfUnchanged != null &&
                previousIfUnchanged.IsValid &&
                previousIfUnchanged.Length == entry.Length &&
                string.Equals(previousIfUnchanged.RawSha256, entry.RawSha256, StringComparison.Ordinal))
            {
                entry.IsValid = true;
                entry.CanonicalStreamSha256 = previousIfUnchanged.CanonicalStreamSha256;
                entry.VerifiedReplayId = previousIfUnchanged.VerifiedReplayId;
                entry.LegacyMatchIdentity = previousIfUnchanged.LegacyMatchIdentity;
                return entry;
            }
            string extVerifiedId = null, extLegacyId = null, extCanonSha = null;
            if (decoder != null && !ReplayEvaluator.HasValidFrameStream(extBytes, decoder, replayId, out extVerifiedId, out extLegacyId, out extCanonSha))
            {
                return entry;
            }
            entry.IsValid = true;
            entry.CanonicalStreamSha256 = extCanonSha;
            entry.VerifiedReplayId = extVerifiedId;
            entry.LegacyMatchIdentity = extLegacyId;
            return entry;
        }

        private static void RefreshDiskCacheInventoryLocked(
            string cacheRootDir,
            IProtocolDecoder decoder,
            PublishDiskInventoryState invState,
            bool fullScan,
            IReadOnlyDictionary<string, (long Length, long LastWriteTicks, string RawSha256)> knownBadRecoverySigs = null)
        {
            if (string.IsNullOrWhiteSpace(cacheRootDir) || !Directory.Exists(cacheRootDir))
            {
                invState.EntriesByPath.Clear();
                return;
            }

            if (!fullScan)
            {
                // Fast path: re-stat tracked entries (including 0-byte placeholders!) without enumerating directory
                // so in-place fills, rewrites, and deletions immediately update/retire per-path disk identities!
                List<string> removedPaths = null;
                List<(string Path, string ReplayId, DiskCacheFileEntry Prev)> changedPaths = null;
                foreach (var kv in invState.EntriesByPath)
                {
                    try
                    {
                        var fi = new FileInfo(kv.Key);
                        if (!fi.Exists)
                        {
                            removedPaths ??= new List<string>();
                            removedPaths.Add(kv.Key);
                            continue;
                        }
                        bool isKnownBadCandidate = knownBadRecoverySigs != null && knownBadRecoverySigs.ContainsKey(kv.Key);
                        if (fi.Length != kv.Value.Length ||
                            fi.LastWriteTimeUtc.Ticks != kv.Value.LastWriteTicks ||
                            isKnownBadCandidate)
                        {
                            changedPaths ??= new List<(string, string, DiskCacheFileEntry)>();
                            changedPaths.Add((kv.Key, kv.Value.ReplayId, kv.Value));
                        }
                    }
                    catch
                    {
                        removedPaths ??= new List<string>();
                        removedPaths.Add(kv.Key);
                    }
                }
                if (removedPaths != null)
                {
                    for (int i = 0; i < removedPaths.Count; i++) invState.EntriesByPath.Remove(removedPaths[i]);
                }
                if (changedPaths != null)
                {
                    for (int i = 0; i < changedPaths.Count; i++)
                    {
                        var (p, rid, prev) = changedPaths[i];
                        try { invState.EntriesByPath[p] = ComputeDiskCacheFileEntry(p, rid, decoder, prev); }
                        catch { invState.EntriesByPath.Remove(p); }
                    }
                }
                return;
            }

            string canonRoot = ReportWriter.ResolveCanonicalPath(cacheRootDir);
            bool foundNested = false;
            try
            {
                foreach (string subDir in Directory.GetDirectories(cacheRootDir))
                {
                    if (IsValidReplayId(Path.GetFileName(subDir))) { foundNested = true; break; }
                }
            }
            catch { }
            invState.HasNestedSubdirs = foundNested;

            var diskIds = DiscoverCachedReplayIds(cacheRootDir);
            var presentCanonPaths = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < diskIds.Count; i++)
            {
                string extId = diskIds[i];
                string extPath = ResolveCachedReplayPath(cacheRootDir, extId);
                if (extPath == null) continue;
                string canonExt = ReportWriter.ResolveCanonicalPath(extPath);
                if (string.IsNullOrEmpty(canonExt)) continue;
                presentCanonPaths.Add(canonExt);
                if (!string.IsNullOrEmpty(canonRoot))
                {
                    string parent = Path.GetDirectoryName(canonExt);
                    if (!string.IsNullOrEmpty(parent) && !string.Equals(parent, canonRoot, StringComparison.OrdinalIgnoreCase))
                        invState.HasNestedSubdirs = true;
                }

                try
                {
                    var fi = new FileInfo(canonExt);
                    if (!fi.Exists)
                    {
                        invState.EntriesByPath.Remove(canonExt);
                        continue;
                    }
                    // R10-M4: Retain 0-byte placeholders in EntriesByPath so filling them in place without
                    // bumping parent directory mtime is caught on subsequent fast-path re-stats!
                    // On fullScan, verify content SHA-256 (reusing decoded metadata if raw SHA-256 matches)
                    // so same-length, same-mtime replacements NEVER reuse stale identity data!
                    invState.EntriesByPath.TryGetValue(canonExt, out var prevEntry);
                    invState.EntriesByPath[canonExt] = ComputeDiskCacheFileEntry(canonExt, extId, decoder, prevEntry);
                }
                catch { }
            }

            // Retire any paths that disappeared from disk since the previous scan!
            List<string> vanished = null;
            foreach (string trackedPath in invState.EntriesByPath.Keys)
            {
                if (!presentCanonPaths.Contains(trackedPath))
                {
                    vanished ??= new List<string>();
                    vanished.Add(trackedPath);
                }
            }
            if (vanished != null)
            {
                for (int i = 0; i < vanished.Count; i++) invState.EntriesByPath.Remove(vanished[i]);
            }
        }

        public static string ResolveCachedReplayPath(string cacheDir, string replayId)
        {
            if (string.IsNullOrWhiteSpace(cacheDir) || string.IsNullOrWhiteSpace(replayId)) return null;
            string flat = Path.Combine(cacheDir, replayId);
            if (File.Exists(flat) && IsCacheTargetInsideCacheRoot(flat, cacheDir)) return flat;
            string nested = Path.Combine(cacheDir, replayId, replayId);
            if (File.Exists(nested) && IsCacheTargetInsideCacheRoot(nested, cacheDir)) return nested;
            return null;
        }

        public static string ResolveSaveCachePath(string cacheDir, string replayId, string existingCachedPath)
        {
            if (string.IsNullOrWhiteSpace(cacheDir) || string.IsNullOrWhiteSpace(replayId)) return null;
            string candidate;
            if (!string.IsNullOrWhiteSpace(existingCachedPath))
            {
                candidate = existingCachedPath;
            }
            else
            {
                string flat = Path.Combine(cacheDir, replayId);
                candidate = Directory.Exists(flat) ? Path.Combine(flat, replayId) : flat;
            }
            return IsCacheTargetInsideCacheRoot(candidate, cacheDir) ? candidate : null;
        }

        public static CertificationSummary SafeEvaluateReplay(string replayId, byte[] bytes, IProtocolDecoder decoder, BoardCatalog catalog)
        {
            try { return ReplayEvaluator.EvaluateBytes(replayId, bytes, decoder, catalog); }
            catch { return new CertificationSummary { ReplaysAttempted = 1, ParseErrors = 1 }; }
        }

        public static bool TryWriteCacheAtomic(
            string savePath,
            byte[] bytes,
            string cacheRootDir = null,
            SafeCacheWriter.CacheRootLockHandle pinnedLock = null)
        {
            return SafeCacheWriter.TryWriteAtomicallyInsideRoot(savePath, bytes, cacheRootDir, pinnedLock);
        }
    }
}
