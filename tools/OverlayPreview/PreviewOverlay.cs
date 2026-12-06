using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.OverlayPreview
{
    /// <summary>One measured card/pill box (mirrors DashedOverlayRenderer.PooledPill after PrepareLandingCard).</summary>
    internal sealed class CardBox
    {
        public bool Ok;
        public bool Clipped;
        public float W, H, TextW, TextH;
        public int EffFont;
        public bool Compact;
        public bool Quiet;
        public LandingThreatSeverity Severity;
        public float PadX, PadY, LineSpacing, Outline, BorderWidth;
        public Color Border, Fill;
        public List<PvLine> Lines;
    }

    internal enum PreviewProfile
    {
        /// <summary>b34b1eb (v1.4.0) constants, copied verbatim from the baseline renderer.</summary>
        Baseline,
        /// <summary>Working-tree renderer: Core tokens / styler / tiering shared with DashedOverlayRenderer.</summary>
        Current
    }

    internal sealed partial class PreviewOverlay
    {
        // Baseline (b34b1eb) colours, verbatim from DashedOverlayRenderer.
        internal static readonly Color BaseCardBg = C(0.04f, 0.06f, 0.10f, 0.90f);
        internal static readonly Color BaseSafe = C(0.32f, 0.92f, 0.56f, 0.98f);
        internal static readonly Color BaseLow = C(1.00f, 0.86f, 0.30f, 0.98f);
        internal static readonly Color BaseMedium = C(1.00f, 0.56f, 0.24f, 0.98f);
        internal static readonly Color BaseHigh = C(1.00f, 0.34f, 0.32f, 0.98f);
        internal static readonly Color BaseUncertain = C(0.86f, 0.72f, 1.00f, 0.98f);
        internal const int SettingsFontSize = 18; // PredictorSettings default

        private readonly TextEngine _te;
        private readonly PreviewProfile _profile;
        private readonly float _viewW, _viewH;
        private readonly LandingCardVisualStyle _visualStyle;
        private readonly LandingCardGlassTone _glassTone;
        private readonly bool _hideDirectDamage;
        private readonly bool _compactLandingCards;
        private readonly bool _includeTouchEntryButton;
        private readonly IReadOnlyList<LayoutRect> _reservedControls;
        private readonly Bitmap _blurredBackdrop;
        private readonly List<LayoutRect> _placed = new List<LayoutRect>(32);
        private readonly List<Action<Graphics>> _lineOps = new List<Action<Graphics>>();
        private readonly List<Action<Graphics>> _pillOps = new List<Action<Graphics>>();
        public readonly List<string> Log = new List<string>();

        public PreviewOverlay(
            TextEngine te,
            PreviewProfile profile,
            float viewW,
            float viewH,
            LandingCardVisualStyle visualStyle = LandingCardVisualStyle.Default,
            Bitmap blurredBackdrop = null,
            LandingCardGlassTone glassTone = LandingCardGlassTone.White,
            bool hideDirectDamage = false,
            bool compactLandingCards = false,
            IReadOnlyList<LayoutRect> reservedControls = null,
            bool includeTouchEntryButton = false)
        {
            _te = te;
            _profile = profile;
            _viewW = viewW;
            _viewH = viewH;
            _visualStyle = PredictorSettings.NormalizeLandingCardStyle(visualStyle);
            _glassTone = PredictorSettings.NormalizeLandingCardGlassTone(glassTone);
            _hideDirectDamage = hideDirectDamage;
            _compactLandingCards = compactLandingCards;
            _reservedControls = reservedControls;
            _includeTouchEntryButton = includeTouchEntryButton;
            _blurredBackdrop = blurredBackdrop;
        }

        internal static Color C(float r, float g, float b, float a)
        {
            int Clamp(float v) => Math.Max(0, Math.Min(255, (int)Math.Round(v * 255f)));
            return Color.FromArgb(Clamp(a), Clamp(r), Clamp(g), Clamp(b));
        }

        internal static Color WithAlpha(Color c, float a) => Color.FromArgb(Math.Max(0, Math.Min(255, (int)Math.Round(a * 255f))), c.R, c.G, c.B);

        public static Color BaselineSeverityColor(LandingThreatSeverity s)
        {
            switch (s)
            {
                case LandingThreatSeverity.High: return BaseHigh;
                case LandingThreatSeverity.Medium: return BaseMedium;
                case LandingThreatSeverity.Low: return BaseLow;
                case LandingThreatSeverity.Uncertain: return BaseUncertain;
                default: return BaseSafe;
            }
        }

        public void Flush(Graphics g)
        {
            foreach (var op in _lineOps) op(g);
            foreach (var op in _pillOps) op(g);
        }

        private Point2 Find(Point2 pref, float w, float h, float gap, out bool overlap, IReadOnlyList<LayoutRect> reserved = null)
            => OverlayPlacement.FindNonOverlappingCenter(pref, w, h, gap, _viewW, _viewH, _placed, reserved, out overlap);

        private void PlaceBox(CardBox box, Point2 center)
        {
            float left = (float)Math.Round(center.X - box.W * 0.5f);
            float top = (float)Math.Round(center.Y - box.H * 0.5f);
            _placed.Add(new LayoutRect(left, top, box.W, box.H));
            _pillOps.Add(g => DrawBox(g, box, left, top));
        }

        private void DrawBox(Graphics g, CardBox box, float left, float top)
        {
            if (_visualStyle != LandingCardVisualStyle.Default)
            {
                int cw = Math.Max(1, (int)Math.Round(box.W));
                int ch = Math.Max(1, (int)Math.Round(box.H));
                bool isCompact = LandingGlassSurface.IsCompactCard(ch);
                float glassR = LandingGlassSurface.GetCornerRadius(_visualStyle, box.Quiet, cw, ch, isCompact);
                if (_blurredBackdrop != null)
                {
                    var lensSpec = LandingGlassLensMesh.GetLensSpec(_visualStyle, cw, ch);
                    var clipState = g.Save();
                    using (var clipPath = RoundRect(left, top, box.W, box.H, glassR))
                    {
                        g.SetClip(clipPath, CombineMode.Intersect);
                        if (lensSpec.HasRefraction)
                        {
                            using (var refracted = RenderRefractedBackdropPatch(_blurredBackdrop, (int)Math.Round(left), (int)Math.Round(top), cw, ch, glassR, lensSpec))
                            {
                                g.DrawImage(refracted, left, top, cw, ch);
                            }
                        }
                        else
                        {
                            g.DrawImage(_blurredBackdrop, 0f, 0f, _viewW, _viewH);
                        }
                    }
                    g.Restore(clipState);
                }
                var glass = LandingGlassSurface.RenderExactCard(cw, ch, _visualStyle, box.Severity, box.Quiet, _blurredBackdrop != null, _glassTone);
                if (glass != null)
                {
                    using (var bmp = GlassBitmapToGdi(glass))
                    {
                        g.DrawImage(bmp, left - glass.OutsetPx, top - glass.OutsetPx, glass.Width, glass.Height);
                    }
                }
            }
            else
            {
                float r = Math.Min(6f, Math.Min(box.W, box.H) * 0.5f);
                using (var path = RoundRect(left, top, box.W, box.H, r))
                {
                    using (var br = new SolidBrush(box.Fill)) g.FillPath(br, path);
                    if (box.BorderWidth > 0f)
                        using (var pen = new Pen(box.Border, box.BorderWidth)) g.DrawPath(pen, path);
                }
            }
            float tx = box.Compact ? (float)Math.Round((box.W - box.TextW) * 0.5f) : box.PadX;
            float ty = (float)Math.Round(Math.Max(box.PadY, (box.H - box.TextH) * 0.5f));
            var state = g.Save();
            g.SetClip(new RectangleF(left, top, box.W, box.H));
            bool lightSurface = OverlayTokens.IsLightGlassSurface(_visualStyle, _glassTone);
            float outlinePx = lightSurface ? (_compactLandingCards ? 0.65f : 0.85f) : box.Outline;
            Color? outlineColor = lightSurface ? C(1f, 1f, 1f, 0.84f) : (Color?)null;
            _te.Draw(g, box.Lines, box.EffFont, box.LineSpacing, left + tx, top + ty, box.TextW, box.Compact, outlinePx, outlineColor);
            g.Restore(state);
        }

        private static Bitmap RenderRefractedBackdropPatch(Bitmap src, int cardLeft, int cardTop, int cw, int ch, float radius, GlassLensSpec spec)
        {
            var dst = new Bitmap(cw, ch, PixelFormat.Format32bppArgb);
            int sw = src.Width;
            int sh = src.Height;
            var srcData = src.LockBits(new Rectangle(0, 0, sw, sh), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var dstData = dst.LockBits(new Rectangle(0, 0, cw, ch), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] srcBytes = new byte[Math.Abs(srcData.Stride) * sh];
                Marshal.Copy(srcData.Scan0, srcBytes, 0, srcBytes.Length);
                int srcStride = srcData.Stride;
                int dstStride = dstData.Stride;
                byte[] dstRow = new byte[cw * 4];
                float halfW = cw * 0.5f;
                float halfH = ch * 0.5f;

                byte SampleChannel(float sx, float sy, int chOff)
                {
                    float cx = Math.Max(0f, Math.Min(sw - 1f, sx));
                    float cy = Math.Max(0f, Math.Min(sh - 1f, sy));
                    int x0 = (int)Math.Floor(cx);
                    int y0 = (int)Math.Floor(cy);
                    int x1 = Math.Min(sw - 1, x0 + 1);
                    int y1 = Math.Min(sh - 1, y0 + 1);
                    float fx = cx - x0;
                    float fy = cy - y0;
                    float v00 = srcBytes[y0 * srcStride + x0 * 4 + chOff];
                    float v10 = srcBytes[y0 * srcStride + x1 * 4 + chOff];
                    float v01 = srcBytes[y1 * srcStride + x0 * 4 + chOff];
                    float v11 = srcBytes[y1 * srcStride + x1 * 4 + chOff];
                    float top = v00 + (v10 - v00) * fx;
                    float bot = v01 + (v11 - v01) * fx;
                    int res = (int)Math.Round(top + (bot - top) * fy);
                    return (byte)(res < 0 ? 0 : (res > 255 ? 255 : res));
                }

                for (int y = 0; y < ch; y++)
                {
                    float py = (y + 0.5f) - halfH;
                    for (int x = 0; x < cw; x++)
                    {
                        float px = (x + 0.5f) - halfW;
                        float sdf = LandingGlassLensMesh.EvaluateRoundedBoxSdfAndNormal(px, py, halfW, halfH, radius, out float nx, out float ny);
                        LandingGlassLensMesh.EvaluateRefractionOffset(sdf, nx, ny, spec, 0, out float gx, out float gy);
                        float sxG = cardLeft + x - gx;
                        float syG = cardTop + y - gy;
                        int di = x * 4;
                        if (spec.HasDispersion)
                        {
                            LandingGlassLensMesh.EvaluateRefractionOffset(sdf, nx, ny, spec, -1, out float rx, out float ry);
                            LandingGlassLensMesh.EvaluateRefractionOffset(sdf, nx, ny, spec, 1, out float bx, out float by);
                            dstRow[di] = SampleChannel(cardLeft + x - bx, cardTop + y - by, 0);     // B
                            dstRow[di + 1] = SampleChannel(sxG, syG, 1);                           // G
                            dstRow[di + 2] = SampleChannel(cardLeft + x - rx, cardTop + y - ry, 2);// R
                        }
                        else
                        {
                            dstRow[di] = SampleChannel(sxG, syG, 0);
                            dstRow[di + 1] = SampleChannel(sxG, syG, 1);
                            dstRow[di + 2] = SampleChannel(sxG, syG, 2);
                        }
                        dstRow[di + 3] = 255;
                    }
                    Marshal.Copy(dstRow, 0, IntPtr.Add(dstData.Scan0, y * dstStride), cw * 4);
                }
            }
            finally
            {
                src.UnlockBits(srcData);
                dst.UnlockBits(dstData);
            }
            return dst;
        }

        private static Bitmap GlassBitmapToGdi(GlassSurfaceBitmap glass)
        {
            var bmp = new Bitmap(glass.Width, glass.Height, PixelFormat.Format32bppArgb);
            var rect = new Rectangle(0, 0, glass.Width, glass.Height);
            var data = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int w = glass.Width;
                int h = glass.Height;
                byte[] src = glass.Rgba;
                byte[] row = new byte[w * 4];
                for (int y = 0; y < h; y++)
                {
                    int srcRow = y * w * 4;
                    for (int x = 0; x < w; x++)
                    {
                        int si = srcRow + x * 4;
                        int di = x * 4;
                        row[di] = src[si + 2];     // B
                        row[di + 1] = src[si + 1]; // G
                        row[di + 2] = src[si];     // R
                        row[di + 3] = src[si + 3]; // A
                    }
                    Marshal.Copy(row, 0, IntPtr.Add(data.Scan0, y * data.Stride), w * 4);
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return bmp;
        }

        internal static GraphicsPath RoundRect(float x, float y, float w, float h, float r)
        {
            var p = new GraphicsPath();
            if (r < 0.5f) { p.AddRectangle(new RectangleF(x, y, w, h)); return p; }
            float d = r * 2f;
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private void Dot(PointF c, float radius, Color color)
        {
            _lineOps.Add(g => { using (var br = new SolidBrush(color)) g.FillEllipse(br, c.X - radius, c.Y - radius, radius * 2f, radius * 2f); });
        }

        private void Ring(PointF c, float radius, float width, Color color)
        {
            _lineOps.Add(g => { using (var pen = new Pen(color, width)) g.DrawEllipse(pen, c.X - radius, c.Y - radius, radius * 2f, radius * 2f); });
        }

        private void Leader(PointF tile, Point2 chosen, float w, float h, Color accent, float width, float alpha)
        {
            float left = chosen.X - w * 0.5f, right = chosen.X + w * 0.5f, top = chosen.Y - h * 0.5f, bottom = chosen.Y + h * 0.5f;
            float nx = Math.Max(left, Math.Min(right, tile.X));
            float ny = Math.Max(top, Math.Min(bottom, tile.Y));
            LeaderToPoint(tile, new Point2(nx, ny), accent, width, alpha);
        }

        private void LeaderToPoint(PointF tile, Point2 endPt, Color accent, float width, float alpha)
        {
            float dx = endPt.X - tile.X, dy = endPt.Y - tile.Y;
            if (Math.Sqrt(dx * dx + dy * dy) < 2.0) return;
            var col = WithAlpha(accent, alpha);
            _lineOps.Add(g => { using (var pen = new Pen(col, width)) g.DrawLine(pen, tile.X, tile.Y, endPt.X, endPt.Y); });
        }

        // ---------------- Baseline (b34b1eb) emulation ----------------

        private static List<PvLine> BaselineLines(string text, int size, Color accent)
        {
            var lines = new List<PvLine>();
            foreach (var raw in (text ?? string.Empty).Split('\n'))
            {
                var l = new PvLine();
                l.Segs.Add(new PvSeg { Text = raw, Size = size, Bold = true, Color = accent });
                lines.Add(l);
            }
            return lines;
        }

        private CardBox BaselineCard(string text, int fontSize, Color accent, bool compact, float maxW, float maxH)
        {
            var box = new CardBox
            {
                Compact = compact,
                PadX = compact ? 8f : 10f,
                PadY = compact ? 3f : 6f,
                LineSpacing = 3f,
                Outline = 1.5f,
                BorderWidth = 1.5f,
                Border = WithAlpha(accent, 0.75f),
                Fill = BaseCardBg
            };
            var fit = LandingCardSizer.Fit(text, fontSize, compact, box.PadX, box.PadY, maxW, maxH,
                (string cand, int eff, bool single, out float w, out float h) =>
                {
                    _te.Measure(BaselineLines(cand, eff, accent), eff, 3f, out w, out h);
                    return true;
                });
            box.Ok = fit.MeasureOk;
            box.Clipped = fit.Clipped;
            box.W = fit.Width;
            box.H = fit.Height;
            box.TextW = fit.TextWidth;
            box.TextH = fit.TextHeight;
            box.EffFont = fit.EffectiveFont;
            box.Lines = BaselineLines(fit.RenderedText, fit.EffectiveFont, accent);
            return box;
        }

        public void RenderBaseline(Scenario sc)
        {
            float maxCardW = Math.Min(440f, _viewW - 12f);
            float maxCardH = Math.Min(320f, _viewH - 12f);
            var visible = new List<(LandingTileThreatSummary S, PointF Pt, Color Accent, int Tag)>();
            foreach (var s in sc.Summaries)
            {
                var pt = sc.TileScreen[s.CandidateLandId];
                var accent = BaselineSeverityColor(s.Severity);
                Dot(pt, s.IsSafe ? 5f : 6f, accent);
                visible.Add((s, pt, accent, visible.Count + 1));
            }
            int cardFont = Math.Max(11, Math.Min(16, SettingsFontSize - 2));
            int lineMark = _lineOps.Count, pillMark = _pillOps.Count, placedMark = _placed.Count;
            bool fallback = false;
            foreach (var item in visible)
            {
                string text = !string.IsNullOrEmpty(item.S.FullCardText) ? item.S.FullCardText : "安全";
                var card = BaselineCard(text, cardFont, item.Accent, item.S.IsSafe && !item.S.IsConditionalOnCurrentStatus, maxCardW, maxCardH);
                if (!card.Ok) continue;
                float side = 20f + card.W * 0.5f;
                float prefX = (item.Pt.X + side + card.W * 0.5f <= _viewW - 6f) ? item.Pt.X + side : item.Pt.X - side;
                var chosen = Find(new Point2(prefX, item.Pt.Y - 6f), card.W, card.H, 6f, out bool overlapped);
                if (overlapped || card.Clipped) { fallback = true; break; }
                PlaceBox(card, chosen);
                Leader(item.Pt, chosen, card.W, card.H, item.Accent, 1.8f, 0.72f);
            }
            Log.Add("baseline: " + (fallback ? "dense fallback (badges + legend)" : "full cards"));
            if (!fallback) return;
            _lineOps.RemoveRange(lineMark, _lineOps.Count - lineMark);
            _pillOps.RemoveRange(pillMark, _pillOps.Count - pillMark);
            _placed.RemoveRange(placedMark, _placed.Count - placedMark);
            BaselineDense(visible, cardFont);
        }

        private void BaselineDense(List<(LandingTileThreatSummary S, PointF Pt, Color Accent, int Tag)> visible, int cardFont)
        {
            var entries = new List<DenseLegendEntry>();
            var badgeTexts = new List<string>();
            foreach (var v in visible)
            {
                entries.Add(new DenseLegendEntry(v.Tag, v.S));
                badgeTexts.Add(LandingBadgeFormatter.FormatCompactTileBadge(v.Tag, v.S));
            }
            int worst = DenseLegendPlanner.FindWorstEntryIndex(entries);
            Color legendAccent = worst >= 0 ? visible[worst].Accent : BaseSafe;
            float legendMaxW = BaselineLegendMaxWidth(_viewW);
            float legendMaxH = Math.Max(0f, (float)Math.Floor(_viewH) - 12f);
            var plan = DenseLegendPlanner.Plan(entries, badgeTexts, cardFont, legendMaxW, legendMaxH,
                (string text, int font, float mw, float mh, out float width) =>
                {
                    var probe = BaselineCard(text, font, legendAccent, false, mw, mh);
                    width = probe.W;
                    return probe.Ok && !probe.Clipped;
                });
            PlaceLegend(plan, (t, f, mw, mh) => BaselineCard(t, f, legendAccent, false, mw, mh), out _, out _);

            int badgeFont = Math.Max(10, Math.Min(13, cardFont - 1));
            float maxBadgeW = Math.Min(160f, _viewW - 12f);
            float maxBadgeH = Math.Min(36f, _viewH - 12f);
            for (int i = 0; i < visible.Count; i++)
            {
                var item = visible[i];
                if (TryBaselineBadge(item, badgeTexts[i], badgeFont, maxBadgeW, maxBadgeH)) continue;
                foreach (var fb in LandingBadgeFormatter.BuildCompactBadgeFallbacks(item.Tag, item.S))
                {
                    if (fb == badgeTexts[i]) continue;
                    if (TryBaselineBadge(item, fb, Math.Max(9, badgeFont - 1), maxBadgeW, maxBadgeH)) break;
                }
            }
        }

        private bool TryBaselineBadge((LandingTileThreatSummary S, PointF Pt, Color Accent, int Tag) item, string text, int font, float maxW, float maxH)
        {
            var badge = BaselineCard(text, font, item.Accent, true, maxW, maxH);
            if (!badge.Ok || badge.Clipped) return false;
            float side = 14f + badge.W * 0.5f;
            float prefX = (item.Pt.X - side - badge.W * 0.5f >= 6f) ? item.Pt.X - side : item.Pt.X + side;
            var chosen = Find(new Point2(prefX, item.Pt.Y - 4f), badge.W, badge.H, 4f, out bool overlap);
            if (overlap) return false;
            PlaceBox(badge, chosen);
            Leader(item.Pt, chosen, badge.W, badge.H, item.Accent, 1.8f, 0.72f);
            return true;
        }

        /// <summary>b34b1eb DashedOverlayRenderer.ComputeDenseLegendMaxWidth.</summary>
        internal static float BaselineLegendMaxWidth(float viewW)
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

        /// <summary>Legend docking shared by both profiles (renderer RenderCompactLandingBadgesAndLegend step 1; page 0 shown).</summary>
        private void PlaceLegend(
            DenseLegendPlan plan,
            Func<string, int, float, float, CardBox> makeCard,
            out HashSet<int> visibleTags,
            out bool legendBannerPlaced,
            IReadOnlyList<LayoutRect> reserved = null)
        {
            visibleTags = new HashSet<int>();
            legendBannerPlaced = false;
            float cursorRightX = _viewW - 8f;
            if (plan.IsSingleCard)
            {
                var card = makeCard(plan.SingleText, plan.SingleFont, plan.SingleMaxW, plan.SingleMaxH);
                if (!card.Ok || card.Clipped) return;
                float dockX = Math.Max(6f + card.W * 0.5f, cursorRightX - card.W * 0.5f);
                float dockY = Math.Min(_viewH - 8f - card.H * 0.5f, Math.Max(6f + card.H * 0.5f, 48f + card.H * 0.5f));
                var pos = Find(new Point2(dockX, dockY), card.W, card.H, 6f, out bool ov, reserved);
                if (!ov)
                {
                    PlaceBox(card, pos);
                    foreach (int t in plan.SingleCardTags) visibleTags.Add(t);
                    legendBannerPlaced = !string.IsNullOrEmpty(plan.SharedBanner);
                }
                Log.Add("legend: single card " + card.W + "x" + card.H);
                return;
            }
            Log.Add("legend: " + plan.Pages.Count + " page(s), showing page 1");
            if (plan.Pages.Count == 0) return;
            var pageCols = plan.Pages[0];
            var pageTagCols = plan.PageColumnTags.Count > 0 ? plan.PageColumnTags[0] : null;
            for (int si = 0; si < pageCols.Count; si++)
            {
                var card = makeCard(pageCols[si], plan.ColFont, plan.ColMaxW, plan.LegendMaxH);
                if (!card.Ok || card.Clipped) continue;
                float colX = Math.Max(6f + card.W * 0.5f, cursorRightX - card.W * 0.5f);
                float colY = Math.Min(_viewH - 8f - card.H * 0.5f, Math.Max(6f + card.H * 0.5f, 20f + card.H * 0.5f));
                var pos = Find(new Point2(colX, colY), card.W, card.H, 6f, out bool ov, reserved);
                if (ov) continue;
                PlaceBox(card, pos);
                if (pageTagCols != null && si < pageTagCols.Count && pageTagCols[si] != null)
                {
                    foreach (int t in pageTagCols[si]) visibleTags.Add(t);
                }
                if (si == 0 && !string.IsNullOrEmpty(plan.SharedBanner)) legendBannerPlaced = true;
                cursorRightX = pos.X - card.W * 0.5f - 6f;
            }
        }
    }
}
