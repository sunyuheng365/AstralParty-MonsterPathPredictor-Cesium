using System;

namespace MonsterPathPredictor.Core
{
    /// <summary>
    /// Engine-neutral procedural glass surface descriptor and RGBA32 pixel buffer (top-down row order)
    /// shared by both the in-game FairyGUI renderer and <c>tools/OverlayPreview</c>.
    /// </summary>
    public sealed class GlassSurfaceBitmap
    {
        public int Width { get; }
        public int Height { get; }
        public int PixelScale { get; }
        /// <summary>Logical UI outset pixels (per side) outside the card rect.</summary>
        public int OutsetPx { get; }
        /// <summary>Logical UI corner radius.</summary>
        public float CornerRadiusPx { get; }
        /// <summary>9-slice grid in source texture pixel coordinates (scaled by <see cref="PixelScale"/>).</summary>
        public int Scale9X { get; }
        public int Scale9Y { get; }
        public int Scale9W { get; }
        public int Scale9H { get; }
        /// <summary>Straight (non-premultiplied) RGBA32 bytes, top-down (y = 0 is top edge).</summary>
        public byte[] Rgba { get; }

        public GlassSurfaceBitmap(
            int width,
            int height,
            int outsetPx,
            float cornerRadiusPx,
            int scale9X,
            int scale9Y,
            int scale9W,
            int scale9H,
            byte[] rgba,
            int pixelScale = 1)
        {
            Width = width;
            Height = height;
            PixelScale = Math.Max(1, pixelScale);
            OutsetPx = outsetPx;
            CornerRadiusPx = cornerRadiusPx;
            Scale9X = scale9X;
            Scale9Y = scale9Y;
            Scale9W = scale9W;
            Scale9H = scale9H;
            Rgba = rgba;
        }
    }

    /// <summary>
    /// Pure-C# analytical SDF renderer for experimental iOS-inspired Frosted Glass and Liquid Glass
    /// landing probability cards. Deterministic, zero external dependencies, cross-platform (Windows &amp; Android).
    /// </summary>
    public static class LandingGlassSurface
    {
        public const int NineSliceTextureSize = 128;
        // Keeps non-compact nine-slice vertical center >= 2 px (1x) / 4 px (2x) across all styles including
        // LiquidGlassEnhanced risk cards (outset=10, margin=32 -> 2*margin - 2*outset = 44 px) (Astra R13 L2).
        public const float CompactCardHeightThreshold = 46f;

        public static bool IsCompactCard(float cardH) => cardH < CompactCardHeightThreshold;

        public static int NormalizePixelScale(float contentScaleFactor)
        {
            if (float.IsNaN(contentScaleFactor) || float.IsInfinity(contentScaleFactor)) return 1;
            return contentScaleFactor >= 1.35f ? 2 : 1;
        }

        /// <summary>
        /// Shared aspect-preserving live backdrop capture dimensions used identically by both the in-game
        /// <c>LandingGlassBackdrop</c> renderer and offline <c>OverlayPreview</c> tool.
        /// </summary>
        public static bool TryComputeCaptureDimensions(float vpW, float vpH, LandingCardVisualStyle style, out int capW, out int capH)
        {
            capW = 0;
            capH = 0;
            if (vpW < 64f || vpH < 64f || float.IsNaN(vpW) || float.IsNaN(vpH) || float.IsInfinity(vpW) || float.IsInfinity(vpH))
                return false;

            var norm = PredictorSettings.NormalizeLandingCardStyle(style);
            float maxW = norm == LandingCardVisualStyle.LiquidGlassEnhanced ? 960f
                : (norm == LandingCardVisualStyle.LiquidGlass ? 640f : 480f);
            float maxH = norm == LandingCardVisualStyle.LiquidGlassEnhanced ? 540f
                : (norm == LandingCardVisualStyle.LiquidGlass ? 360f : 270f);
            float baseScale = norm == LandingCardVisualStyle.LiquidGlassEnhanced ? 0.50f
                : (norm == LandingCardVisualStyle.LiquidGlass ? 0.34f : 0.25f);

            float maxFitScale = Math.Min(maxW / vpW, maxH / vpH);
            float scale = Math.Min(baseScale, maxFitScale);
            float minDim = Math.Min(vpW, vpH);
            if (minDim * scale < 32f)
            {
                scale = Math.Min(1f, Math.Min(32f / minDim, maxFitScale));
            }
            int cw = (int)Math.Round(vpW * scale);
            int ch = (int)Math.Round(vpH * scale);
            if (cw < 32 || ch < 32)
                return false;

            capW = cw;
            capH = ch;
            return true;
        }

