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
            var res = new CardFitResult { RenderedText = LandingCardStyler.NormalizeLineEndings(text), EffectiveFont = fontSize };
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

        public static bool ShouldMeasureCandidateWithTitleRow(bool hasTitleRow, string titleLine, string cand)
        {
            if (!hasTitleRow) return false;
            if (titleLine == null) return true;
            if (string.IsNullOrEmpty(cand)) return false;
            if (cand.StartsWith(titleLine, StringComparison.Ordinal)) return true;
            int nl = cand.IndexOf('\n');
            if (nl <= 0) return false;
            string firstLine = cand.Substring(0, nl);
            if (titleLine.StartsWith(firstLine, StringComparison.Ordinal)) return true;
            if (firstLine.Length >= 2 && firstLine[firstLine.Length - 1] == '…')
            {
                string stem = firstLine.Substring(0, firstLine.Length - 1);
                if (stem.Length > 0 && titleLine.StartsWith(stem, StringComparison.Ordinal)) return true;
            }
            return false;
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
            string safeText = LandingCardStyler.NormalizeLineEndings(text);
            var initial = Fit(safeText, fontSize, compact, padX, padY, maxCardW, maxCardH, measure);
            if (!initial.MeasureOk) return empty;
            if (!initial.Clipped &&
                TryAcceptSinglePageWithoutHiddenWrap(initial.RenderedText, initial.EffectiveFont, compact, hasTitleRow, padX, padY, maxCardW, maxCardH, measure, out var initRes))
            {
                return initRes;
            }

            float widthCap = IsFinitePositive(viewportMaxW) ? Math.Max(maxCardW, viewportMaxW) : maxCardW;
            float heightCap = IsFinitePositive(viewportMaxH) ? Math.Max(maxCardH, viewportMaxH) : maxCardH;
            bool canWiden = widthCap > maxCardW + 0.5f;
            bool canTall = heightCap > maxCardH + 0.5f;

            if (canWiden)
            {
                var wider = Fit(safeText, fontSize, compact, padX, padY, widthCap, maxCardH, measure);
                if (wider.MeasureOk && !wider.Clipped &&
                    TryAcceptSinglePageWithoutHiddenWrap(wider.RenderedText, wider.EffectiveFont, compact, hasTitleRow, padX, padY, widthCap, maxCardH, measure, out var wideRes))
                {
                    return wideRes;
                }
            }

            string[] lines = safeText.Split('\n');
            bool allowTitle = !compact && hasTitleRow && lines.Length > 1;
            bool allowPin = !compact && lines.Length > 1;
            if (lines.Length > 1)
            {
                if (allowPin && TryPaginateLines(lines, allowTitle, pinSummary: true, fontSize, padX, padY, maxCardW, maxCardH, measure, out var res, compact, rejectAutoWrappedAtomic: true))
                    return res;
                if (allowPin && canWiden && TryPaginateLines(lines, allowTitle, pinSummary: true, fontSize, padX, padY, widthCap, maxCardH, measure, out res, compact, rejectAutoWrappedAtomic: true))
                    return res;
                if (TryPaginateLines(lines, allowTitle, pinSummary: false, fontSize, padX, padY, maxCardW, maxCardH, measure, out res, compact, rejectAutoWrappedAtomic: true))
                    return res;
                if (canWiden && TryPaginateLines(lines, allowTitle, pinSummary: false, fontSize, padX, padY, widthCap, maxCardH, measure, out res, compact, rejectAutoWrappedAtomic: true))
                    return res;

                if (canTall)
                {
                    var expanded = Fit(safeText, fontSize, compact, padX, padY, widthCap, heightCap, measure);
                    if (expanded.MeasureOk && !expanded.Clipped &&
                        TryAcceptSinglePageWithoutHiddenWrap(expanded.RenderedText, expanded.EffectiveFont, compact, hasTitleRow, padX, padY, widthCap, heightCap, measure, out var expRes))
                        return expRes;
                    if (allowPin && TryPaginateLines(lines, allowTitle, pinSummary: true, fontSize, padX, padY, widthCap, heightCap, measure, out res, compact, rejectAutoWrappedAtomic: true))
                        return res;
                    if (TryPaginateLines(lines, allowTitle, pinSummary: false, fontSize, padX, padY, widthCap, heightCap, measure, out res, compact, rejectAutoWrappedAtomic: true))
                        return res;
                }
            }
            else if (canTall)
            {
                var expandedSingle = Fit(safeText, fontSize, compact, padX, padY, widthCap, heightCap, measure);
                if (expandedSingle.MeasureOk && !expandedSingle.Clipped &&
                    TryAcceptSinglePageWithoutHiddenWrap(expandedSingle.RenderedText, expandedSingle.EffectiveFont, compact, hasTitleRow, padX, padY, widthCap, heightCap, measure, out var expSingleRes))
                    return expSingleRes;
            }

            // Narrow/short viewport fallback: wrap/split logical lines into measured physical rows and paginate
            // (try title-preserving wrapped layouts BEFORE dropping the title on logical lines, Astra R4 M1).
            int minFont = Math.Min(MinFont, fontSize);
            string[] wrapped = ExpandWrappedLines(lines, minFont, padX, widthCap, compact, measure);
            if (wrapped.Length > 1)
            {
                bool wrappedHasTitle = allowTitle && string.Equals(wrapped[0], lines[0], StringComparison.Ordinal);
                if (wrappedHasTitle && allowPin && TryPaginateLines(wrapped, includeTitle: true, pinSummary: true, minFont, padX, padY, widthCap, maxCardH, measure, out var wres, compact))
                    return wres;
                if (wrappedHasTitle && allowPin && canTall && TryPaginateLines(wrapped, includeTitle: true, pinSummary: true, minFont, padX, padY, widthCap, heightCap, measure, out wres, compact))
                    return wres;
                if (wrappedHasTitle && TryPaginateLines(wrapped, includeTitle: true, pinSummary: false, minFont, padX, padY, widthCap, maxCardH, measure, out wres, compact))
                    return wres;
                if (wrappedHasTitle && canTall && TryPaginateLines(wrapped, includeTitle: true, pinSummary: false, minFont, padX, padY, widthCap, heightCap, measure, out wres, compact))
                    return wres;
            }

            if (lines.Length > 1 && allowTitle &&
                TryPaginateLines(lines, includeTitle: false, pinSummary: false, fontSize, padX, padY, widthCap, heightCap, measure, out var noTitleRes, compact))
            {
                return noTitleRes;
            }

            if (wrapped.Length > 1)
            {
                if (TryPaginateLines(wrapped, includeTitle: false, pinSummary: false, minFont, padX, padY, widthCap, maxCardH, measure, out var wres, compact))
                    return wres;
                if (canTall && TryPaginateLines(wrapped, includeTitle: false, pinSummary: false, minFont, padX, padY, widthCap, heightCap, measure, out wres, compact))
                    return wres;
                if (TryPaginateLines(wrapped, includeTitle: false, pinSummary: false, minFont, padX, padY, widthCap, maxCardH, measure, out wres, compact, includeFooter: false))
                    return wres;
                if (canTall && TryPaginateLines(wrapped, includeTitle: false, pinSummary: false, minFont, padX, padY, widthCap, heightCap, measure, out wres, compact, includeFooter: false))
                    return wres;

                return new CardPaginationResult
                {
                    MeasureOk = true,
                    AnyClipped = true,
                    EffectiveMaxWidth = widthCap,
                    EffectiveMaxHeight = heightCap,
                    EffectiveFont = minFont,
                    PagesHaveTitleRow = false,
                    Pages = wrapped
                };
            }

            if (lines.Length > 1)
            {
                if (TryPaginateLines(lines, includeTitle: false, pinSummary: false, minFont, padX, padY, widthCap, heightCap, measure, out var noFootRes, compact, includeFooter: false))
                    return noFootRes;
            }

            return SinglePageResult(initial.RenderedText, widthCap, heightCap, initial.EffectiveFont, hasTitleRow, clipped: true);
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
            // Scan the full contiguous summary tail without a fixed row cap (Astra R2 L3).
            while (idx > bodyStart)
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

        private static bool IsSoftWrapBreakChar(char ch)
            => ch == ' ' || ch == '，' || ch == '、' || ch == '/' || ch == '：' || ch == '；' || ch == ',';

        private static string[] ExpandWrappedLines(
            string[] rawLines,
            int minFont,
            float padX,
            float widthCap,
            bool compact,
            CardTextMeasure measure)
        {
            var outLines = new List<string>(rawLines.Length * 2);
            float availTextW = Math.Max(1f, widthCap - padX * 2f);
            float maxSingleRowH = 0f;
            if (!compact && measure("中", minFont, singleLine: false, out _, out float probeRowH) &&
                PopupPagination.IsValidMeasuredWidth(probeRowH) && probeRowH > 0f)
            {
                maxSingleRowH = probeRowH * 1.45f;
            }
            for (int i = 0; i < rawLines.Length; i++)
            {
                string line = rawLines[i] ?? string.Empty;
                if (line.Length == 0)
                {
                    outLines.Add(string.Empty);
                    continue;
                }
                string[] semanticSubs;
                if (!compact)
                {
                    var lf = Fit(line, minFont, compact: false, padX, padY: 0f, widthCap, 1_000_000f, measure);
                    semanticSubs = (lf.MeasureOk && lf.RenderedText != null ? lf.RenderedText : line).Split('\n');
                }
                else
                {
                    semanticSubs = new[] { line };
                }

                bool lineHasContent = !IsAllWhitespace(line, 0, line.Length);
                for (int si = 0; si < semanticSubs.Length; si++)
                {
                    string sub = semanticSubs[si] ?? string.Empty;
                    if (sub.Length == 0 || (lineHasContent && IsAllWhitespace(sub, 0, sub.Length))) continue;
                    if (measure(sub, minFont, singleLine: compact, out float sw, out float sh) &&
                        PopupPagination.IsValidMeasuredWidth(sw) &&
                        sw <= availTextW + 0.01f &&
                        (maxSingleRowH <= 0f || !PopupPagination.IsValidMeasuredWidth(sh) || sh <= maxSingleRowH))
                    {
                        outLines.Add(sub);
                        continue;
                    }
                    // Strip synthetic continuation indentation ("  ") when wrapping a narrow sub-line so it cannot
                    // force an indentation-only row onto its own page (Astra R10 L2).
                    if (si > 0 && sub.StartsWith("  ", StringComparison.Ordinal))
                    {
                        string trimmedSub = sub.TrimStart(' ');
                        if (trimmedSub.Length == 0) continue;
                        if (FitsSingleRow(trimmedSub, minFont, compact, availTextW, maxSingleRowH, measure))
                        {
                            outLines.Add(trimmedSub);
                            continue;
                        }
                        sub = trimmedSub;
                    }
                    int[] bounds = UnicodeGraphemeSegmenter.GetGraphemeBoundaries(sub);
                    int clusterCount = bounds.Length - 1;
                    int pos = 0;
                    while (pos < clusterCount)
                    {
                        int lo = 1;
                        int hi = clusterCount - pos;
                        while (lo < hi)
                        {
                            int mid = lo + ((hi - lo + 1) >> 1);
                            string cand = sub.Substring(bounds[pos], bounds[pos + mid] - bounds[pos]);
                            if (measure(cand, minFont, singleLine: compact, out float cw, out float ch) &&
                                PopupPagination.IsValidMeasuredWidth(cw) &&
                                cw <= availTextW + 0.01f &&
                                (maxSingleRowH <= 0f || !PopupPagination.IsValidMeasuredWidth(ch) || ch <= maxSingleRowH))
                            {
                                lo = mid;
                            }
                            else
                            {
                                hi = mid - 1;
                            }
                        }
                        int take = lo;
                        if (pos + take < clusterCount)
                        {
                            if (take >= 4)
                            {
                                int half = take >> 1;
                                for (int back = take; back > half; back--)
                                {
                                    int candChar = bounds[pos + back];
                                    char tail = sub[candChar - 1];
                                    if (IsSoftWrapBreakChar(tail) && !TryFindBisectedAtomicToken(sub, bounds, bounds[pos], candChar, out _, out _))
                                    {
                                        take = back;
                                        break;
                                    }
                                }
                            }
                            // Never bisect a percentage/numeric/signed/parenthesized atomic token when it fits on the next row (Astra R4 M2 / R10 M3).
                            int cutChar = bounds[pos + take];
                            if (TryFindBisectedAtomicToken(sub, bounds, bounds[pos], cutChar, out int tokStart, out int tokEnd))
                            {
                                int adjustedChar = -1;
                                string fullTok = sub.Substring(tokStart, tokEnd - tokStart);
                                bool prefixOnlySpaces = IsAllWhitespace(sub, bounds[pos], tokStart);
                                if (tokStart > bounds[pos] && !prefixOnlySpaces &&
                                    FitsSingleRow(fullTok, minFont, compact, availTextW, maxSingleRowH, measure))
                                {
                                    adjustedChar = tokStart;
                                }
                                else if ((sub[tokStart] == '(' || sub[tokStart] == '（') &&
                                         cutChar < tokEnd - 1 &&
                                         FitsSingleRow(sub.Substring(tokStart + 1, tokEnd - tokStart - 2),
                                             minFont, compact, availTextW, maxSingleRowH, measure))
                                {
                                    // Leave the opening delimiter on this row so the number and its unit stay together.
                                    adjustedChar = tokStart + 1;
                                }
                                else
                                {
                                    int tildePos = sub.IndexOf('~', tokStart, tokEnd - tokStart);
                                    if (tildePos > tokStart && tildePos + 1 < tokEnd)
                                    {
                                        if (cutChar > tildePos + 1 &&
                                            FitsSingleRow(sub.Substring(tildePos + 1, tokEnd - (tildePos + 1)), minFont, compact, availTextW, maxSingleRowH, measure))
                                        {
                                            adjustedChar = tildePos + 1;
                                        }
                                        else if (cutChar <= tildePos + 1 && tokStart > bounds[pos] && !prefixOnlySpaces &&
                                                 FitsSingleRow(sub.Substring(tokStart, tildePos + 1 - tokStart), minFont, compact, availTextW, maxSingleRowH, measure))
                                        {
                                            adjustedChar = tokStart;
                                        }
                                    }
                                }
                                if (adjustedChar > bounds[pos])
                                {
                                    for (int back = take - 1; back >= 1; back--)
                                    {
                                        if (bounds[pos + back] <= adjustedChar)
                                        {
                                            if (bounds[pos + back] == adjustedChar) take = back;
                                            break;
                                        }
                                    }
                                }
                            }
                        }
                        string piece = sub.Substring(bounds[pos], bounds[pos + take] - bounds[pos]);
                        if (!lineHasContent || !IsAllWhitespace(piece, 0, piece.Length))
                            outLines.Add(piece);
                        pos += take;
                    }
                }
            }
            return outLines.ToArray();
        }

        private static bool FitsSingleRow(
            string s, int fontSize, bool compact, float availTextW, float maxSingleRowH, CardTextMeasure measure)
        {
            return measure(s, fontSize, singleLine: compact, out float w, out float h) &&
                   PopupPagination.IsValidMeasuredWidth(w) &&
                   w <= availTextW + 0.01f &&
                   (maxSingleRowH <= 0f || !PopupPagination.IsValidMeasuredWidth(h) || h <= maxSingleRowH);
        }

        private static bool IsAllWhitespace(string s, int start, int end)
        {
            for (int i = start; i < end; i++)
            {
                if (!char.IsWhiteSpace(s[i])) return false;
            }
            return true;
        }

        private static bool HasAtomicNumericCandidate(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if ((c >= '0' && c <= '9') || c == '致') return true;
            }
            return false;
        }

        private static bool HasHiddenAutoWrappedAtomicLine(
            string renderedText, int effFont, float availTextW, CardTextMeasure measure)
        {
            if (string.IsNullOrEmpty(renderedText) || !HasAtomicNumericCandidate(renderedText))
                return false;
            if (!measure("中", effFont, singleLine: false, out _, out float rowH) ||
                !PopupPagination.IsValidMeasuredWidth(rowH) || rowH <= 0f)
            {
                return false;
            }
            float maxSingleRowH = rowH * 1.45f;
            int nlCount = 0;
            for (int i = 0; i < renderedText.Length; i++)
                if (renderedText[i] == '\n') nlCount++;
            if (measure(renderedText, effFont, singleLine: false, out _, out float totH) &&
                PopupPagination.IsValidMeasuredWidth(totH) &&
                totH <= (nlCount + 1) * rowH * 1.15f)
            {
                return false;
            }
            string[] lines = renderedText.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i];
                if (!HasAtomicNumericCandidate(ln)) continue;
                if (measure(ln, effFont, singleLine: false, out _, out float lh) &&
                    PopupPagination.IsValidMeasuredWidth(lh) && lh > maxSingleRowH)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool TryAcceptSinglePageWithoutHiddenWrap(
            string renderedText,
            int effFont,
            bool compact,
            bool hasTitleRow,
            float padX,
            float padY,
            float boxW,
            float boxH,
            CardTextMeasure measure,
            out CardPaginationResult result)
        {
            result = null;
            if (compact || !HasHiddenAutoWrappedAtomicLine(renderedText, effFont, Math.Max(1f, boxW - padX * 2f), measure))
            {
                result = SinglePageResult(renderedText, boxW, boxH, effFont, hasTitleRow, clipped: false);
                return true;
            }
            string[] rawLines = renderedText.Split('\n');
            string[] explicitRows = ExpandWrappedLines(rawLines, effFont, padX, boxW, compact: false, measure);
            if (explicitRows.Length == 0)
                return false;
            string joined = string.Join("\n", explicitRows);
            bool keepTitle = hasTitleRow && string.Equals(explicitRows[0], rawLines[0], StringComparison.Ordinal);
            if (measure(joined, effFont, singleLine: false, out float jw, out float jh) &&
                PopupPagination.IsValidMeasuredWidth(jw) && PopupPagination.IsValidMeasuredWidth(jh) &&
                (float)Math.Ceiling(Math.Max(32f, jw + padX * 2f)) <= boxW &&
                (float)Math.Ceiling(Math.Max(20f, jh + padY * 2f)) <= boxH &&
                !HasHiddenAutoWrappedAtomicLine(joined, effFont, Math.Max(1f, boxW - padX * 2f), measure))
            {
                result = SinglePageResult(joined, boxW, boxH, effFont, keepTitle, clipped: false);
                return true;
            }
            return false;
        }

        private static bool TryFindBisectedAtomicToken(
            string s, int[] graphemeBounds, int rowStart, int cutChar, out int tokStart, out int tokEnd)
        {
            tokStart = 0;
            tokEnd = 0;
            int scan = rowStart;
            while (scan < cutChar)
            {
                char c = s[scan];
                int end = -1;
                if ((c == '(' || c == '（') && scan + 2 < s.Length)
                {
                    char n1 = s[scan + 1];
                    char expectedClose = c == '(' ? ')' : '）';
                    if (n1 == '<' || n1 == '>' || n1 == '+' || n1 == '-' || (n1 >= '0' && n1 <= '9'))
                    {
                        int innerLen = LandingCardTextFormatter.ScanAtomicNumericToken(s, scan + 1, out bool innerAtomic);
                        int closePos = scan + 1 + innerLen;
                        if (innerAtomic && closePos < s.Length && s[closePos] == expectedClose)
                            end = LandingCardTextFormatter.AlignEndToGraphemeBoundary(graphemeBounds, s.Length, closePos + 1);
                    }
                }
                else if (c == '<' || c == '>' || c == '+' || c == '-' || (c >= '0' && c <= '9'))
                {
                    int runLen = LandingCardTextFormatter.ScanAtomicNumericToken(s, scan, out bool isAtomic);
                    if (isAtomic && runLen > 1)
                    {
                        int rawEnd = scan + runLen;
                        if (rawEnd < s.Length && (s[rawEnd] == '）' || s[rawEnd] == ')'))
                            rawEnd++;
                        end = LandingCardTextFormatter.AlignEndToGraphemeBoundary(graphemeBounds, s.Length, rawEnd);
                    }
                }
                else if (c == '致' && scan + 1 < s.Length && s[scan + 1] == '死')
                {
                    int lLen = (scan + 2 < s.Length && (s[scan + 2] == '!' || s[scan + 2] == '?')) ? 3 : 2;
                    if (scan + lLen < s.Length && s[scan + lLen] == '）') lLen++;
                    end = LandingCardTextFormatter.AlignEndToGraphemeBoundary(graphemeBounds, s.Length, scan + lLen);
                }
                if (end > scan)
                {
                    if (end > cutChar)
                    {
                        tokStart = scan;
                        tokEnd = end;
                        return true;
                    }
                    scan = end;
                    continue;
                }
                scan++;
            }
            return false;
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
            out CardPaginationResult result,
            bool compact = false,
            bool includeFooter = true,
            bool rejectAutoWrappedAtomic = false)
        {
            result = null;
            string title = (includeTitle && lines.Length > 1) ? lines[0] : null;
            int bodyStart = title != null ? 1 : 0;
            int pinnedStart = pinSummary ? FindPinnedTailStart(lines, bodyStart) : lines.Length;
            int bodyEnd = pinnedStart;
            int bodyCount = bodyEnd - bodyStart;
            if (bodyCount <= 0) return false;

            string probeFooter = !includeFooter
                ? null
                : (bodyCount >= 990 ? "[9999/9999]" : (bodyCount >= 90 ? "[999/999]" : "[99/99]"));
            var slices = new List<(int Start, int Count)>(4);
            int cursor = bodyStart;
            while (cursor < bodyEnd)
            {
                int remaining = bodyEnd - cursor;
                string oneCand = ComposePageText(title, lines, cursor, 1, pinnedStart, probeFooter);
                var oneFit = Fit(oneCand, fontSize, compact: compact, padX, padY, pageMaxW, pageMaxH, measure);
                if (!oneFit.MeasureOk || oneFit.Clipped)
                    return false;

                int lo = 1;
                int hi = remaining;
                while (lo < hi)
                {
                    int mid = lo + ((hi - lo + 1) >> 1);
                    string midCand = ComposePageText(title, lines, cursor, mid, pinnedStart, probeFooter);
                    var midFit = Fit(midCand, fontSize, compact: compact, padX, padY, pageMaxW, pageMaxH, measure);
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
                string footer = (includeFooter && totalPages > 1)
                    ? ("[" + (p + 1).ToString(CultureInfo.InvariantCulture) + "/" + totalPages.ToString(CultureInfo.InvariantCulture) + "]")
                    : null;
                rawPages[p] = ComposePageText(title, lines, slices[p].Start, slices[p].Count, pinnedStart, footer);
                var pf = Fit(rawPages[p], fontSize, compact: compact, padX, padY, pageMaxW, pageMaxH, measure);
                if (!pf.MeasureOk || pf.Clipped)
                    return false;
                if (pf.EffectiveFont < uniformFont) uniformFont = pf.EffectiveFont;
            }

            var finalPages = new string[totalPages];
            float availPageTextW = Math.Max(1f, pageMaxW - padX * 2f);
            for (int p = 0; p < totalPages; p++)
            {
                var pf = Fit(rawPages[p], uniformFont, compact: compact, padX, padY, pageMaxW, pageMaxH, measure);
                if (!pf.MeasureOk || pf.Clipped)
                    return false;
                if (rejectAutoWrappedAtomic && !compact &&
                    HasHiddenAutoWrappedAtomicLine(pf.RenderedText, uniformFont, availPageTextW, measure))
                {
                    return false;
                }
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
