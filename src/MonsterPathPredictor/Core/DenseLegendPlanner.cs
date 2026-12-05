using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    /// <summary>Measures a candidate legend/card text box; returns true when it fits unclipped inside maxW×maxH.</summary>
    public delegate bool CardBoxProbe(string text, int fontSize, float maxW, float maxH, out float width);

    public readonly struct DenseLegendEntry
    {
        public readonly int Tag;
        public readonly LandingTileThreatSummary Summary;

        public DenseLegendEntry(int tag, LandingTileThreatSummary summary)
        {
            Tag = tag;
            Summary = summary;
        }
    }

    public sealed class DenseLegendPlan
    {
        public bool IsSingleCard;
        public string SingleText;
        public int SingleFont;
        public float SingleMaxW;
        public float SingleMaxH;
        public int ColFont;
        public float ColMaxW;
        public float LegendMaxW;
        public float LegendMaxH;
        public bool UseCompactFooter;
        /// <summary>"【P2】" when every legend entry belongs to the same teammate actor (shown once, not per entry).</summary>
        public string SharedBanner = string.Empty;
        public readonly List<List<string>> Pages = new List<List<string>>(4);
        /// <summary>A11: Tags actually rendered in the single card or each page's columns (parallel to <see cref="Pages"/>).</summary>
        public readonly HashSet<int> SingleCardTags = new HashSet<int>();
        public readonly List<List<HashSet<int>>> PageColumnTags = new List<List<HashSet<int>>>(4);
    }

    /// <summary>
    /// Engine-neutral dense-legend planner shared by the in-game renderer and the offline preview. Builds the
    /// consolidated side legend for the compact-badge fallback: a single card when everything fits, otherwise
    /// measured columns packed into auto-rotating pages with footer-inclusive probing (D4-M8 / D5-M6).
    /// </summary>
    public static class DenseLegendPlanner
    {
        public const string FullFooterProbe = "\n[第 999/999 页 · 自动轮播]";
        public const string CompactFooterProbe = "\n[999/999]";

        /// <summary>
        /// Side-legend width budget (D5-L1 / D5-M6): quantized with floor and always clamped strictly inside the
        /// drawable space, reserving a badge strip on viewports at least 220px wide.
        /// </summary>
        public static float ComputeLegendMaxWidth(float viewW)
        {
            float qW = (float)Math.Floor(Math.Max(0f, viewW));
            float drawableW = Math.Max(0f, qW - 12f);
            if (qW >= 220f)
            {
                float badgeStrip = Math.Min(96f, Math.Max(60f, qW * 0.28f));
                return Math.Min(460f, Math.Min(drawableW, Math.Max(32f, drawableW - badgeStrip)));
            }
            return drawableW;
        }

        /// <summary>Index of the first entry with the strictly highest severity rank (-1 when all are safe).</summary>
        public static int FindWorstEntryIndex(IReadOnlyList<DenseLegendEntry> entries)
        {
            int worst = -1;
            LandingThreatSeverity worstSev = LandingThreatSeverity.Safe;
            for (int i = 0; i < entries.Count; i++)
            {
                var s = entries[i].Summary;
                if (s == null) continue;
                if (LandingTileThreatSummary.SeverityRank(s.Severity) > LandingTileThreatSummary.SeverityRank(worstSev))
                {
                    worstSev = s.Severity;
                    worst = i;
                }
            }
            return worst;
        }

        private readonly struct LegendLine
        {
            public readonly int Tag;
            public readonly bool HasOwnPrefix;
            public readonly string ContinuationPrefix;
            public readonly string Text;
            public readonly int[] ReferencedTags;

            public LegendLine(int tag, bool hasOwnPrefix, string continuationPrefix, string text, int[] referencedTags = null)
            {
                Tag = tag;
                HasOwnPrefix = hasOwnPrefix;
                ContinuationPrefix = continuationPrefix ?? string.Empty;
                Text = text ?? string.Empty;
                ReferencedTags = referencedTags;
            }
        }

        private static string BuildSliceText(List<LegendLine> lines, int start, int count)
        {
            if (count <= 0) return string.Empty;
            var sb = new System.Text.StringBuilder(count * 24);
            for (int k = 0; k < count; k++)
            {
                if (k > 0) sb.Append('\n');
                var item = lines[start + k];
                if (k == 0 && !item.HasOwnPrefix && !string.IsNullOrEmpty(item.ContinuationPrefix))
                {
                    // A09: Repeat entry tag or safe-group header on continuation columns/pages so attribution and color survive splits.
                    sb.Append(item.ContinuationPrefix).Append(item.Text.TrimStart(' '));
                }
                else
                {
                    sb.Append(item.Text);
                }
            }
            return sb.ToString();
        }

        private static HashSet<int> CollectSliceTags(List<LegendLine> lines, int start, int count)
        {
            var tags = new HashSet<int>();
            for (int k = 0; k < count; k++)
            {
                var item = lines[start + k];
                if (item.Tag >= 0) tags.Add(item.Tag);
                if (item.ReferencedTags != null)
                {
                    for (int ri = 0; ri < item.ReferencedTags.Length; ri++) tags.Add(item.ReferencedTags[ri]);
                }
            }
            return tags;
        }

        private static bool TrySplitLegendLineWithProgress(LegendLine curItem, int narrower, out List<LegendLine> replacement)
        {
            replacement = null;
            string prefix = curItem.ContinuationPrefix ?? string.Empty;
            string rawText = curItem.HasOwnPrefix ? curItem.Text : (prefix + curItem.Text.TrimStart(' '));

            // Grouped safe line ("○ 【P2 安全】 [1] [2] ...") splits cleanly on tag boundaries keeping its group prefix on every line (A09).
            if (curItem.ReferencedTags != null && curItem.ReferencedTags.Length >= 2 && !string.IsNullOrEmpty(prefix))
            {
                int half = curItem.ReferencedTags.Length / 2;
                var leftTags = new int[half];
                var rightTags = new int[curItem.ReferencedTags.Length - half];
                Array.Copy(curItem.ReferencedTags, 0, leftTags, 0, half);
                Array.Copy(curItem.ReferencedTags, half, rightTags, 0, rightTags.Length);
                replacement = new List<LegendLine>(2)
                {
                    new LegendLine(-1, hasOwnPrefix: true, prefix, FormatSafeGroupLine(prefix, leftTags), leftTags),
                    new LegendLine(-1, hasOwnPrefix: true, prefix, FormatSafeGroupLine(prefix, rightTags), rightTags)
                };
                return true;
            }

            string body = rawText;
            if (!string.IsNullOrEmpty(prefix) && rawText.StartsWith(prefix, StringComparison.Ordinal))
            {
                body = rawText.Substring(prefix.Length);
            }
            string trimmedBody = body.Trim();
            if (trimmedBody.Length <= 1) return false;

            int prefixUnits = LandingCardTextFormatter.EstimateVisualUnits(prefix);
            int bodyBudget = Math.Max(4, narrower - prefixUnits);
            int contBudget = Math.Max(4, narrower - 2);

            // Re-review #6 (#6): Keep canonical summary headers ("直伤合计："/"受击率："/"次数期望：") intact
            // rather than splitting mid-word ("直伤合"/"计：") when a multi-digit tag prefix ("[10] ") crowds them!
            if (curItem.HasOwnPrefix && !string.IsNullOrEmpty(prefix))
            {
                string[] summaryHeaders = { "直伤合计：", "次数期望：", "受击率：" };
                for (int shi = 0; shi < summaryHeaders.Length; shi++)
                {
                    string hdr = summaryHeaders[shi];
                    if (trimmedBody.StartsWith(hdr, StringComparison.Ordinal))
                    {
                        string hdrNoColon = hdr.Substring(0, hdr.Length - 1);
                        int hdrNoColonUnits = LandingCardTextFormatter.EstimateVisualUnits(hdrNoColon);
                        int hdrUnits = hdrNoColonUnits + 2;
                        string restAfterHdr = trimmedBody.Substring(hdr.Length);
                        if (hdrNoColonUnits > bodyBudget && hdrNoColonUnits <= contBudget)
                        {
                            string headerOnly = prefix.TrimEnd();
                            if (hdrUnits <= contBudget && restAfterHdr.Length > 0)
                            {
                                replacement = new List<LegendLine>(3)
                                {
                                    new LegendLine(curItem.Tag, hasOwnPrefix: true, prefix, headerOnly, curItem.ReferencedTags),
                                    new LegendLine(curItem.Tag, hasOwnPrefix: false, prefix, "  " + hdr, curItem.ReferencedTags),
                                    new LegendLine(curItem.Tag, hasOwnPrefix: false, prefix, "  " + restAfterHdr, curItem.ReferencedTags)
                                };
                                return true;
                            }
                            replacement = new List<LegendLine>(3)
                            {
                                new LegendLine(curItem.Tag, hasOwnPrefix: true, prefix, headerOnly, curItem.ReferencedTags),
                                new LegendLine(curItem.Tag, hasOwnPrefix: false, prefix, "  " + hdrNoColon, curItem.ReferencedTags),
                                new LegendLine(curItem.Tag, hasOwnPrefix: false, prefix, "  ：" + restAfterHdr, curItem.ReferencedTags)
                            };
                            return true;
                        }
                        break;
                    }
                }
            }

            string resplit = LandingCardTextFormatter.FitCardTextPreservingPercentages(body, bodyBudget);
            if (string.IsNullOrEmpty(resplit) || resplit.IndexOf('\n') < 0)
            {
                // Re-review #4/#5 (#6/#5): Allow splitting a '~' percent range using first-line budget for the leading
                // half ("[1] 0.00%~") or a detached tag header ("[10]\n  0.00%~") for multi-digit tags, and continuation-line
                // budget for the trailing half ("  100.00%"), keeping trailing punctuation ('，') decoupled!
                int tildeIdx = trimmedBody.IndexOf('~');
                if (tildeIdx > 0 && tildeIdx + 1 < trimmedBody.Length && trimmedBody[tildeIdx - 1] == '%')
                {
                    string lhs = trimmedBody.Substring(0, tildeIdx + 1);
                    string rhs = trimmedBody.Substring(tildeIdx + 1);
                    int lhsUnits = LandingCardTextFormatter.EstimateVisualUnits(lhs);
                    string rhsMain = rhs;
                    string rhsPunct = null;
                    if (rhs.Length >= 2 && (rhs[rhs.Length - 1] == '，' || rhs[rhs.Length - 1] == ',' || rhs[rhs.Length - 1] == '；') &&
                        rhs[rhs.Length - 2] == '%')
                    {
                        rhsMain = rhs.Substring(0, rhs.Length - 1);
                        rhsPunct = rhs.Substring(rhs.Length - 1);
                    }
                    int rhsMainUnits = LandingCardTextFormatter.EstimateVisualUnits(rhsMain);
                    if (lhsUnits <= bodyBudget && rhsMainUnits <= contBudget)
                    {
                        replacement = new List<LegendLine>(rhsPunct != null ? 3 : 2)
                        {
                            new LegendLine(curItem.Tag, hasOwnPrefix: !string.IsNullOrEmpty(prefix) || curItem.HasOwnPrefix, prefix, prefix + lhs, curItem.ReferencedTags),
                            new LegendLine(curItem.Tag, hasOwnPrefix: false, prefix, "  " + rhsMain, curItem.ReferencedTags)
                        };
                        if (rhsPunct != null)
                        {
                            replacement.Add(new LegendLine(curItem.Tag, hasOwnPrefix: false, prefix, "  " + rhsPunct, curItem.ReferencedTags));
                        }
                        return true;
                    }
                    if (!string.IsNullOrEmpty(prefix) && lhsUnits <= contBudget && rhsMainUnits <= contBudget)
                    {
                        string headerOnly = prefix.TrimEnd();
                        replacement = new List<LegendLine>(rhsPunct != null ? 4 : 3)
                        {
                            new LegendLine(curItem.Tag, hasOwnPrefix: true, prefix, headerOnly, curItem.ReferencedTags),
                            new LegendLine(curItem.Tag, hasOwnPrefix: false, prefix, "  " + lhs, curItem.ReferencedTags),
                            new LegendLine(curItem.Tag, hasOwnPrefix: false, prefix, "  " + rhsMain, curItem.ReferencedTags)
                        };
                        if (rhsPunct != null)
                        {
                            replacement.Add(new LegendLine(curItem.Tag, hasOwnPrefix: false, prefix, "  " + rhsPunct, curItem.ReferencedTags));
                        }
                        return true;
                    }
                }

                // If semantic formatter couldn't split within bodyBudget (e.g. single long ASCII/emoji word),
                // split strictly on UAX #29 extended grapheme cluster and atomic numeric-token boundaries so percentages
                // like "100.00%" and ZWJ emoji / combining sequences are NEVER corrupted (A09 / Astra R4 L4)!
                if (LandingCardTextFormatter.EstimateVisualUnits(trimmedBody) <= bodyBudget) return false;
                int[] gBounds = UnicodeGraphemeSegmenter.GetGraphemeBoundaries(trimmedBody);
                int cut = 0;
                int acc = 0;
                int firstAtomEnd = gBounds.Length > 1 ? gBounds[1] : trimmedBody.Length;
                while (cut < trimmedBody.Length)
                {
                    char c = trimmedBody[cut];
                    if (c == '(' && cut + 2 < trimmedBody.Length &&
                        (trimmedBody[cut + 1] == '<' || trimmedBody[cut + 1] == '>' || (trimmedBody[cut + 1] >= '0' && trimmedBody[cut + 1] <= '9')))
                    {
                        int innerLen = LandingCardTextFormatter.ScanAtomicNumericToken(trimmedBody, cut + 1, out bool innerAtomic);
                        int closePos = cut + 1 + innerLen;
                        if (innerAtomic && closePos < trimmedBody.Length && trimmedBody[closePos] == ')')
                        {
                            int tokEnd = LandingCardTextFormatter.AlignEndToGraphemeBoundary(gBounds, trimmedBody.Length, closePos + 1);
                            if (cut == 0) firstAtomEnd = tokEnd;
                            int tokLen = tokEnd - cut;
                            int tokUnits = LandingCardTextFormatter.EstimateVisualUnitsSlice(trimmedBody, cut, tokLen);
                            if (acc + tokUnits > bodyBudget) break;
                            acc += tokUnits;
                            cut = tokEnd;
                            continue;
                        }
                    }
                    if (c == '<' || c == '>' || (c >= '0' && c <= '9'))
                    {
                        int runLen = LandingCardTextFormatter.ScanAtomicNumericToken(trimmedBody, cut, out bool isAtomic);
                        if (isAtomic)
                        {
                            int tokEnd = LandingCardTextFormatter.AlignEndToGraphemeBoundary(gBounds, trimmedBody.Length, cut + runLen);
                            if (cut == 0) firstAtomEnd = tokEnd;
                            int tokLen = tokEnd - cut;
                            int tokUnits = LandingCardTextFormatter.EstimateVisualUnitsSlice(trimmedBody, cut, tokLen);
                            if (acc + tokUnits > bodyBudget) break;
                            acc += tokUnits;
                            cut = tokEnd;
                            continue;
                        }
                    }
                    int nextCut = LandingCardTextFormatter.FindNextGraphemeBoundary(gBounds, trimmedBody.Length, cut);
                    if (cut == 0) firstAtomEnd = nextCut;
                    int step = Math.Max(1, nextCut - cut);
                    int u = LandingCardTextFormatter.EstimateVisualUnitsSlice(trimmedBody, cut, step);
                    if (acc + u > bodyBudget) break;
                    acc += u;
                    cut = nextCut;
                }
                if (cut <= 0)
                {
                    if (firstAtomEnd > 0 && firstAtomEnd < trimmedBody.Length)
                    {
                        string firstAtom = trimmedBody.Substring(0, firstAtomEnd);
                        string tail = trimmedBody.Substring(firstAtomEnd);
                        string headerOnly = prefix.TrimEnd();
                        if (!string.IsNullOrEmpty(headerOnly))
                        {
                            replacement = new List<LegendLine>(3)
                            {
                                new LegendLine(curItem.Tag, hasOwnPrefix: true, prefix, headerOnly, curItem.ReferencedTags),
                                new LegendLine(curItem.Tag, hasOwnPrefix: false, prefix, firstAtom, curItem.ReferencedTags),
                                new LegendLine(curItem.Tag, hasOwnPrefix: false, prefix, "  " + tail, curItem.ReferencedTags)
                            };
                            return true;
                        }
                        replacement = new List<LegendLine>(2)
                        {
                            new LegendLine(curItem.Tag, hasOwnPrefix: curItem.HasOwnPrefix, prefix, firstAtom, curItem.ReferencedTags),
                            new LegendLine(curItem.Tag, hasOwnPrefix: false, prefix, "  " + tail, curItem.ReferencedTags)
                        };
                        return true;
                    }
                    return false;
                }
                if (cut >= trimmedBody.Length) return false;
                replacement = new List<LegendLine>(2)
                {
                    new LegendLine(curItem.Tag, hasOwnPrefix: !string.IsNullOrEmpty(prefix) || curItem.HasOwnPrefix, prefix, prefix + trimmedBody.Substring(0, cut), curItem.ReferencedTags),
                    new LegendLine(curItem.Tag, hasOwnPrefix: false, prefix, "  " + trimmedBody.Substring(cut), curItem.ReferencedTags)
                };
                return true;
            }

            var parts = resplit.Split('\n');
            var nonEmpty = new List<string>(parts.Length + 1);
            for (int pi = 0; pi < parts.Length; pi++)
            {
                string pt = parts[pi].Trim();
                if (pt.Length == 0) continue;
                // Re-review #4 (#6): Decouple trailing '，' / ',' / '；' immediately following a '%' token when
                // wrapping narrow ranges so "  100.00%" stays within tight budgets instead of overflowing by 2 units!
                if (pt.Length >= 3 &&
                    (pt[pt.Length - 1] == '，' || pt[pt.Length - 1] == ',' || pt[pt.Length - 1] == '；') &&
                    pt[pt.Length - 2] == '%')
                {
                    nonEmpty.Add(pt.Substring(0, pt.Length - 1));
                    nonEmpty.Add(pt.Substring(pt.Length - 1));
                }
                else
                {
                    nonEmpty.Add(pt);
                }
            }
            // A09 progress invariant: MUST produce >= 2 non-empty body parts, each strictly shorter than the original body,
            // and NEVER tear an atomic percentage or numeric token across adjacent parts (Re-review #3 #8)!
            if (nonEmpty.Count < 2 || nonEmpty[0].Length >= trimmedBody.Length || HasCorruptedNumericSplit(nonEmpty))
                return false;

            replacement = new List<LegendLine>(nonEmpty.Count);
            for (int pi = 0; pi < nonEmpty.Count; pi++)
            {
                if (pi == 0)
                {
                    replacement.Add(new LegendLine(curItem.Tag, hasOwnPrefix: !string.IsNullOrEmpty(prefix) || curItem.HasOwnPrefix, prefix, prefix + nonEmpty[pi], curItem.ReferencedTags));
                }
                else
                {
                    replacement.Add(new LegendLine(curItem.Tag, hasOwnPrefix: false, prefix, "  " + nonEmpty[pi], curItem.ReferencedTags));
                }
            }
            return true;
        }

        private static bool HasCorruptedNumericSplit(List<string> parts)
        {
            for (int i = 0; i + 1 < parts.Count; i++)
            {
                string prev = parts[i];
                string next = parts[i + 1];
                if (prev.Length == 0 || next.Length == 0) continue;
                char endCh = prev[prev.Length - 1];
                char startCh = next[0];
                bool prevEndsNumeric = (endCh >= '0' && endCh <= '9') || endCh == '.' || endCh == '<' || endCh == '>';
                bool nextStartsNumericCont = (startCh >= '0' && startCh <= '9') || startCh == '.' || startCh == '%';
                if (prevEndsNumeric && nextStartsNumericCont) return true;
            }
            return false;
        }

        private static string FormatSafeGroupLine(string prefixWithTrailingSpace, IReadOnlyList<int> groupTags)
        {
            var sb = new System.Text.StringBuilder(prefixWithTrailingSpace.Length + groupTags.Count * 5);
            sb.Append(prefixWithTrailingSpace);
            for (int i = 0; i < groupTags.Count; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append('[').Append(groupTags[i]).Append(']');
            }
            return sb.ToString();
        }

        private static void AppendEntryLines(List<LegendLine> sink, int tag, LandingTileThreatSummary s, string detail)
        {
            string tagPrefix = "[" + tag + "] ";
            if (detail.IndexOf('\n') < 0)
            {
                sink.Add(new LegendLine(tag, hasOwnPrefix: true, tagPrefix, tagPrefix + detail));
                return;
            }
            string kindLabel = s != null ? LandingThreatPredictor.FormatCandidateKindTag(s.CandidateKind) : string.Empty;
            sink.Add(new LegendLine(tag, hasOwnPrefix: true, tagPrefix, tagPrefix + (string.IsNullOrEmpty(kindLabel) ? "候选落点" : kindLabel)));
            var split = detail.Split('\n');
            for (int si = 0; si < split.Length; si++) sink.Add(new LegendLine(tag, hasOwnPrefix: false, tagPrefix, split[si]));
        }

        /// <summary>
        /// Quiet legend entry: the card's own header (【P2】 / 【P2 保障点】 / 【保障点】) becomes the entry head instead of
        /// the generic "候选落点" filler, and is dropped entirely when it equals the shared page banner shown once on top;
        /// header-less multi-line cards use their first line as the head. Every other line is kept verbatim.
        /// </summary>
        private static void AppendEntryLinesQuiet(List<LegendLine> sink, int tag, LandingTileThreatSummary s, string detail, string sharedBanner)
        {
            string tagPrefix = "[" + tag + "] ";
            string header = s != null ? LandingThreatPredictor.FormatCandidateHeader(s) : string.Empty;
            string body = detail;
            string head = null;
            if (!string.IsNullOrEmpty(header) && detail.StartsWith(header + "\n", StringComparison.Ordinal))
            {
                body = detail.Substring(header.Length + 1);
                if (!string.Equals(header, sharedBanner, StringComparison.Ordinal)) head = header;
            }
            var split = body.Split('\n');
            if (head != null)
            {
                sink.Add(new LegendLine(tag, hasOwnPrefix: true, tagPrefix, tagPrefix + head));
                for (int si = 0; si < split.Length; si++) sink.Add(new LegendLine(tag, hasOwnPrefix: false, tagPrefix, split[si]));
                return;
            }
            sink.Add(new LegendLine(tag, hasOwnPrefix: true, tagPrefix, tagPrefix + split[0]));
            for (int si = 1; si < split.Length; si++) sink.Add(new LegendLine(tag, hasOwnPrefix: false, tagPrefix, split[si]));
        }

        /// <summary>
        /// Safe entries whose card is a single line (e.g. "安全", "【P2 安全】") can be folded into one legend line
        /// per distinct text: "○ 【P2 安全】 [1] [2] [4]". Multi-line safe cards (portal / stop-kind) stay individual.
        /// </summary>
        public static bool IsGroupableSafe(LandingTileThreatSummary s)
        {
            return s != null && s.IsSafe && !s.IsConditionalOnCurrentStatus &&
                   (string.IsNullOrEmpty(s.FullCardText) || s.FullCardText.IndexOf('\n') < 0);
        }

        private static void AppendSafeGroups(List<LegendLine> sink, IReadOnlyList<DenseLegendEntry> entries, int maxWrapUnits = 0)
        {
            var order = new List<string>(2);
            var tags = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (int i = 0; i < entries.Count; i++)
            {
                var s = entries[i].Summary;
                if (!IsGroupableSafe(s)) continue;
                string text = string.IsNullOrEmpty(s.FullCardText) ? "安全" : s.FullCardText;
                if (!tags.TryGetValue(text, out var list))
                {
                    list = new List<int>(4);
                    tags[text] = list;
                    order.Add(text);
                }
                list.Add(entries[i].Tag);
            }
            for (int i = 0; i < order.Count; i++)
            {
                string groupPrefix = "○ " + order[i] + " ";
                var groupTags = tags[order[i]];
                if (maxWrapUnits <= 0)
                {
                    sink.Add(new LegendLine(-1, hasOwnPrefix: true, groupPrefix, FormatSafeGroupLine(groupPrefix, groupTags), groupTags.ToArray()));
                    continue;
                }
                // A09: Wrap grouped safe tags across lines keeping "○ 【P2 安全】 " on EVERY continuation line/page!
                int prefixUnits = LandingCardTextFormatter.EstimateVisualUnits(groupPrefix);
                var curTags = new List<int>(groupTags.Count);
                int curUnits = prefixUnits;
                for (int ti = 0; ti < groupTags.Count; ti++)
                {
                    int t = groupTags[ti];
                    int tokUnits = LandingCardTextFormatter.EstimateVisualUnits("[" + t + "]");
                    int extra = (curTags.Count > 0 ? 1 : 0) + tokUnits;
                    if (curTags.Count > 0 && curUnits + extra > maxWrapUnits)
                    {
                        sink.Add(new LegendLine(-1, hasOwnPrefix: true, groupPrefix, FormatSafeGroupLine(groupPrefix, curTags), curTags.ToArray()));
                        curTags.Clear();
                        curUnits = prefixUnits;
                        extra = tokUnits;
                    }
                    curTags.Add(t);
                    curUnits += extra;
                }
                if (curTags.Count > 0)
                {
                    sink.Add(new LegendLine(-1, hasOwnPrefix: true, groupPrefix, FormatSafeGroupLine(groupPrefix, curTags), curTags.ToArray()));
                }
            }
        }

        public static DenseLegendPlan Plan(
            IReadOnlyList<DenseLegendEntry> entries,
            IReadOnlyList<string> badgeTexts,
            int cardFont,
            float legendMaxW,
            float legendMaxH,
            CardBoxProbe probe,
            bool groupSafeEntries = false)
        {
            return Plan(entries, badgeTexts, cardFont, legendMaxW, legendMaxH, probe, groupSafeEntries, hideDirectDamage: false);
        }

        public static DenseLegendPlan Plan(
            IReadOnlyList<DenseLegendEntry> entries,
            IReadOnlyList<string> badgeTexts,
            int cardFont,
            float legendMaxW,
            float legendMaxH,
            CardBoxProbe probe,
            bool groupSafeEntries,
            bool hideDirectDamage)
        {
            var plan = new DenseLegendPlan { LegendMaxW = legendMaxW, LegendMaxH = legendMaxH };
            string sharedBanner = ResolveSharedTeammateBanner(entries);
            // A11: Expose SharedBanner ONLY when the returned legend plan actually renders a visible banner line.
            plan.SharedBanner = string.Empty;
            var allLegendLines = new List<LegendLine>(entries.Count * 3);
            if (groupSafeEntries && !string.IsNullOrEmpty(sharedBanner))
                allLegendLines.Add(new LegendLine(-1, hasOwnPrefix: true, string.Empty, sharedBanner));
            for (int i = 0; i < entries.Count; i++)
            {
                var s = entries[i].Summary;
                if (groupSafeEntries && IsGroupableSafe(s)) continue;
                string detail = ResolveEntryDetailText(s, hideDirectDamage);
                if (groupSafeEntries) AppendEntryLinesQuiet(allLegendLines, entries[i].Tag, s, detail, sharedBanner);
                else AppendEntryLines(allLegendLines, entries[i].Tag, s, detail);
            }
            if (groupSafeEntries) AppendSafeGroups(allLegendLines, entries);

            int legendFont = Math.Max(10, cardFont - 1);
            string fullLegendText = BuildSliceText(allLegendLines, 0, allLegendLines.Count);

            if (legendMaxW < 32f || legendMaxH < 20f || probe == null)
            {
                // Viewport is too small for any legend card; stably cache empty plan (no per-frame rebuild, D5-M6).
                plan.IsSingleCard = false;
                return plan;
            }

            if (probe(fullLegendText, legendFont, legendMaxW, legendMaxH, out _))
            {
                plan.IsSingleCard = true;
                plan.SingleText = fullLegendText;
                plan.SingleFont = legendFont;
                plan.SingleMaxW = legendMaxW;
                plan.SingleMaxH = legendMaxH;
                for (int i = 0; i < entries.Count; i++) plan.SingleCardTags.Add(entries[i].Tag);
                if (groupSafeEntries && !string.IsNullOrEmpty(sharedBanner))
                    plan.SharedBanner = sharedBanner;
                return plan;
            }

            plan.IsSingleCard = false;
            int colFont = Math.Max(9, legendFont - 1);
            int maxCols = Math.Max(1, Math.Min(4, (int)Math.Floor((legendMaxW + 6f) / 180f)));
            // D5-M6: Clamp column width strictly within legendMaxW (never forcing 100px on an 80px viewport!).
            float colMaxW = Math.Min(360f, Math.Min(legendMaxW, Math.Max(32f, (legendMaxW - (maxCols - 1) * 6f) / maxCols)));
            plan.ColFont = colFont;
            plan.ColMaxW = colMaxW;

            int wrapUnits = Math.Max(18, (int)Math.Floor(colMaxW / Math.Max(6f, colFont * 0.65f)));
            var wrappedLines = new List<LegendLine>(entries.Count * 4);
            for (int vi = 0; vi < entries.Count; vi++)
            {
                var s = entries[vi].Summary;
                if (groupSafeEntries && IsGroupableSafe(s)) continue;
                string rawText = ResolveEntryDetailText(s, hideDirectDamage);
                string formatted = LandingCardTextFormatter.FitCardTextPreservingPercentages(rawText, wrapUnits);
                if (string.IsNullOrEmpty(formatted)) formatted = "安全";
                if (groupSafeEntries) AppendEntryLinesQuiet(wrappedLines, entries[vi].Tag, s, formatted, sharedBanner);
                else AppendEntryLines(wrappedLines, entries[vi].Tag, s, formatted);
            }
            if (groupSafeEntries) AppendSafeGroups(wrappedLines, entries, wrapUnits);

            // Reserve measured space for teammate banner on continuation pages only when all visible summaries share one teammate actor.
            string pageBanner = sharedBanner;
            string pageHeaderProbe = string.IsNullOrEmpty(pageBanner) ? string.Empty : (pageBanner + "\n");

            bool useCompactFooter = !probe(FullFooterProbe.Substring(1), colFont, colMaxW, legendMaxH, out _);
            string footerProbe = useCompactFooter ? CompactFooterProbe : FullFooterProbe;

            DenseLegendPlan ReturnCompactFallback()
            {
                string compactLegend;
                if (hideDirectDamage)
                {
                    var filteredBadges = new string[entries.Count];
                    for (int i = 0; i < entries.Count; i++)
                    {
                        filteredBadges[i] = LandingBadgeFormatter.FormatCompactTileBadge(entries[i].Tag, entries[i].Summary, hideDirectDamage: true);
                    }
                    compactLegend = string.Join("\n", filteredBadges);
                }
                else
                {
                    compactLegend = string.Join("\n", badgeTexts ?? Array.Empty<string>());
                }
                if (!string.IsNullOrEmpty(compactLegend) && probe(compactLegend, colFont, legendMaxW, legendMaxH, out _))
                {
                    plan.IsSingleCard = true;
                    plan.SingleText = compactLegend;
                    plan.SingleFont = colFont;
                    plan.SingleMaxW = legendMaxW;
                    plan.SingleMaxH = legendMaxH;
                    for (int i = 0; i < entries.Count; i++) plan.SingleCardTags.Add(entries[i].Tag);
                }
                plan.UseCompactFooter = useCompactFooter;
                return plan;
            }

            var slices = new List<(string Text, float Width, HashSet<int> Tags)>(4);
            int cursor = 0;
            int splitAttempts = 0;
            // A09 anti-stall bound: every split strictly shrinks body length, plus hard step cap prevents any pathological probe from stalling.
            int loopSteps = 0;
            int maxLoopSteps = Math.Max(96, entries.Count * 48 + wrappedLines.Count * 12);
            while (cursor < wrappedLines.Count)
            {
                if (++loopSteps > maxLoopSteps)
                {
                    slices.Clear();
                    return ReturnCompactFallback();
                }

                int lo = 1;
                int hi = wrappedLines.Count - cursor;
                int bestTake = 0;
                float bestWidth = colMaxW;
                while (lo <= hi)
                {
                    int mid = lo + ((hi - lo) >> 1);
                    string trialText = pageHeaderProbe + BuildSliceText(wrappedLines, cursor, mid) + footerProbe;
                    if (probe(trialText, colFont, colMaxW, legendMaxH, out float probeW))
                    {
                        bestTake = mid;
                        bestWidth = probeW;
                        lo = mid + 1;
                    }
                    else
                    {
                        hi = mid - 1;
                    }
                }

                // Re-review #4 (#6): Never strand a '~'-ending range half (e.g. "[1] 0.00%~") at the bottom of a page
                // when its indented continuation half ("  100.00%") immediately follows and belongs on the same page!
                if (bestTake >= 2 &&
                    cursor + bestTake < wrappedLines.Count &&
                    !wrappedLines[cursor + bestTake].HasOwnPrefix &&
                    wrappedLines[cursor + bestTake - 1].Text.TrimEnd().EndsWith("~", StringComparison.Ordinal))
                {
                    string prevTrial = pageHeaderProbe + BuildSliceText(wrappedLines, cursor, bestTake - 1) + footerProbe;
                    if (probe(prevTrial, colFont, colMaxW, legendMaxH, out float prevW))
                    {
                        bestTake--;
                        bestWidth = prevW;
                    }
                }

                if (bestTake == 0)
                {
                    // Single line + footer did not fit: step narrower width down until the body actually splits (A09).
                    bool didSplit = false;
                    while (splitAttempts < 5)
                    {
                        splitAttempts++;
                        int narrower = Math.Max(8, wrapUnits - splitAttempts * 3);
                        var curItem = wrappedLines[cursor];
                        if (TrySplitLegendLineWithProgress(curItem, narrower, out var replacement))
                        {
                            wrappedLines.RemoveAt(cursor);
                            wrappedLines.InsertRange(cursor, replacement);
                            didSplit = true;
                            break;
                        }
                    }
                    if (didSplit) continue;
                    // Re-review #5 (#5): When a multi-digit tag prefix ("[10] ") + atomic token ("0.00%~" / "100.00%")
                    // overflows narrow widths as one line, emit the tag header on its own line ("[10]\n  100.00%") so
                    // attribution and intact percentages both fit without discarding accumulated pages!
                    var stuckItem = wrappedLines[cursor];
                    if (!string.IsNullOrEmpty(stuckItem.ContinuationPrefix))
                    {
                        string hdrOnly = stuckItem.ContinuationPrefix.TrimEnd();
                        string bodyOnly = stuckItem.HasOwnPrefix && stuckItem.Text.StartsWith(stuckItem.ContinuationPrefix, StringComparison.Ordinal)
                            ? stuckItem.Text.Substring(stuckItem.ContinuationPrefix.Length).Trim()
                            : stuckItem.Text.Trim();
                        if (hdrOnly.Length > 0 && bodyOnly.Length > 0 && !string.Equals(stuckItem.Text.Trim(), hdrOnly, StringComparison.Ordinal))
                        {
                            string detachedBody = hdrOnly + "\n  " + bodyOnly;
                            string detachedFlush = hdrOnly + "\n" + bodyOnly;
                            if (probe(pageHeaderProbe + detachedBody + footerProbe, colFont, colMaxW, legendMaxH, out float detW))
                            {
                                splitAttempts = 0;
                                slices.Add((detachedBody, detW, CollectSliceTags(wrappedLines, cursor, 1)));
                                cursor++;
                                continue;
                            }
                            if (probe(pageHeaderProbe + detachedFlush + footerProbe, colFont, colMaxW, legendMaxH, out float detFlushW))
                            {
                                splitAttempts = 0;
                                slices.Add((detachedFlush, detFlushW, CollectSliceTags(wrappedLines, cursor, 1)));
                                cursor++;
                                continue;
                            }
                        }
                    }
                    if (!useCompactFooter)
                    {
                        useCompactFooter = true;
                        footerProbe = CompactFooterProbe;
                        splitAttempts = 0;
                        continue;
                    }
                    // D5-M6: Even 1 detail line + compact footer clipped — never commit an unfit detail slice!
                    slices.Clear();
                    return ReturnCompactFallback();
                }

                splitAttempts = 0;
                string sliceBody = BuildSliceText(wrappedLines, cursor, bestTake);
                var sliceTags = CollectSliceTags(wrappedLines, cursor, bestTake);
                slices.Add((sliceBody, bestWidth, sliceTags));
                cursor += bestTake;
            }

            // Pack measured slices into non-overlapping pages strictly within reserved legendMaxW.
            var rawPages = new List<List<string>>(4);
            var rawPageTags = new List<List<HashSet<int>>>(4);
            List<string> currentPage = null;
            List<HashSet<int>> currentPageTags = null;
            float usedW = 0f;
            for (int si = 0; si < slices.Count; si++)
            {
                float sw = Math.Min(colMaxW, Math.Max(40f, slices[si].Width));
                if (currentPage == null ||
                    currentPage.Count >= maxCols ||
                    (currentPage.Count > 0 && usedW + 6f + sw > legendMaxW))
                {
                    currentPage = new List<string>(maxCols);
                    currentPageTags = new List<HashSet<int>>(maxCols);
                    rawPages.Add(currentPage);
                    rawPageTags.Add(currentPageTags);
                    usedW = 0f;
                }
                currentPage.Add(slices[si].Text);
                currentPageTags.Add(slices[si].Tags);
                usedW += (currentPage.Count > 1 ? 6f : 0f) + sw;
            }

            int totalPages = rawPages.Count;
            for (int pi = 0; pi < totalPages; pi++)
            {
                var page = rawPages[pi];
                if (!string.IsNullOrEmpty(pageBanner) && page.Count > 0 && !page[0].StartsWith(pageBanner, StringComparison.Ordinal))
                {
                    page[0] = pageBanner + "\n" + page[0];
                }
                if (totalPages > 1 && page.Count > 0)
                {
                    string footer = useCompactFooter
                        ? ("\n[" + (pi + 1) + "/" + totalPages + "]")
                        : ("\n[第 " + (pi + 1) + "/" + totalPages + " 页 · 自动轮播]");
                    page[page.Count - 1] = page[page.Count - 1] + footer;
                }
                plan.Pages.Add(page);
                plan.PageColumnTags.Add(rawPageTags[pi]);
            }
            if (plan.Pages.Count > 0 && !string.IsNullOrEmpty(pageBanner))
            {
                plan.SharedBanner = pageBanner;
            }
            plan.UseCompactFooter = useCompactFooter;
            return plan;
        }

        private static string ResolveEntryDetailText(LandingTileThreatSummary s, bool hideDirectDamage)
        {
            if (s == null) return "安全";
            if (hideDirectDamage)
            {
                string filtered = LandingThreatPredictor.FormatCardText(s, maxDisplayEntries: 0, hideDirectDamage: true);
                return !string.IsNullOrEmpty(filtered) ? filtered : OverlayTokens.SeverityGlyph(s.Severity) + OverlayTokens.SeverityLabel(s.Severity);
            }
            return !string.IsNullOrEmpty(s.FullCardText) ? s.FullCardText : "安全";
        }

        public static string ResolveSharedTeammateBanner(IReadOnlyList<DenseLegendEntry> entries)
        {
            if (entries.Count == 0 || entries[0].Summary == null || !entries[0].Summary.IsTeammateActor)
                return string.Empty;
            string firstLabel = LandingThreatPredictor.FormatShortActorLabel(entries[0].Summary.ActorDisplayLabel);
            for (int vi = 1; vi < entries.Count; vi++)
            {
                var vs = entries[vi].Summary;
                if (vs == null || !vs.IsTeammateActor ||
                    !string.Equals(LandingThreatPredictor.FormatShortActorLabel(vs.ActorDisplayLabel), firstLabel, StringComparison.Ordinal))
                {
                    return string.Empty;
                }
            }
            return "【" + firstLabel + "】";
        }
    }
}
