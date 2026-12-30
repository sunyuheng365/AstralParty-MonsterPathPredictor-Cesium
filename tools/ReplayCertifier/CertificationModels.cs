using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.ReplayCertifier
{
    public sealed class BucketStats
    {
        public string Key;
        public string Name;
        public long Total;
        public long DetTotal;
        public long DetHits;
        public long ProbTotal;
        public long OutOfSupport;
        public List<string> Mismatches = new();

        public void MergeFrom(BucketStats other, int maxSamples = 25)
        {
            Total += other.Total;
            DetTotal += other.DetTotal;
            DetHits += other.DetHits;
            ProbTotal += other.ProbTotal;
            OutOfSupport += other.OutOfSupport;
            foreach (var m in other.Mismatches)
            {
                if (Mismatches.Count >= maxSamples) break;
                Mismatches.Add(m);
            }
        }
    }

    public sealed class MapStats
    {
        public int Replays;
        public long DetTotal;
        public long DetHits;
        public long ProbTotal;
        public long ThiefDetTotal;
        public long ThiefDetHits;
        public long ThiefProbTotal;

        public void MergeFrom(MapStats o)
        {
            Replays += o.Replays;
            DetTotal += o.DetTotal;
            DetHits += o.DetHits;
            ProbTotal += o.ProbTotal;
            ThiefDetTotal += o.ThiefDetTotal;
            ThiefDetHits += o.ThiefDetHits;
            ThiefProbTotal += o.ThiefProbTotal;
        }
    }

    public sealed class ProbBin
    {
        public long Opp;
        public double SumPred;
        public long Chosen;
        public Dictionary<string, long> Shapes = new(StringComparer.Ordinal);

        public void AddShape(string shape)
        {
            if (string.IsNullOrEmpty(shape)) return;
            Shapes.TryGetValue(shape, out long cur);
            Shapes[shape] = cur + 1;
        }

        public void MergeFrom(ProbBin o)
        {
            Opp += o.Opp;
            SumPred += o.SumPred;
            Chosen += o.Chosen;
            foreach (var kv in o.Shapes)
            {
                Shapes.TryGetValue(kv.Key, out long cur);
                Shapes[kv.Key] = cur + kv.Value;
            }
        }
    }

    public sealed class FrontAuditStats
    {
        public long SpawnF1 { get; set; }
        public long SpawnF1Actual { get; set; }
        public long SpawnF1RedBlue { get; set; }
        public long StopF1 { get; set; }
        public long StopF1Actual { get; set; }
        public long StopF1RedBlue { get; set; }
        public long StopMulti { get; set; }
        public long StopMultiRedBlue { get; set; }
        public long PostCombatMulti { get; set; }
        public long PostCombatMultiRedBlue { get; set; }

        public void MergeFrom(FrontAuditStats o)
        {
            SpawnF1 += o.SpawnF1; SpawnF1Actual += o.SpawnF1Actual; SpawnF1RedBlue += o.SpawnF1RedBlue;
            StopF1 += o.StopF1; StopF1Actual += o.StopF1Actual; StopF1RedBlue += o.StopF1RedBlue;
            StopMulti += o.StopMulti; StopMultiRedBlue += o.StopMultiRedBlue;
            PostCombatMulti += o.PostCombatMulti; PostCombatMultiRedBlue += o.PostCombatMultiRedBlue;
        }
    }

    public sealed class MechanicAuditCounter
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public long Opportunities { get; set; }
        public long Observations { get; set; }
        public long Matches { get; set; }
        public long Mismatches { get; set; }
        public long Unresolved { get; set; }
        public Dictionary<string, long> SubMatches { get; set; } = new(StringComparer.Ordinal);
        public List<string> Samples { get; set; } = new();

        public void RecordMatch(string subKey = null)
        {
            Opportunities++;
            Observations++;
            Matches++;
            if (!string.IsNullOrEmpty(subKey))
            {
                SubMatches.TryGetValue(subKey, out long cur);
                SubMatches[subKey] = cur + 1;
            }
        }

        public void RecordMismatch(string sample, int maxSamples = 25)
        {
            Opportunities++;
            Observations++;
            Mismatches++;
            if (!string.IsNullOrEmpty(sample) && Samples.Count < maxSamples)
                Samples.Add(sample);
        }

        public void RecordUnresolved()
        {
            Opportunities++;
            Unresolved++;
        }

        public void MergeFrom(MechanicAuditCounter o, int maxSamples = 25)
        {
            if (o == null) return;
            Opportunities += o.Opportunities;
            Observations += o.Observations;
            Matches += o.Matches;
            Mismatches += o.Mismatches;
            Unresolved += o.Unresolved;
            if (o.SubMatches != null)
            {
                foreach (var kv in o.SubMatches)
                {
                    SubMatches.TryGetValue(kv.Key, out long cur);
                    SubMatches[kv.Key] = cur + kv.Value;
                }
            }
            if (o.Samples != null)
            {
                foreach (var s in o.Samples)
                {
                    if (Samples.Count >= maxSamples) break;
                    Samples.Add(s);
                }
            }
        }
    }

    public sealed class MechanicAuditSummary
    {
        public Dictionary<string, MechanicAuditCounter> Mechanics { get; set; } = new(StringComparer.Ordinal)
        {
            ["swallow1043"] = new MechanicAuditCounter { Key = "swallow1043", Name = "迎宾燕「疾驰」(难度/冷却/4格/非自身)" },
            ["crane1045"] = new MechanicAuditCounter { Key = "crane1045", Name = "铜盏仙鹤「仙力反噬」(难度/冷却/3格/出生点)" },
            ["lonely1048"] = new MechanicAuditCounter { Key = "lonely1048", Name = "姬梦枫（鸳鸯意识）「孤寂」(4格外+2)" },
            ["phoenix1053"] = new MechanicAuditCounter { Key = "phoenix1053", Name = "失控凤凰「浴火」(自损跨半血+2)" },
            ["nonAttackingMonsters"] = new MechanicAuditCounter { Key = "nonAttackingMonsters", Name = "非主动攻击怪物零寻路战斗" },
            ["specialStopsHero"] = new MechanicAuditCounter { Key = "specialStopsHero", Name = "特殊停留点(路障强停/本位出生点/飘浮穿透)" }
        };

        public long TotalMismatches
        {
            get
            {
                long total = 0;
                foreach (var c in Mechanics.Values) total += c.Mismatches;
                return total;
            }
        }

        public void MergeFrom(MechanicAuditSummary o)
        {
            if (o?.Mechanics == null) return;
            foreach (var kv in o.Mechanics)
            {
                if (!Mechanics.TryGetValue(kv.Key, out var cur))
                {
                    cur = new MechanicAuditCounter { Key = kv.Key, Name = kv.Value.Name };
                    Mechanics[kv.Key] = cur;
                }
                cur.MergeFrom(kv.Value);
            }
        }
    }

    public sealed class DirectDamageAuditSummary
    {
        public Dictionary<string, MechanicAuditCounter> Skills { get; set; } = new(StringComparer.Ordinal)
        {
            ["pirate1004"] = new MechanicAuditCounter { Key = "pirate1004", Name = "海盗王嘎呜「100401」(苏醒/CD3/全局最高血4伤)" },
            ["halberd1010"] = new MechanicAuditCounter { Key = "halberd1010", Name = "长戟灵体「101001」(7格内最高血2伤)" },
            ["firecracker1016"] = new MechanicAuditCounter { Key = "firecracker1016", Name = "爆竹呱呱「101601」(4格内最高血实时攻击力)" },
            ["jelly1022"] = new MechanicAuditCounter { Key = "jelly1022", Name = "果冻巫师「102201」(5格外最高血3伤)" },
            ["azusa1026"] = new MechanicAuditCounter { Key = "azusa1026", Name = "天川真梦梓「102601」(5格内手牌<4 3伤/>20单伤禁用)" },
            ["loudmouth1031"] = new MechanicAuditCounter { Key = "loudmouth1031", Name = "大嗓门「103101」(4格内全体2伤)" },
            ["omen1038"] = new MechanicAuditCounter { Key = "omen1038", Name = "人工生命体—噩兆「103701」(Diff>=1/改造2伤)" },
            ["chaos1039"] = new MechanicAuditCounter { Key = "chaos1039", Name = "人工生命体—混乱「103701」(全难度/改造2伤)" },
            ["pinata1040"] = new MechanicAuditCounter { Key = "pinata1040", Name = "糖果皮纳塔「104011」(固定4步经过2伤)" },
            ["gawu1071"] = new MechanicAuditCounter { Key = "gawu1071", Name = "孩子王嘎呜「107111/107113」(5格关注/≤60%血无条件3伤)" },
            ["dino1072"] = new MechanicAuditCounter { Key = "dino1072", Name = "玩具恐龙「107201」(2格内全体2伤)" },
            ["bear1073"] = new MechanicAuditCounter { Key = "bear1073", Name = "采集小熊「107301」(5格最近2伤+关注)" },
            ["trendy1076"] = new MechanicAuditCounter { Key = "trendy1076", Name = "潮流巫师「107601」(6格外最高血max(1,6-罪证)伤)" },
            ["duelist1077"] = new MechanicAuditCounter { Key = "duelist1077", Name = "果冻决斗者「107701」(6格内最近2伤+问题学生远程挑战)" },
            ["archmage1078"] = new MechanicAuditCounter { Key = "archmage1078", Name = "果冻大法师「107801」(位阶魔法: 5格外3格2伤/4格3伤/最近放逐3伤)" },
            ["dean1019"] = new MechanicAuditCounter { Key = "dean1019", Name = "众望所归大院长「101912」(极限<50%回合末5格外4格闪电链3伤)" }
        };

        public long TotalMismatches
        {
            get
            {
                long total = 0;
                foreach (var c in Skills.Values) total += c.Mismatches;
                return total;
            }
        }

        public void MergeFrom(DirectDamageAuditSummary o)
        {
            if (o?.Skills == null) return;
            foreach (var kv in o.Skills)
            {
                if (!Skills.TryGetValue(kv.Key, out var cur))
                {
                    cur = new MechanicAuditCounter { Key = kv.Key, Name = kv.Value.Name };
                    Skills[kv.Key] = cur;
                }
                cur.MergeFrom(kv.Value);
            }
        }
    }

    public sealed class CertificationSummary
    {
        public int ReplaysAttempted;
        public int ReplaysVerified;
        public int SkippedNonPve;
        public int MissingMap;
        public int DownloadFailed;
        public int ParseErrors;
        public int TruncatedOrCorrupt;
        public int DuplicateReplays;
        public long MissingPredictions;
        public long OutOfSupportPredictions;
        public long IllegalMoveEdges;
        public long UnresolvedActorForks;
        public int LegacyIdentityExcludedReplays;
        public int CacheWriteFailedReplays;
        public List<string> IllegalMoveEdgeSamples = new();
        public List<string> UnresolvedActorForkSamples = new();

        public void RecordIllegalMoveEdge(string sample, int maxSamples = 25)
        {
            IllegalMoveEdges++;
            if (!string.IsNullOrEmpty(sample) && IllegalMoveEdgeSamples.Count < maxSamples)
            {
                IllegalMoveEdgeSamples.Add(sample);
            }
        }

        public void RecordUnresolvedActorFork(string sample, int maxSamples = 25)
        {
            UnresolvedActorForks++;
            if (!string.IsNullOrEmpty(sample) && UnresolvedActorForkSamples.Count < maxSamples)
            {
                UnresolvedActorForkSamples.Add(sample);
            }
        }

        // Per-replay identity metadata (set on single-replay evaluation for duplicate/spoof detection; not merged).
        public string RequestedReplayId;
        public string VerifiedReplayId;
        public string LegacyMatchIdentity;
        public string ContentSha256;
        public string CanonicalStreamSha256;

        public Dictionary<string, BucketStats> Buckets = new()
        {
            ["SpawnFork"] = new BucketStats { Key = "SpawnFork", Name = "出生岔路 (SpawnFork)" },
            ["ForkStart"] = new BucketStats { Key = "ForkStart", Name = "停靠岔路起步 (ForkStart)" },
            ["PostCombatFork"] = new BucketStats { Key = "PostCombatFork", Name = "岔路战后续走 (PostCombatFork)" },
            ["MidWalkFork"] = new BucketStats { Key = "MidWalkFork", Name = "半路遇岔 (MidWalkFork)" },
            ["PostNormalCombatMidFork"] = new BucketStats { Key = "PostNormalCombatMidFork", Name = "普通格战后再遇岔 (PostNormalCombatMidFork)" },
            ["ThiefFork"] = new BucketStats { Key = "ThiefFork", Name = "小偷岔路含偷窃 (ThiefFork)" }
        };
        public Dictionary<int, MapStats> ByMap = new();
        public Dictionary<string, MapStats> ByMapDifficulty = new(StringComparer.Ordinal);
        public Dictionary<string, MapStats> ByMapVariantDifficulty = new(StringComparer.Ordinal);
        public Dictionary<string, ProbBin> ProbBins = new();
        public FrontAuditStats FrontAudit = new();
        public MechanicAuditSummary MechanicAudit = new();
        public DirectDamageAuditSummary DirectDamageAudit = new();

        public void MergeFrom(CertificationSummary other)
        {
            ReplaysAttempted += other.ReplaysAttempted;
            ReplaysVerified += other.ReplaysVerified;
            SkippedNonPve += other.SkippedNonPve;
            MissingMap += other.MissingMap;
            DownloadFailed += other.DownloadFailed;
            ParseErrors += other.ParseErrors;
            TruncatedOrCorrupt += other.TruncatedOrCorrupt;
            DuplicateReplays += other.DuplicateReplays;
            MissingPredictions += other.MissingPredictions;
            OutOfSupportPredictions += other.OutOfSupportPredictions;
            IllegalMoveEdges += other.IllegalMoveEdges;
            UnresolvedActorForks += other.UnresolvedActorForks;
            LegacyIdentityExcludedReplays += other.LegacyIdentityExcludedReplays;
            CacheWriteFailedReplays += other.CacheWriteFailedReplays;
            foreach (var sample in other.IllegalMoveEdgeSamples)
            {
                if (IllegalMoveEdgeSamples.Count >= 25) break;
                IllegalMoveEdgeSamples.Add(sample);
            }
            foreach (var sample in other.UnresolvedActorForkSamples)
            {
                if (UnresolvedActorForkSamples.Count >= 25) break;
                UnresolvedActorForkSamples.Add(sample);
            }
            FrontAudit.MergeFrom(other.FrontAudit);
            MechanicAudit.MergeFrom(other.MechanicAudit);
            DirectDamageAudit.MergeFrom(other.DirectDamageAudit);

            foreach (var kv in other.Buckets) Buckets[kv.Key].MergeFrom(kv.Value);
            foreach (var kv in other.ByMap)
            {
                if (!ByMap.TryGetValue(kv.Key, out var ms)) ByMap[kv.Key] = ms = new MapStats();
                ms.MergeFrom(kv.Value);
            }
            foreach (var kv in other.ByMapDifficulty)
            {
                if (!ByMapDifficulty.TryGetValue(kv.Key, out var ms)) ByMapDifficulty[kv.Key] = ms = new MapStats();
                ms.MergeFrom(kv.Value);
            }
            foreach (var kv in other.ByMapVariantDifficulty)
            {
                if (!ByMapVariantDifficulty.TryGetValue(kv.Key, out var ms)) ByMapVariantDifficulty[kv.Key] = ms = new MapStats();
                ms.MergeFrom(kv.Value);
            }
            foreach (var kv in other.ProbBins)
            {
                if (!ProbBins.TryGetValue(kv.Key, out var pb)) ProbBins[kv.Key] = pb = new ProbBin();
                pb.MergeFrom(kv.Value);
            }
        }

        public static (double Lower, double Upper) Wilson95(long hits, long total)
        {
            if (total <= 0) return (0.0, 1.0);
            const double z = 1.959963984540054;
            double p = (double)hits / total;
            double z2 = z * z;
            double denom = 1.0 + z2 / total;
            double center = (p + z2 / (2.0 * total)) / denom;
            double half = (z * Math.Sqrt((p * (1.0 - p) + z2 / (4.0 * total)) / total)) / denom;
            double lower = hits <= 0 ? 0.0 : Math.Max(0.0, center - half);
            double upper = hits >= total ? 1.0 : Math.Min(1.0, center + half);
            return (lower, upper);
        }
    }
}
