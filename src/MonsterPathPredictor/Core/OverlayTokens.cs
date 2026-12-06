using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MonsterPathPredictor.Core
{
    /// <summary>Straight (non-premultiplied) RGBA colour in 0..1 floats, engine-neutral.</summary>
    public readonly struct OverlayRgba
    {
        public readonly float R, G, B, A;

        public OverlayRgba(float r, float g, float b, float a)
        {
            R = r; G = g; B = b; A = a;
        }

        public OverlayRgba WithAlpha(float a) => new OverlayRgba(R, G, B, a);

        public string ToHexRgb()
        {
            int C(float v) => Math.Max(0, Math.Min(255, (int)Math.Round(v * 255f)));
            return "#" + C(R).ToString("X2", CultureInfo.InvariantCulture) + C(G).ToString("X2", CultureInfo.InvariantCulture) +
                   C(B).ToString("X2", CultureInfo.InvariantCulture);
        }
    }

    public enum OverlayDensityTier
    {
        Wide = 0,
        Medium = 1,
        Narrow = 2
    }

    /// <summary>
    /// Single source of truth for the landing-overlay visual language (sizes, spacing, colours, severity
    /// words/glyphs and density thresholds). Shared by <c>DashedOverlayRenderer</c> and tools/OverlayPreview.
    /// Purely presentational: never feeds back into probability, survival, teleport, cooldown or protocol logic.
    /// </summary>
    public static class OverlayTokens
    {
        // Severity hues are unchanged from v1.4.0 so players keep their colour memory; text + glyph are added.
        public static readonly OverlayRgba Safe = new OverlayRgba(0.32f, 0.92f, 0.56f, 0.98f);
        public static readonly OverlayRgba Low = new OverlayRgba(1.00f, 0.86f, 0.30f, 0.98f);
        public static readonly OverlayRgba Medium = new OverlayRgba(1.00f, 0.56f, 0.24f, 0.98f);
        public static readonly OverlayRgba High = new OverlayRgba(1.00f, 0.34f, 0.32f, 0.98f);
        public static readonly OverlayRgba Uncertain = new OverlayRgba(0.86f, 0.72f, 1.00f, 0.98f);

        public static readonly OverlayRgba TextBright = new OverlayRgba(0.97f, 0.98f, 1.00f, 1.00f);
        public static readonly OverlayRgba TextBody = new OverlayRgba(0.86f, 0.89f, 0.94f, 0.98f);
        public static readonly OverlayRgba TextSummary = new OverlayRgba(0.80f, 0.87f, 0.96f, 0.98f);
        public static readonly OverlayRgba TextMeta = new OverlayRgba(0.62f, 0.68f, 0.77f, 0.96f);

        // High-contrast dark-ink palette for White-base glass cards (>= 4.5:1 WCAG AA even over pure black backdrop, Astra R10 M4).
        public static readonly OverlayRgba LightSafe = new OverlayRgba(0.04f, 0.27f, 0.14f, 1.00f);
        public static readonly OverlayRgba LightLow = new OverlayRgba(0.32f, 0.21f, 0.00f, 1.00f);
        public static readonly OverlayRgba LightMedium = new OverlayRgba(0.42f, 0.13f, 0.00f, 1.00f);
        public static readonly OverlayRgba LightHigh = new OverlayRgba(0.46f, 0.05f, 0.08f, 1.00f);
        public static readonly OverlayRgba LightUncertain = new OverlayRgba(0.26f, 0.08f, 0.44f, 1.00f);

        public static readonly OverlayRgba LightTextBright = new OverlayRgba(0.05f, 0.09f, 0.13f, 1.00f);
        public static readonly OverlayRgba LightTextBody = new OverlayRgba(0.10f, 0.15f, 0.20f, 1.00f);
        public static readonly OverlayRgba LightTextSummary = new OverlayRgba(0.07f, 0.19f, 0.31f, 1.00f);
        public static readonly OverlayRgba LightTextMeta = new OverlayRgba(0.16f, 0.21f, 0.26f, 0.98f);

        public static readonly OverlayRgba CardBg = new OverlayRgba(0.04f, 0.06f, 0.10f, 0.90f);
        public static readonly OverlayRgba QuietBg = new OverlayRgba(0.04f, 0.06f, 0.10f, 0.62f);
        public static readonly OverlayRgba MarkerCore = new OverlayRgba(0.04f, 0.06f, 0.10f, 0.92f);

        public const float CardPadX = 10f;
        public const float CardPadY = 7f;
        public const float CompactCardPadX = 6f;
        public const float CompactCardPadY = 4f;
        public const float QuietPadX = 7f;
        public const float QuietPadY = 2f;
        public const float CompactQuietPadX = 4f;
        public const float CompactQuietPadY = 1f;
        public const int CardLineSpacing = 4;
        public const int CompactCardLineSpacing = 1;
        public const float CardOutline = 1.5f;
        public const float CompactCardOutline = 1.0f;
        public const float CardBorderWidth = 1.5f;
        public const float CardBorderAlpha = 0.75f;
        public const float QuietBorderWidth = 1f;
        public const float QuietBorderAlpha = 0.35f;
        public const int TitleSizeDelta = 1;
        public const int MetaSizeDelta = -1;
        public const float CardGap = 6f;
        public const float CompactCardGap = 4f;
        public const float StackGap = 4f;
        public const float CompactStackGap = 2f;
        public const float SideGap = 20f;
        public const float CompactSideGap = 14f;
        public const float BadgeGap = 4f;
        public const float RiskLeaderWidth = 1.6f;
        public const float RiskLeaderAlpha = 0.70f;
        public const float QuietLeaderWidth = 1.2f;
        public const float QuietLeaderAlpha = 0.40f;

        public static bool IsLightGlassSurface(LandingCardVisualStyle style, LandingCardGlassTone tone)
        {
            return PredictorSettings.NormalizeLandingCardStyle(style) != LandingCardVisualStyle.Default &&
                   PredictorSettings.NormalizeLandingCardGlassTone(tone) == LandingCardGlassTone.White;
        }

        public static OverlayRgba SeverityColor(LandingThreatSeverity s)
        {
            return SeverityColor(s, lightSurface: false);
        }

        public static OverlayRgba SeverityColor(LandingThreatSeverity s, bool lightSurface)
        {
            if (lightSurface)
            {
                switch (s)
                {
                    case LandingThreatSeverity.High: return LightHigh;
                    case LandingThreatSeverity.Medium: return LightMedium;
                    case LandingThreatSeverity.Low: return LightLow;
                    case LandingThreatSeverity.Uncertain: return LightUncertain;
                    default: return LightSafe;
                }
            }
            switch (s)
            {
                case LandingThreatSeverity.High: return High;
                case LandingThreatSeverity.Medium: return Medium;
                case LandingThreatSeverity.Low: return Low;
                case LandingThreatSeverity.Uncertain: return Uncertain;
                default: return Safe;
            }
        }

        /// <summary>Severity word (text channel of the colour + text + shape triple coding).</summary>
        public static string SeverityLabel(LandingThreatSeverity s)
        {
            switch (s)
            {
                case LandingThreatSeverity.High: return "高危";
                case LandingThreatSeverity.Medium: return "中危";
                case LandingThreatSeverity.Low: return "低危";
                case LandingThreatSeverity.Uncertain: return "待定";
                default: return "安全";
            }
        }

        /// <summary>Severity glyph (shape channel). All five are GB2312 geometric shapes, like the existing ●/○ UI glyphs.</summary>
        public static string SeverityGlyph(LandingThreatSeverity s)
        {
            switch (s)
            {
                case LandingThreatSeverity.High: return "▲";
                case LandingThreatSeverity.Medium: return "◆";
                case LandingThreatSeverity.Low: return "●";
                case LandingThreatSeverity.Uncertain: return "◇";
                default: return "○";
            }
        }

        public static OverlayDensityTier ResolveTier(float viewW, float viewH)
        {
            if (viewW >= 1100f && viewH >= 600f) return OverlayDensityTier.Wide;
            if (viewW >= 720f && viewH >= 400f) return OverlayDensityTier.Medium;
            return OverlayDensityTier.Narrow;
        }

        /// <summary>Body font of expanded risk cards: F-4 on wide screens, one step smaller per tier, clamped 10..15.</summary>
        public static int CardBodyFont(int settingsFontSize, OverlayDensityTier tier)
        {
            return Math.Max(10, Math.Min(15, settingsFontSize - 4 - (int)tier));
        }

        /// <summary>Body font with optional compact landing-card sizing (3pt smaller, clamped 9..12).</summary>
        public static int CardBodyFont(int settingsFontSize, OverlayDensityTier tier, bool compact)
        {
            int normal = CardBodyFont(settingsFontSize, tier);
            return compact ? Math.Max(9, Math.Min(12, normal - 3)) : normal;
        }

        public static int QuietSafeFont(int cardBodyFont, bool compact)
        {
            return Math.Max(compact ? 8 : 10, cardBodyFont - 1);
        }

        public static int BadgeFont(int cardBodyFont) => Math.Max(10, Math.Min(13, cardBodyFont - 1));

        public static float MaxCardWidth(float viewW, OverlayDensityTier tier)
        {
            return MaxCardWidth(viewW, tier, compact: false);
        }

        public static float MaxCardWidth(float viewW, OverlayDensityTier tier, bool compact)
        {
            float cap = compact
                ? (tier == OverlayDensityTier.Wide ? 240f : (tier == OverlayDensityTier.Medium ? 210f : 185f))
                : (tier == OverlayDensityTier.Wide ? 360f : (tier == OverlayDensityTier.Medium ? 300f : 260f));
            return Math.Min(cap, viewW - 12f);
        }

        public static float MaxCardHeight(float viewH) => MaxCardHeight(viewH, compact: false);

        public static float MaxCardHeight(float viewH, bool compact) => Math.Min(compact ? 200f : 300f, viewH - 12f);

        /// <summary>
        /// Many landing options: switch straight to the quiet compact-badge + side-legend layout instead of
        /// covering the board with expanded cards, even when the cards would technically fit.
        /// </summary>
        public static bool PreferDenseLayout(OverlayDensityTier tier, int visibleCount, int riskCount)
        {
            switch (tier)
            {
                case OverlayDensityTier.Wide: return riskCount > 4 || visibleCount > 8;
                case OverlayDensityTier.Medium: return riskCount > 3 || visibleCount > 6;
                default: return riskCount > 2 || visibleCount > 4;
            }
        }

        /// <summary>Card centre Y that levels the title row with the tile marker (tidy leader lines).</summary>
        public static float CardCenterYForTitleRow(float tileY, float cardH, float padY, int bodyFont)
        {
            float titleHalf = (bodyFont + TitleSizeDelta) * 0.625f + 2f;
            return tileY + cardH * 0.5f - (padY + titleHalf);
        }

        // ---- Monster path label hierarchy (F = settings.FontSize) ----
        // Header (which monster) > fork percentages > encounter / endpoint-with-steps > reason tags / endpoints > step numbers.

        /// <summary>Selected-monster header above the sprite: the top of the path hierarchy (v1.4.0 was F-2, smaller than fork %).</summary>
        public static int PathHeaderFont(int f) => Math.Max(14, f);

        /// <summary>Fork exit percentages (v1.4.0: F, the largest text on screen).</summary>
        public static int PathForkPercentFont(int f) => Math.Max(13, f - 2);

        /// <summary>Encounter / steal markers and the step badge on an endpoint (unchanged: F-3).</summary>
        public static int PathEncounterFont(int f) => Math.Max(12, f - 3);

        /// <summary>Fork reason tags (v1.4.0: F-3) and endpoint-only labels (unchanged: F-4).</summary>
        public static int PathReasonFont(int f) => Math.Max(12, f - 4);

        /// <summary>Per-tile step numbers (unchanged: F-5).</summary>
        public static int PathStepFont(int f) => Math.Max(11, f - 5);
    }
}