        public static int GetShadowOutset(LandingCardVisualStyle style, bool isQuiet, bool isCompact = false)
        {
            switch (PredictorSettings.NormalizeLandingCardStyle(style))
            {
                case LandingCardVisualStyle.LiquidGlassEnhanced:
                    return isCompact ? 5 : (isQuiet ? 7 : 10);
                case LandingCardVisualStyle.LiquidGlass:
                    return isCompact ? 5 : (isQuiet ? 7 : 9);
                case LandingCardVisualStyle.FrostedGlass:
                    return isCompact ? 4 : (isQuiet ? 5 : 7);
                case LandingCardVisualStyle.GaussianBlur:
                    return isCompact ? 4 : (isQuiet ? 5 : 6);
                default:
                    return 0;
            }
        }

        public static float GetCornerRadius(LandingCardVisualStyle style, bool isQuiet, float cardW, float cardH, bool isCompact = false)
        {
            float maxR = Math.Max(0f, Math.Min(cardW, cardH) * 0.5f);
            float pref;
            switch (PredictorSettings.NormalizeLandingCardStyle(style))
            {
                case LandingCardVisualStyle.LiquidGlassEnhanced:
                    pref = isCompact ? 8f : (isQuiet ? 13f : 18f);
                    break;
                case LandingCardVisualStyle.LiquidGlass:
                    pref = isCompact ? 8f : (isQuiet ? 12f : 16f);
                    break;
                case LandingCardVisualStyle.FrostedGlass:
                case LandingCardVisualStyle.GaussianBlur:
                    pref = isCompact ? 7f : (isQuiet ? 10f : 12f);
                    break;
                default:
                    pref = 6f;
                    break;
            }
            return Math.Min(pref, maxR);
        }

        /// <summary>Binary-compatible forwarding overload defaulting to White glass base tone.</summary>
        public static GlassSurfaceBitmap GenerateNineSlice(
            LandingCardVisualStyle style,
            LandingThreatSeverity severity,
            bool isQuiet,
            bool hasLiveBackdrop,
            bool isCompact = false,
            int pixelScale = 1)
        {
            return GenerateNineSlice(
                style, severity, isQuiet, hasLiveBackdrop,
                LandingCardGlassTone.White, isCompact, pixelScale);
        }

        public static GlassSurfaceBitmap GenerateNineSlice(
            LandingCardVisualStyle style,
            LandingThreatSeverity severity,
            bool isQuiet,
            bool hasLiveBackdrop,
            LandingCardGlassTone tone,
            bool isCompact = false,
            int pixelScale = 1)
        {
            var normStyle = PredictorSettings.NormalizeLandingCardStyle(style);
            if (normStyle == LandingCardVisualStyle.Default)
                return null;
            var normTone = PredictorSettings.NormalizeLandingCardGlassTone(tone);

            int scale = pixelScale >= 2 ? 2 : 1;
            int outset = GetShadowOutset(normStyle, isQuiet, isCompact);
            int cardSize = NineSliceTextureSize - outset * 2;
            float radius = GetCornerRadius(normStyle, isQuiet, cardSize, cardSize, isCompact);
            int marginPad = isCompact ? 1 : 4;
            int sliceMargin = Math.Min(NineSliceTextureSize / 2 - 4, outset + (int)Math.Ceiling(radius) + marginPad);
            int sliceCenter = NineSliceTextureSize - sliceMargin * 2;
            var rgba = RenderPixelsInternal(cardSize, cardSize, outset, radius, normStyle, normTone, severity, isQuiet, hasLiveBackdrop, isCompact, scale);
            return new GlassSurfaceBitmap(
                NineSliceTextureSize * scale, NineSliceTextureSize * scale,
                outset, radius,
                sliceMargin * scale, sliceMargin * scale, sliceCenter * scale, sliceCenter * scale,
                rgba,
                scale);
        }

