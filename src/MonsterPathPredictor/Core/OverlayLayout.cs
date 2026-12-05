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
                if (validPrevIdx && TryLocal(prevX, prevY, previousSlot.Side, previousSlot))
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

            if (PlaceSameTileStackGroupInternal(
                tilePt, preferredSide, cardSizes, stackGap, cardGap, sideGapPx, card0PrefY, maxTetherPx,
                viewW, viewH, placed, reservedControls, markerRects, previousSlot,
                outCenters, out groupBounds, out chosenSide, out chosenSlot))
            {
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
            int placedCount = placed != null ? placed.Count : 0;
            int controlCount = reservedControls != null ? reservedControls.Count : 0;
            int markerCount = markerRects != null ? markerRects.Count : 0;

            float SnapLeft(float cx) => Math.Max(minIntLeft, Math.Min(maxIntLeft, (float)Math.Round(cx - halfW)));
            float SnapTop(float cy) => Math.Max(minIntTop, Math.Min(maxIntTop, (float)Math.Round(cy - halfH)));

            bool hasBest = false;
            double bestCtrlOverlap = double.PositiveInfinity;
            double bestMarkerOverlap = double.PositiveInfinity;
            double bestCardOverlap = double.PositiveInfinity;
            float bestEdgeDist = float.PositiveInfinity;
            float bestLeft = 0f;
            float bestTop = 0f;
            int bestSide = firstSide;
            PlacementSlot bestSlot = default;
            bool bestIsPrev = false;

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

                if (!hasBest)
                {
                    hasBest = true;
                    bestCtrlOverlap = ctrlOverlap; bestMarkerOverlap = markerOverlap; bestCardOverlap = cardOverlap;
                    bestEdgeDist = edgeDist; bestLeft = l; bestTop = t; bestSide = sideTag; bestSlot = slot; bestIsPrev = isPrev;
                    return;
                }

                // Zero interactive control overlap strictly beats ANY positive control overlap (even <0.5 px^2 or previousSlot).
                bool curCtrlClear = ctrlOverlap <= 0.0;
                bool bestCtrlClear = bestCtrlOverlap <= 0.0;
                if (curCtrlClear != bestCtrlClear)
                {
                    if (curCtrlClear)
                    {
                        bestCtrlOverlap = ctrlOverlap; bestMarkerOverlap = markerOverlap; bestCardOverlap = cardOverlap;
                        bestEdgeDist = edgeDist; bestLeft = l; bestTop = t; bestSide = sideTag; bestSlot = slot; bestIsPrev = isPrev;
                    }
                    return;
                }

                // Strict priority: reserved interactive UI controls -> tile markers -> placed cards -> tether distance.
                if (ctrlOverlap < bestCtrlOverlap - 0.5)
                {
                    bestCtrlOverlap = ctrlOverlap; bestMarkerOverlap = markerOverlap; bestCardOverlap = cardOverlap;
                    bestEdgeDist = edgeDist; bestLeft = l; bestTop = t; bestSide = sideTag; bestSlot = slot; bestIsPrev = isPrev;
                    return;
                }
                if (ctrlOverlap > bestCtrlOverlap + 0.5)
                    return;

                double markerMargin = bestIsPrev ? 16.0 : 0.5;
                if (markerOverlap < bestMarkerOverlap - markerMargin)
                {
                    bestCtrlOverlap = ctrlOverlap; bestMarkerOverlap = markerOverlap; bestCardOverlap = cardOverlap;
                    bestEdgeDist = edgeDist; bestLeft = l; bestTop = t; bestSide = sideTag; bestSlot = slot; bestIsPrev = isPrev;
                    return;
                }
                if (markerOverlap > bestMarkerOverlap + 0.5)
                    return;

                double cardMargin = bestIsPrev ? 64.0 : 0.5;
                if (cardOverlap < bestCardOverlap - cardMargin ||
                    (!bestIsPrev && Math.Abs(cardOverlap - bestCardOverlap) <= 0.5 && edgeDist < bestEdgeDist - 0.5f))
                {
                    bestCtrlOverlap = ctrlOverlap; bestMarkerOverlap = markerOverlap; bestCardOverlap = cardOverlap;
                    bestEdgeDist = edgeDist; bestLeft = l; bestTop = t; bestSide = sideTag; bestSlot = slot; bestIsPrev = isPrev;
                }
            }

            void Consider(float rawCx, float rawCy, int sideTag, PlacementSlot slot, bool isPrev)
            {
                ConsiderSnapped(SnapLeft(rawCx), SnapTop(rawCy), sideTag, slot, isPrev);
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
                for (int ci = 0; ci < controlCount; ci++)
                {
                    var rr = reservedControls[ci];
                    if (!IsValidFiniteRect(rr)) continue;
                    float offsetY = 0f;
                    for (int m = 0; m < cardSizes.Count; m++)
                    {
                        float ch = cardSizes[m].Y;
                        float clearAbove = (float)Math.Floor(rr.YMin - offsetY - ch);
                        if (clearAbove >= topLo && clearAbove <= topHi)
                            ConsiderSnapped(l, clearAbove, sideTag, slot, isPrev: false);
                        if (cardSizes.Count > 1 && clearAbove - 1f >= topLo && clearAbove - 1f <= topHi)
                            ConsiderSnapped(l, clearAbove - 1f, sideTag, slot, isPrev: false);
                        float clearBelow = (float)Math.Ceiling(rr.YMax - offsetY);
                        if (clearBelow >= topLo && clearBelow <= topHi)
                            ConsiderSnapped(l, clearBelow, sideTag, slot, isPrev: false);
                        if (cardSizes.Count > 1 && clearBelow + 1f >= topLo && clearBelow + 1f <= topHi)
                            ConsiderSnapped(l, clearBelow + 1f, sideTag, slot, isPrev: false);
                        offsetY += ch + stackGap;
                    }
                }
            }

            if (previousSlot.IsValid)
            {
                switch (previousSlot.Kind)
                {
                    case PlacementSlotKind.TightSide:
                        if (previousSlot.ShiftIndex >= 0 && previousSlot.ShiftIndex < LocalTightYShifts.Length)
                            Consider(tilePt.X + previousSlot.Side * sideOffset, groupPrefY + LocalTightYShifts[previousSlot.ShiftIndex] * shiftUnitY, previousSlot.Side, previousSlot, isPrev: true);
                        break;
                    case PlacementSlotKind.Above:
                        if (previousSlot.ShiftIndex >= 0 && previousSlot.ShiftIndex < LocalHorizShifts.Length)
                            Consider(tilePt.X + (previousSlot.Side * LocalHorizShifts[previousSlot.ShiftIndex]) * shiftUnitX, aboveY, previousSlot.Side, previousSlot, isPrev: true);
                        break;
                    case PlacementSlotKind.Below:
                        if (previousSlot.ShiftIndex >= 0 && previousSlot.ShiftIndex < LocalHorizShifts.Length)
                            Consider(tilePt.X + (previousSlot.Side * LocalHorizShifts[previousSlot.ShiftIndex]) * shiftUnitX, belowY, previousSlot.Side, previousSlot, isPrev: true);
                        break;
                    case PlacementSlotKind.FarSide:
                        if (previousSlot.ShiftIndex >= 0 && previousSlot.ShiftIndex < LocalFarYShifts.Length)
                            Consider(tilePt.X + previousSlot.Side * sideOffset, groupPrefY + LocalFarYShifts[previousSlot.ShiftIndex] * shiftUnitY, previousSlot.Side, previousSlot, isPrev: true);
                        break;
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

            // Probe exact feasible vertical intervals across preferred/opposite/centered columns and per-member control edges.
            ProbeFeasibleColumn(SnapLeft(prefSideX), firstSide);
            ProbeFeasibleColumn(SnapLeft(oppSideX), oppSide);
            if (!hasBest || bestCtrlOverlap > 0.0)
            {
                ProbeFeasibleColumn(SnapLeft(tilePt.X), firstSide);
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
                for (int ci = 0; ci < controlCount; ci++)
                {
                    var rr = reservedControls[ci];
                    if (!IsValidFiniteRect(rr)) continue;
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
                    }
                    float clearRight = (float)Math.Ceiling(rr.XMax);
                    if (clearRight >= minIntLeft && clearRight <= maxIntLeft)
                        ProbeFeasibleColumn(clearRight, 1);
                }
            }

            if (!hasBest)
                return false;

            hadOverlap = bestCtrlOverlap > 0.0 || bestMarkerOverlap > 0.0 || bestCardOverlap > 0.0;
            chosenSide = bestSide;
            chosenSlot = bestSlot;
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
                TempPlaced.Clear();
                Pages.Clear();
                AllCenters.Clear();
                for (int i = 0; i < PagePool.Count; i++) PagePool[i].Clear();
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
            int usedSubs = 0;
            int usedPages = 0;
            int cursor = 0;

            bool TryFitLargestSlice(int start, int side, IReadOnlyList<LayoutRect> curPlaced, out SameTileSubStackPlacement sub)
            {
                sub = null;
                float prefY = (cardPrefYs != null && start < cardPrefYs.Count && IsFinite(cardPrefYs[start]))
                    ? cardPrefYs[start]
                    : tilePt.Y;
                for (int take = n - start; take >= 1; take--)
                {
                    scratch.SliceSizes.Clear();
                    for (int k = 0; k < take; k++) scratch.SliceSizes.Add(cardSizes[start + k]);
                    if (PlaceSameTileStackGroupBestEffort(
                        tilePt, side, scratch.SliceSizes, stackGap, cardGap, sideGapPx, prefY, maxTetherPx,
                        viewW, viewH, curPlaced, reservedControls, markerRects, default,
                        scratch.CentersBuf, out LayoutRect bounds, out int chosenSide, out _, out _))
                    {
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
                        for (int k = 0; k < scratch.CentersBuf.Count; k++)
                            scratch.AllCenters.Add(scratch.CentersBuf[k]);
                        sub.StartIndex = start;
                        sub.Count = take;
                        sub.Bounds = bounds;
                        sub.ChosenSide = chosenSide;
                        sub.CenterOffset = centerOffset;
                        return true;
                    }
                }
                return false;
            }

            while (cursor < n)
            {
                if (!TryFitLargestSlice(cursor, firstSide, placed, out var firstSub))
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
                    int savedCenters = scratch.AllCenters.Count;
                    int savedSubs = usedSubs;
                    if (TryFitLargestSlice(cursor, oppSide, scratch.TempPlaced, out var secondSub) &&
                        !secondSub.Bounds.Intersects(firstSub.Bounds))
                    {
                        page.Add(secondSub);
                        cursor += secondSub.Count;
                    }
                    else
                    {
                        if (scratch.AllCenters.Count > savedCenters)
                            scratch.AllCenters.RemoveRange(savedCenters, scratch.AllCenters.Count - savedCenters);
                        usedSubs = savedSubs;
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
