using System;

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
    }
}