        /// <summary>Binary-compatible forwarding overload defaulting to White glass base tone.</summary>
        public static GlassSurfaceBitmap RenderExactCard(
            int cardWidth,
            int cardHeight,
            LandingCardVisualStyle style,
            LandingThreatSeverity severity,
            bool isQuiet,
            bool hasLiveBackdrop,
            int pixelScale = 1)
        {
            return RenderExactCard(
                cardWidth, cardHeight, style, severity, isQuiet, hasLiveBackdrop,
                LandingCardGlassTone.White, pixelScale);
        }

        public static GlassSurfaceBitmap RenderExactCard(
            int cardWidth,
            int cardHeight,
            LandingCardVisualStyle style,
            LandingThreatSeverity severity,
            bool isQuiet,
            bool hasLiveBackdrop,
            LandingCardGlassTone tone,
            int pixelScale = 1)
        {
            var normStyle = PredictorSettings.NormalizeLandingCardStyle(style);
            if (normStyle == LandingCardVisualStyle.Default || cardWidth <= 0 || cardHeight <= 0)
                return null;
            var normTone = PredictorSettings.NormalizeLandingCardGlassTone(tone);

            int scale = pixelScale >= 2 ? 2 : 1;
            bool isCompact = IsCompactCard(cardHeight);
            int outset = GetShadowOutset(normStyle, isQuiet, isCompact);
            float radius = GetCornerRadius(normStyle, isQuiet, cardWidth, cardHeight, isCompact);
            int texW = (cardWidth + outset * 2) * scale;
            int texH = (cardHeight + outset * 2) * scale;
            var rgba = RenderPixelsInternal(cardWidth, cardHeight, outset, radius, normStyle, normTone, severity, isQuiet, hasLiveBackdrop, isCompact, scale);
            return new GlassSurfaceBitmap(texW, texH, outset, radius, 0, 0, texW, texH, rgba, scale);
        }

