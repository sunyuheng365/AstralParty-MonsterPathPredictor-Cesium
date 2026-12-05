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
            int firstSide = preferredSide < 0 ? -1 : 1;
            float sideOffset = sideGapPx + halfW;
            float vertOffset = Math.Max(14f, Math.Min(20f, sideGapPx)) + halfH;
            float tetherLimit = Math.Max(0f, maxTetherPx);

            Point2 ClampCenter(float cx, float cy) => new Point2(
                Math.Max(minX, Math.Min(maxX, cx)),
                Math.Max(minY, Math.Min(maxY, cy)));

            chosenSide = firstSide;
            chosenSlot = default;
            Point2 fallbackCenter = ClampCenter(tilePt.X + firstSide * sideOffset, preferredY);
            if (w > viewW - Pad * 2f + 0.01f || h > viewH - Pad * 2f + 0.01f)
            {
                hasOverlap = true;
                return fallbackCenter;
            }

            bool OverlapsAny(Point2 c)
            {
                float l = (float)Math.Round(c.X - halfW);
                float t = (float)Math.Round(c.Y - halfH);
                float r = l + w;
                float b = t + h;
                for (int i = 0; i < placedCount; i++)
                {
                    var pr = placed[i];
                    if (l < pr.XMax + 2f && r > pr.XMin - 2f && t < pr.YMax + gapPx && b > pr.YMin - gapPx)
                        return true;
                }
                for (int i = 0; i < reservedCount; i++)
                {
                    var rr = reserved[i];
                    if (l < rr.XMax + 2f && r > rr.XMin - 2f && t < rr.YMax + gapPx && b > rr.YMin - gapPx)
                        return true;
                }
                return false;
            }

            bool MembersWithinTether(Point2 groupCenter)
            {
                // Validate the FINAL pixel-snapped rectangle for both singletons and multi-card stacks
                // so rounding never pushes an accepted card past tetherLimit!
                float groupLeft = (float)Math.Round(groupCenter.X - halfW);
                float groupTop = (float)Math.Round(groupCenter.Y - halfH);
                var snappedGroupCenter = new Point2(groupLeft + halfW, groupTop + halfH);
                if (EdgeDistanceToPoint(snappedGroupCenter, w, h, tilePt) > tetherLimit)
                    return false;
                if (stackMemberSizes != null && stackMemberSizes.Count > 1)
                {
                    float cursorY = groupTop;
                    for (int i = 0; i < stackMemberSizes.Count; i++)
                    {
                        float cw = stackMemberSizes[i].X;
                        float ch = stackMemberSizes[i].Y;
                        var mc = new Point2(groupLeft + cw * 0.5f, cursorY + ch * 0.5f);
                        if (EdgeDistanceToPoint(mc, cw, ch, tilePt) > tetherLimit)
                            return false;
                        cursorY += ch + stackMemberGap;
                    }
                }
                return true;
            }

            Point2 accepted = fallbackCenter;
            int acceptedSide = firstSide;
            PlacementSlot acceptedSlot = default;
            bool TryLocal(float cx, float cy, int sideTag, PlacementSlot slot)
            {
                var cand = ClampCenter(cx, cy);
                if (!MembersWithinTether(cand))
                    return false;
                if (OverlapsAny(cand))
                    return false;
                float snappedLeft = (float)Math.Round(cand.X - halfW);
                float snappedTop = (float)Math.Round(cand.Y - halfH);
                accepted = new Point2(snappedLeft + halfW, snappedTop + halfH);
                acceptedSide = sideTag;
                acceptedSlot = slot;
                return true;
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
            outCenters.Clear();
            groupBounds = default;
            chosenSide = preferredSide < 0 ? -1 : 1;
            chosenSlot = default;
            if (cardSizes == null || cardSizes.Count == 0)
                return false;

            float stackW = 0f;
            float stackH = 0f;
            for (int i = 0; i < cardSizes.Count; i++)
            {
                if (cardSizes[i].X > stackW) stackW = cardSizes[i].X;
                stackH += cardSizes[i].Y;
                if (i > 0) stackH += stackGap;
            }

            float groupPrefY = card0PrefY - cardSizes[0].Y * 0.5f + stackH * 0.5f;
            var groupCenter = FindLocalLandingCenterCore(
                tilePt,
                preferredSide,
                stackW,
                stackH,
                cardGap,
                sideGapPx,
                groupPrefY,
                maxTetherPx,
                viewW,
                viewH,
                placed,
                reserved,
                previousSlot,
                cardSizes,
                stackGap,
                out chosenSide,
                out chosenSlot,
                out bool hasOverlap);
            if (hasOverlap)
                return false;

            float groupLeft = (float)Math.Round(groupCenter.X - stackW * 0.5f);
            float groupTop = (float)Math.Round(groupCenter.Y - stackH * 0.5f);
            groupBounds = new LayoutRect(groupLeft, groupTop, stackW, stackH);

            float cursorY = groupTop;
            for (int i = 0; i < cardSizes.Count; i++)
            {
                float cw = cardSizes[i].X;
                float ch = cardSizes[i].Y;
                outCenters.Add(new Point2(groupLeft + cw * 0.5f, cursorY + ch * 0.5f));
                cursorY += ch + stackGap;
            }
            return true;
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
            if (PlaceSameTileStackGroup(
                tilePt, preferredSide, cardSizes, stackGap, cardGap, sideGapPx, card0PrefY, maxTetherPx,
                viewW, viewH, placed, reserved, previousSlot, outCenters, out groupBounds, out chosenSide, out chosenSlot))
            {
                hadOverlap = false;
                return true;
            }

            outCenters.Clear();
            groupBounds = default;
            int firstSide = preferredSide < 0 ? -1 : 1;
            chosenSide = firstSide;
            chosenSlot = default;
            hadOverlap = true;
            if (cardSizes == null || cardSizes.Count == 0)
                return false;

            float stackW = 0f;
            float stackH = 0f;
            for (int i = 0; i < cardSizes.Count; i++)
            {
                if (cardSizes[i].X > stackW) stackW = cardSizes[i].X;
                stackH += cardSizes[i].Y;
                if (i > 0) stackH += stackGap;
            }

            const float Pad = ViewportPad;
            float halfW = stackW * 0.5f;
            float halfH = stackH * 0.5f;
            float minX = Pad + halfW;
            float maxX = Math.Max(minX, viewW - Pad - halfW);
            float minY = Pad + halfH;
            float maxY = Math.Max(minY, viewH - Pad - halfH);
            float sideOffset = sideGapPx + halfW;
            float vertOffset = Math.Max(14f, Math.Min(20f, sideGapPx)) + halfH;
            float groupPrefY = card0PrefY - cardSizes[0].Y * 0.5f + halfH;
            float shiftUnitY = stackH + cardGap;
            float shiftUnitX = stackW + 6f;
            float aboveY = tilePt.Y - vertOffset;
            float belowY = tilePt.Y + vertOffset;
            float tetherLimit = Math.Max(0f, maxTetherPx);
            int placedCount = placed != null ? placed.Count : 0;
            int reservedCount = reserved != null ? reserved.Count : 0;

            bool hasBest = false;
            bool bestTethered = false;
            double bestPenalty = double.PositiveInfinity;
            float bestEdgeDist = float.PositiveInfinity;
            float bestLeft = 0f;
            float bestTop = 0f;
            int bestSide = firstSide;
            PlacementSlot bestSlot = default;
            bool bestIsPrev = false;

            void Consider(float rawCx, float rawCy, int sideTag, PlacementSlot slot, bool isPrev)
            {
                float cx = Math.Max(minX, Math.Min(maxX, rawCx));
                float cy = Math.Max(minY, Math.Min(maxY, rawCy));
                float l = (float)Math.Round(cx - halfW);
                float t = (float)Math.Round(cy - halfH);
                if (viewW >= stackW + Pad * 2f) l = Math.Max(Pad, Math.Min(viewW - Pad - stackW, l));
                if (viewH >= stackH + Pad * 2f) t = Math.Max(Pad, Math.Min(viewH - Pad - stackH, t));
                float r = l + stackW;
                float b = t + stackH;

                var snappedCenter = new Point2(l + halfW, t + halfH);
                float edgeDist = EdgeDistanceToPoint(snappedCenter, stackW, stackH, tilePt);
                bool tethered = edgeDist <= tetherLimit;
                if (tethered && cardSizes.Count > 1)
                {
                    float cyCur = t;
                    for (int i = 0; i < cardSizes.Count; i++)
                    {
                        float cw = cardSizes[i].X;
                        float ch = cardSizes[i].Y;
                        if (EdgeDistanceToPoint(new Point2(l + cw * 0.5f, cyCur + ch * 0.5f), cw, ch, tilePt) > tetherLimit)
                        {
                            tethered = false;
                            break;
                        }
                        cyCur += ch + stackGap;
                    }
                }

                double penalty = 0.0;
                for (int i = 0; i < reservedCount; i++)
                {
                    var rr = reserved[i];
                    float ox = Math.Min(r, rr.XMax) - Math.Max(l, rr.XMin);
                    if (ox <= 0f) continue;
                    float oy = Math.Min(b, rr.YMax) - Math.Max(t, rr.YMin);
                    if (oy > 0f) penalty += (double)ox * oy * 1000.0;
                }
                for (int i = 0; i < placedCount; i++)
                {
                    var pr = placed[i];
                    float ox = Math.Min(r, pr.XMax) - Math.Max(l, pr.XMin);
                    if (ox <= 0f) continue;
                    float oy = Math.Min(b, pr.YMax) - Math.Max(t, pr.YMin);
                    if (oy > 0f) penalty += (double)ox * oy;
                }

                if (!hasBest)
                {
                    hasBest = true; bestTethered = tethered; bestPenalty = penalty; bestEdgeDist = edgeDist;
                    bestLeft = l; bestTop = t; bestSide = sideTag; bestSlot = slot; bestIsPrev = isPrev;
                    return;
                }
                if (tethered != bestTethered)
                {
                    if (tethered)
                    {
                        bestTethered = true; bestPenalty = penalty; bestEdgeDist = edgeDist;
                        bestLeft = l; bestTop = t; bestSide = sideTag; bestSlot = slot; bestIsPrev = isPrev;
                    }
                    return;
                }
                double improveMargin = bestIsPrev ? 64.0 : 0.5;
                if (penalty < bestPenalty - improveMargin ||
                    (!bestIsPrev && Math.Abs(penalty - bestPenalty) <= 0.5 && edgeDist < bestEdgeDist - 0.5f))
                {
                    bestPenalty = penalty; bestEdgeDist = edgeDist;
                    bestLeft = l; bestTop = t; bestSide = sideTag; bestSlot = slot; bestIsPrev = isPrev;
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

            groupBounds = new LayoutRect(bestLeft, bestTop, stackW, stackH);
            chosenSide = bestSide;
            chosenSlot = bestSlot;
            float cursorYOut = bestTop;
            for (int i = 0; i < cardSizes.Count; i++)
            {
                float cw = cardSizes[i].X;
                float ch = cardSizes[i].Y;
                outCenters.Add(new Point2(bestLeft + cw * 0.5f, cursorYOut + ch * 0.5f));
                cursorYOut += ch + stackGap;
            }
            return true;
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
