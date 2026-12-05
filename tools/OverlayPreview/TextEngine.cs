using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace MonsterPathPredictor.OverlayPreview
{
    internal sealed class PvSeg
    {
        public string Text;
        public int Size;
        public bool Bold;
        public Color Color;
    }

    internal sealed class PvLine
    {
        public readonly List<PvSeg> Segs = new List<PvSeg>(2);
    }

    /// <summary>
    /// Approximates FairyGUI TextField metrics with System.Drawing (Microsoft YaHei):
    /// width = widest line + 2×2 gutter, height = Σ line heights (1.25×size) + lineSpacing×(n-1) + 2×2 gutter.
    /// </summary>
    internal sealed class TextEngine : IDisposable
    {
        public const float Gutter = 2f;
        public const float LineHeightFactor = 1.25f;
        private readonly Bitmap _probeBmp = new Bitmap(4, 4);
        private readonly Graphics _probe;
        private readonly FontFamily _family;
        private readonly Dictionary<(int, bool), Font> _fonts = new Dictionary<(int, bool), Font>();
        private readonly StringFormat _fmt;

        public TextEngine()
        {
            _probe = Graphics.FromImage(_probeBmp);
            _probe.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            _family = new FontFamily("Microsoft YaHei");
            _fmt = (StringFormat)StringFormat.GenericTypographic.Clone();
            _fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
        }

        public Font GetFont(int size, bool bold)
        {
            if (!_fonts.TryGetValue((size, bold), out var f))
            {
                f = new Font(_family, Math.Max(1, size), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
                _fonts[(size, bold)] = f;
            }
            return f;
        }

        public float MeasureSeg(PvSeg s)
        {
            if (string.IsNullOrEmpty(s.Text)) return 0f;
            return _probe.MeasureString(s.Text, GetFont(s.Size, s.Bold), 100000, _fmt).Width;
        }

        public static float LineHeight(PvLine line, int baseSize)
        {
            int maxSize = baseSize;
            for (int i = 0; i < line.Segs.Count; i++) maxSize = Math.Max(maxSize, line.Segs[i].Size);
            return (float)Math.Round(maxSize * LineHeightFactor);
        }

        public void Measure(IReadOnlyList<PvLine> lines, int baseSize, float lineSpacing, out float w, out float h)
        {
            float maxW = 0f, sumH = 0f;
            for (int i = 0; i < lines.Count; i++)
            {
                float lw = 0f;
                for (int s = 0; s < lines[i].Segs.Count; s++) lw += MeasureSeg(lines[i].Segs[s]);
                maxW = Math.Max(maxW, lw);
                sumH += LineHeight(lines[i], baseSize);
            }
            if (lines.Count > 1) sumH += lineSpacing * (lines.Count - 1);
            w = (float)Math.Ceiling(maxW + Gutter * 2f);
            h = (float)Math.Ceiling(sumH + Gutter * 2f);
        }

        public void Draw(Graphics g, IReadOnlyList<PvLine> lines, int baseSize, float lineSpacing, float x, float y, float boxW, bool center, float outlinePx, Color? outlineColor = null)
        {
            float cy = y + Gutter;
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                float lh = LineHeight(line, baseSize);
                float lw = 0f;
                for (int s = 0; s < line.Segs.Count; s++) lw += MeasureSeg(line.Segs[s]);
                float cx = center ? x + (boxW - lw) * 0.5f : x + Gutter;
                for (int s = 0; s < line.Segs.Count; s++)
                {
                    var seg = line.Segs[s];
                    float sw = MeasureSeg(seg);
                    float baselineOffset = (lh - seg.Size * LineHeightFactor) * 0.75f; // bottom-align mixed sizes
                    DrawOutlinedString(g, seg, cx, cy + baselineOffset, outlinePx, outlineColor);
                    cx += sw;
                }
                cy += lh + lineSpacing;
            }
        }

        private void DrawOutlinedString(Graphics g, PvSeg seg, float x, float y, float outlinePx, Color? outlineColor)
        {
            if (string.IsNullOrEmpty(seg.Text)) return;
            using (var path = new GraphicsPath())
            {
                path.AddString(seg.Text, _family, (int)(seg.Bold ? FontStyle.Bold : FontStyle.Regular), seg.Size,
                    new PointF(x, y + seg.Size * 0.06f), _fmt);
                if (outlinePx > 0f)
                {
                    var oc = outlineColor ?? Color.FromArgb(242, 0, 0, 0);
                    int a = Math.Max(0, Math.Min(255, (int)(oc.A * seg.Color.A / 255f)));
                    using (var pen = new Pen(Color.FromArgb(a, oc.R, oc.G, oc.B), outlinePx * 2f) { LineJoin = LineJoin.Round })
                        g.DrawPath(pen, path);
                }
                using (var br = new SolidBrush(seg.Color)) g.FillPath(br, path);
            }
        }

        public void Dispose()
        {
            foreach (var f in _fonts.Values) f.Dispose();
            _fmt.Dispose();
            _probe.Dispose();
            _probeBmp.Dispose();
            _family.Dispose();
        }
    }
}