        private static byte[] RenderPixelsInternal(
            int logicalCardW,
            int logicalCardH,
            int logicalOutset,
            float radius,
            LandingCardVisualStyle style,
            LandingCardGlassTone tone,
            LandingThreatSeverity severity,
            bool isQuiet,
            bool hasLiveBackdrop,
            bool isCompact,
            int pixelScale)
        {
            int scale = pixelScale >= 2 ? 2 : 1;
            float invScale = 1f / scale;
            float logicalTexW = logicalCardW + logicalOutset * 2;
            float logicalTexH = logicalCardH + logicalOutset * 2;
            int texW = (logicalCardW + logicalOutset * 2) * scale;
            int texH = (logicalCardH + logicalOutset * 2) * scale;
            var buf = new byte[texW * texH * 4];
            bool isWhiteTone = tone == LandingCardGlassTone.White;
            var accent = OverlayTokens.SeverityColor(severity, lightSurface: isWhiteTone);
            bool isLiquidFamily = style == LandingCardVisualStyle.LiquidGlass || style == LandingCardVisualStyle.LiquidGlassEnhanced;

            float halfW = logicalCardW * 0.5f;
            float halfH = logicalCardH * 0.5f;
            float centerX = logicalOutset + halfW;
            float centerY = logicalOutset + halfH;
            float shadowOffsetY = isLiquidFamily ? Math.Min(3.2f, logicalOutset * 0.40f) : Math.Min(2.2f, logicalOutset * 0.36f);
            float shadowSigma = isLiquidFamily ? Math.Min(3.8f, logicalOutset * 0.45f) : Math.Min(2.8f, logicalOutset * 0.44f);
            float shadowMaxA = isQuiet ? (isLiquidFamily ? 0.24f : 0.20f) : (isLiquidFamily ? 0.36f : 0.30f);
            float aaHalfWidth = 0.5f * invScale;

            for (int y = 0; y < texH; y++)
            {
                float ly = (y + 0.5f) * invScale;
                float py = ly - centerY;
                float v = Clamp01((ly - logicalOutset) / Math.Max(1f, logicalCardH));
                int rowOff = y * texW * 4;

                for (int x = 0; x < texW; x++)
                {
                    float lx = (x + 0.5f) * invScale;
                    float px = lx - centerX;
                    float u = Clamp01((lx - logicalOutset) / Math.Max(1f, logicalCardW));
                    float sdf = RoundedBoxSdf(px, py, halfW, halfH, radius);

                    // Card interior coverage (analytical 1 physical-pixel AA)
                    float cov = Clamp01((aaHalfWidth - sdf) / (aaHalfWidth * 2f));
                    float outR = 0f, outG = 0f, outB = 0f, outA = 0f;
                    // Keep drop shadow strictly outside the translucent glass surface (masked by 1 - cov)
                    // so dark shadow never muddies the bright luminous rim of White-base glass!
                    if (cov < 0.999f)
                    {
                        float sSdf = RoundedBoxSdf(px, py - shadowOffsetY, halfW, halfH, radius);
                        float dPos = Math.Max(0f, sSdf);
                        float distToBorder = Math.Min(Math.Min(lx, logicalTexW - lx), Math.Min(ly, logicalTexH - ly));
                        float borderFade = Clamp01((distToBorder - 0.5f * invScale) * 0.55f);
                        float falloff = (float)Math.Exp(-(dPos * dPos) / (2f * shadowSigma * shadowSigma)) * borderFade;
                        outA = shadowMaxA * falloff * (1f - cov);
                    }

                    float r = outR, g = outG, b = outB, a = outA;

                    if (cov > 0.001f)
                    {
                        float inR, inG, inB, inA;
                        switch (style)
                        {
                            case LandingCardVisualStyle.GaussianBlur:
                                ShadeGaussianBlurPixel(u, v, sdf, isWhiteTone, accent, isQuiet, hasLiveBackdrop, out inR, out inG, out inB, out inA);
                                break;
                            case LandingCardVisualStyle.LiquidGlass:
                                ShadeLiquidGlassPixel(u, v, sdf, isWhiteTone, accent, isQuiet, hasLiveBackdrop, out inR, out inG, out inB, out inA);
                                break;
                            case LandingCardVisualStyle.LiquidGlassEnhanced:
                                ShadeLiquidGlassEnhancedPixel(u, v, sdf, isWhiteTone, accent, isQuiet, hasLiveBackdrop, isCompact, out inR, out inG, out inB, out inA);
                                break;
                            default:
                                ShadeFrostedGlassPixel(x, y, u, v, sdf, isWhiteTone, accent, isQuiet, hasLiveBackdrop, out inR, out inG, out inB, out inA);
                                break;
                        }

                        // Composite antialiased glass over outer drop shadow (standard Porter-Duff over)
                        float fgA = inA * cov;
                        float invFg = 1f - fgA;
                        float compA = fgA + outA * invFg;
                        if (compA > 0.0001f)
                        {
                            r = (inR * fgA + outR * outA * invFg) / compA;
                            g = (inG * fgA + outG * outA * invFg) / compA;
                            b = (inB * fgA + outB * outA * invFg) / compA;
                            a = compA;
                        }
                        else
                        {
                            r = g = b = a = 0f;
                        }
                    }

                    int idx = rowOff + x * 4;
                    buf[idx] = ToByte(r);
                    buf[idx + 1] = ToByte(g);
                    buf[idx + 2] = ToByte(b);
                    buf[idx + 3] = ToByte(a);
                }
            }

            return buf;
        }

