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

        private static void AppendEntryLines(List<string> sink, int tag, LandingTileThreatSummary s, string detail)
        {
            if (detail.IndexOf('\n') < 0)
            {
                sink.Add("[" + tag + "] " + detail);
                return;
            }
            string kindLabel = s != null ? LandingThreatPredictor.FormatCandidateKindTag(s.CandidateKind) : string.Empty;
            sink.Add("[" + tag + "] " + (string.IsNullOrEmpty(kindLabel) ? "候选落点" : kindLabel));
            var split = detail.Split('\n');
            for (int si = 0; si < split.Length; si++) sink.Add(split[si]);
        }

        /// <summary>
        /// Quiet legend entry: the card's own header (【P2】 / 【P2 保障点】 / 【保障点】) becomes the entry head instead of
        /// the generic "候选落点" filler, and is dropped entirely when it equals the shared page banner shown once on top;
        /// header-less multi-line cards use their first line as the head. Every other line is kept verbatim.
        /// </summary>
        private static void AppendEntryLinesQuiet(List<string> sink, int tag, LandingTileThreatSummary s, string detail, string sharedBanner)
        {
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
                sink.Add("[" + tag + "] " + head);
                for (int si = 0; si < split.Length; si++) sink.Add(split[si]);
                return;
            }
            sink.Add("[" + tag + "] " + split[0]);
            for (int si = 1; si < split.Length; si++) sink.Add(split[si]);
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

        internal static void AppendSafeGroups(List<string> sink, IReadOnlyList<DenseLegendEntry> entries)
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
                var sb = new System.Text.StringBuilder(32);
                sb.Append("○ ").Append(order[i]);
                foreach (int t in tags[order[i]]) sb.Append(" [").Append(t).Append(']');
                sink.Add(sb.ToString());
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
            var plan = new DenseLegendPlan { LegendMaxW = legendMaxW, LegendMaxH = legendMaxH };
            string sharedBanner = ResolveSharedTeammateBanner(entries);
            plan.SharedBanner = sharedBanner;
            var allLegendLines = new List<string>(entries.Count * 3);
            if (groupSafeEntries && !string.IsNullOrEmpty(sharedBanner)) allLegendLines.Add(sharedBanner);
            for (int i = 0; i < entries.Count; i++)
            {
                var s = entries[i].Summary;
                if (groupSafeEntries && IsGroupableSafe(s)) continue;
                string detail = s != null && !string.IsNullOrEmpty(s.FullCardText) ? s.FullCardText : "安全";
                if (groupSafeEntries) AppendEntryLinesQuiet(allLegendLines, entries[i].Tag, s, detail, sharedBanner);
                else AppendEntryLines(allLegendLines, entries[i].Tag, s, detail);
            }
            if (groupSafeEntries) AppendSafeGroups(allLegendLines, entries);

            int legendFont = Math.Max(10, cardFont - 1);
            string fullLegendText = string.Join("\n", allLegendLines);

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
            var wrappedLines = new List<string>(entries.Count * 4);
            for (int vi = 0; vi < entries.Count; vi++)
            {
                var s = entries[vi].Summary;
                if (groupSafeEntries && IsGroupableSafe(s)) continue;
                string rawText = s != null && !string.IsNullOrEmpty(s.FullCardText) ? s.FullCardText : "安全";
                string formatted = LandingCardTextFormatter.FitCardTextPreservingPercentages(rawText, wrapUnits);
                if (string.IsNullOrEmpty(formatted)) formatted = "安全";
                if (groupSafeEntries) AppendEntryLinesQuiet(wrappedLines, entries[vi].Tag, s, formatted, sharedBanner);
                else AppendEntryLines(wrappedLines, entries[vi].Tag, s, formatted);
            }
            if (groupSafeEntries) AppendSafeGroups(wrappedLines, entries);

            // Reserve measured space for teammate banner on continuation pages only when all visible summaries share one teammate actor.
            string pageBanner = sharedBanner;
            string pageHeaderProbe = string.IsNullOrEmpty(pageBanner) ? string.Empty : (pageBanner + "\n");

            bool useCompactFooter = !probe(FullFooterProbe.Substring(1), colFont, colMaxW, legendMaxH, out _);
            string footerProbe = useCompactFooter ? CompactFooterProbe : FullFooterProbe;

            var slices = new List<(string Text, float Width)>(4);
            int cursor = 0;
            int splitAttempts = 0;
            while (cursor < wrappedLines.Count)
            {
                int lo = 1;
                int hi = wrappedLines.Count - cursor;
                int bestTake = 0;
                float bestWidth = colMaxW;
                while (lo <= hi)
                {
                    int mid = lo + ((hi - lo) >> 1);
                    string trialText = pageHeaderProbe + string.Join("\n", wrappedLines.GetRange(cursor, mid)) + footerProbe;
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

                if (bestTake == 0)
                {
                    // Single line + footer did not fit: try narrower wrapping before falling back to compact footer / 1 line.
                    if (splitAttempts < 3)
                    {
                        splitAttempts++;
                        int narrower = Math.Max(12, wrapUnits - splitAttempts * 4);
                        string resplit = LandingCardTextFormatter.FitCardTextPreservingPercentages(wrappedLines[cursor], narrower);
                        if (!string.IsNullOrEmpty(resplit) && resplit.IndexOf('\n') >= 0)
                        {
                            var parts = resplit.Split('\n');
                            wrappedLines.RemoveAt(cursor);
                            wrappedLines.InsertRange(cursor, parts);
                            continue;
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
                    // Fall back stably to compact badge-summary lines cached once (zero per-frame rebuild thrash).
                    slices.Clear();
                    string compactLegend = string.Join("\n", badgeTexts ?? Array.Empty<string>());
                    if (probe(compactLegend, colFont, legendMaxW, legendMaxH, out _))
                    {
                        plan.IsSingleCard = true;
                        plan.SingleText = compactLegend;
                        plan.SingleFont = colFont;
                        plan.SingleMaxW = legendMaxW;
                        plan.SingleMaxH = legendMaxH;
                    }
                    plan.UseCompactFooter = useCompactFooter;
                    return plan;
                }

                splitAttempts = 0;
                string sliceBody = string.Join("\n", wrappedLines.GetRange(cursor, bestTake));
                slices.Add((sliceBody, bestWidth));
                cursor += bestTake;
            }

            // Pack measured slices into non-overlapping pages strictly within reserved legendMaxW.
            var rawPages = new List<List<string>>(4);
            List<string> currentPage = null;
            float usedW = 0f;
            for (int si = 0; si < slices.Count; si++)
            {
                float sw = Math.Min(colMaxW, Math.Max(40f, slices[si].Width));
                if (currentPage == null ||
                    currentPage.Count >= maxCols ||
                    (currentPage.Count > 0 && usedW + 6f + sw > legendMaxW))
                {
                    currentPage = new List<string>(maxCols);
                    rawPages.Add(currentPage);
                    usedW = 0f;
                }
                currentPage.Add(slices[si].Text);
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
            }
            plan.UseCompactFooter = useCompactFooter;
            return plan;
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
