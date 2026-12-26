using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace MonsterPathPredictor.Core
{
    /// <summary>
    /// Engine-neutral axis-aligned rectangle (top-left origin, +Y down) used by the overlay layout so the
    /// in-game FairyGUI renderer and the offline visual preview share one placement implementation.
    /// </summary>
    public readonly struct LayoutRect
    {
        public readonly float X;
        public readonly float Y;
        public readonly float Width;
        public readonly float Height;

        public LayoutRect(float x, float y, float width, float height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public float XMin => X;
        public float YMin => Y;
        public float XMax => X + Width;
        public float YMax => Y + Height;
        public float CenterX => X + Width * 0.5f;
        public float CenterY => Y + Height * 0.5f;

        public bool Intersects(LayoutRect o)
        {
            return XMin < o.XMax && XMax > o.XMin && YMin < o.YMax && YMax > o.YMin;
        }
    }

    public enum PlacementSlotKind : byte
    {
        None = 0,
        TightSide = 1,
        Above = 2,
        Below = 3,
        FarSide = 4
    }

    /// <summary>
    /// Semantic anchor-relative placement slot retained across frames so a card or same-tile stack
    /// never jumps 300px between sides/above/below or re-triggers dense oscillation on a 1px pan/zoom.
    /// </summary>
    public readonly struct PlacementSlot : IEquatable<PlacementSlot>
    {
        public readonly PlacementSlotKind Kind;
        public readonly int Side;
        public readonly int ShiftIndex;

        public bool IsValid => Kind != PlacementSlotKind.None;

        public PlacementSlot(PlacementSlotKind kind, int side, int shiftIndex)
        {
            Kind = kind;
            Side = side < 0 ? -1 : 1;
            ShiftIndex = shiftIndex;
        }

        public bool Equals(PlacementSlot other) => Kind == other.Kind && Side == other.Side && ShiftIndex == other.ShiftIndex;
        public override bool Equals(object obj) => obj is PlacementSlot other && Equals(other);
        public override int GetHashCode() => unchecked((((int)Kind * 397) ^ Side) * 397 ^ ShiftIndex);
    }

    /// <summary>
    /// Internal frame-to-frame snapped top-left origin paired alongside the ABI-stable 12-byte
    /// <see cref="PlacementSlot"/> so edge-grazing local slots remain anchored across 1 px jitter
    /// without pinning cards to stale screen coordinates during real camera pan/zoom
    /// or altering <see cref="PlacementSlot"/>'s published sequential layout (Astra R8 M4 / R14 M1).
    /// </summary>
    internal readonly struct SnappedPlacementOrigin
    {
        public const float DefaultMicroPanTolerancePx = 2f;

        public readonly bool HasValue;
        public readonly float Left;
        public readonly float Top;
        public readonly bool HasAnchor;
        public readonly float AnchorX;
        public readonly float AnchorY;
        public readonly bool IsEdgeGrazing;

        public SnappedPlacementOrigin(float left, float top)
            : this(left, top, hasAnchor: false, anchorX: 0f, anchorY: 0f, isEdgeGrazing: true)
        {
        }

        public SnappedPlacementOrigin(float left, float top, float anchorX, float anchorY, bool isEdgeGrazing)
            : this(left, top, hasAnchor: true, anchorX: anchorX, anchorY: anchorY, isEdgeGrazing: isEdgeGrazing)
        {
        }

        private SnappedPlacementOrigin(float left, float top, bool hasAnchor, float anchorX, float anchorY, bool isEdgeGrazing)
        {
            bool originOk = !float.IsNaN(left) && !float.IsInfinity(left) && !float.IsNaN(top) && !float.IsInfinity(top);
            bool anchorOk = hasAnchor && !float.IsNaN(anchorX) && !float.IsInfinity(anchorX) && !float.IsNaN(anchorY) && !float.IsInfinity(anchorY);
            HasValue = originOk;
            Left = originOk ? left : 0f;
            Top = originOk ? top : 0f;
            HasAnchor = originOk && anchorOk;
            AnchorX = HasAnchor ? anchorX : 0f;
            AnchorY = HasAnchor ? anchorY : 0f;
            IsEdgeGrazing = originOk && isEdgeGrazing;
        }

        public bool CanRetainAtAnchor(Point2 tilePt, float maxMicroPanPx = DefaultMicroPanTolerancePx)
        {
            if (!HasValue || float.IsNaN(tilePt.X) || float.IsInfinity(tilePt.X) ||
                float.IsNaN(tilePt.Y) || float.IsInfinity(tilePt.Y))
            {
                return false;
            }
            if (!HasAnchor)
                return true;
            return IsEdgeGrazing &&
                   Math.Abs(tilePt.X - AnchorX) <= maxMicroPanPx &&
                   Math.Abs(tilePt.Y - AnchorY) <= maxMicroPanPx;
        }

        public SnappedPlacementOrigin WithRetainedOrigin(float left, float top, Point2 currentAnchor, bool isEdgeGrazing)
        {
            if (HasValue && HasAnchor && Left == left && Top == top && IsEdgeGrazing == isEdgeGrazing)
                return this;
            return new SnappedPlacementOrigin(left, top, currentAnchor.X, currentAnchor.Y, isEdgeGrazing);
        }
    }

    /// <summary>
    /// Pure, allocation-free non-overlapping label placement shared by <c>DashedOverlayRenderer</c> and the
    /// offline preview. Behaviour is a verbatim transcription of the v1.4.0 renderer search order.
    /// </summary>
    public static class OverlayPlacement
    {
        public const float ViewportPad = 4f;
        public const float SideHysteresisPx = 28f;
        public const float DenseExitHysteresisGapPx = 12f;
        private static readonly float[] LocalTightYShifts = { 0f, -0.40f, 0.40f };
        private static readonly float[] LocalFarYShifts = { -0.85f, 0.85f, -1.25f, 1.25f };
        private static readonly float[] LocalHorizShifts = { 0f, 0.35f, -0.35f, 0.70f, -0.70f };

        /// <summary>Maximum allowed edge-to-anchor tether distance for an expanded landing threat card.</summary>
        public static float MaxLandingCardTetherPx(float viewW, float viewH)
        {
            return Math.Min(136f, Math.Max(76f, Math.Min(viewW, viewH) * 0.16f));
        }

        /// <summary>Maximum allowed edge-to-anchor tether distance for a compact dense-mode tile badge.</summary>
        public static float MaxLandingBadgeTetherPx(float viewW, float viewH)
        {
            return Math.Min(64f, Math.Max(42f, Math.Min(viewW, viewH) * 0.08f));
        }

        /// <summary>Euclidean distance from <paramref name="anchor"/> to the nearest point on a rectangle centered at <paramref name="center"/>.</summary>
        public static float EdgeDistanceToPoint(Point2 center, float w, float h, Point2 anchor)
        {
            float halfW = w * 0.5f;
            float halfH = h * 0.5f;
            float dx = Math.Max(0f, Math.Abs(anchor.X - center.X) - halfW);
            float dy = Math.Max(0f, Math.Abs(anchor.Y - center.Y) - halfH);
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>
        /// Chooses preferred horizontal placement side (+1 = right of tile, -1 = left of tile) with viewport-edge
        /// hysteresis so continuous map zooming or panning never flip-flops a card 300px left/right at a 1px boundary.
        /// </summary>
        public static int ResolvePreferredHorizontalSide(
            float tileX,
            float cardW,
            float sideGapPx,
            float viewW,
            int previousSide,
            bool preferLeftDefault = false,
            float hysteresisPx = SideHysteresisPx)
        {
            const float EdgeMargin = 6f;
            float rightReach = tileX + sideGapPx + cardW;
            float leftReach = tileX - sideGapPx - cardW;
            bool rightFits = rightReach <= viewW - EdgeMargin;
            bool leftFits = leftReach >= EdgeMargin;

            if (previousSide > 0)
            {
                // Keep right side until it clearly overflows beyond hysteresis (or left fits cleanly while right overflows).
                if (rightReach <= viewW - EdgeMargin + hysteresisPx || !leftFits)
                    return 1;
                return -1;
            }
            if (previousSide < 0)
            {
                if (leftReach >= EdgeMargin - hysteresisPx || !rightFits)
                    return -1;
                return 1;
            }

            if (preferLeftDefault)
                return leftFits ? -1 : (rightFits ? 1 : -1);
            return rightFits ? 1 : (leftFits ? -1 : 1);
        }

        /// <summary>
        /// Local anchor-tethered non-overlapping placement for landing threat cards and compact badges.
        /// Searches tight local positions around <paramref name="tilePt"/> (preferred side -> opposite side -> above -> below)
        /// and rejects any candidate whose edge drifts farther than <paramref name="maxTetherPx"/> from the tile,
        /// guaranteeing cards NEVER fly across the map when zooming out.
        /// </summary>
        public static Point2 FindLocalLandingCenter(
            Point2 tilePt,
            int preferredSide,
            float w,
            float h,
            float gapPx,
            float sideGapPx,
            float preferredY,
            float maxTetherPx,
            float viewW,
            float viewH,
            IReadOnlyList<LayoutRect> placed,
            IReadOnlyList<LayoutRect> reserved,
            out int chosenSide,
            out bool hasOverlap)
        {
            return FindLocalLandingCenterCore(
                tilePt, preferredSide, w, h, gapPx, sideGapPx, preferredY, maxTetherPx,
                viewW, viewH, placed, reserved, previousSlot: default, stackMemberSizes: null, stackMemberGap: 0f,
                out chosenSide, out _, out hasOverlap);
        }

        public static Point2 FindLocalLandingCenter(
            Point2 tilePt,
            int preferredSide,
            float w,
            float h,
            float gapPx,
            float sideGapPx,
            float preferredY,
            float maxTetherPx,
            float viewW,
            float viewH,
            IReadOnlyList<LayoutRect> placed,
            IReadOnlyList<LayoutRect> reserved,
            PlacementSlot previousSlot,
            out int chosenSide,
            out PlacementSlot chosenSlot,
            out bool hasOverlap)
        {
            return FindLocalLandingCenterCore(
                tilePt, preferredSide, w, h, gapPx, sideGapPx, preferredY, maxTetherPx,
                viewW, viewH, placed, reserved, previousSlot, stackMemberSizes: null, stackMemberGap: 0f,
                out chosenSide, out chosenSlot, out hasOverlap);
        }

        private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        private static bool IsValidFiniteRect(LayoutRect r) =>
            IsFinite(r.X) && IsFinite(r.Y) && IsFinite(r.Width) && IsFinite(r.Height) && r.Width > 0f && r.Height > 0f;

        private static double RectOverlapArea(float l, float t, float r, float b, LayoutRect o)
        {
            if (!IsValidFiniteRect(o)) return 0.0;
            float ox = Math.Min(r, o.XMax) - Math.Max(l, o.XMin);
            if (ox <= 0f) return 0.0;
            float oy = Math.Min(b, o.YMax) - Math.Max(t, o.YMin);
            return oy > 0f ? (double)ox * oy : 0.0;
        }

        private static void ComputeExactIntViewportBounds(
            float w, float h, float viewW, float viewH,
            out float minIntLeft, out float maxIntLeft, out float minIntTop, out float maxIntTop)
        {
            // Derive conservative integer bounds and tighten with the exact float32 predicate from
            // AreSnappedMembersValidAndTethered so double-vs-float32 rounding never rejects valid boundary slots (Astra R4 L2).
            float minLimit = ViewportPad - 0.001f;
            float maxXLimit = viewW - ViewportPad + 0.001f;
            float maxYLimit = viewH - ViewportPad + 0.001f;
            minIntLeft = (float)Math.Floor((double)ViewportPad - 1.0);
            maxIntLeft = (float)Math.Ceiling((double)viewW - ViewportPad - w + 1.0);
            minIntTop = (float)Math.Floor((double)ViewportPad - 1.0);
            maxIntTop = (float)Math.Ceiling((double)viewH - ViewportPad - h + 1.0);
            while (minIntLeft <= maxIntLeft && minIntLeft < minLimit) minIntLeft += 1f;
            while (maxIntLeft >= minIntLeft && maxIntLeft + w > maxXLimit) maxIntLeft -= 1f;
            while (minIntTop <= maxIntTop && minIntTop < minLimit) minIntTop += 1f;
            while (maxIntTop >= minIntTop && maxIntTop + h > maxYLimit) maxIntTop -= 1f;
        }

        private static bool AreSnappedMembersValidAndTethered(
            float l,
            float t,
            float stackW,
            float stackH,
            Point2 tilePt,
            IReadOnlyList<Point2> cardSizes,
            float stackGap,
            float tetherLimit,
            float viewW,
            float viewH)
        {
            if (!IsFinite(l) || !IsFinite(t)) return false;
            if (l < ViewportPad - 0.001f || l + stackW > viewW - ViewportPad + 0.001f ||
                t < ViewportPad - 0.001f || t + stackH > viewH - ViewportPad + 0.001f)
            {
                return false;
            }
            float groupDist = EdgeDistanceToPoint(new Point2(l + stackW * 0.5f, t + stackH * 0.5f), stackW, stackH, tilePt);
            if (!IsFinite(groupDist) || groupDist > tetherLimit)
                return false;
            if (cardSizes != null && cardSizes.Count > 1)
            {
                float cursorY = t;
                for (int i = 0; i < cardSizes.Count; i++)
                {
                    float cw = cardSizes[i].X;
                    float ch = cardSizes[i].Y;
                    float cardTop = (float)Math.Round(cursorY);
                    if (cardTop < ViewportPad - 0.001f || cardTop + ch > viewH - ViewportPad + 0.001f)
                        return false;
                    float d = EdgeDistanceToPoint(new Point2(l + cw * 0.5f, cardTop + ch * 0.5f), cw, ch, tilePt);
                    if (!IsFinite(d) || d > tetherLimit)
                        return false;
                    cursorY += ch + stackGap;
                }
            }
            return true;
        }

        private static double SumMemberOverlapArea(
            float l,
            float t,
            IReadOnlyList<Point2> cardSizes,
            float stackGap,
            IReadOnlyList<LayoutRect> rects,
            int rectCount)
        {
            if (rectCount <= 0) return 0.0;
            double total = 0.0;
            int memberCount = cardSizes.Count;
            float cursorY = t;
            for (int m = 0; m < memberCount; m++)
            {
                float cw = cardSizes[m].X;
                float ch = cardSizes[m].Y;
                float mt = memberCount > 1 ? (float)Math.Round(cursorY) : t;
                float mr = l + cw;
                float mb = mt + ch;
                for (int i = 0; i < rectCount; i++)
                    total += RectOverlapArea(l, mt, mr, mb, rects[i]);
                cursorY += ch + stackGap;
            }
            return total;
        }

        private static bool HasAnyPaddedMemberOverlap(
            float l,
            float t,
            IReadOnlyList<Point2> cardSizes,
            float stackGap,
            float padX,
            float padY,
            IReadOnlyList<LayoutRect> rects,
            int rectCount)
        {
            if (rectCount <= 0) return false;
            int memberCount = cardSizes.Count;
            float cursorY = t;
            for (int m = 0; m < memberCount; m++)
            {
                float cw = cardSizes[m].X;
                float ch = cardSizes[m].Y;
                float mt = memberCount > 1 ? (float)Math.Round(cursorY) : t;
                float mr = l + cw;
                float mb = mt + ch;
                for (int i = 0; i < rectCount; i++)
                {
                    var o = rects[i];
                    if (IsValidFiniteRect(o) &&
                        l < o.XMax + padX && mr > o.XMin - padX &&
                        mt < o.YMax + padY && mb > o.YMin - padY)
                    {
                        return true;
                    }
                }
                cursorY += ch + stackGap;
            }
            return false;
        }

        internal static double SumMemberCentersOverlapArea(
            IReadOnlyList<Point2> centers,
            int centerOffset,
            IReadOnlyList<Point2> sizes,
            int sizeOffset,
            int count,
            IReadOnlyList<LayoutRect> rects)
        {
            if (centers == null || sizes == null || rects == null || count <= 0 || rects.Count == 0)
                return 0.0;
            double total = 0.0;
            int rectCount = rects.Count;
            for (int k = 0; k < count; k++)
            {
                var c = centers[centerOffset + k];
                var s = sizes[sizeOffset + k];
                float l = (float)Math.Round(c.X - s.X * 0.5f);
                float t = (float)Math.Round(c.Y - s.Y * 0.5f);
                float r = l + s.X;
                float b = t + s.Y;
                for (int i = 0; i < rectCount; i++)
                    total += RectOverlapArea(l, t, r, b, rects[i]);
            }
            return total;
        }

        internal static bool HasAnyPaddedMemberCentersOverlap(
            IReadOnlyList<Point2> centers,
            int centerOffset,
            IReadOnlyList<Point2> sizes,
            int sizeOffset,
            int count,
            float padX,
            float padY,
            IReadOnlyList<LayoutRect> rects)
        {
            if (centers == null || sizes == null || rects == null || count <= 0 || rects.Count == 0)
                return false;
            int rectCount = rects.Count;
            for (int k = 0; k < count; k++)
            {
                var c = centers[centerOffset + k];
                var s = sizes[sizeOffset + k];
                float l = (float)Math.Round(c.X - s.X * 0.5f);
                float t = (float)Math.Round(c.Y - s.Y * 0.5f);
                float r = l + s.X;
                float b = t + s.Y;
                for (int i = 0; i < rectCount; i++)
                {
                    var o = rects[i];
                    if (IsValidFiniteRect(o) &&
                        l < o.XMax + padX && r > o.XMin - padX &&
                        t < o.YMax + padY && b > o.YMin - padY)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        internal static Point2 NearestPointOnMemberRects(
            Point2 tilePt,
            IReadOnlyList<Point2> centers,
            int centerOffset,
            IReadOnlyList<Point2> sizes,
            int sizeOffset,
            int count,
            LayoutRect fallbackBounds)
        {
            bool found = false;
            double bestDistSq = double.PositiveInfinity;
            Point2 bestPt = default;
            if (centers != null && sizes != null && count > 0)
            {
                for (int k = 0; k < count; k++)
                {
                    var c = centers[centerOffset + k];
                    var s = sizes[sizeOffset + k];
                    if (!IsFinite(c.X) || !IsFinite(c.Y) || !IsFinite(s.X) || !IsFinite(s.Y) || s.X <= 0f || s.Y <= 0f)
                        continue;
                    float l = (float)Math.Round(c.X - s.X * 0.5f);
                    float t = (float)Math.Round(c.Y - s.Y * 0.5f);
                    float nx = Math.Max(l, Math.Min(l + s.X, tilePt.X));
                    float ny = Math.Max(t, Math.Min(t + s.Y, tilePt.Y));
                    double dx = (double)tilePt.X - nx;
                    double dy = (double)tilePt.Y - ny;
                    double dSq = dx * dx + dy * dy;
                    if (!found || dSq < bestDistSq)
                    {
                        found = true;
                        bestDistSq = dSq;
                        bestPt = new Point2(nx, ny);
                    }
                }
            }
            if (found) return bestPt;
            float fl = fallbackBounds.XMin;
            float ft = fallbackBounds.YMin;
            return new Point2(
                Math.Max(fl, Math.Min(fallbackBounds.XMax, tilePt.X)),
                Math.Max(ft, Math.Min(fallbackBounds.YMax, tilePt.Y)));
        }

        internal static bool TryComputeFeasibleStackTopRange(
            float left,
            Point2 tilePt,
            IReadOnlyList<Point2> cardSizes,
            float stackGap,
            float tetherLimit,
            float minIntTop,
            float maxIntTop,
            float viewW,
            float viewH,
            float stackW,
            float stackH,
            out float topLo,
            out float topHi)
        {
            topLo = minIntTop;
            topHi = maxIntTop;
            if (!IsFinite(left) || !IsFinite(tilePt.X) || !IsFinite(tilePt.Y) ||
                !IsFinite(stackGap) || stackGap < 0f || !IsFinite(tetherLimit) || tetherLimit < 0f ||
                cardSizes == null || cardSizes.Count == 0 || minIntTop > maxIntTop)
            {
                return false;
            }

            // Conservative envelope accounts for per-member Math.Round(cursorY) (+/-0.5px)
            // and float32 EdgeDistanceToPoint rounding at exact tether boundaries (Astra R2 L1).
            double lo = minIntTop;
            double hi = maxIntTop;
            double padTether = (double)tetherLimit + 1e-3;
            double tetherSq = padTether * padTether;
            double roundSlack = cardSizes.Count > 1 ? 0.55 : 0.05;
            double offsetY = 0.0;
            for (int i = 0; i < cardSizes.Count; i++)
            {
                float cw = cardSizes[i].X;
                float ch = cardSizes[i].Y;
                if (!IsFinite(cw) || !IsFinite(ch) || cw <= 0f || ch <= 0f)
                    return false;
                double dx = 0.0;
                if (tilePt.X < left) dx = left - tilePt.X;
                else if (tilePt.X > left + cw) dx = tilePt.X - (left + cw);
                if (dx > padTether)
                    return false;
                double rem = tetherSq - dx * dx;
                double dyMax = rem > 0.0 ? Math.Sqrt(rem) : 0.0;
                double cLo = tilePt.Y - dyMax - offsetY - ch - roundSlack;
                double cHi = tilePt.Y + dyMax - offsetY + roundSlack;
                if (cLo > lo) lo = cLo;
                if (cHi < hi) hi = cHi;
                if (lo > hi + 1.0)
                    return false;
                offsetY += ch + stackGap;
            }

            float intLo = Math.Max(minIntTop, (float)Math.Floor(lo));
            float intHi = Math.Min(maxIntTop, (float)Math.Ceiling(hi));
            if (intLo > intHi)
                return false;

            // Tighten endpoints against the exact renderer snapping and float32 tether predicate.
            while (intLo <= intHi && !AreSnappedMembersValidAndTethered(left, intLo, stackW, stackH, tilePt, cardSizes, stackGap, tetherLimit, viewW, viewH))
                intLo += 1f;
            while (intHi >= intLo && !AreSnappedMembersValidAndTethered(left, intHi, stackW, stackH, tilePt, cardSizes, stackGap, tetherLimit, viewW, viewH))
                intHi -= 1f;
            if (intLo > intHi)
                return false;

            topLo = intLo;
            topHi = intHi;
            return true;
        }

        internal static bool TryComputeFeasibleStackLeftRange(
            float top,
            Point2 tilePt,
            IReadOnlyList<Point2> cardSizes,
            float stackGap,
            float tetherLimit,
            float minIntLeft,
            float maxIntLeft,
            float viewW,
            float viewH,
            float stackW,
            float stackH,
            out float leftLo,
            out float leftHi)
        {
            leftLo = minIntLeft;
            leftHi = maxIntLeft;
            if (!IsFinite(top) || !IsFinite(tilePt.X) || !IsFinite(tilePt.Y) ||
                !IsFinite(stackGap) || stackGap < 0f || !IsFinite(tetherLimit) || tetherLimit < 0f ||
                cardSizes == null || cardSizes.Count == 0 || minIntLeft > maxIntLeft ||
                top < ViewportPad - 0.001f || top + stackH > viewH - ViewportPad + 0.001f)
            {
                return false;
            }

            double lo = minIntLeft;
            double hi = maxIntLeft;
            double padTether = (double)tetherLimit + 1e-3;
            double tetherSq = padTether * padTether;
            int memberCount = cardSizes.Count;
            float cursorY = top;
            for (int i = 0; i < memberCount; i++)
            {
                float cw = cardSizes[i].X;
                float ch = cardSizes[i].Y;
                if (!IsFinite(cw) || !IsFinite(ch) || cw <= 0f || ch <= 0f)
                    return false;
                float mt = memberCount > 1 ? (float)Math.Round(cursorY) : top;
                if (mt < ViewportPad - 0.001f || mt + ch > viewH - ViewportPad + 0.001f)
                    return false;
                double dy = 0.0;
                if (tilePt.Y < mt) dy = mt - tilePt.Y;
                else if (tilePt.Y > mt + ch) dy = tilePt.Y - (mt + ch);
                if (dy > padTether)
                    return false;
                double rem = tetherSq - dy * dy;
                double dxMax = rem > 0.0 ? Math.Sqrt(rem) : 0.0;
                double cLo = tilePt.X - dxMax - cw - 0.05;
                double cHi = tilePt.X + dxMax + 0.05;
                if (cLo > lo) lo = cLo;
                if (cHi < hi) hi = cHi;
                if (lo > hi + 1.0)
                    return false;
                cursorY += ch + stackGap;
            }

            float intLo = Math.Max(minIntLeft, (float)Math.Floor(lo));
            float intHi = Math.Min(maxIntLeft, (float)Math.Ceiling(hi));
            if (intLo > intHi)
                return false;

            while (intLo <= intHi && !AreSnappedMembersValidAndTethered(intLo, top, stackW, stackH, tilePt, cardSizes, stackGap, tetherLimit, viewW, viewH))
                intLo += 1f;
            while (intHi >= intLo && !AreSnappedMembersValidAndTethered(intHi, top, stackW, stackH, tilePt, cardSizes, stackGap, tetherLimit, viewW, viewH))
                intHi -= 1f;
            if (intLo > intHi)
                return false;

            leftLo = intLo;
            leftHi = intHi;
            return true;
        }

        private static bool TryComputeDiscreteSlotCenter(
            PlacementSlot slot,
            Point2 tilePt,
            float sideOffset,
            float preferredY,
            float aboveY,
            float belowY,
            float shiftUnitX,
            float shiftUnitY,
            out float cx,
            out float cy)
        {
            cx = 0f;
            cy = 0f;
            switch (slot.Kind)
            {
                case PlacementSlotKind.TightSide:
                    if (slot.ShiftIndex >= 0 && slot.ShiftIndex < LocalTightYShifts.Length)
                    {
                        cx = tilePt.X + slot.Side * sideOffset;
                        cy = preferredY + LocalTightYShifts[slot.ShiftIndex] * shiftUnitY;
                        return true;
                    }
                    break;
                case PlacementSlotKind.Above:
                    if (slot.ShiftIndex >= 0 && slot.ShiftIndex < LocalHorizShifts.Length)
                    {
                        cx = tilePt.X + (slot.Side * LocalHorizShifts[slot.ShiftIndex]) * shiftUnitX;
                        cy = aboveY;
                        return true;
                    }
                    break;
                case PlacementSlotKind.Below:
                    if (slot.ShiftIndex >= 0 && slot.ShiftIndex < LocalHorizShifts.Length)
                    {
                        cx = tilePt.X + (slot.Side * LocalHorizShifts[slot.ShiftIndex]) * shiftUnitX;
                        cy = belowY;
                        return true;
                    }
                    break;
                case PlacementSlotKind.FarSide:
                    if (slot.ShiftIndex >= 0 && slot.ShiftIndex < LocalFarYShifts.Length)
                    {
                        cx = tilePt.X + slot.Side * sideOffset;
                        cy = preferredY + LocalFarYShifts[slot.ShiftIndex] * shiftUnitY;
                        return true;
                    }
                    break;
            }
            return false;
        }

        private static Point2 FindLocalLandingCenterCore(
            Point2 tilePt,
            int preferredSide,
            float w,
            float h,
            float gapPx,
            float sideGapPx,
            float preferredY,
            float maxTetherPx,
            float viewW,
            float viewH,
            IReadOnlyList<LayoutRect> placed,
            IReadOnlyList<LayoutRect> reserved,
            PlacementSlot previousSlot,
            IReadOnlyList<Point2> stackMemberSizes,
            float stackMemberGap,
            out int chosenSide,
            out PlacementSlot chosenSlot,
            out bool hasOverlap,
            IReadOnlyList<LayoutRect> extraReserved = null,
            SnappedPlacementOrigin previousOrigin = default)
        {
            int firstSide = preferredSide < 0 ? -1 : 1;
            chosenSide = firstSide;
            chosenSlot = default;
            if (!IsFinite(tilePt.X) || !IsFinite(tilePt.Y) ||
                !IsFinite(w) || !IsFinite(h) || w <= 0f || h <= 0f ||
                !IsFinite(gapPx) || gapPx < 0f || !IsFinite(sideGapPx) || sideGapPx < 0f ||
                !IsFinite(preferredY) || !IsFinite(maxTetherPx) || maxTetherPx < 0f ||
                !IsFinite(viewW) || !IsFinite(viewH) || viewW <= 0f || viewH <= 0f ||
                !IsFinite(stackMemberGap) || stackMemberGap < 0f)
            {
                hasOverlap = true;
                return default;
            }
            float halfW = w * 0.5f;
            float halfH = h * 0.5f;
            ComputeExactIntViewportBounds(w, h, viewW, viewH, out float minIntLeft, out float maxIntLeft, out float minIntTop, out float maxIntTop);
            int placedCount = placed != null ? placed.Count : 0;
            int reservedCount = reserved != null ? reserved.Count : 0;
            int extraReservedCount = extraReserved != null ? extraReserved.Count : 0;
            float sideOffset = sideGapPx + halfW;
            float vertOffset = Math.Max(14f, Math.Min(20f, sideGapPx)) + halfH;
            float tetherLimit = maxTetherPx;

            if (maxIntLeft < minIntLeft || maxIntTop < minIntTop)
            {
                hasOverlap = true;
                return new Point2(minIntLeft + halfW, minIntTop + halfH);
            }

            float SnapLeft(float cx) => Math.Max(minIntLeft, Math.Min(maxIntLeft, (float)Math.Round(cx - halfW)));
            float SnapTop(float cy) => Math.Max(minIntTop, Math.Min(maxIntTop, (float)Math.Round(cy - halfH)));

            Point2 fallbackCenter = new Point2(SnapLeft(tilePt.X + firstSide * sideOffset) + halfW, SnapTop(preferredY) + halfH);

            bool OverlapsAnySnapped(float l, float t, float extraMargin = 0f)
            {
                float r = l + w;
                float b = t + h;
                float padX = 2f + extraMargin;
                float padY = gapPx + extraMargin;
                for (int i = 0; i < placedCount; i++)
                {
                    var pr = placed[i];
                    if (IsValidFiniteRect(pr) && l < pr.XMax + padX && r > pr.XMin - padX && t < pr.YMax + padY && b > pr.YMin - padY)
                        return true;
                }
                for (int i = 0; i < reservedCount; i++)
                {
                    var rr = reserved[i];
                    if (IsValidFiniteRect(rr) && l < rr.XMax + padX && r > rr.XMin - padX && t < rr.YMax + padY && b > rr.YMin - padY)
                        return true;
                }
                for (int i = 0; i < extraReservedCount; i++)
                {
                    var er = extraReserved[i];
                    if (!IsValidFiniteRect(er)) continue;
                    bool isOwnMarker = extraMargin > 0f &&
                        Math.Abs(er.CenterX - tilePt.X) <= 1f &&
                        Math.Abs(er.CenterY - tilePt.Y) <= 1f;
                    float exPadX = isOwnMarker ? 2f : padX;
                    float exPadY = isOwnMarker ? gapPx : padY;
                    if (l < er.XMax + exPadX && r > er.XMin - exPadX && t < er.YMax + exPadY && b > er.YMin - exPadY)
                        return true;
                }
                return false;
            }

            Point2 accepted = fallbackCenter;
            int acceptedSide = firstSide;
            PlacementSlot acceptedSlot = default;
            bool TryLocalSnapped(float l, float t, int sideTag, PlacementSlot slot)
            {
                if (!AreSnappedMembersValidAndTethered(l, t, w, h, tilePt, stackMemberSizes, stackMemberGap, tetherLimit, viewW, viewH))
                    return false;
                if (OverlapsAnySnapped(l, t))
                    return false;
                accepted = new Point2(l + halfW, t + halfH);
                acceptedSide = sideTag;
                acceptedSlot = slot;
                return true;
            }

            bool TryLocalWithMargin(float cx, float cy, int sideTag, PlacementSlot slot, float extraMargin)
            {
                float rawL = (float)Math.Round(cx - halfW);
                if (rawL < minIntLeft || rawL > maxIntLeft)
                    return false;
                float t = SnapTop(cy);
                if (!AreSnappedMembersValidAndTethered(rawL, t, w, h, tilePt, stackMemberSizes, stackMemberGap, tetherLimit, viewW, viewH))
                    return false;
                if (OverlapsAnySnapped(rawL, t, extraMargin))
                    return false;
                accepted = new Point2(rawL + halfW, t + halfH);
                acceptedSide = sideTag;
                acceptedSlot = slot;
                return true;
            }

            bool TryLocal(float cx, float cy, int sideTag, PlacementSlot slot)
            {
                return TryLocalSnapped(SnapLeft(cx), SnapTop(cy), sideTag, slot);
            }

            float shiftUnitY = h + gapPx;
            float shiftUnitX = w + 6f;
            float aboveY = tilePt.Y - vertOffset;
            float belowY = tilePt.Y + vertOffset;

            // 0) Retain previous accepted semantic slot while still valid & tethered (eliminates 1px obstacle jumps & dense-exit oscillation!),
            //    while releasing stale absolute snapped origins after >2px camera pan and reclaiming far-displaced slots once tight margin opens.
            if (previousSlot.IsValid)
            {
                bool validPrevIdx = TryComputeDiscreteSlotCenter(
                    previousSlot, tilePt, sideOffset, preferredY, aboveY, belowY, shiftUnitX, shiftUnitY,
                    out float prevX, out float prevY);
                bool prevWrongSideClamped = validPrevIdx &&
                    previousSlot.Side != firstSide &&
                    (previousSlot.Kind == PlacementSlotKind.TightSide || previousSlot.Kind == PlacementSlotKind.FarSide) &&
                    (prevX - halfW < minIntLeft - SideHysteresisPx || prevX + halfW > maxIntLeft + w + SideHysteresisPx);

                bool isFarDisplaced = previousSlot.Kind == PlacementSlotKind.FarSide ||
                    ((previousSlot.Kind == PlacementSlotKind.Above || previousSlot.Kind == PlacementSlotKind.Below) && previousSlot.ShiftIndex >= 3);
                if ((isFarDisplaced || prevWrongSideClamped) &&
                    TryLocalWithMargin(tilePt.X + firstSide * sideOffset, preferredY, firstSide, new PlacementSlot(PlacementSlotKind.TightSide, firstSide, 0), DenseExitHysteresisGapPx))
                {
                    chosenSide = acceptedSide;
                    chosenSlot = acceptedSlot;
                    hasOverlap = false;
                    return accepted;
                }
                if (previousSlot.Kind == PlacementSlotKind.TightSide && previousSlot.ShiftIndex != 0 &&
                    TryLocalWithMargin(tilePt.X + previousSlot.Side * sideOffset, preferredY, previousSlot.Side, new PlacementSlot(PlacementSlotKind.TightSide, previousSlot.Side, 0), DenseExitHysteresisGapPx))
                {
                    chosenSide = acceptedSide;
                    chosenSlot = acceptedSlot;
                    hasOverlap = false;
                    return accepted;
                }

                bool hasSnappedPrev = previousOrigin.CanRetainAtAnchor(tilePt);
                bool preferSnappedPrev = hasSnappedPrev &&
                    (!validPrevIdx ||
                     Math.Abs(SnapLeft(prevX) - previousOrigin.Left) > 2f ||
                     Math.Abs(SnapTop(prevY) - previousOrigin.Top) > 2f);
                bool retainedPrev = preferSnappedPrev
                    ? (TryLocalSnapped(previousOrigin.Left, previousOrigin.Top, previousSlot.Side, previousSlot) ||
                       (validPrevIdx && TryLocal(prevX, prevY, previousSlot.Side, previousSlot)))
                    : ((validPrevIdx && TryLocal(prevX, prevY, previousSlot.Side, previousSlot)) ||
                       (hasSnappedPrev &&
                        TryLocalSnapped(previousOrigin.Left, previousOrigin.Top, previousSlot.Side, previousSlot)));
                if (retainedPrev)
                {
                    chosenSide = acceptedSide;
                    chosenSlot = acceptedSlot;
                    hasOverlap = false;
                    return accepted;
                }
            }

            // 1) Preferred side of tile (tight vertical alignment preserves zoom/pan side continuity)
            float prefSideX = tilePt.X + firstSide * sideOffset;
            for (int i = 0; i < LocalTightYShifts.Length; i++)
            {
                if (TryLocal(prefSideX, preferredY + LocalTightYShifts[i] * shiftUnitY, firstSide, new PlacementSlot(PlacementSlotKind.TightSide, firstSide, i)))
                {
                    chosenSide = acceptedSide;
                    chosenSlot = acceptedSlot;
                    hasOverlap = false;
                    return accepted;
                }
            }

            // 2) Opposite side of tile (tightly aligned horizontally before trying vertical displacements)
            int oppSide = -firstSide;
            float oppSideX = tilePt.X + oppSide * sideOffset;
            for (int i = 0; i < LocalTightYShifts.Length; i++)
            {
                if (TryLocal(oppSideX, preferredY + LocalTightYShifts[i] * shiftUnitY, oppSide, new PlacementSlot(PlacementSlotKind.TightSide, oppSide, i)))
                {
                    chosenSide = acceptedSide;
                    chosenSlot = acceptedSlot;
                    hasOverlap = false;
                    return accepted;
                }
            }

            // 3) Directly above or below the tile with tight horizontal nudges
            for (int i = 0; i < LocalHorizShifts.Length; i++)
            {
                if (TryLocal(tilePt.X + (firstSide * LocalHorizShifts[i]) * shiftUnitX, aboveY, firstSide, new PlacementSlot(PlacementSlotKind.Above, firstSide, i)))
                {
                    chosenSide = acceptedSide;
                    chosenSlot = acceptedSlot;
                    hasOverlap = false;
                    return accepted;
                }
            }

            for (int i = 0; i < LocalHorizShifts.Length; i++)
            {
                if (TryLocal(tilePt.X + (firstSide * LocalHorizShifts[i]) * shiftUnitX, belowY, firstSide, new PlacementSlot(PlacementSlotKind.Below, firstSide, i)))
                {
                    chosenSide = acceptedSide;
                    chosenSlot = acceptedSlot;
                    hasOverlap = false;
                    return accepted;
                }
            }

            // 4) Larger still-tethered vertical offsets on preferred side, then opposite side
            for (int i = 0; i < LocalFarYShifts.Length; i++)
            {
                if (TryLocal(prefSideX, preferredY + LocalFarYShifts[i] * shiftUnitY, firstSide, new PlacementSlot(PlacementSlotKind.FarSide, firstSide, i)))
                {
                    chosenSide = acceptedSide;
                    chosenSlot = acceptedSlot;
                    hasOverlap = false;
                    return accepted;
                }
            }
            for (int i = 0; i < LocalFarYShifts.Length; i++)
            {
                if (TryLocal(oppSideX, preferredY + LocalFarYShifts[i] * shiftUnitY, oppSide, new PlacementSlot(PlacementSlotKind.FarSide, oppSide, i)))
                {
                    chosenSide = acceptedSide;
                    chosenSlot = acceptedSlot;
                    hasOverlap = false;
                    return accepted;
                }
            }

            // 5) Exact feasible vertical interval probes for multi-card stacks when discrete shifts step over it
            if (stackMemberSizes != null && stackMemberSizes.Count > 1)
            {
                float prefTop = (float)Math.Round(preferredY - halfH);
                for (int si = 0; si < 2; si++)
                {
                    int sTag = si == 0 ? firstSide : oppSide;
                    float candL = SnapLeft(si == 0 ? prefSideX : oppSideX);
                    if (!TryComputeFeasibleStackTopRange(candL, tilePt, stackMemberSizes, stackMemberGap, tetherLimit, minIntTop, maxIntTop, viewW, viewH, w, h, out float topLo, out float topHi))
                        continue;
                    float clampedPref = Math.Max(topLo, Math.Min(topHi, prefTop));
                    float midTop = (float)Math.Round((topLo + topHi) * 0.5f);
                    var slot = new PlacementSlot(PlacementSlotKind.TightSide, sTag, 0);
                    if (TryLocalSnapped(candL, clampedPref, sTag, slot) ||
                        TryLocalSnapped(candL, midTop, sTag, slot) ||
                        TryLocalSnapped(candL, topLo, sTag, slot) ||
                        TryLocalSnapped(candL, topHi, sTag, slot) ||
                        (topLo + 1f <= topHi && TryLocalSnapped(candL, topLo + 1f, sTag, slot)) ||
                        (topHi - 1f >= topLo && TryLocalSnapped(candL, topHi - 1f, sTag, slot)))
                    {
                        chosenSide = acceptedSide;
                        chosenSlot = acceptedSlot;
                        hasOverlap = false;
                        return accepted;
                    }
                }
            }

            chosenSide = firstSide;
            chosenSlot = default;
            hasOverlap = true;
            return fallbackCenter;
        }

        /// <summary>
        /// Evaluates whether a set of already-placed landing tile groups (computed with the normal
        /// non-hysteresis gap and tether) ALSO satisfies the stricter dense-mode exit margin.
        /// </summary>
        public static bool SatisfiesDenseExitMargin(
            IReadOnlyList<LayoutRect> placedGroups,
            IReadOnlyList<Point2> groupAnchors,
            IReadOnlyList<LayoutRect> preExistingPlaced,
            IReadOnlyList<LayoutRect> reserved,
            float baseGapPx,
            float extraClearancePx,
            float exitMaxTetherPx)
        {
            return SatisfiesDenseExitMargin(
                placedGroups, groupAnchors, preExistingPlaced, reserved,
                baseGapPx, extraClearancePx, exitMaxTetherPx,
                memberRects: null, memberAnchors: null, markerRects: null, groupMarkerIndices: null);
        }

        public static bool SatisfiesDenseExitMargin(
            IReadOnlyList<LayoutRect> placedGroups,
            IReadOnlyList<Point2> groupAnchors,
            IReadOnlyList<LayoutRect> preExistingPlaced,
            IReadOnlyList<LayoutRect> reserved,
            float baseGapPx,
            float extraClearancePx,
            float exitMaxTetherPx,
            IReadOnlyList<LayoutRect> memberRects,
            IReadOnlyList<Point2> memberAnchors,
            IReadOnlyList<LayoutRect> markerRects,
            IReadOnlyList<int> groupMarkerIndices)
        {
            if (placedGroups == null || groupAnchors == null || placedGroups.Count != groupAnchors.Count)
                return false;
            float padX = 2f + Math.Max(0f, extraClearancePx);
            float padY = baseGapPx + Math.Max(0f, extraClearancePx);
            int groupCount = placedGroups.Count;
            int preCount = preExistingPlaced != null ? preExistingPlaced.Count : 0;
            int resCount = reserved != null ? reserved.Count : 0;
            int markerCount = markerRects != null ? markerRects.Count : 0;

            if (memberRects != null && memberAnchors != null && memberRects.Count == memberAnchors.Count)
            {
                for (int m = 0; m < memberRects.Count; m++)
                {
                    var mr = memberRects[m];
                    if (EdgeDistanceToPoint(new Point2(mr.CenterX, mr.CenterY), mr.Width, mr.Height, memberAnchors[m]) > exitMaxTetherPx)
                        return false;
                }
            }

            for (int i = 0; i < groupCount; i++)
            {
                var g = placedGroups[i];
                if (EdgeDistanceToPoint(new Point2(g.CenterX, g.CenterY), g.Width, g.Height, groupAnchors[i]) > exitMaxTetherPx)
                    return false;

                for (int j = i + 1; j < groupCount; j++)
                {
                    var o = placedGroups[j];
                    if (g.XMin < o.XMax + padX && g.XMax > o.XMin - padX &&
                        g.YMin < o.YMax + padY && g.YMax > o.YMin - padY)
                        return false;
                }
                for (int j = 0; j < preCount; j++)
                {
                    var p = preExistingPlaced[j];
                    if (g.XMin < p.XMax + padX && g.XMax > p.XMin - padX &&
                        g.YMin < p.YMax + padY && g.YMax > p.YMin - padY)
                        return false;
                }
                for (int j = 0; j < resCount; j++)
                {
                    var r = reserved[j];
                    if (g.XMin < r.XMax + padX && g.XMax > r.XMin - padX &&
                        g.YMin < r.YMax + padY && g.YMax > r.YMin - padY)
                        return false;
                }
                int ownMarkerIdx = (groupMarkerIndices != null && i < groupMarkerIndices.Count) ? groupMarkerIndices[i] : -1;
                for (int j = 0; j < markerCount; j++)
                {
                    var mk = markerRects[j];
                    // Normal unclamped cards sit 12px clear of their own 16x16 marker (sideGap=20, half=8),
                    // while viewport-clamped cards can graze it at 2px: require 6px X / baseGap+4px Y spare
                    // clearance on own marker so a clamped stack can NEVER oscillate on 1px pan!
                    float mx = j == ownMarkerIdx ? Math.Min(padX, 6f) : padX;
                    float my = j == ownMarkerIdx ? Math.Min(padY, baseGapPx + 4f) : padY;
                    if (g.XMin < mk.XMax + mx && g.XMax > mk.XMin - mx &&
                        g.YMin < mk.YMax + my && g.YMax > mk.YMin - my)
                        return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Places all cards belonging to the same landing tile as ONE rigid vertical stack unit where
        /// EVERY member card stays strictly within <paramref name="maxTetherPx"/> of <paramref name="tilePt"/>.
        /// </summary>
        public static bool PlaceSameTileStackGroup(
            Point2 tilePt,
            int preferredSide,
            IReadOnlyList<Point2> cardSizes,
            float stackGap,
            float cardGap,
            float sideGapPx,
            float card0PrefY,
            float maxTetherPx,
            float viewW,
            float viewH,
            IReadOnlyList<LayoutRect> placed,
            IReadOnlyList<LayoutRect> reserved,
            List<Point2> outCenters,
            out LayoutRect groupBounds,
            out int chosenSide)
        {
            return PlaceSameTileStackGroup(
                tilePt, preferredSide, cardSizes, stackGap, cardGap, sideGapPx, card0PrefY, maxTetherPx,
                viewW, viewH, placed, reserved, previousSlot: default, outCenters, out groupBounds, out chosenSide, out _);
        }

        private static bool ValidateStackInputs(
            Point2 tilePt,
            IReadOnlyList<Point2> cardSizes,
            float stackGap,
            float cardGap,
            float sideGapPx,
            float card0PrefY,
            float maxTetherPx,
            float viewW,
            float viewH,
            out float stackW,
            out float stackH)
        {
            stackW = 0f;
            stackH = 0f;
            if (cardSizes == null || cardSizes.Count == 0 ||
                !IsFinite(tilePt.X) || !IsFinite(tilePt.Y) ||
                !IsFinite(stackGap) || stackGap < 0f ||
                !IsFinite(cardGap) || cardGap < 0f ||
                !IsFinite(sideGapPx) || sideGapPx < 0f ||
                !IsFinite(card0PrefY) ||
                !IsFinite(maxTetherPx) || maxTetherPx < 0f ||
                !IsFinite(viewW) || !IsFinite(viewH) || viewW <= 0f || viewH <= 0f)
            {
                return false;
            }
            for (int i = 0; i < cardSizes.Count; i++)
            {
                float cw = cardSizes[i].X;
                float ch = cardSizes[i].Y;
                if (!IsFinite(cw) || !IsFinite(ch) || cw <= 0f || ch <= 0f)
                    return false;
                if (cw > stackW) stackW = cw;
                stackH += ch;
                if (i > 0) stackH += stackGap;
            }
            return IsFinite(stackW) && IsFinite(stackH) && stackW > 0f && stackH > 0f;
        }

        private static bool PlaceSameTileStackGroupInternal(
            Point2 tilePt,
            int preferredSide,
            IReadOnlyList<Point2> cardSizes,
            float stackGap,
            float cardGap,
            float sideGapPx,
            float card0PrefY,
            float maxTetherPx,
            float viewW,
            float viewH,
            IReadOnlyList<LayoutRect> placed,
            IReadOnlyList<LayoutRect> reserved,
            IReadOnlyList<LayoutRect> extraReserved,
            PlacementSlot previousSlot,
            List<Point2> outCenters,
            out LayoutRect groupBounds,
            out int chosenSide,
            out PlacementSlot chosenSlot,
            SnappedPlacementOrigin previousOrigin = default)
        {
            outCenters?.Clear();
            groupBounds = default;
            chosenSide = preferredSide < 0 ? -1 : 1;
            chosenSlot = default;
            if (outCenters == null || !ValidateStackInputs(
                tilePt, cardSizes, stackGap, cardGap, sideGapPx, card0PrefY, maxTetherPx, viewW, viewH,
                out float stackW, out float stackH))
            {
                return false;
            }

            float groupPrefY = card0PrefY - cardSizes[0].Y * 0.5f + stackH * 0.5f;
            var groupCenter = FindLocalLandingCenterCore(
                tilePt, preferredSide, stackW, stackH, cardGap, sideGapPx, groupPrefY, maxTetherPx,
                viewW, viewH, placed, reserved, previousSlot, cardSizes, stackGap,
                out chosenSide, out chosenSlot, out bool hasOverlap, extraReserved, previousOrigin);
            if (hasOverlap)
                return false;

            float groupLeft = (float)Math.Round(groupCenter.X - stackW * 0.5f);
            float groupTop = (float)Math.Round(groupCenter.Y - stackH * 0.5f);
            if (!AreSnappedMembersValidAndTethered(groupLeft, groupTop, stackW, stackH, tilePt, cardSizes, stackGap, maxTetherPx, viewW, viewH))
                return false;

            float cursorY = groupTop;
            float maxBottom = groupTop + stackH;
            for (int i = 0; i < cardSizes.Count; i++)
            {
                float cw = cardSizes[i].X;
                float ch = cardSizes[i].Y;
                float cardTop = (float)Math.Round(cursorY);
                if (cardTop + ch > maxBottom) maxBottom = cardTop + ch;
                outCenters.Add(new Point2(groupLeft + cw * 0.5f, cardTop + ch * 0.5f));
                cursorY += ch + stackGap;
            }
            groupBounds = new LayoutRect(groupLeft, groupTop, stackW, maxBottom - groupTop);
            return true;
        }

        public static bool PlaceSameTileStackGroup(
            Point2 tilePt,
            int preferredSide,
            IReadOnlyList<Point2> cardSizes,
            float stackGap,
            float cardGap,
            float sideGapPx,
            float card0PrefY,
            float maxTetherPx,
            float viewW,
            float viewH,
            IReadOnlyList<LayoutRect> placed,
            IReadOnlyList<LayoutRect> reserved,
            PlacementSlot previousSlot,
            List<Point2> outCenters,
            out LayoutRect groupBounds,
            out int chosenSide,
            out PlacementSlot chosenSlot)
        {
            return PlaceSameTileStackGroupInternal(
                tilePt, preferredSide, cardSizes, stackGap, cardGap, sideGapPx, card0PrefY, maxTetherPx,
                viewW, viewH, placed, reserved, extraReserved: null, previousSlot, outCenters, out groupBounds, out chosenSide, out chosenSlot);
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatInt32
        {
            [FieldOffset(0)] public float F;
            [FieldOffset(0)] public int I;
        }

        private static uint FloatHashBits(float v)
        {
            var u = new FloatInt32 { F = v == 0f ? 0f : v };
            return unchecked((uint)u.I);
        }

        private static void MixHash64(ref ulong h, ulong v)
        {
            h ^= v;
            h *= 1099511628211UL;
        }

        private static void MixRectArrayHash64(ref ulong h, LayoutRect[] arr, int count)
        {
            MixHash64(ref h, (ulong)count);
            for (int i = 0; i < count; i++)
            {
                var r = arr[i];
                MixHash64(ref h, FloatHashBits(r.X));
                MixHash64(ref h, FloatHashBits(r.Y));
                MixHash64(ref h, FloatHashBits(r.Width));
                MixHash64(ref h, FloatHashBits(r.Height));
            }
        }

        private static bool RectArraysEqual(LayoutRect[] a, int countA, LayoutRect[] b, int countB)
        {
            if (countA != countB) return false;
            for (int i = 0; i < countA; i++)
            {
                var ra = a[i];
                var rb = b[i];
                if (ra.X != rb.X || ra.Y != rb.Y || ra.Width != rb.Width || ra.Height != rb.Height)
                    return false;
            }
            return true;
        }

        private static void EnsureRectCapacity(ref LayoutRect[] arr, int needed)
        {
            if (arr.Length >= needed) return;
            int cap = arr.Length == 0 ? 16 : arr.Length;
            while (cap < needed) cap *= 2;
            Array.Resize(ref arr, cap);
        }

        private static void EnsurePointCapacity(ref Point2[] arr, int needed)
        {
            if (arr.Length >= needed) return;
            int cap = arr.Length == 0 ? 8 : arr.Length;
            while (cap < needed) cap *= 2;
            arr = new Point2[cap];
        }

        internal sealed class StampedIntSet
        {
            private int[] _keys = new int[256];
            private int[] _stamps = new int[256];
            private int _mask = 255;
            private int _stamp = 1;
            private int _count;

            public void Reset()
            {
                if (++_stamp == 0)
                {
                    Array.Clear(_stamps, 0, _stamps.Length);
                    _stamp = 1;
                }
                _count = 0;
            }

            public bool TryAdd(int key)
            {
                if ((_count + 1) * 2 > _keys.Length)
                    Grow();
                int idx = Hash(key) & _mask;
                int stamp = _stamp;
                while (_stamps[idx] == stamp)
                {
                    if (_keys[idx] == key) return false;
                    idx = (idx + 1) & _mask;
                }
                _stamps[idx] = stamp;
                _keys[idx] = key;
                _count++;
                return true;
            }

            private static int Hash(int key)
            {
                uint x = unchecked((uint)key * 2654435761u);
                return unchecked((int)(x ^ (x >> 16)));
            }

            private void Grow()
            {
                int newLen = _keys.Length * 2;
                int newMask = newLen - 1;
                var newKeys = new int[newLen];
                var newStamps = new int[newLen];
                int stamp = _stamp;
                for (int i = 0; i < _keys.Length; i++)
                {
                    if (_stamps[i] != stamp) continue;
                    int k = _keys[i];
                    int idx = Hash(k) & newMask;
                    while (newStamps[idx] == 1)
                        idx = (idx + 1) & newMask;
                    newStamps[idx] = 1;
                    newKeys[idx] = k;
                }
                _keys = newKeys;
                _stamps = newStamps;
                _mask = newMask;
                _stamp = 1;
            }
        }

        private sealed class BestEffortCacheEntry
        {
            public bool Occupied;
            public ulong Hash;
            public long Stamp;
            public float TileX, TileY, StackGap, CardGap, SideGapPx, Card0PrefY, MaxTetherPx, ViewW, ViewH;
            public int FirstSide;
            public bool PrevValid, PrevHasSnapped, PrevHasAnchor, PrevIsEdgeGrazing;
            public PlacementSlotKind PrevKind;
            public int PrevSide, PrevShiftIndex;
            public float PrevSnappedLeft, PrevSnappedTop, PrevAnchorX, PrevAnchorY;
            public int CardCount, ControlCount, MarkerCount, PlacedCount;
            public Point2[] CardSizes = Array.Empty<Point2>();
            public LayoutRect[] Controls = Array.Empty<LayoutRect>();
            public LayoutRect[] Markers = Array.Empty<LayoutRect>();
            public LayoutRect[] Placed = Array.Empty<LayoutRect>();
            public bool Result, HadOverlap;
            public int ChosenSide;
            public PlacementSlot ChosenSlot;
            public SnappedPlacementOrigin ChosenOrigin;
            public LayoutRect GroupBounds;
            public Point2[] OutCenters = Array.Empty<Point2>();

            public bool Matches(
                ulong hash, Point2 tilePt, int firstSide, float stackGap, float cardGap, float sideGapPx,
                float card0PrefY, float maxTetherPx, float viewW, float viewH, PlacementSlot prev,
                SnappedPlacementOrigin prevOrigin,
                BestEffortSearchScratch s)
            {
                if (!Occupied || Hash != hash ||
                    FirstSide != firstSide || CardCount != s.CardCount ||
                    ControlCount != s.NearControlCount || MarkerCount != s.NearMarkerCount || PlacedCount != s.NearPlacedCount ||
                    TileX != tilePt.X || TileY != tilePt.Y ||
                    StackGap != stackGap || CardGap != cardGap || SideGapPx != sideGapPx ||
                    Card0PrefY != card0PrefY || MaxTetherPx != maxTetherPx ||
                    ViewW != viewW || ViewH != viewH ||
                    PrevValid != prev.IsValid)
                {
                    return false;
                }
                if (PrevValid)
                {
                    if (PrevKind != prev.Kind || PrevSide != prev.Side || PrevShiftIndex != prev.ShiftIndex ||
                        PrevHasSnapped != prevOrigin.HasValue)
                        return false;
                    if (PrevHasSnapped &&
                        (PrevSnappedLeft != prevOrigin.Left || PrevSnappedTop != prevOrigin.Top ||
                         PrevHasAnchor != prevOrigin.HasAnchor || PrevIsEdgeGrazing != prevOrigin.IsEdgeGrazing ||
                         (PrevHasAnchor && (PrevAnchorX != prevOrigin.AnchorX || PrevAnchorY != prevOrigin.AnchorY))))
                        return false;
                }
                for (int i = 0; i < CardCount; i++)
                {
                    if (CardSizes[i].X != s.CardSizesBuf[i].X || CardSizes[i].Y != s.CardSizesBuf[i].Y)
                        return false;
                }
                return RectArraysEqual(Controls, ControlCount, s.NearControls, s.NearControlCount) &&
                       RectArraysEqual(Markers, MarkerCount, s.NearMarkers, s.NearMarkerCount) &&
                       RectArraysEqual(Placed, PlacedCount, s.NearPlaced, s.NearPlacedCount);
            }

            public void Store(
                ulong hash, long stamp, Point2 tilePt, int firstSide, float stackGap, float cardGap, float sideGapPx,
                float card0PrefY, float maxTetherPx, float viewW, float viewH, PlacementSlot prev,
                SnappedPlacementOrigin prevOrigin,
                BestEffortSearchScratch s, bool result, bool hadOverlap, int chosenSide,
                PlacementSlot chosenSlot, SnappedPlacementOrigin chosenOrigin, LayoutRect groupBounds, List<Point2> outCenters)
            {
                Occupied = true;
                Hash = hash;
                Stamp = stamp;
                TileX = tilePt.X; TileY = tilePt.Y;
                FirstSide = firstSide;
                StackGap = stackGap; CardGap = cardGap; SideGapPx = sideGapPx;
                Card0PrefY = card0PrefY; MaxTetherPx = maxTetherPx;
                ViewW = viewW; ViewH = viewH;
                PrevValid = prev.IsValid;
                PrevKind = prev.Kind; PrevSide = prev.Side; PrevShiftIndex = prev.ShiftIndex;
                PrevHasSnapped = prev.IsValid && prevOrigin.HasValue;
                PrevSnappedLeft = PrevHasSnapped ? prevOrigin.Left : 0f;
                PrevSnappedTop = PrevHasSnapped ? prevOrigin.Top : 0f;
                PrevHasAnchor = PrevHasSnapped && prevOrigin.HasAnchor;
                PrevAnchorX = PrevHasAnchor ? prevOrigin.AnchorX : 0f;
                PrevAnchorY = PrevHasAnchor ? prevOrigin.AnchorY : 0f;
                PrevIsEdgeGrazing = PrevHasSnapped && prevOrigin.IsEdgeGrazing;
                CardCount = s.CardCount;
                EnsurePointCapacity(ref CardSizes, CardCount);
                Array.Copy(s.CardSizesBuf, 0, CardSizes, 0, CardCount);
                ControlCount = s.NearControlCount;
                EnsureRectCapacity(ref Controls, ControlCount);
                if (ControlCount > 0) Array.Copy(s.NearControls, 0, Controls, 0, ControlCount);
                MarkerCount = s.NearMarkerCount;
                EnsureRectCapacity(ref Markers, MarkerCount);
                if (MarkerCount > 0) Array.Copy(s.NearMarkers, 0, Markers, 0, MarkerCount);
                PlacedCount = s.NearPlacedCount;
                EnsureRectCapacity(ref Placed, PlacedCount);
                if (PlacedCount > 0) Array.Copy(s.NearPlaced, 0, Placed, 0, PlacedCount);
                Result = result;
                HadOverlap = hadOverlap;
                ChosenSide = chosenSide;
                ChosenSlot = chosenSlot;
                ChosenOrigin = chosenOrigin;
                GroupBounds = groupBounds;
                if (result && outCenters != null)
                {
                    EnsurePointCapacity(ref OutCenters, CardCount);
                    for (int i = 0; i < CardCount; i++) OutCenters[i] = outCenters[i];
                }
            }
        }

        private sealed class BestEffortSearchScratch
        {
            public const int CacheSetCount = 128;
            public const int CacheSetMask = CacheSetCount - 1;
            public const int MaxCachedNearbyRects = 512;
            public const int MaxCachedCards = 64;

            public Point2[] CardSizesBuf = new Point2[16];
            public float[] UniqueWidthsBuf = new float[16];
            public float[] MemberOffsetsY = new float[16];
            public int CardCount;
            public int UniqueWidthCount;
            public bool HasIntegerOffsets;

            public LayoutRect[] NearControls = new LayoutRect[16];
            public LayoutRect[] NearMarkers = new LayoutRect[32];
            public LayoutRect[] NearPlaced = new LayoutRect[64];
            public int NearControlCount;
            public int NearMarkerCount;
            public int NearPlacedCount;

            public LayoutRect[] ColControls = new LayoutRect[16];
            public LayoutRect[] ColMarkers = new LayoutRect[32];
            public LayoutRect[] ColPlaced = new LayoutRect[64];
            public int ColControlCount;
            public int ColMarkerCount;
            public int ColPlacedCount;

            public readonly StampedIntSet ProbedCols = new StampedIntSet();
            public readonly StampedIntSet ProbedColRows = new StampedIntSet();
            public readonly StampedIntSet ProbedExtremeRows = new StampedIntSet();

            public readonly BestEffortCacheEntry[] Cache = new BestEffortCacheEntry[CacheSetCount * 2];
            public long CacheClock;
        }

        [ThreadStatic]
        private static BestEffortSearchScratch t_bestEffortScratch;

        private static BestEffortSearchScratch GetBestEffortScratch()
            => t_bestEffortScratch ?? (t_bestEffortScratch = new BestEffortSearchScratch());

        private static int FilterNearbyRects(
            IReadOnlyList<LayoutRect> src,
            int srcCount,
            float minX,
            float maxX,
            float minY,
            float maxY,
            ref LayoutRect[] dst)
        {
            if (src == null || srcCount <= 0) return 0;
            int count = 0;
            for (int i = 0; i < srcCount; i++)
            {
                var rr = src[i];
                if (!IsValidFiniteRect(rr) ||
                    rr.XMax < minX || rr.XMin > maxX ||
                    rr.YMax < minY || rr.YMin > maxY)
                {
                    continue;
                }
                if (count >= dst.Length)
                    EnsureRectCapacity(ref dst, count + 1);
                dst[count++] = rr;
            }
            return count;
        }

        private static int FilterColumnRects(
            LayoutRect[] src,
            int srcCount,
            float colMinX,
            float colMaxX,
            ref LayoutRect[] dst)
        {
            if (srcCount <= 0) return 0;
            int count = 0;
            for (int i = 0; i < srcCount; i++)
            {
                var rr = src[i];
                if (rr.XMax <= colMinX || rr.XMin >= colMaxX)
                    continue;
                if (count >= dst.Length)
                    EnsureRectCapacity(ref dst, count + 1);
                dst[count++] = rr;
            }
            return count;
        }

        private static double SumMemberOverlapArrayBounded(
            float l,
            float t,
            Point2[] sizes,
            float[] offsetsY,
            int cardCount,
            bool intOffsets,
            LayoutRect[] rects,
            int rectCount,
            double abortAbove)
        {
            if (rectCount <= 0) return 0.0;
            double total = 0.0;
            if (cardCount == 1)
            {
                float r = l + sizes[0].X;
                float b = t + sizes[0].Y;
                for (int i = 0; i < rectCount; i++)
                {
                    var o = rects[i];
                    float ox = Math.Min(r, o.XMax) - Math.Max(l, o.XMin);
                    if (ox <= 0f) continue;
                    float oy = Math.Min(b, o.YMax) - Math.Max(t, o.YMin);
                    if (oy <= 0f) continue;
                    total += (double)ox * oy;
                    if (total > abortAbove) return total;
                }
                return total;
            }
            for (int m = 0; m < cardCount; m++)
            {
                float r = l + sizes[m].X;
                float mt = intOffsets ? t + offsetsY[m] : (float)Math.Round(t + offsetsY[m]);
                float mb = mt + sizes[m].Y;
                for (int i = 0; i < rectCount; i++)
                {
                    var o = rects[i];
                    float ox = Math.Min(r, o.XMax) - Math.Max(l, o.XMin);
                    if (ox <= 0f) continue;
                    float oy = Math.Min(mb, o.YMax) - Math.Max(mt, o.YMin);
                    if (oy <= 0f) continue;
                    total += (double)ox * oy;
                    if (total > abortAbove) return total;
                }
            }
            return total;
        }

        private static bool HasAnyPaddedMemberOverlapArray(
            float l,
            float t,
            Point2[] sizes,
            float[] offsetsY,
            int cardCount,
            bool intOffsets,
            float padX,
            float padY,
            LayoutRect[] rects,
            int rectCount)
        {
            if (rectCount <= 0) return false;
            for (int m = 0; m < cardCount; m++)
            {
                float r = l + sizes[m].X;
                float mt = (cardCount == 1 || intOffsets) ? t + offsetsY[m] : (float)Math.Round(t + offsetsY[m]);
                float mb = mt + sizes[m].Y;
                for (int i = 0; i < rectCount; i++)
                {
                    var o = rects[i];
                    if (l < o.XMax + padX && r > o.XMin - padX &&
                        mt < o.YMax + padY && mb > o.YMin - padY)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static ulong ComputeBestEffortCacheHash(
            Point2 tilePt, int firstSide, float stackGap, float cardGap, float sideGapPx,
            float card0PrefY, float maxTetherPx, float viewW, float viewH,
            PlacementSlot prev, SnappedPlacementOrigin prevOrigin, BestEffortSearchScratch s)
        {
            ulong h = 14695981039346656037UL;
            MixHash64(ref h, FloatHashBits(tilePt.X));
            MixHash64(ref h, FloatHashBits(tilePt.Y));
            MixHash64(ref h, unchecked((ulong)firstSide));
            MixHash64(ref h, FloatHashBits(stackGap));
            MixHash64(ref h, FloatHashBits(cardGap));
            MixHash64(ref h, FloatHashBits(sideGapPx));
            MixHash64(ref h, FloatHashBits(card0PrefY));
            MixHash64(ref h, FloatHashBits(maxTetherPx));
            MixHash64(ref h, FloatHashBits(viewW));
            MixHash64(ref h, FloatHashBits(viewH));
            MixHash64(ref h, prev.IsValid ? 1UL : 0UL);
            if (prev.IsValid)
            {
                MixHash64(ref h, (ulong)prev.Kind);
                MixHash64(ref h, unchecked((ulong)prev.Side));
                MixHash64(ref h, unchecked((ulong)prev.ShiftIndex));
                MixHash64(ref h, prevOrigin.HasValue ? 1UL : 0UL);
                if (prevOrigin.HasValue)
                {
                    MixHash64(ref h, FloatHashBits(prevOrigin.Left));
                    MixHash64(ref h, FloatHashBits(prevOrigin.Top));
                    MixHash64(ref h, (prevOrigin.HasAnchor ? 2UL : 0UL) | (prevOrigin.IsEdgeGrazing ? 1UL : 0UL));
                    if (prevOrigin.HasAnchor)
                    {
                        MixHash64(ref h, FloatHashBits(prevOrigin.AnchorX));
                        MixHash64(ref h, FloatHashBits(prevOrigin.AnchorY));
                    }
                }
            }
            MixHash64(ref h, (ulong)s.CardCount);
            for (int i = 0; i < s.CardCount; i++)
            {
                MixHash64(ref h, FloatHashBits(s.CardSizesBuf[i].X));
                MixHash64(ref h, FloatHashBits(s.CardSizesBuf[i].Y));
            }
            MixRectArrayHash64(ref h, s.NearControls, s.NearControlCount);
            MixRectArrayHash64(ref h, s.NearMarkers, s.NearMarkerCount);
            MixRectArrayHash64(ref h, s.NearPlaced, s.NearPlacedCount);
            // SplitMix64 avalanche finalizer so integer-valued IEEE-754 floats spread uniformly across low set-index bits (Astra R15 M1).
            h ^= h >> 33;
            h *= 0xff51afd7ed558ccdUL;
            h ^= h >> 33;
            h *= 0xc4ceb9fe1a85ec53UL;
            h ^= h >> 33;
            return h;
        }

        /// <summary>
        /// Places a same-tile card stack strictly beside its own tile, never triggering global side-legend consolidation.
        /// Prefers a zero-overlap tethered placement via <see cref="PlaceSameTileStackGroup"/>; when crowded boards leave
        /// no overlap-free local slot, picks the minimum-overlap tethered local candidate (preserving <paramref name="previousSlot"/>
        /// stickiness against 1px zoom/pan jitter) and clamps inside the viewport.
        /// </summary>
        public static bool PlaceSameTileStackGroupBestEffort(
            Point2 tilePt,
            int preferredSide,
            IReadOnlyList<Point2> cardSizes,
            float stackGap,
            float cardGap,
            float sideGapPx,
            float card0PrefY,
            float maxTetherPx,
            float viewW,
            float viewH,
            IReadOnlyList<LayoutRect> placed,
            IReadOnlyList<LayoutRect> reserved,
            PlacementSlot previousSlot,
            List<Point2> outCenters,
            out LayoutRect groupBounds,
            out int chosenSide,
            out PlacementSlot chosenSlot,
            out bool hadOverlap)
        {
            return PlaceSameTileStackGroupBestEffort(
                tilePt, preferredSide, cardSizes, stackGap, cardGap, sideGapPx, card0PrefY, maxTetherPx,
                viewW, viewH, placed, reservedControls: reserved, markerRects: null, previousSlot,
                outCenters, out groupBounds, out chosenSide, out chosenSlot, out hadOverlap);
        }

        /// <summary>
        /// Places a same-tile card stack strictly within viewport bounds and <paramref name="maxTetherPx"/>,
        /// scoring exact integer-snapped coordinates and ranking <paramref name="reservedControls"/> overlap
        /// strictly ahead of <paramref name="markerRects"/> overlap, ahead of <paramref name="placed"/> card overlap.
        /// Returns <c>false</c> if inputs are non-finite or no tethered in-bounds integer slot exists for the full stack.
        /// </summary>
        public static bool PlaceSameTileStackGroupBestEffort(
            Point2 tilePt,
            int preferredSide,
            IReadOnlyList<Point2> cardSizes,
            float stackGap,
            float cardGap,
            float sideGapPx,
            float card0PrefY,
            float maxTetherPx,
            float viewW,
            float viewH,
            IReadOnlyList<LayoutRect> placed,
            IReadOnlyList<LayoutRect> reservedControls,
            IReadOnlyList<LayoutRect> markerRects,
            PlacementSlot previousSlot,
            List<Point2> outCenters,
            out LayoutRect groupBounds,
            out int chosenSide,
            out PlacementSlot chosenSlot,
            out bool hadOverlap)
        {
            return PlaceSameTileStackGroupBestEffort(
                tilePt, preferredSide, cardSizes, stackGap, cardGap, sideGapPx, card0PrefY, maxTetherPx,
                viewW, viewH, placed, reservedControls, markerRects, previousSlot, previousOrigin: default,
                outCenters, out groupBounds, out chosenSide, out chosenSlot, out _, out hadOverlap);
        }

        internal static bool PlaceSameTileStackGroupBestEffort(
            Point2 tilePt,
            int preferredSide,
            IReadOnlyList<Point2> cardSizes,
            float stackGap,
            float cardGap,
            float sideGapPx,
            float card0PrefY,
            float maxTetherPx,
            float viewW,
            float viewH,
            IReadOnlyList<LayoutRect> placed,
            IReadOnlyList<LayoutRect> reservedControls,
            IReadOnlyList<LayoutRect> markerRects,
            PlacementSlot previousSlot,
            SnappedPlacementOrigin previousOrigin,
            List<Point2> outCenters,
            out LayoutRect groupBounds,
            out int chosenSide,
            out PlacementSlot chosenSlot,
            out SnappedPlacementOrigin chosenOrigin,
            out bool hadOverlap)
        {
            outCenters?.Clear();
            groupBounds = default;
            int firstSide = preferredSide < 0 ? -1 : 1;
            chosenSide = firstSide;
            chosenSlot = default;
            chosenOrigin = default;
            hadOverlap = true;
            if (!previousSlot.IsValid || !previousOrigin.CanRetainAtAnchor(tilePt))
                previousOrigin = default;
            if (outCenters == null || !ValidateStackInputs(
                tilePt, cardSizes, stackGap, cardGap, sideGapPx, card0PrefY, maxTetherPx, viewW, viewH,
                out float stackW, out float stackH))
            {
                return false;
            }

            int placedCount = placed != null ? placed.Count : 0;
            int controlCount = reservedControls != null ? reservedControls.Count : 0;
            int markerCount = markerRects != null ? markerRects.Count : 0;
            int cardCount = cardSizes.Count;

            ComputeExactIntViewportBounds(stackW, stackH, viewW, viewH, out float minIntLeft, out float maxIntLeft, out float minIntTop, out float maxIntTop);
            if (maxIntLeft < minIntLeft || maxIntTop < minIntTop)
                return false;

            // Populate thread-static scratch & reject mathematically untetherable stacks in O(K) before probing (Astra R12 H1).
            var scratch = GetBestEffortScratch();
            scratch.CardCount = cardCount;
            if (scratch.CardSizesBuf.Length < cardCount)
                EnsurePointCapacity(ref scratch.CardSizesBuf, cardCount);
            if (scratch.UniqueWidthsBuf.Length < cardCount)
                scratch.UniqueWidthsBuf = new float[scratch.CardSizesBuf.Length];
            if (scratch.MemberOffsetsY.Length < cardCount)
                scratch.MemberOffsetsY = new float[scratch.CardSizesBuf.Length];

            float minCw = float.PositiveInfinity;
            float offCursor = 0f;
            bool intOffsets = true;
            int uniqWCount = 0;
            for (int m = 0; m < cardCount; m++)
            {
                var sz = cardSizes[m];
                scratch.CardSizesBuf[m] = sz;
                scratch.MemberOffsetsY[m] = offCursor;
                if (m > 0 && offCursor != (float)Math.Floor(offCursor))
                    intOffsets = false;
                if (sz.X < minCw) minCw = sz.X;
                bool dupW = false;
                for (int u = 0; u < uniqWCount; u++)
                {
                    if (Math.Abs(scratch.UniqueWidthsBuf[u] - sz.X) < 0.001f) { dupW = true; break; }
                }
                if (!dupW) scratch.UniqueWidthsBuf[uniqWCount++] = sz.X;
                offCursor += sz.Y + stackGap;
            }
            scratch.UniqueWidthCount = uniqWCount;
            scratch.HasIntegerOffsets = intOffsets;

            float tetherLimit = maxTetherPx;
            float h0 = scratch.CardSizesBuf[0].Y;
            float offLast = scratch.MemberOffsetsY[cardCount - 1];
            float feasMinL = Math.Max(minIntLeft, (float)Math.Floor(tilePt.X - tetherLimit - minCw - 1f));
            float feasMaxL = Math.Min(maxIntLeft, (float)Math.Ceiling(tilePt.X + tetherLimit + 1f));
            float feasMinT = Math.Max(minIntTop, (float)Math.Floor(tilePt.Y - tetherLimit - h0 - 1f));
            float feasMaxT = Math.Min(maxIntTop, (float)Math.Ceiling(tilePt.Y + tetherLimit - offLast + 1f));
            if (feasMinL > feasMaxL || feasMinT > feasMaxT)
                return false;

            float padEnvX = 4f;
            float padEnvY = cardGap + 4f;
            float nearMinX = feasMinL - padEnvX;
            float nearMaxX = feasMaxL + stackW + padEnvX;
            float nearMinY = feasMinT - padEnvY;
            float nearMaxY = feasMaxT + stackH + padEnvY;
            scratch.NearControlCount = FilterNearbyRects(reservedControls, controlCount, nearMinX, nearMaxX, nearMinY, nearMaxY, ref scratch.NearControls);
            scratch.NearMarkerCount = FilterNearbyRects(markerRects, markerCount, nearMinX, nearMaxX, nearMinY, nearMaxY, ref scratch.NearMarkers);
            scratch.NearPlacedCount = FilterNearbyRects(placed, placedCount, nearMinX, nearMaxX, nearMinY, nearMaxY, ref scratch.NearPlaced);

            int totalNear = scratch.NearControlCount + scratch.NearMarkerCount + scratch.NearPlacedCount;
            bool canCache = cardCount <= BestEffortSearchScratch.MaxCachedCards &&
                            totalNear <= BestEffortSearchScratch.MaxCachedNearbyRects;
            ulong cacheHash = 0UL;
            int cacheSetBase = 0;
            if (canCache)
            {
                cacheHash = ComputeBestEffortCacheHash(
                    tilePt, firstSide, stackGap, cardGap, sideGapPx, card0PrefY, maxTetherPx, viewW, viewH, previousSlot, previousOrigin, scratch);
                cacheSetBase = (int)(cacheHash & BestEffortSearchScratch.CacheSetMask) * 2;
                for (int w = 0; w < 2; w++)
                {
                    var ce = scratch.Cache[cacheSetBase + w];
                    if (ce != null && ce.Matches(
                        cacheHash, tilePt, firstSide, stackGap, cardGap, sideGapPx, card0PrefY, maxTetherPx, viewW, viewH, previousSlot, previousOrigin, scratch))
                    {
                        ce.Stamp = ++scratch.CacheClock;
                        if (!ce.Result) return false;
                        for (int i = 0; i < cardCount; i++) outCenters.Add(ce.OutCenters[i]);
                        groupBounds = ce.GroupBounds;
                        chosenSide = ce.ChosenSide;
                        chosenSlot = ce.ChosenSlot;
                        chosenOrigin = ce.ChosenOrigin;
                        hadOverlap = ce.HadOverlap;
                        return true;
                    }
                }
            }

            void StoreInCache(bool res, bool ov, int cSide, PlacementSlot cSlot, SnappedPlacementOrigin cOrigin, LayoutRect gBounds)
            {
                if (!canCache) return;
                var e0 = scratch.Cache[cacheSetBase];
                var e1 = scratch.Cache[cacheSetBase + 1];
                int idx;
                if (e0 == null)
                {
                    e0 = new BestEffortCacheEntry();
                    scratch.Cache[cacheSetBase] = e0;
                    idx = cacheSetBase;
                }
                else if (e1 == null)
                {
                    e1 = new BestEffortCacheEntry();
                    scratch.Cache[cacheSetBase + 1] = e1;
                    idx = cacheSetBase + 1;
                }
                else
                {
                    idx = e0.Stamp <= e1.Stamp ? cacheSetBase : cacheSetBase + 1;
                }
                scratch.Cache[idx].Store(
                    cacheHash, ++scratch.CacheClock, tilePt, firstSide, stackGap, cardGap, sideGapPx,
                    card0PrefY, maxTetherPx, viewW, viewH, previousSlot, previousOrigin, scratch,
                    res, ov, cSide, cSlot, cOrigin, gBounds, outCenters);
            }

            var nearControls = scratch.NearControls;
            int nearCtrlCnt = scratch.NearControlCount;
            var nearMarkers = scratch.NearMarkers;
            int nearMrkCnt = scratch.NearMarkerCount;
            var nearPlaced = scratch.NearPlaced;
            int nearPlcCnt = scratch.NearPlacedCount;
            var sizesBuf = scratch.CardSizesBuf;
            var offsetsY = scratch.MemberOffsetsY;

            float halfW = stackW * 0.5f;
            float halfH = stackH * 0.5f;
            float sideOffset = sideGapPx + halfW;
            float vertOffset = Math.Max(14f, Math.Min(20f, sideGapPx)) + halfH;
            float groupPrefY = card0PrefY - sizesBuf[0].Y * 0.5f + halfH;
            float prefTop = (float)Math.Round(groupPrefY - halfH);
            float shiftUnitY = stackH + cardGap;
            float shiftUnitX = stackW + 6f;
            float aboveY = tilePt.Y - vertOffset;
            float belowY = tilePt.Y + vertOffset;

            float SnapLeft(float cx) => Math.Max(minIntLeft, Math.Min(maxIntLeft, (float)Math.Round(cx - halfW)));
            float SnapTop(float cy) => Math.Max(minIntTop, Math.Min(maxIntTop, (float)Math.Round(cy - halfH)));

            bool IsAtDiscreteSlot(PlacementSlot slot, float left, float top)
            {
                return slot.IsValid &&
                       TryComputeDiscreteSlotCenter(slot, tilePt, sideOffset, groupPrefY, aboveY, belowY, shiftUnitX, shiftUnitY, out float sx, out float sy) &&
                       Math.Abs(SnapLeft(sx) - left) <= 0.5f &&
                       Math.Abs(SnapTop(sy) - top) <= 0.5f;
            }

            if (PlaceSameTileStackGroupInternal(
                tilePt, preferredSide, cardSizes, stackGap, cardGap, sideGapPx, card0PrefY, maxTetherPx,
                viewW, viewH, placed, reservedControls, markerRects, previousSlot,
                outCenters, out groupBounds, out chosenSide, out chosenSlot, previousOrigin))
            {
                bool fastGrazing = !IsAtDiscreteSlot(chosenSlot, groupBounds.XMin, groupBounds.YMin);
                chosenOrigin = previousOrigin.WithRetainedOrigin(groupBounds.XMin, groupBounds.YMin, tilePt, fastGrazing);
                bool reclaimedTight = chosenSlot.Kind == PlacementSlotKind.TightSide && chosenSlot.ShiftIndex == 0 &&
                    (previousSlot.Kind == PlacementSlotKind.FarSide ||
                     ((previousSlot.Kind == PlacementSlotKind.Above || previousSlot.Kind == PlacementSlotKind.Below) && previousSlot.ShiftIndex >= 3) ||
                     (previousSlot.Kind == PlacementSlotKind.TightSide && previousSlot.ShiftIndex != 0));
                if (!reclaimedTight && previousSlot.IsValid && previousOrigin.HasValue &&
                    (Math.Abs(groupBounds.XMin - previousOrigin.Left) > 4f ||
                     Math.Abs(groupBounds.YMin - previousOrigin.Top) > 4f) &&
                    AreSnappedMembersValidAndTethered(previousOrigin.Left, previousOrigin.Top, stackW, stackH, tilePt, cardSizes, stackGap, maxTetherPx, viewW, viewH))
                {
                    bool prevIntOff = intOffsets && previousOrigin.Top == (float)Math.Floor(previousOrigin.Top);
                    if (SumMemberOverlapArrayBounded(previousOrigin.Left, previousOrigin.Top, sizesBuf, offsetsY, cardCount, prevIntOff, nearControls, nearCtrlCnt, 0.0) <= 0.0 &&
                        SumMemberOverlapArrayBounded(previousOrigin.Left, previousOrigin.Top, sizesBuf, offsetsY, cardCount, prevIntOff, nearMarkers, nearMrkCnt, 0.0) <= 0.0 &&
                        SumMemberOverlapArrayBounded(previousOrigin.Left, previousOrigin.Top, sizesBuf, offsetsY, cardCount, prevIntOff, nearPlaced, nearPlcCnt, 0.0) <= 0.0)
                    {
                        outCenters.Clear();
                        float pl = previousOrigin.Left;
                        float pt = previousOrigin.Top;
                        float pyCursor = pt;
                        float pBottom = pt + stackH;
                        for (int i = 0; i < cardCount; i++)
                        {
                            float cw = sizesBuf[i].X;
                            float ch = sizesBuf[i].Y;
                            float cardTop = (float)Math.Round(pyCursor);
                            if (cardTop + ch > pBottom) pBottom = cardTop + ch;
                            outCenters.Add(new Point2(pl + cw * 0.5f, cardTop + ch * 0.5f));
                            pyCursor += ch + stackGap;
                        }
                        groupBounds = new LayoutRect(pl, pt, stackW, pBottom - pt);
                        chosenSide = previousSlot.Side;
                        chosenSlot = previousSlot;
                        chosenOrigin = previousOrigin.WithRetainedOrigin(pl, pt, tilePt, isEdgeGrazing: true);
                    }
                }
                hadOverlap = false;
                StoreInCache(true, false, chosenSide, chosenSlot, chosenOrigin, groupBounds);
                return true;
            }

            bool hasBest = false;
            double bestCtrlOverlap = double.PositiveInfinity;
            double bestMarkerOverlap = double.PositiveInfinity;
            double bestCardOverlap = double.PositiveInfinity;
            bool bestPaddedClear = false;
            float bestEdgeDist = float.PositiveInfinity;
            float bestLeft = 0f;
            float bestTop = 0f;
            int bestSide = firstSide;
            PlacementSlot bestSlot = default;
            bool bestIsPrev = false;

            void AcceptBest(double ctrlOv, double markerOv, double cardOv, bool padClear, float dist, float l, float t, int sideTag, PlacementSlot slot, bool isPrev)
            {
                hasBest = true;
                bestCtrlOverlap = ctrlOv;
                bestMarkerOverlap = markerOv;
                bestCardOverlap = cardOv;
                bestPaddedClear = padClear;
                bestEdgeDist = dist;
                bestLeft = l;
                bestTop = t;
                bestSide = sideTag;
                bestSlot = slot;
                bestIsPrev = isPrev;
            }

            void ConsiderSnappedCore(
                float l, float t, int sideTag, PlacementSlot slot, bool isPrev,
                LayoutRect[] cCtrl, int cCtrlCnt,
                LayoutRect[] cMrk, int cMrkCnt,
                LayoutRect[] cPlc, int cPlcCnt,
                bool skipTetherCheck)
            {
                if (!skipTetherCheck &&
                    !AreSnappedMembersValidAndTethered(l, t, stackW, stackH, tilePt, cardSizes, stackGap, tetherLimit, viewW, viewH))
                {
                    return;
                }

                bool useIntOff = intOffsets && t == (float)Math.Floor(t);
                double ctrlMargin = bestIsPrev && !isPrev ? 0.5 : 1e-3;
                bool canEarlyAbort = hasBest && !isPrev;

                // Score actual snapped member rectangles rather than the widest enclosing bounding box (Astra R2 M4).
                // Early-abort non-negative overlap sums once a candidate cannot beat best (Astra R12 H1).
                double ctrlAbort = canEarlyAbort ? (bestCtrlOverlap <= 0.0 ? 0.0 : bestCtrlOverlap + ctrlMargin) : double.PositiveInfinity;
                double ctrlOverlap = cCtrlCnt > 0
                    ? SumMemberOverlapArrayBounded(l, t, sizesBuf, offsetsY, cardCount, useIntOff, cCtrl, cCtrlCnt, ctrlAbort)
                    : 0.0;
                if (canEarlyAbort && ctrlOverlap > ctrlAbort)
                    return;

                bool curCtrlClear = ctrlOverlap <= 0.0;
                bool bestCtrlClear = bestCtrlOverlap <= 0.0;
                bool ctrlStrictlyBetter = !hasBest ||
                    (curCtrlClear && !bestCtrlClear) ||
                    (curCtrlClear == bestCtrlClear && ctrlOverlap < bestCtrlOverlap - ctrlMargin);

                double markerAbort = (canEarlyAbort && !ctrlStrictlyBetter)
                    ? ((!bestIsPrev && bestMarkerOverlap <= 0.0) ? 0.0 : bestMarkerOverlap + 0.5)
                    : double.PositiveInfinity;
                double markerOverlap = cMrkCnt > 0
                    ? SumMemberOverlapArrayBounded(l, t, sizesBuf, offsetsY, cardCount, useIntOff, cMrk, cMrkCnt, markerAbort)
                    : 0.0;
                if (canEarlyAbort && !ctrlStrictlyBetter && markerOverlap > markerAbort)
                    return;

                bool curMarkerClear = markerOverlap <= 0.0;
                bool bestMarkerClear = bestMarkerOverlap <= 0.0;
                double markerMargin = bestIsPrev && !isPrev ? 16.0 : 0.5;
                bool markerStrictlyBetter = !hasBest ||
                    ((!bestIsPrev || isPrev) && curMarkerClear && !bestMarkerClear) ||
                    (markerOverlap < bestMarkerOverlap - markerMargin);

                double cardAbort = (canEarlyAbort && !ctrlStrictlyBetter && !markerStrictlyBetter)
                    ? ((!bestIsPrev && bestCardOverlap <= 0.0) ? 0.0 : bestCardOverlap + 0.5)
                    : double.PositiveInfinity;
                double cardOverlap = cPlcCnt > 0
                    ? SumMemberOverlapArrayBounded(l, t, sizesBuf, offsetsY, cardCount, useIntOff, cPlc, cPlcCnt, cardAbort)
                    : 0.0;
                if (canEarlyAbort && !ctrlStrictlyBetter && !markerStrictlyBetter && cardOverlap > cardAbort)
                    return;

                float b = t + stackH;
                if (cardCount > 1)
                {
                    float lastTop = useIntOff ? t + offLast : (float)Math.Round(t + (stackH - sizesBuf[cardCount - 1].Y));
                    float lastBot = lastTop + sizesBuf[cardCount - 1].Y;
                    if (lastBot > b) b = lastBot;
                }
                float edgeDist = EdgeDistanceToPoint(new Point2(l + halfW, (t + b) * 0.5f), stackW, b - t, tilePt);

                bool paddedClear = ctrlOverlap <= 0.0 && markerOverlap <= 0.0 && cardOverlap <= 0.0 &&
                    !HasAnyPaddedMemberOverlapArray(l, t, sizesBuf, offsetsY, cardCount, useIntOff, 2f, cardGap, cCtrl, cCtrlCnt) &&
                    !HasAnyPaddedMemberOverlapArray(l, t, sizesBuf, offsetsY, cardCount, useIntOff, 2f, cardGap, cMrk, cMrkCnt) &&
                    !HasAnyPaddedMemberOverlapArray(l, t, sizesBuf, offsetsY, cardCount, useIntOff, 2f, cardGap, cPlc, cPlcCnt);

                if (!hasBest)
                {
                    AcceptBest(ctrlOverlap, markerOverlap, cardOverlap, paddedClear, edgeDist, l, t, sideTag, slot, isPrev);
                    return;
                }

                // Zero interactive control overlap strictly beats ANY positive control overlap (even <0.5 px^2 or previousSlot).
                if (curCtrlClear != bestCtrlClear)
                {
                    if (curCtrlClear)
                        AcceptBest(ctrlOverlap, markerOverlap, cardOverlap, paddedClear, edgeDist, l, t, sideTag, slot, isPrev);
                    return;
                }

                // Strict priority: reserved interactive UI controls -> tile markers -> placed cards -> gap padding -> tether distance.
                if (ctrlOverlap < bestCtrlOverlap - ctrlMargin)
                {
                    AcceptBest(ctrlOverlap, markerOverlap, cardOverlap, paddedClear, edgeDist, l, t, sideTag, slot, isPrev);
                    return;
                }
                if (ctrlOverlap > bestCtrlOverlap + ctrlMargin)
                    return;

                if ((!bestIsPrev || isPrev) && curMarkerClear != bestMarkerClear)
                {
                    if (curMarkerClear)
                        AcceptBest(ctrlOverlap, markerOverlap, cardOverlap, paddedClear, edgeDist, l, t, sideTag, slot, isPrev);
                    return;
                }

                if (markerOverlap < bestMarkerOverlap - markerMargin)
                {
                    AcceptBest(ctrlOverlap, markerOverlap, cardOverlap, paddedClear, edgeDist, l, t, sideTag, slot, isPrev);
                    return;
                }
                if (markerOverlap > bestMarkerOverlap + 0.5)
                    return;

                bool curCardClear = cardOverlap <= 0.0;
                bool bestCardClear = bestCardOverlap <= 0.0;
                if ((!bestIsPrev || isPrev) && curCardClear != bestCardClear)
                {
                    if (curCardClear)
                        AcceptBest(ctrlOverlap, markerOverlap, cardOverlap, paddedClear, edgeDist, l, t, sideTag, slot, isPrev);
                    return;
                }

                double cardMargin = bestIsPrev && !isPrev ? 64.0 : 0.5;
                if (cardOverlap < bestCardOverlap - cardMargin)
                {
                    AcceptBest(ctrlOverlap, markerOverlap, cardOverlap, paddedClear, edgeDist, l, t, sideTag, slot, isPrev);
                    return;
                }
                if (cardOverlap > bestCardOverlap + 0.5)
                    return;

                if (!bestIsPrev && curCtrlClear && curMarkerClear && curCardClear && paddedClear != bestPaddedClear)
                {
                    if (paddedClear)
                        AcceptBest(ctrlOverlap, markerOverlap, cardOverlap, paddedClear, edgeDist, l, t, sideTag, slot, isPrev);
                    return;
                }

                if ((!bestIsPrev && edgeDist < bestEdgeDist - 0.5f) ||
                    (bestIsPrev && !isPrev &&
                     ctrlOverlap <= bestCtrlOverlap + 1e-3 &&
                     markerOverlap <= bestMarkerOverlap + 0.5 &&
                     cardOverlap <= bestCardOverlap + 0.5 &&
                     (!bestPaddedClear || paddedClear) &&
                     edgeDist < bestEdgeDist - 24f))
                {
                    AcceptBest(ctrlOverlap, markerOverlap, cardOverlap, paddedClear, edgeDist, l, t, sideTag, slot, isPrev);
                }
            }

            void ConsiderSnapped(float l, float t, int sideTag, PlacementSlot slot, bool isPrev)
            {
                ConsiderSnappedCore(l, t, sideTag, slot, isPrev, nearControls, nearCtrlCnt, nearMarkers, nearMrkCnt, nearPlaced, nearPlcCnt, skipTetherCheck: false);
            }

            void Consider(float rawCx, float rawCy, int sideTag, PlacementSlot slot, bool isPrev)
            {
                ConsiderSnapped(SnapLeft(rawCx), SnapTop(rawCy), sideTag, slot, isPrev);
            }

            var probedCols = scratch.ProbedCols;
            var probedColRows = scratch.ProbedColRows;
            var probedExtremeRows = scratch.ProbedExtremeRows;
            probedCols.Reset();
            probedExtremeRows.Reset();

            void ConsiderColRow(
                float l, float t, int sideTag, PlacementSlot slot,
                LayoutRect[] cCtrl, int cCtrlCnt,
                LayoutRect[] cMrk, int cMrkCnt,
                LayoutRect[] cPlc, int cPlcCnt,
                bool convexRow)
            {
                if (t >= -2147483520f && t <= 2147483520f && !probedColRows.TryAdd((int)t))
                    return;
                ConsiderSnappedCore(l, t, sideTag, slot, isPrev: false, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, skipTetherCheck: convexRow);
            }

            void ProbeColumnObstacleYs(
                float l, int sideTag, PlacementSlot slot, float topLo, float topHi,
                LayoutRect[] rects, int rectCount,
                LayoutRect[] cCtrl, int cCtrlCnt,
                LayoutRect[] cMrk, int cMrkCnt,
                LayoutRect[] cPlc, int cPlcCnt,
                bool convexRow)
            {
                if (rectCount <= 0) return;
                float padTopLo = topLo - cardGap;
                float padBotHi = topHi + stackH + cardGap;
                for (int ri = 0; ri < rectCount; ri++)
                {
                    var rr = rects[ri];
                    if (rr.YMax < padTopLo || rr.YMin > padBotHi)
                        continue;
                    for (int m = 0; m < cardCount; m++)
                    {
                        float offsetY = offsetsY[m];
                        float ch = sizesBuf[m].Y;
                        float clearAbove = (float)Math.Floor(rr.YMin - offsetY - ch);
                        if (clearAbove >= topLo && clearAbove <= topHi)
                            ConsiderColRow(l, clearAbove, sideTag, slot, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
                        if (cardCount > 1 && clearAbove - 1f >= topLo && clearAbove - 1f <= topHi)
                            ConsiderColRow(l, clearAbove - 1f, sideTag, slot, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
                        if (cardGap > 0f)
                        {
                            float clearAbovePad = (float)Math.Floor(rr.YMin - cardGap - offsetY - ch);
                            if (clearAbovePad != clearAbove && clearAbovePad >= topLo && clearAbovePad <= topHi)
                                ConsiderColRow(l, clearAbovePad, sideTag, slot, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
                            if (cardCount > 1 && clearAbovePad - 1f >= topLo && clearAbovePad - 1f <= topHi)
                                ConsiderColRow(l, clearAbovePad - 1f, sideTag, slot, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
                        }
                        float clearBelow = (float)Math.Ceiling(rr.YMax - offsetY);
                        if (clearBelow >= topLo && clearBelow <= topHi)
                            ConsiderColRow(l, clearBelow, sideTag, slot, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
                        if (cardCount > 1 && clearBelow + 1f >= topLo && clearBelow + 1f <= topHi)
                            ConsiderColRow(l, clearBelow + 1f, sideTag, slot, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
                        if (cardGap > 0f)
                        {
                            float clearBelowPad = (float)Math.Ceiling(rr.YMax + cardGap - offsetY);
                            if (clearBelowPad != clearBelow && clearBelowPad >= topLo && clearBelowPad <= topHi)
                                ConsiderColRow(l, clearBelowPad, sideTag, slot, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
                            if (cardCount > 1 && clearBelowPad + 1f >= topLo && clearBelowPad + 1f <= topHi)
                                ConsiderColRow(l, clearBelowPad + 1f, sideTag, slot, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
                        }
                    }
                }
            }

            void ProbeFeasibleColumn(float candL, int sideTag)
            {
                float l = Math.Max(minIntLeft, Math.Min(maxIntLeft, (float)Math.Round(candL)));
                if (l < feasMinL || l > feasMaxL)
                    return;
                if (l >= -2147483520f && l <= 2147483520f && !probedCols.TryAdd((int)l))
                    return;
                if (!TryComputeFeasibleStackTopRange(l, tilePt, cardSizes, stackGap, tetherLimit, minIntTop, maxIntTop, viewW, viewH, stackW, stackH, out float topLo, out float topHi))
                    return;

                float colMinX = l - 2f;
                float colMaxX = l + stackW + 2f;
                int cCtrlCnt = FilterColumnRects(nearControls, nearCtrlCnt, colMinX, colMaxX, ref scratch.ColControls);
                int cMrkCnt = FilterColumnRects(nearMarkers, nearMrkCnt, colMinX, colMaxX, ref scratch.ColMarkers);
                int cPlcCnt = FilterColumnRects(nearPlaced, nearPlcCnt, colMinX, colMaxX, ref scratch.ColPlaced);
                scratch.ColControlCount = cCtrlCnt;
                scratch.ColMarkerCount = cMrkCnt;
                scratch.ColPlacedCount = cPlcCnt;
                var cCtrl = scratch.ColControls;
                var cMrk = scratch.ColMarkers;
                var cPlc = scratch.ColPlaced;

                probedColRows.Reset();
                bool convexRow = intOffsets;
                var slot = new PlacementSlot(PlacementSlotKind.TightSide, sideTag, 0);
                float clampedPref = Math.Max(topLo, Math.Min(topHi, prefTop));
                float midTop = (float)Math.Round((topLo + topHi) * 0.5f);
                ConsiderColRow(l, clampedPref, sideTag, slot, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
                ConsiderColRow(l, midTop, sideTag, slot, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
                ConsiderColRow(l, topLo, sideTag, slot, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
                ConsiderColRow(l, topHi, sideTag, slot, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
                if (topLo + 1f <= topHi) ConsiderColRow(l, topLo + 1f, sideTag, slot, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
                if (topHi - 1f >= topLo) ConsiderColRow(l, topHi - 1f, sideTag, slot, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
                ProbeColumnObstacleYs(l, sideTag, slot, topLo, topHi, cCtrl, cCtrlCnt, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
                ProbeColumnObstacleYs(l, sideTag, slot, topLo, topHi, cMrk, cMrkCnt, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
                ProbeColumnObstacleYs(l, sideTag, slot, topLo, topHi, cPlc, cPlcCnt, cCtrl, cCtrlCnt, cMrk, cMrkCnt, cPlc, cPlcCnt, convexRow);
            }

            void ProbeFeasibleRowExtremes(float candT)
            {
                float t = Math.Max(minIntTop, Math.Min(maxIntTop, (float)Math.Round(candT)));
                if (t < feasMinT || t > feasMaxT)
                    return;
                if (t >= -2147483520f && t <= 2147483520f && !probedExtremeRows.TryAdd((int)t))
                    return;
                if (!TryComputeFeasibleStackLeftRange(t, tilePt, cardSizes, stackGap, tetherLimit, minIntLeft, maxIntLeft, viewW, viewH, stackW, stackH, out float leftLo, out float leftHi))
                    return;
                int loSide = leftLo + halfW < tilePt.X ? -1 : 1;
                ConsiderSnapped(leftLo, t, loSide, new PlacementSlot(PlacementSlotKind.TightSide, loSide, 0), isPrev: false);
                if (leftHi != leftLo)
                {
                    int hiSide = leftHi + halfW < tilePt.X ? -1 : 1;
                    ConsiderSnapped(leftHi, t, hiSide, new PlacementSlot(PlacementSlotKind.TightSide, hiSide, 0), isPrev: false);
                }
            }

            var uniqWidths = scratch.UniqueWidthsBuf;
            void ProbeObstacleColumns(LayoutRect[] rects, int rectCount, float envYMin, float envYMax)
            {
                for (int ri = 0; ri < rectCount; ri++)
                {
                    var rr = rects[ri];
                    if (rr.YMax < envYMin || rr.YMin > envYMax) continue;
                    for (int u = 0; u < uniqWCount; u++)
                    {
                        float cw = uniqWidths[u];
                        float clearLeft = (float)Math.Floor(rr.XMin - cw);
                        if (clearLeft >= feasMinL && clearLeft <= feasMaxL)
                            ProbeFeasibleColumn(clearLeft, -1);
                        float clearLeftPad = (float)Math.Floor(rr.XMin - 2f - cw);
                        if (clearLeftPad != clearLeft && clearLeftPad >= feasMinL && clearLeftPad <= feasMaxL)
                            ProbeFeasibleColumn(clearLeftPad, -1);
                    }
                    float clearRight = (float)Math.Ceiling(rr.XMax);
                    if (clearRight >= feasMinL && clearRight <= feasMaxL)
                        ProbeFeasibleColumn(clearRight, 1);
                    float clearRightPad = (float)Math.Ceiling(rr.XMax + 2f);
                    if (clearRightPad != clearRight && clearRightPad >= feasMinL && clearRightPad <= feasMaxL)
                        ProbeFeasibleColumn(clearRightPad, 1);
                }
            }

            void ProbeObstacleRowExtremes(LayoutRect[] rects, int rectCount, float envXMin, float envXMax)
            {
                for (int ri = 0; ri < rectCount; ri++)
                {
                    var rr = rects[ri];
                    if (rr.XMax < envXMin || rr.XMin > envXMax) continue;
                    for (int m = 0; m < cardCount; m++)
                    {
                        float offsetY = offsetsY[m];
                        float ch = sizesBuf[m].Y;
                        ProbeFeasibleRowExtremes((float)Math.Floor(rr.YMin - offsetY - ch));
                        ProbeFeasibleRowExtremes((float)Math.Ceiling(rr.YMax - offsetY));
                        ProbeFeasibleRowExtremes((float)Math.Floor(rr.YMin - offsetY));
                        ProbeFeasibleRowExtremes((float)Math.Ceiling(rr.YMax - offsetY - ch));
                        if (cardGap > 0f)
                        {
                            ProbeFeasibleRowExtremes((float)Math.Floor(rr.YMin - cardGap - offsetY - ch));
                            ProbeFeasibleRowExtremes((float)Math.Ceiling(rr.YMax + cardGap - offsetY));
                        }
                    }
                }
            }

            if (previousSlot.IsValid)
            {
                bool validPrevIdx = TryComputeDiscreteSlotCenter(
                    previousSlot, tilePt, sideOffset, groupPrefY, aboveY, belowY, shiftUnitX, shiftUnitY,
                    out float prevX, out float prevY);
                bool preferSnappedPrev = previousOrigin.HasValue &&
                    (!validPrevIdx ||
                     Math.Abs(SnapLeft(prevX) - previousOrigin.Left) > 2f ||
                     Math.Abs(SnapTop(prevY) - previousOrigin.Top) > 2f);
                if (preferSnappedPrev)
                {
                    ConsiderSnapped(previousOrigin.Left, previousOrigin.Top, previousSlot.Side, previousSlot, isPrev: true);
                    if (validPrevIdx) Consider(prevX, prevY, previousSlot.Side, previousSlot, isPrev: true);
                }
                else
                {
                    if (validPrevIdx) Consider(prevX, prevY, previousSlot.Side, previousSlot, isPrev: true);
                    if (previousOrigin.HasValue)
                        ConsiderSnapped(previousOrigin.Left, previousOrigin.Top, previousSlot.Side, previousSlot, isPrev: true);
                }
            }

            int oppSide = -firstSide;
            float prefSideX = tilePt.X + firstSide * sideOffset;
            float oppSideX = tilePt.X + oppSide * sideOffset;
            for (int i = 0; i < LocalTightYShifts.Length; i++)
                Consider(prefSideX, groupPrefY + LocalTightYShifts[i] * shiftUnitY, firstSide, new PlacementSlot(PlacementSlotKind.TightSide, firstSide, i), isPrev: false);
            for (int i = 0; i < LocalTightYShifts.Length; i++)
                Consider(oppSideX, groupPrefY + LocalTightYShifts[i] * shiftUnitY, oppSide, new PlacementSlot(PlacementSlotKind.TightSide, oppSide, i), isPrev: false);
            for (int i = 0; i < LocalHorizShifts.Length; i++)
                Consider(tilePt.X + (firstSide * LocalHorizShifts[i]) * shiftUnitX, aboveY, firstSide, new PlacementSlot(PlacementSlotKind.Above, firstSide, i), isPrev: false);
            for (int i = 0; i < LocalHorizShifts.Length; i++)
                Consider(tilePt.X + (firstSide * LocalHorizShifts[i]) * shiftUnitX, belowY, firstSide, new PlacementSlot(PlacementSlotKind.Below, firstSide, i), isPrev: false);
            for (int i = 0; i < LocalFarYShifts.Length; i++)
                Consider(prefSideX, groupPrefY + LocalFarYShifts[i] * shiftUnitY, firstSide, new PlacementSlot(PlacementSlotKind.FarSide, firstSide, i), isPrev: false);
            for (int i = 0; i < LocalFarYShifts.Length; i++)
                Consider(oppSideX, groupPrefY + LocalFarYShifts[i] * shiftUnitY, oppSide, new PlacementSlot(PlacementSlotKind.FarSide, oppSide, i), isPrev: false);

            // Probe exact feasible vertical intervals across preferred/opposite/centered columns and all obstacle edges.
            bool needEdgeSearch = !hasBest || bestCtrlOverlap > 0.0 || bestMarkerOverlap > 0.0 || bestCardOverlap > 0.0 || (!bestIsPrev && !bestPaddedClear);
            if (needEdgeSearch)
            {
                ProbeFeasibleColumn(SnapLeft(prefSideX), firstSide);
                ProbeFeasibleColumn(SnapLeft(oppSideX), oppSide);
                needEdgeSearch = !hasBest || bestCtrlOverlap > 0.0 || bestMarkerOverlap > 0.0 || bestCardOverlap > 0.0 || (!bestIsPrev && !bestPaddedClear);
            }
            if (needEdgeSearch)
            {
                ProbeFeasibleColumn(SnapLeft(tilePt.X), firstSide);
                ProbeFeasibleColumn(minIntLeft, -1);
                if (maxIntLeft != minIntLeft) ProbeFeasibleColumn(maxIntLeft, 1);
                // Probe the all-member anchor-spanning interval [tilePt.X - minCw, tilePt.X] (Astra R3 M2):
                // simultaneously minimizes horizontal distance dx_m = 0 for every left-aligned member card,
                // maximizing vertical tether slack for narrow trailing cards and vertical control clearance.
                float spanLoRaw = (float)Math.Ceiling(tilePt.X - minCw);
                float spanHiRaw = (float)Math.Floor(tilePt.X);
                float spanLo = Math.Max(minIntLeft, Math.Min(maxIntLeft, spanLoRaw));
                float spanHi = Math.Max(minIntLeft, Math.Min(maxIntLeft, spanHiRaw));
                float spanMid = Math.Max(minIntLeft, Math.Min(maxIntLeft, (float)Math.Round(tilePt.X - minCw * 0.5f)));
                ProbeFeasibleColumn(spanMid, firstSide);
                if (spanLo != spanMid) ProbeFeasibleColumn(spanLo, firstSide);
                if (spanHi != spanMid && spanHi != spanLo) ProbeFeasibleColumn(spanHi, firstSide);
                if (spanLoRaw > spanHiRaw)
                {
                    float bracketL = Math.Max(minIntLeft, Math.Min(maxIntLeft, (float)Math.Floor(tilePt.X - minCw)));
                    float bracketR = Math.Max(minIntLeft, Math.Min(maxIntLeft, (float)Math.Ceiling(tilePt.X)));
                    ProbeFeasibleColumn(bracketL, firstSide);
                    if (bracketR != bracketL) ProbeFeasibleColumn(bracketR, firstSide);
                }
                float envYMin = tilePt.Y - tetherLimit - stackH - cardGap - 1f;
                float envYMax = tilePt.Y + tetherLimit + stackH + cardGap + 1f;
                ProbeObstacleColumns(nearControls, nearCtrlCnt, envYMin, envYMax);
                ProbeObstacleColumns(nearMarkers, nearMrkCnt, envYMin, envYMax);
                ProbeObstacleColumns(nearPlaced, nearPlcCnt, envYMin, envYMax);

                if (!hasBest || bestCtrlOverlap > 0.0 || bestMarkerOverlap > 0.0 || bestCardOverlap > 0.0 || (!bestIsPrev && !bestPaddedClear))
                {
                    float envXMin = tilePt.X - tetherLimit - stackW - 3f;
                    float envXMax = tilePt.X + tetherLimit + stackW + 3f;
                    ProbeFeasibleRowExtremes(minIntTop);
                    if (maxIntTop != minIntTop) ProbeFeasibleRowExtremes(maxIntTop);
                    ProbeFeasibleRowExtremes(prefTop);
                    ProbeObstacleRowExtremes(nearControls, nearCtrlCnt, envXMin, envXMax);
                    if (!hasBest || bestCtrlOverlap <= 0.0)
                    {
                        ProbeObstacleRowExtremes(nearMarkers, nearMrkCnt, envXMin, envXMax);
                        ProbeObstacleRowExtremes(nearPlaced, nearPlcCnt, envXMin, envXMax);
                    }
                    if (hasBest && bestCtrlOverlap > 0.0)
                    {
                        float rowLo = Math.Max(minIntTop, (float)Math.Floor(tilePt.Y - tetherLimit - stackH - 1f));
                        float rowHi = Math.Min(maxIntTop, (float)Math.Ceiling(tilePt.Y + tetherLimit + 1f));
                        float span = rowHi - rowLo;
                        if (span >= 0f)
                        {
                            float step = span <= 160f ? 1f : (float)Math.Ceiling(span / 160f);
                            for (float t = rowLo; t <= rowHi; t += step)
                                ProbeFeasibleRowExtremes(t);
                            if (step > 1f)
                            {
                                float refLo = Math.Max(rowLo, bestTop - step);
                                float refHi = Math.Min(rowHi, bestTop + step);
                                for (float t = refLo; t <= refHi; t += 1f)
                                    ProbeFeasibleRowExtremes(t);
                            }
                        }
                    }
                }
            }

            if (!hasBest)
            {
                StoreInCache(false, true, firstSide, default, default, default);
                return false;
            }

            hadOverlap = bestCtrlOverlap > 0.0 || bestMarkerOverlap > 0.0 || bestCardOverlap > 0.0;
            chosenSide = bestSide;
            chosenSlot = bestSlot;
            bool bestGrazing = !bestPaddedClear || !IsAtDiscreteSlot(bestSlot, bestLeft, bestTop);
            chosenOrigin = previousOrigin.WithRetainedOrigin(bestLeft, bestTop, tilePt, bestGrazing);
            float cursorYOut = bestTop;
            float outBottom = bestTop + stackH;
            for (int i = 0; i < cardCount; i++)
            {
                float cw = sizesBuf[i].X;
                float ch = sizesBuf[i].Y;
                float cardTop = (float)Math.Round(cursorYOut);
                if (cardTop + ch > outBottom) outBottom = cardTop + ch;
                outCenters.Add(new Point2(bestLeft + cw * 0.5f, cardTop + ch * 0.5f));
                cursorYOut += ch + stackGap;
            }
            groupBounds = new LayoutRect(bestLeft, bestTop, stackW, outBottom - bestTop);
            StoreInCache(true, hadOverlap, chosenSide, chosenSlot, chosenOrigin, groupBounds);
            return true;
        }

        public sealed class SameTileSubStackPlacement
        {
            public int StartIndex;
            public int Count;
            public LayoutRect Bounds;
            public int ChosenSide;
            public Point2[] Centers = Array.Empty<Point2>();
            internal int CenterOffset;
        }

        /// <summary>
        /// Caller-owned reusable buffers for zero-allocation steady-state same-tile stack partitioning (Astra R2 L4).
        /// </summary>
        public sealed class SameTilePartitionScratch
        {
            internal readonly List<Point2> SliceSizes = new List<Point2>(8);
            internal readonly List<Point2> CentersBuf = new List<Point2>(8);
            internal readonly List<Point2> FallbackCentersBuf = new List<Point2>(8);
            internal readonly List<LayoutRect> TempPlaced = new List<LayoutRect>(32);
            internal readonly List<SameTileSubStackPlacement> SubPool = new List<SameTileSubStackPlacement>(8);
            internal readonly List<List<SameTileSubStackPlacement>> PagePool = new List<List<SameTileSubStackPlacement>>(4);
            internal readonly StampedIntSet RepackCols = new StampedIntSet();
            public readonly List<List<SameTileSubStackPlacement>> Pages = new List<List<SameTileSubStackPlacement>>(4);
            public readonly List<Point2> AllCenters = new List<Point2>(16);

            public Point2 GetCenter(SameTileSubStackPlacement sub, int memberOffset)
                => AllCenters[sub.CenterOffset + memberOffset];

            public void Clear()
            {
                SliceSizes.Clear();
                CentersBuf.Clear();
                FallbackCentersBuf.Clear();
                TempPlaced.Clear();
                Pages.Clear();
                AllCenters.Clear();
                for (int i = 0; i < PagePool.Count; i++) PagePool[i].Clear();
            }
        }

        internal static void EvaluatePartitionControlClearance(
            SameTilePartitionScratch scratch,
            IReadOnlyList<Point2> cardSizes,
            IReadOnlyList<LayoutRect> reservedControls,
            out int totalPlacedCards,
            out double maxPageCtrlOverlap,
            out double sumCtrlOverlap)
        {
            totalPlacedCards = 0;
            maxPageCtrlOverlap = 0.0;
            sumCtrlOverlap = 0.0;
            if (scratch == null || cardSizes == null) return;
            for (int p = 0; p < scratch.Pages.Count; p++)
            {
                var page = scratch.Pages[p];
                double pageCtrl = 0.0;
                for (int s = 0; s < page.Count; s++)
                {
                    var sub = page[s];
                    totalPlacedCards += sub.Count;
                    pageCtrl += SumMemberCentersOverlapArea(
                        scratch.AllCenters, sub.CenterOffset, cardSizes, sub.StartIndex, sub.Count, reservedControls);
                }
                sumCtrlOverlap += pageCtrl;
                if (pageCtrl > maxPageCtrlOverlap) maxPageCtrlOverlap = pageCtrl;
            }
        }

        /// <summary>
        /// Zero-allocation (once warmed) variant of <see cref="PartitionSameTileStackGroups"/> storing sub-stacks in
        /// <see cref="SameTilePartitionScratch.Pages"/> and member centers in <see cref="SameTilePartitionScratch.AllCenters"/>.
        /// </summary>
        public static int PartitionSameTileStackGroupsInto(
            SameTilePartitionScratch scratch,
            Point2 tilePt,
            int preferredSide,
            IReadOnlyList<Point2> cardSizes,
            IReadOnlyList<float> cardPrefYs,
            float stackGap,
            float cardGap,
            float sideGapPx,
            float maxTetherPx,
            float viewW,
            float viewH,
            IReadOnlyList<LayoutRect> placed,
            IReadOnlyList<LayoutRect> reservedControls,
            IReadOnlyList<LayoutRect> markerRects)
        {
            if (scratch == null) return 0;
            scratch.Pages.Clear();
            scratch.AllCenters.Clear();
            if (cardSizes == null || cardSizes.Count == 0 ||
                !IsFinite(tilePt.X) || !IsFinite(tilePt.Y) ||
                !IsFinite(viewW) || !IsFinite(viewH) || viewW <= 0f || viewH <= 0f)
            {
                return 0;
            }

            int n = cardSizes.Count;
            int firstSide = preferredSide < 0 ? -1 : 1;
            int controlCount = reservedControls != null ? reservedControls.Count : 0;
            int usedSubs = 0;
            int usedPages = 0;
            int cursor = 0;

            SameTileSubStackPlacement CommitSub(int start, int take, LayoutRect bounds, int chosenSide, List<Point2> centers)
            {
                SameTileSubStackPlacement sub;
                if (usedSubs < scratch.SubPool.Count)
                {
                    sub = scratch.SubPool[usedSubs++];
                }
                else
                {
                    sub = new SameTileSubStackPlacement();
                    scratch.SubPool.Add(sub);
                    usedSubs++;
                }
                int centerOffset = scratch.AllCenters.Count;
                for (int k = 0; k < centers.Count; k++)
                    scratch.AllCenters.Add(centers[k]);
                sub.StartIndex = start;
                sub.Count = take;
                sub.Bounds = bounds;
                sub.ChosenSide = chosenSide;
                sub.CenterOffset = centerOffset;
                return sub;
            }

            bool TryFitLargestSlice(
                int start,
                int side,
                IReadOnlyList<LayoutRect> curPlaced,
                bool hasForbidden,
                LayoutRect forbiddenBounds,
                bool requireZeroCtrl,
                out SameTileSubStackPlacement sub,
                out double bestCtrlOv)
            {
                sub = null;
                bestCtrlOv = double.PositiveInfinity;
                float prefY = (cardPrefYs != null && start < cardPrefYs.Count && IsFinite(cardPrefYs[start]))
                    ? cardPrefYs[start]
                    : tilePt.Y;
                bool hasFallback = false;
                int fbTake = 0;
                LayoutRect fbBounds = default;
                int fbSide = side;
                scratch.FallbackCentersBuf.Clear();

                for (int take = n - start; take >= 1; take--)
                {
                    scratch.SliceSizes.Clear();
                    for (int k = 0; k < take; k++) scratch.SliceSizes.Add(cardSizes[start + k]);
                    if (!PlaceSameTileStackGroupBestEffort(
                        tilePt, side, scratch.SliceSizes, stackGap, cardGap, sideGapPx, prefY, maxTetherPx,
                        viewW, viewH, curPlaced, reservedControls, markerRects, default,
                        scratch.CentersBuf, out LayoutRect bounds, out int chosenSide, out _, out _))
                    {
                        continue;
                    }
                    if (hasForbidden && bounds.Intersects(forbiddenBounds))
                        continue;

                    double ctrlOv = controlCount > 0
                        ? SumMemberCentersOverlapArea(scratch.CentersBuf, 0, scratch.SliceSizes, 0, take, reservedControls)
                        : 0.0;
                    if (ctrlOv <= 0.0)
                    {
                        bestCtrlOv = 0.0;
                        sub = CommitSub(start, take, bounds, chosenSide, scratch.CentersBuf);
                        return true;
                    }
                    if (!requireZeroCtrl && (!hasFallback || ctrlOv < bestCtrlOv - 1e-3))
                    {
                        hasFallback = true;
                        bestCtrlOv = ctrlOv;
                        fbTake = take;
                        fbBounds = bounds;
                        fbSide = chosenSide;
                        scratch.FallbackCentersBuf.Clear();
                        for (int k = 0; k < scratch.CentersBuf.Count; k++)
                            scratch.FallbackCentersBuf.Add(scratch.CentersBuf[k]);
                    }
                }
                if (hasFallback)
                {
                    sub = CommitSub(start, fbTake, fbBounds, fbSide, scratch.FallbackCentersBuf);
                    return true;
                }
                return false;
            }

            while (cursor < n)
            {
                if (!TryFitLargestSlice(cursor, firstSide, placed, hasForbidden: false, default, requireZeroCtrl: false, out var firstSub, out _))
                {
                    cursor++;
                    continue;
                }
                List<SameTileSubStackPlacement> page;
                if (usedPages < scratch.PagePool.Count)
                {
                    page = scratch.PagePool[usedPages++];
                    page.Clear();
                }
                else
                {
                    page = new List<SameTileSubStackPlacement>(2);
                    scratch.PagePool.Add(page);
                    usedPages++;
                }
                page.Add(firstSub);
                cursor += firstSub.Count;

                if (cursor < n)
                {
                    scratch.TempPlaced.Clear();
                    if (placed != null)
                    {
                        for (int i = 0; i < placed.Count; i++) scratch.TempPlaced.Add(placed[i]);
                    }
                    scratch.TempPlaced.Add(firstSub.Bounds);
                    int oppSide = -firstSub.ChosenSide;
                    bool TryRepackFirstSubWithSecond(out SameTileSubStackPlacement pairedSecond)
                    {
                        pairedSecond = null;
                        int fStart = firstSub.StartIndex;
                        int fCount = firstSub.Count;
                        float fW = 0f, fH = 0f;
                        scratch.SliceSizes.Clear();
                        for (int k = 0; k < fCount; k++)
                        {
                            var sz = cardSizes[fStart + k];
                            scratch.SliceSizes.Add(sz);
                            if (sz.X > fW) fW = sz.X;
                            fH += sz.Y;
                            if (k > 0) fH += stackGap;
                        }
                        ComputeExactIntViewportBounds(fW, fH, viewW, viewH, out float fMinL, out float fMaxL, out float fMinT, out float fMaxT);
                        if (fMaxL < fMinL || fMaxT < fMinT) return false;
                        int placedCount = placed != null ? placed.Count : 0;
                        int markerCount = markerRects != null ? markerRects.Count : 0;

                        bool TryAltFirst(float candL, float candT, out SameTileSubStackPlacement sec)
                        {
                            sec = null;
                            if (candL < fMinL || candL > fMaxL || candT < fMinT || candT > fMaxT) return false;
                            scratch.SliceSizes.Clear();
                            for (int k = 0; k < fCount; k++) scratch.SliceSizes.Add(cardSizes[fStart + k]);
                            if (!AreSnappedMembersValidAndTethered(candL, candT, fW, fH, tilePt, scratch.SliceSizes, stackGap, maxTetherPx, viewW, viewH))
                                return false;
                            if (controlCount > 0 && SumMemberOverlapArea(candL, candT, scratch.SliceSizes, stackGap, reservedControls, controlCount) > 0.0)
                                return false;
                            if (markerCount > 0 && SumMemberOverlapArea(candL, candT, scratch.SliceSizes, stackGap, markerRects, markerCount) > 0.0)
                                return false;
                            if (placedCount > 0 && SumMemberOverlapArea(candL, candT, scratch.SliceSizes, stackGap, placed, placedCount) > 0.0)
                                return false;

                            float cy = candT;
                            float bot = candT + fH;
                            for (int k = 0; k < fCount; k++)
                            {
                                float ch = cardSizes[fStart + k].Y;
                                float ct = (float)Math.Round(cy);
                                if (ct + ch > bot) bot = ct + ch;
                                cy += ch + stackGap;
                            }
                            var altBounds = new LayoutRect(candL, candT, fW, bot - candT);
                            scratch.TempPlaced.Clear();
                            for (int i = 0; i < placedCount; i++) scratch.TempPlaced.Add(placed[i]);
                            scratch.TempPlaced.Add(altBounds);
                            int altSide = candL + fW * 0.5f < tilePt.X ? -1 : 1;
                            if (!TryFitLargestSlice(cursor, -altSide, scratch.TempPlaced, hasForbidden: true, altBounds, requireZeroCtrl: controlCount > 0, out sec, out _))
                                return false;

                            // Update firstSub in place at its existing CenterOffset.
                            cy = candT;
                            for (int k = 0; k < fCount; k++)
                            {
                                var sz = cardSizes[fStart + k];
                                float ct = (float)Math.Round(cy);
                                scratch.AllCenters[firstSub.CenterOffset + k] = new Point2(candL + sz.X * 0.5f, ct + sz.Y * 0.5f);
                                cy += sz.Y + stackGap;
                            }
                            firstSub.Bounds = altBounds;
                            firstSub.ChosenSide = altSide;
                            return true;
                        }

                        scratch.RepackCols.Reset();
                        bool TryAltCol(float candL, out SameTileSubStackPlacement sec)
                        {
                            sec = null;
                            if (candL < fMinL || candL > fMaxL) return false;
                            if (candL >= -2147483520f && candL <= 2147483520f && !scratch.RepackCols.TryAdd((int)candL)) return false;
                            scratch.SliceSizes.Clear();
                            for (int k = 0; k < fCount; k++) scratch.SliceSizes.Add(cardSizes[fStart + k]);
                            if (!TryComputeFeasibleStackTopRange(candL, tilePt, scratch.SliceSizes, stackGap, maxTetherPx, fMinT, fMaxT, viewW, viewH, fW, fH, out float tLo, out float tHi))
                                return false;
                            return TryAltFirst(candL, tLo, out sec) || (tHi != tLo && TryAltFirst(candL, tHi, out sec));
                        }

                        float repackEnvYMin = tilePt.Y - maxTetherPx - fH - 4f;
                        float repackEnvYMax = tilePt.Y + maxTetherPx + fH + 4f;
                        for (int ci = 0; ci < controlCount; ci++)
                        {
                            var rr = reservedControls[ci];
                            if (!IsValidFiniteRect(rr) || rr.YMax < repackEnvYMin || rr.YMin > repackEnvYMax) continue;
                            if (TryAltCol((float)Math.Floor(rr.XMin - 2f - fW), out pairedSecond)) return true;
                            if (TryAltCol((float)Math.Floor(rr.XMin - fW), out pairedSecond)) return true;
                            if (TryAltCol((float)Math.Ceiling(rr.XMax + 2f), out pairedSecond)) return true;
                            if (TryAltCol((float)Math.Ceiling(rr.XMax), out pairedSecond)) return true;
                        }
                        if (TryAltCol(fMinL, out pairedSecond)) return true;
                        if (fMaxL != fMinL && TryAltCol(fMaxL, out pairedSecond)) return true;
                        scratch.SliceSizes.Clear();
                        for (int k = 0; k < fCount; k++) scratch.SliceSizes.Add(cardSizes[fStart + k]);
                        if (TryComputeFeasibleStackLeftRange(fMinT, tilePt, scratch.SliceSizes, stackGap, maxTetherPx, fMinL, fMaxL, viewW, viewH, fW, fH, out float lLoTop, out float lHiTop))
                        {
                            if (TryAltFirst(lLoTop, fMinT, out pairedSecond)) return true;
                            if (lHiTop != lLoTop && TryAltFirst(lHiTop, fMinT, out pairedSecond)) return true;
                        }
                        scratch.SliceSizes.Clear();
                        for (int k = 0; k < fCount; k++) scratch.SliceSizes.Add(cardSizes[fStart + k]);
                        if (fMaxT != fMinT && TryComputeFeasibleStackLeftRange(fMaxT, tilePt, scratch.SliceSizes, stackGap, maxTetherPx, fMinL, fMaxL, viewW, viewH, fW, fH, out float lLoBot, out float lHiBot))
                        {
                            if (TryAltFirst(lLoBot, fMaxT, out pairedSecond)) return true;
                            if (lHiBot != lLoBot && TryAltFirst(lHiBot, fMaxT, out pairedSecond)) return true;
                        }
                        return false;
                    }

                    if (TryFitLargestSlice(cursor, oppSide, scratch.TempPlaced, hasForbidden: true, firstSub.Bounds, requireZeroCtrl: controlCount > 0, out var secondSub, out _))
                    {
                        page.Add(secondSub);
                        cursor += secondSub.Count;
                    }
                    else if (TryRepackFirstSubWithSecond(out var repackedSecond))
                    {
                        page.Add(repackedSecond);
                        cursor += repackedSecond.Count;
                    }
                    else if (controlCount > 0)
                    {
                        // Only accept a control-overlapping sibling on this page if the next card alone cannot clear controls on a fresh page either.
                        float nextPrefY = (cardPrefYs != null && cursor < cardPrefYs.Count && IsFinite(cardPrefYs[cursor]))
                            ? cardPrefYs[cursor]
                            : tilePt.Y;
                        scratch.SliceSizes.Clear();
                        scratch.SliceSizes.Add(cardSizes[cursor]);
                        bool nextCanClearAlone =
                            PlaceSameTileStackGroupBestEffort(
                                tilePt, firstSide, scratch.SliceSizes, stackGap, cardGap, sideGapPx, nextPrefY, maxTetherPx,
                                viewW, viewH, placed, reservedControls, markerRects, default,
                                scratch.CentersBuf, out _, out _, out _, out _) &&
                            SumMemberCentersOverlapArea(scratch.CentersBuf, 0, scratch.SliceSizes, 0, 1, reservedControls) <= 0.0;
                        if (!nextCanClearAlone)
                        {
                            scratch.TempPlaced.Clear();
                            if (placed != null)
                            {
                                for (int i = 0; i < placed.Count; i++) scratch.TempPlaced.Add(placed[i]);
                            }
                            scratch.TempPlaced.Add(firstSub.Bounds);
                            if (TryFitLargestSlice(cursor, oppSide, scratch.TempPlaced, hasForbidden: true, firstSub.Bounds, requireZeroCtrl: false, out var fbSecondSub, out _))
                            {
                                page.Add(fbSecondSub);
                                cursor += fbSecondSub.Count;
                            }
                        }
                    }
                }
                scratch.Pages.Add(page);
            }
            return scratch.Pages.Count;
        }

        /// <summary>
        /// Splits an oversized or untetherable same-tile card group into viewport-bounded, tether-valid local
        /// sub-stacks grouped into display pages (pairing opposite-side non-overlapping sub-stacks onto one page
        /// whenever possible so siblings stay beside their tile without breaking viewport or tether bounds).
        /// </summary>
        public static List<List<SameTileSubStackPlacement>> PartitionSameTileStackGroups(
            Point2 tilePt,
            int preferredSide,
            IReadOnlyList<Point2> cardSizes,
            IReadOnlyList<float> cardPrefYs,
            float stackGap,
            float cardGap,
            float sideGapPx,
            float maxTetherPx,
            float viewW,
            float viewH,
            IReadOnlyList<LayoutRect> placed,
            IReadOnlyList<LayoutRect> reservedControls,
            IReadOnlyList<LayoutRect> markerRects)
        {
            var scratch = new SameTilePartitionScratch();
            int count = PartitionSameTileStackGroupsInto(
                scratch, tilePt, preferredSide, cardSizes, cardPrefYs, stackGap, cardGap, sideGapPx,
                maxTetherPx, viewW, viewH, placed, reservedControls, markerRects);
            var pages = new List<List<SameTileSubStackPlacement>>(count);
            for (int p = 0; p < count; p++)
            {
                var srcPage = scratch.Pages[p];
                var dstPage = new List<SameTileSubStackPlacement>(srcPage.Count);
                for (int s = 0; s < srcPage.Count; s++)
                {
                    var sub = srcPage[s];
                    var arr = new Point2[sub.Count];
                    for (int k = 0; k < sub.Count; k++) arr[k] = scratch.GetCenter(sub, k);
                    dstPage.Add(new SameTileSubStackPlacement
                    {
                        StartIndex = sub.StartIndex,
                        Count = sub.Count,
                        Bounds = sub.Bounds,
                        ChosenSide = sub.ChosenSide,
                        Centers = arr
                    });
                }
                pages.Add(dstPage);
            }
            return pages;
        }

        /// <summary>
        /// Bounded same-tile sibling stacking that stays strictly within <paramref name="maxTetherPx"/>
        /// and preserves stack direction instead of leaping above <paramref name="topRect"/> when the
        /// viewport bottom clips the lower slot. Prefer <see cref="PlaceSameTileStackGroup"/> when
        /// placing a whole same-tile group so the stack slides smoothly as one unit.
        /// </summary>
        public static Point2 PlaceSameTileStackedLocal(
            Point2 tilePt,
            int preferredSide,
            LayoutRect topRect,
            LayoutRect bottomRect,
            float w,
            float h,
            float gap,
            float sideGapPx,
            float maxTetherPx,
            float viewW,
            float viewH,
            IReadOnlyList<LayoutRect> placed,
            IReadOnlyList<LayoutRect> reserved,
            out int chosenSide,
            out bool attachedToStack,
            out bool hasOverlap)
        {
            return PlaceSameTileStackedLocal(
                tilePt, preferredSide, topRect, bottomRect, w, h, gap, sideGapPx,
                maxTetherPx, viewW, viewH, placed, reserved, preferredStackDir: 1,
                out chosenSide, out attachedToStack, out hasOverlap);
        }

        public static Point2 PlaceSameTileStackedLocal(
            Point2 tilePt,
            int preferredSide,
            LayoutRect topRect,
            LayoutRect bottomRect,
            float w,
            float h,
            float gap,
            float sideGapPx,
            float maxTetherPx,
            float viewW,
            float viewH,
            IReadOnlyList<LayoutRect> placed,
            IReadOnlyList<LayoutRect> reserved,
            int preferredStackDir,
            out int chosenSide,
            out bool attachedToStack,
            out bool hasOverlap)
        {
            // Keep stack tether strictly bounded to maxTetherPx (never grow unboundedly with stack height),
            // and preserve stack direction (below vs above) so a 1px viewport-edge clip never causes a 300px jump!
            bool tryBelow = preferredStackDir >= 0;
            Point2 stackPref = tryBelow
                ? StackBelowCenter(bottomRect, w, h, gap)
                : StackAboveCenter(topRect, w, h, gap);
            Point2 stackChosen = FindNonOverlappingCenter(stackPref, w, h, gap, viewW, viewH, placed, reserved, out bool stackOverlap);
            if (!stackOverlap &&
                Math.Abs(stackChosen.X - stackPref.X) < 0.5f &&
                Math.Abs(stackChosen.Y - stackPref.Y) < 0.5f &&
                EdgeDistanceToPoint(stackChosen, w, h, tilePt) <= maxTetherPx)
            {
                chosenSide = stackChosen.X >= tilePt.X ? 1 : -1;
                attachedToStack = true;
                hasOverlap = false;
                return stackChosen;
            }

            attachedToStack = false;
            chosenSide = preferredSide < 0 ? -1 : 1;
            hasOverlap = true;
            return stackChosen;
        }

        /// <summary>
        /// Preferred centre for the next card anchored on the SAME tile as <paramref name="previous"/>: directly
        /// beneath it, left edges aligned, separated by <paramref name="gap"/> (tidy same-tile stacking).
        /// </summary>
        public static Point2 StackBelowCenter(LayoutRect previous, float w, float h, float gap)
        {
            return new Point2(previous.XMin + w * 0.5f, previous.YMax + gap + h * 0.5f);
        }

        /// <summary>Same as <see cref="StackBelowCenter"/> but stacking upwards (used when the column would leave the viewport).</summary>
        public static Point2 StackAboveCenter(LayoutRect previous, float w, float h, float gap)
        {
            return new Point2(previous.XMin + w * 0.5f, previous.YMin - gap - h * 0.5f);
        }

        /// <summary>
        /// A13: Places a same-tile sibling card directly below <paramref name="bottomRect"/> when it fits cleanly,
        /// otherwise directly above <paramref name="topRect"/> when that fits cleanly, sharing the stack's leader in
        /// either exact adjacent case. Falls back to the general non-overlapping search with an independent leader.
        /// </summary>
        public static Point2 PlaceSameTileStacked(
            LayoutRect topRect,
            LayoutRect bottomRect,
            float w,
            float h,
            float gap,
            float viewW,
            float viewH,
            IReadOnlyList<LayoutRect> placed,
            IReadOnlyList<LayoutRect> reserved,
            out bool attachedToStack,
            out bool hasOverlap)
        {
            Point2 belowPref = StackBelowCenter(bottomRect, w, h, gap);
            Point2 belowChosen = FindNonOverlappingCenter(belowPref, w, h, gap, viewW, viewH, placed, reserved, out bool belowOverlap);
            if (!belowOverlap && Math.Abs(belowChosen.X - belowPref.X) < 0.5f && Math.Abs(belowChosen.Y - belowPref.Y) < 0.5f)
            {
                attachedToStack = true;
                hasOverlap = false;
                return belowChosen;
            }

            Point2 abovePref = StackAboveCenter(topRect, w, h, gap);
            Point2 aboveChosen = FindNonOverlappingCenter(abovePref, w, h, gap, viewW, viewH, placed, reserved, out bool aboveOverlap);
            if (!aboveOverlap && Math.Abs(aboveChosen.X - abovePref.X) < 0.5f && Math.Abs(aboveChosen.Y - abovePref.Y) < 0.5f)
            {
                attachedToStack = true;
                hasOverlap = false;
                return aboveChosen;
            }

            attachedToStack = false;
            if (belowOverlap && !aboveOverlap)
            {
                hasOverlap = false;
                return aboveChosen;
            }
            hasOverlap = belowOverlap;
            return belowChosen;
        }

        public static Point2 FindNonOverlappingCenter(
            Point2 prefCenter,
            float w,
            float h,
            float gapPx,
            float viewW,
            float viewH,
            IReadOnlyList<LayoutRect> placed,
            IReadOnlyList<LayoutRect> reserved,
            out bool hasOverlap)
        {
            const float Pad = ViewportPad;
            float halfW = w * 0.5f;
            float halfH = h * 0.5f;
            float minX = Pad + halfW;
            float maxX = Math.Max(minX, viewW - Pad - halfW);
            float minY = Pad + halfH;
            float maxY = Math.Max(minY, viewH - Pad - halfH);
            int placedCount = placed != null ? placed.Count : 0;
            int reservedCount = reserved != null ? reserved.Count : 0;

            Point2 ClampCenter(float cx, float cy)
            {
                return new Point2(
                    Math.Max(minX, Math.Min(maxX, cx)),
                    Math.Max(minY, Math.Min(maxY, cy)));
            }

            // D5-M6: Check drawable viewport containment INDEPENDENTLY of existing placed rects so an oversized
            // pill (e.g. 100px wide on an 80px viewport) is NEVER reported as fitting without overlap!
            if (w > viewW - Pad * 2f + 0.01f || h > viewH - Pad * 2f + 0.01f)
            {
                hasOverlap = true;
                return ClampCenter(prefCenter.X, prefCenter.Y);
            }

            float OverlapScore(Point2 c)
            {
                float l = (float)Math.Round(c.X - halfW);
                float t = (float)Math.Round(c.Y - halfH);
                float r = l + w;
                float b = t + h;
                float total = 0f;
                for (int i = 0; i < placedCount; i++)
                {
                    var pr = placed[i];
                    float ox = Math.Min(r, pr.XMax + 2f) - Math.Max(l, pr.XMin - 2f);
                    if (ox <= 0f) continue;
                    float oy = Math.Min(b, pr.YMax + gapPx) - Math.Max(t, pr.YMin - gapPx);
                    if (oy <= 0f) continue;
                    total += ox * oy;
                }
                for (int i = 0; i < reservedCount; i++)
                {
                    var rr = reserved[i];
                    float ox = Math.Min(r, rr.XMax + 2f) - Math.Max(l, rr.XMin - 2f);
                    if (ox <= 0f) continue;
                    float oy = Math.Min(b, rr.YMax + gapPx) - Math.Max(t, rr.YMin - gapPx);
                    if (oy <= 0f) continue;
                    total += ox * oy;
                }
                return total;
            }

            float stepY = h + gapPx;
            float stepX = w + 6f;
            Point2 bestCenter = ClampCenter(prefCenter.X, prefCenter.Y);
            float bestScore = OverlapScore(bestCenter);
            if (bestScore <= 0f)
            {
                hasOverlap = false;
                return bestCenter;
            }

            bool TryCandidate(float cx, float cy)
            {
                var cand = ClampCenter(cx, cy);
                float sc = OverlapScore(cand);
                if (sc < bestScore)
                {
                    bestScore = sc;
                    bestCenter = cand;
                    if (sc <= 0f) return true;
                }
                return false;
            }

            for (int k = 1; k <= 5; k++)
            {
                if (TryCandidate(prefCenter.X, prefCenter.Y - k * stepY)) { hasOverlap = false; return bestCenter; }
            }
            for (int k = 1; k <= 4; k++)
            {
                if (TryCandidate(prefCenter.X, prefCenter.Y + k * stepY)) { hasOverlap = false; return bestCenter; }
            }
            if (TryCandidate(prefCenter.X + stepX, prefCenter.Y)) { hasOverlap = false; return bestCenter; }
            if (TryCandidate(prefCenter.X - stepX, prefCenter.Y)) { hasOverlap = false; return bestCenter; }
            if (TryCandidate(prefCenter.X + stepX, prefCenter.Y - stepY)) { hasOverlap = false; return bestCenter; }
            if (TryCandidate(prefCenter.X - stepX, prefCenter.Y - stepY)) { hasOverlap = false; return bestCenter; }
            if (TryCandidate(prefCenter.X + stepX, prefCenter.Y + stepY)) { hasOverlap = false; return bestCenter; }
            if (TryCandidate(prefCenter.X - stepX, prefCenter.Y + stepY)) { hasOverlap = false; return bestCenter; }

            for (int col = 2; col <= 3; col++)
            {
                if (TryCandidate(prefCenter.X + col * stepX, prefCenter.Y)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(prefCenter.X - col * stepX, prefCenter.Y)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(prefCenter.X + col * stepX, prefCenter.Y - stepY)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(prefCenter.X - col * stepX, prefCenter.Y - stepY)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(prefCenter.X + col * stepX, prefCenter.Y + stepY)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(prefCenter.X - col * stepX, prefCenter.Y + stepY)) { hasOverlap = false; return bestCenter; }
            }

            // Bounded edge-adjacent search over at most the 6 most recently placed nearby rects (keeps work O(N), never cubic).
            float hGap = 4f;
            int inspected = 0;
            for (int i = placedCount - 1; i >= 0 && inspected < 6; i--)
            {
                var r = placed[i];
                if (Math.Abs(r.CenterX - prefCenter.X) > stepX * 4f || Math.Abs(r.CenterY - prefCenter.Y) > stepY * 5f)
                    continue;
                inspected++;
                if (TryCandidate(r.XMax + halfW + hGap, r.CenterY)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(r.XMin - halfW - hGap, r.CenterY)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(r.CenterX, r.YMin - halfH - gapPx)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(r.CenterX, r.YMax + halfH + gapPx)) { hasOverlap = false; return bestCenter; }
            }

            float maxAdjDx = stepX * 4f;
            float maxAdjDy = stepY * 5f;
            float prefLeft = prefCenter.X - halfW;
            float prefRight = prefCenter.X + halfW;
            float prefTop = prefCenter.Y - halfH;
            float prefBottom = prefCenter.Y + halfH;
            for (int i = 0; i < reservedCount; i++)
            {
                var r = reserved[i];
                bool overlapsPref = prefLeft < r.XMax + 2f && prefRight > r.XMin - 2f &&
                                    prefTop < r.YMax + gapPx && prefBottom > r.YMin - gapPx;
                bool nearPref = r.XMin - prefCenter.X <= maxAdjDx && prefCenter.X - r.XMax <= maxAdjDx &&
                                r.YMin - prefCenter.Y <= maxAdjDy && prefCenter.Y - r.YMax <= maxAdjDy;
                if (!overlapsPref && !nearPref)
                    continue;
                bool TryReservedAdj(float cx, float cy)
                {
                    if (!overlapsPref && (Math.Abs(cx - prefCenter.X) > maxAdjDx || Math.Abs(cy - prefCenter.Y) > maxAdjDy))
                        return false;
                    return TryCandidate(cx, cy);
                }
                if (TryReservedAdj(r.XMin - halfW - hGap, r.CenterY)) { hasOverlap = false; return bestCenter; }
                if (TryReservedAdj(r.XMax + halfW + hGap, r.CenterY)) { hasOverlap = false; return bestCenter; }
                if (TryReservedAdj(r.CenterX, r.YMax + halfH + gapPx)) { hasOverlap = false; return bestCenter; }
                if (TryReservedAdj(r.CenterX, r.YMin - halfH - gapPx)) { hasOverlap = false; return bestCenter; }
            }

            hasOverlap = bestScore > 0f;
            return bestCenter;
        }
    }
}