        private static void ShadeFrostedGlassPixel(
            int ix,
            int iy,
            float u,
            float v,
            float sdf,
            bool isWhiteTone,
            OverlayRgba accent,
            bool isQuiet,
            bool hasLiveBackdrop,
            out float r,
            out float g,
            out float b,
            out float a)
        {
            // HTML `frost`: strong blur blended with cool white (222,235,235) or smoky gray tint + fine micro-grain + 1.4px crisp rim.
            if (isWhiteTone)
            {
                r = Lerp(0.935f, 0.875f, v);
                g = Lerp(0.965f, 0.922f, v);
                b = Lerp(0.968f, 0.932f, v);
                float tintStrength = (isQuiet ? 0.05f : 0.075f) * (1.10f - 0.25f * v);
                r = Lerp(r, accent.R, tintStrength);
                g = Lerp(g, accent.G, tintStrength);
                b = Lerp(b, accent.B, tintStrength);
                a = isQuiet
                    ? (hasLiveBackdrop ? 0.76f : 0.88f)
                    : (hasLiveBackdrop ? 0.78f : 0.90f);
            }
            else
            {
                r = Lerp(0.245f, 0.165f, v);
                g = Lerp(0.265f, 0.180f, v);
                b = Lerp(0.295f, 0.205f, v);
                float tintStrength = (isQuiet ? 0.06f : 0.09f) * (1.10f - 0.25f * v);
                r = Lerp(r, accent.R, tintStrength);
                g = Lerp(g, accent.G, tintStrength);
                b = Lerp(b, accent.B, tintStrength);
                a = isQuiet
                    ? (hasLiveBackdrop ? 0.48f : 0.74f)
                    : (hasLiveBackdrop ? 0.62f : 0.85f);
            }

            // Fine frosted micro-grain texture (matching HTML LCG `(rand - 0.5) * 6`)
            float grain = HashSigned(ix, iy) * 0.024f;
            r = Clamp01(r + grain);
            g = Clamp01(g + grain);
            b = Clamp01(b + grain);

            // Crisp 1.4px frosted border rim (HTML: rgba(239, 253, 252, 0.48) on white; soft silver on gray)
            float rimDist = Math.Abs(sdf + 0.70f);
            if (rimDist < 1.15f)
            {
                float rimMask = 1f - rimDist / 1.15f;
                float topBias = Clamp01(1.08f - v * 0.85f);
                if (isWhiteTone)
                {
                    float rimA = rimMask * (0.48f + 0.34f * topBias);
                    r = Lerp(r, 0.99f, rimA);
                    g = Lerp(g, 1.00f, rimA);
                    b = Lerp(b, 1.00f, rimA);
                    a = Math.Max(a, Math.Min(0.95f, a + rimA * 0.40f));
                }
                else
                {
                    float rimR = Lerp(accent.R, 0.90f, 0.68f + 0.20f * topBias);
                    float rimG = Lerp(accent.G, 0.93f, 0.68f + 0.20f * topBias);
                    float rimB = Lerp(accent.B, 0.96f, 0.70f + 0.20f * topBias);
                    float rimA = rimMask * (0.28f + 0.36f * topBias);
                    r = Lerp(r, rimR, rimA);
                    g = Lerp(g, rimG, rimA);
                    b = Lerp(b, rimB, rimA);
                    a = Math.Max(a, Math.Min(0.94f, a + rimA * 0.42f));
                }
            }
        }

        private static void ShadeGaussianBlurPixel(
            float u,
            float v,
            float sdf,
            bool isWhiteTone,
            OverlayRgba accent,
            bool isQuiet,
            bool hasLiveBackdrop,
            out float r,
            out float g,
            out float b,
            out float a)
        {
            // HTML `gauss`: pure smooth Gaussian blur with NO grain noise and NO glossy rim — only a clean
            // translucent base wash (white or gray) so blurred board colors spread cleanly with legible text.
            _ = u;
            _ = v;
            if (isWhiteTone)
            {
                r = 0.960f;
                g = 0.972f;
                b = 0.980f;
                float tintStrength = isQuiet ? 0.03f : 0.05f;
                r = Lerp(r, accent.R, tintStrength);
                g = Lerp(g, accent.G, tintStrength);
                b = Lerp(b, accent.B, tintStrength);
                a = isQuiet
                    ? (hasLiveBackdrop ? 0.74f : 0.84f)
                    : (hasLiveBackdrop ? 0.76f : 0.86f);
            }
            else
            {
                r = 0.165f;
                g = 0.180f;
                b = 0.205f;
                float tintStrength = isQuiet ? 0.04f : 0.06f;
                r = Lerp(r, accent.R, tintStrength);
                g = Lerp(g, accent.G, tintStrength);
                b = Lerp(b, accent.B, tintStrength);
                a = isQuiet
                    ? (hasLiveBackdrop ? 0.36f : 0.68f)
                    : (hasLiveBackdrop ? 0.46f : 0.78f);
            }

            // Ultra-soft edge fade only (no specular/glossy border)
            float edgeDist = Math.Abs(sdf + 0.45f);
            if (edgeDist < 0.75f)
            {
                float edgeMask = (1f - edgeDist / 0.75f) * 0.14f;
                float edgeCol = isWhiteTone ? 0.92f : 0.32f;
                r = Lerp(r, edgeCol, edgeMask);
                g = Lerp(g, edgeCol, edgeMask);
                b = Lerp(b, edgeCol, edgeMask);
            }
        }

