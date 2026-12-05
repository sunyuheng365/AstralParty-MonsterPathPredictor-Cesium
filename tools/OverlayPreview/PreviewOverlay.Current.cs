using System;
using System.Collections.Generic;
using System.Drawing;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.OverlayPreview
{
    /// <summary>
    /// Working-tree profile: mirrors DashedOverlayRenderer.RenderLandingThreatHints / RenderCompactLandingBadgesAndLegend
    /// step by step, calling the SAME Core tokens, styler, sizer, planner and placement the game DLL calls.
    /// </summary>
    internal sealed partial class PreviewOverlay
    {
        private enum Style { RiskCard, QuietSafe, Badge, QuietBadge, Legend }

        private readonly Dictionary<int, LandingThreatSeverity> _tagSeverity = new Dictionary<int, LandingThreatSeverity>();

        internal static Color ToColor(OverlayRgba c) => C(c.R, c.G, c.B, c.A);

        private static List<PvLine> ToPv(List<StyledLine> lines, int eff)
        {
            var result = new List<PvLine>(lines.Count);
            foreach (var l in lines)
            {
                var pv = new PvLine();
                foreach (var s in l.Segments)
                    pv.Segs.Add(new PvSeg { Text = s.Text, Size = Math.Max(8, eff + s.SizeDelta), Bold = s.Bold, Color = ToColor(s.Color) });
                if (pv.Segs.Count == 0) pv.Segs.Add(new PvSeg { Text = string.Empty, Size = eff, Color = Color.White });
                result.Add(pv);
            }
            return result;
        }

        private List<StyledLine> StyleFor(string text, Style style, LandingThreatSeverity sev, bool hasTitle)
        {
            bool lightSurface = OverlayTokens.IsLightGlassSurface(_visualStyle, _glassTone);
            switch (style)
            {
                case Style.RiskCard: return LandingCardStyler.StyleCard(text, sev, hasTitle, lightSurface);
                case Style.QuietSafe: return LandingCardStyler.StyleQuiet(text, OverlayTokens.SeverityColor(LandingThreatSeverity.Safe, lightSurface), lightSurface);
                case Style.Badge:
                case Style.QuietBadge: return LandingCardStyler.StyleBadge(text, sev, lightSurface);
                default: return LandingCardStyler.StyleLegend(text, t => _tagSeverity.TryGetValue(t, out var s) ? s : LandingThreatSeverity.Low, lightSurface);
            }
        }

        private CardBox StyledCard(
            string text,
            int fontSize,
            Color accent,
            bool quietSafe,
            float maxW,
            float maxH,
            Style style,
            LandingThreatSeverity sev,
            bool hasTitle,
            bool compactLandingCards = false)
        {
            bool quiet = style == Style.QuietSafe || style == Style.QuietBadge;
            bool lightSurface = OverlayTokens.IsLightGlassSurface(_visualStyle, _glassTone);
            int lineSpacing = compactLandingCards ? OverlayTokens.CompactCardLineSpacing : OverlayTokens.CardLineSpacing;
            var box = new CardBox
            {
                Compact = quietSafe,
                Quiet = quiet,
                Severity = sev,
                PadX = quietSafe
                    ? (compactLandingCards ? OverlayTokens.CompactQuietPadX : OverlayTokens.QuietPadX)
                    : (compactLandingCards ? OverlayTokens.CompactCardPadX : OverlayTokens.CardPadX),
                PadY = quietSafe
                    ? (compactLandingCards ? OverlayTokens.CompactQuietPadY : OverlayTokens.QuietPadY)
                    : (compactLandingCards ? OverlayTokens.CompactCardPadY : OverlayTokens.CardPadY),
                LineSpacing = lineSpacing,
                Outline = lightSurface
                    ? (compactLandingCards ? 0.65f : 0.85f)
                    : (compactLandingCards ? OverlayTokens.CompactCardOutline : OverlayTokens.CardOutline),
                BorderWidth = quiet ? OverlayTokens.QuietBorderWidth : OverlayTokens.CardBorderWidth,
                Border = WithAlpha(accent, quiet ? OverlayTokens.QuietBorderAlpha : OverlayTokens.CardBorderAlpha),
                Fill = ToColor(quiet ? OverlayTokens.QuietBg : OverlayTokens.CardBg)
            };
            var fit = LandingCardSizer.Fit(text, fontSize, quietSafe, box.PadX, box.PadY, maxW, maxH,
                (string cand, int eff, bool single, out float w, out float h) =>
                {
                    _te.Measure(ToPv(StyleFor(cand, style, sev, hasTitle), eff), eff, lineSpacing, out w, out h);
                    return true;
                });
            box.Ok = fit.MeasureOk;
            box.Clipped = fit.Clipped;
            box.W = fit.Width;
            box.H = fit.Height;
            box.TextW = fit.TextWidth;
            box.TextH = fit.TextHeight;
            box.EffFont = fit.EffectiveFont;
            box.Lines = ToPv(StyleFor(fit.RenderedText, style, sev, hasTitle), fit.EffectiveFont);
            return box;
        }

        private CardBox StyledCardWithLocalOverflow(
            string text,
            int fontSize,
            Color accent,
            bool quietSafe,
            float maxW,
            float maxH,
            Style style,
            LandingThreatSeverity sev,
            bool hasTitle,
            bool compactLandingCards,
            out bool rawClipped,
            out int pageCount,
            out bool effHasTitle)
        {
            effHasTitle = hasTitle;
            pageCount = 1;
            var box = StyledCard(text, fontSize, accent, quietSafe, maxW, maxH, style, sev, hasTitle, compactLandingCards);
            rawClipped = box.Ok && box.Clipped;
            if (!rawClipped) return box;

            int lineSpacing = compactLandingCards ? OverlayTokens.CompactCardLineSpacing : OverlayTokens.CardLineSpacing;
            float vpMaxW = Math.Max(maxW, _viewW - 12f);
            float vpMaxH = Math.Max(maxH, _viewH - 12f);
            string titleLine = null;
            if (hasTitle && text != null)
            {
                int nl = text.IndexOf('\n');
                titleLine = nl >= 0 ? text.Substring(0, nl) : text;
            }
            var plan = LandingCardSizer.FitOrPaginate(
                text, fontSize, quietSafe, hasTitle, box.PadX, box.PadY, maxW, maxH, vpMaxW, vpMaxH,
                (string cand, int eff, bool single, out float w, out float h) =>
                {
                    bool candHasTitle = hasTitle && (titleLine == null || cand.StartsWith(titleLine, StringComparison.Ordinal));
                    _te.Measure(ToPv(StyleFor(cand, style, sev, candHasTitle), eff), eff, lineSpacing, out w, out h);
                    return true;
                });
            if (!plan.MeasureOk || plan.Pages == null || plan.Pages.Count == 0)
                return box;

            pageCount = plan.Pages.Count;
            effHasTitle = plan.PagesHaveTitleRow;
            return StyledCard(plan.Pages[0], plan.EffectiveFont, accent, quietSafe, plan.EffectiveMaxWidth, plan.EffectiveMaxHeight, style, sev, plan.PagesHaveTitleRow, compactLandingCards);
        }

        /// <summary>Mirror of DashedOverlayRenderer.DrawLandingSeverityMarker.</summary>
        private void Marker(PointF pt, LandingThreatSeverity sev, Color accent)
        {
            var core = ToColor(OverlayTokens.MarkerCore);
            switch (sev)
            {
                case LandingThreatSeverity.Safe: Dot(pt, 5.5f, accent); Dot(pt, 2.8f, core); break;
                case LandingThreatSeverity.Uncertain: Dot(pt, 6.0f, accent); Dot(pt, 3.0f, core); break;
                case LandingThreatSeverity.Low: Dot(pt, 5.0f, accent); break;
                case LandingThreatSeverity.Medium: Dot(pt, 6.0f, accent); break;
                default: Dot(pt, 10.0f, WithAlpha(accent, 0.30f)); Dot(pt, 6.5f, accent); break;
            }
        }

        public void RenderCurrent(Scenario sc)
        {
            var tier = OverlayTokens.ResolveTier(_viewW, _viewH);
            bool compactCards = _compactLandingCards;
            float maxCardW = OverlayTokens.MaxCardWidth(_viewW, tier, compactCards);
            float maxCardH = OverlayTokens.MaxCardHeight(_viewH, compactCards);
            var visible = new List<(LandingTileThreatSummary S, PointF Pt, Color Accent, int Tag)>();
            var markers = new List<(int LandId, PointF Pt, LandingThreatSeverity Sev, Color Accent)>();
            int riskCount = 0;
            foreach (var s in sc.Summaries)
            {
                var pt = sc.TileScreen[s.CandidateLandId];
                var accent = ToColor(OverlayTokens.SeverityColor(s.Severity));
                // A14: Single tile marker per tile keyed strictly by CandidateLandId using worst occupant severity.
                int mi = markers.FindIndex(m => m.LandId == s.CandidateLandId);
                if (mi >= 0)
                {
                    if (LandingTileThreatSummary.SeverityRank(s.Severity) > LandingTileThreatSummary.SeverityRank(markers[mi].Sev))
                        markers[mi] = (s.CandidateLandId, pt, s.Severity, accent);
                }
                else
                {
                    markers.Add((s.CandidateLandId, pt, s.Severity, accent));
                }
                if (!s.IsSafe) riskCount++;
                visible.Add((s, pt, accent, visible.Count + 1));
            }
            var markerReserved = new List<LayoutRect>(markers.Count);
            foreach (var m in markers)
            {
                Marker(m.Pt, m.Sev, m.Accent);
                markerReserved.Add(new LayoutRect(m.Pt.X - 8f, m.Pt.Y - 8f, 16f, 16f));
            }
            int cardFont = OverlayTokens.CardBodyFont(SettingsFontSize, tier, compactCards);
            int quietFont = OverlayTokens.QuietSafeFont(cardFont, compactCards);
            float riskPadY = compactCards ? OverlayTokens.CompactCardPadY : OverlayTokens.CardPadY;
            float stackGap = compactCards ? OverlayTokens.CompactStackGap : OverlayTokens.StackGap;
            float cardGap = compactCards ? OverlayTokens.CompactCardGap : OverlayTokens.CardGap;
            float sideGap = compactCards ? OverlayTokens.CompactSideGap : OverlayTokens.SideGap;
            Log.Add("tier=" + tier + " compactCards=" + compactCards + " cardFont=" + cardFont + " maxW=" + maxCardW + " maxH=" + maxCardH + " visible=" + visible.Count + " risk=" + riskCount);

            var prepared = new List<(CardBox Card, int LandId, PointF Pt, Color Accent, bool Quiet, LandingThreatSeverity Sev, float PrefY)>();
            var groupLandIds = new List<int>();
            int overlappedGroups = 0;
            int rawClippedCards = 0;
            int paginatedCards = 0;
            int stillClippedCards = 0;
            float maxTether = OverlayPlacement.MaxLandingCardTetherPx(_viewW, _viewH);
            foreach (var item in visible)
            {
                bool quiet = item.S.IsSafe && !item.S.IsConditionalOnCurrentStatus;
                bool hasTitle = false;
                string text = quiet ? LandingCardStyler.BuildQuietSafeText(item.S) : LandingCardStyler.BuildRiskCardText(item.S, out hasTitle, _hideDirectDamage);
                var card = StyledCardWithLocalOverflow(
                    text, quiet ? quietFont : cardFont, item.Accent, quiet, maxCardW, maxCardH,
                    quiet ? Style.QuietSafe : Style.RiskCard, item.S.Severity, hasTitle, compactCards,
                    out bool rawClipped, out int pageCount, out bool effHasTitle);
                if (!card.Ok) continue;
                if (rawClipped) rawClippedCards++;
                if (pageCount > 1) paginatedCards++;
                if (card.Clipped) stillClippedCards++;
                float prefY = (quiet || !effHasTitle) ? item.Pt.Y - 6f : OverlayTokens.CardCenterYForTitleRow(item.Pt.Y, card.H, riskPadY, card.EffFont);
                prepared.Add((card, item.S.CandidateLandId, item.Pt, item.Accent, quiet, item.S.Severity, prefY));
                if (!groupLandIds.Contains(item.S.CandidateLandId)) groupLandIds.Add(item.S.CandidateLandId);
            }
            var centers = new List<Point2>();
            foreach (int lid in groupLandIds)
            {
                var idxs = new List<int>();
                var sizes = new List<Point2>();
                var prefYs = new List<float>();
                float maxW = 0f;
                PointF pt = default;
                float prefY0 = 0f;
                Color leaderAccent = Color.White;
                bool leaderQuiet = true;
                int worstRank = -1;
                for (int i = 0; i < prepared.Count; i++)
                {
                    var p = prepared[i];
                    if (p.LandId != lid) continue;
                    if (idxs.Count == 0) { pt = p.Pt; prefY0 = p.PrefY; }
                    idxs.Add(i);
                    sizes.Add(new Point2(p.Card.W, p.Card.H));
                    prefYs.Add(p.PrefY);
                    if (p.Card.W > maxW) maxW = p.Card.W;
                    int rank = LandingTileThreatSummary.SeverityRank(p.Sev);
                    if (rank > worstRank) { worstRank = rank; leaderAccent = p.Accent; leaderQuiet = p.Quiet; }
                }
                int prefSide = OverlayPlacement.ResolvePreferredHorizontalSide(pt.X, maxW, sideGap, _viewW, 0, preferLeftDefault: false);
                if (!OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                    new Point2(pt.X, pt.Y), prefSide, sizes, stackGap, cardGap, sideGap, prefY0,
                    maxTether, _viewW, _viewH, _placed, reservedControls: null, markerRects: markerReserved, default,
                    centers, out LayoutRect bounds, out _, out _, out bool hadOverlap))
                {
                    if (idxs.Count > 1)
                    {
                        var pages = OverlayPlacement.PartitionSameTileStackGroups(
                            new Point2(pt.X, pt.Y), prefSide, sizes, prefYs, stackGap, cardGap, sideGap,
                            maxTether, _viewW, _viewH, _placed, reservedControls: null, markerRects: markerReserved);
                        if (pages.Count > 0)
                        {
                            foreach (var sub in pages[0])
                            {
                                Color subAccent = ToColor(OverlayTokens.Safe);
                                bool subQuiet = true;
                                int subWorstRank = -1;
                                for (int k = 0; k < sub.Count; k++)
                                {
                                    var sp = prepared[idxs[sub.StartIndex + k]];
                                    PlaceBox(sp.Card, sub.Centers[k]);
                                    int r = LandingTileThreatSummary.SeverityRank(sp.Sev);
                                    if (r > subWorstRank)
                                    {
                                        subWorstRank = r;
                                        subAccent = sp.Accent;
                                        subQuiet = sp.Quiet;
                                    }
                                }
                                var scCenter = new Point2(sub.Bounds.CenterX, sub.Bounds.CenterY);
                                if (subQuiet) Leader(pt, scCenter, sub.Bounds.Width, sub.Bounds.Height, subAccent, OverlayTokens.QuietLeaderWidth, OverlayTokens.QuietLeaderAlpha);
                                else Leader(pt, scCenter, sub.Bounds.Width, sub.Bounds.Height, subAccent, OverlayTokens.RiskLeaderWidth, OverlayTokens.RiskLeaderAlpha);
                            }
                        }
                    }
                    continue;
                }
                if (hadOverlap) overlappedGroups++;
                for (int i = 0; i < idxs.Count; i++) PlaceBox(prepared[idxs[i]].Card, centers[i]);
                var gc = new Point2(bounds.CenterX, bounds.CenterY);
                if (leaderQuiet) Leader(pt, gc, bounds.Width, bounds.Height, leaderAccent, OverlayTokens.QuietLeaderWidth, OverlayTokens.QuietLeaderAlpha);
                else Leader(pt, gc, bounds.Width, bounds.Height, leaderAccent, OverlayTokens.RiskLeaderWidth, OverlayTokens.RiskLeaderAlpha);
            }
            Log.Add("current: expanded cards" +
                    (overlappedGroups > 0 ? " (best-effort overlap=" + overlappedGroups + ")" : string.Empty) +
                    (rawClippedCards > 0 ? " rawClipped=" + rawClippedCards + " paginated=" + paginatedCards + " stillClipped=" + stillClippedCards : string.Empty));
        }

        private void CurrentDense(List<(LandingTileThreatSummary S, PointF Pt, Color Accent, int Tag)> visible, int cardFont, List<LayoutRect> markerReserved)
        {
            var entries = new List<DenseLegendEntry>();
            var badgeTexts = new List<string>();
            _tagSeverity.Clear();
            foreach (var v in visible)
            {
                entries.Add(new DenseLegendEntry(v.Tag, v.S));
                badgeTexts.Add(LandingBadgeFormatter.FormatCompactTileBadge(v.Tag, v.S, _hideDirectDamage));
                _tagSeverity[v.Tag] = v.S.Severity;
            }
            int worst = DenseLegendPlanner.FindWorstEntryIndex(entries);
            Color legendAccent = worst >= 0 ? visible[worst].Accent : ToColor(OverlayTokens.Safe);
            LandingThreatSeverity legendSeverity = worst >= 0 ? visible[worst].S.Severity : LandingThreatSeverity.Safe;
            float legendMaxW = DenseLegendPlanner.ComputeLegendMaxWidth(_viewW);
            float legendMaxH = Math.Max(0f, (float)Math.Floor(_viewH) - 12f);
            var plan = DenseLegendPlanner.Plan(entries, badgeTexts, cardFont, legendMaxW, legendMaxH,
                (string text, int font, float mw, float mh, out float width) =>
                {
                    var probe = StyledCard(text, font, legendAccent, false, mw, mh, Style.Legend, legendSeverity, false);
                    width = probe.W;
                    return probe.Ok && !probe.Clipped;
                },
                groupSafeEntries: true,
                hideDirectDamage: _hideDirectDamage);
            PlaceLegend(plan, (t, f, mw, mh) => StyledCard(t, f, legendAccent, false, mw, mh, Style.Legend, legendSeverity, false),
                out var visibleLegendTags, out bool legendBannerPlaced, markerReserved);

            int badgeFont = OverlayTokens.BadgeFont(cardFont);
            int smallFont = Math.Max(9, badgeFont - 1);
            float maxBadgeW = Math.Min(160f, _viewW - 12f);
            float maxBadgeH = Math.Min(36f, _viewH - 12f);
            string activeBanner = legendBannerPlaced ? plan.SharedBanner : string.Empty;
            for (int i = 0; i < visible.Count; i++)
            {
                var item = visible[i];
                string shown = LandingCardStyler.BuildDenseBadgeText(badgeTexts[i], item.S, activeBanner);
                if (TryCurrentBadge(item, shown, badgeFont, maxBadgeW, maxBadgeH, markerReserved)) continue;
                bool tagVisible = visibleLegendTags.Contains(item.Tag);
                foreach (var fb in LandingBadgeFormatter.BuildCompactBadgeFallbacks(item.Tag, item.S, hasVisibleLegend: tagVisible, hideDirectDamage: _hideDirectDamage))
                {
                    if (smallFont == badgeFont && fb == shown) continue;
                    if (TryCurrentBadge(item, fb, smallFont, maxBadgeW, maxBadgeH, markerReserved)) break;
                }
            }
        }

        private bool TryCurrentBadge((LandingTileThreatSummary S, PointF Pt, Color Accent, int Tag) item, string text, int font, float maxW, float maxH, List<LayoutRect> markerReserved)
        {
            bool quiet = item.S.IsSafe;
            var badge = StyledCard(text, font, item.Accent, true, maxW, maxH, quiet ? Style.QuietBadge : Style.Badge, item.S.Severity, false);
            if (!badge.Ok || badge.Clipped) return false;
            var tilePt = new Point2(item.Pt.X, item.Pt.Y);
            int prefSide = OverlayPlacement.ResolvePreferredHorizontalSide(item.Pt.X, badge.W, 14f, _viewW, 0, preferLeftDefault: true);
            float badgeTether = OverlayPlacement.MaxLandingBadgeTetherPx(_viewW, _viewH);
            var chosen = OverlayPlacement.FindLocalLandingCenter(tilePt, prefSide, badge.W, badge.H, OverlayTokens.BadgeGap, 14f, item.Pt.Y - 4f, badgeTether, _viewW, _viewH, _placed, markerReserved, out _, out bool overlap);
            if (overlap) return false;
            PlaceBox(badge, chosen);
            if (quiet) Leader(item.Pt, chosen, badge.W, badge.H, item.Accent, OverlayTokens.QuietLeaderWidth, OverlayTokens.QuietLeaderAlpha);
            else Leader(item.Pt, chosen, badge.W, badge.H, item.Accent, OverlayTokens.RiskLeaderWidth, OverlayTokens.RiskLeaderAlpha);
            return true;
        }
    }
}
