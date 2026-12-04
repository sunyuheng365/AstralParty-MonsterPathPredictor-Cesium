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
        public const float CompactCardHeightThreshold = 36f;

        public static bool IsCompactCard(float cardH) => cardH < CompactCardHeightThreshold;

        public static int NormalizePixelScale(float contentScaleFactor)
        {
            if (float.IsNaN(contentScaleFactor) || float.IsInfinity(contentScaleFactor)) return 1;
            return contentScaleFactor >= 1.35f ? 2 : 1;
        }

        public static int GetShadowOutset(LandingCardVisualStyle style, bool isQuiet, bool isCompact = false)
        {
            if (style == LandingCardVisualStyle.LiquidGlass)
                return isCompact ? 5 : (isQuiet ? 7 : 9);
            if (style == LandingCardVisualStyle.FrostedGlass)
                return isCompact ? 4 : (isQuiet ? 5 : 7);
            return 0;
        }

        public static float GetCornerRadius(LandingCardVisualStyle style, bool isQuiet, float cardW, float cardH, bool isCompact = false)
        {
            float maxR = Math.Max(0f, Math.Min(cardW, cardH) * 0.5f);
            float pref = style == LandingCardVisualStyle.LiquidGlass
                ? (isCompact ? 8f : (isQuiet ? 12f : 16f))
                : (style == LandingCardVisualStyle.FrostedGlass
                    ? (isCompact ? 7f : (isQuiet ? 10f : 12f))
                    : 6f);
            return Math.Min(pref, maxR);
        }

        public static GlassSurfaceBitmap GenerateNineSlice(
            LandingCardVisualStyle style,
            LandingThreatSeverity severity,
            bool isQuiet,
            bool hasLiveBackdrop,
            bool isCompact = false,
            int pixelScale = 1)
        {
            var normStyle = PredictorSettings.NormalizeLandingCardStyle(style);
            if (normStyle == LandingCardVisualStyle.Default)
                return null;

            int scale = pixelScale >= 2 ? 2 : 1;
            int outset = GetShadowOutset(normStyle, isQuiet, isCompact);
            int cardSize = NineSliceTextureSize - outset * 2;
            float radius = GetCornerRadius(normStyle, isQuiet, cardSize, cardSize, isCompact);
            int marginPad = isCompact ? 1 : 4;
            int sliceMargin = Math.Min(NineSliceTextureSize / 2 - 4, outset + (int)Math.Ceiling(radius) + marginPad);
            int sliceCenter = NineSliceTextureSize - sliceMargin * 2;
            var rgba = RenderPixelsInternal(cardSize, cardSize, outset, radius, normStyle, severity, isQuiet, hasLiveBackdrop, scale);
            return new GlassSurfaceBitmap(
                NineSliceTextureSize * scale, NineSliceTextureSize * scale,
                outset, radius,
                sliceMargin * scale, sliceMargin * scale, sliceCenter * scale, sliceCenter * scale,
                rgba,
                scale);
        }

        public static GlassSurfaceBitmap RenderExactCard(
            int cardWidth,
            int cardHeight,
            LandingCardVisualStyle style,
            LandingThreatSeverity severity,
            bool isQuiet,
            bool hasLiveBackdrop,
            int pixelScale = 1)
        {
            var normStyle = PredictorSettings.NormalizeLandingCardStyle(style);
            if (normStyle == LandingCardVisualStyle.Default || cardWidth <= 0 || cardHeight <= 0)
                return null;

            int scale = pixelScale >= 2 ? 2 : 1;
            bool isCompact = IsCompactCard(cardHeight);
            int outset = GetShadowOutset(normStyle, isQuiet, isCompact);
            float radius = GetCornerRadius(normStyle, isQuiet, cardWidth, cardHeight, isCompact);
            int texW = (cardWidth + outset * 2) * scale;
            int texH = (cardHeight + outset * 2) * scale;
            var rgba = RenderPixelsInternal(cardWidth, cardHeight, outset, radius, normStyle, severity, isQuiet, hasLiveBackdrop, scale);
            return new GlassSurfaceBitmap(texW, texH, outset, radius, 0, 0, texW, texH, rgba, scale);
        }

        private static byte[] RenderPixelsInternal(
            int logicalCardW,
            int logicalCardH,
            int logicalOutset,
            float radius,
            LandingCardVisualStyle style,
            LandingThreatSeverity severity,
            bool isQuiet,
            bool hasLiveBackdrop,
            int pixelScale)
        {
            int scale = pixelScale >= 2 ? 2 : 1;
            float invScale = 1f / scale;
            float logicalTexW = logicalCardW + logicalOutset * 2;
            float logicalTexH = logicalCardH + logicalOutset * 2;
            int texW = (logicalCardW + logicalOutset * 2) * scale;
            int texH = (logicalCardH + logicalOutset * 2) * scale;
            var buf = new byte[texW * texH * 4];
            var accent = OverlayTokens.SeverityColor(severity);
            bool isLiquid = style == LandingCardVisualStyle.LiquidGlass;

            float halfW = logicalCardW * 0.5f;
            float halfH = logicalCardH * 0.5f;
            float centerX = logicalOutset + halfW;
            float centerY = logicalOutset + halfH;
            float shadowOffsetY = isLiquid ? Math.Min(3.2f, logicalOutset * 0.40f) : Math.Min(2.2f, logicalOutset * 0.36f);
            float shadowSigma = isLiquid ? Math.Min(3.8f, logicalOutset * 0.45f) : Math.Min(2.8f, logicalOutset * 0.44f);
            float shadowMaxA = isQuiet ? (isLiquid ? 0.28f : 0.22f) : (isLiquid ? 0.42f : 0.34f);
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

                    // Outer soft ambient shadow + subtle liquid bottom caustic glow (computed outside/along card edge;
                    // borderFade guarantees smooth fade to 0 at the 9-slice quad boundary with zero hard-clip seam).
                    float outR = 0f, outG = 0f, outB = 0f, outA = 0f;
                    if (sdf > -1.0f)
                    {
                        float sSdf = RoundedBoxSdf(px, py - shadowOffsetY, halfW, halfH, radius);
                        float dPos = Math.Max(0f, sSdf);
                        float distToBorder = Math.Min(Math.Min(lx, logicalTexW - lx), Math.Min(ly, logicalTexH - ly));
                        float borderFade = Clamp01((distToBorder - 0.5f * invScale) * 0.55f);
                        float falloff = (float)Math.Exp(-(dPos * dPos) / (2f * shadowSigma * shadowSigma)) * borderFade;
                        outA = shadowMaxA * falloff;
                        if (isLiquid && v > 0.52f && dPos < shadowSigma * 2.0f)
                        {
                            float caustic = (1f - dPos / (shadowSigma * 2.0f)) * Clamp01((v - 0.52f) / 0.48f) * (isQuiet ? 0.10f : 0.16f) * borderFade;
                            outR = accent.R * caustic;
                            outG = accent.G * caustic;
                            outB = accent.B * caustic;
                            outA = Math.Max(outA, caustic * 0.85f);
                        }
                    }

                    // Card interior coverage (analytical 1 physical-pixel AA)
                    float cov = Clamp01((aaHalfWidth - sdf) / (aaHalfWidth * 2f));
                    float r = outR, g = outG, b = outB, a = outA;

                    if (cov > 0.001f)
                    {
                        float inR, inG, inB, inA;
                        if (isLiquid)
                        {
                            ShadeLiquidGlassPixel(
                                u, v, sdf, accent, isQuiet, hasLiveBackdrop,
                                out inR, out inG, out inB, out inA);
                        }
                        else
                        {
                            ShadeFrostedGlassPixel(
                                x, y, u, v, sdf, accent, isQuiet, hasLiveBackdrop,
                                out inR, out inG, out inB, out inA);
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
            OverlayRgba accent,
            bool isQuiet,
            bool hasLiveBackdrop,
            out float r,
            out float g,
            out float b,
            out float a)
        {
            // Matte dark iOS frosted slate vertical gradient + gentle semantic wash
            float topR = 0.135f, topG = 0.165f, topB = 0.230f;
            float botR = 0.055f, botG = 0.072f, botB = 0.115f;
            r = Lerp(topR, botR, v);
            g = Lerp(topG, botG, v);
            b = Lerp(topB, botB, v);

            float tintStrength = (isQuiet ? 0.07f : 0.11f) * (1.15f - 0.35f * v);
            r = Lerp(r, accent.R, tintStrength);
            g = Lerp(g, accent.G, tintStrength);
            b = Lerp(b, accent.B, tintStrength);

            // Deterministic frosted micro-grain texture (±2.4% luminance)
            float grain = (HashSigned(ix, iy) * 0.024f);
            r = Clamp01(r + grain);
            g = Clamp01(g + grain);
            b = Clamp01(b + grain);

            a = isQuiet
                ? (hasLiveBackdrop ? 0.48f : 0.62f)
                : (hasLiveBackdrop ? 0.66f : 0.82f);

            // Soft satin top-edge inner sheen
            float innerDepth = Math.Max(0f, -sdf);
            if (v < 0.25f && innerDepth < 6f)
            {
                float sheen = (1f - v / 0.25f) * (1f - innerDepth / 6f) * 0.11f;
                r = Clamp01(r + sheen);
                g = Clamp01(g + sheen);
                b = Clamp01(b + sheen * 1.08f);
            }

            // Crisp directional iOS frosted specular rim (1.35px)
            float rimDist = Math.Abs(sdf + 0.65f);
            if (rimDist < 1.15f)
            {
                float rimMask = 1f - rimDist / 1.15f;
                float topBias = Clamp01(1.10f - v * 0.95f);
                float rimR = Lerp(accent.R, 0.94f, 0.58f + 0.25f * topBias);
                float rimG = Lerp(accent.G, 0.97f, 0.58f + 0.25f * topBias);
                float rimB = Lerp(accent.B, 1.00f, 0.62f + 0.25f * topBias);
                float rimA = rimMask * (isQuiet ? (0.18f + 0.24f * topBias) : (0.24f + 0.34f * topBias));
                r = Lerp(r, rimR, rimA);
                g = Lerp(g, rimG, rimA);
                b = Lerp(b, rimB, rimA);
                a = Math.Max(a, Math.Min(0.95f, a + rimA * 0.45f));
            }
        }

        private static void ShadeLiquidGlassPixel(
            float u,
            float v,
            float sdf,
            OverlayRgba accent,
            bool isQuiet,
            bool hasLiveBackdrop,
            out float r,
            out float g,
            out float b,
            out float a)
        {
            // Crystal-clear deep tinted liquid glass (smooth, zero matte noise)
            float midWeight = 1f - Math.Abs(v - 0.55f) * 1.4f;
            float baseR = Lerp(0.145f, 0.058f, Clamp01(v * 1.15f)) + Math.Max(0f, v - 0.68f) * 0.16f;
            float baseG = Lerp(0.195f, 0.088f, Clamp01(v * 1.15f)) + Math.Max(0f, v - 0.68f) * 0.19f;
            float baseB = Lerp(0.285f, 0.148f, Clamp01(v * 1.15f)) + Math.Max(0f, v - 0.68f) * 0.24f;
            if (midWeight > 0f)
            {
                baseR *= 1f - midWeight * 0.10f;
                baseG *= 1f - midWeight * 0.08f;
                baseB *= 1f - midWeight * 0.06f;
            }

            float tintStrength = isQuiet ? 0.09f : 0.14f;
            r = Lerp(baseR, accent.R, tintStrength);
            g = Lerp(baseG, accent.G, tintStrength);
            b = Lerp(baseB, accent.B, tintStrength);

            a = isQuiet
                ? (hasLiveBackdrop ? 0.36f : 0.54f)
                : (hasLiveBackdrop ? 0.52f : 0.70f);

            float innerDepth = Math.Max(0f, -sdf);

            // 1) Curved upper-left liquid meniscus glossy dome highlight
            if (v < 0.36f)
            {
                float vy = 1f - v / 0.36f;
                float ux = 1f - Math.Abs(u - 0.36f) * 0.75f;
                float dome = vy * vy * Clamp01(ux) * (isQuiet ? 0.18f : 0.24f);
                r = Clamp01(r + dome * 0.92f);
                g = Clamp01(g + dome * 0.98f);
                b = Clamp01(b + dome * 1.06f);
                a = Math.Min(0.92f, a + dome * 0.28f);
            }

            // 2) Convex Fresnel inner edge brightening + diagonal bottom-right internal refraction bounce
            if (innerDepth < 7.5f)
            {
                float fresnel = 1f - innerDepth / 7.5f;
                float fresnel2 = fresnel * fresnel;
                float diagBounce = Clamp01(u * 0.52f + v * 0.72f - 0.22f);
                float lift = fresnel2 * (0.10f + 0.22f * diagBounce);
                r = Clamp01(Lerp(r, Lerp(accent.R, 0.95f, 0.55f), lift));
                g = Clamp01(Lerp(g, Lerp(accent.G, 0.98f, 0.55f), lift));
                b = Clamp01(Lerp(b, Lerp(accent.B, 1.00f, 0.62f), lift));
                a = Math.Min(0.95f, a + lift * 0.32f);
            }

            // 3) Strong crisp liquid specular rim with subtle top-left cool / bottom-right chromatic edge
            float outerRim = Math.Abs(sdf + 0.75f);
            if (outerRim < 1.35f)
            {
                float rimMask = 1f - outerRim / 1.35f;
                float crest = Clamp01(1.25f - (u * 0.45f + v * 0.95f));
                float botCorner = Clamp01(u * 0.55f + v * 0.75f - 0.35f);
                float rimR = Lerp(accent.R, 0.96f, 0.45f + 0.50f * crest);
                float rimG = Lerp(accent.G, 0.99f, 0.48f + 0.48f * crest);
                float rimB = Lerp(accent.B, 1.00f, 0.55f + 0.45f * crest);
                float rimA = rimMask * (0.30f + 0.56f * crest + 0.24f * botCorner);
                rimA = Clamp01(rimA);
                r = Lerp(r, rimR, rimA);
                g = Lerp(g, rimG, rimA);
                b = Lerp(b, rimB, rimA);
                a = Math.Max(a, Math.Min(0.98f, a + rimA * 0.55f));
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
