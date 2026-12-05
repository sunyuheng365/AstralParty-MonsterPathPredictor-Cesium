using System;
using System.Collections.Generic;
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    public class HideDirectDamageAndZoomStabilityTests
    {
        private static LandingTileThreatSummary MakeSummary(
            int landId,
            LandingMonsterThreatEntry[] entries = null,
            LandingDirectDamageEntry[] directDamages = null,
            bool willCrane = false,
            bool uncertainCrane = false,
            string craneNote = null,
            bool isTeammate = false,
            string actorLabel = null,
            bool isPortal = false)
        {
            entries = entries ?? Array.Empty<LandingMonsterThreatEntry>();
            directDamages = directDamages ?? Array.Empty<LandingDirectDamageEntry>();
            int minDd = 0, maxDd = 0;
            bool anyDd = directDamages.Length > 0;
            bool certDd = false, uncDd = false;
            for (int i = 0; i < directDamages.Length; i++)
            {
                minDd += directDamages[i].MinDamage;
                maxDd += directDamages[i].MaxDamage;
                if (directDamages[i].IsCertain) certDd = true;
                if (directDamages[i].IsUncertain) uncDd = true;
            }
            double anyProb = 0.0;
            bool anyPos = false, exactCert = false;
            if (entries.Length > 0)
            {
                double surv = 1.0;
                for (int i = 0; i < entries.Length; i++)
                {
                    surv *= (1.0 - entries[i].AttackProbability);
                    if (entries[i].HasPositiveSupport) anyPos = true;
                    if (entries[i].IsExactCertain) exactCert = true;
                }
                anyProb = 1.0 - surv;
            }
            var raw = new LandingTileThreatSummary(
                candidateLandId: landId,
                entries: entries,
                conditionalThreats: Array.Empty<LandingConditionalThreatEntry>(),
                anyAttackProbability: anyProb,
                hasAnyPositiveSupport: anyPos,
                isAnyAttackExactCertain: exactCert,
                hasEarlierStackedDefender: false,
                hasUnresolvedThreats: false,
                isConditionalOnCurrentStatus: false,
                qualificationNote: string.Empty,
                formattedCardText: string.Empty,
                hasEarlierCombatReduction: false,
                fullCardText: string.Empty,
                minAnyAttackProbability: anyProb,
                minAnyAttackHasPositiveSupport: anyPos,
                baselineAnyAttackIsExactCertain: exactCert,
                candidateKind: LandingCandidateKind.Terminal,
                isTeammateActor: isTeammate,
                actorDisplayLabel: actorLabel,
                willBeTeleportedByCrane: willCrane,
                craneTeleportUncertain: uncertainCrane,
                craneTeleportLethalRisk: false,
                craneTeleportNote: craneNote,
                craneTeleportLethalCertain: false,
                directDamageEntries: directDamages,
                totalDirectDamageMin: minDd,
                totalDirectDamageMax: maxDd,
                hasAnyDirectDamage: anyDd,
                hasCertainDirectDamage: certDd,
                hasUncertainDirectDamage: uncDd)
            {
                IsPortalLanding = isPortal
            };
            string full = LandingThreatPredictor.FormatCardText(raw, maxDisplayEntries: 0);
            return new LandingTileThreatSummary(
                candidateLandId: landId,
                entries: entries,
                conditionalThreats: Array.Empty<LandingConditionalThreatEntry>(),
                anyAttackProbability: anyProb,
                hasAnyPositiveSupport: anyPos,
                isAnyAttackExactCertain: exactCert,
                hasEarlierStackedDefender: false,
                hasUnresolvedThreats: false,
                isConditionalOnCurrentStatus: false,
                qualificationNote: string.Empty,
                formattedCardText: full,
                hasEarlierCombatReduction: false,
                fullCardText: full,
                minAnyAttackProbability: anyProb,
                minAnyAttackHasPositiveSupport: anyPos,
                baselineAnyAttackIsExactCertain: exactCert,
                candidateKind: LandingCandidateKind.Terminal,
                isTeammateActor: isTeammate,
                actorDisplayLabel: actorLabel,
                willBeTeleportedByCrane: willCrane,
                craneTeleportUncertain: uncertainCrane,
                craneTeleportLethalRisk: false,
                craneTeleportNote: craneNote,
                craneTeleportLethalCertain: false,
                directDamageEntries: directDamages,
                totalDirectDamageMin: minDd,
                totalDirectDamageMax: maxDd,
                hasAnyDirectDamage: anyDd,
                hasCertainDirectDamage: certDd,
                hasUncertainDirectDamage: uncDd)
            {
                IsPortalLanding = isPortal
            };
        }

        [Fact]
        public void HideDirectDamage_MixedTile_RemovesAllDirectDamageAndTotal_PreservesMovementAndSeverity()
        {
            var bearEntry1 = new LandingMonsterThreatEntry(101, "采集小熊 3", 1, 3, 1.0, 0.8, 0.8, Math.Log(0.8), true, false, false, MonsterDiceMode.StandardUniform1To10, 0, null);
            var bearEntry2 = new LandingMonsterThreatEntry(102, "急救兔兔 1", 2, 6, 1.0, 0.5, 0.5, Math.Log(0.5), true, false, false, MonsterDiceMode.StandardUniform1To10, 0, null);
            var dd1 = new LandingDirectDamageEntry(201, "采集小熊 1", 1042, 10421001, 1, 1, 2, 2, 1.0, isCertain: true, isUncertain: false);
            var dd2 = new LandingDirectDamageEntry(202, "采集小熊 2", 1042, 10421001, 2, 1, 2, 2, 1.0, isCertain: true, isUncertain: false);

            var summary = MakeSummary(12, new[] { bearEntry1, bearEntry2 }, new[] { dd1, dd2 });
            Assert.Equal(LandingThreatSeverity.High, summary.Severity);

            string normalCard = LandingCardStyler.BuildRiskCardText(summary, out bool normalHasTitle, hideDirectDamage: false);
            Assert.True(normalHasTitle);
            Assert.Contains("直伤 2伤", normalCard);
            Assert.Contains("直伤合计：4点", normalCard);

            string hiddenCard = LandingCardStyler.BuildRiskCardText(summary, out bool hiddenHasTitle, hideDirectDamage: true);
            Assert.True(hiddenHasTitle);
            Assert.StartsWith("▲高危\n", hiddenCard);
            Assert.DoesNotContain("直伤", hiddenCard);
            Assert.DoesNotContain("2伤", hiddenCard);
            Assert.Contains("采集小熊 3 追 3 格：80.00%", hiddenCard);
            Assert.Contains("急救兔兔 1 追 6 格：50.00%", hiddenCard);
            Assert.Contains("受击率：90.00%", hiddenCard);

            string badgeNormal = LandingBadgeFormatter.FormatCompactTileBadge(1, summary, hideDirectDamage: false);
            string badgeHidden = LandingBadgeFormatter.FormatCompactTileBadge(1, summary, hideDirectDamage: true);
            Assert.Contains("直伤4!", badgeNormal);
            Assert.DoesNotContain("直伤", badgeHidden);
            Assert.Contains("90.00%", badgeHidden);
        }

        [Fact]
        public void HideDirectDamage_CraneTile_PreservesTeleportWithoutDamageNumbersAndKeepsSeverity()
        {
            Assert.Equal("铜盏仙鹤 传送", LandingThreatPredictor.FormatCraneTeleportNoteForDisplay("铜盏仙鹤 传送 2伤", hideDirectDamage: true));
            Assert.Equal("铜盏仙鹤 1 传送 (50.00%)", LandingThreatPredictor.FormatCraneTeleportNoteForDisplay("铜盏仙鹤 1 传送 1~2伤 (50.00%)", hideDirectDamage: true));
            Assert.Equal("铜盏仙鹤 传送 (可能)", LandingThreatPredictor.FormatCraneTeleportNoteForDisplay("铜盏仙鹤 传送 免伤 (可能)", hideDirectDamage: true));
            Assert.Equal("铜盏仙鹤 传送 2伤", LandingThreatPredictor.FormatCraneTeleportNoteForDisplay("铜盏仙鹤 传送 2伤", hideDirectDamage: false));

            var craneDd = new LandingDirectDamageEntry(301, "铜盏仙鹤", MonsterDiceModel.HeroIdCrane_1045, 10451001, 1, 1, 2, 2, 1.0, isCertain: true, isUncertain: false, teleportsToBorn: true);
            var bearDd = new LandingDirectDamageEntry(302, "采集小熊", 1042, 10421001, 2, 1, 2, 2, 1.0, isCertain: true, isUncertain: false);
            var summary = MakeSummary(5, directDamages: new[] { craneDd, bearDd }, willCrane: true, craneNote: "铜盏仙鹤 传送 2伤");

            Assert.Equal(LandingThreatSeverity.High, summary.Severity); // 4 total direct dmg keeps High severity!
            string card = LandingCardStyler.BuildRiskCardText(summary, out bool hasTitle, hideDirectDamage: true);
            Assert.True(hasTitle);
            Assert.Equal("▲高危\n!铜盏仙鹤 传送", card);
            Assert.DoesNotContain("2伤", card);
            Assert.DoesNotContain("直伤", card);

            string badge = LandingBadgeFormatter.FormatCompactTileBadge(2, summary, hideDirectDamage: true);
            Assert.Equal("[2] 鹤传!", badge);
            Assert.DoesNotContain("直伤", badge);
        }

        [Fact]
        public void HideDirectDamage_PureDirectDamageTile_NeverMislabeledSafe_PreservesSeverityAcrossCardLegendAndBadge()
        {
            var bearDd = new LandingDirectDamageEntry(401, "采集小熊", 1042, 10421001, 1, 1, 2, 2, 1.0, isCertain: true, isUncertain: false);
            var summary = MakeSummary(8, directDamages: new[] { bearDd }, isPortal: true);

            Assert.False(summary.IsSafe);
            Assert.Equal(LandingThreatSeverity.Medium, summary.Severity);

            // Expanded card shows severity title + portal only (no duplicated severity line, no "安全", no "直伤").
            string card = LandingCardStyler.BuildRiskCardText(summary, out bool hasTitle, hideDirectDamage: true);
            Assert.True(hasTitle);
            Assert.Equal("◆中危\n传送门", card);
            Assert.DoesNotContain("安全", card);
            Assert.DoesNotContain("直伤", card);

            // Compact badge and ALL fallbacks omit "直伤" and preserve "中危".
            string badge = LandingBadgeFormatter.FormatCompactTileBadge(7, summary, hideDirectDamage: true);
            Assert.Equal("[7] 中危", badge);
            var fallbacks = LandingBadgeFormatter.BuildCompactBadgeFallbacks(7, summary, hasVisibleLegend: false, hideDirectDamage: true);
            Assert.DoesNotContain(fallbacks, f => f.Contains("直伤"));
            Assert.Contains(fallbacks, f => f.Contains("中危"));

            // Dense legend emits "[7] ◆中危" (never "安全", never "直伤") and styles ◆中危 in severity color.
            var plan = DenseLegendPlanner.Plan(
                new[] { new DenseLegendEntry(7, summary) },
                new[] { badge },
                cardFont: 14,
                legendMaxW: 320f,
                legendMaxH: 300f,
                probe: (string text, int font, float mw, float mh, out float w) => { w = 160f; return true; },
                groupSafeEntries: true,
                hideDirectDamage: true);
            Assert.True(plan.IsSingleCard);
            Assert.Contains("[7] ◆中危", plan.SingleText);
            Assert.DoesNotContain("直伤", plan.SingleText);
            Assert.DoesNotContain("安全", plan.SingleText);

            var styled = LandingCardStyler.StyleLegend(plan.SingleText, _ => LandingThreatSeverity.Medium, lightSurface: true);
            Assert.Equal(plan.SingleText, LandingCardStyler.ToPlainText(styled));
            var sevSeg = styled[0].Segments.Find(seg => seg.Text.Contains("◆中危"));
            Assert.NotNull(sevSeg);
            Assert.Equal(CardTextRole.Title, sevSeg.Role);
        }

        [Fact]
        public void MapZoomPlacement_LocalTetherPreventsCardFlying_AndSideHysteresisPreventsFlipFlop()
        {
            const float viewW = 1280f;
            const float viewH = 720f;
            float maxTether = OverlayPlacement.MaxLandingCardTetherPx(viewW, viewH);
            Assert.InRange(maxTether, 76f, 136f);

            // 1) Side hysteresis prevents 300px left<->right flip-flop when tileX jitters ±15px across right edge.
            float cardW = 240f;
            float sideGap = 20f;
            float thresholdX = viewW - 6f - sideGap - cardW; // 1014px
            int side = OverlayPlacement.ResolvePreferredHorizontalSide(thresholdX - 2f, cardW, sideGap, viewW, previousSide: 0);
            Assert.Equal(1, side);
            // Cross threshold by +15px (< SideHysteresisPx 28px): MUST stay on right (+1)!
            Assert.Equal(1, OverlayPlacement.ResolvePreferredHorizontalSide(thresholdX + 15f, cardW, sideGap, viewW, previousSide: 1));
            // Push clearly past hysteresis (+34px): flips cleanly to left (-1)!
            Assert.Equal(-1, OverlayPlacement.ResolvePreferredHorizontalSide(thresholdX + 34f, cardW, sideGap, viewW, previousSide: 1));
            // Move back to thresholdX - 2px while previousSide == -1: stays on left (-1) smoothly!
            Assert.Equal(-1, OverlayPlacement.ResolvePreferredHorizontalSide(thresholdX - 2f, cardW, sideGap, viewW, previousSide: -1));

            // 2) Crowded obstacle wall around a tile MUST return hasOverlap=true instead of flinging card 600px away!
            var tile = new Point2(640f, 360f);
            var surroundingWalls = new List<LayoutRect>
            {
                new LayoutRect(660f, 220f, 260f, 280f), // blocks right
                new LayoutRect(360f, 220f, 260f, 280f), // blocks left
                new LayoutRect(500f, 100f, 280f, 220f), // blocks above
                new LayoutRect(500f, 400f, 280f, 220f)  // blocks below
            };
            var res = OverlayPlacement.FindLocalLandingCenter(
                tile, preferredSide: 1, w: 220f, h: 140f, gapPx: 6f, sideGapPx: 20f,
                preferredY: tile.Y, maxTetherPx: maxTether, viewW, viewH, surroundingWalls, null,
                out _, out bool crowdedOverlap);
            Assert.True(crowdedOverlap, "Fully surrounded tile should fall back to dense mode instead of flinging card across viewport.");

            // 3) When right side is occupied by another card, local search picks LEFT side of same tile (staying tightly tethered!).
            var rightBlocked = new List<LayoutRect> { new LayoutRect(658f, 280f, 240f, 160f) };
            var chosen = OverlayPlacement.FindLocalLandingCenter(
                tile, preferredSide: 1, w: 220f, h: 140f, gapPx: 6f, sideGapPx: 20f,
                preferredY: tile.Y, maxTetherPx: maxTether, viewW, viewH, rightBlocked, null,
                out int chosenSide, out bool overlap);
            Assert.False(overlap);
            Assert.Equal(-1, chosenSide);
            float dist = OverlayPlacement.EdgeDistanceToPoint(chosen, 220f, 140f, tile);
            Assert.True(dist <= maxTether, $"Expected tightly tethered card ({dist:F1}px <= {maxTether:F1}px).");

            // 4) Continuous zoom-out sweep (3 tiles converging from 300px spacing down to 40px) using monotonic
            //    SatisfiesDenseExitMargin: every accepted expanded-card layout has ZERO overlap and ZERO flung cards!
            bool denseHysteresis = false;
            int modeTransitions = 0;
            bool prevDense = false;
            var sides = new Dictionary<int, int>();
            for (int step = 0; step <= 26; step++)
            {
                float spacing = 300f - step * 10f; // 300 -> 40px
                var tiles = new[]
                {
                    new Point2(640f - spacing, 360f),
                    new Point2(640f, 360f),
                    new Point2(640f + spacing, 360f)
                };
                var placed = new List<LayoutRect>();
                var anchors = new List<Point2>();
                bool anyFail = false;
                for (int ti = 0; ti < tiles.Length; ti++)
                {
                    int prev = sides.TryGetValue(ti, out int s) ? s : 0;
                    int pref = OverlayPlacement.ResolvePreferredHorizontalSide(tiles[ti].X, 200f, 20f, viewW, prev);
                    var c = OverlayPlacement.FindLocalLandingCenter(
                        tiles[ti], pref, 200f, 120f, OverlayTokens.CardGap, 20f, tiles[ti].Y, maxTether, viewW, viewH, placed, null,
                        out int outSide, out bool ov);
                    if (ov) { anyFail = true; break; }
                    Assert.True(OverlayPlacement.EdgeDistanceToPoint(c, 200f, 120f, tiles[ti]) <= maxTether + 0.01f);
                    placed.Add(new LayoutRect(c.X - 100f, c.Y - 60f, 200f, 120f));
                    anchors.Add(tiles[ti]);
                    sides[ti] = outSide;
                }
                if (!anyFail && denseHysteresis &&
                    !OverlayPlacement.SatisfiesDenseExitMargin(placed, anchors, null, null, OverlayTokens.CardGap, OverlayPlacement.DenseExitHysteresisGapPx, maxTether * 0.85f))
                {
                    anyFail = true;
                }
                if (step > 0 && anyFail != prevDense) modeTransitions++;
                prevDense = anyFail;
                denseHysteresis = anyFail;
            }
            Assert.True(modeTransitions <= 1, $"Expected monotonic single transition into dense mode during zoom-out, got {modeTransitions}.");
        }

        [Fact]
        public void AstraR1_ZoomRegressions_MonotonicDenseExit_NoStackJump_NoSameTileSwap()
        {
            // 1) Astra R1-2 exact repro: 900x460 viewport, 3 cards moving 1px horizontally for 10 consecutive steps
            //    must NEVER alternate dense <-> expanded on consecutive 1px steps!
            const float r2W = 900f, r2H = 460f;
            float r2Tether = OverlayPlacement.MaxLandingCardTetherPx(r2W, r2H);
            var baseSpecs = new (float X, float Y, float W, float H)[]
            {
                (281f, 270f, 234f, 141f),
                (509f, 258f, 250f, 195f),
                (545f, 278f, 280f, 213f)
            };
            bool isDense = false;
            int flips = 0;
            bool lastDense = false;
            var r2Sides = new Dictionary<int, int>();
            for (int dx = 0; dx < 12; dx++)
            {
                var placed = new List<LayoutRect>();
                var anchors = new List<Point2>();
                var pendingSides = new List<(int Idx, int Side)>();
                bool fail = false;
                for (int i = 0; i < baseSpecs.Length; i++)
                {
                    var sp = baseSpecs[i];
                    var pt = new Point2(sp.X + dx, sp.Y);
                    int prev = r2Sides.TryGetValue(i, out int s) ? s : 0;
                    int pref = OverlayPlacement.ResolvePreferredHorizontalSide(pt.X, sp.W, 20f, r2W, prev);
                    var c = OverlayPlacement.FindLocalLandingCenter(
                        pt, pref, sp.W, sp.H, OverlayTokens.CardGap, 20f, pt.Y, r2Tether, r2W, r2H, placed, null,
                        out int outSide, out bool ov);
                    if (ov) { fail = true; break; }
                    placed.Add(new LayoutRect((float)Math.Round(c.X - sp.W * 0.5f), (float)Math.Round(c.Y - sp.H * 0.5f), sp.W, sp.H));
                    anchors.Add(pt);
                    pendingSides.Add((i, outSide));
                }
                if (!fail && isDense &&
                    !OverlayPlacement.SatisfiesDenseExitMargin(placed, anchors, null, null, OverlayTokens.CardGap, OverlayPlacement.DenseExitHysteresisGapPx, r2Tether * 0.85f))
                {
                    fail = true;
                }
                if (!fail)
                {
                    foreach (var ps in pendingSides) r2Sides[ps.Idx] = ps.Side;
                }
                if (dx > 0 && fail != lastDense) flips++;
                lastDense = fail;
                isDense = fail;
            }
            Assert.True(flips <= 1, $"Expected ZERO oscillation across 12 1px pan steps, got {flips} mode transitions.");

            // 2) Astra R1-3 exact repro: 1280x720 viewport, two 200x150 cards on the same tile moving Y=420..450 (1px steps)
            //    via PlaceSameTileStackGroup must smoothly slide as ONE unit with ZERO 307px vertical jumps!
            const float r3W = 1280f, r3H = 720f;
            float r3Tether = OverlayPlacement.MaxLandingCardTetherPx(r3W, r3H);
            var sizes = new[] { new Point2(200f, 150f), new Point2(200f, 150f) };
            var centers = new List<Point2>(2);
            Point2 prevC0 = default, prevC1 = default;
            bool hadPrev = false;
            int prevSide = 0;
            for (int y = 420; y <= 450; y++)
            {
                var pt = new Point2(640f, y);
                int pref = OverlayPlacement.ResolvePreferredHorizontalSide(pt.X, 200f, 20f, r3W, prevSide);
                bool ok = OverlayPlacement.PlaceSameTileStackGroup(
                    pt, pref, sizes, OverlayTokens.StackGap, OverlayTokens.CardGap, 20f, pt.Y, r3Tether, r3W, r3H,
                    null, null, centers, out LayoutRect bounds, out int outSide);
                Assert.True(ok, $"Expected stack group to fit cleanly at Y={y}.");
                Assert.Equal(2, centers.Count);
                Assert.True(centers[1].Y > centers[0].Y, "Stack order must stay invariant (card 1 below card 0).");
                Assert.True(OverlayPlacement.EdgeDistanceToPoint(new Point2(bounds.CenterX, bounds.CenterY), bounds.Width, bounds.Height, pt) <= r3Tether + 0.01f);
                if (hadPrev)
                {
                    Assert.True(Math.Abs(centers[0].Y - prevC0.Y) <= 2f, $"Card 0 jumped {Math.Abs(centers[0].Y - prevC0.Y):F1}px at Y={y}.");
                    Assert.True(Math.Abs(centers[1].Y - prevC1.Y) <= 2f, $"Card 1 jumped {Math.Abs(centers[1].Y - prevC1.Y):F1}px at Y={y}.");
                }
                prevC0 = centers[0];
                prevC1 = centers[1];
                prevSide = outSide;
                hadPrev = true;
            }

            // 3) Astra R1-1 exact repro: two compact badges on the SAME tile in 960x420 with distinct per-actor keys
            //    must NEVER swap X centers on a stationary camera!
            const float r1W = 960f, r1H = 420f;
            float badgeTether = OverlayPlacement.MaxLandingBadgeTetherPx(r1W, r1H);
            var badgeSides = new Dictionary<long, int>();
            float firstX0 = float.NaN, firstX1 = float.NaN;
            for (int frame = 0; frame < 6; frame++)
            {
                var placed = new List<LayoutRect>();
                var anchor = new Point2(400f, 210f);
                var xs = new float[2];
                for (int bi = 0; bi < 2; bi++)
                {
                    long key = (12L << 32) | (uint)bi;
                    int prev = badgeSides.TryGetValue(key, out int s) ? s : 0;
                    int pref = OverlayPlacement.ResolvePreferredHorizontalSide(anchor.X, 80f, 14f, r1W, prev, preferLeftDefault: true);
                    var c = OverlayPlacement.FindLocalLandingCenter(
                        anchor, pref, 80f, 24f, 4f, 14f, anchor.Y - 4f, badgeTether, r1W, r1H, placed, null,
                        out int outSide, out bool ov);
                    Assert.False(ov);
                    badgeSides[key] = outSide;
                    placed.Add(new LayoutRect((float)Math.Round(c.X - 40f), (float)Math.Round(c.Y - 12f), 80f, 24f));
                    xs[bi] = c.X;
                }
                if (frame == 0) { firstX0 = xs[0]; firstX1 = xs[1]; }
                else
                {
                    Assert.Equal(firstX0, xs[0]);
                    Assert.Equal(firstX1, xs[1]);
                }
            }
        }

        [Fact]
        public void AstraR1_HideDirectDamage_PreservesUnplacedMovementWarning_AndFiltersDenseCompactFallback()
        {
            // 1) Astra R1-8 exact repro: zero direct damage + 30% movement threat + unplaced combatant
            //    must keep "[1] 已知30%+?" and "[1] 未落位?" even when hideDirectDamage == true!
            var moveEntry = new LandingMonsterThreatEntry(501, "采集小熊", 1, 8, 1.0, 0.3, 0.3, Math.Log(0.3), true, false, false, MonsterDiceMode.StandardUniform1To10, 0, null);
            var unplacedSummary = new LandingTileThreatSummary(
                candidateLandId: 10,
                entries: new[] { moveEntry },
                conditionalThreats: Array.Empty<LandingConditionalThreatEntry>(),
                anyAttackProbability: 0.3,
                hasAnyPositiveSupport: true,
                isAnyAttackExactCertain: false,
                hasEarlierStackedDefender: false,
                hasUnresolvedThreats: true,
                isConditionalOnCurrentStatus: false,
                qualificationNote: "场上有未落位怪物",
                formattedCardText: string.Empty,
                hasEarlierCombatReduction: false,
                fullCardText: string.Empty,
                minAnyAttackProbability: 0.3,
                minAnyAttackHasPositiveSupport: true,
                baselineAnyAttackIsExactCertain: false)
            {
                HasReachableUnplacedCombatant = true
            };
            var fbOff = LandingBadgeFormatter.BuildCompactBadgeFallbacks(1, unplacedSummary, hasVisibleLegend: false, hideDirectDamage: false);
            var fbOn = LandingBadgeFormatter.BuildCompactBadgeFallbacks(1, unplacedSummary, hasVisibleLegend: false, hideDirectDamage: true);
            Assert.Contains("[1] 已知30%+?", fbOff);
            Assert.Contains("[1] 未落位?", fbOff);
            Assert.Contains("[1] 已知30%+?", fbOn);
            Assert.Contains("[1] 未落位?", fbOn);

            // 2) Astra R1-10 exact repro: DenseLegendPlanner.Plan with hideDirectDamage: true must NEVER leak
            //    caller-supplied unfiltered badgeTexts in its final compact fallback!
            var craneDd = new LandingDirectDamageEntry(601, "铜盏仙鹤", MonsterDiceModel.HeroIdCrane_1045, 10451001, 1, 1, 1, 1, 0.5, isCertain: false, isUncertain: true, teleportsToBorn: true);
            var craneSum = MakeSummary(15, directDamages: new[] { craneDd }, uncertainCrane: true, craneNote: "铜盏仙鹤 传送 1伤 (可能)");
            var plan = DenseLegendPlanner.Plan(
                new[] { new DenseLegendEntry(1, craneSum) },
                badgeTexts: new[] { "[1] 鹤传? 直伤1!" }, // intentionally unfiltered caller input!
                cardFont: 14,
                legendMaxW: 160f,
                legendMaxH: 100f,
                probe: (string text, int font, float mw, float mh, out float w) =>
                {
                    // Reject ALL full/split detail lines so planner MUST hit ReturnCompactFallback(), accept compact badge!
                    w = 120f;
                    return text.Contains("鹤传");
                },
                groupSafeEntries: true,
                hideDirectDamage: true);
            Assert.True(plan.IsSingleCard);
            Assert.Contains("鹤传?", plan.SingleText);
            Assert.DoesNotContain("直伤", plan.SingleText);

            // 3) Astra R2-8 exact repro: High severity (30% move + 4 hidden direct damage) AND Crane + unplaced combatant
            //    must compose unplaced-combatant uncertainty independently instead of emitting plain "危!" / "鹤传!"!
            var bear4Dd = new LandingDirectDamageEntry(701, "采集小熊", 1042, 10421001, 1, 1, 4, 4, 1.0, isCertain: true, isUncertain: false);
            var highUnplaced = new LandingTileThreatSummary(
                candidateLandId: 20,
                entries: new[] { moveEntry },
                conditionalThreats: Array.Empty<LandingConditionalThreatEntry>(),
                anyAttackProbability: 0.3,
                hasAnyPositiveSupport: true,
                isAnyAttackExactCertain: false,
                hasEarlierStackedDefender: false,
                hasUnresolvedThreats: true,
                isConditionalOnCurrentStatus: false,
                qualificationNote: "场上有未落位怪物",
                formattedCardText: string.Empty,
                hasEarlierCombatReduction: false,
                fullCardText: string.Empty,
                minAnyAttackProbability: 0.3,
                minAnyAttackHasPositiveSupport: true,
                baselineAnyAttackIsExactCertain: false,
                candidateKind: LandingCandidateKind.Terminal,
                isTeammateActor: true,
                actorDisplayLabel: "P2",
                willBeTeleportedByCrane: false,
                craneTeleportUncertain: false,
                craneTeleportLethalRisk: false,
                craneTeleportNote: null,
                craneTeleportLethalCertain: false,
                directDamageEntries: new[] { bear4Dd },
                totalDirectDamageMin: 4,
                totalDirectDamageMax: 4,
                hasAnyDirectDamage: true,
                hasCertainDirectDamage: true,
                hasUncertainDirectDamage: false)
            {
                HasReachableUnplacedCombatant = true
            };
            Assert.Equal(LandingThreatSeverity.High, highUnplaced.Severity);
            var highFb = LandingBadgeFormatter.BuildCompactBadgeFallbacks(1, highUnplaced, hasVisibleLegend: false, hideDirectDamage: true);
            Assert.DoesNotContain("[1] P2 危!", highFb);
            Assert.Contains("[1] P2 已知30%+?", highFb);
            Assert.Contains("[1] P2 危+?", highFb);
            Assert.Contains("P2危+?", highFb);

            var craneUnplaced = new LandingTileThreatSummary(
                candidateLandId: 21,
                entries: new[] { moveEntry },
                conditionalThreats: Array.Empty<LandingConditionalThreatEntry>(),
                anyAttackProbability: 0.3,
                hasAnyPositiveSupport: true,
                isAnyAttackExactCertain: false,
                hasEarlierStackedDefender: false,
                hasUnresolvedThreats: true,
                isConditionalOnCurrentStatus: false,
                qualificationNote: "场上有未落位怪物",
                formattedCardText: string.Empty,
                hasEarlierCombatReduction: false,
                fullCardText: string.Empty,
                minAnyAttackProbability: 0.3,
                minAnyAttackHasPositiveSupport: true,
                baselineAnyAttackIsExactCertain: false,
                candidateKind: LandingCandidateKind.Terminal,
                isTeammateActor: false,
                actorDisplayLabel: null,
                willBeTeleportedByCrane: true,
                craneTeleportUncertain: false,
                craneTeleportLethalRisk: false,
                craneTeleportNote: "铜盏仙鹤 传送 2伤",
                craneTeleportLethalCertain: false,
                directDamageEntries: new[] { craneDd },
                totalDirectDamageMin: 1,
                totalDirectDamageMax: 1,
                hasAnyDirectDamage: true,
                hasCertainDirectDamage: true,
                hasUncertainDirectDamage: false)
            {
                HasReachableUnplacedCombatant = true
            };
            var craneFb = LandingBadgeFormatter.BuildCompactBadgeFallbacks(1, craneUnplaced, hasVisibleLegend: false, hideDirectDamage: true);
            Assert.DoesNotContain("[1] 鹤传!", craneFb);
            Assert.Contains("[1] 鹤传+?", craneFb);
            Assert.Contains("鹤+?", craneFb);
            Assert.Contains("[1] 已知30%+?", craneFb);
        }

        [Fact]
        public void AstraR2_ZoomRegressions_SlotRetention_PerMemberTether_AndMarkerProtection()
        {
            // 1) Astra R2-2 CRITICAL repro: 720x400 viewport, (162,217,220,198) & (192,261,284,108) with reserved (404,289,107,31),
            //    alternating dx between 0 and 1 must NEVER oscillate dense <-> expanded!
            const float vw = 720f, vh = 400f;
            float tether = OverlayPlacement.MaxLandingCardTetherPx(vw, vh);
            var reserved = new List<LayoutRect> { new LayoutRect(404f, 289f, 107f, 31f) };
            var cards = new (float X, float Y, float W, float H)[]
            {
                (162f, 217f, 220f, 198f),
                (192f, 261f, 284f, 108f)
            };
            bool isDense = true;
            int flips = 0;
            bool prevDense = true;
            var slots = new Dictionary<int, PlacementSlot>();
            for (int step = 0; step < 12; step++)
            {
                int dx = step % 2; // alternates 0, 1, 0, 1, ...
                var placed = new List<LayoutRect>();
                var groups = new List<LayoutRect>();
                var anchors = new List<Point2>();
                var pending = new List<(int Idx, PlacementSlot Slot)>();
                bool fail = false;
                for (int i = 0; i < cards.Length; i++)
                {
                    var sp = cards[i];
                    var pt = new Point2(sp.X + dx, sp.Y);
                    bool hasSlot = slots.TryGetValue(i, out var prevSlot);
                    int prefSide = OverlayPlacement.ResolvePreferredHorizontalSide(pt.X, sp.W, 20f, vw, hasSlot ? prevSlot.Side : 0);
                    float prefY = OverlayTokens.CardCenterYForTitleRow(pt.Y, sp.H, OverlayTokens.CardPadY, 13);
                    var c = OverlayPlacement.FindLocalLandingCenter(
                        pt, prefSide, sp.W, sp.H, OverlayTokens.CardGap, 20f, prefY, tether, vw, vh,
                        placed, reserved, hasSlot ? prevSlot : default, out _, out PlacementSlot chosenSlot, out bool ov);
                    if (ov) { fail = true; break; }
                    var rect = new LayoutRect((float)Math.Round(c.X - sp.W * 0.5f), (float)Math.Round(c.Y - sp.H * 0.5f), sp.W, sp.H);
                    placed.Add(rect);
                    groups.Add(rect);
                    anchors.Add(pt);
                    pending.Add((i, chosenSlot));
                }
                if (!fail && isDense &&
                    !OverlayPlacement.SatisfiesDenseExitMargin(groups, anchors, null, reserved, OverlayTokens.CardGap, OverlayPlacement.DenseExitHysteresisGapPx, tether * 0.85f))
                {
                    fail = true;
                }
                if (!fail)
                {
                    foreach (var p in pending) slots[p.Idx] = p.Slot;
                }
                if (step > 0 && fail != prevDense) flips++;
                prevDense = fail;
                isDense = fail;
            }
            Assert.True(flips <= 1, $"Expected ZERO oscillation on 1px back-and-forth pan, got {flips} flips.");

            // 2) Astra R2-3b MEDIUM repro: 4 x 200x150 stack at (620, 50) in 1280x720 must be REJECTED because
            //    card 4's nearest edge exceeds maxTetherPx (115.2px)!
            float t1280 = OverlayPlacement.MaxLandingCardTetherPx(1280f, 720f);
            var fourCards = new[] { new Point2(200f, 150f), new Point2(200f, 150f), new Point2(200f, 150f), new Point2(200f, 150f) };
            var outCenters = new List<Point2>();
            bool fourOk = OverlayPlacement.PlaceSameTileStackGroup(
                new Point2(620f, 50f), 1, fourCards, OverlayTokens.StackGap, OverlayTokens.CardGap, 20f, 50f,
                t1280, 1280f, 720f, null, null, default, outCenters, out _, out _, out _);
            Assert.False(fourOk, "4-card 150px stack cannot keep card 4 within 115.2px tether and must fall back to dense.");

            // 3) Astra R2-3 HIGH / R3 Low #4 repro: Retaining PlacementSlot prevents obstacle-clearing 1px jump!
            //    At x=331, preferred right side [351..551] collides with obstacle [552..592] under 2px horizontal pad
            //    (551 > 552-2), forcing left side (~111). Moving 1px left to x=330 clears right side (550 == 552-2).
            //    Cold placement (previousSlot=default) jumps ~240px right to 350, while retained slotA moves <=2px!
            var twoCompact = new[] { new Point2(200f, 70f), new Point2(175f, 70f) };
            var obs = new List<LayoutRect> { new LayoutRect(552f, 300f, 40f, 180f) };
            bool okA = OverlayPlacement.PlaceSameTileStackGroup(
                new Point2(331f, 370f), 1, twoCompact, OverlayTokens.StackGap, OverlayTokens.CardGap, 20f, 370f,
                t1280, 1280f, 720f, null, obs, default, outCenters, out LayoutRect bA, out _, out PlacementSlot slotA);
            Assert.True(okA);
            bool okCold = OverlayPlacement.PlaceSameTileStackGroup(
                new Point2(330f, 370f), 1, twoCompact, OverlayTokens.StackGap, OverlayTokens.CardGap, 20f, 370f,
                t1280, 1280f, 720f, null, obs, default, outCenters, out LayoutRect bCold, out _, out _);
            Assert.True(okCold);
            Assert.True(Math.Abs(bCold.X - bA.X) > 150f,
                $"Fixture must verify cold placement flips sides when obstacle clears by 1px (got {bA.X} -> {bCold.X}).");
            bool okB = OverlayPlacement.PlaceSameTileStackGroup(
                new Point2(330f, 370f), 1, twoCompact, OverlayTokens.StackGap, OverlayTokens.CardGap, 20f, 370f,
                t1280, 1280f, 720f, null, obs, slotA, outCenters, out LayoutRect bB, out _, out _);
            Assert.True(okB);
            Assert.True(Math.Abs(bB.X - bA.X) <= 2f && Math.Abs(bB.Y - bA.Y) <= 2f,
                $"Expected retained slot to move <=2px when obstacle clears, jumped ({bA.X},{bA.Y}) -> ({bB.X},{bB.Y}).");

            // 4) Astra R2-4 HIGH repro: Reserving marker footprints BEFORE card layout prevents card at (200,200)
            //    from covering the second tile's severity marker at (300,200)!
            var markers = new List<LayoutRect>
            {
                new LayoutRect(200f - 8f, 200f - 8f, 16f, 16f),
                new LayoutRect(300f - 8f, 200f - 8f, 16f, 16f)
            };
            var cardC = OverlayPlacement.FindLocalLandingCenter(
                new Point2(200f, 200f), 1, 160f, 80f, OverlayTokens.CardGap, 20f, 200f,
                t1280, 1280f, 720f, null, markers, default, out _, out _, out bool cardOv);
            Assert.False(cardOv);
            var cardRect = new LayoutRect((float)Math.Round(cardC.X - 80f), (float)Math.Round(cardC.Y - 40f), 160f, 80f);
            Assert.False(cardRect.Intersects(markers[0]), "Card must not cover its own severity marker.");
            Assert.False(cardRect.Intersects(markers[1]), "Card must not cover another tile's severity marker.");
        }

        [Fact]
        public void Round3_ClampedStackExitOscillation_SnappedTether_PrimaryBadgeUnplaced_AndCaptureDims()
        {
            // 1) Astra R3 CRITICAL repro: 720x400, two 160x60 risk cards on the same tile, card font 13,
            //    reserved rect (426,70,80,50), own marker reserved. Start dense and alternate tile (546,80) <-> (547,80):
            //    must NOT oscillate expanded <-> dense on alternate frames!
            const float vw = 720f;
            const float vh = 400f;
            float maxTether = OverlayPlacement.MaxLandingCardTetherPx(vw, vh);
            var twoCards = new[] { new Point2(160f, 60f), new Point2(160f, 60f) };
            float prefY = OverlayTokens.CardCenterYForTitleRow(80f, 60f, OverlayTokens.CardPadY, 13);
            bool isDense = true;
            int flips = 0;
            bool prevDense = isDense;
            var centers = new List<Point2>();
            for (int frame = 0; frame < 8; frame++)
            {
                float tileX = (frame % 2 == 0) ? 546f : 547f;
                var tilePt = new Point2(tileX, 80f);
                var uiReserved = new List<LayoutRect> { new LayoutRect(426f, 70f, 80f, 50f) };
                var markerList = new List<LayoutRect> { new LayoutRect(tileX - 8f, 80f - 8f, 16f, 16f) };
                var allReserved = new List<LayoutRect> { uiReserved[0], markerList[0] };
                int prefSide = OverlayPlacement.ResolvePreferredHorizontalSide(tileX, 160f, 20f, vw, 0, preferLeftDefault: false);
                bool ok = OverlayPlacement.PlaceSameTileStackGroup(
                    tilePt, prefSide, twoCards, OverlayTokens.StackGap, OverlayTokens.CardGap, 20f, prefY,
                    maxTether, vw, vh, null, allReserved, default, centers, out LayoutRect bounds, out _, out _);
                bool nextDense = !ok;
                if (!nextDense && isDense)
                {
                    var groupRects = new[] { bounds };
                    var groupAnchors = new[] { tilePt };
                    var memberRects = new[]
                    {
                        new LayoutRect((float)Math.Round(centers[0].X - 80f), (float)Math.Round(centers[0].Y - 30f), 160f, 60f),
                        new LayoutRect((float)Math.Round(centers[1].X - 80f), (float)Math.Round(centers[1].Y - 30f), 160f, 60f)
                    };
                    var memberAnchors = new[] { tilePt, tilePt };
                    var ownMarkerIndices = new[] { 0 };
                    float exitTether = maxTether * 0.85f;
                    if (!OverlayPlacement.SatisfiesDenseExitMargin(
                        groupRects, groupAnchors, null, uiReserved,
                        OverlayTokens.CardGap, OverlayPlacement.DenseExitHysteresisGapPx, exitTether,
                        memberRects, memberAnchors, markerList, ownMarkerIndices))
                    {
                        nextDense = true;
                    }
                }
                if (nextDense != prevDense) flips++;
                prevDense = nextDense;
                isDense = nextDense;
            }
            Assert.Equal(0, flips);

            // 2) Astra R3 Low #3 repro: 720x400, single 253x101 card at (301.45, 22.45) with existing pill
            //    (250, 68, 158, 17) and own marker reserved -> final pixel-snapped rect must NEVER exceed 76px tether!
            var anchor3 = new Point2(301.45f, 22.45f);
            var existing3 = new List<LayoutRect> { new LayoutRect(250f, 68f, 158f, 17f) };
            var reserved3 = new List<LayoutRect> { new LayoutRect(301.45f - 8f, 22.45f - 8f, 16f, 16f) };
            var c3 = OverlayPlacement.FindLocalLandingCenter(
                anchor3, 1, 253f, 101f, OverlayTokens.CardGap, 20f, 22.45f,
                maxTether, vw, vh, existing3, reserved3, default, out _, out _, out bool ov3);
            if (!ov3)
            {
                float snappedLeft = (float)Math.Round(c3.X - 253f * 0.5f);
                float snappedTop = (float)Math.Round(c3.Y - 101f * 0.5f);
                var snappedCenter = new Point2(snappedLeft + 253f * 0.5f, snappedTop + 101f * 0.5f);
                float snappedDist = OverlayPlacement.EdgeDistanceToPoint(snappedCenter, 253f, 101f, anchor3);
                Assert.True(snappedDist <= maxTether + 1e-4f,
                    $"Final snapped singleton card exceeded tether: {snappedDist:F3}px > {maxTether:F3}px");
            }

            // 3) Astra R3 Medium (R1-8): Primary compact badge preserves independent unplaced-combatant warning!
            var move30 = new LandingMonsterThreatEntry(201, "守卫A", 1, 8, 1.0, 0.30, 0.30, Math.Log(0.30), true, false, false, MonsterDiceMode.StandardUniform1To10, 0, null);
            var p2Unplaced = MakeSummary(10, new[] { move30 }, Array.Empty<LandingDirectDamageEntry>(), isTeammate: true, actorLabel: "P2");
            p2Unplaced.HasReachableUnplacedCombatant = true;
            string primaryP2 = LandingBadgeFormatter.FormatCompactTileBadge(1, p2Unplaced, hideDirectDamage: true);
            Assert.Contains("30.00%+?", primaryP2);

            var craneUnplaced = MakeSummary(11, new[] { move30 }, Array.Empty<LandingDirectDamageEntry>(), willCrane: true, craneNote: "铜盏仙鹤 传送 2伤");
            craneUnplaced.HasReachableUnplacedCombatant = true;
            string primaryCrane = LandingBadgeFormatter.FormatCompactTileBadge(1, craneUnplaced, hideDirectDamage: true);
            Assert.Contains("30.00%+?", primaryCrane);
            Assert.Contains("鹤传!", primaryCrane);

            var craneHazardOnly = MakeSummary(13, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingDirectDamageEntry>(), willCrane: true, craneNote: "铜盏仙鹤 传送 2伤");
            craneHazardOnly.HasReachableUnplacedCombatant = true;
            string primaryCraneOnly = LandingBadgeFormatter.FormatCompactTileBadge(1, craneHazardOnly, hideDirectDamage: true);
            Assert.Contains("鹤传!", primaryCraneOnly);
            Assert.Contains("未落位?", primaryCraneOnly);

            var bareUnplaced = new LandingTileThreatSummary(
                candidateLandId: 12,
                entries: Array.Empty<LandingMonsterThreatEntry>(),
                conditionalThreats: Array.Empty<LandingConditionalThreatEntry>(),
                anyAttackProbability: 0.0,
                hasAnyPositiveSupport: false,
                isAnyAttackExactCertain: false,
                hasEarlierStackedDefender: false,
                hasUnresolvedThreats: true,
                isConditionalOnCurrentStatus: false,
                qualificationNote: string.Empty,
                formattedCardText: "待确认",
                hasEarlierCombatReduction: false,
                fullCardText: "待确认",
                minAnyAttackProbability: 0.0,
                minAnyAttackHasPositiveSupport: false,
                baselineAnyAttackIsExactCertain: false)
            {
                HasReachableUnplacedCombatant = true
            };
            Assert.Contains("未落位?", LandingBadgeFormatter.FormatCompactTileBadge(1, bareUnplaced, hideDirectDamage: true));

            // 4) Astra R3 Low #2: Shared capture sizing between runtime and OverlayPreview!
            Assert.True(LandingGlassSurface.TryComputeCaptureDimensions(320f, 64f, LandingCardVisualStyle.FrostedGlass, out int cw1, out int ch1));
            Assert.Equal(160, cw1);
            Assert.Equal(32, ch1);
            Assert.False(LandingGlassSurface.TryComputeCaptureDimensions(1200f, 64f, LandingCardVisualStyle.FrostedGlass, out _, out _));
            Assert.True(LandingGlassSurface.TryComputeCaptureDimensions(1920f, 1080f, LandingCardVisualStyle.LiquidGlassEnhanced, out int cw2, out int ch2));
            Assert.Equal(960, cw2);
            Assert.Equal(540, ch2);

            // 5) Astra R6 Low #3: Public layout helpers strictly enforce caller-supplied maxTetherPx even when < sideGapPx!
            var tightPt = new Point2(360f, 200f);
            OverlayPlacement.FindLocalLandingCenter(
                tightPt, 1, 100f, 40f, OverlayTokens.CardGap, 20f, 200f,
                maxTetherPx: 10f, 720f, 400f, null, null, default, out _, out _, out bool tightSingleOv);
            Assert.True(tightSingleOv, "FindLocalLandingCenter must reject when sideGapPx (20) exceeds caller maxTetherPx (10).");
            bool tightStackOk = OverlayPlacement.PlaceSameTileStackGroup(
                tightPt, 1, new[] { new Point2(100f, 40f) }, OverlayTokens.StackGap, OverlayTokens.CardGap, 20f, 200f,
                maxTetherPx: 10f, 720f, 400f, null, null, default, centers, out _, out _, out _);
            Assert.False(tightStackOk, "PlaceSameTileStackGroup must reject when sideGapPx (20) exceeds caller maxTetherPx (10).");

            // 6) Astra R7 Low #5: FindLocalLandingCenter returns the EXACT snapped center that passed tether validation!
            var snapAnchor = new Point2(360.25f, 200f);
            var snapCenter = OverlayPlacement.FindLocalLandingCenter(
                snapAnchor, 1, 100f, 40f, OverlayTokens.CardGap, 20f, 200f,
                maxTetherPx: 19.75f, 720f, 400f, null, null, default, out _, out _, out bool snapOv);
            Assert.False(snapOv);
            float returnedEdgeDist = OverlayPlacement.EdgeDistanceToPoint(snapCenter, 100f, 40f, snapAnchor);
            Assert.True(returnedEdgeDist <= 19.75f + 1e-4f,
                $"FindLocalLandingCenter returned unsnapped center exceeding 19.75px tether: {returnedEdgeDist:F4}px");
        }

        [Fact]
        public void PlaceSameTileStackGroupBestEffort_MatchesStrictWhenFree_AndKeepsCrowded11CardsAnchored()
        {
            const float viewW = 1280f;
            const float viewH = 720f;
            float tether = OverlayPlacement.MaxLandingCardTetherPx(viewW, viewH);
            var strictCenters = new List<Point2>();
            var bestCenters = new List<Point2>();
            var singleSize = new[] { new Point2(210f, 110f) };
            var freePt = new Point2(400f, 360f);

            bool strictOk = OverlayPlacement.PlaceSameTileStackGroup(
                freePt, 1, singleSize, OverlayTokens.StackGap, OverlayTokens.CardGap, 20f, freePt.Y,
                tether, viewW, viewH, null, null, default, strictCenters, out LayoutRect strictBounds, out int strictSide, out PlacementSlot strictSlot);
            bool bestOk = OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                freePt, 1, singleSize, OverlayTokens.StackGap, OverlayTokens.CardGap, 20f, freePt.Y,
                tether, viewW, viewH, null, null, default, bestCenters, out LayoutRect bestBounds, out int bestSide, out PlacementSlot bestSlot, out bool freeOverlap);
            Assert.True(strictOk && bestOk);
            Assert.False(freeOverlap);
            Assert.Equal(strictSide, bestSide);
            Assert.Equal(strictSlot, bestSlot);
            Assert.Equal(strictBounds.X, bestBounds.X);
            Assert.Equal(strictBounds.Y, bestBounds.Y);

            // Simulate 11 tightly clustered landing tiles (matching teammate multi-branch + idle all-player cards).
            var placed = new List<LayoutRect>();
            var reserved = new List<LayoutRect> { new LayoutRect(20f, 20f, 80f, 80f) };
            bool sawOverlap = false;
            for (int i = 0; i < 11; i++)
            {
                var pt = new Point2(280f + (i % 4) * 95f, 210f + (i / 4) * 110f);
                int prefSide = OverlayPlacement.ResolvePreferredHorizontalSide(pt.X, 220f, 20f, viewW, 0, false);
                bool ok = OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                    pt, prefSide, new[] { new Point2(220f, 118f) }, OverlayTokens.StackGap, OverlayTokens.CardGap, 20f, pt.Y,
                    tether, viewW, viewH, placed, reserved, default, bestCenters, out LayoutRect bounds, out _, out _, out bool hadOverlap);
                Assert.True(ok);
                if (hadOverlap) sawOverlap = true;
                Assert.Single(bestCenters);
                Assert.True(bounds.X >= OverlayPlacement.ViewportPad && bounds.XMax <= viewW - OverlayPlacement.ViewportPad + 0.01f);
                Assert.True(bounds.Y >= OverlayPlacement.ViewportPad && bounds.YMax <= viewH - OverlayPlacement.ViewportPad + 0.01f);
                float edgeDist = OverlayPlacement.EdgeDistanceToPoint(bestCenters[0], 220f, 118f, pt);
                Assert.True(edgeDist <= tether + 0.01f, $"Card #{i} drifted {edgeDist:F1}px from its own tile (max {tether:F1}px).");
                placed.Add(bounds);
            }
            Assert.True(sawOverlap, "Expected dense 11-card cluster to exercise best-effort overlap fallback.");
        }

        [Fact]
        public void PlaceSameTileStackGroupBestEffort_AvoidsReservedUiAndRetainsSlotOnTinyPan()
        {
            const float viewW = 800f;
            const float viewH = 480f;
            float tether = OverlayPlacement.MaxLandingCardTetherPx(viewW, viewH);
            var tilePt = new Point2(400f, 240f);
            var sizes = new[] { new Point2(180f, 90f) };
            // Blanket board with placed cards so every local slot overlaps slightly, plus a reserved touch button on the right.
            var placed = new List<LayoutRect>
            {
                new LayoutRect(150f, 120f, 500f, 260f)
            };
            var reserved = new List<LayoutRect>
            {
                new LayoutRect(420f, 195f, 180f, 90f)
            };
            var centers = new List<Point2>();

            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                tilePt, 1, sizes, OverlayTokens.StackGap, OverlayTokens.CardGap, 20f, tilePt.Y,
                tether, viewW, viewH, placed, reserved, default, centers, out LayoutRect b1, out _, out PlacementSlot slot1, out bool ov1));
            Assert.True(ov1);
            // Must pick left/above/below rather than overlapping the reserved UI control on the right.
            float resOx = Math.Min(b1.XMax, reserved[0].XMax) - Math.Max(b1.XMin, reserved[0].XMin);
            float resOy = Math.Min(b1.YMax, reserved[0].YMax) - Math.Max(b1.YMin, reserved[0].YMin);
            Assert.True(resOx <= 0f || resOy <= 0f, "Best-effort placement should avoid reserved UI rects before placed cards.");

            // Tiny 1px pan keeps previous slot without jitter.
            var pannedPt = new Point2(tilePt.X + 1f, tilePt.Y);
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                pannedPt, 1, sizes, OverlayTokens.StackGap, OverlayTokens.CardGap, 20f, pannedPt.Y,
                tether, viewW, viewH, placed, reserved, slot1, centers, out _, out _, out PlacementSlot slot2, out _));
            Assert.Equal(slot1, slot2);
        }

        [Fact]
        public void PlaceSameTileStackGroupBestEffort_FitsFeasibleInterval_RejectsOverflow_AndPartitionsLocally()
        {
            const float viewW = 800f;
            const float viewH = 480f;
            float tether = OverlayPlacement.MaxLandingCardTetherPx(viewW, viewH); // 76.8px
            var tilePt = new Point2(400f, 166f);
            var mixed = new[] { new Point2(200f, 28f), new Point2(200f, 77f), new Point2(200f, 163f) };
            var centers = new List<Point2>();

            // Astra R1 M3: mixed stack (28, 77, 163) at (400, 166) fits inside tether via feasible vertical interval!
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                tilePt, 1, mixed, 4f, 6f, 20f, tilePt.Y, tether, viewW, viewH,
                null, null, null, default, centers, out LayoutRect bStrict, out _, out _, out bool ovStrict));
            Assert.False(ovStrict);
            Assert.Equal(3, centers.Count);
            Assert.True(bStrict.Y >= OverlayPlacement.ViewportPad && bStrict.YMax <= viewH - OverlayPlacement.ViewportPad);
            for (int i = 0; i < 3; i++)
                Assert.True(OverlayPlacement.EdgeDistanceToPoint(centers[i], mixed[i].X, mixed[i].Y, tilePt) <= tether + 0.001f);

            // Crowded fallback also finds tethered feasible interval!
            var blanket = new[] { new LayoutRect(0f, 0f, viewW, viewH) };
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                tilePt, 1, mixed, 4f, 6f, 20f, tilePt.Y, tether, viewW, viewH,
                blanket, null, null, default, centers, out LayoutRect bCrowd, out _, out _, out bool ovCrowd));
            Assert.True(ovCrowd);
            Assert.True(bCrowd.Y >= OverlayPlacement.ViewportPad && bCrowd.YMax <= viewH - OverlayPlacement.ViewportPad);
            for (int i = 0; i < 3; i++)
                Assert.True(OverlayPlacement.EdgeDistanceToPoint(centers[i], mixed[i].X, mixed[i].Y, tilePt) <= tether + 0.001f);

            // Astra R1 M3: three 190px cards (578px > 472px viewport) MUST fail rigid stack placement and partition locally.
            var tallThree = new[] { new Point2(200f, 190f), new Point2(200f, 190f), new Point2(200f, 190f) };
            Assert.False(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                new Point2(400f, 240f), 1, tallThree, 4f, 6f, 20f, 240f, tether, viewW, viewH,
                null, null, null, default, centers, out _, out _, out _, out _));

            var centerPages = OverlayPlacement.PartitionSameTileStackGroups(
                new Point2(400f, 240f), 1, tallThree, new[] { 240f, 240f, 240f },
                4f, 6f, 20f, tether, viewW, viewH, null, null, null);
            Assert.Single(centerPages);
            Assert.Equal(2, centerPages[0].Count);
            Assert.False(centerPages[0][0].Bounds.Intersects(centerPages[0][1].Bounds));

            var edgePages = OverlayPlacement.PartitionSameTileStackGroups(
                new Point2(400f, 50f), 1, tallThree, new[] { 50f, 50f, 50f },
                4f, 6f, 20f, tether, viewW, viewH, null, null, null);
            Assert.True(edgePages.Count >= 2);
            var seen = new HashSet<int>();
            foreach (var pg in edgePages)
            {
                foreach (var sub in pg)
                {
                    Assert.True(sub.Bounds.X >= OverlayPlacement.ViewportPad && sub.Bounds.XMax <= viewW - OverlayPlacement.ViewportPad);
                    Assert.True(sub.Bounds.Y >= OverlayPlacement.ViewportPad && sub.Bounds.YMax <= viewH - OverlayPlacement.ViewportPad);
                    for (int k = 0; k < sub.Count; k++)
                    {
                        seen.Add(sub.StartIndex + k);
                        Assert.True(OverlayPlacement.EdgeDistanceToPoint(sub.Centers[k], 200f, 190f, new Point2(400f, 50f)) <= tether + 0.001f);
                    }
                }
            }
            Assert.Equal(3, seen.Count);
        }

        [Fact]
        public void PlaceSameTileStackGroupBestEffort_PrioritizesControlsOverMarkers_AndRejectsNonFiniteOrUnaligned()
        {
            // Astra R1 M4: reserved touch control strictly beats tile markers regardless of marker overlap area.
            const float viewW = 800f;
            const float viewH = 480f;
            float tether = OverlayPlacement.MaxLandingCardTetherPx(viewW, viewH);
            var cornerTile = new Point2(786f, 6f);
            var card = new[] { new Point2(211f, 91f) };
            var controls = new[] { new LayoutRect(720f, 4f, 76f, 36f) };
            var markers = new[] { new LayoutRect(500f, 4f, 215f, 91f), new LayoutRect(570f, 40f, 220f, 91f) };
            var centers = new List<Point2>();

            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                cornerTile, -1, card, 4f, 6f, 20f, cornerTile.Y, tether, viewW, viewH,
                null, controls, markers, default, centers, out LayoutRect chosen, out _, out _, out bool hadOv));
            Assert.True(hadOv);
            Assert.False(chosen.Intersects(controls[0]), $"Expected zero control overlap, got bounds=({chosen.X},{chosen.Y},{chosen.Width},{chosen.Height}).");
            Assert.True(OverlayPlacement.EdgeDistanceToPoint(centers[0], 211f, 91f, cornerTile) <= tether + 0.001f);

            // Astra R1 L2: non-finite inputs fail cleanly; fractional viewport width uses exact integer rect matching PlacePill.
            Assert.False(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                new Point2(float.NaN, 100f), 1, card, 4f, 6f, 20f, 100f, tether, viewW, viewH,
                null, null, null, default, centers, out _, out _, out _, out _));
            Assert.Empty(centers);
            Assert.False(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                new Point2(100f, 100f), 1, new[] { new Point2(float.PositiveInfinity, 40f) }, 4f, 6f, 20f, 100f, tether, viewW, viewH,
                null, null, null, default, centers, out _, out _, out _, out _));

            const float fracViewW = 300.6f;
            var smallCard = new[] { new Point2(100f, 40f) };
            var blanket = new[] { new LayoutRect(0f, 0f, fracViewW, 240f) };
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                new Point2(290f, 120f), 1, smallCard, 4f, 6f, 20f, 120f, 80f, fracViewW, 240.4f,
                blanket, null, null, default, centers, out LayoutRect snapped, out _, out _, out _));
            Assert.Equal((float)Math.Round(snapped.X), snapped.X);
            Assert.Equal((float)Math.Round(snapped.Y), snapped.Y);
            Assert.Equal(snapped.X, (float)Math.Round(centers[0].X - smallCard[0].X * 0.5f));
            Assert.Equal(snapped.Y, (float)Math.Round(centers[0].Y - smallCard[0].Y * 0.5f));
            Assert.True(snapped.XMax <= fracViewW - OverlayPlacement.ViewportPad);

            // Zero warm heap allocation check on crowded best-effort placement
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 50; i++)
            {
                OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                    cornerTile, -1, card, 4f, 6f, 20f, cornerTile.Y, tether, viewW, viewH,
                    blanket, controls, markers, default, centers, out _, out _, out _, out _);
            }
            Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        [Fact]
        public void CompactLandingCards_ShrinksTokens_PersistsViaPatch_AndAppearsInStyleDisplaySection()
        {
            Assert.True(OverlayTokens.CardBodyFont(18, OverlayDensityTier.Wide, compact: true) <
                        OverlayTokens.CardBodyFont(18, OverlayDensityTier.Wide, compact: false));
            Assert.Equal(11, OverlayTokens.CardBodyFont(18, OverlayDensityTier.Wide, compact: true));
            Assert.Equal(9, OverlayTokens.CardBodyFont(12, OverlayDensityTier.Narrow, compact: true));
            Assert.True(OverlayTokens.QuietSafeFont(11, compact: true) < OverlayTokens.QuietSafeFont(14, compact: false));
            Assert.True(OverlayTokens.MaxCardWidth(1920f, OverlayDensityTier.Wide, compact: true) <
                        OverlayTokens.MaxCardWidth(1920f, OverlayDensityTier.Wide, compact: false));
            Assert.True(OverlayTokens.MaxCardHeight(1080f, compact: true) <
                        OverlayTokens.MaxCardHeight(1080f, compact: false));
            Assert.True(OverlayTokens.CompactCardPadX < OverlayTokens.CardPadX);
            Assert.True(OverlayTokens.CompactCardPadY < OverlayTokens.CardPadY);
            Assert.True(OverlayTokens.CompactCardLineSpacing < OverlayTokens.CardLineSpacing);
            Assert.True(OverlayTokens.CompactSideGap < OverlayTokens.SideGap);

            var a = new PredictorSettings();
            Assert.False(a.CompactLandingCards);
            var b = a.Clone();
            b.CompactLandingCards = true;
            Assert.False(a.StyleSettingsEqual(b));
            Assert.True(b.Clone().CompactLandingCards);

            var patch = new StylePendingPatch();
            patch.RecordDiff(a, b);
            Assert.Equal(true, patch.Entries["compactLandingCards"]);
            var target = new PredictorSettings();
            patch.ApplyTo(target);
            Assert.True(target.CompactLandingCards);

            target.ResetStyleToDefaults();
            Assert.False(target.CompactLandingCards);

            var rows = PopupPagination.BuildStyleRows(600f, 320f, hasSaveWarn: false, out _);
            int secDisp = rows.FindIndex(r => r.Kind == PopupPagination.StyleRowKind.SectionDisplay);
            int hideDd = rows.FindIndex(r => r.Kind == PopupPagination.StyleRowKind.HideDirectDamageToggle);
            int compactIdx = rows.FindIndex(r => r.Kind == PopupPagination.StyleRowKind.CompactLandingCardsToggle);
            int colorHdr = rows.FindIndex(r => r.Kind == PopupPagination.StyleRowKind.ColorHeader);
            Assert.True(secDisp >= 0 && hideDd > secDisp && compactIdx == hideDd + 1 && compactIdx < colorHdr);
        }

        [Fact]
        public void SameTileStackGroup_ClearsTouchControl_HonorsExactSnappedBounds_ReportsNoOverlap_AndSplitsZeroAlloc()
        {
            static double MemberControlOverlap(IReadOnlyList<Point2> centers, IReadOnlyList<Point2> sizes, LayoutRect ctrl)
            {
                double sum = 0.0;
                for (int i = 0; i < sizes.Count; i++)
                {
                    float l = centers[i].X - sizes[i].X * 0.5f;
                    float t = centers[i].Y - sizes[i].Y * 0.5f;
                    float ox = Math.Min(l + sizes[i].X, ctrl.XMax) - Math.Max(l, ctrl.XMin);
                    float oy = Math.Min(t + sizes[i].Y, ctrl.YMax) - Math.Max(t, ctrl.YMin);
                    if (ox > 0f && oy > 0f) sum += (double)ox * oy;
                }
                return sum;
            }

            // R2-M4a: 800x480 touch control (734,10,56,26), tile (796,105), cards 131x45, 158x95, 155x39, tether 76.8px.
            var ctrl = new LayoutRect(734f, 10f, 56f, 26f);
            var m4Sizes = new[] { new Point2(131f, 45f), new Point2(158f, 95f), new Point2(155f, 39f) };
            var m4Tile = new Point2(796f, 105f);
            var centers = new List<Point2>();
            bool m4Ok = OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                m4Tile, preferredSide: -1, m4Sizes, stackGap: 3f, cardGap: 6f, sideGapPx: 18f,
                card0PrefY: 99f, maxTetherPx: 76.8f, viewW: 800f, viewH: 480f,
                placed: Array.Empty<LayoutRect>(), reservedControls: new[] { ctrl }, markerRects: Array.Empty<LayoutRect>(),
                previousSlot: default, centers, out _, out _, out _, out bool m4Overlap);
            Assert.True(m4Ok);
            Assert.Equal(0.0, MemberControlOverlap(centers, m4Sizes, ctrl));
            Assert.False(m4Overlap);
            for (int i = 0; i < m4Sizes.Length; i++)
                Assert.True(OverlayPlacement.EdgeDistanceToPoint(centers[i], m4Sizes[i].X, m4Sizes[i].Y, m4Tile) <= 76.8f);

            // R3-M2: Heterogeneous-width stack with narrow trailing card clears touch control via [tilePt.X - minCw, tilePt.X] column.
            var r3Sizes = new[] { new Point2(160f, 35f), new Point2(160f, 144f), new Point2(42f, 35f) };
            var r3Tile = new Point2(630f, 146.25f);
            bool r3Ok = OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                r3Tile, preferredSide: 1, r3Sizes, stackGap: 4f, cardGap: 6f, sideGapPx: 18f,
                card0PrefY: 140f, maxTetherPx: 76.8f, viewW: 800f, viewH: 480f,
                placed: Array.Empty<LayoutRect>(), reservedControls: new[] { ctrl }, markerRects: Array.Empty<LayoutRect>(),
                previousSlot: default, centers, out _, out _, out _, out bool r3Overlap);
            Assert.True(r3Ok);
            Assert.Equal(0.0, MemberControlOverlap(centers, r3Sizes, ctrl));
            Assert.False(r3Overlap);
            for (int i = 0; i < r3Sizes.Length; i++)
                Assert.True(OverlayPlacement.EdgeDistanceToPoint(centers[i], r3Sizes[i].X, r3Sizes[i].Y, r3Tile) <= 76.8f);

            // R2-M4b: A previousSlot with 0.25 px^2 control overlap MUST lose to a 0.0 px^2 opposite slot.
            var tinySizes = new[] { new Point2(100f, 40f) };
            var tinyTile = new Point2(400f, 240f);
            // At preferredSide=+1, sideGap=20, rawCx=470 -> left=420, top=220; control intersects [420,420.5]x[220,220.5] = 0.25 px^2.
            var tinyCtrl = new LayoutRect(410.5f, 210.5f, 10f, 10f);
            var prevSlot = new PlacementSlot(PlacementSlotKind.TightSide, 1, 0);
            bool tinyOk = OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                tinyTile, preferredSide: 1, tinySizes, stackGap: 2f, cardGap: 6f, sideGapPx: 20f,
                card0PrefY: 240f, maxTetherPx: 120f, viewW: 800f, viewH: 480f,
                placed: Array.Empty<LayoutRect>(), reservedControls: new[] { tinyCtrl }, markerRects: Array.Empty<LayoutRect>(),
                previousSlot: prevSlot, centers, out _, out _, out _, out bool tinyOverlap);
            Assert.True(tinyOk);
            Assert.Equal(0.0, MemberControlOverlap(centers, tinySizes, tinyCtrl));
            Assert.False(tinyOverlap);

            // R2-L1a: Fractional viewport & card sizes where snapped top=24 stays within exact 76px tether.
            var l1Sizes = new[] { new Point2(100f, 60.9f), new Point2(100f, 147.3f), new Point2(100f, 42.7f) };
            var l1Tile = new Point2(54f, 160.2f);
            bool l1Ok = OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                l1Tile, preferredSide: 1, l1Sizes, stackGap: 2f, cardGap: 6f, sideGapPx: 14f,
                card0PrefY: 150f, maxTetherPx: 76f, viewW: 108.6f, viewH: 480f,
                placed: Array.Empty<LayoutRect>(), reservedControls: Array.Empty<LayoutRect>(), markerRects: Array.Empty<LayoutRect>(),
                previousSlot: default, centers, out _, out _, out _, out bool l1Overlap);
            Assert.True(l1Ok);
            Assert.False(l1Overlap);
            for (int i = 0; i < l1Sizes.Length; i++)
                Assert.True(OverlayPlacement.EdgeDistanceToPoint(centers[i], l1Sizes[i].X, l1Sizes[i].Y, l1Tile) <= 76f);

            // R2-L1b: Exact float32 tether boundary with integer dimensions (dx=3, dy=4 -> dist=5f).
            var intSizes = new[] { new Point2(40f, 20f) };
            var intTile = new Point2(100f, 100f);
            Assert.True(OverlayPlacement.TryComputeFeasibleStackTopRange(
                left: 103f, intTile, intSizes, stackGap: 0f, tetherLimit: 5f,
                minIntTop: 4f, maxIntTop: 400f, viewW: 500f, viewH: 500f, stackW: 40f, stackH: 20f,
                out float topLo, out float topHi));
            Assert.True(topLo <= 76f && topHi >= 104f);

            // R4-L2: Viewport float32 epsilon boundary (800x479.999f, two 160x234 cards, gap 4 -> stackH=472, bottom=476 <= 476.0f).
            var epsSizes = new[] { new Point2(160f, 234f), new Point2(160f, 234f) };
            var epsTile = new Point2(400f, 240f);
            bool epsOk = OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                epsTile, preferredSide: 1, epsSizes, stackGap: 4f, cardGap: 6f, sideGapPx: 18f,
                card0PrefY: 121f, maxTetherPx: 76.8f, viewW: 800f, viewH: 479.999f,
                placed: Array.Empty<LayoutRect>(), reservedControls: Array.Empty<LayoutRect>(), markerRects: Array.Empty<LayoutRect>(),
                previousSlot: default, centers, out LayoutRect epsBounds, out _, out _, out bool epsOv);
            Assert.True(epsOk);
            Assert.Equal(4f, epsBounds.Y);
            Assert.False(epsOv);

            // R2-L2: hadOverlap must be false when accepted placement has empty obstacle lists.
            var l2Sizes = new[] { new Point2(248f, 85f), new Point2(207f, 141f), new Point2(128f, 136f) };
            var l2Tile = new Point2(245f, 259f);
            bool l2Ok = OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                l2Tile, preferredSide: 1, l2Sizes, stackGap: 2f, cardGap: 6f, sideGapPx: 18f,
                card0PrefY: 253f, maxTetherPx: 160f, viewW: 800f, viewH: 480f,
                placed: Array.Empty<LayoutRect>(), reservedControls: Array.Empty<LayoutRect>(), markerRects: Array.Empty<LayoutRect>(),
                previousSlot: default, centers, out _, out _, out _, out bool l2Overlap);
            Assert.True(l2Ok);
            Assert.False(l2Overlap);

            // R2-L4b: PartitionSameTileStackGroupsInto allocates 0 warm bytes on repeated 3-card splits.
            var splitSizes = new[] { new Point2(166f, 198f), new Point2(166f, 198f), new Point2(166f, 198f) };
            var splitPrefYs = new[] { 50f, 50f, 50f };
            var splitTile = new Point2(400f, 50f);
            var scratch = new OverlayPlacement.SameTilePartitionScratch();
            int pagesWarm = 0;
            for (int w = 0; w < 64; w++)
            {
                pagesWarm = OverlayPlacement.PartitionSameTileStackGroupsInto(
                    scratch, splitTile, 1, splitSizes, splitPrefYs, 2f, 6f, 18f, 120f, 800f, 480f,
                    Array.Empty<LayoutRect>(), Array.Empty<LayoutRect>(), Array.Empty<LayoutRect>());
            }
            Assert.Equal(2, pagesWarm);
            long minAlloc = long.MaxValue;
            int mismatch = 0;
            for (int trial = 0; trial < 3; trial++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++)
                {
                    int p = OverlayPlacement.PartitionSameTileStackGroupsInto(
                        scratch, splitTile, 1, splitSizes, splitPrefYs, 2f, 6f, 18f, 120f, 800f, 480f,
                        Array.Empty<LayoutRect>(), Array.Empty<LayoutRect>(), Array.Empty<LayoutRect>());
                    if (p != 2) mismatch++;
                }
                long delta = GC.GetAllocatedBytesForCurrentThread() - before;
                if (delta < minAlloc) minAlloc = delta;
                if (minAlloc == 0L) break;
            }
            Assert.Equal(0, mismatch);
            Assert.Equal(0L, minAlloc);
        }

