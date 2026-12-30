using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MonsterPathPredictor.ReplayCertifier
{
    public enum GateStatus
    {
        Pass,
        Fail,
        InsufficientSample
    }

    public sealed class GateThresholds
    {
        public double MinDetAccuracy { get; set; } = 0.998;
        public double MinThiefAccuracy { get; set; } = 0.995;
        public double MaxAbsZ { get; set; } = 3.0;
        public long MinAggroSamples { get; set; } = 100;
        public long MinThiefSamples { get; set; } = 10;
        public int MinCalibratedBins { get; set; } = 1;
        public double MaxDownloadFailRatio { get; set; } = 0.02;
        public bool RequireAllGates { get; set; } = false;
    }

    public sealed class CalibrationBinRow
    {
        public string Bin { get; set; }
        public long N { get; set; }
        public double Predicted { get; set; }
        public double Observed { get; set; }
        public double Diff { get; set; }
        public double RawZ { get; set; }
        public double? JsonZ => double.IsFinite(RawZ) ? RawZ : (double?)null;
        public string ZStatus => double.IsNaN(RawZ) ? "NaN" : (double.IsPositiveInfinity(RawZ) ? "+Infinity" : (double.IsNegativeInfinity(RawZ) ? "-Infinity" : "finite"));
        public Dictionary<string, long> Shapes { get; set; }
    }

    public sealed class GateEvaluation
    {
        public GateStatus CoverageGate { get; set; }
        public GateStatus AggroGate { get; set; }
        public GateStatus ThiefGate { get; set; }
        public GateStatus CalibrationGate { get; set; }
        public GateStatus MechanicGate { get; set; }
        public GateStatus DirectDamageGate { get; set; }
        public bool RequireAllGates { get; set; }
        public bool AllGatesPassed =>
            CoverageGate == GateStatus.Pass &&
            AggroGate == GateStatus.Pass &&
            ThiefGate == GateStatus.Pass &&
            CalibrationGate == GateStatus.Pass &&
            MechanicGate == GateStatus.Pass &&
            DirectDamageGate == GateStatus.Pass;
        public bool Passed => RequireAllGates
            ? AllGatesPassed
            : (CoverageGate == GateStatus.Pass &&
               AggroGate == GateStatus.Pass &&
               ThiefGate == GateStatus.Pass &&
               CalibrationGate == GateStatus.Pass &&
               MechanicGate != GateStatus.Fail &&
               DirectDamageGate != GateStatus.Fail);

        public long AggroDetTotal { get; set; }
        public long AggroDetHits { get; set; }
        public long AggroProbTotal { get; set; }
        public double? AggroAccuracy { get; set; }
        public double? WilsonLow { get; set; }
        public double? WilsonHigh { get; set; }
        public long ThiefDetTotal { get; set; }
        public long ThiefDetHits { get; set; }
        public long ThiefProbTotal { get; set; }
        public double? ThiefAccuracy { get; set; }
        public bool BucketCountsConsistent { get; set; }
        public int EvaluatedBins { get; set; }
        public double WorstAbsZ { get; set; }
        public int UniqueAttempted { get; set; }
        public double DownloadFailRatio { get; set; }
        public List<CalibrationBinRow> CalibrationRows { get; } = new();
    }

    public static class ReportWriter
    {
        public static GateEvaluation EvaluateGates(CertificationSummary s, GateThresholds t)
        {
            string[] aggroKeys = { "SpawnFork", "ForkStart", "PostCombatFork", "MidWalkFork", "PostNormalCombatMidFork" };
            long aggroDetTotal = aggroKeys.Sum(k => s.Buckets[k].DetTotal);
            long aggroDetHits = aggroKeys.Sum(k => s.Buckets[k].DetHits);
            long aggroProbTotal = aggroKeys.Sum(k => s.Buckets[k].ProbTotal);
            double? aggroAcc = aggroDetTotal > 0 ? (double)aggroDetHits / aggroDetTotal : (double?)null;
            double? wLow = null, wHigh = null;
            if (aggroDetTotal > 0)
            {
                var w = CertificationSummary.Wilson95(aggroDetHits, aggroDetTotal);
                wLow = w.Lower;
                wHigh = w.Upper;
            }

            var thiefB = s.Buckets["ThiefFork"];
            double? thiefAcc = thiefB.DetTotal > 0 ? (double)thiefB.DetHits / thiefB.DetTotal : (double?)null;

            bool bucketCountsConsistent = s.Buckets.Values.All(b => b.Total == b.DetTotal + b.ProbTotal);
            int uniqueAttempted = Math.Max(0, s.ReplaysAttempted - s.DuplicateReplays);
            double dlFailRatio = uniqueAttempted > 0
                ? (double)s.DownloadFailed / uniqueAttempted
                : (s.DownloadFailed > 0 ? 1.0 : (s.ReplaysAttempted > 0 ? 0.0 : 1.0));

            bool thresholdsValid =
                double.IsFinite(t.MinDetAccuracy) && t.MinDetAccuracy >= 0.0 && t.MinDetAccuracy <= 1.0 &&
                double.IsFinite(t.MinThiefAccuracy) && t.MinThiefAccuracy >= 0.0 && t.MinThiefAccuracy <= 1.0 &&
                double.IsFinite(t.MaxDownloadFailRatio) && t.MaxDownloadFailRatio >= 0.0 && t.MaxDownloadFailRatio <= 1.0 &&
                double.IsFinite(t.MaxAbsZ) && t.MaxAbsZ >= 0.0 &&
                t.MinAggroSamples >= 0 &&
                t.MinThiefSamples >= 0 &&
                t.MinCalibratedBins >= 0;

            bool hasHardIntegrityFailure =
                s.MissingMap > 0 || s.ParseErrors > 0 || s.TruncatedOrCorrupt > 0 || s.DuplicateReplays > 0 ||
                s.MissingPredictions > 0 || s.OutOfSupportPredictions > 0 || s.IllegalMoveEdges > 0 ||
                s.UnresolvedActorForks > 0 || s.CacheWriteFailedReplays > 0 ||
                !bucketCountsConsistent ||
                (uniqueAttempted > 0 && dlFailRatio > t.MaxDownloadFailRatio);

            GateStatus coverageGate;
            if (!thresholdsValid || hasHardIntegrityFailure)
                coverageGate = GateStatus.Fail;
            else if (s.ReplaysAttempted <= 0 || s.ReplaysVerified <= 0)
                coverageGate = GateStatus.InsufficientSample;
            else
                coverageGate = GateStatus.Pass;

            GateStatus aggroGate = !thresholdsValid
                ? GateStatus.Fail
                : (aggroDetTotal < t.MinAggroSamples
                    ? GateStatus.InsufficientSample
                    : (aggroAcc.GetValueOrDefault() >= t.MinDetAccuracy ? GateStatus.Pass : GateStatus.Fail));

            GateStatus thiefGate = !thresholdsValid
                ? GateStatus.Fail
                : (thiefB.DetTotal < t.MinThiefSamples
                    ? GateStatus.InsufficientSample
                    : (thiefAcc.GetValueOrDefault() >= t.MinThiefAccuracy ? GateStatus.Pass : GateStatus.Fail));

            int evaluatedBins = 0;
            double worstZ = 0.0;
            bool calibOk = true;
            var eval = new GateEvaluation
            {
                CoverageGate = coverageGate,
                AggroGate = aggroGate,
                ThiefGate = thiefGate,
                AggroDetTotal = aggroDetTotal,
                AggroDetHits = aggroDetHits,
                AggroProbTotal = aggroProbTotal,
                AggroAccuracy = aggroAcc,
                WilsonLow = wLow,
                WilsonHigh = wHigh,
                ThiefDetTotal = thiefB.DetTotal,
                ThiefDetHits = thiefB.DetHits,
                ThiefProbTotal = thiefB.ProbTotal,
                ThiefAccuracy = thiefAcc,
                BucketCountsConsistent = bucketCountsConsistent,
                UniqueAttempted = uniqueAttempted,
                DownloadFailRatio = dlFailRatio
            };

            foreach (var kv in s.ProbBins.OrderByDescending(k => k.Value.Opp))
            {
                var pb = kv.Value;
                if (pb.Opp < 20) continue;
                double pred = pb.SumPred / pb.Opp;
                double obs = (double)pb.Chosen / pb.Opp;
                double se = Math.Sqrt(Math.Max(0.0, pred * (1.0 - pred)) / pb.Opp);
                double z = se > 0.0 ? (obs - pred) / se : (Math.Abs(obs - pred) <= 1e-12 ? 0.0 : (obs > pred ? double.PositiveInfinity : double.NegativeInfinity));
                if (pb.Opp >= 30)
                {
                    evaluatedBins++;
                    if (double.IsNaN(z) || Math.Abs(z) > worstZ) worstZ = Math.Abs(z);
                    if (!double.IsFinite(z) || !double.IsFinite(t.MaxAbsZ) || Math.Abs(z) > t.MaxAbsZ) calibOk = false;
                }
                eval.CalibrationRows.Add(new CalibrationBinRow
                {
                    Bin = kv.Key,
                    N = pb.Opp,
                    Predicted = pred,
                    Observed = obs,
                    Diff = obs - pred,
                    RawZ = z,
                    Shapes = pb.Shapes
                });
            }

            eval.EvaluatedBins = evaluatedBins;
            eval.WorstAbsZ = worstZ;
            // R7-L1: An observed calibration failure (|z| > MaxAbsZ on any evaluated bin) takes precedence
            // over INSUFFICIENT_SAMPLE so a clearly miscalibrated bin is never masked by MinCalibratedBins!
            eval.CalibrationGate = !thresholdsValid || !calibOk
                ? GateStatus.Fail
                : (evaluatedBins < t.MinCalibratedBins
                    ? GateStatus.InsufficientSample
                    : GateStatus.Pass);

            long mechMismatches = s.MechanicAudit?.TotalMismatches ?? 0L;
            // R2-M15: Full MechanicGate PASS requires zero mismatches AND positive effect-level submatches
            // across all six modeled mechanics (not merely noCastGate observations!).
            bool hasEffectLevelMechanicCoverage = HasRequiredMechanicEffectCoverage(s.MechanicAudit);
            eval.MechanicGate = !thresholdsValid || mechMismatches > 0
                ? GateStatus.Fail
                : (hasEffectLevelMechanicCoverage ? GateStatus.Pass : GateStatus.InsufficientSample);

            long ddMismatches = s.DirectDamageAudit?.TotalMismatches ?? 0L;
            bool hasDirectDamageCoverage = HasRequiredDirectDamageCoverage(s.DirectDamageAudit);
            eval.DirectDamageGate = !thresholdsValid || ddMismatches > 0
                ? GateStatus.Fail
                : (hasDirectDamageCoverage ? GateStatus.Pass : GateStatus.InsufficientSample);
            eval.RequireAllGates = t.RequireAllGates;

            return eval;
        }

        private static bool HasDirectDamageSubMatch(DirectDamageAuditSummary audit, string skillKey, string subKey)
        {
            if (audit?.Skills == null) return false;
            if (!audit.Skills.TryGetValue(skillKey, out var counter) || counter?.SubMatches == null) return false;
            return counter.SubMatches.TryGetValue(subKey, out long count) && count > 0;
        }

        private static bool HasRequiredDirectDamageCoverage(DirectDamageAuditSummary audit)
        {
            if (audit?.Skills == null || audit.Skills.Count == 0) return false;
            // V13-R1-M23 + v1.4.5 (Astra R1 #8): Require positive observations across all 13 skills AND all critical
            // conditional branches (including Gawu 107113 and Trendy Mage 1076 hit/tie/range-6-safe branches).
            return HasDirectDamageSubMatch(audit, "pirate1004", "hitMatch") &&
                   HasDirectDamageSubMatch(audit, "pirate1004", "negSleepOrCd") &&
                   HasDirectDamageSubMatch(audit, "halberd1010", "hitMatch") &&
                   HasDirectDamageSubMatch(audit, "firecracker1016", "hitMatch") &&
                   HasDirectDamageSubMatch(audit, "jelly1022", "hitMatch") &&
                   HasDirectDamageSubMatch(audit, "jelly1022", "negInRange5Safe") &&
                   HasDirectDamageSubMatch(audit, "azusa1026", "hitMatch") &&
                   HasDirectDamageSubMatch(audit, "azusa1026", "negHighHandOrDisabled") &&
                   HasDirectDamageSubMatch(audit, "loudmouth1031", "hitMatch") &&
                   HasDirectDamageSubMatch(audit, "omen1038", "hitMatch") &&
                   HasDirectDamageSubMatch(audit, "omen1038", "negDiff0NoCast") &&
                   HasDirectDamageSubMatch(audit, "omen1038", "negNoRemoldTarget") &&
                   HasDirectDamageSubMatch(audit, "chaos1039", "hitMatch") &&
                   HasDirectDamageSubMatch(audit, "chaos1039", "negNoRemoldTarget") &&
                   HasDirectDamageSubMatch(audit, "pinata1040", "hitMatch") &&
                   HasDirectDamageSubMatch(audit, "pinata1040", "negStep0Safe") &&
                   HasDirectDamageSubMatch(audit, "gawu1071", "hitMarked") &&
                   HasDirectDamageSubMatch(audit, "gawu1071", "hitUncondLowHp") &&
                   HasDirectDamageSubMatch(audit, "gawu1071", "negHighHpUnmarked") &&
                   HasDirectDamageSubMatch(audit, "gawu1071", "negUnmarkedOrRange") &&
                   HasDirectDamageSubMatch(audit, "dino1072", "hitMatch") &&
                   HasDirectDamageSubMatch(audit, "bear1073", "hitMatch") &&
                   HasDirectDamageSubMatch(audit, "bear1073", "negCd") &&
                   HasDirectDamageSubMatch(audit, "trendy1076", "hitMatch") &&
                   HasDirectDamageSubMatch(audit, "trendy1076", "hitTieMatch") &&
                   HasDirectDamageSubMatch(audit, "trendy1076", "negInRange6Safe") &&
                   HasDirectDamageSubMatch(audit, "duelist1077", "hitMatch") &&
                   HasDirectDamageSubMatch(audit, "duelist1077", "negOutOfRange") &&
                   HasDirectDamageSubMatch(audit, "archmage1078", "hitMatch") &&
                   HasDirectDamageSubMatch(audit, "dean1019", "hitMatch") &&
                   HasDirectDamageSubMatch(audit, "dean1019", "negNonExtreme");
        }

        private static bool HasSubMatch(MechanicAuditSummary audit, string mechanicKey, string subKey)
        {
            if (audit?.Mechanics == null) return false;
            if (!audit.Mechanics.TryGetValue(mechanicKey, out var counter) || counter?.SubMatches == null) return false;
            return counter.SubMatches.TryGetValue(subKey, out long count) && count > 0;
        }

        private static bool HasRequiredMechanicEffectCoverage(MechanicAuditSummary audit)
        {
            if (audit?.Mechanics == null || audit.Mechanics.Count == 0) return false;
            // V13-R1-M23: Require positive coverage for ALL 4 forced-stop tile buffs + floating bypass + FillingStation + OwnBorn!
            return HasSubMatch(audit, "swallow1043", "hasteReceipt") &&
                   HasSubMatch(audit, "crane1045", "tpAndDamage") &&
                   HasSubMatch(audit, "lonely1048", "grant") &&
                   HasSubMatch(audit, "lonely1048", "expiry") &&
                   HasSubMatch(audit, "phoenix1053", "halfHpCrossing") &&
                   HasSubMatch(audit, "nonAttackingMonsters", "playerTileEncounter") &&
                   HasSubMatch(audit, "specialStopsHero", "roadblockForcedStop") &&
                   HasSubMatch(audit, "specialStopsHero", "reinforcedRoadblockForcedStop") &&
                   HasSubMatch(audit, "specialStopsHero", "gourdDrinkForcedStop") &&
                   HasSubMatch(audit, "specialStopsHero", "immortalBrewForcedStop") &&
                   HasSubMatch(audit, "specialStopsHero", "roadblockFloatingBypass") &&
                   HasSubMatch(audit, "specialStopsHero", "fillingStationStop") &&
                   HasSubMatch(audit, "specialStopsHero", "ownBornStop");
        }

        public static string FormatAccuracy(long hits, long total, int decimals = 4)
        {
            if (total <= 0) return "N/A";
            return (100.0 * hits / total).ToString("F" + decimals, System.Globalization.CultureInfo.InvariantCulture) + "%";
        }

        private static string FormatGate(GateStatus st) => st switch
        {
            GateStatus.Pass => "PASS",
            GateStatus.InsufficientSample => "INSUFFICIENT_SAMPLE",
            _ => "FAIL"
        };

        private static string TrimTrailingSepPreservingRoot(string full)
        {
            if (string.IsNullOrEmpty(full)) return full;
            string root = Path.GetPathRoot(full) ?? string.Empty;
            if (full.Length <= root.Length) return full;
            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static bool HasCaseVaryingLetter(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsLetter(s[i])) return true;
            }
            return false;
        }

        private static string ResolveExactOnDiskComponentName(string parentDir, string component)
        {
            if (string.IsNullOrEmpty(parentDir) || string.IsNullOrEmpty(component)) return component;
            if (OperatingSystem.IsLinux() || !HasCaseVaryingLetter(component)) return component;

            try
            {
                string caseInsensitiveMatch = null;
                int ciCount = 0;
                var opts = new EnumerationOptions
                {
                    AttributesToSkip = 0,
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = false
                };
                foreach (string entry in Directory.EnumerateFileSystemEntries(parentDir, "*", opts))
                {
                    string name = Path.GetFileName(entry);
                    if (string.Equals(name, component, StringComparison.Ordinal))
                    {
                        // Exact-case entry exists on disk (crucial on case-sensitive APFS / NTFS where
                        // "cache" and "CACHE" are distinct sibling directories).
                        return component;
                    }
                    if (string.Equals(name, component, StringComparison.OrdinalIgnoreCase))
                    {
                        caseInsensitiveMatch = name;
                        ciCount++;
                    }
                }
                if (ciCount == 1 && caseInsensitiveMatch != null)
                {
                    return caseInsensitiveMatch;
                }
            }
            catch { }
            return component;
        }

        public static string ResolveCanonicalPath(string path)
        {
            return ResolveCanonicalPathCore(path, 0);
        }

        private static string ResolveCanonicalPathCore(string path, int depth)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string full = TrimTrailingSepPreservingRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(full) || depth > 16) return full;

            try
            {
                // Resolve both symlinks AND actual on-disk component casing from root toward leaf:
                // - On case-sensitive APFS / Linux / case-sensitive NTFS, sibling "cache" and "CACHE"
                //   retain distinct canonical paths.
                // - On case-insensitive APFS / NTFS, an alias like "CACHE" referencing the single
                //   on-disk directory "cache" canonicalizes to "cache" only after verifying OS existence.
                string root = Path.GetPathRoot(full) ?? string.Empty;
                string remainder = full.Substring(root.Length);
                if (OperatingSystem.IsWindows() && root.Length >= 2 && root[1] == ':')
                {
                    root = char.ToUpperInvariant(root[0]) + root.Substring(1);
                }

                string[] parts = remainder.Split(
                    new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                    StringSplitOptions.RemoveEmptyEntries);

                string cur = root;
                bool ancestorExists = string.IsNullOrEmpty(root) || Directory.Exists(root);
                for (int i = 0; i < parts.Length; i++)
                {
                    string part = parts[i];
                    string candidate = string.IsNullOrEmpty(cur) ? part : Path.Combine(cur, part);
                    if (ancestorExists)
                    {
                        bool isFile = File.Exists(candidate);
                        bool isDir = !isFile && Directory.Exists(candidate);
                        if (isFile || isDir)
                        {
                            string exactName = ResolveExactOnDiskComponentName(cur, part);
                            candidate = string.IsNullOrEmpty(cur) ? exactName : Path.Combine(cur, exactName);
                            FileSystemInfo target = isFile
                                ? new FileInfo(candidate).ResolveLinkTarget(returnFinalTarget: true)
                                : new DirectoryInfo(candidate).ResolveLinkTarget(returnFinalTarget: true);
                            if (target != null)
                            {
                                cur = ResolveCanonicalPathCore(target.FullName, depth + 1);
                                ancestorExists = File.Exists(cur) || Directory.Exists(cur);
                                continue;
                            }
                            cur = candidate;
                            continue;
                        }
                        ancestorExists = false;
                    }
                    cur = candidate;
                }
                return TrimTrailingSepPreservingRoot(Path.GetFullPath(cur));
            }
            catch
            {
                return full;
            }
        }

        public static bool AreSameOutputPath(string pathA, string pathB)
        {
            if (string.IsNullOrWhiteSpace(pathA) || string.IsNullOrWhiteSpace(pathB)) return false;
            try
            {
                string normA = ResolveCanonicalPath(pathA);
                string normB = ResolveCanonicalPath(pathB);
                var cmp = (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;
                return string.Equals(normA, normB, cmp);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsNormalizedPathInsideDirectory(string normFile, string normDir, char directorySeparator, StringComparison comparison)
        {
            if (string.IsNullOrEmpty(normFile) || string.IsNullOrEmpty(normDir)) return false;
            if (string.Equals(normFile, normDir, comparison)) return true;
            string prefix = (normDir.EndsWith(directorySeparator) || normDir.EndsWith('/'))
                ? normDir
                : normDir + directorySeparator;
            return normFile.StartsWith(prefix, comparison);
        }

        /// <summary>
        /// Verifies whether <paramref name="filePath"/> resolves inside <paramref name="dirPath"/>
        /// using canonical on-disk path identity and strict Ordinal comparison (fails closed on
        /// case-sensitive volumes such as case-sensitive APFS or when directory identity cannot be confirmed).
        /// </summary>
        public static bool IsPathInsideDirectory(string filePath, string dirPath)
        {
            return IsPathInsideDirectory(filePath, dirPath, StringComparison.Ordinal);
        }

        private static bool IsPathInsideDirectory(string filePath, string dirPath, StringComparison comparison)
        {
            if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(dirPath)) return false;
            try
            {
                string normFile = ResolveCanonicalPath(filePath);
                string normDir = ResolveCanonicalPath(dirPath);
                return IsNormalizedPathInsideDirectory(normFile, normDir, Path.DirectorySeparatorChar, comparison);
            }
            catch
            {
                return false;
            }
        }

        public static bool HaveConflictingOutputPaths(string pathA, string pathB)
        {
            if (string.IsNullOrWhiteSpace(pathA) || string.IsNullOrWhiteSpace(pathB)) return false;
            var conflictCmp = (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            bool Conflicts(string a, string b) => AreSameOutputPath(a, b) ||
                IsPathInsideDirectory(a, b, conflictCmp) || IsPathInsideDirectory(b, a, conflictCmp);

            // Recovery probes both output names for journals before the next publication.
            return Conflicts(pathA, pathB) || Conflicts(GetReportPairJournalPath(pathA), pathB) ||
                Conflicts(GetReportPairJournalPath(pathB), pathA);
        }

        public static void ValidateWritableReportPath(string path, string label)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string full = Path.GetFullPath(path);
            if (Directory.Exists(full))
            {
                throw new ArgumentException($"{label} output path \"{path}\" points to an existing directory.");
            }
            string ancestor = Path.GetDirectoryName(full);
            while (!string.IsNullOrEmpty(ancestor))
            {
                if (File.Exists(ancestor))
                {
                    throw new ArgumentException($"{label} output path \"{path}\" cannot be created because ancestor \"{ancestor}\" is an existing file.");
                }
                string parent = Path.GetDirectoryName(ancestor);
                if (string.Equals(parent, ancestor, StringComparison.Ordinal)) break;
                ancestor = parent;
            }
        }

        private static void WriteBytesFlushed(string path, byte[] bytes)
        {
            using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(true);
        }

        private static bool MatchesStagedBytesExact(string path, long expectedLength, string expectedSha256)
        {
            if (string.IsNullOrEmpty(path) || expectedLength < 0 || string.IsNullOrEmpty(expectedSha256))
                return false;
            try
            {
                byte[] actual = File.ReadAllBytes(path);
                if (actual.Length != expectedLength) return false;
                string actualSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(actual));
                return string.Equals(actualSha, expectedSha256, StringComparison.Ordinal);
            }
            // Absence is a non-match. An unreadable file has unknown ownership and must be retried.
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        private sealed class ReportPublishTarget
        {
            public string FinalPath;
            public string Content;
            public byte[] ContentBytes;
            public string ContentSha256;
            public string TmpPath;
            public string BakPath;
            public bool ExistedBeforeCommit;
            public bool ReplacedExisting;
        }

        private sealed class ReportPairJournalEntry
        {
            public string FinalPath { get; set; }
            public string BakPath { get; set; }
            public string TmpPath { get; set; }
            public long ContentLength { get; set; }
            public string ContentSha256 { get; set; }
            public bool ExistedBeforeCommit { get; set; }
        }

        private sealed class ReportPairJournal
        {
            public int Version { get; set; }
            public List<ReportPairJournalEntry> Targets { get; set; }
        }

        internal static string GetReportPairJournalPath(string firstFinalPath)
        {
            return string.IsNullOrWhiteSpace(firstFinalPath) ? null : firstFinalPath + ".pair.tx";
        }

        private static void WriteReportPairJournalAtomically(string journalPath, List<ReportPublishTarget> targets)
        {
            var journal = new ReportPairJournal
            {
                Version = 1,
                Targets = targets.Select(t => new ReportPairJournalEntry
                {
                    FinalPath = t.FinalPath,
                    BakPath = t.BakPath,
                    TmpPath = t.TmpPath,
                    ContentLength = t.ContentBytes.Length,
                    ContentSha256 = t.ContentSha256,
                    ExistedBeforeCommit = t.ExistedBeforeCommit
                }).ToList()
            };
            byte[] jsonBytes = new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(journal));
            string tmp = journalPath + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                WriteBytesFlushed(tmp, jsonBytes);
                File.Move(tmp, journalPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }

        private static bool RollBackSingleTarget(
            string finalPath,
            string bakPath,
            long expectedLength,
            string expectedSha256,
            bool replacedExisting)
        {
            string rbToken = Guid.NewGuid().ToString("N");
            string rbBak = finalPath + ".rb.bak." + rbToken;
            string rb2Bak = finalPath + ".rb2.bak." + rbToken;
            try
            {
                if (replacedExisting && !string.IsNullOrEmpty(bakPath) && File.Exists(bakPath))
                {
                    // R10-M8: If an external process deleted an ALREADY-COMMITTED report, preserve that
                    // external deletion instead of recreating it from backup!
                    if (!File.Exists(finalPath))
                    {
                        Console.Error.WriteLine($"WARN: Report rollback preserved external deletion of {finalPath} (prior backup kept at {bakPath}).");
                        return true;
                    }

                    // R10-L2: Identify our own output by exact staged byte length + SHA-256 (not decoded string!).
                    if (!MatchesStagedBytesExact(finalPath, expectedLength, expectedSha256))
                    {
                        Console.Error.WriteLine($"WARN: Report rollback preserved external update at {finalPath} (prior backup kept at {bakPath}).");
                        return true;
                    }

                    try
                    {
                        File.Replace(bakPath, finalPath, rbBak, ignoreMetadataErrors: true);
                    }
                    catch (Exception rbEx)
                    {
                        if (!File.Exists(finalPath) && File.Exists(rbBak))
                            try { File.Move(rbBak, finalPath, overwrite: false); } catch { }
                        if (!File.Exists(finalPath) && File.Exists(bakPath))
                            try { File.Move(bakPath, finalPath, overwrite: false); } catch { }
                        Console.Error.WriteLine($"WARN: Report rollback replace failed for {finalPath}: {rbEx.Message}");
                        return false;
                    }

                    if (MatchesStagedBytesExact(rbBak, expectedLength, expectedSha256))
                    {
                        try { File.Delete(rbBak); } catch { }
                    }
                    else if (File.Exists(rbBak))
                    {
                        // Another writer updated FinalPath right before rollback Replace! Restore their file!
                        try
                        {
                            File.Replace(rbBak, finalPath, rb2Bak, ignoreMetadataErrors: true);
                            if (File.Exists(rb2Bak))
                            {
                                Console.Error.WriteLine($"WARN: Restored newer external report at {finalPath} (prior version preserved at {rb2Bak}).");
                            }
                        }
                        catch (Exception restoreEx)
                        {
                            if (!File.Exists(finalPath) && File.Exists(rb2Bak))
                                try { File.Move(rb2Bak, finalPath, overwrite: false); } catch { }
                            if (!File.Exists(finalPath) && File.Exists(rbBak))
                                try { File.Move(rbBak, finalPath, overwrite: false); } catch { }
                            Console.Error.WriteLine($"WARN: Failed to restore external report at {finalPath}: {restoreEx.Message} (copies: {rbBak}, {rb2Bak})");
                            return false;
                        }
                    }
                }
                else if (!replacedExisting && File.Exists(finalPath))
                {
                    // R10-L2: Compare exact staged byte length + SHA-256 before quarantine-move AND before deletion!
                    if (!MatchesStagedBytesExact(finalPath, expectedLength, expectedSha256))
                    {
                        Console.Error.WriteLine($"WARN: Report rollback did not delete externally updated {finalPath}.");
                        return true;
                    }
                    File.Move(finalPath, rbBak, overwrite: false);
                    if (MatchesStagedBytesExact(rbBak, expectedLength, expectedSha256))
                    {
                        try { File.Delete(rbBak); } catch { }
                    }
                    else if (File.Exists(rbBak))
                    {
                        try { File.Move(rbBak, finalPath, overwrite: false); }
                        catch
                        {
                            Console.Error.WriteLine($"WARN: Preserved external report copy at {rbBak}.");
                            return false;
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"WARN: Report rollback error for {finalPath}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// R10-M9: Reconciles any interrupted multi-report commit journal left behind by process termination
        /// between JSON and Markdown publication. Returns true if an interrupted journal was found and reconciled.
        /// </summary>
        internal static bool ReconcileReportPairJournalIfPresent(string jsonOut, string mdOut)
        {
            var targets = new List<ReportPublishTarget>(2);
            if (!string.IsNullOrWhiteSpace(jsonOut)) targets.Add(new ReportPublishTarget { FinalPath = Path.GetFullPath(jsonOut) });
            if (!string.IsNullOrWhiteSpace(mdOut)) targets.Add(new ReportPublishTarget { FinalPath = Path.GetFullPath(mdOut) });
            if (targets.Count == 0) return false;
            var mutexes = AcquireSortedReportMutexes(targets);
            try
            {
                return ReconcileInterruptedReportPairTxLocked(targets);
            }
            finally
            {
                ReleaseReportMutexes(mutexes);
            }
        }

        private static bool ReconcileInterruptedReportPairTxLocked(List<ReportPublishTarget> targets)
        {
            bool reconciledAny = false;
            var seenJournals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int ti = 0; ti < targets.Count; ti++)
            {
                string jPath = GetReportPairJournalPath(targets[ti].FinalPath);
                if (string.IsNullOrEmpty(jPath) || !seenJournals.Add(jPath) || !File.Exists(jPath)) continue;

                ReportPairJournal journal;
                try
                {
                    string raw = File.ReadAllText(jPath, new UTF8Encoding(false));
                    journal = JsonSerializer.Deserialize<ReportPairJournal>(raw);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"WARN: Failed to read interrupted report pair journal {jPath}: {ex.Message}");
                    throw;
                }
                if (journal?.Version != 1 || journal.Targets?.Count != 2 ||
                    journal.Targets.Any(e => string.IsNullOrEmpty(e?.FinalPath) || e.ContentSha256?.Length != 64) ||
                    !AreSameOutputPath(journal.Targets[0].FinalPath, targets[ti].FinalPath))
                {
                    // Continuing could overwrite this unrelated file when publishing a new pair.
                    throw new InvalidDataException($"Unrecognized report pair journal at {jPath}. File preserved.");
                }

                // Check whether ALL targets already hold the crashed transaction's exact staged bytes
                // (meaning crash happened AFTER all targets committed, right before cleanup!).
                bool allCommitted = true;
                for (int i = 0; i < journal.Targets.Count; i++)
                {
                    var e = journal.Targets[i];
                    if (string.IsNullOrEmpty(e?.FinalPath) || !MatchesStagedBytesExact(e.FinalPath, e.ContentLength, e.ContentSha256))
                    {
                        allCommitted = false;
                        break;
                    }
                }

                if (allCommitted)
                {
                    for (int i = 0; i < journal.Targets.Count; i++)
                    {
                        var e = journal.Targets[i];
                        try { if (!string.IsNullOrEmpty(e?.BakPath) && File.Exists(e.BakPath)) File.Delete(e.BakPath); } catch { }
                        try { if (!string.IsNullOrEmpty(e?.TmpPath) && File.Exists(e.TmpPath)) File.Delete(e.TmpPath); } catch { }
                    }
                    try { File.Delete(jPath); } catch { }
                    reconciledAny = true;
                    continue;
                }

                // Partial commit detected: roll back any already-committed target and clean up interrupted temp files!
                for (int i = journal.Targets.Count - 1; i >= 0; i--)
                {
                    var e = journal.Targets[i];
                    if (e == null || string.IsNullOrEmpty(e.FinalPath)) continue;
                    bool hasBak = !string.IsNullOrEmpty(e.BakPath) && File.Exists(e.BakPath);
                    bool hasTmp = !string.IsNullOrEmpty(e.TmpPath) && File.Exists(e.TmpPath);
                    if (hasBak && hasTmp && !File.Exists(e.FinalPath))
                    {
                        // Interrupted File.Replace (1177) on this exact target: restore prior report from backup.
                        File.Move(e.BakPath, e.FinalPath, overwrite: false);
                    }
                    else if (hasBak)
                    {
                        if (!RollBackSingleTarget(e.FinalPath, e.BakPath, e.ContentLength, e.ContentSha256, replacedExisting: true))
                            throw new IOException($"Report rollback incomplete for {e.FinalPath}. Retry with journal {jPath}.");
                    }
                    else if (!e.ExistedBeforeCommit && File.Exists(e.FinalPath))
                    {
                        if (!RollBackSingleTarget(e.FinalPath, null, e.ContentLength, e.ContentSha256, replacedExisting: false))
                            throw new IOException($"Report rollback incomplete for {e.FinalPath}. Retry with journal {jPath}.");
                    }
                    try { if (hasTmp && File.Exists(e.TmpPath)) File.Delete(e.TmpPath); } catch { }
                }
                File.Delete(jPath);
                reconciledAny = true;
            }
            return reconciledAny;
        }

        private static List<System.Threading.Mutex> AcquireSortedReportMutexes(List<ReportPublishTarget> targets)
        {
            var keys = targets
                .Select(t => ResolveCanonicalPath(t.FinalPath) ?? Path.GetFullPath(t.FinalPath))
                .Select(p => (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) ? p.ToLowerInvariant() : p)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToList();
            var acquired = new List<System.Threading.Mutex>(keys.Count);
            try
            {
                for (int i = 0; i < keys.Count; i++)
                {
                    byte[] hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(keys[i]));
                    string name = "Local\\MPP_Report_" + Convert.ToHexString(hash, 0, 16);
                    var m = new System.Threading.Mutex(false, name);
                    bool ok;
                    try { ok = m.WaitOne(15000); }
                    catch (System.Threading.AbandonedMutexException) { ok = true; }
                    if (!ok)
                    {
                        m.Dispose();
                        throw new IOException($"Timed out acquiring report publish lock for \"{keys[i]}\".");
                    }
                    acquired.Add(m);
                }
                return acquired;
            }
            catch
            {
                ReleaseReportMutexes(acquired);
                throw;
            }
        }

        private static void ReleaseReportMutexes(List<System.Threading.Mutex> mutexes)
        {
            if (mutexes == null) return;
            for (int i = mutexes.Count - 1; i >= 0; i--)
            {
                try { mutexes[i].ReleaseMutex(); } catch { }
                try { mutexes[i].Dispose(); } catch { }
            }
        }

        internal static Action<string> TestHookAfterFirstReportCommit { get; set; }

        private static void CommitReportsTransactionally(string jsonOut, string jsonContent, string mdOut, string mdContent)
        {
            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            var targets = new List<ReportPublishTarget>(2);
            if (!string.IsNullOrWhiteSpace(jsonOut))
            {
                string full = Path.GetFullPath(jsonOut);
                string dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string token = Guid.NewGuid().ToString("N");
                byte[] bytes = utf8NoBom.GetBytes(jsonContent);
                targets.Add(new ReportPublishTarget
                {
                    FinalPath = full,
                    Content = jsonContent,
                    ContentBytes = bytes,
                    ContentSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),
                    TmpPath = full + ".tmp." + token,
                    BakPath = full + ".bak." + token
                });
            }
            if (!string.IsNullOrWhiteSpace(mdOut))
            {
                string full = Path.GetFullPath(mdOut);
                string dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string token = Guid.NewGuid().ToString("N");
                byte[] bytes = utf8NoBom.GetBytes(mdContent);
                targets.Add(new ReportPublishTarget
                {
                    FinalPath = full,
                    Content = mdContent,
                    ContentBytes = bytes,
                    ContentSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),
                    TmpPath = full + ".tmp." + token,
                    BakPath = full + ".bak." + token
                });
            }
            if (targets.Count == 0) return;

            // R8-M3 + R10-M9: Serialize concurrent report writers in canonical path order, reconcile any
            // interrupted prior pair transaction journal, and journal multi-report commits before touching targets!
            var mutexes = AcquireSortedReportMutexes(targets);
            int committedCount = 0;
            string pairJournalPath = targets.Count >= 2 ? GetReportPairJournalPath(targets[0].FinalPath) : null;
            bool wroteJournal = false;
            bool rollbackComplete = true;
            try
            {
                ReconcileInterruptedReportPairTxLocked(targets);

                for (int i = 0; i < targets.Count; i++)
                {
                    targets[i].ExistedBeforeCommit = File.Exists(targets[i].FinalPath);
                    WriteBytesFlushed(targets[i].TmpPath, targets[i].ContentBytes);
                }

                if (pairJournalPath != null)
                {
                    WriteReportPairJournalAtomically(pairJournalPath, targets);
                    wroteJournal = true;
                }

                for (int i = 0; i < targets.Count; i++)
                {
                    var item = targets[i];
                    if (File.Exists(item.FinalPath))
                    {
                        File.Replace(item.TmpPath, item.FinalPath, item.BakPath, ignoreMetadataErrors: true);
                        item.ReplacedExisting = true;
                    }
                    else
                    {
                        try
                        {
                            File.Move(item.TmpPath, item.FinalPath, overwrite: false);
                            item.ReplacedExisting = false;
                        }
                        catch (IOException) when (File.Exists(item.FinalPath))
                        {
                            File.Replace(item.TmpPath, item.FinalPath, item.BakPath, ignoreMetadataErrors: true);
                            item.ReplacedExisting = true;
                        }
                    }
                    committedCount = i + 1;
                    if (committedCount == 1)
                    {
                        TestHookAfterFirstReportCommit?.Invoke(item.FinalPath);
                    }
                }

                for (int i = 0; i < targets.Count; i++)
                {
                    try { if (File.Exists(targets[i].BakPath)) File.Delete(targets[i].BakPath); } catch { }
                }
                if (wroteJournal)
                {
                    try { if (File.Exists(pairJournalPath)) File.Delete(pairJournalPath); } catch { }
                }
            }
            catch
            {
                // R9-H10 + R10-M8 + R10-L2: Verified non-destructive compensation using exact byte length + SHA-256,
                // preserving external edits AND external deletions of already-committed reports!
                for (int i = committedCount - 1; i >= 0; i--)
                {
                    var item = targets[i];
                    rollbackComplete &= RollBackSingleTarget(item.FinalPath, item.BakPath, item.ContentBytes.Length, item.ContentSha256, item.ReplacedExisting);
                }
                // Restrict missing-path restoration STRICTLY to the particular replacement known to have failed!
                if (committedCount < targets.Count)
                {
                    var failed = targets[committedCount];
                    try
                    {
                        if (!File.Exists(failed.FinalPath) && File.Exists(failed.BakPath))
                            File.Move(failed.BakPath, failed.FinalPath, overwrite: false);
                    }
                    catch { rollbackComplete = false; }
                }
                if (wroteJournal && rollbackComplete)
                {
                    try { if (File.Exists(pairJournalPath)) File.Delete(pairJournalPath); } catch { }
                }
                throw;
            }
            finally
            {
                for (int i = 0; rollbackComplete && i < targets.Count; i++)
                {
                    try { if (File.Exists(targets[i].TmpPath)) File.Delete(targets[i].TmpPath); } catch { }
                }
                ReleaseReportMutexes(mutexes);
            }
        }

        public static bool PrintAndExport(
            CertificationSummary s,
            BoardCatalog catalog,
            double elapsedSec,
            GateThresholds t,
            string jsonOut,
            string mdOut)
        {
            if (HaveConflictingOutputPaths(jsonOut, mdOut))
            {
                throw new ArgumentException("JSON, Markdown and report journal paths must be distinct and cannot be ancestors of each other.");
            }
            ValidateWritableReportPath(jsonOut, "JSON");
            ValidateWritableReportPath(mdOut, "Markdown");
            var eval = EvaluateGates(s, t);
            bool passed = eval.Passed;
            long aggroDetHits = eval.AggroDetHits;
            long aggroDetTotal = eval.AggroDetTotal;
            long aggroProbTotal = eval.AggroProbTotal;
            double? aggroAcc = eval.AggroAccuracy;
            double? wLow = eval.WilsonLow;
            double? wHigh = eval.WilsonHigh;
            double? thiefAcc = eval.ThiefAccuracy;
            double worstZ = eval.WorstAbsZ;
            var thiefB = s.Buckets["ThiefFork"];
            string wilsonStr = (wLow.HasValue && wHigh.HasValue)
                ? $"[{wLow.Value * 100:F4}%, {wHigh.Value * 100:F4}%]"
                : "[N/A]";

            // Build and transactionally commit BOTH reports BEFORE printing the PASSED/FAILED banner
            // so a failed report write can never emit a contradictory PASSED banner or split JSON/MD pair!
            string jsonContent = null;
            if (!string.IsNullOrWhiteSpace(jsonOut))
            {
                var payload = new
                {
                    generatedAtUtc = DateTime.UtcNow.ToString("O"),
                    passed,
                    allGatesPassed = eval.AllGatesPassed,
                    requireAllGates = eval.RequireAllGates,
                    elapsedSeconds = Math.Round(elapsedSec, 2),
                    replays = new
                    {
                        s.ReplaysAttempted,
                        uniqueAttempted = eval.UniqueAttempted,
                        s.DuplicateReplays,
                        s.ReplaysVerified,
                        s.SkippedNonPve,
                        s.MissingMap,
                        s.DownloadFailed,
                        s.TruncatedOrCorrupt,
                        s.ParseErrors,
                        s.MissingPredictions,
                        s.OutOfSupportPredictions,
                        s.IllegalMoveEdges,
                        s.UnresolvedActorForks,
                        s.CacheWriteFailedReplays,
                        illegalMoveEdgeSamples = s.IllegalMoveEdgeSamples.Take(15),
                        unresolvedActorForkSamples = s.UnresolvedActorForkSamples.Take(15)
                    },
                    gates = new
                    {
                        coverageGate = FormatGate(eval.CoverageGate),
                        aggroGate = FormatGate(eval.AggroGate),
                        thiefGate = FormatGate(eval.ThiefGate),
                        calibGate = FormatGate(eval.CalibrationGate),
                        mechanicGate = FormatGate(eval.MechanicGate),
                        directDamageGate = FormatGate(eval.DirectDamageGate),
                        allGatesPassed = eval.AllGatesPassed,
                        requireAllGates = eval.RequireAllGates,
                        minDetAcc = t.MinDetAccuracy,
                        minThiefAcc = t.MinThiefAccuracy,
                        maxAbsZ = t.MaxAbsZ,
                        minAggroSamples = t.MinAggroSamples,
                        minThiefSamples = t.MinThiefSamples,
                        minCalibratedBins = t.MinCalibratedBins,
                        maxDownloadFailRatio = t.MaxDownloadFailRatio,
                        worstAbsZ = double.IsFinite(worstZ) ? worstZ : (double?)null,
                        worstAbsZStatus = double.IsNaN(worstZ) ? "NaN" : (double.IsPositiveInfinity(worstZ) ? "+Infinity" : "finite"),
                        evaluatedBins = eval.EvaluatedBins
                    },
                    aggressiveDeterministic = new { hits = aggroDetHits, total = aggroDetTotal, accuracy = aggroAcc, wilson95Low = wLow, wilson95High = wHigh },
                    thiefDeterministic = new { hits = thiefB.DetHits, total = thiefB.DetTotal, probTotal = thiefB.ProbTotal, accuracy = thiefAcc },
                    buckets = s.Buckets.Values.Select(b => new
                    {
                        b.Key,
                        b.Name,
                        b.Total,
                        b.DetHits,
                        b.DetTotal,
                        b.ProbTotal,
                        detMismatchCount = b.DetTotal - b.DetHits,
                        outOfSupportCount = b.OutOfSupport,
                        mismatchCount = (b.DetTotal - b.DetHits) + b.OutOfSupport,
                        samples = b.Mismatches.Take(15)
                    }),
                    byMap = s.ByMap.OrderBy(k => k.Key).Select(k => new { mapId = k.Key, mapName = catalog.GetMapName(k.Key), k.Value.Replays, k.Value.DetHits, k.Value.DetTotal, k.Value.ProbTotal, k.Value.ThiefDetHits, k.Value.ThiefDetTotal, k.Value.ThiefProbTotal }),
                    byMapDifficulty = s.ByMapDifficulty.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => new { cell = k.Key, k.Value.Replays, k.Value.DetHits, k.Value.DetTotal, k.Value.ProbTotal, k.Value.ThiefDetHits, k.Value.ThiefDetTotal, k.Value.ThiefProbTotal }),
                    byMapVariantDifficulty = s.ByMapVariantDifficulty.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => new { cell = k.Key, k.Value.Replays, k.Value.DetHits, k.Value.DetTotal, k.Value.ProbTotal, k.Value.ThiefDetHits, k.Value.ThiefDetTotal, k.Value.ThiefProbTotal }),
                    calibration = eval.CalibrationRows.Select(r => new { bin = r.Bin, n = r.N, predicted = r.Predicted, observed = r.Observed, diff = r.Diff, z = r.JsonZ, zStatus = r.ZStatus, shapes = r.Shapes }),
                    frontAudit = s.FrontAudit,
                    mechanicAudit = new
                    {
                        totalMismatches = s.MechanicAudit.TotalMismatches,
                        mechanics = s.MechanicAudit.Mechanics.Values.Select(m => new
                        {
                            key = m.Key,
                            name = m.Name,
                            opportunities = m.Opportunities,
                            observations = m.Observations,
                            matches = m.Matches,
                            mismatches = m.Mismatches,
                            unresolved = m.Unresolved,
                            subMatches = m.SubMatches,
                            samples = m.Samples.Take(15)
                        })
                    },
                    directDamageAudit = new
                    {
                        totalMismatches = s.DirectDamageAudit.TotalMismatches,
                        skills = s.DirectDamageAudit.Skills.Values.Select(m => new
                        {
                            key = m.Key,
                            name = m.Name,
                            opportunities = m.Opportunities,
                            observations = m.Observations,
                            matches = m.Matches,
                            mismatches = m.Mismatches,
                            unresolved = m.Unresolved,
                            subMatches = m.SubMatches,
                            samples = m.Samples.Take(15)
                        })
                    }
                };
                jsonContent = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
            }

            string mdContent = null;
            if (!string.IsNullOrWhiteSpace(mdOut))
            {
                var sb = new StringBuilder();
                sb.AppendLine($"# Replay Certification Report ({(passed ? "PASSED" : "FAILED")})");
                sb.AppendLine();
                sb.AppendLine($"- **Verified PVE Replays**: {s.ReplaysVerified:N0} ({s.ByMap.Count} maps, {elapsedSec:F1}s)");
                sb.AppendLine($"- **Aggressive 100%-Deterministic Accuracy**: **{aggroDetHits:N0} / {aggroDetTotal:N0} = {FormatAccuracy(aggroDetHits, aggroDetTotal)}** (95% Wilson `{wilsonStr}`)");
                sb.AppendLine($"- **Thief 100%-Deterministic Accuracy**: **{thiefB.DetHits:N0} / {thiefB.DetTotal:N0} = {FormatAccuracy(thiefB.DetHits, thiefB.DetTotal)}** (multi-branch: {thiefB.ProbTotal:N0})");
                sb.AppendLine($"- **Probabilistic Multi-Branch Calibration**: {aggroProbTotal:N0} forks, {eval.EvaluatedBins} bins, max `|z| = {worstZ:F2}`");
                sb.AppendLine($"- **Mechanic Audit Gate**: `{FormatGate(eval.MechanicGate)}` (mismatches: {s.MechanicAudit.TotalMismatches:N0})");
                sb.AppendLine($"- **Direct Damage Audit Gate**: `{FormatGate(eval.DirectDamageGate)}` (mismatches: {s.DirectDamageAudit.TotalMismatches:N0})");
                sb.AppendLine($"- **Strict All-6-Gates Pass**: `{(eval.AllGatesPassed ? "PASS" : "NOT_ALL_PASSED")}` (requireAllGates={eval.RequireAllGates})");
                sb.AppendLine();
                sb.AppendLine("| Bucket | Total | Det Hits / Total | Accuracy | Multi-Branch |");
                sb.AppendLine("| --- | ---: | ---: | ---: | ---: |");
                foreach (var b in s.Buckets.Values)
                {
                    sb.AppendLine($"| {b.Name} | {b.Total:N0} | {b.DetHits:N0} / {b.DetTotal:N0} | {FormatAccuracy(b.DetHits, b.DetTotal)} | {b.ProbTotal:N0} |");
                }
                sb.AppendLine();
                sb.AppendLine("| Map ID | Map Name | Replays | Det Hits / Total | Accuracy | Multi-Branch |");
                sb.AppendLine("| --- | --- | ---: | ---: | ---: | ---: |");
                foreach (var kv in s.ByMap.OrderBy(k => k.Key))
                {
                    var ms = kv.Value;
                    sb.AppendLine($"| {kv.Key} | {catalog.GetMapName(kv.Key)} | {ms.Replays:N0} | {ms.DetHits:N0} / {ms.DetTotal:N0} | {FormatAccuracy(ms.DetHits, ms.DetTotal)} | {ms.ProbTotal:N0} |");
                }
                if (s.ByMapDifficulty.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("| Map:Difficulty | Replays | Det Hits / Total | Accuracy | Multi-Branch |");
                    sb.AppendLine("| --- | ---: | ---: | ---: | ---: |");
                    foreach (var kv in s.ByMapDifficulty.OrderBy(k => k.Key, StringComparer.Ordinal))
                    {
                        var ms = kv.Value;
                        sb.AppendLine($"| {kv.Key} | {ms.Replays:N0} | {ms.DetHits:N0} / {ms.DetTotal:N0} | {FormatAccuracy(ms.DetHits, ms.DetTotal)} | {ms.ProbTotal:N0} |");
                    }
                }
                if (s.ByMapVariantDifficulty.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("| Map:Variant:Difficulty | Replays | Det Hits / Total | Accuracy | Multi-Branch |");
                    sb.AppendLine("| --- | ---: | ---: | ---: | ---: |");
                    foreach (var kv in s.ByMapVariantDifficulty.OrderBy(k => k.Key, StringComparer.Ordinal))
                    {
                        var ms = kv.Value;
                        sb.AppendLine($"| {kv.Key} | {ms.Replays:N0} | {ms.DetHits:N0} / {ms.DetTotal:N0} | {FormatAccuracy(ms.DetHits, ms.DetTotal)} | {ms.ProbTotal:N0} |");
                    }
                }
                if (s.MechanicAudit.Mechanics.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("| Mechanic | Opportunities | Observations | Matches | Mismatches | Unresolved | Effect Breakdown |");
                    sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | --- |");
                    foreach (var m in s.MechanicAudit.Mechanics.Values)
                    {
                        string subBreakdown = (m.SubMatches != null && m.SubMatches.Count > 0)
                            ? string.Join(", ", m.SubMatches.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key}={k.Value:N0}"))
                            : "—";
                        sb.AppendLine($"| {m.Name} | {m.Opportunities:N0} | {m.Observations:N0} | {m.Matches:N0} | {m.Mismatches:N0} | {m.Unresolved:N0} | {subBreakdown} |");
                    }
                    // R2-L3: Emit bounded mismatch samples in Markdown so Markdown-only readers can diagnose failures!
                    var failedMechanics = s.MechanicAudit.Mechanics.Values.Where(m => m.Mismatches > 0 && m.Samples.Count > 0).ToList();
                    if (failedMechanics.Count > 0)
                    {
                        sb.AppendLine();
                        sb.AppendLine("## Mechanic Mismatch Samples");
                        foreach (var m in failedMechanics)
                        {
                            sb.AppendLine($"- **{m.Name}** (`{m.Key}`, {m.Mismatches:N0} mismatches):");
                            foreach (var sample in m.Samples.Take(15))
                            {
                                sb.AppendLine($"  - `{sample}`");
                            }
                        }
                    }
                }
                if (s.DirectDamageAudit.Skills.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("| Direct-Damage Skill | Opportunities | Observations | Matches | Mismatches | Unresolved | Effect Breakdown |");
                    sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | --- |");
                    foreach (var m in s.DirectDamageAudit.Skills.Values)
                    {
                        string subBreakdown = (m.SubMatches != null && m.SubMatches.Count > 0)
                            ? string.Join(", ", m.SubMatches.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key}={k.Value:N0}"))
                            : "—";
                        sb.AppendLine($"| {m.Name} | {m.Opportunities:N0} | {m.Observations:N0} | {m.Matches:N0} | {m.Mismatches:N0} | {m.Unresolved:N0} | {subBreakdown} |");
                    }
                    var failedDd = s.DirectDamageAudit.Skills.Values.Where(m => m.Mismatches > 0 && m.Samples.Count > 0).ToList();
                    if (failedDd.Count > 0)
                    {
                        sb.AppendLine();
                        sb.AppendLine("## Direct-Damage Mismatch Samples");
                        foreach (var m in failedDd)
                        {
                            sb.AppendLine($"- **{m.Name}** (`{m.Key}`, {m.Mismatches:N0} mismatches):");
                            foreach (var sample in m.Samples.Take(15))
                            {
                                sb.AppendLine($"  - `{sample}`");
                            }
                        }
                    }
                }
                mdContent = sb.ToString();
            }

            CommitReportsTransactionally(jsonOut, jsonContent, mdOut, mdContent);

            Console.WriteLine();
            Console.WriteLine("=========================================================================");
            Console.WriteLine($"REPLAY CERTIFICATION {(passed ? "PASSED" : "FAILED")} | {s.ReplaysVerified:N0} PVE replays in {elapsedSec:F1}s");
            Console.WriteLine($"  Attempted={s.ReplaysAttempted:N0}, Verified={s.ReplaysVerified:N0}, NonPVE={s.SkippedNonPve}, MissingMap={s.MissingMap}, DownloadFail={s.DownloadFailed}, Corrupt={s.TruncatedOrCorrupt}, Err={s.ParseErrors}, MissingPred={s.MissingPredictions}, OutOfSupport={s.OutOfSupportPredictions}, IllegalEdge={s.IllegalMoveEdges}, UnresolvedActor={s.UnresolvedActorForks}");
            Console.WriteLine("=========================================================================");

            foreach (var b in s.Buckets.Values)
            {
                string accStr = FormatAccuracy(b.DetHits, b.DetTotal, 3);
                Console.WriteLine($"  {b.Name,-44} Total={b.Total,7:N0} | Det={b.DetHits,7:N0}/{b.DetTotal,-7:N0} ({accStr,8}) | Prob={b.ProbTotal,5:N0}");
            }
            Console.WriteLine("-------------------------------------------------------------------------");
            Console.WriteLine($"  [GATE 0] Coverage & Integrity: verified={s.ReplaysVerified:N0}/{s.ReplaysAttempted:N0} (dlFail={eval.DownloadFailRatio * 100:F2}% <= {t.MaxDownloadFailRatio * 100:F1}%, corrupt={s.TruncatedOrCorrupt}, missingPred={s.MissingPredictions}, outOfSupport={s.OutOfSupportPredictions}, illegalEdge={s.IllegalMoveEdges}, unresolvedActor={s.UnresolvedActorForks}, cacheWriteFail={s.CacheWriteFailedReplays}, bucketSumOk={eval.BucketCountsConsistent}) => {FormatGate(eval.CoverageGate)}");
            Console.WriteLine($"  [GATE 1] Aggressive 100%-Det : {aggroDetHits:N0}/{aggroDetTotal:N0} = {FormatAccuracy(aggroDetHits, aggroDetTotal)} (95% Wilson {wilsonStr}, req >= {t.MinDetAccuracy * 100:F2}%, n >= {t.MinAggroSamples}) => {FormatGate(eval.AggroGate)}");
            Console.WriteLine($"  [GATE 2] Thief 100%-Det      : {thiefB.DetHits:N0}/{thiefB.DetTotal:N0} = {FormatAccuracy(thiefB.DetHits, thiefB.DetTotal)} (multi-branch={thiefB.ProbTotal:N0}, req >= {t.MinThiefAccuracy * 100:F2}%, n >= {t.MinThiefSamples}) => {FormatGate(eval.ThiefGate)}");
            Console.WriteLine($"  [GATE 3] Prob Calibration    : {aggroProbTotal:N0} multi-branch forks, {eval.EvaluatedBins} bins (n>=30), max |z|={worstZ:F2} (req <= {t.MaxAbsZ:F1}) => {FormatGate(eval.CalibrationGate)}");
            long mechObs = s.MechanicAudit.Mechanics.Values.Sum(m => m.Observations);
            int mechCovered = s.MechanicAudit.Mechanics.Values.Count(m => m.Observations > 0);
            Console.WriteLine($"  [GATE 4] Mechanic Audit      : {mechCovered}/{s.MechanicAudit.Mechanics.Count} mechanics covered, obs={mechObs:N0}, mismatches={s.MechanicAudit.TotalMismatches:N0} => {FormatGate(eval.MechanicGate)}");
            long ddObs = s.DirectDamageAudit.Skills.Values.Sum(m => m.Observations);
            int ddCovered = s.DirectDamageAudit.Skills.Values.Count(m => m.Observations > 0);
            Console.WriteLine($"  [GATE 5] Direct Damage Audit : {ddCovered}/{s.DirectDamageAudit.Skills.Count} skills covered, obs={ddObs:N0}, mismatches={s.DirectDamageAudit.TotalMismatches:N0} => {FormatGate(eval.DirectDamageGate)}");
            Console.WriteLine($"  [ALL 6 ] Strict All-Gates    : {(eval.AllGatesPassed ? "PASS" : "NOT_ALL_PASSED")} (requireAllGates={eval.RequireAllGates})");
            Console.WriteLine("-------------------------------------------------------------------------");

            Console.WriteLine("\n=== PER-MAP BREAKDOWN ===");
            foreach (var kv in s.ByMap.OrderBy(k => k.Key))
            {
                var ms = kv.Value;
                string accStr = FormatAccuracy(ms.DetHits, ms.DetTotal, 3);
                Console.WriteLine($"  {kv.Key} ({catalog.GetMapName(kv.Key),-8}): replays={ms.Replays,4:N0} | Det={ms.DetHits,7:N0}/{ms.DetTotal,-7:N0} ({accStr,8}) | Prob={ms.ProbTotal,5:N0} | Thief={ms.ThiefDetHits}/{ms.ThiefDetTotal} (+{ms.ThiefProbTotal} prob)");
            }

            Console.WriteLine("\n=== PROBABILISTIC BRANCH CALIBRATION (n >= 20) ===");
            foreach (var row in eval.CalibrationRows)
            {
                string zText = double.IsFinite(row.RawZ) ? row.RawZ.ToString("+0.00;-0.00;0.00", System.Globalization.CultureInfo.InvariantCulture) : row.ZStatus;
                Console.WriteLine($"  Bin {row.Bin,-8}: n={row.N,6:N0} | Pred={row.Predicted * 100,6:F2}% | Obs={row.Observed * 100,6:F2}% | Diff={row.Diff * 100:+0.00;-0.00;0.00}% | z={zText}");
            }

            var fa = s.FrontAudit;
            Console.WriteLine("\n=== FORK-START CURRENT-FACING AUDIT ===");
            Console.WriteLine($"  Spawn     Front==1: {fa.SpawnF1Actual:N0}/{fa.SpawnF1:N0} followed Front[0] (vs {fa.SpawnF1RedBlue:N0} RedBlue)");
            Console.WriteLine($"  Stopped   Front==1: {fa.StopF1Actual:N0}/{fa.StopF1:N0} followed Front[0] (vs {fa.StopF1RedBlue:N0} RedBlue)");
            Console.WriteLine($"  Stopped   Front>=2: {fa.StopMultiRedBlue:N0}/{fa.StopMulti:N0} followed RedBlue within FrontNodeIds");
            Console.WriteLine($"  PostCmbt  Front>=2: {fa.PostCombatMultiRedBlue:N0}/{fa.PostCombatMulti:N0} followed RedBlue within FrontNodeIds");

            Console.WriteLine("\n=== SAMPLE MISMATCHES ===");
            if (s.IllegalMoveEdgeSamples.Count > 0)
            {
                Console.WriteLine($"--- IllegalMoveEdges (count={s.IllegalMoveEdges}, showing up to {s.IllegalMoveEdgeSamples.Count}) ---");
                foreach (var sample in s.IllegalMoveEdgeSamples.Take(15)) Console.WriteLine("  " + sample);
            }
            if (s.UnresolvedActorForkSamples.Count > 0)
            {
                Console.WriteLine($"--- UnresolvedActorForks (count={s.UnresolvedActorForks}, showing up to {s.UnresolvedActorForkSamples.Count}) ---");
                foreach (var sample in s.UnresolvedActorForkSamples.Take(15)) Console.WriteLine("  " + sample);
            }
            foreach (var b in s.Buckets.Values)
            {
                if (b.Mismatches.Count == 0) continue;
                long detMismatch = b.DetTotal - b.DetHits;
                long totalMismatch = detMismatch + b.OutOfSupport;
                Console.WriteLine($"--- {b.Name} (mismatches={totalMismatch}, detMismatch={detMismatch}, outOfSupport={b.OutOfSupport}, showing up to {b.Mismatches.Count}) ---");
                foreach (var m in b.Mismatches.Take(12)) Console.WriteLine("  " + m);
            }
            foreach (var mc in s.MechanicAudit.Mechanics.Values)
            {
                if (mc.Mismatches == 0) continue;
                Console.WriteLine($"--- Mechanic {mc.Key} ({mc.Name}, mismatches={mc.Mismatches}, showing up to {mc.Samples.Count}) ---");
                foreach (var ms in mc.Samples.Take(12)) Console.WriteLine("  " + ms);
            }
            foreach (var dc in s.DirectDamageAudit.Skills.Values)
            {
                if (dc.Mismatches == 0) continue;
                Console.WriteLine($"--- DirectDamage {dc.Key} ({dc.Name}, mismatches={dc.Mismatches}, showing up to {dc.Samples.Count}) ---");
                foreach (var ms in dc.Samples.Take(12)) Console.WriteLine("  " + ms);
            }

            if (!string.IsNullOrWhiteSpace(jsonOut)) Console.WriteLine($"\nWrote JSON report: {jsonOut}");
            if (!string.IsNullOrWhiteSpace(mdOut)) Console.WriteLine($"Wrote Markdown report: {mdOut}");

            return passed;
        }
    }
}
