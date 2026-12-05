using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MonsterPathPredictor.Core
{
    /// <summary>
    /// Measures raw (possibly styled) card text at a font size. Returns false when measurement is invalid.
    /// </summary>
    public delegate bool CardTextMeasure(string plainText, int fontSize, bool singleLine, out float textWidth, out float textHeight);

    public struct CardFitResult
    {
        public bool MeasureOk;
        public float Width;
        public float Height;
        public float TextWidth;
        public float TextHeight;
        public bool Clipped;
        public string RenderedText;
        public int EffectiveFont;
    }

    public sealed class CardPaginationResult
    {
        public bool MeasureOk;
        public bool AnyClipped;
        public float EffectiveMaxWidth;
        public float EffectiveMaxHeight;
        public int EffectiveFont;
        public bool PagesHaveTitleRow;
        public IReadOnlyList<string> Pages = Array.Empty<string>();
    }

    /// <summary>
    /// Engine-neutral landing-card sizing loop shared by the in-game renderer and the offline preview.
    /// Shrinks font down to 9px, then (non-compact cards only) re-wraps prose via
    /// <see cref="LandingCardTextFormatter.FitCardTextPreservingPercentages"/> so trailing distances and
    /// percentages are never clipped. Verbatim transcription of the v1.4.0 <c>PrepareLandingCard</c> loop.
    /// </summary>
    public static class LandingCardSizer
    {
        public const int MinFont = 9;

        public static CardFitResult Fit(
            string text,
            int fontSize,
            bool compact,
            float padX,
            float padY,
            float maxCardW,
            float maxCardH,
            CardTextMeasure measure)
        {
            var res = new CardFitResult { RenderedText = text ?? string.Empty, EffectiveFont = fontSize };
            if (measure == null) return res;
            string renderedText = res.RenderedText;
            bool measureOk = false;
            float w = 0f, h = 0f, tw = 0f, th = 0f;
            bool clipped = false;
            int minFont = Math.Min(MinFont, fontSize);
            int lastFont = fontSize;
            for (int effFont = fontSize; effFont >= minFont; effFont--)
            {
                lastFont = effFont;
                bool singleLine = compact && renderedText.IndexOf('\n') < 0;
                if (!measure(renderedText, effFont, singleLine, out tw, out th) ||
                    !PopupPagination.IsValidMeasuredWidth(tw) || !PopupPagination.IsValidMeasuredWidth(th))
                {
                    measureOk = false;
                    break;
                }
                measureOk = true;
                float wantW = (float)Math.Ceiling(Math.Max(32f, tw + padX * 2f));
                float wantH = (float)Math.Ceiling(Math.Max(20f, th + padY * 2f));

                if (wantW <= maxCardW && wantH <= maxCardH)
                {
                    w = wantW;
                    h = wantH;
                    clipped = false;
                    break;
                }

                if (effFont == minFont)
                {
                    // At minimum font size, shorten ONLY monster names / wrap non-percentage prose so trailing
                    // distance & percentage (e.g. "追 3 格：80.00%") are NEVER clipped (D1-H8 / D4-M8).
                    if (wantW > maxCardW && !compact)
                    {
                        float availTextW = Math.Max(24f, maxCardW - padX * 2f);
                        int budgetUnits = Math.Max(14, (int)Math.Floor(availTextW / Math.Max(4.2f, effFont * 0.56f)));
                        for (int fitPass = 0; fitPass < 3 && wantW > maxCardW; fitPass++)
                        {
                            string fitted = LandingCardTextFormatter.FitCardTextPreservingPercentages(renderedText, budgetUnits);
                            if (string.Equals(fitted, renderedText, StringComparison.Ordinal)) break;
                            renderedText = fitted;
                            bool fSingle = compact && renderedText.IndexOf('\n') < 0;
                            if (!measure(renderedText, effFont, fSingle, out float ftw, out float fth) ||
                                !PopupPagination.IsValidMeasuredWidth(ftw) || !PopupPagination.IsValidMeasuredWidth(fth))
                                break;
                            tw = ftw;
                            th = fth;
                            wantW = (float)Math.Ceiling(Math.Max(32f, tw + padX * 2f));
                            wantH = (float)Math.Ceiling(Math.Max(20f, th + padY * 2f));
                            if (wantW > maxCardW)
                            {
                                int nextBudget = Math.Max(10, (int)Math.Floor(budgetUnits * (availTextW / Math.Max(1f, tw))) - 1);
                                if (nextBudget >= budgetUnits) nextBudget = Math.Max(10, budgetUnits - 2);
                                if (nextBudget == budgetUnits) break;
                                budgetUnits = nextBudget;
                            }
                        }
                    }

                    // D4-M8: Report BOTH width and height clipping; never treat width-only clipping as a fit!
                    w = Math.Min(wantW, maxCardW);
                    h = Math.Min(wantH, maxCardH);
                    clipped = wantW > maxCardW || wantH > maxCardH;
                    break;
                }
            }

            res.MeasureOk = measureOk && w > 0f && h > 0f;
            res.Width = res.MeasureOk ? w : 0f;
            res.Height = res.MeasureOk ? h : 0f;
            res.TextWidth = tw;
            res.TextHeight = th;
            res.Clipped = res.MeasureOk && clipped;
            res.RenderedText = renderedText;
            res.EffectiveFont = lastFont;
            return res;
        }

        public static bool IsPinnedSummaryLine(string line)
        {
            if (string.IsNullOrEmpty(line)) return false;
            string t = line.TrimStart();
            return t.StartsWith("受击率：", StringComparison.Ordinal) ||
                   t.StartsWith("次数期望：", StringComparison.Ordinal) ||
                   t.StartsWith("直伤合计：", StringComparison.Ordinal) ||
                   t.StartsWith("合计：", StringComparison.Ordinal);
        }

        /// <summary>
        /// Fits a landing card inside <paramref name="maxCardW"/> × <paramref name="maxCardH"/> and, when
        /// clipped, expands locally within the viewport or splits lines into unclipped tile-local pages
        /// (<c>[1/N]</c>) preserving the title row and pinning trailing combined summary lines (<c>受击率：</c>,
        /// <c>直伤合计：</c>) whenever at least one body line fits alongside them.
        /// </summary>
        public static CardPaginationResult FitOrPaginate(
            string text,
            int fontSize,
            bool compact,
            bool hasTitleRow,
            float padX,
            float padY,
            float maxCardW,
            float maxCardH,
            float viewportMaxW,
            float viewportMaxH,
            CardTextMeasure measure)
        {
            var empty = new CardPaginationResult
            {
                EffectiveMaxWidth = maxCardW,
                EffectiveMaxHeight = maxCardH,
                EffectiveFont = fontSize,
                PagesHaveTitleRow = hasTitleRow
            };
            if (measure == null) return empty;
            string safeText = text ?? string.Empty;
            var initial = Fit(safeText, fontSize, compact, padX, padY, maxCardW, maxCardH, measure);
            if (!initial.MeasureOk) return empty;
            if (!initial.Clipped)
            {
                return SinglePageResult(initial.RenderedText, maxCardW, maxCardH, initial.EffectiveFont, hasTitleRow, clipped: false);
            }

            float widthCap = IsFinitePositive(viewportMaxW) ? Math.Max(maxCardW, viewportMaxW) : maxCardW;
            float heightCap = IsFinitePositive(viewportMaxH) ? Math.Max(maxCardH, viewportMaxH) : maxCardH;
            bool canWiden = widthCap > maxCardW + 0.5f;
            bool canTall = heightCap > maxCardH + 0.5f;

            if (canWiden)
            {
                var wider = Fit(safeText, fontSize, compact, padX, padY, widthCap, maxCardH, measure);
                if (wider.MeasureOk && !wider.Clipped)
                {
                    return SinglePageResult(wider.RenderedText, widthCap, maxCardH, wider.EffectiveFont, hasTitleRow, clipped: false);
                }
            }

            string[] lines = safeText.Split('\n');
            if (!compact && lines.Length > 1)
            {
                if (TryPaginateLines(lines, hasTitleRow, pinSummary: true, fontSize, padX, padY, maxCardW, maxCardH, measure, out var res))
                    return res;
                if (canWiden && TryPaginateLines(lines, hasTitleRow, pinSummary: true, fontSize, padX, padY, widthCap, maxCardH, measure, out res))
                    return res;
                if (TryPaginateLines(lines, hasTitleRow, pinSummary: false, fontSize, padX, padY, maxCardW, maxCardH, measure, out res))
                    return res;
                if (canWiden && TryPaginateLines(lines, hasTitleRow, pinSummary: false, fontSize, padX, padY, widthCap, maxCardH, measure, out res))
                    return res;

                if (canTall)
                {
                    var expanded = Fit(safeText, fontSize, compact, padX, padY, widthCap, heightCap, measure);
                    if (expanded.MeasureOk && !expanded.Clipped)
                        return SinglePageResult(expanded.RenderedText, widthCap, heightCap, expanded.EffectiveFont, hasTitleRow, clipped: false);
                    if (TryPaginateLines(lines, hasTitleRow, pinSummary: true, fontSize, padX, padY, widthCap, heightCap, measure, out res))
                        return res;
                    if (TryPaginateLines(lines, hasTitleRow, pinSummary: false, fontSize, padX, padY, widthCap, heightCap, measure, out res))
                        return res;
                }

                if (hasTitleRow && TryPaginateLines(lines, includeTitle: false, pinSummary: false, fontSize, padX, padY, widthCap, heightCap, measure, out res))
                    return res;

                // Extreme viewport smaller than a single line + footer: still expose every line across local pages.
                int total = lines.Length;
                var fallbackPages = new string[total];
                int minFont = Math.Min(MinFont, fontSize);
                for (int i = 0; i < total; i++)
                {
                    fallbackPages[i] = lines[i] + "\n[" + (i + 1).ToString(CultureInfo.InvariantCulture) + "/" + total.ToString(CultureInfo.InvariantCulture) + "]";
                }
                return new CardPaginationResult
                {
                    MeasureOk = true,
                    AnyClipped = true,
                    EffectiveMaxWidth = widthCap,
                    EffectiveMaxHeight = heightCap,
                    EffectiveFont = minFont,
                    PagesHaveTitleRow = false,
                    Pages = fallbackPages
                };
            }

            if (canTall)
            {
                var expandedSingle = Fit(safeText, fontSize, compact, padX, padY, widthCap, heightCap, measure);
                if (expandedSingle.MeasureOk && !expandedSingle.Clipped)
                    return SinglePageResult(expandedSingle.RenderedText, widthCap, heightCap, expandedSingle.EffectiveFont, hasTitleRow, clipped: false);
                if (expandedSingle.MeasureOk)
                    return SinglePageResult(expandedSingle.RenderedText, widthCap, heightCap, expandedSingle.EffectiveFont, hasTitleRow, clipped: true);
            }

            return SinglePageResult(initial.RenderedText, maxCardW, maxCardH, initial.EffectiveFont, hasTitleRow, clipped: true);
        }

        private static bool IsFinitePositive(float v) => !float.IsNaN(v) && !float.IsInfinity(v) && v > 0f;

        private static CardPaginationResult SinglePageResult(
            string renderedText, float maxW, float maxH, int effFont, bool hasTitleRow, bool clipped)
        {
            return new CardPaginationResult
            {
                MeasureOk = true,
                AnyClipped = clipped,
                EffectiveMaxWidth = maxW,
                EffectiveMaxHeight = maxH,
                EffectiveFont = effFont,
                PagesHaveTitleRow = hasTitleRow,
                Pages = new[] { renderedText }
            };
        }

        private static int FindPinnedTailStart(string[] lines, int bodyStart)
        {
            int end = lines.Length;
            int idx = end;
            bool sawSummary = false;
            while (idx > bodyStart && (end - idx) < 3)
            {
                string candidate = lines[idx - 1];
                if (IsPinnedSummaryLine(candidate))
                {
                    sawSummary = true;
                    idx--;
                    continue;
                }
                if (!sawSummary && string.Equals(candidate != null ? candidate.Trim() : string.Empty, "传送门", StringComparison.Ordinal))
                {
                    idx--;
                    continue;
                }
                break;
            }
            return (sawSummary && idx > bodyStart) ? idx : end;
        }

        private static string ComposePageText(
            string title,
            string[] lines,
            int sliceStart,
            int sliceCount,
            int pinnedStart,
            string footer)
        {
            var sb = new StringBuilder((sliceCount + 3) * 24);
            bool any = false;
            if (title != null)
            {
                sb.Append(title);
                any = true;
            }
            for (int i = 0; i < sliceCount; i++)
            {
                if (any) sb.Append('\n');
                sb.Append(lines[sliceStart + i]);
                any = true;
            }
            for (int i = pinnedStart; i < lines.Length; i++)
            {
                if (any) sb.Append('\n');
                sb.Append(lines[i]);
                any = true;
            }
            if (!string.IsNullOrEmpty(footer))
            {
                if (any) sb.Append('\n');
                sb.Append(footer);
            }
            return sb.ToString();
        }

        private static bool TryPaginateLines(
            string[] lines,
            bool includeTitle,
            bool pinSummary,
            int fontSize,
            float padX,
            float padY,
            float pageMaxW,
            float pageMaxH,
            CardTextMeasure measure,
            out CardPaginationResult result)
        {
            result = null;
            string title = (includeTitle && lines.Length > 1) ? lines[0] : null;
            int bodyStart = title != null ? 1 : 0;
            int pinnedStart = pinSummary ? FindPinnedTailStart(lines, bodyStart) : lines.Length;
            int bodyEnd = pinnedStart;
            int bodyCount = bodyEnd - bodyStart;
            if (bodyCount <= 0) return false;

            string probeFooter = bodyCount >= 90 ? "[999/999]" : "[99/99]";
            var slices = new List<(int Start, int Count)>(4);
            int cursor = bodyStart;
            while (cursor < bodyEnd)
            {
                int remaining = bodyEnd - cursor;
                string oneCand = ComposePageText(title, lines, cursor, 1, pinnedStart, probeFooter);
                var oneFit = Fit(oneCand, fontSize, compact: false, padX, padY, pageMaxW, pageMaxH, measure);
                if (!oneFit.MeasureOk || oneFit.Clipped)
                    return false;

                int lo = 1;
                int hi = remaining;
                while (lo < hi)
                {
                    int mid = lo + ((hi - lo + 1) >> 1);
                    string midCand = ComposePageText(title, lines, cursor, mid, pinnedStart, probeFooter);
                    var midFit = Fit(midCand, fontSize, compact: false, padX, padY, pageMaxW, pageMaxH, measure);
                    if (midFit.MeasureOk && !midFit.Clipped)
                        lo = mid;
                    else
                        hi = mid - 1;
                }
                slices.Add((cursor, lo));
                cursor += lo;
            }

            int totalPages = slices.Count;
            var rawPages = new string[totalPages];
            int uniformFont = fontSize;
            for (int p = 0; p < totalPages; p++)
            {
                string footer = totalPages > 1
                    ? ("[" + (p + 1).ToString(CultureInfo.InvariantCulture) + "/" + totalPages.ToString(CultureInfo.InvariantCulture) + "]")
                    : null;
                rawPages[p] = ComposePageText(title, lines, slices[p].Start, slices[p].Count, pinnedStart, footer);
                var pf = Fit(rawPages[p], fontSize, compact: false, padX, padY, pageMaxW, pageMaxH, measure);
                if (!pf.MeasureOk || pf.Clipped)
                    return false;
                if (pf.EffectiveFont < uniformFont) uniformFont = pf.EffectiveFont;
            }

            var finalPages = new string[totalPages];
            for (int p = 0; p < totalPages; p++)
            {
                var pf = Fit(rawPages[p], uniformFont, compact: false, padX, padY, pageMaxW, pageMaxH, measure);
                if (!pf.MeasureOk || pf.Clipped)
                    return false;
                finalPages[p] = pf.RenderedText;
            }

            result = new CardPaginationResult
            {
                MeasureOk = true,
                AnyClipped = false,
                EffectiveMaxWidth = pageMaxW,
                EffectiveMaxHeight = pageMaxH,
                EffectiveFont = uniformFont,
                PagesHaveTitleRow = title != null,
                Pages = finalPages
            };
            return true;
        }
    }
}