        private static void ShadeLiquidGlassPixel(
            float u,
            float v,
            float sdf,
            bool isWhiteTone,
            OverlayRgba accent,
            bool isQuiet,
            bool hasLiveBackdrop,
            out float r,
            out float g,
            out float b,
            out float a)
        {
            // HTML `liquid`: watery clear wash (white/gray) + diagonal glass sheen + luminous 3.5px specular gradient border.
            if (isWhiteTone)
            {
                r = 0.885f;
                g = 0.955f;
                b = 0.968f;
                float tintStrength = isQuiet ? 0.04f : 0.06f;
                r = Lerp(r, accent.R, tintStrength);
                g = Lerp(g, accent.G, tintStrength);
                b = Lerp(b, accent.B, tintStrength);
                a = isQuiet
                    ? (hasLiveBackdrop ? 0.74f : 0.82f)
                    : (hasLiveBackdrop ? 0.74f : 0.84f);
            }
            else
            {
                r = 0.175f;
                g = 0.200f;
                b = 0.240f;
                float tintStrength = isQuiet ? 0.06f : 0.09f;
                r = Lerp(r, accent.R, tintStrength);
                g = Lerp(g, accent.G, tintStrength);
                b = Lerp(b, accent.B, tintStrength);
                a = isQuiet
                    ? (hasLiveBackdrop ? 0.30f : 0.64f)
                    : (hasLiveBackdrop ? 0.38f : 0.76f);
            }

            // Diagonal sheen matching HTML stops: 0:0.24 -> 0.25:0.06 -> 0.52:0 -> 0.78:0.05 -> 1.0:0.15
            float diag = Clamp01((u + v) * 0.5f);
            float sheen;
            if (diag < 0.25f) sheen = Lerp(0.24f, 0.06f, diag / 0.25f);
            else if (diag < 0.52f) sheen = Lerp(0.06f, 0.00f, (diag - 0.25f) / 0.27f);
            else if (diag < 0.78f) sheen = Lerp(0.00f, 0.05f, (diag - 0.52f) / 0.26f);
            else sheen = Lerp(0.05f, 0.15f, (diag - 0.78f) / 0.22f);

            float sheenScale = isWhiteTone ? 0.72f : 0.60f;
            float sheenAdd = sheen * sheenScale;
            r = Lerp(r, 0.99f, sheenAdd);
            g = Lerp(g, 1.00f, sheenAdd);
            b = Lerp(b, 1.00f, sheenAdd);
            a = Math.Min(0.92f, a + sheenAdd * 0.45f);

            // Luminous 3.5px specular gradient border (HTML: 0:0.87 -> 0.3:0.24 -> 0.65:0.17 -> 0.95:0.90 -> 1.0:0.60)
            float rimDist = Math.Abs(sdf + 1.40f);
            if (rimDist < 2.20f)
            {
                float rimMask = 1f - rimDist / 2.20f;
                float rimProfile = rimMask * rimMask * (3f - 2f * rimMask);
                float edgeGrad;
                if (diag < 0.30f) edgeGrad = Lerp(0.87f, 0.24f, diag / 0.30f);
                else if (diag < 0.65f) edgeGrad = Lerp(0.24f, 0.17f, (diag - 0.30f) / 0.35f);
                else if (diag < 0.95f) edgeGrad = Lerp(0.17f, 0.90f, (diag - 0.65f) / 0.30f);
                else edgeGrad = Lerp(0.90f, 0.60f, (diag - 0.95f) / 0.05f);

                float rimA = Clamp01(rimProfile * (isWhiteTone ? (0.34f + 0.62f * edgeGrad) : (0.26f + 0.62f * edgeGrad)));
                r = Lerp(r, 0.97f, rimA);
                g = Lerp(g, 1.00f, rimA);
                b = Lerp(b, 1.00f, rimA);
                a = Math.Max(a, Math.Min(0.98f, a + rimA * 0.68f));
            }
        }