#if HAS_GAME_REFS
        [Fact]
        public void RenderLandingThreatHints_NeverAutoConsolidatesIntoSideLegend()
        {
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            var rendererType = typeof(MonsterPathPredictor.Runtime.DashedOverlayRenderer);
            var renderMethod = rendererType.GetMethod("RenderLandingThreatHints", flags);
            var legendMethod = rendererType.GetMethod("RenderCompactLandingBadgesAndLegend", flags);
            var preferDenseMethod = typeof(OverlayTokens).GetMethod("PreferDenseLayout", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            Assert.NotNull(renderMethod);
            Assert.NotNull(legendMethod);
            Assert.NotNull(preferDenseMethod);

            var single = new System.Reflection.Emit.OpCode[256];
            var multi = new System.Reflection.Emit.OpCode[256];
            foreach (var f in typeof(System.Reflection.Emit.OpCodes).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            {
                var op = (System.Reflection.Emit.OpCode)f.GetValue(null);
                ushort v = (ushort)op.Value;
                if (v < 0x100) single[v] = op;
                else if ((v & 0xFF00) == 0xFE00) multi[v & 0xFF] = op;
            }

            var il = renderMethod.GetMethodBody().GetILAsByteArray();
            var module = rendererType.Module;
            bool callsBestEffort = false;
            int i = 0;
            while (i < il.Length)
            {
                byte b = il[i++];
                var op = b == 0xFE ? multi[il[i++]] : single[b];
                switch (op.OperandType)
                {
                    case System.Reflection.Emit.OperandType.InlineNone: break;
                    case System.Reflection.Emit.OperandType.ShortInlineBrTarget:
                    case System.Reflection.Emit.OperandType.ShortInlineI:
                    case System.Reflection.Emit.OperandType.ShortInlineVar: i += 1; break;
                    case System.Reflection.Emit.OperandType.InlineVar: i += 2; break;
                    case System.Reflection.Emit.OperandType.InlineBrTarget:
                    case System.Reflection.Emit.OperandType.InlineI:
                    case System.Reflection.Emit.OperandType.ShortInlineR:
                    case System.Reflection.Emit.OperandType.InlineString:
                    case System.Reflection.Emit.OperandType.InlineSig: i += 4; break;
                    case System.Reflection.Emit.OperandType.InlineI8:
                    case System.Reflection.Emit.OperandType.InlineR: i += 8; break;
                    case System.Reflection.Emit.OperandType.InlineSwitch:
                        i += 4 + BitConverter.ToInt32(il, i) * 4;
                        break;
                    case System.Reflection.Emit.OperandType.InlineMethod:
                        int tok = BitConverter.ToInt32(il, i);
                        i += 4;
                        var resolved = module.ResolveMethod(tok);
                        Assert.NotEqual(legendMethod, resolved);
                        Assert.NotEqual(preferDenseMethod, resolved);
                        if (resolved != null && resolved.Name == nameof(OverlayPlacement.PlaceSameTileStackGroupBestEffort))
                            callsBestEffort = true;
                        break;
                    case System.Reflection.Emit.OperandType.InlineField:
                    case System.Reflection.Emit.OperandType.InlineType:
                    case System.Reflection.Emit.OperandType.InlineTok:
                        i += 4;
                        break;
                }
            }
            Assert.True(callsBestEffort, "RenderLandingThreatHints must place each tile group via PlaceSameTileStackGroupBestEffort.");
        }
#endif
    }
}
