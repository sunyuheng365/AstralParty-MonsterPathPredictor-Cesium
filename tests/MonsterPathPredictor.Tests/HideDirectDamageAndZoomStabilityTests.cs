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

            // 3) Astra R2-3 HIGH repro: Retaining PlacementSlot prevents obstacle-clearing 1px jump!
            //    Two compact 200x70 cards at (331,370)->(332,370) with reserved (300,320,55,100) blocking right side at x=331:
            //    once placed in a valid tethered slot, clearing the obstacle by 1px retains that slot with <= 2px movement!
            var twoCompact = new[] { new Point2(200f, 70f), new Point2(175f, 70f) };
            var obs = new List<LayoutRect> { new LayoutRect(348f, 300f, 40f, 180f) };
            bool okA = OverlayPlacement.PlaceSameTileStackGroup(
                new Point2(331f, 370f), 1, twoCompact, OverlayTokens.StackGap, OverlayTokens.CardGap, 20f, 370f,
                t1280, 1280f, 720f, null, obs, default, outCenters, out LayoutRect bA, out _, out PlacementSlot slotA);
            Assert.True(okA);
            var obsCleared = new List<LayoutRect> { new LayoutRect(348f, 300f, 4f, 180f) }; // cleared right side at x=332
            bool okB = OverlayPlacement.PlaceSameTileStackGroup(
                new Point2(332f, 370f), 1, twoCompact, OverlayTokens.StackGap, OverlayTokens.CardGap, 20f, 370f,
                t1280, 1280f, 720f, null, obsCleared, slotA, outCenters, out LayoutRect bB, out _, out _);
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
    }
}
