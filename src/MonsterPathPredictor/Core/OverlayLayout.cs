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

    /// <summary>
    /// Pure, allocation-free non-overlapping label placement shared by <c>DashedOverlayRenderer</c> and the
    /// offline preview. Behaviour is a verbatim transcription of the v1.4.0 renderer search order.
    /// </summary>
    public static class OverlayPlacement
    {
        public const float ViewportPad = 4f;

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