        // Exact 10 rainbow stops from HTML `drawPrismaticEdge`:
        // #8da9ff, #9efaff, #7297ff, #f1aaff, #ffb0a9, #ffeca5, #adf9ea, #7fc8ff, #d9acff, #fff5e3
        private static readonly float[] PrismStopPos = { 0.00f, 0.12f, 0.24f, 0.38f, 0.50f, 0.62f, 0.74f, 0.86f, 0.95f, 1.00f };
        private static readonly float[] PrismStopR = { 0.553f, 0.620f, 0.447f, 0.945f, 1.000f, 1.000f, 0.678f, 0.498f, 0.851f, 1.000f };
        private static readonly float[] PrismStopG = { 0.663f, 0.980f, 0.592f, 0.667f, 0.690f, 0.925f, 0.976f, 0.784f, 0.675f, 0.961f };
        private static readonly float[] PrismStopB = { 1.000f, 1.000f, 1.000f, 1.000f, 0.663f, 0.647f, 0.918f, 1.000f, 1.000f, 0.890f };

        private static void SamplePrismaticSpectrum(float t, out float r, out float g, out float b)
        {
            float ct = Clamp01(t);
            for (int i = 0; i + 1 < PrismStopPos.Length; i++)
            {
                if (ct <= PrismStopPos[i + 1] || i == PrismStopPos.Length - 2)
                {
                    float span = Math.Max(0.0001f, PrismStopPos[i + 1] - PrismStopPos[i]);
                    float f = Clamp01((ct - PrismStopPos[i]) / span);
                    r = PrismStopR[i] + (PrismStopR[i + 1] - PrismStopR[i]) * f;
                    g = PrismStopG[i] + (PrismStopG[i + 1] - PrismStopG[i]) * f;
                    b = PrismStopB[i] + (PrismStopB[i + 1] - PrismStopB[i]) * f;
                    return;
                }
            }
            int last = PrismStopPos.Length - 1;
            r = PrismStopR[last];
            g = PrismStopG[last];
            b = PrismStopB[last];
        }

