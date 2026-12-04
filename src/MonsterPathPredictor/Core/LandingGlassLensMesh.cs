using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    /// <summary>
    /// Refraction &amp; chromatic dispersion optical parameters for Liquid Glass presets,
    /// matching the SDF lens profile <c>(1 + d / band)^1.8</c> from <c>phone-glass-demo-v2.html</c>.
    /// </summary>
    public readonly struct GlassLensSpec
    {
        public readonly float BandWidthPx;
        public readonly float DisplacementPx;
        public readonly float DispersionPx;

        public bool HasRefraction => BandWidthPx > 0.5f && DisplacementPx > 0.1f;
        public bool HasDispersion => HasRefraction && DispersionPx > 0.1f;

        public GlassLensSpec(float bandWidthPx, float displacementPx, float dispersionPx)
        {
            BandWidthPx = bandWidthPx;
            DisplacementPx = displacementPx;
            DispersionPx = dispersionPx;
        }
    }

    public readonly struct GlassLensVertex
    {
        public readonly float X;
        public readonly float Y;
        public readonly float SampleX;
        public readonly float SampleY;
        public readonly byte R;
        public readonly byte G;
        public readonly byte B;
        public readonly byte A;

        public GlassLensVertex(float x, float y, float sampleX, float sampleY, byte r, byte g, byte b, byte a)
        {
            X = x;
            Y = y;
            SampleX = sampleX;
            SampleY = sampleY;
            R = r;
            G = g;
            B = b;
            A = a;
        }
    }

    public enum GlassLensChannelPass
    {
        /// <summary>Full RGB interior + refracted border (LiquidGlass) or full RGB interior + Green-channel border (LiquidGlassEnhanced).</summary>
        Base = 0,
        /// <summary>Border-ring-only Red chromatic dispersion pass (LiquidGlassEnhanced, additive).</summary>
        ChromaRed = 1,
        /// <summary>Border-ring-only Blue chromatic dispersion pass (LiquidGlassEnhanced, additive).</summary>
        ChromaBlue = 2
    }

    /// <summary>
    /// Engine-neutral rounded-rect SDF refraction lens math and triangulated mesh generator.
    /// Shared by the in-game FairyGUI <c>IMeshFactory</c> renderer (zero custom shaders, zero readback)
    /// and the offline <c>tools/OverlayPreview</c> pixel renderer.
    /// </summary>
    public static class LandingGlassLensMesh
    {
        private const int CornerSegments = 5;
        private const int EdgeSubdivisions = 4;
        private static readonly float[] RingFractions = { 1.0f, 0.58f, 0.24f, 0.0f };
        private readonly struct ContourNode
        {
            public readonly int SegmentKind;
            public readonly float Param;
            public readonly float Nx;
            public readonly float Ny;
            public ContourNode(int kind, float param, float nx, float ny)
            {
                SegmentKind = kind; Param = param; Nx = nx; Ny = ny;
            }
        }
        private static readonly ContourNode[] SharedContourTemplate = CreateContourTemplate();

        public static GlassLensSpec GetLensSpec(LandingCardVisualStyle style, float cardW, float cardH)
        {
            var norm = PredictorSettings.NormalizeLandingCardStyle(style);
            float baseBand;
            float baseDisp;
            float baseSpread;
            if (norm == LandingCardVisualStyle.LiquidGlass)
            {
                // HTML demo: lens(soft, 16, 21, 0)
                baseBand = 16f;
                baseDisp = 21f;
                baseSpread = 0f;
            }
            else if (norm == LandingCardVisualStyle.LiquidGlassEnhanced)
            {
                // HTML demo: lens(home, 28, 45, 8)
                baseBand = 28f;
                baseDisp = 45f;
                baseSpread = 8f;
            }
            else
            {
                return default;
            }

            float minDim = Math.Min(cardW, cardH);
            if (minDim < 8f) return default;
            float maxSafeBand = minDim * 0.42f;
            float scale = baseBand > maxSafeBand ? (maxSafeBand / baseBand) : 1f;
            return new GlassLensSpec(
                baseBand * scale,
                baseDisp * scale,
                baseSpread * scale);
        }

        /// <summary>
        /// Evaluates the exact analytical SDF and outward unit normal for a rounded rectangle centered at (0, 0).
        /// </summary>
        public static float EvaluateRoundedBoxSdfAndNormal(
            float px,
            float py,
            float halfW,
            float halfH,
            float radius,
            out float nx,
            out float ny)
        {
            float r = Math.Max(0f, Math.Min(radius, Math.Min(halfW, halfH)));
            float bx = halfW - r;
            float by = halfH - r;
            float ax = Math.Abs(px);
            float ay = Math.Abs(py);
            float qx = ax - bx;
            float qy = ay - by;
            float ox = Math.Max(qx, 0f);
            float oy = Math.Max(qy, 0f);
            float outLen = (float)Math.Sqrt(ox * ox + oy * oy);
            float inside = Math.Min(Math.Max(qx, qy), 0f);
            float sdf = outLen + inside - r;

            if (outLen > 1e-5f)
            {
                nx = (ox / outLen) * (px >= 0f ? 1f : -1f);
                ny = (oy / outLen) * (py >= 0f ? 1f : -1f);
            }
            else if (qx >= qy)
            {
                nx = px >= 0f ? 1f : -1f;
                ny = 0f;
            }
            else
            {
                nx = 0f;
                ny = py >= 0f ? 1f : -1f;
            }
            return sdf;
        }

        /// <summary>
        /// Computes exact HTML lens sample offset (in local UI pixels, subtracted from local point) for a point
        /// at signed distance <paramref name="sdf"/> inside the border band.
        /// <paramref name="channelSign"/> is -1 for Red, 0 for Green/Unseparated, +1 for Blue.
        /// </summary>
        public static void EvaluateRefractionOffset(
            float sdf,
            float nx,
            float ny,
            GlassLensSpec spec,
            int channelSign,
            out float dx,
            out float dy)
        {
            dx = 0f;
            dy = 0f;
            if (!spec.HasRefraction || sdf <= -spec.BandWidthPx || sdf > 0.01f)
                return;

            float t = 1f + sdf / spec.BandWidthPx;
            if (t <= 0f) return;
            if (t > 1f) t = 1f;
            float profile = (float)Math.Pow(t, 1.8);
            float shift = spec.DisplacementPx * profile + channelSign * spec.DispersionPx * profile;
            dx = nx * shift;
            dy = ny * shift;
        }

        /// <summary>
        /// Builds a subdivided rounded-rect lens mesh in local card coordinates [0..cardW, 0..cardH],
        /// computing normalized screen-viewport UVs [0..1] for each vertex.
        /// Interior and border rings use separate vertices along the inner contour to avoid vertex-color bleed.
        /// </summary>
        public static void BuildLensMesh(
            float cardLeft,
            float cardTop,
            float cardW,
            float cardH,
            float cornerRadius,
            LandingCardVisualStyle style,
            GlassLensChannelPass pass,
            float vpX,
            float vpY,
            float vpW,
            float vpH,
            List<GlassLensVertex> vertices,
            List<int> triangles)
        {
            vertices.Clear();
            triangles.Clear();
            if (cardW < 2f || cardH < 2f || vpW < 2f || vpH < 2f) return;

            var spec = GetLensSpec(style, cardW, cardH);
            bool splitChroma = spec.HasDispersion;
            if (pass != GlassLensChannelPass.Base && !splitChroma) return;

            float halfW = cardW * 0.5f;
            float halfH = cardH * 0.5f;
            float r = Math.Max(0f, Math.Min(cornerRadius, Math.Min(halfW, halfH)));
            float band = spec.HasRefraction ? spec.BandWidthPx : 0f;
            float invVpW = 1f / vpW;
            float invVpH = 1f / vpH;

            // Keep sample coordinates UNCLAMPED at vertices so triangle interpolation across cards that
            // straddle a camera viewport edge stays strictly affine (GPU TextureWrapMode.Clamp handles [0,1] per fragment).
            float ToSampleX(float localX) => (cardLeft + localX - vpX) * invVpW;
            float ToSampleY(float localY) => (cardTop + localY - vpY) * invVpH;

            // Every inset ring uses the exact concentric rounded-box contour (iw = halfW - inset,
            // ih = halfH - inset, ir = max(0, r - inset)) so corners collapse cleanly to a sharp 90° point
            // when inset >= r with ZERO bow-tie self-intersection and ZERO heap allocation!
            var contourTemplate = SharedContourTemplate;
            int n = contourTemplate.Length;
            if (n < 4) return;

            void EvalContourPoint(int idx, float inset, out float lx, out float ly)
            {
                float iw = Math.Max(0.5f, halfW - inset);
                float ih = Math.Max(0.5f, halfH - inset);
                float ir = Math.Max(0f, Math.Min(r - inset, Math.Min(iw, ih)));
                float ibx = Math.Max(0f, iw - ir);
                float iby = Math.Max(0f, ih - ir);
                var entry = contourTemplate[idx];
                float px, py;
                switch (entry.SegmentKind)
                {
                    case 0: // Top-left corner
                        px = -ibx + entry.Nx * ir;
                        py = -iby + entry.Ny * ir;
                        break;
                    case 1: // Top edge
                        px = -ibx + (ibx * 2f) * entry.Param;
                        py = -ih;
                        break;
                    case 2: // Top-right corner
                        px = ibx + entry.Nx * ir;
                        py = -iby + entry.Ny * ir;
                        break;
                    case 3: // Right edge
                        px = iw;
                        py = -iby + (iby * 2f) * entry.Param;
                        break;
                    case 4: // Bottom-right corner
                        px = ibx + entry.Nx * ir;
                        py = iby + entry.Ny * ir;
                        break;
                    case 5: // Bottom edge
                        px = ibx - (ibx * 2f) * entry.Param;
                        py = ih;
                        break;
                    case 6: // Bottom-left corner
                        px = -ibx + entry.Nx * ir;
                        py = iby + entry.Ny * ir;
                        break;
                    default: // Left edge
                        px = -iw;
                        py = iby - (iby * 2f) * entry.Param;
                        break;
                }
                lx = ClampCoord(halfW + px, 0f, cardW);
                ly = ClampCoord(halfH + py, 0f, cardH);
            }

            // 1) Flat interior polygon fan (ONLY in Base pass): full RGB white, crisp 1:1 UVs.
            if (pass == GlassLensChannelPass.Base)
            {
                int centerIdx = vertices.Count;
                vertices.Add(new GlassLensVertex(halfW, halfH, ToSampleX(halfW), ToSampleY(halfH), 255, 255, 255, 255));
                int innerRingStart = vertices.Count;
                for (int i = 0; i < n; i++)
                {
                    EvalContourPoint(i, band, out float ix, out float iy);
                    vertices.Add(new GlassLensVertex(ix, iy, ToSampleX(ix), ToSampleY(iy), 255, 255, 255, 255));
                }
                for (int i = 0; i < n; i++)
                {
                    int next = (i + 1) % n;
                    triangles.Add(centerIdx);
                    triangles.Add(innerRingStart + i);
                    triangles.Add(innerRingStart + next);
                }
            }

            // 2) Refracted border band (if style has refraction): concentric strips from d=-band to d=0.
            if (!spec.HasRefraction) return;

            byte colR = 255, colG = 255, colB = 255;
            int channelSign = 0;
            if (splitChroma)
            {
                if (pass == GlassLensChannelPass.Base)
                {
                    // Base pass writes Green only in the border band (BlendMode.Off overwrites R & B to 0 cleanly).
                    colR = 0; colG = 255; colB = 0; channelSign = 0;
                }
                else if (pass == GlassLensChannelPass.ChromaRed)
                {
                    colR = 255; colG = 0; colB = 0; channelSign = -1;
                }
                else
                {
                    colR = 0; colG = 0; colB = 255; channelSign = 1;
                }
            }

            int ringCount = RingFractions.Length;
            int ringBase = vertices.Count;
            for (int ri = 0; ri < ringCount; ri++)
            {
                float frac = RingFractions[ri]; // 1.0 = inner edge (d = -band), 0.0 = outer rim (d = 0)
                float inset = band * frac;
                for (int i = 0; i < n; i++)
                {
                    EvalContourPoint(i, inset, out float vx, out float vy);
                    float exactSdf = EvaluateRoundedBoxSdfAndNormal(vx - halfW, vy - halfH, halfW, halfH, r, out float exactNx, out float exactNy);
                    if (ri == 0) exactSdf = -band; // guarantee exact 0 displacement on the inner seam
                    EvaluateRefractionOffset(exactSdf, exactNx, exactNy, spec, channelSign, out float dx, out float dy);
                    vertices.Add(new GlassLensVertex(
                        vx, vy,
                        ToSampleX(vx - dx),
                        ToSampleY(vy - dy),
                        colR, colG, colB, 255));
                }
            }

            for (int ri = 0; ri + 1 < ringCount; ri++)
            {
                int rowA = ringBase + ri * n;
                int rowB = ringBase + (ri + 1) * n;
                for (int i = 0; i < n; i++)
                {
                    int next = (i + 1) % n;
                    int a0 = rowA + i;
                    int a1 = rowA + next;
                    int b0 = rowB + i;
                    int b1 = rowB + next;
                    triangles.Add(a0);
                    triangles.Add(b0);
                    triangles.Add(b1);
                    triangles.Add(a0);
                    triangles.Add(b1);
                    triangles.Add(a1);
                }
            }
        }

        private static ContourNode[] CreateContourTemplate()
        {
            var sink = new List<ContourNode>(48);
            void AddArc(int kind, float startRad, float endRad)
            {
                for (int s = 0; s <= CornerSegments; s++)
                {
                    float a = startRad + (endRad - startRad) * (s / (float)CornerSegments);
                    sink.Add(new ContourNode(kind, s / (float)CornerSegments, (float)Math.Cos(a), (float)Math.Sin(a)));
                }
            }

            void AddEdge(int kind, float nx, float ny)
            {
                for (int s = 1; s < EdgeSubdivisions; s++)
                {
                    sink.Add(new ContourNode(kind, s / (float)EdgeSubdivisions, nx, ny));
                }
            }

            const float HalfPi = (float)(Math.PI * 0.5);
            const float Pi = (float)Math.PI;

            AddArc(0, -Pi, -HalfPi);
            AddEdge(1, 0f, -1f);
            AddArc(2, -HalfPi, 0f);
            AddEdge(3, 1f, 0f);
            AddArc(4, 0f, HalfPi);
            AddEdge(5, 0f, 1f);
            AddArc(6, HalfPi, Pi);
            AddEdge(7, -1f, 0f);
            return sink.ToArray();
        }

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
        private static float ClampCoord(float v, float min, float max) => v < min ? min : (v > max ? max : v);
    }
}
