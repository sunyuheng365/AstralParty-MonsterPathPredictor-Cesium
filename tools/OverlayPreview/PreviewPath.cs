using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.OverlayPreview
{
    /// <summary>
    /// Monster-path label hierarchy (DashedOverlayRenderer.PreparePill style: dark pill, coloured bold text, 1px border).
    /// Before: header F-2, fork % F, reason F-3. After: OverlayTokens.Path*Font (header F, fork % F-2, reason F-4).
    /// Strings use Core formatters (ProbabilityFormat.Percent, step badges); the reason text is the generic fork tag.
    /// </summary>
    internal static class PreviewPath
    {
        private static readonly Color BadgeBg = PreviewOverlay.C(0.05f, 0.07f, 0.10f, 0.84f);
        private static readonly Color Ring = PreviewOverlay.C(1.00f, 0.88f, 0.25f, 0.95f);
        private static readonly Color Det = Color.FromArgb(0xF5, 0x3D, 0xE6, 0xFF);
        private static readonly Color Major = Color.FromArgb(0xF5, 0xFF, 0xD1, 0x38);
        private static readonly Color Minor = Color.FromArgb(0xE0, 0xFF, 0x7A, 0x47);
        private const int F = 18;

        public static Bitmap Render(TextEngine te, bool after)
        {
            var bmp = new Bitmap(560, 330, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var bg = new LinearGradientBrush(new Rectangle(0, 0, 560, 330), Color.FromArgb(255, 58, 74, 66), Color.FromArgb(255, 44, 56, 72), 70f))
                    g.FillRectangle(bg, 0, 0, 560, 330);
                var start = new PointF(80, 200);
                var fork = new PointF(250, 200);
                var upEnd = new PointF(470, 110);
                var downEnd = new PointF(470, 280);
                using (var pen = new Pen(Det, 4.5f) { DashPattern = new[] { 2.4f, 1.6f } }) g.DrawLine(pen, start, fork);
                using (var pen = new Pen(Major, 4.0f) { DashPattern = new[] { 2.4f, 1.6f } }) g.DrawLine(pen, fork, upEnd);
                using (var pen = new Pen(Minor, 3.4f) { DashPattern = new[] { 2.4f, 1.6f } }) g.DrawLine(pen, fork, downEnd);
                using (var br = new SolidBrush(Ring)) g.FillEllipse(br, start.X - 8.5f, start.Y - 8.5f, 17, 17);
                using (var br = new SolidBrush(Major)) g.FillEllipse(br, fork.X - 5.5f, fork.Y - 5.5f, 11, 11);

                int headerFont = after ? OverlayTokens.PathHeaderFont(F) : Math.Max(13, F - 2);
                int forkFont = after ? OverlayTokens.PathForkPercentFont(F) : F;
                int reasonFont = after ? OverlayTokens.PathReasonFont(F) : Math.Max(12, F - 3);
                int stepFont = OverlayTokens.PathStepFont(F);
                int endFont = OverlayTokens.PathEncounterFont(F);
                Pill(te, g, new PointF(start.X, start.Y - 70), "守卫A", headerFont, Ring, false);
                Pill(te, g, new PointF(fork.X, fork.Y - F - 14), "分叉·随机", reasonFont, Major, false);
                Pill(te, g, Lerp(fork, upEnd, 0.56f), ProbabilityFormat.Percent(0.56), forkFont, Major, false);
                Pill(te, g, Lerp(fork, downEnd, 0.56f), ProbabilityFormat.Percent(0.44), forkFont, Minor, false);
                for (int i = 1; i <= 2; i++) Pill(te, g, Lerp(start, fork, i / 3f), i.ToString(), stepFont, Det, true);
                Pill(te, g, upEnd, "5格", endFont, Major, false);
                Pill(te, g, downEnd, "5格", endFont, Minor, false);
            }
            return bmp;
        }

        private static PointF Lerp(PointF a, PointF b, float t) => new PointF(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

        private static void Pill(TextEngine te, Graphics g, PointF c, string text, int size, Color color, bool compact)
        {
            var line = new PvLine();
            line.Segs.Add(new PvSeg { Text = text, Size = size, Bold = true, Color = color });
            te.Measure(new[] { line }, size, 0f, out float tw, out float th);
            float padX = compact ? 5f : 7f, padY = compact ? 1.5f : 3f;
            float w = (float)Math.Ceiling(Math.Max(compact ? 18f : 18f, tw + padX * 2f));
            float h = (float)Math.Ceiling(Math.Max(compact ? 18f : 16f, th + padY * 2f));
            float x = (float)Math.Round(c.X - w / 2f), y = (float)Math.Round(c.Y - h / 2f);
            using (var path = PreviewOverlay.RoundRect(x, y, w, h, Math.Min(6f, h / 2f)))
            {
                using (var br = new SolidBrush(BadgeBg)) g.FillPath(br, path);
                using (var pen = new Pen(PreviewOverlay.WithAlpha(color, 0.38f), 1f)) g.DrawPath(pen, path);
            }
            te.Draw(g, new[] { line }, size, 0f, x + (w - tw) / 2f, y + (h - th) / 2f, tw, true, 1.5f);
        }
    }
}
