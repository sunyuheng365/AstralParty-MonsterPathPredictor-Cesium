using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.OverlayPreview
{
    /// <summary>
    /// F10 monster-list rich rows (MonsterPickerPopup.BuildMonsterRow, rowH ≥ 38 &amp; rowW ≥ 240 branch) drawn with the
    /// shared Core geometry (PopupPagination.ComputeMonsterRichRowGeometry / AdjustMonsterRichRowLine2ForMeasuredText).
    /// Before: "格 #n · CD r/c" in one grey field. After: same text, CD part coloured green (ready) / gold (cooling).
    /// </summary>
    internal static class PreviewF10
    {
        private static readonly Color Surface0 = PreviewOverlay.C(0.055f, 0.075f, 0.105f, 0.94f);
        private static readonly Color Surface2 = PreviewOverlay.C(0.11f, 0.14f, 0.19f, 0.92f);
        private static readonly Color Hairline = PreviewOverlay.C(1f, 1f, 1f, 0.07f);
        private static readonly Color Accent = PreviewOverlay.C(0.36f, 0.84f, 0.96f, 1f);
        private static readonly Color Gold = PreviewOverlay.C(1f, 0.79f, 0.30f, 1f);
        private static readonly Color Green = PreviewOverlay.C(0.29f, 0.87f, 0.61f, 1f);
        private static readonly Color Danger = PreviewOverlay.C(1f, 0.48f, 0.42f, 1f);
        private static readonly Color TextPrimary = PreviewOverlay.C(0.91f, 0.93f, 0.96f, 1f);
        private static readonly Color TextSecondary = PreviewOverlay.C(0.60f, 0.65f, 0.72f, 1f);
        private static readonly Color TextActed = PreviewOverlay.C(0.75f, 0.79f, 0.85f, 1f);

        private sealed class Row
        {
            public int Rank; public string Name; public int Land; public int CdRem; public int CdCap; public int Hp; public int MaxHp;
            public string Chip; public Color ChipColor; public bool Selected; public bool Acted;
        }

        public static Bitmap Render(TextEngine te, bool after)
        {
            var rows = new List<Row>
            {
                new Row { Rank = 1, Name = "铜盏仙鹤", Land = 4, CdRem = 0, CdCap = 3, Hp = 100, MaxHp = 100, Chip = "非主动", ChipColor = Accent },
                new Row { Rank = 2, Name = "海盗王嘎呜", Land = 20, CdRem = 2, CdCap = 4, Hp = 63, MaxHp = 100, Chip = "非主动", ChipColor = Accent },
                new Row { Rank = 3, Name = "深渊熔岩巨像·守卫长", Land = 9, CdCap = 0, Hp = 7, MaxHp = 10, Chip = "行动中", ChipColor = Green },
                new Row { Rank = 4, Name = "守卫A", Land = 1, CdCap = 0, Hp = 10, MaxHp = 10, Chip = "已行动", ChipColor = TextActed, Acted = true, Selected = true }
            };
            const float rowW = 340f, rowH = 44f, gap = 6f, pad = 10f;
            int w = (int)(rowW + pad * 2), h = (int)(pad * 2 + rows.Count * (rowH + gap));
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Surface0);
                float y = pad;
                foreach (var r in rows)
                {
                    DrawRow(te, g, r, pad, y, rowW, rowH, after);
                    y += rowH + gap;
                }
            }
            return bmp;
        }

        private static PvLine One(string text, int size, bool bold, Color c)
        {
            var l = new PvLine();
            l.Segs.Add(new PvSeg { Text = text, Size = size, Bold = bold, Color = c });
            return l;
        }

        private static void DrawRow(TextEngine te, Graphics g, Row r, float x, float y, float rowW, float rowH, bool after)
        {
            using (var path = PreviewOverlay.RoundRect(x, y, rowW, rowH, 6f))
            {
                using (var br = new SolidBrush(r.Selected ? PreviewOverlay.WithAlpha(Gold, 0.14f) : Surface2)) g.FillPath(br, path);
                using (var pen = new Pen(r.Selected ? PreviewOverlay.WithAlpha(Gold, 0.75f) : Hairline, 1f)) g.DrawPath(pen, path);
            }
            PopupPagination.ComputeMonsterRichRowGeometry(rowW, rowH, true, r.MaxHp > 0, true,
                out float badgeX, out float badgeY, out float badgeD, out float textX, out float chipX, out float chipW, out float nameW,
                out _, out _, out _, out _, out _);
            using (var br = new SolidBrush(r.Selected ? PreviewOverlay.WithAlpha(Gold, 0.14f) : Color.FromArgb(18, 255, 255, 255)))
                g.FillEllipse(br, x + badgeX, y + badgeY, badgeD, badgeD);
            te.Draw(g, new[] { One(r.Rank.ToString(), 12, true, r.Selected ? Gold : TextPrimary) }, 12, 0, x + badgeX, y + badgeY + (badgeD - 19f) / 2f, badgeD, true, 0f);
            using (var path = PreviewOverlay.RoundRect(x + chipX, y + 5f, chipW, 18f, 4f))
            using (var br = new SolidBrush(PreviewOverlay.WithAlpha(r.ChipColor, 0.16f))) g.FillPath(br, path);
            te.Draw(g, new[] { One(r.Chip, 11, true, r.ChipColor) }, 11, 0, x + chipX, y + 5f, chipW, true, 0f);
            te.Draw(g, new[] { One(r.Name, 14, r.Selected, r.Acted && !r.Selected ? TextActed : TextPrimary) }, 14, 0, x + textX, y + 3f, nameW, false, 0f);

            bool hasCd = r.CdCap > 0;
            string prefix = "格 #" + r.Land + (hasCd ? " · " : string.Empty);
            string cd = hasCd ? ("CD " + r.CdRem + "/" + r.CdCap) : string.Empty;
            string hpText = "HP " + r.Hp + "/" + r.MaxHp;
            float tileWm = te.MeasureSeg(new PvSeg { Text = prefix + cd, Size = 11 });
            float hpWm = te.MeasureSeg(new PvSeg { Text = hpText, Size = 11 });
            PopupPagination.AdjustMonsterRichRowLine2ForMeasuredText(rowW, textX, true, true, tileWm, hpWm,
                out float tileW, out float hpX, out float hpW, out float barX, out float barW, out bool showBar);
            float line2Y = y + rowH - 19f;
            var line = new PvLine();
            if (!after || !hasCd)
            {
                line.Segs.Add(new PvSeg { Text = prefix + cd, Size = 11, Color = TextSecondary });
            }
            else
            {
                line.Segs.Add(new PvSeg { Text = prefix, Size = 11, Color = TextSecondary });
                line.Segs.Add(new PvSeg { Text = cd, Size = 11, Bold = false, Color = r.CdRem > 0 ? Gold : Green });
            }
            te.Draw(g, new[] { line }, 11, 0, x + textX - TextEngine.Gutter, line2Y, tileW, false, 0f);
            float hpTextW = te.MeasureSeg(new PvSeg { Text = hpText, Size = 11 });
            te.Draw(g, new[] { One(hpText, 11, false, TextSecondary) }, 11, 0, x + hpX + hpW - hpTextW - TextEngine.Gutter * 2f, line2Y, hpW, false, 0f);
            if (showBar)
            {
                float ratio = Math.Max(0f, Math.Min(1f, (float)r.Hp / r.MaxHp));
                using (var br = new SolidBrush(Color.FromArgb(20, 255, 255, 255))) g.FillRectangle(br, x + barX, y + rowH - 12f, barW, 4f);
                using (var br = new SolidBrush(ratio > 0.5f ? Green : (ratio > 0.25f ? Gold : Danger))) g.FillRectangle(br, x + barX, y + rowH - 12f, Math.Max(2f, barW * ratio), 4f);
            }
        }
    }
}