        private static void ShadeLiquidGlassEnhancedPixel(
            float u,
            float v,
            float sdf,
            bool isWhiteTone,
            OverlayRgba accent,
            bool isQuiet,
            bool hasLiveBackdrop,
            bool isCompact,
            out float r,
            out float g,
            out float b,
            out float a)
        {
            // HTML `prism`: crystal-clear base scrim (white/gray) + 3-layer concentric rainbow prismatic rim + 2px bright glint.
            if (isWhiteTone)
            {
                r = 0.945f;
                g = 0.972f;
                b = 0.992f;
                float tintStrength = isQuiet ? 0.03f : 0.05f;
                r = Lerp(r, accent.R, tintStrength);
                g = Lerp(g, accent.G, tintStrength);
                b = Lerp(b, accent.B, tintStrength);
                a = isQuiet
                    ? (hasLiveBackdrop ? 0.74f : 0.82f)
                    : (hasLiveBackdrop ? 0.74f : 0.84f);
            }
            else
            {
                r = 0.145f;
                g = 0.168f;
                b = 0.208f;
                float tintStrength = isQuiet ? 0.05f : 0.07f;
                r = Lerp(r, accent.R, tintStrength);
                g = Lerp(g, accent.G, tintStrength);
                b = Lerp(b, accent.B, tintStrength);
                a = isQuiet
                    ? (hasLiveBackdrop ? 0.28f : 0.64f)
                    : (hasLiveBackdrop ? 0.36f : 0.74f);
            }

            float innerDepth = Math.Max(0f, -sdf);
            float bwScale = isCompact ? 0.62f : 1.0f;

            // Gentle upper-left crystal highlight
            float diag = Clamp01(0.56f * u + 0.44f * v);
            if (v < 0.34f)
            {
                float dome = (1f - v / 0.34f) * (1f - v / 0.34f) * Clamp01(1f - u * 0.65f) * 0.14f;
                r = Lerp(r, 1f, dome);
                g = Lerp(g, 1f, dome);
                b = Lerp(b, 1f, dome);
                a = Math.Min(0.92f, a + dome * 0.25f);
            }

            // 3 concentric rainbow spectrum bands (matching HTML widths [17, 10, 5.8] & alphas [0.12, 0.29, 0.86])
            SamplePrismaticSpectrum(diag, out float pr, out float pg, out float pb);
            float prismAlpha = 0f;
            float wideW = 8.5f * bwScale;
            if (innerDepth < wideW)
            {
                float tWide = 1f - innerDepth / wideW;
                prismAlpha = Math.Max(prismAlpha, 0.16f * tWide * tWide);
            }
            float midW = 5.0f * bwScale;
            if (innerDepth < midW)
            {
                float tMid = 1f - innerDepth / midW;
                prismAlpha = Math.Max(prismAlpha, 0.34f * tMid);
            }
            float coreCenter = 1.45f * bwScale;
            float coreHalf = 2.25f * bwScale;
            float coreDist = Math.Abs(sdf + coreCenter);
            if (coreDist < coreHalf)
            {
                float cm = 1f - coreDist / coreHalf;
                prismAlpha = Math.Max(prismAlpha, 0.88f * cm * cm * (3f - 2f * cm));
            }
            if (prismAlpha > 0.001f)
            {
                r = Lerp(r, pr, prismAlpha);
                g = Lerp(g, pg, prismAlpha);
                b = Lerp(b, pb, prismAlpha);
                a = Math.Max(a, Math.Min(0.98f, a + prismAlpha * 0.72f));
            }

            // Crisp 2.0px bright white specular glint along outer rim (HTML stops: 0:0.9, 0.22:0.14, 0.5:0.2, 0.78:1.0, 0.9:0.2, 1.0:0.75)
            float glintDist = Math.Abs(sdf + 0.80f);
            if (glintDist < 1.25f)
            {
                float gm = 1f - glintDist / 1.25f;
                float gInt;
                if (diag < 0.22f) gInt = Lerp(0.90f, 0.14f, diag / 0.22f);
                else if (diag < 0.50f) gInt = Lerp(0.14f, 0.20f, (diag - 0.22f) / 0.28f);
                else if (diag < 0.78f) gInt = Lerp(0.20f, 1.00f, (diag - 0.50f) / 0.28f);
                else if (diag < 0.90f) gInt = Lerp(1.00f, 0.20f, (diag - 0.78f) / 0.12f);
                else gInt = Lerp(0.20f, 0.75f, (diag - 0.90f) / 0.10f);

                float glintA = Clamp01(gm * (0.28f + 0.70f * gInt));
                r = Lerp(r, 1f, glintA);
                g = Lerp(g, 1f, glintA);
                b = Lerp(b, 1f, glintA);
                a = Math.Max(a, Math.Min(0.99f, a + glintA * 0.65f));
            }
        }

        private static float RoundedBoxSdf(float px, float py, float halfW, float halfH, float radius)
        {
            float qx = Math.Abs(px) - (halfW - radius);
            float qy = Math.Abs(py) - (halfH - radius);
            float ox = Math.Max(qx, 0f);
            float oy = Math.Max(qy, 0f);
            float outside = (float)Math.Sqrt(ox * ox + oy * oy);
            float inside = Math.Min(Math.Max(qx, qy), 0f);
            return outside + inside - radius;
        }

        private static float HashSigned(int x, int y)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263);
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFu) / 32767.5f - 1f;
            }
        }

        private static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

        private static byte ToByte(float v)
        {
            int iv = (int)Math.Round(Clamp01(v) * 255f);
            return iv <= 0 ? (byte)0 : (iv >= 255 ? (byte)255 : (byte)iv);
        }
    }
}
