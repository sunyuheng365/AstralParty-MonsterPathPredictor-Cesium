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

            // 4) Continuous zoom-out sweep (3 tiles converging from 300px spacing down to 40px):
            //    Every accepted expanded-card layout has ZERO overlap and ZERO flung cards (> maxTether)!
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
                float gap = denseHysteresis ? (OverlayTokens.CardGap + OverlayPlacement.DenseExitHysteresisGapPx) : OverlayTokens.CardGap;
                float tether = denseHysteresis ? (maxTether * 0.85f) : maxTether;
                bool anyFail = false;
                for (int ti = 0; ti < tiles.Length; ti++)
                {
                    int prev = sides.TryGetValue(ti, out int s) ? s : 0;
                    int pref = OverlayPlacement.ResolvePreferredHorizontalSide(tiles[ti].X, 200f, 20f, viewW, prev);
                    var c = OverlayPlacement.FindLocalLandingCenter(
                        tiles[ti], pref, 200f, 120f, gap, 20f, tiles[ti].Y, tether, viewW, viewH, placed, null,
                        out int outSide, out bool ov);
                    if (ov) { anyFail = true; break; }
                    Assert.True(OverlayPlacement.EdgeDistanceToPoint(c, 200f, 120f, tiles[ti]) <= tether + 0.01f);
                    placed.Add(new LayoutRect(c.X - 100f, c.Y - 60f, 200f, 120f));
                    sides[ti] = outSide;
                }
                if (step > 0 && anyFail != prevDense) modeTransitions++;
                prevDense = anyFail;
                denseHysteresis = anyFail;
            }
            Assert.True(modeTransitions <= 1, $"Expected monotonic single transition into dense mode during zoom-out, got {modeTransitions}.");
        }
    }
}
