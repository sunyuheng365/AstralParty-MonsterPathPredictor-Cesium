using System;
using System.Collections.Generic;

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
        internal readonly bool HasSnappedOrigin;
        internal readonly float SnappedLeft;
        internal readonly float SnappedTop;

        public bool IsValid => Kind != PlacementSlotKind.None;

        public PlacementSlot(PlacementSlotKind kind, int side, int shiftIndex)
            : this(kind, side, shiftIndex, false, 0f, 0f)
        {
        }

        internal PlacementSlot(PlacementSlotKind kind, int side, int shiftIndex, bool hasSnappedOrigin, float snappedLeft, float snappedTop)
        {
            Kind = kind;
            Side = side < 0 ? -1 : 1;
            ShiftIndex = shiftIndex;
            HasSnappedOrigin = hasSnappedOrigin;
            SnappedLeft = snappedLeft;
            SnappedTop = snappedTop;
        }

        internal PlacementSlot WithSnappedOrigin(float left, float top)
            => new PlacementSlot(Kind, Side, ShiftIndex, true, left, top);

        public bool Equals(PlacementSlot other) => Kind == other.Kind && Side == other.Side && ShiftIndex == other.ShiftIndex;
        public override bool Equals(object obj) => obj is PlacementSlot other && Equals(other);
        public override int GetHashCode() => unchecked((((int)Kind * 397) ^ Side) * 397 ^ ShiftIndex);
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
            IReadOnlyList<LayoutRect> extraReserved = null)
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

            bool OverlapsAnySnapped(float l, float t)
            {
                float r = l + w;
                float b = t + h;
                for (int i = 0; i < placedCount; i++)
                {
                    var pr = placed[i];
                    if (IsValidFiniteRect(pr) && l < pr.XMax + 2f && r > pr.XMin - 2f && t < pr.YMax + gapPx && b > pr.YMin - gapPx)
                        return true;
                }
                for (int i = 0; i < reservedCount; i++)
                {
                    var rr = reserved[i];
                    if (IsValidFiniteRect(rr) && l < rr.XMax + 2f && r > rr.XMin - 2f && t < rr.YMax + gapPx && b > rr.YMin - gapPx)
                        return true;
                }
                for (int i = 0; i < extraReservedCount; i++)
                {
                    var er = extraReserved[i];
                    if (IsValidFiniteRect(er) && l < er.XMax + 2f && r > er.XMin - 2f && t < er.YMax + gapPx && b > er.YMin - gapPx)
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

            bool TryLocal(float cx, float cy, int sideTag, PlacementSlot slot)
            {
                return TryLocalSnapped(SnapLeft(cx), SnapTop(cy), sideTag, slot);
            }

            float shiftUnitY = h + gapPx;
            float shiftUnitX = w + 6f;
            float aboveY = tilePt.Y - vertOffset;
            float belowY = tilePt.Y + vertOffset;

            // 0) Retain previous accepted semantic slot while still valid & tethered (eliminates 1px obstacle jumps & dense-exit oscillation!)
            if (previousSlot.IsValid)
            {
                float prevX = 0f, prevY = 0f;
                bool validPrevIdx = false;
                switch (previousSlot.Kind)
                {
                    case PlacementSlotKind.TightSide:
                        if (previousSlot.ShiftIndex >= 0 && previousSlot.ShiftIndex < LocalTightYShifts.Length)
                        {
                            prevX = tilePt.X + previousSlot.Side * sideOffset;
                            prevY = preferredY + LocalTightYShifts[previousSlot.ShiftIndex] * shiftUnitY;
                            validPrevIdx = true;
                        }
                        break;
                    case PlacementSlotKind.Above:
                        if (previousSlot.ShiftIndex >= 0 && previousSlot.ShiftIndex < LocalHorizShifts.Length)
                        {
                            prevX = tilePt.X + (previousSlot.Side * LocalHorizShifts[previousSlot.ShiftIndex]) * shiftUnitX;
                            prevY = aboveY;
                            validPrevIdx = true;
                        }
                        break;
                    case PlacementSlotKind.Below:
                        if (previousSlot.ShiftIndex >= 0 && previousSlot.ShiftIndex < LocalHorizShifts.Length)
                        {
                            prevX = tilePt.X + (previousSlot.Side * LocalHorizShifts[previousSlot.ShiftIndex]) * shiftUnitX;
                            prevY = belowY;
                            validPrevIdx = true;
                        }
                        break;
                    case PlacementSlotKind.FarSide:
                        if (previousSlot.ShiftIndex >= 0 && previousSlot.ShiftIndex < LocalFarYShifts.Length)
                        {
                            prevX = tilePt.X + previousSlot.Side * sideOffset;
                            prevY = preferredY + LocalFarYShifts[previousSlot.ShiftIndex] * shiftUnitY;
                            validPrevIdx = true;
                        }
                        break;
                }
                bool preferSnappedPrev = previousSlot.HasSnappedOrigin &&
                    (!validPrevIdx ||
                     Math.Abs(SnapLeft(prevX) - previousSlot.SnappedLeft) > 2f ||
                     Math.Abs(SnapTop(prevY) - previousSlot.SnappedTop) > 2f);
                bool retainedPrev = preferSnappedPrev
                    ? (TryLocalSnapped(previousSlot.SnappedLeft, previousSlot.SnappedTop, previousSlot.Side, previousSlot) ||
                       (validPrevIdx && TryLocal(prevX, prevY, previousSlot.Side, previousSlot)))
                    : ((validPrevIdx && TryLocal(prevX, prevY, previousSlot.Side, previousSlot)) ||
                       (previousSlot.HasSnappedOrigin &&
                        TryLocalSnapped(previousSlot.SnappedLeft, previousSlot.SnappedTop, previousSlot.Side, previousSlot)));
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
            out PlacementSlot chosenSlot)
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
                out chosenSide, out chosenSlot, out bool hasOverlap, extraReserved);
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
            chosenSlot = chosenSlot.WithSnappedOrigin(groupLeft, groupTop);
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
            outCenters?.Clear();
            groupBounds = default;
            int firstSide = preferredSide < 0 ? -1 : 1;
            chosenSide = firstSide;
            chosenSlot = default;
            hadOverlap = true;
            if (outCenters == null || !ValidateStackInputs(
                tilePt, cardSizes, stackGap, cardGap, sideGapPx, card0PrefY, maxTetherPx, viewW, viewH,
                out float stackW, out float stackH))
            {
                return false;
            }

            int placedCount = placed != null ? placed.Count : 0;
            int controlCount = reservedControls != null ? reservedControls.Count : 0;
            int markerCount = markerRects != null ? markerRects.Count : 0;

            if (PlaceSameTileStackGroupInternal(
                tilePt, preferredSide, cardSizes, stackGap, cardGap, sideGapPx, card0PrefY, maxTetherPx,
                viewW, viewH, placed, reservedControls, markerRects, previousSlot,
                outCenters, out groupBounds, out chosenSide, out chosenSlot))
            {
                if (previousSlot.IsValid && previousSlot.HasSnappedOrigin &&
                    (Math.Abs(groupBounds.XMin - previousSlot.SnappedLeft) > 4f ||
                     Math.Abs(groupBounds.YMin - previousSlot.SnappedTop) > 4f) &&
                    AreSnappedMembersValidAndTethered(previousSlot.SnappedLeft, previousSlot.SnappedTop, stackW, stackH, tilePt, cardSizes, stackGap, maxTetherPx, viewW, viewH) &&
                    SumMemberOverlapArea(previousSlot.SnappedLeft, previousSlot.SnappedTop, cardSizes, stackGap, reservedControls, controlCount) <= 0.0 &&
                    SumMemberOverlapArea(previousSlot.SnappedLeft, previousSlot.SnappedTop, cardSizes, stackGap, markerRects, markerCount) <= 0.0 &&
                    SumMemberOverlapArea(previousSlot.SnappedLeft, previousSlot.SnappedTop, cardSizes, stackGap, placed, placedCount) <= 0.0)
                {
                    outCenters.Clear();
                    float pl = previousSlot.SnappedLeft;
                    float pt = previousSlot.SnappedTop;
                    float pyCursor = pt;
                    float pBottom = pt + stackH;
                    for (int i = 0; i < cardSizes.Count; i++)
                    {
                        float cw = cardSizes[i].X;
                        float ch = cardSizes[i].Y;
                        float cardTop = (float)Math.Round(pyCursor);
                        if (cardTop + ch > pBottom) pBottom = cardTop + ch;
                        outCenters.Add(new Point2(pl + cw * 0.5f, cardTop + ch * 0.5f));
                        pyCursor += ch + stackGap;
                    }
                    groupBounds = new LayoutRect(pl, pt, stackW, pBottom - pt);
                    chosenSide = previousSlot.Side;
                    chosenSlot = previousSlot.WithSnappedOrigin(pl, pt);
                }
                hadOverlap = false;
                return true;
            }

            float halfW = stackW * 0.5f;
            float halfH = stackH * 0.5f;
            ComputeExactIntViewportBounds(stackW, stackH, viewW, viewH, out float minIntLeft, out float maxIntLeft, out float minIntTop, out float maxIntTop);
            if (maxIntLeft < minIntLeft || maxIntTop < minIntTop)
                return false;

            float sideOffset = sideGapPx + halfW;
            float vertOffset = Math.Max(14f, Math.Min(20f, sideGapPx)) + halfH;
            float groupPrefY = card0PrefY - cardSizes[0].Y * 0.5f + halfH;
            float prefTop = (float)Math.Round(groupPrefY - halfH);
            float shiftUnitY = stackH + cardGap;
            float shiftUnitX = stackW + 6f;
            float aboveY = tilePt.Y - vertOffset;
            float belowY = tilePt.Y + vertOffset;
            float tetherLimit = maxTetherPx;

            float SnapLeft(float cx) => Math.Max(minIntLeft, Math.Min(maxIntLeft, (float)Math.Round(cx - halfW)));
            float SnapTop(float cy) => Math.Max(minIntTop, Math.Min(maxIntTop, (float)Math.Round(cy - halfH)));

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

            void ConsiderSnapped(float l, float t, int sideTag, PlacementSlot slot, bool isPrev)
            {
                if (!AreSnappedMembersValidAndTethered(l, t, stackW, stackH, tilePt, cardSizes, stackGap, tetherLimit, viewW, viewH))
                    return;

                float b = t + stackH;
                if (cardSizes.Count > 1)
                {
                    float lastTop = (float)Math.Round(t + (stackH - cardSizes[cardSizes.Count - 1].Y));
                    float lastBot = lastTop + cardSizes[cardSizes.Count - 1].Y;
                    if (lastBot > b) b = lastBot;
                }
                float edgeDist = EdgeDistanceToPoint(new Point2(l + halfW, (t + b) * 0.5f), stackW, b - t, tilePt);

                // Score actual snapped member rectangles rather than the widest enclosing bounding box (Astra R2 M4).
                double ctrlOverlap = SumMemberOverlapArea(l, t, cardSizes, stackGap, reservedControls, controlCount);
                double markerOverlap = SumMemberOverlapArea(l, t, cardSizes, stackGap, markerRects, markerCount);
                double cardOverlap = SumMemberOverlapArea(l, t, cardSizes, stackGap, placed, placedCount);
                bool paddedClear = ctrlOverlap <= 0.0 && markerOverlap <= 0.0 && cardOverlap <= 0.0 &&
                    !HasAnyPaddedMemberOverlap(l, t, cardSizes, stackGap, 2f, cardGap, reservedControls, controlCount) &&
                    !HasAnyPaddedMemberOverlap(l, t, cardSizes, stackGap, 2f, cardGap, markerRects, markerCount) &&
                    !HasAnyPaddedMemberOverlap(l, t, cardSizes, stackGap, 2f, cardGap, placed, placedCount);

                if (!hasBest)
                {
                    AcceptBest(ctrlOverlap, markerOverlap, cardOverlap, paddedClear, edgeDist, l, t, sideTag, slot, isPrev);
                    return;
                }

                // Zero interactive control overlap strictly beats ANY positive control overlap (even <0.5 px^2 or previousSlot).
                bool curCtrlClear = ctrlOverlap <= 0.0;
                bool bestCtrlClear = bestCtrlOverlap <= 0.0;
                if (curCtrlClear != bestCtrlClear)
                {
                    if (curCtrlClear)
                        AcceptBest(ctrlOverlap, markerOverlap, cardOverlap, paddedClear, edgeDist, l, t, sideTag, slot, isPrev);
                    return;
                }

                // Strict priority: reserved interactive UI controls -> tile markers -> placed cards -> gap padding -> tether distance.
                double ctrlMargin = bestIsPrev && !isPrev ? 0.5 : 1e-3;
                if (ctrlOverlap < bestCtrlOverlap - ctrlMargin)
                {
                    AcceptBest(ctrlOverlap, markerOverlap, cardOverlap, paddedClear, edgeDist, l, t, sideTag, slot, isPrev);
                    return;
                }
                if (ctrlOverlap > bestCtrlOverlap + ctrlMargin)
                    return;

                bool curMarkerClear = markerOverlap <= 0.0;
                bool bestMarkerClear = bestMarkerOverlap <= 0.0;
                if ((!bestIsPrev || isPrev) && curMarkerClear != bestMarkerClear)
                {
                    if (curMarkerClear)
                        AcceptBest(ctrlOverlap, markerOverlap, cardOverlap, paddedClear, edgeDist, l, t, sideTag, slot, isPrev);
                    return;
                }

                double markerMargin = bestIsPrev && !isPrev ? 16.0 : 0.5;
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

                if (!bestIsPrev && edgeDist < bestEdgeDist - 0.5f)
                    AcceptBest(ctrlOverlap, markerOverlap, cardOverlap, paddedClear, edgeDist, l, t, sideTag, slot, isPrev);
            }

            void Consider(float rawCx, float rawCy, int sideTag, PlacementSlot slot, bool isPrev)
            {
                ConsiderSnapped(SnapLeft(rawCx), SnapTop(rawCy), sideTag, slot, isPrev);
            }

            void ProbeColumnObstacleYs(float l, int sideTag, PlacementSlot slot, float topLo, float topHi, IReadOnlyList<LayoutRect> rects, int rectCount)
            {
                if (rectCount <= 0) return;
                float padTopLo = topLo - cardGap;
                float padBotHi = topHi + stackH + cardGap;
                for (int ri = 0; ri < rectCount; ri++)
                {
                    var rr = rects[ri];
                    if (!IsValidFiniteRect(rr) ||
                        l >= rr.XMax + 2f || l + stackW <= rr.XMin - 2f ||
                        rr.YMax < padTopLo || rr.YMin > padBotHi)
                    {
                        continue;
                    }
                    float offsetY = 0f;
                    for (int m = 0; m < cardSizes.Count; m++)
                    {
                        float ch = cardSizes[m].Y;
                        float clearAbove = (float)Math.Floor(rr.YMin - offsetY - ch);
                        if (clearAbove >= topLo && clearAbove <= topHi)
                            ConsiderSnapped(l, clearAbove, sideTag, slot, isPrev: false);
                        if (cardSizes.Count > 1 && clearAbove - 1f >= topLo && clearAbove - 1f <= topHi)
                            ConsiderSnapped(l, clearAbove - 1f, sideTag, slot, isPrev: false);
                        if (cardGap > 0f)
                        {
                            float clearAbovePad = (float)Math.Floor(rr.YMin - cardGap - offsetY - ch);
                            if (clearAbovePad != clearAbove && clearAbovePad >= topLo && clearAbovePad <= topHi)
                                ConsiderSnapped(l, clearAbovePad, sideTag, slot, isPrev: false);
                            if (cardSizes.Count > 1 && clearAbovePad - 1f >= topLo && clearAbovePad - 1f <= topHi)
                                ConsiderSnapped(l, clearAbovePad - 1f, sideTag, slot, isPrev: false);
                        }
                        float clearBelow = (float)Math.Ceiling(rr.YMax - offsetY);
                        if (clearBelow >= topLo && clearBelow <= topHi)
                            ConsiderSnapped(l, clearBelow, sideTag, slot, isPrev: false);
                        if (cardSizes.Count > 1 && clearBelow + 1f >= topLo && clearBelow + 1f <= topHi)
                            ConsiderSnapped(l, clearBelow + 1f, sideTag, slot, isPrev: false);
                        if (cardGap > 0f)
                        {
                            float clearBelowPad = (float)Math.Ceiling(rr.YMax + cardGap - offsetY);
                            if (clearBelowPad != clearBelow && clearBelowPad >= topLo && clearBelowPad <= topHi)
                                ConsiderSnapped(l, clearBelowPad, sideTag, slot, isPrev: false);
                            if (cardSizes.Count > 1 && clearBelowPad + 1f >= topLo && clearBelowPad + 1f <= topHi)
                                ConsiderSnapped(l, clearBelowPad + 1f, sideTag, slot, isPrev: false);
                        }
                        offsetY += ch + stackGap;
                    }
                }
            }

            void ProbeFeasibleColumn(float candL, int sideTag)
            {
                float l = Math.Max(minIntLeft, Math.Min(maxIntLeft, (float)Math.Round(candL)));
                if (!TryComputeFeasibleStackTopRange(l, tilePt, cardSizes, stackGap, tetherLimit, minIntTop, maxIntTop, viewW, viewH, stackW, stackH, out float topLo, out float topHi))
                    return;
                var slot = new PlacementSlot(PlacementSlotKind.TightSide, sideTag, 0);
                float clampedPref = Math.Max(topLo, Math.Min(topHi, prefTop));
                float midTop = (float)Math.Round((topLo + topHi) * 0.5f);
                ConsiderSnapped(l, clampedPref, sideTag, slot, isPrev: false);
                ConsiderSnapped(l, midTop, sideTag, slot, isPrev: false);
                ConsiderSnapped(l, topLo, sideTag, slot, isPrev: false);
                ConsiderSnapped(l, topHi, sideTag, slot, isPrev: false);
                if (topLo + 1f <= topHi) ConsiderSnapped(l, topLo + 1f, sideTag, slot, isPrev: false);
                if (topHi - 1f >= topLo) ConsiderSnapped(l, topHi - 1f, sideTag, slot, isPrev: false);
                ProbeColumnObstacleYs(l, sideTag, slot, topLo, topHi, reservedControls, controlCount);
                ProbeColumnObstacleYs(l, sideTag, slot, topLo, topHi, markerRects, markerCount);
                ProbeColumnObstacleYs(l, sideTag, slot, topLo, topHi, placed, placedCount);
            }

            void ProbeFeasibleRowExtremes(float candT)
            {
                float t = Math.Max(minIntTop, Math.Min(maxIntTop, (float)Math.Round(candT)));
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

            void ProbeObstacleColumns(IReadOnlyList<LayoutRect> rects, int rectCount, float envYMin, float envYMax)
            {
                for (int ri = 0; ri < rectCount; ri++)
                {
                    var rr = rects[ri];
                    if (!IsValidFiniteRect(rr) || rr.YMax < envYMin || rr.YMin > envYMax) continue;
                    for (int m = 0; m < cardSizes.Count; m++)
                    {
                        float cw = cardSizes[m].X;
                        bool dupWidth = false;
                        for (int prev = 0; prev < m; prev++)
                        {
                            if (Math.Abs(cardSizes[prev].X - cw) < 0.001f) { dupWidth = true; break; }
                        }
                        if (dupWidth) continue;
                        float clearLeft = (float)Math.Floor(rr.XMin - cw);
                        if (clearLeft >= minIntLeft && clearLeft <= maxIntLeft)
                            ProbeFeasibleColumn(clearLeft, -1);
                        float clearLeftPad = (float)Math.Floor(rr.XMin - 2f - cw);
                        if (clearLeftPad != clearLeft && clearLeftPad >= minIntLeft && clearLeftPad <= maxIntLeft)
                            ProbeFeasibleColumn(clearLeftPad, -1);
                    }
                    float clearRight = (float)Math.Ceiling(rr.XMax);
                    if (clearRight >= minIntLeft && clearRight <= maxIntLeft)
                        ProbeFeasibleColumn(clearRight, 1);
                    float clearRightPad = (float)Math.Ceiling(rr.XMax + 2f);
                    if (clearRightPad != clearRight && clearRightPad >= minIntLeft && clearRightPad <= maxIntLeft)
                        ProbeFeasibleColumn(clearRightPad, 1);
                }
            }

            void ProbeObstacleRowExtremes(IReadOnlyList<LayoutRect> rects, int rectCount, float envXMin, float envXMax)
            {
                for (int ri = 0; ri < rectCount; ri++)
                {
                    var rr = rects[ri];
                    if (!IsValidFiniteRect(rr) || rr.XMax < envXMin || rr.XMin > envXMax) continue;
                    float offsetY = 0f;
                    for (int m = 0; m < cardSizes.Count; m++)
                    {
                        float ch = cardSizes[m].Y;
                        ProbeFeasibleRowExtremes((float)Math.Floor(rr.YMin - offsetY - ch));
                        ProbeFeasibleRowExtremes((float)Math.Ceiling(rr.YMax - offsetY));
                        ProbeFeasibleRowExtremes((float)Math.Floor(rr.YMin - offsetY));
                        ProbeFeasibleRowExtremes((float)Math.Ceiling(rr.YMax - offsetY - ch));
                        if (cardGap > 0f)
                        {
                            ProbeFeasibleRowExtremes((float)Math.Floor(rr.YMin - cardGap - offsetY - ch));
                            ProbeFeasibleRowExtremes((float)Math.Ceiling(rr.YMax + cardGap - offsetY));
                        }
                        offsetY += ch + stackGap;
                    }
                }
            }

            if (previousSlot.IsValid)
            {
                float prevX = 0f, prevY = 0f;
                bool validPrevIdx = false;
                switch (previousSlot.Kind)
                {
                    case PlacementSlotKind.TightSide:
                        if (previousSlot.ShiftIndex >= 0 && previousSlot.ShiftIndex < LocalTightYShifts.Length)
                        {
                            prevX = tilePt.X + previousSlot.Side * sideOffset;
                            prevY = groupPrefY + LocalTightYShifts[previousSlot.ShiftIndex] * shiftUnitY;
                            validPrevIdx = true;
                        }
                        break;
                    case PlacementSlotKind.Above:
                        if (previousSlot.ShiftIndex >= 0 && previousSlot.ShiftIndex < LocalHorizShifts.Length)
                        {
                            prevX = tilePt.X + (previousSlot.Side * LocalHorizShifts[previousSlot.ShiftIndex]) * shiftUnitX;
                            prevY = aboveY;
                            validPrevIdx = true;
                        }
                        break;
                    case PlacementSlotKind.Below:
                        if (previousSlot.ShiftIndex >= 0 && previousSlot.ShiftIndex < LocalHorizShifts.Length)
                        {
                            prevX = tilePt.X + (previousSlot.Side * LocalHorizShifts[previousSlot.ShiftIndex]) * shiftUnitX;
                            prevY = belowY;
                            validPrevIdx = true;
                        }
                        break;
                    case PlacementSlotKind.FarSide:
                        if (previousSlot.ShiftIndex >= 0 && previousSlot.ShiftIndex < LocalFarYShifts.Length)
                        {
                            prevX = tilePt.X + previousSlot.Side * sideOffset;
                            prevY = groupPrefY + LocalFarYShifts[previousSlot.ShiftIndex] * shiftUnitY;
                            validPrevIdx = true;
                        }
                        break;
                }
                bool preferSnappedPrev = previousSlot.HasSnappedOrigin &&
                    (!validPrevIdx ||
                     Math.Abs(SnapLeft(prevX) - previousSlot.SnappedLeft) > 2f ||
                     Math.Abs(SnapTop(prevY) - previousSlot.SnappedTop) > 2f);
                if (preferSnappedPrev)
                {
                    ConsiderSnapped(previousSlot.SnappedLeft, previousSlot.SnappedTop, previousSlot.Side, previousSlot, isPrev: true);
                    if (validPrevIdx) Consider(prevX, prevY, previousSlot.Side, previousSlot, isPrev: true);
                }
                else
                {
                    if (validPrevIdx) Consider(prevX, prevY, previousSlot.Side, previousSlot, isPrev: true);
                    if (previousSlot.HasSnappedOrigin)
                        ConsiderSnapped(previousSlot.SnappedLeft, previousSlot.SnappedTop, previousSlot.Side, previousSlot, isPrev: true);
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
                float minCw = cardSizes[0].X;
                for (int m = 1; m < cardSizes.Count; m++)
                {
                    if (cardSizes[m].X < minCw) minCw = cardSizes[m].X;
                }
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
                ProbeObstacleColumns(reservedControls, controlCount, envYMin, envYMax);
                ProbeObstacleColumns(markerRects, markerCount, envYMin, envYMax);
                ProbeObstacleColumns(placed, placedCount, envYMin, envYMax);

                if (!hasBest || bestCtrlOverlap > 0.0 || bestMarkerOverlap > 0.0 || bestCardOverlap > 0.0 || (!bestIsPrev && !bestPaddedClear))
                {
                    float envXMin = tilePt.X - tetherLimit - stackW - 3f;
                    float envXMax = tilePt.X + tetherLimit + stackW + 3f;
                    ProbeFeasibleRowExtremes(minIntTop);
                    if (maxIntTop != minIntTop) ProbeFeasibleRowExtremes(maxIntTop);
                    ProbeFeasibleRowExtremes(prefTop);
                    ProbeObstacleRowExtremes(reservedControls, controlCount, envXMin, envXMax);
                    if (!hasBest || bestCtrlOverlap <= 0.0)
                    {
                        ProbeObstacleRowExtremes(markerRects, markerCount, envXMin, envXMax);
                        ProbeObstacleRowExtremes(placed, placedCount, envXMin, envXMax);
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
                return false;

            hadOverlap = bestCtrlOverlap > 0.0 || bestMarkerOverlap > 0.0 || bestCardOverlap > 0.0;
            chosenSide = bestSide;
            chosenSlot = bestSlot.WithSnappedOrigin(bestLeft, bestTop);
            float cursorYOut = bestTop;
            float outBottom = bestTop + stackH;
            for (int i = 0; i < cardSizes.Count; i++)
            {
                float cw = cardSizes[i].X;
                float ch = cardSizes[i].Y;
                float cardTop = (float)Math.Round(cursorYOut);
                if (cardTop + ch > outBottom) outBottom = cardTop + ch;
                outCenters.Add(new Point2(bestLeft + cw * 0.5f, cardTop + ch * 0.5f));
                cursorYOut += ch + stackGap;
            }
            groupBounds = new LayoutRect(bestLeft, bestTop, stackW, outBottom - bestTop);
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

                        bool TryAltCol(float candL, out SameTileSubStackPlacement sec)
                        {
                            sec = null;
                            if (candL < fMinL || candL > fMaxL) return false;
                            scratch.SliceSizes.Clear();
                            for (int k = 0; k < fCount; k++) scratch.SliceSizes.Add(cardSizes[fStart + k]);
                            if (!TryComputeFeasibleStackTopRange(candL, tilePt, scratch.SliceSizes, stackGap, maxTetherPx, fMinT, fMaxT, viewW, viewH, fW, fH, out float tLo, out float tHi))
                                return false;
                            return TryAltFirst(candL, tLo, out sec) || (tHi != tLo && TryAltFirst(candL, tHi, out sec));
                        }

                        for (int ci = 0; ci < controlCount; ci++)
                        {
                            var rr = reservedControls[ci];
                            if (!IsValidFiniteRect(rr)) continue;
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

            for (int i = 0; i < reservedCount; i++)
            {
                var r = reserved[i];
                if (TryCandidate(r.XMin - halfW - hGap, r.CenterY)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(r.XMax + halfW + hGap, r.CenterY)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(r.CenterX, r.YMax + halfH + gapPx)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(r.CenterX, r.YMin - halfH - gapPx)) { hasOverlap = false; return bestCenter; }
            }

            hasOverlap = bestScore > 0f;
            return bestCenter;
        }
    }
}
