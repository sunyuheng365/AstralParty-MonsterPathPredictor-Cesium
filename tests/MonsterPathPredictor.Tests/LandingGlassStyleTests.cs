using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using MonsterPathPredictor.Core;
#if HAS_GAME_REFS
using MonsterPathPredictor.Runtime;
using UnityEngine;
#endif
using Xunit;

namespace MonsterPathPredictor.Tests
{
    public class LandingGlassStyleTests
    {
        private sealed class SimpleConfigStore : IConfigStore
        {
            public readonly Dictionary<string, object> Data = new Dictionary<string, object>(StringComparer.Ordinal);
            public long StoreRevision => 1;
            public bool Has(string key) => Data.ContainsKey(key);
            public bool TryGetInt(string key, out int value)
            {
                value = 0;
                if (Data.TryGetValue(key, out var v) && v is int i) { value = i; return true; }
                return false;
            }
            public bool GetBool(string key, bool defaultValue) => Data.TryGetValue(key, out var v) && v is bool b ? b : defaultValue;
            public int GetInt(string key, int defaultValue) => TryGetInt(key, out int i) ? i : defaultValue;
            public float GetFloat(string key, float defaultValue) => Data.TryGetValue(key, out var v) && v is float f ? f : defaultValue;
            public string GetString(string key, string defaultValue) => Data.TryGetValue(key, out var v) && v is string s ? s : defaultValue;
            public void Set(string key, bool value) => Data[key] = value;
            public void Set(string key, int value) => Data[key] = value;
            public void Set(string key, float value) => Data[key] = value;
            public void Set(string key, string value) => Data[key] = value;
            public ConfigReloadStatus ReloadIfChanged() => ConfigReloadStatus.Unchanged;
            public bool TrySaveIfRevisionMatches(long expectedRevision, bool hasPendingLocalChanges, out bool saved, out bool conflictReloaded, out bool reloadFailed)
            {
                saved = true;
                conflictReloaded = false;
                reloadFailed = false;
                return true;
            }
            public bool Save() => true;
        }

        [Theory]
        [InlineData("default", LandingCardVisualStyle.Default)]
        [InlineData("DEFAULT", LandingCardVisualStyle.Default)]
        [InlineData("默认", LandingCardVisualStyle.Default)]
        [InlineData("0", LandingCardVisualStyle.Default)]
        [InlineData("frosted", LandingCardVisualStyle.FrostedGlass)]
        [InlineData("frost", LandingCardVisualStyle.FrostedGlass)]
        [InlineData("frosted_glass", LandingCardVisualStyle.FrostedGlass)]
        [InlineData("frostedglass", LandingCardVisualStyle.FrostedGlass)]
        [InlineData("磨砂玻璃", LandingCardVisualStyle.FrostedGlass)]
        [InlineData("毛玻璃", LandingCardVisualStyle.FrostedGlass)]
        [InlineData("1", LandingCardVisualStyle.FrostedGlass)]
        [InlineData("gaussian", LandingCardVisualStyle.GaussianBlur)]
        [InlineData("gauss", LandingCardVisualStyle.GaussianBlur)]
        [InlineData("gaussian_blur", LandingCardVisualStyle.GaussianBlur)]
        [InlineData("gaussianblur", LandingCardVisualStyle.GaussianBlur)]
        [InlineData("高斯模糊", LandingCardVisualStyle.GaussianBlur)]
        [InlineData("3", LandingCardVisualStyle.GaussianBlur)]
        [InlineData("liquid", LandingCardVisualStyle.LiquidGlass)]
        [InlineData("liquid_glass", LandingCardVisualStyle.LiquidGlass)]
        [InlineData("liquidglass", LandingCardVisualStyle.LiquidGlass)]
        [InlineData("液态玻璃", LandingCardVisualStyle.LiquidGlass)]
        [InlineData("2", LandingCardVisualStyle.LiquidGlass)]
        [InlineData("liquid_enhanced", LandingCardVisualStyle.LiquidGlassEnhanced)]
        [InlineData("liquidenhanced", LandingCardVisualStyle.LiquidGlassEnhanced)]
        [InlineData("prism", LandingCardVisualStyle.LiquidGlassEnhanced)]
        [InlineData("enhanced", LandingCardVisualStyle.LiquidGlassEnhanced)]
        [InlineData("液态玻璃增强", LandingCardVisualStyle.LiquidGlassEnhanced)]
        [InlineData("4", LandingCardVisualStyle.LiquidGlassEnhanced)]
        [InlineData("", LandingCardVisualStyle.Default)]
        [InlineData("unknown-style", LandingCardVisualStyle.Default)]
        public void ParseLandingCardStyle_RecognizesCanonicalAliasesAndFallsBackSafely(string raw, LandingCardVisualStyle expected)
        {
            Assert.Equal(expected, PredictorSettings.ParseLandingCardStyle(raw));
        }

        [Theory]
        [InlineData("white", LandingCardGlassTone.White)]
        [InlineData("WHITE", LandingCardGlassTone.White)]
        [InlineData("白色", LandingCardGlassTone.White)]
        [InlineData("0", LandingCardGlassTone.White)]
        [InlineData("", LandingCardGlassTone.White)]
        [InlineData("unknown", LandingCardGlassTone.White)]
        [InlineData("gray", LandingCardGlassTone.Gray)]
        [InlineData("grey", LandingCardGlassTone.Gray)]
        [InlineData("dark", LandingCardGlassTone.Gray)]
        [InlineData("灰色", LandingCardGlassTone.Gray)]
        [InlineData("灰", LandingCardGlassTone.Gray)]
        [InlineData("1", LandingCardGlassTone.Gray)]
        public void ParseLandingCardGlassTone_RecognizesAliases(string raw, LandingCardGlassTone expected)
        {
            Assert.Equal(expected, PredictorSettings.ParseLandingCardGlassTone(raw));
        }

        [Fact]
        public void Settings_RoundTripCloneClampEqualityAndReset()
        {
            var s = new PredictorSettings();
            Assert.Equal(LandingCardVisualStyle.Default, s.LandingCardStyle);
            Assert.Equal(LandingCardGlassTone.White, s.LandingCardGlassTone);
            Assert.False(s.HideDirectDamageHints);
            Assert.Equal("默认", PredictorSettings.FormatLandingCardStyleLabel(LandingCardVisualStyle.Default));
            Assert.Equal("磨砂玻璃", PredictorSettings.FormatLandingCardStyleLabel(LandingCardVisualStyle.FrostedGlass));
            Assert.Equal("高斯模糊", PredictorSettings.FormatLandingCardStyleLabel(LandingCardVisualStyle.GaussianBlur));
            Assert.Equal("液态玻璃", PredictorSettings.FormatLandingCardStyleLabel(LandingCardVisualStyle.LiquidGlass));
            Assert.Equal("液态玻璃增强", PredictorSettings.FormatLandingCardStyleLabel(LandingCardVisualStyle.LiquidGlassEnhanced));
            Assert.Equal("白色", PredictorSettings.FormatLandingCardGlassToneLabel(LandingCardGlassTone.White));
            Assert.Equal("灰色", PredictorSettings.FormatLandingCardGlassToneLabel(LandingCardGlassTone.Gray));

            foreach (LandingCardVisualStyle mode in new[]
            {
                LandingCardVisualStyle.Default,
                LandingCardVisualStyle.FrostedGlass,
                LandingCardVisualStyle.GaussianBlur,
                LandingCardVisualStyle.LiquidGlass,
                LandingCardVisualStyle.LiquidGlassEnhanced
            })
            {
                string key = PredictorSettings.FormatLandingCardStyle(mode);
                Assert.Equal(mode, PredictorSettings.ParseLandingCardStyle(key));
            }

            s.LandingCardStyle = (LandingCardVisualStyle)99;
            s.ClampInPlace();
            Assert.Equal(LandingCardVisualStyle.Default, s.LandingCardStyle);

            var a = new PredictorSettings { LandingCardStyle = LandingCardVisualStyle.FrostedGlass };
            var b = a.Clone();
            Assert.Equal(LandingCardVisualStyle.FrostedGlass, b.LandingCardStyle);
            Assert.True(a.StyleSettingsEqual(b));

            b.LandingCardStyle = LandingCardVisualStyle.LiquidGlass;
            Assert.False(a.StyleSettingsEqual(b));

            b.ResetStyleToDefaults();
            Assert.Equal(LandingCardVisualStyle.Default, b.LandingCardStyle);
        }

        [Fact]
        public void ConfigPersistence_RoundTripsLandingCardStyleAndPreservesAcrossExternalReload()
        {
            var before = new PredictorSettings();
            var after = before.Clone();
            after.LandingCardStyle = LandingCardVisualStyle.LiquidGlass;

            var patch = new StylePendingPatch();
            patch.RecordDiff(before, after);
            Assert.Single(patch.Entries);
            Assert.Equal("liquid", (string)patch.Entries["landingCardStyle"]);

            var reloaded = new PredictorSettings { LineWidth = 5.0f, LandingCardStyle = LandingCardVisualStyle.Default };
            patch.ApplyTo(reloaded);
            Assert.Equal(5.0f, reloaded.LineWidth);
            Assert.Equal(LandingCardVisualStyle.LiquidGlass, reloaded.LandingCardStyle);

            var store = new SimpleConfigStore();
            store.Set("configVersion", 3);
            store.Set("landingCardStyle", "frosted");
            var coordinator = new ConfigPersistenceCoordinator();
            var read = coordinator.Load(store, false, raw => raw, null, out _, null);
            Assert.Equal(LandingCardVisualStyle.FrostedGlass, read.LandingCardStyle);

            Assert.True(coordinator.SaveStylePatch(store, patch, raw => raw, out _));
            Assert.Equal("liquid", store.GetString("landingCardStyle", "default"));

            after.ResetStyleToDefaults();
            patch.Clear();
            patch.RecordAllStyleKeys(after);
            patch.ApplyTo(reloaded);
            Assert.Equal(LandingCardVisualStyle.Default, reloaded.LandingCardStyle);
        }

        [Fact]
        public void StyleTab_PlacesExperimentalHeaderAndDropdownAtVeryTop_AndDropdownFitsBounds()
        {
            var rowsNoWarn = PopupPagination.BuildStyleRows(maxContentH: 420f, contentW: 320f, hasSaveWarn: false, out _);
            Assert.True(rowsNoWarn.Count >= 4);
            Assert.Equal(PopupPagination.StyleRowKind.ExperimentalCardStyleHeader, rowsNoWarn[0].Kind);
            Assert.Equal(PopupPagination.StyleRowKind.LandingCardStyleDropdown, rowsNoWarn[1].Kind);
            Assert.Equal(PopupPagination.StyleRowKind.LandingCardGlassToneRow, rowsNoWarn[2].Kind);
            Assert.Equal(PopupPagination.StyleRowKind.SectionLine, rowsNoWarn[3].Kind);
            Assert.Contains(rowsNoWarn, r => r.Kind == PopupPagination.StyleRowKind.HideDirectDamageToggle);
            Assert.Contains(rowsNoWarn, r => r.Kind == PopupPagination.StyleRowKind.CompactLandingCardsToggle);

            var rowsWithWarn = PopupPagination.BuildStyleRows(maxContentH: 420f, contentW: 320f, hasSaveWarn: true, out _);
            Assert.Equal(PopupPagination.StyleRowKind.ExperimentalCardStyleHeader, rowsWithWarn[0].Kind);
            Assert.Equal(PopupPagination.StyleRowKind.LandingCardStyleDropdown, rowsWithWarn[1].Kind);
            Assert.Equal(PopupPagination.StyleRowKind.LandingCardGlassToneRow, rowsWithWarn[2].Kind);
            Assert.Equal(PopupPagination.StyleRowKind.SaveWarning, rowsWithWarn[3].Kind);
            Assert.Equal(PopupPagination.StyleRowKind.SectionLine, rowsWithWarn[4].Kind);

            // Ultra-cramped panel height (e.g. 80-100px panel -> maxContentH 24..32px):
            // Page 1 must keep the interactive dropdown row (combined compact mode) rather than stranding an orphan header.
            var rowsCramped = PopupPagination.BuildStyleRows(maxContentH: 28f, contentW: 120f, hasSaveWarn: true, out float crampedGap);
            var crampedPages = PopupPagination.PaginateStyleRows(rowsCramped, crampedGap, 28f);
            Assert.True(crampedPages.Count >= 1 && crampedPages[0].Count >= 1);
            Assert.Equal(PopupPagination.StyleRowKind.LandingCardStyleDropdown, rowsCramped[crampedPages[0].StartIndex].Kind);
            Assert.Equal(1, rowsCramped[crampedPages[0].StartIndex].StartIndex);

            // Normal placement: opens directly below trigger with all 5 options.
            PopupPagination.ComputeDropdownOverlayGeometry(
                triggerTopY: 90f, triggerBottomY: 114f, triggerW: 280f, preferredItemH: 24f,
                optionCount: 5, panelHeight: 420f,
                out float menuY, out float menuW, out float menuH, out float itemH, out _, out _);
            Assert.Equal(280f, menuW);
            Assert.True(menuY >= 114f && menuY + menuH <= 420f);
            Assert.Equal(24f, itemH);

            // Near bottom edge: flips cleanly above trigger while staying in-bounds for 5 options.
            PopupPagination.ComputeDropdownOverlayGeometry(
                triggerTopY: 200f, triggerBottomY: 224f, triggerW: 240f, preferredItemH: 24f,
                optionCount: 5, panelHeight: 240f,
                out float flipY, out _, out float flipH, out _, out _, out _);
            Assert.True(flipY >= 0f && flipY + flipH <= 200f);

            // Cramped viewport: shrinks cleanly for 5 options and never exceeds [0, panelHeight].
            PopupPagination.ComputeDropdownOverlayGeometry(
                triggerTopY: 24f, triggerBottomY: 42f, triggerW: 120f, preferredItemH: 24f,
                optionCount: 5, panelHeight: 56f,
                out float crampedY, out _, out float crampedH, out float crampedItemH, out _, out _);
            Assert.True(crampedY >= 0f && crampedY + crampedH <= 56f);
            Assert.True(crampedItemH >= 4f);
        }

        [Fact]
        public void GlassSurface_AnalyticalGeometry_StyleDistinction_AndSeverityTinting()
        {
            Assert.Null(LandingGlassSurface.GenerateNineSlice(LandingCardVisualStyle.Default, LandingThreatSeverity.High, false, false));
            Assert.Null(LandingGlassSurface.RenderExactCard(160, 64, LandingCardVisualStyle.Default, LandingThreatSeverity.High, false, false));

            var frostedNoLive = LandingGlassSurface.GenerateNineSlice(LandingCardVisualStyle.FrostedGlass, LandingThreatSeverity.High, false, false);
            var frostedLive = LandingGlassSurface.GenerateNineSlice(LandingCardVisualStyle.FrostedGlass, LandingThreatSeverity.High, false, true);
            var liquidNoLive = LandingGlassSurface.GenerateNineSlice(LandingCardVisualStyle.LiquidGlass, LandingThreatSeverity.High, false, false);
            var liquidLive = LandingGlassSurface.GenerateNineSlice(LandingCardVisualStyle.LiquidGlass, LandingThreatSeverity.High, false, true);
            var frostedSafe = LandingGlassSurface.GenerateNineSlice(LandingCardVisualStyle.FrostedGlass, LandingThreatSeverity.Safe, false, false);

            foreach (var bmp in new[] { frostedNoLive, frostedLive, liquidNoLive, liquidLive, frostedSafe })
            {
                Assert.NotNull(bmp);
                Assert.Equal(LandingGlassSurface.NineSliceTextureSize, bmp.Width);
                Assert.Equal(LandingGlassSurface.NineSliceTextureSize, bmp.Height);
                Assert.Equal(bmp.Width * bmp.Height * 4, bmp.Rgba.Length);
                Assert.True(bmp.Scale9X > 0 && bmp.Scale9Y > 0);
                Assert.True(bmp.Scale9W > 0 && bmp.Scale9H > 0);
                Assert.True(bmp.Scale9X + bmp.Scale9W < bmp.Width);
                Assert.True(bmp.Scale9Y + bmp.Scale9H < bmp.Height);

                // Extreme outer corner (0, 0) must stay transparent.
                Assert.Equal(0, bmp.Rgba[3]);

                // Bottom drop shadow band outside card bottom edge must be visible.
                int shadowX = bmp.Width / 2;
                int shadowY = bmp.Height - bmp.OutsetPx + 1;
                Assert.True(bmp.Rgba[(shadowY * bmp.Width + shadowX) * 4 + 3] > 0);

                // Top specular rim at card top center must be brighter than interior center.
                int rimIdx = (bmp.OutsetPx * bmp.Width + bmp.Width / 2) * 4;
                int midIdx = ((bmp.Height / 2) * bmp.Width + bmp.Width / 2) * 4;
                int rimLum = bmp.Rgba[rimIdx] + bmp.Rgba[rimIdx + 1] + bmp.Rgba[rimIdx + 2];
                int midLum = bmp.Rgba[midIdx] + bmp.Rgba[midIdx + 1] + bmp.Rgba[midIdx + 2];
                Assert.True(rimLum > midLum, $"Expected top rim ({rimLum}) brighter than interior ({midLum}).");
            }

            // Liquid Glass has fuller capsule radius and deeper shadow outset than Frosted Glass.
            Assert.True(liquidNoLive.CornerRadiusPx > frostedNoLive.CornerRadiusPx);
            Assert.True(liquidNoLive.OutsetPx > frostedNoLive.OutsetPx);

            // Live backdrop mode lowers interior opacity so the real blurred game board shines through.
            int centerIdx = ((64) * 128 + 64) * 4;
            Assert.True(frostedLive.Rgba[centerIdx + 3] < frostedNoLive.Rgba[centerIdx + 3]);
            Assert.True(liquidLive.Rgba[centerIdx + 3] < liquidNoLive.Rgba[centerIdx + 3]);

            // Liquid Glass interior is more translucent than matte Frosted Glass.
            Assert.True(liquidNoLive.Rgba[centerIdx + 3] < frostedNoLive.Rgba[centerIdx + 3]);

            // Frosted Glass exhibits matte micro-grain pixel variation, while Liquid Glass is optically smooth.
            double frostedNoise = MeasureHorizontalLumaDelta(frostedNoLive, y: 64, x0: 44, x1: 84);
            double liquidNoise = MeasureHorizontalLumaDelta(liquidNoLive, y: 64, x0: 44, x1: 84);
            Assert.True(frostedNoise > liquidNoise * 3.0, $"Expected frosted grain ({frostedNoise:F2}) >> liquid smoothness ({liquidNoise:F2}).");

            // Severity tinting shifts High (red) vs Safe (green) noticeably.
            int highRG = frostedNoLive.Rgba[centerIdx] - frostedNoLive.Rgba[centerIdx + 1];
            int safeRG = frostedSafe.Rgba[centerIdx] - frostedSafe.Rgba[centerIdx + 1];
            Assert.True(highRG > safeRG);

            // Exact card dimensions include symmetric shadow outset.
            var exact = LandingGlassSurface.RenderExactCard(180, 68, LandingCardVisualStyle.LiquidGlass, LandingThreatSeverity.Medium, false, true);
            Assert.NotNull(exact);
            Assert.Equal(180 + exact.OutsetPx * 2, exact.Width);
            Assert.Equal(68 + exact.OutsetPx * 2, exact.Height);

            // HiDPI 2x generation doubles source pixel dimensions and 9-slice coordinates while keeping logical outset/radius.
            var liquid2x = LandingGlassSurface.GenerateNineSlice(LandingCardVisualStyle.LiquidGlass, LandingThreatSeverity.High, false, false, isCompact: false, pixelScale: 2);
            Assert.NotNull(liquid2x);
            Assert.Equal(2, liquid2x.PixelScale);
            Assert.Equal(LandingGlassSurface.NineSliceTextureSize * 2, liquid2x.Width);
            Assert.Equal(LandingGlassSurface.NineSliceTextureSize * 2, liquid2x.Height);
            Assert.Equal(liquidNoLive.OutsetPx, liquid2x.OutsetPx);
            Assert.Equal(liquidNoLive.Scale9X * 2, liquid2x.Scale9X);
            Assert.Equal(liquidNoLive.Scale9W * 2, liquid2x.Scale9W);
            Assert.Equal(2, LandingGlassSurface.NormalizePixelScale(2.0f));
            Assert.Equal(1, LandingGlassSurface.NormalizePixelScale(1.0f));

            // Compact badge slice geometry (24px tall liquid risk badge) never compresses vertical 9-slice margins!
            Assert.True(LandingGlassSurface.IsCompactCard(24f));
            Assert.False(LandingGlassSurface.IsCompactCard(64f));
            var compactLiquid = LandingGlassSurface.GenerateNineSlice(LandingCardVisualStyle.LiquidGlass, LandingThreatSeverity.High, false, true, isCompact: true, pixelScale: 2);
            Assert.NotNull(compactLiquid);
            int logicalMargin = compactLiquid.Scale9Y / compactLiquid.PixelScale;
            Assert.True(logicalMargin * 2 <= 24 + compactLiquid.OutsetPx * 2,
                $"Expected 2*margin ({logicalMargin * 2}) <= compact badge image height ({24 + compactLiquid.OutsetPx * 2}).");
        }

        [Fact]
        public void FourHtmlGlassMaterials_WhiteAndGrayTones_LensMeshAndLightInkContrast()
        {
            // 1) All 4 glass presets x 2 base tones generate valid surfaces with unmistakable visual separation.
            var styles = new[]
            {
                LandingCardVisualStyle.FrostedGlass,
                LandingCardVisualStyle.GaussianBlur,
                LandingCardVisualStyle.LiquidGlass,
                LandingCardVisualStyle.LiquidGlassEnhanced
            };
            int centerIdx = (64 * 128 + 64) * 4;
            foreach (var st in styles)
            {
                var whiteBmp = LandingGlassSurface.GenerateNineSlice(st, LandingThreatSeverity.High, false, true, LandingCardGlassTone.White);
                var grayBmp = LandingGlassSurface.GenerateNineSlice(st, LandingThreatSeverity.High, false, true, LandingCardGlassTone.Gray);
                Assert.NotNull(whiteBmp);
                Assert.NotNull(grayBmp);

                int whiteLum = whiteBmp.Rgba[centerIdx] + whiteBmp.Rgba[centerIdx + 1] + whiteBmp.Rgba[centerIdx + 2];
                int grayLum = grayBmp.Rgba[centerIdx] + grayBmp.Rgba[centerIdx + 1] + grayBmp.Rgba[centerIdx + 2];
                Assert.True(whiteLum > 550, $"Expected {st} White tone bright interior ({whiteLum}).");
                Assert.True(grayLum < 260, $"Expected {st} Gray tone dark interior ({grayLum}).");

                // Compact badge 9-slice margin must never compress vertically on 24px badges.
                var compact = LandingGlassSurface.GenerateNineSlice(st, LandingThreatSeverity.Medium, false, true, LandingCardGlassTone.White, isCompact: true, pixelScale: 2);
                Assert.NotNull(compact);
                int logicalMargin = compact.Scale9Y / compact.PixelScale;
                Assert.True(logicalMargin * 2 <= 24 + compact.OutsetPx * 2,
                    $"Expected 2*margin ({logicalMargin * 2}) <= 24+2*outset ({24 + compact.OutsetPx * 2}) for {st}.");
            }

            // 2) GaussianBlur has ZERO micro-grain noise and NO glossy rim, unlike FrostedGlass.
            var frostedGray = LandingGlassSurface.GenerateNineSlice(LandingCardVisualStyle.FrostedGlass, LandingThreatSeverity.Low, false, false, LandingCardGlassTone.Gray);
            var gaussGray = LandingGlassSurface.GenerateNineSlice(LandingCardVisualStyle.GaussianBlur, LandingThreatSeverity.Low, false, false, LandingCardGlassTone.Gray);
            double frostedNoise = MeasureHorizontalLumaDelta(frostedGray, y: 64, x0: 44, x1: 84);
            double gaussNoise = MeasureHorizontalLumaDelta(gaussGray, y: 64, x0: 44, x1: 84);
            Assert.True(frostedNoise > 2.5, $"Expected FrostedGlass grain ({frostedNoise:F2}).");
            Assert.True(gaussNoise < 0.1, $"Expected GaussianBlur optically smooth ({gaussNoise:F2}).");
            int gaussRimIdx = (gaussGray.OutsetPx * 128 + 64) * 4;
            int gaussRimLum = gaussGray.Rgba[gaussRimIdx] + gaussGray.Rgba[gaussRimIdx + 1] + gaussGray.Rgba[gaussRimIdx + 2];
            int gaussMidLum = gaussGray.Rgba[centerIdx] + gaussGray.Rgba[centerIdx + 1] + gaussGray.Rgba[centerIdx + 2];
            Assert.True(gaussRimLum - gaussMidLum < 45, $"GaussianBlur must not render a bright glossy rim ({gaussRimLum} vs {gaussMidLum}).");

            // 3) LiquidGlassEnhanced renders a prismatic multi-hue rainbow border (cool blue top-left vs warm coral/gold mid-right).
            var prismExact = LandingGlassSurface.RenderExactCard(220, 140, LandingCardVisualStyle.LiquidGlassEnhanced, LandingThreatSeverity.Low, false, true, LandingCardGlassTone.Gray);
            Assert.NotNull(prismExact);
            int pW = prismExact.Width;
            int topLeftRim = ((prismExact.OutsetPx + 2) * pW + (prismExact.OutsetPx + 28)) * 4;
            int midRightRim = ((prismExact.OutsetPx + 22) * pW + (pW - prismExact.OutsetPx - 3)) * 4;
            int tlBlueMinusRed = prismExact.Rgba[topLeftRim + 2] - prismExact.Rgba[topLeftRim];
            int mrRedMinusBlue = prismExact.Rgba[midRightRim] - prismExact.Rgba[midRightRim + 2];
            Assert.True(tlBlueMinusRed > 15, $"Expected prismatic cool blue hue at top-left ({tlBlueMinusRed}).");
            Assert.True(mrRedMinusBlue > 20, $"Expected warm coral/gold prismatic spectrum on mid-right rim ({mrRedMinusBlue}).");

            // 4) LandingGlassLensMesh optical & non-folding geometry invariants (including band=28 > radius=18!).
            var liquidSpec = LandingGlassLensMesh.GetLensSpec(LandingCardVisualStyle.LiquidGlass, 220f, 140f);
            Assert.True(liquidSpec.HasRefraction && !liquidSpec.HasDispersion);
            var prismSpec = LandingGlassLensMesh.GetLensSpec(LandingCardVisualStyle.LiquidGlassEnhanced, 220f, 140f);
            Assert.True(prismSpec.HasRefraction && prismSpec.HasDispersion);
            Assert.False(LandingGlassLensMesh.GetLensSpec(LandingCardVisualStyle.FrostedGlass, 220f, 140f).HasRefraction);
            Assert.False(LandingGlassLensMesh.GetLensSpec(LandingCardVisualStyle.GaussianBlur, 220f, 140f).HasRefraction);

            var verts = new List<GlassLensVertex>();
            var tris = new List<int>();
            foreach (var pass in new[] { GlassLensChannelPass.Base, GlassLensChannelPass.ChromaRed, GlassLensChannelPass.ChromaBlue })
            {
                LandingGlassLensMesh.BuildLensMesh(
                    cardLeft: 300f, cardTop: 200f, cardW: 220f, cardH: 140f, cornerRadius: 18f,
                    LandingCardVisualStyle.LiquidGlassEnhanced, pass,
                    vpX: 0f, vpY: 0f, vpW: 1280f, vpH: 720f,
                    verts, tris);
                Assert.True(verts.Count > 40);
                Assert.True(tris.Count >= 60 && tris.Count % 3 == 0);
                for (int vi = 0; vi < verts.Count; vi++)
                {
                    var v = verts[vi];
                    Assert.False(float.IsNaN(v.X) || float.IsNaN(v.Y) || float.IsNaN(v.SampleX) || float.IsNaN(v.SampleY));
                    Assert.InRange(v.X, -0.01f, 220.01f);
                    Assert.InRange(v.Y, -0.01f, 140.01f);
                    Assert.InRange(v.SampleX, 0f, 1f);
                    Assert.InRange(v.SampleY, 0f, 1f);
                }
                // Verify ZERO folded/inverted triangles (in UI +Y-down space, clockwise winding has cross2D <= 0? Wait:
                // (v1-v0)x(v2-v0) in UI +Y-down: left=(-1,0), top=(0,-1) => (-1)*(-1) - 0 = +1 >= 0!).
                for (int ti = 0; ti + 2 < tris.Count; ti += 3)
                {
                    var a = verts[tris[ti]];
                    var b = verts[tris[ti + 1]];
                    var c = verts[tris[ti + 2]];
                    float cross = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
                    Assert.True(cross >= -1e-3f, $"Folded/inverted lens triangle detected at tri {ti / 3} (cross={cross:F4}).");
                }
            }

            // Verify ChromaRed and ChromaBlue displace differently along the outer rim (real dispersion).
            LandingGlassLensMesh.EvaluateRefractionOffset(0f, 1f, 0f, prismSpec, -1, out float rx, out _);
            LandingGlassLensMesh.EvaluateRefractionOffset(0f, 1f, 0f, prismSpec, 0, out float gx, out _);
            LandingGlassLensMesh.EvaluateRefractionOffset(0f, 1f, 0f, prismSpec, 1, out float bx, out _);
            Assert.True(rx < gx && gx < bx, $"Expected R({rx}) < G({gx}) < B({bx}) dispersion offsets.");

            // Astra R1-6: Card straddling a camera viewport edge keeps unclamped affine UVs across its flat interior
            // so triangle interpolation at stage X=105 (cardLeft=50, vpX=100, vpW=1000) maps to exact 0.005 (not 0.01875!).
            LandingGlassLensMesh.BuildLensMesh(
                cardLeft: 50f, cardTop: 100f, cardW: 200f, cardH: 140f, cornerRadius: 18f,
                LandingCardVisualStyle.LiquidGlassEnhanced, GlassLensChannelPass.Base,
                vpX: 100f, vpY: 0f, vpW: 1000f, vpH: 720f,
                verts, tris);
            bool sawNegativeSampleX = false;
            for (int vi = 0; vi < verts.Count; vi++)
            {
                var v = verts[vi];
                if (v.R == 255 && v.G == 255 && v.B == 255) // flat interior vertex
                {
                    float expectedSampleX = (50f + v.X - 100f) / 1000f;
                    Assert.True(Math.Abs(v.SampleX - expectedSampleX) < 1e-4f,
                        $"Expected unclamped affine interior SampleX={expectedSampleX:F5} at localX={v.X:F1}, got {v.SampleX:F5}.");
                    if (v.SampleX < 0f) sawNegativeSampleX = true;
                }
            }
            Assert.True(sawNegativeSampleX, "Expected negative unclamped SampleX on interior vertices left of vpX=100.");

            // 5) Light-surface dark-ink palette activates ONLY for non-Default + White tone.
            Assert.False(OverlayTokens.IsLightGlassSurface(LandingCardVisualStyle.Default, LandingCardGlassTone.White));
            Assert.True(OverlayTokens.IsLightGlassSurface(LandingCardVisualStyle.FrostedGlass, LandingCardGlassTone.White));
            Assert.True(OverlayTokens.IsLightGlassSurface(LandingCardVisualStyle.LiquidGlassEnhanced, LandingCardGlassTone.White));
            Assert.False(OverlayTokens.IsLightGlassSurface(LandingCardVisualStyle.LiquidGlassEnhanced, LandingCardGlassTone.Gray));

            var styledLight = LandingCardStyler.StyleCard("▲高危\n采集小熊 追 3 格：50.00%", LandingThreatSeverity.High, hasTitleRow: true, lightSurface: true);
            Assert.Equal("▲高危\n采集小熊 追 3 格：50.00%", LandingCardStyler.ToPlainText(styledLight));
            Assert.True(styledLight[1].Segments[0].Color.R < 0.30f && styledLight[1].Segments[0].Color.G < 0.30f, "Expected dark ink body text on white glass.");
        }

        private static double MeasureHorizontalLumaDelta(GlassSurfaceBitmap bmp, int y, int x0, int x1)
        {
            double sum = 0.0;
            int count = 0;
            for (int x = x0 + 1; x <= x1; x++)
            {
                int a = (y * bmp.Width + (x - 1)) * 4;
                int b = (y * bmp.Width + x) * 4;
                int lA = bmp.Rgba[a] + bmp.Rgba[a + 1] + bmp.Rgba[a + 2];
                int lB = bmp.Rgba[b] + bmp.Rgba[b + 1] + bmp.Rgba[b + 2];
                sum += Math.Abs(lB - lA);
                count++;
            }
            return count > 0 ? sum / count : 0.0;
        }

#if HAS_GAME_REFS
        internal static int CountNewObjInstructions(MethodInfo method)
        {
            var opcodes = new Dictionary<int, OpCode>();
            foreach (var f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (f.FieldType == typeof(OpCode))
                {
                    var oc = (OpCode)f.GetValue(null);
                    opcodes[(ushort)oc.Value] = oc;
                }
            }

            byte[] il = method.GetMethodBody().GetILAsByteArray();
            int i = 0;
            int newobjCount = 0;
            while (i < il.Length)
            {
                int opId = il[i] == 0xFE ? (0xFE00 + il[++i]) : il[i];
                i++;
                Assert.True(opcodes.TryGetValue(opId, out var op), $"Unknown IL opcode 0x{opId:X}");
                if (op == OpCodes.Newobj) newobjCount++;
                switch (op.OperandType)
                {
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar: i += 1; break;
                    case OperandType.InlineVar: i += 2; break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR: i += 8; break;
                    case OperandType.InlineSwitch:
                        int n = BitConverter.ToInt32(il, i);
                        i += 4 + n * 4;
                        break;
                    default: i += 4; break;
                }
            }
            return newobjCount;
        }

        [Fact]
        public void RuntimeWiring_ZeroAllocDecodedIL_FailureFallbacks_FullCleanup_AndDropdownSuppression()
        {
            const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

            var prepMi = typeof(DashedOverlayRenderer).GetMethod("PrepareLandingCard", AnyInstance);
            Assert.NotNull(prepMi);
            Assert.Equal(0, CountNewObjInstructions(prepMi));

            // Astra R1-9: Warm dense-legend cache hit path must also allocate ZERO closures/objects!
            var denseCacheMi = typeof(DashedOverlayRenderer).GetMethod("EnsureDenseLegendCache", AnyInstance);
            Assert.NotNull(denseCacheMi);
            Assert.Equal(0, CountNewObjInstructions(denseCacheMi));

            // Astra R1-11: All 5 glass styles have distinct compact trigger labels (液态 vs 增强!).
            var shortLabels = new HashSet<string>();
            foreach (var st in new[]
            {
                LandingCardVisualStyle.Default,
                LandingCardVisualStyle.FrostedGlass,
                LandingCardVisualStyle.GaussianBlur,
                LandingCardVisualStyle.LiquidGlass,
                LandingCardVisualStyle.LiquidGlassEnhanced
            })
            {
                string sl = MonsterPickerPopup.FormatShortCardStyleLabel(st);
                Assert.False(string.IsNullOrWhiteSpace(sl));
                Assert.True(shortLabels.Add(sl), $"Duplicate compact style trigger label '{sl}' for {st}.");
            }
            Assert.Equal("液态", MonsterPickerPopup.FormatShortCardStyleLabel(LandingCardVisualStyle.LiquidGlass));
            Assert.Equal("增强", MonsterPickerPopup.FormatShortCardStyleLabel(LandingCardVisualStyle.LiquidGlassEnhanced));

            Assert.NotNull(typeof(DashedOverlayRenderer).GetField("_glassBackdrop", AnyInstance));
            var pooledPillType = typeof(DashedOverlayRenderer).GetNestedType("PooledPill", AnyInstance);
            Assert.NotNull(pooledPillType);
            Assert.NotNull(pooledPillType.GetField("GlassBg"));
            Assert.NotNull(pooledPillType.GetField("BackdropClipHost"));
            Assert.NotNull(pooledPillType.GetField("BackdropHost"));
            Assert.NotNull(pooledPillType.GetField("BackdropChromaR"));
            Assert.NotNull(pooledPillType.GetField("BackdropChromaB"));
            Assert.NotNull(pooledPillType.GetField("LastCardVisualStyle"));
            Assert.NotNull(pooledPillType.GetField("LastCardGlassTone"));
            Assert.NotNull(pooledPillType.GetField("ActiveGlassLensMesh"));
            Assert.NotNull(pooledPillType.GetField("ActiveGlassChroma"));
            Assert.NotNull(pooledPillType.GetField("LastGlassBackdropVersion"));
            Assert.NotNull(pooledPillType.GetField("LastGlassPixelScale"));

            var lensFactory = new GlassLensMeshFactory();
            Assert.IsAssignableFrom<FairyGUI.IMeshFactory>(lensFactory);
            Assert.True(lensFactory.Configure(100f, 80f, 220f, 140f, 18f, LandingCardVisualStyle.LiquidGlass, GlassLensChannelPass.Base, 0f, 0f, 1280f, 720f));
            Assert.False(lensFactory.Configure(100.1f, 80.1f, 220f, 140f, 18f, LandingCardVisualStyle.LiquidGlass, GlassLensChannelPass.Base, 0f, 0f, 1280f, 720f));
            Assert.True(lensFactory.Configure(100f, 80f, 220f, 140f, 18f, LandingCardVisualStyle.LiquidGlassEnhanced, GlassLensChannelPass.ChromaRed, 0f, 0f, 1280f, 720f));

            // Aspect-preserving capture dimensions per glass style on standard, narrow, and extreme slit viewports.
            Assert.True(LandingGlassBackdrop.TryComputeCaptureDimensions(1920f, 1080f, out int w1080, out int h1080));
            Assert.Equal(480, w1080);
            Assert.Equal(270, h1080);
            Assert.True(LandingGlassBackdrop.TryComputeCaptureDimensions(1920f, 1080f, LandingCardVisualStyle.GaussianBlur, out int wGauss, out int hGauss));
            Assert.Equal(480, wGauss);
            Assert.Equal(270, hGauss);
            Assert.True(LandingGlassBackdrop.TryComputeCaptureDimensions(1920f, 1080f, LandingCardVisualStyle.LiquidGlass, out int wLiquid, out int hLiquid));
            Assert.Equal(640, wLiquid);
            Assert.Equal(360, hLiquid);
            Assert.True(LandingGlassBackdrop.TryComputeCaptureDimensions(1920f, 1080f, LandingCardVisualStyle.LiquidGlassEnhanced, out int wPrism, out int hPrism));
            Assert.Equal(960, wPrism);
            Assert.Equal(540, hPrism);
            Assert.True(LandingGlassBackdrop.TryComputeCaptureDimensions(320f, 128f, out int wNarrow, out int hNarrow));
            Assert.Equal(80, wNarrow);
            Assert.Equal(32, hNarrow);
            Assert.False(LandingGlassBackdrop.TryComputeCaptureDimensions(1200f, 64f, out _, out _));

            // Exercise real failure paths in headless .NET 8 (non-Default upload failure + permanent binding exception + suspend cooldown).
            using (var backdrop = new LandingGlassBackdrop())
            {
                Assert.False(backdrop.HasLiveBackdrop);
                Assert.Null(backdrop.GetOrCreateNineSlice(LandingCardVisualStyle.Default, LandingThreatSeverity.High, false, false));
                Assert.Null(backdrop.GetOrCreateNineSlice(LandingCardVisualStyle.FrostedGlass, LandingThreatSeverity.High, false, false, isCompact: false, pixelScale: 2));
                Assert.Null(backdrop.GetOrCreateNineSlice(LandingCardVisualStyle.LiquidGlass, LandingThreatSeverity.Medium, false, true, isCompact: true, pixelScale: 1));
                Assert.False(backdrop.HasProceduralTextures);

                var fakeCam = (Camera)RuntimeHelpers.GetUninitializedObject(typeof(Camera));
                Assert.False(backdrop.TryUpdateLiveBackdrop(fakeCam, LandingCardVisualStyle.LiquidGlass, 1920f, 1080f));
                Assert.False(backdrop.HasLiveBackdrop);

                // Verify permanent binding exception classification directly (including TargetInvocationException wrapping) and SuspendLiveBackdrop cooldown.
                var isPermMi = typeof(LandingGlassBackdrop).GetMethod("IsPermanentBindingException", BindingFlags.Static | BindingFlags.NonPublic);
                Assert.NotNull(isPermMi);
                Assert.True((bool)isPermMi.Invoke(null, new object[] { new System.Security.SecurityException("ecall") }));
                Assert.True((bool)isPermMi.Invoke(null, new object[] { new TargetInvocationException(new System.Security.SecurityException("wrapped")) }));
                Assert.True((bool)isPermMi.Invoke(null, new object[] { new MissingMethodException("missing") }));
                Assert.False((bool)isPermMi.Invoke(null, new object[] { new InvalidOperationException("transient") }));
                Assert.False((bool)isPermMi.Invoke(null, new object[] { new TargetInvocationException(new InvalidOperationException("wrapped-transient")) }));

                backdrop.SuspendLiveBackdrop(10f);
                float disabledUntil = (float)typeof(LandingGlassBackdrop).GetField("_disabledUntilTime", AnyInstance).GetValue(backdrop);
                Assert.True(disabledUntil >= 9f);
                backdrop.ReleaseAll();
            }

            // Seed procedural cache & verify ALL glass resources release on HideAll, switch to Default, undersized viewport, and Dispose!
            var renderer = new DashedOverlayRenderer();
            var backdropField = typeof(DashedOverlayRenderer).GetField("_glassBackdrop", AnyInstance);
            var backdropInst = (LandingGlassBackdrop)backdropField.GetValue(renderer);
            var cacheField = typeof(LandingGlassBackdrop).GetField("_proceduralCache", AnyInstance);
            var cacheDict = (IDictionary)cacheField.GetValue(backdropInst);
            var cachedType = typeof(LandingGlassBackdrop).GetNestedType("CachedGlassTexture", AnyInstance);
            var dummyEntry = Activator.CreateInstance(cachedType);

            // 1) Forced HideAll releases procedural cache to 0 AND clears map-zoom hysteresis caches.
            cacheDict[1] = dummyEntry;
            var cardSlotDict = (IDictionary)typeof(DashedOverlayRenderer).GetField("_landingCardLastSlot", AnyInstance).GetValue(renderer);
            var badgeSlotDict = (IDictionary)typeof(DashedOverlayRenderer).GetField("_landingBadgeLastSlot", AnyInstance).GetValue(renderer);
            var denseHystField = typeof(DashedOverlayRenderer).GetField("_denseModeHysteresisActive", AnyInstance);
            cardSlotDict[12] = new PlacementSlot(PlacementSlotKind.TightSide, -1, 0);
            var dummyKey = DashedOverlayRenderer.MakeLandingPlacementKey(null, 0);
            badgeSlotDict[dummyKey] = new PlacementSlot(PlacementSlotKind.TightSide, 1, 0);
            denseHystField.SetValue(renderer, true);
            Assert.Single(cacheDict);
            renderer.HideAll(force: true);
            Assert.Empty(cacheDict);
            Assert.Empty(cardSlotDict);
            Assert.Empty(badgeSlotDict);
            Assert.False((bool)denseHystField.GetValue(renderer));

            // Astra R2-1: Exact structural placement keys NEVER alias even on colliding labels ("P5849" vs "P40844") or ordinal 0 vs 16!
            var p1Sum = new LandingTileThreatSummary(12, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(), 0, false, false, false, false, false, "", "", false, "", 0, false, false, LandingCandidateKind.Terminal, isTeammateActor: false, actorDisplayLabel: "");
            var p2Sum = new LandingTileThreatSummary(12, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(), 0, false, false, false, false, false, "", "", false, "", 0, false, false, LandingCandidateKind.Terminal, isTeammateActor: true, actorDisplayLabel: "P2");
            var p5849 = new LandingTileThreatSummary(12, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(), 0, false, false, false, false, false, "", "", false, "", 0, false, false, LandingCandidateKind.Terminal, isTeammateActor: true, actorDisplayLabel: "P5849");
            var p40844 = new LandingTileThreatSummary(12, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(), 0, false, false, false, false, false, "", "", false, "", 0, false, false, LandingCandidateKind.Terminal, isTeammateActor: true, actorDisplayLabel: "P40844");
            var k1 = DashedOverlayRenderer.MakeLandingPlacementKey(p1Sum, 0);
            var k2 = DashedOverlayRenderer.MakeLandingPlacementKey(p2Sum, 0);
            var k5849 = DashedOverlayRenderer.MakeLandingPlacementKey(p5849, 0);
            var k40844 = DashedOverlayRenderer.MakeLandingPlacementKey(p40844, 0);
            var k2Ord16 = DashedOverlayRenderer.MakeLandingPlacementKey(p2Sum, 16);
            Assert.NotEqual(k1, k2);
            Assert.NotEqual(k5849, k40844);
            Assert.NotEqual(k2, k2Ord16);

            // Astra R2-7 & R2-5: PooledPill tracks applied glass surface/retry state and opaque-backdrop chroma gate.
            Assert.NotNull(pooledPillType.GetField("LastGlassSurfaceApplied"));
            Assert.NotNull(pooledPillType.GetField("LastGlassRetryTime"));
            Assert.NotNull(pooledPillType.GetField("ActiveGlassLensStyle"));
            Assert.NotNull(typeof(LandingGlassBackdrop).GetProperty("HasGuaranteedOpaqueBackdrop"));

            // Astra R2-2b: Obstruction hash collision ((404,289,107,31) vs (403,320,107,31)) MUST NOT falsely match cached dense fallback!
            var recordDenseMi = typeof(DashedOverlayRenderer).GetMethod("RecordCachedDenseFallback", AnyInstance);
            var matchDenseMi = typeof(DashedOverlayRenderer).GetMethod("MatchesCachedDenseFallback", AnyInstance);
            var hashMi = typeof(DashedOverlayRenderer).GetMethod("ComputePlacedRectsHash", AnyInstance);
            var visDummy = new List<(LandingTileThreatSummary, Point2, Color, int)> { (p1Sum, new Point2(200f, 200f), Color.white, 1) };
            renderer.SetReservedUiRect(new Rect(404f, 289f, 107f, 31f));
            int hA = (int)hashMi.Invoke(renderer, new object[] { 0 });
            recordDenseMi.Invoke(renderer, new object[] { visDummy, 13, 720, 400, 0, hA });
            Assert.True((bool)matchDenseMi.Invoke(renderer, new object[] { visDummy, 13, 720, 400, 0, hA }));
            renderer.SetReservedUiRect(new Rect(403f, 320f, 107f, 31f));
            int hB = (int)hashMi.Invoke(renderer, new object[] { 0 });
            Assert.Equal(hA, hB); // confirms the exact hash collision Astra discovered!
            Assert.False((bool)matchDenseMi.Invoke(renderer, new object[] { visDummy, 13, 720, 400, 0, hB }));
            renderer.SetReservedUiRect(null);

            // Astra R2-9: Dense legend cache rejects fallback-diverging summary (待确认? vs 已知60%+?) AND adopts equivalent replacement ref!
            var unresA = new LandingTileThreatSummary(12, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(), 0.0, false, false, false, true, false, "", "待确认", false, "待确认", 0.0, false, false);
            var unplB = new LandingTileThreatSummary(12, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(), 0.6, true, false, false, true, false, "", "待确认", false, "待确认", 0.6, true, false) { HasReachableUnplacedCombatant = true };
            var unresAClone = new LandingTileThreatSummary(12, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(), 0.0, false, false, false, true, false, "", "待确认", false, "待确认", 0.0, false, false);
            var matchLegendMi = typeof(DashedOverlayRenderer).GetMethod("MatchesDenseLegendCache", AnyInstance);
            typeof(DashedOverlayRenderer).GetField("_hasCachedDensePlan", AnyInstance).SetValue(renderer, true);
            typeof(DashedOverlayRenderer).GetField("_cachedDenseHideDirectDamage", AnyInstance).SetValue(renderer, false);
            typeof(DashedOverlayRenderer).GetField("_cachedDenseCardFont", AnyInstance).SetValue(renderer, 14);
            typeof(DashedOverlayRenderer).GetField("_cachedDenseViewW", AnyInstance).SetValue(renderer, 1280);
            typeof(DashedOverlayRenderer).GetField("_cachedDenseViewH", AnyInstance).SetValue(renderer, 720);
            typeof(DashedOverlayRenderer).GetField("_cachedDenseLegendMaxW", AnyInstance).SetValue(renderer, 400f);
            var denseSums = (List<LandingTileThreatSummary>)typeof(DashedOverlayRenderer).GetField("_cachedDenseSummaries", AnyInstance).GetValue(renderer);
            var denseTags = (List<int>)typeof(DashedOverlayRenderer).GetField("_cachedDenseSummaryTags", AnyInstance).GetValue(renderer);
            var denseTexts = (List<string>)typeof(DashedOverlayRenderer).GetField("_cachedDenseSummaryTexts", AnyInstance).GetValue(renderer);
            var denseLids = (List<int>)typeof(DashedOverlayRenderer).GetField("_cachedDenseSummaryLandIds", AnyInstance).GetValue(renderer);
            var denseSevs = (List<LandingThreatSeverity>)typeof(DashedOverlayRenderer).GetField("_cachedDenseSummarySeverities", AnyInstance).GetValue(renderer);
            denseSums.Clear(); denseTags.Clear(); denseTexts.Clear(); denseLids.Clear(); denseSevs.Clear();
            denseSums.Add(unresA); denseTags.Add(1); denseTexts.Add(unresA.FullCardText); denseLids.Add(12); denseSevs.Add(unresA.Severity);
            var visB = new List<(LandingTileThreatSummary, Point2, Color, int)> { (unplB, new Point2(200f, 200f), Color.white, 1) };
            Assert.False((bool)matchLegendMi.Invoke(renderer, new object[] { visB, 14, 1280, 720, 400f }));
            var visAClone = new List<(LandingTileThreatSummary, Point2, Color, int)> { (unresAClone, new Point2(200f, 200f), Color.white, 1) };
            Assert.True((bool)matchLegendMi.Invoke(renderer, new object[] { visAClone, 14, 1280, 720, 400f }));
            Assert.Same(unresAClone, denseSums[0]); // adopted replacement reference -> 0 bytes allocated on subsequent frames!

            // Astra R2-4b: Endpoint-only plan with ShowStepNumbers=true and TileSteps.Count==0 populates _cachedEndpointLabels!
            var ensurePlanMi = typeof(DashedOverlayRenderer).GetMethod("EnsurePlanLabelCache", AnyInstance);
            var epOnlyPlan = new PathPlan { MonsterId = 1, MonsterName = "Test", StartLandId = 10 };
            epOnlyPlan.Endpoints.Add(new PredictedEndpoint { LandId = 12, StepIndex = 3, Probability = 1.0 });
            ensurePlanMi.Invoke(renderer, new object[] { epOnlyPlan, false, new PredictorSettings { ShowStepNumbers = true } });
            var epLabels = (List<string>)typeof(DashedOverlayRenderer).GetField("_cachedEndpointLabels", AnyInstance).GetValue(renderer);
            Assert.Single(epLabels);

            // Astra R2-ABI: Existing StyleRowKind integer values preserved!
            Assert.Equal(3, (int)PopupPagination.StyleRowKind.LineWidth);
            Assert.Equal(10, (int)PopupPagination.StyleRowKind.LandingThreatToggle);
            Assert.Equal(25, (int)PopupPagination.StyleRowKind.SectionDisplay);
            Assert.Equal(26, (int)PopupPagination.StyleRowKind.LandingCardGlassToneRow);
            Assert.Equal(27, (int)PopupPagination.StyleRowKind.HideDirectDamageToggle);
            Assert.Equal(28, (int)PopupPagination.StyleRowKind.CompactLandingCardsToggle);

            // 2) Idle HideAll (force: false) also releases any lingering glass cache.
            cacheDict[2] = dummyEntry;
            Assert.Single(cacheDict);
            renderer.HideAll(force: false);
            Assert.Empty(cacheDict);

            // 3) Switching active visual style back to Default releases procedural cache to 0.
            cacheDict[3] = dummyEntry;
            Assert.Single(cacheDict);
            typeof(DashedOverlayRenderer).GetField("_activeLandingCardVisualStyle", AnyInstance).SetValue(renderer, LandingCardVisualStyle.Default);
            typeof(DashedOverlayRenderer).GetMethod("UpdateLiveBackdropForLandingCards", AnyInstance).Invoke(renderer, new object[] { null, 1920f, 1080f });
            Assert.Empty(cacheDict);

            // 4a) Undersized viewport with route-only (!hasLandingThreats) in LiquidGlass releases procedural cache to 0!
            cacheDict[40] = dummyEntry;
            Assert.Single(cacheDict);
            typeof(DashedOverlayRenderer).GetField("_activeLandingCardVisualStyle", AnyInstance).SetValue(renderer, LandingCardVisualStyle.LiquidGlass);
            Assert.False(renderer.SyncGlassLifecycleForViewportAndStyle(hasLandingThreats: false, viewW: 40f, viewH: 20f));
            Assert.Empty(cacheDict);

            // 4b) Undersized viewport early return in RenderLandingThreatHints releases procedural cache even in LiquidGlass!
            cacheDict[4] = dummyEntry;
            Assert.Single(cacheDict);
            Assert.False(renderer.HasAnyRetainedLiveBackdropCard());
            var tinyLayer = (FairyGUI.GComponent)RuntimeHelpers.GetUninitializedObject(typeof(FairyGUI.GComponent));
            typeof(FairyGUI.GObject).GetField("_width", AnyInstance).SetValue(tinyLayer, 40f);
            typeof(FairyGUI.GObject).GetField("_height", AnyInstance).SetValue(tinyLayer, 20f);
            var renderLandingMi = typeof(DashedOverlayRenderer).GetMethod("RenderLandingThreatHints", AnyInstance);
            Assert.NotNull(renderLandingMi);
            renderLandingMi.Invoke(renderer, new object[]
            {
                tinyLayer, null, Vector3.zero, Vector3.forward, null,
                Array.Empty<LandingTileThreatSummary>(), new PredictorSettings { LandingCardStyle = LandingCardVisualStyle.LiquidGlass },
                0.45f, 0.01f, 100f
            });
            Assert.Empty(cacheDict);

            // 5) Dispose releases procedural cache to 0.
            cacheDict[5] = dummyEntry;
            Assert.Single(cacheDict);
            renderer.Dispose();
            Assert.Empty(cacheDict);

            // 6) Dropdown open blocks board clicks; dismissal suppresses ONLY the dismissing touch/frame,
            //    and after touch release a fresh subsequent board click MUST succeed (ContainsStagePoint == false)!
            var popup = new MonsterPickerPopup();
            var openField = typeof(MonsterPickerPopup).GetField("_cardStyleDropdownOpen", AnyInstance);
            var touchIdField = typeof(MonsterPickerPopup).GetField("_dropdownDismissSuppressTouchId", AnyInstance);
            var frameField = typeof(MonsterPickerPopup).GetField("_dropdownDismissSuppressFrame", AnyInstance);
            var activeTouches = (HashSet<int>)typeof(MonsterPickerPopup).GetField("_activePopupTouchIds", AnyInstance).GetValue(popup);

            Assert.False(popup.ContainsStagePoint(new Vector2(10f, 10f)));
            openField.SetValue(popup, true);
            Assert.True(popup.ContainsStagePoint(new Vector2(10f, 10f)));

            // Simulate dismissal on touchId 7 (dropdown closed, touch still held before release).
            openField.SetValue(popup, false);
            touchIdField.SetValue(popup, 7);
            frameField.SetValue(popup, -1);
            activeTouches.Add(7);
            Assert.True(popup.ContainsStagePoint(new Vector2(10f, 10f)));

            // Simulate touch release via OnDropdownTouchReleased(7) -> subsequent fresh board click is NOT blocked!
            popup.OnDropdownTouchReleased(7);
            Assert.False(popup.ContainsStagePoint(new Vector2(10f, 10f)));
            Assert.Equal(int.MinValue, (int)touchIdField.GetValue(popup));
            Assert.Equal(-1, (int)frameField.GetValue(popup));
        }

        [Fact]
        public void Round3_RuntimeRendererAndBackdropRegressionGuards()
        {
            const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

            var renderer = new DashedOverlayRenderer();
            var backdrop = (LandingGlassBackdrop)typeof(DashedOverlayRenderer).GetField("_glassBackdrop", AnyInstance).GetValue(renderer);

            // 1) Astra R3 HIGH (R1-2): Visibility Schmitt trigger (48px enter / 64px exit) + un-culled choice set hysteresis
            var isVisMi = typeof(DashedOverlayRenderer).GetMethod("IsLandingAnchorVisible", AnyInstance);
            var lastVisIds = (HashSet<int>)typeof(DashedOverlayRenderer).GetField("_lastVisibleLandingIds", AnyInstance).GetValue(renderer);
            var denseFlag = typeof(DashedOverlayRenderer).GetField("_denseModeHysteresisActive", AnyInstance);
            var syncChoiceMi = typeof(DashedOverlayRenderer).GetMethod("SyncLandingInputChoiceSet", AnyInstance);
            Assert.NotNull(isVisMi);
            Assert.NotNull(syncChoiceMi);

            Assert.True((bool)isVisMi.Invoke(renderer, new object[] { 77, new Point2(-48f, 255f), 720f, 400f }));
            Assert.False((bool)isVisMi.Invoke(renderer, new object[] { 77, new Point2(-49f, 255f), 720f, 400f }));
            lastVisIds.Add(77);
            Assert.True((bool)isVisMi.Invoke(renderer, new object[] { 77, new Point2(-49f, 255f), 720f, 400f }));
            Assert.True((bool)isVisMi.Invoke(renderer, new object[] { 77, new Point2(-64f, 255f), 720f, 400f }));
            Assert.False((bool)isVisMi.Invoke(renderer, new object[] { 77, new Point2(-65f, 255f), 720f, 400f }));
            lastVisIds.Remove(77);
            Assert.False((bool)isVisMi.Invoke(renderer, new object[] { 77, new Point2(-49f, 255f), 720f, 400f }));

            var sA = new LandingTileThreatSummary(10, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(), 0.30, true, false, false, false, false, "", "t", false, "t", 0.30, true, false);
            var sB = new LandingTileThreatSummary(11, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(), 0.30, true, false, false, false, false, "", "t", false, "t", 0.30, true, false);
            Assert.True((bool)syncChoiceMi.Invoke(renderer, new object[] { new[] { sA } }));
            denseFlag.SetValue(renderer, true);
            lastVisIds.Add(10);
            // Same un-culled choice set MUST NOT clear dense hysteresis or visible-ID hysteresis!
            Assert.False((bool)syncChoiceMi.Invoke(renderer, new object[] { new[] { sA } }));
            Assert.True((bool)denseFlag.GetValue(renderer));
            Assert.Contains(10, lastVisIds);
            // Real choice set change clears both cleanly!
            Assert.True((bool)syncChoiceMi.Invoke(renderer, new object[] { new[] { sA, sB } }));
            Assert.False((bool)denseFlag.GetValue(renderer));
            Assert.Empty(lastVisIds);

            // 2) Astra R3 HIGH & MEDIUM (R1-5) + R4-3 + R6-1 + R8-1: EnsureRenderTarget tracks storedReqFormat + storedWidth/Height,
            //    reads back rt.format AFTER Create(), supports preserveExistingOnFailure, reports formatSubstituted separately,
            //    and NEVER invokes native Texture.get_width/get_height!
            var ensureRtMi = typeof(LandingGlassBackdrop).GetMethod("EnsureRenderTarget", AnyStatic);
            Assert.NotNull(ensureRtMi);
            var rtParams = ensureRtMi.GetParameters();
            Assert.Equal(12, rtParams.Length);
            Assert.True(rtParams[1].ParameterType.IsByRef && rtParams[1].ParameterType.GetElementType() == typeof(RenderTextureFormat));
            Assert.True(rtParams[2].ParameterType.IsByRef && rtParams[2].ParameterType.GetElementType() == typeof(int));
            Assert.True(rtParams[3].ParameterType.IsByRef && rtParams[3].ParameterType.GetElementType() == typeof(int));
            Assert.Equal(typeof(bool), rtParams[8].ParameterType);
            Assert.Equal(typeof(bool), rtParams[9].ParameterType);
            Assert.True(rtParams[11].IsOut && rtParams[11].ParameterType.GetElementType() == typeof(bool));

            // Decode IL of EnsureRenderTarget and verify RenderTexture.Create() occurs BEFORE a post-Create get_format call!
            var opcodes = new Dictionary<int, OpCode>();
            foreach (var f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (f.FieldType == typeof(OpCode))
                {
                    var oc = (OpCode)f.GetValue(null);
                    opcodes[(ushort)oc.Value] = oc;
                }
            }
            var il = ensureRtMi.GetMethodBody().GetILAsByteArray();
            var module = ensureRtMi.Module;
            int createOffset = -1;
            int postCreateGetFormatOffset = -1;
            int preCreateDestroyOffset = -1;
            int postCreateDestroyOffset = -1;
            bool ensureCallsTextureDimGetter = false;
            int ip = 0;
            while (ip < il.Length)
            {
                int opStart = ip;
                int opId = il[ip] == 0xFE ? (0xFE00 + il[++ip]) : il[ip];
                ip++;
                Assert.True(opcodes.TryGetValue(opId, out var op), $"Unknown IL opcode 0x{opId:X}");
                if (op.OperandType == OperandType.InlineMethod && ip + 4 <= il.Length)
                {
                    int token = BitConverter.ToInt32(il, ip);
                    try
                    {
                        var called = module.ResolveMethod(token);
                        if (called != null && called.DeclaringType != null &&
                            typeof(Texture).IsAssignableFrom(called.DeclaringType) &&
                            (called.Name == "get_width" || called.Name == "get_height"))
                        {
                            ensureCallsTextureDimGetter = true;
                        }
                        if (called != null && called.DeclaringType == typeof(RenderTexture))
                        {
                            if (called.Name == "Create") createOffset = opStart;
                            else if (called.Name == "get_format" && createOffset >= 0) postCreateGetFormatOffset = opStart;
                        }
                        else if (called != null && called.DeclaringType == typeof(LandingGlassBackdrop) && called.Name == "DestroyRenderTexture")
                        {
                            if (createOffset < 0) preCreateDestroyOffset = opStart;
                            else postCreateDestroyOffset = opStart;
                        }
                    }
                    catch { }
                }
                switch (op.OperandType)
                {
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar: ip += 1; break;
                    case OperandType.InlineVar: ip += 2; break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR: ip += 8; break;
                    case OperandType.InlineSwitch:
                        int n = BitConverter.ToInt32(il, ip);
                        ip += 4 + n * 4;
                        break;
                    default: ip += 4; break;
                }
            }
            Assert.False(ensureCallsTextureDimGetter, "EnsureRenderTarget must use managed storedWidth/storedHeight instead of calling native Texture.get_width/get_height.");
            Assert.True(createOffset >= 0, "EnsureRenderTarget must call RenderTexture.Create().");
            Assert.True(preCreateDestroyOffset >= 0 && preCreateDestroyOffset < createOffset, "EnsureRenderTarget must reclaim old RT before Create() when preserveExistingOnFailure is false.");
            Assert.True(postCreateGetFormatOffset > createOffset, "EnsureRenderTarget must read back created.format AFTER Create().");
            Assert.True(postCreateDestroyOffset > postCreateGetFormatOffset, "EnsureRenderTarget must destroy previous RT AFTER Create() + format verification when preserveExistingOnFailure is true.");

            // 3) Astra R3 MEDIUM (R1-7): Exact-key cache lookup + per-card retry backoff + 0 newobj in PrepareLandingCard!
            var prepMi = typeof(DashedOverlayRenderer).GetMethod("PrepareLandingCard", AnyInstance);
            Assert.NotNull(prepMi);
            Assert.Equal(0, CountNewObjInstructions(prepMi));

            var makeKeyMi = typeof(LandingGlassBackdrop).GetMethod("MakeKey", AnyStatic);
            var procCache = (IDictionary)typeof(LandingGlassBackdrop).GetField("_proceduralCache", AnyInstance).GetValue(backdrop);
            var entryType = typeof(LandingGlassBackdrop).GetNestedType("CachedGlassTexture", AnyInstance);
            var dummyEntry = Activator.CreateInstance(entryType);
            var dummyNTex = (FairyGUI.NTexture)RuntimeHelpers.GetUninitializedObject(typeof(FairyGUI.NTexture));
            typeof(FairyGUI.NTexture).GetField("_root", AnyInstance).SetValue(dummyNTex, dummyNTex);
            Assert.False(dummyNTex.disposed);
            entryType.GetField("NTex", AnyInstance).SetValue(dummyEntry, dummyNTex);

            int keyA = (int)makeKeyMi.Invoke(null, new object[] { LandingCardVisualStyle.LiquidGlass, LandingCardGlassTone.White, LandingThreatSeverity.Low, false, false, false, 1 });
            procCache[keyA] = dummyEntry;
            // Astra R4-2: Entry with null Unity Texture must be rejected identically by HasCachedNineSlice and GetOrCreateNineSlice!
            Assert.False(backdrop.HasCachedNineSlice(LandingCardVisualStyle.LiquidGlass, LandingCardGlassTone.White, LandingThreatSeverity.Low, false, false, false, 1));
            var dummyTex = (Texture2D)RuntimeHelpers.GetUninitializedObject(typeof(Texture2D));
            typeof(UnityEngine.Object).GetField("m_CachedPtr", AnyInstance).SetValue(dummyTex, new IntPtr(1));
            entryType.GetField("Texture", AnyInstance).SetValue(dummyEntry, dummyTex);
            Assert.True(backdrop.HasCachedNineSlice(LandingCardVisualStyle.LiquidGlass, LandingCardGlassTone.White, LandingThreatSeverity.Low, false, false, false, 1));
            Assert.False(backdrop.HasCachedNineSlice(LandingCardVisualStyle.LiquidGlass, LandingCardGlassTone.White, LandingThreatSeverity.High, false, false, false, 1));
            Assert.False(backdrop.HasCachedNineSlice(LandingCardVisualStyle.FrostedGlass, LandingCardGlassTone.White, LandingThreatSeverity.Low, false, false, false, 1));

            // Test PrepareLandingCard retry gating: unrelated cached key MUST NOT defeat 1.0s backoff!
            var pillLayer = (FairyGUI.GComponent)RuntimeHelpers.GetUninitializedObject(typeof(FairyGUI.GComponent));
            typeof(DashedOverlayRenderer).GetField("_pillLayer", AnyInstance).SetValue(renderer, pillLayer);
            var pillType = typeof(DashedOverlayRenderer).GetNestedType("PooledPill", BindingFlags.NonPublic);
            var pill = RuntimeHelpers.GetUninitializedObject(pillType);
            var dummyRoot = (FairyGUI.GComponent)RuntimeHelpers.GetUninitializedObject(typeof(FairyGUI.GComponent));
            var dummyBg = (FairyGUI.GGraph)RuntimeHelpers.GetUninitializedObject(typeof(FairyGUI.GGraph));
            var dummyText = (FairyGUI.GTextField)RuntimeHelpers.GetUninitializedObject(typeof(FairyGUI.GTextField));
            var parentProp = typeof(FairyGUI.GObject).GetProperty("parent", AnyInstance);
            parentProp.SetValue(dummyRoot, pillLayer);
            parentProp.SetValue(dummyBg, dummyRoot);
            parentProp.SetValue(dummyText, dummyRoot);
            pillType.GetField("Root").SetValue(pill, dummyRoot);
            pillType.GetField("Bg").SetValue(pill, dummyBg);
            pillType.GetField("Text").SetValue(pill, dummyText);
            var pillsList = (IList)typeof(DashedOverlayRenderer).GetField("_pillPool", AnyInstance).GetValue(renderer);
            pillsList.Add(pill);
            var cardStyleType = typeof(DashedOverlayRenderer).GetNestedType("LandingCardStyle", BindingFlags.NonPublic);
            object riskCardStyle = Enum.Parse(cardStyleType, "RiskCard");
            var accent = new Color(1f, 0.3f, 0.3f, 1f);
            pillType.GetField("HasContent").SetValue(pill, true);
            pillType.GetField("LastMultilineCard").SetValue(pill, true);
            pillType.GetField("LastCompact").SetValue(pill, false);
            pillType.GetField("LastFontSize").SetValue(pill, 13);
            pillType.GetField("LastStyle").SetValue(pill, Convert.ToInt32(riskCardStyle));
            pillType.GetField("LastSeverity").SetValue(pill, LandingThreatSeverity.High);
            pillType.GetField("LastHasTitleRow").SetValue(pill, false);
            pillType.GetField("LastCardVisualStyle").SetValue(pill, (int)LandingCardVisualStyle.LiquidGlass);
            pillType.GetField("LastCardGlassTone").SetValue(pill, (int)LandingCardGlassTone.White);
            pillType.GetField("LastGlassSurfaceApplied").SetValue(pill, false);
            pillType.GetField("LastGlassFailedWithCachedKey").SetValue(pill, false);
            pillType.GetField("LastGlassRetryTime").SetValue(pill, 10.0f);
            pillType.GetField("LastGlassLiveBackdrop").SetValue(pill, false);
            pillType.GetField("LastGlassBackdropVersion").SetValue(pill, 0);
            pillType.GetField("LastGlassPixelScale").SetValue(pill, 1);
            pillType.GetField("LastMaxWidth").SetValue(pill, 260f);
            pillType.GetField("LastMaxHeight").SetValue(pill, 180f);
            pillType.GetField("Width").SetValue(pill, 180f);
            pillType.GetField("Height").SetValue(pill, 80f);
            pillType.GetField("LastText").SetValue(pill, "card");
            pillType.GetField("LastColor").SetValue(pill, accent);

            typeof(DashedOverlayRenderer).GetField("_activeLandingCardVisualStyle", AnyInstance).SetValue(renderer, LandingCardVisualStyle.LiquidGlass);
            typeof(DashedOverlayRenderer).GetField("_activeLandingCardGlassTone", AnyInstance).SetValue(renderer, LandingCardGlassTone.White);
            typeof(DashedOverlayRenderer).GetField("_activeGlassLiveBackdrop", AnyInstance).SetValue(renderer, false);
            typeof(DashedOverlayRenderer).GetField("_activeGlassBackdropVersion", AnyInstance).SetValue(renderer, 0);
            typeof(DashedOverlayRenderer).GetField("_activeGlassPixelScale", AnyInstance).SetValue(renderer, 1);
            typeof(DashedOverlayRenderer).GetField("_activeRenderTime", AnyInstance).SetValue(renderer, 10.50f);
            typeof(DashedOverlayRenderer).GetField("_usedPills", AnyInstance).SetValue(renderer, 0);

            var prepArgs = new object[] { "card", 13, accent, false, 260f, 180f, false, riskCardStyle, LandingThreatSeverity.High, false };
            prepMi.Invoke(renderer, prepArgs);
            Assert.Equal(10.0f, (float)pillType.GetField("LastGlassRetryTime").GetValue(pill));

            // Even if the exact key IS cached, once LastGlassFailedWithCachedKey == true, backoff MUST hold at 10.50s!
            int keyHigh = (int)makeKeyMi.Invoke(null, new object[] { LandingCardVisualStyle.LiquidGlass, LandingCardGlassTone.White, LandingThreatSeverity.High, false, false, false, 1 });
            procCache[keyHigh] = dummyEntry;
            pillType.GetField("LastGlassFailedWithCachedKey").SetValue(pill, true);
            typeof(DashedOverlayRenderer).GetField("_usedPills", AnyInstance).SetValue(renderer, 0);
            prepMi.Invoke(renderer, prepArgs);
            Assert.Equal(10.0f, (float)pillType.GetField("LastGlassRetryTime").GetValue(pill));

            // Conversely, when the EXACT key transitions from uncached -> cached (!LastGlassFailedWithCachedKey),
            // PrepareLandingCard MUST immediately enter RebuildLandingCardContent even before 1.0s elapses!
            pillType.GetField("LastGlassFailedWithCachedKey").SetValue(pill, false);
            typeof(DashedOverlayRenderer).GetField("_usedPills", AnyInstance).SetValue(renderer, 0);
            bool enteredRebuildOnExactCache = false;
            try
            {
                prepMi.Invoke(renderer, prepArgs);
                enteredRebuildOnExactCache = (float)pillType.GetField("LastGlassRetryTime").GetValue(pill) == 10.50f;
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null && tie.InnerException.StackTrace != null && tie.InnerException.StackTrace.Contains("RebuildLandingCardContent"))
            {
                enteredRebuildOnExactCache = true;
            }
            Assert.True(enteredRebuildOnExactCache, "Expected immediate retry when exact glass key transitions from uncached to cached.");

            // And after 1.0s elapses (11.01s), even with LastGlassFailedWithCachedKey == true, backoff expires and rebuild triggers!
            pillType.GetField("LastGlassFailedWithCachedKey").SetValue(pill, true);
            typeof(DashedOverlayRenderer).GetField("_activeRenderTime", AnyInstance).SetValue(renderer, 11.01f);
            typeof(DashedOverlayRenderer).GetField("_usedPills", AnyInstance).SetValue(renderer, 0);
            bool enteredRebuildAfterBackoff = false;
            try
            {
                prepMi.Invoke(renderer, prepArgs);
                enteredRebuildAfterBackoff = (float)pillType.GetField("LastGlassRetryTime").GetValue(pill) == 11.01f;
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null && tie.InnerException.StackTrace != null && tie.InnerException.StackTrace.Contains("RebuildLandingCardContent"))
            {
                enteredRebuildAfterBackoff = true;
            }
            Assert.True(enteredRebuildAfterBackoff, "Expected retry after 1.0s per-card backoff expires.");

            // 4) Astra R3 MEDIUM (R1-9): Dense summary equivalence rejects rounding-boundary probs AND differing entries!
            var eqMi = typeof(DashedOverlayRenderer).GetMethod("AreDenseSummaryOutputsEquivalent", AnyStatic);
            Assert.NotNull(eqMi);
            var pLo = new LandingTileThreatSummary(1, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(), 0.3049999999998, true, false, false, true, false, "", "same", false, "same", 0.3049999999998, true, false, isTeammateActor: true, actorDisplayLabel: "P2") { HasReachableUnplacedCombatant = true };
            var pHi = new LandingTileThreatSummary(1, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(), 0.3050000000002, true, false, false, true, false, "", "same", false, "same", 0.3050000000002, true, false, isTeammateActor: true, actorDisplayLabel: "P2") { HasReachableUnplacedCombatant = true };
            Assert.False((bool)eqMi.Invoke(null, new object[] { pLo, pHi }));

            var e1 = new LandingMonsterThreatEntry(1, "守卫A", 1, 3, 1.0, 0.5, 0.5, Math.Log(0.5), true, false, false, MonsterDiceMode.StandardUniform1To10, 0, null);
            var e2 = new LandingMonsterThreatEntry(1, "巡逻蝙蝠", 1, 3, 1.0, 0.5, 0.5, Math.Log(0.5), true, false, false, MonsterDiceMode.StandardUniform1To10, 0, null);
            var m1 = new LandingTileThreatSummary(1, new[] { e1 }, Array.Empty<LandingConditionalThreatEntry>(), 0.5, true, false, false, false, false, "", "same", false, "same", 0.5, true, false);
            var m2 = new LandingTileThreatSummary(1, new[] { e2 }, Array.Empty<LandingConditionalThreatEntry>(), 0.5, true, false, false, false, false, "", "same", false, "same", 0.5, true, false);
            var m1Copy = new LandingTileThreatSummary(1, new[] { new LandingMonsterThreatEntry(1, "守卫A", 1, 3, 1.0, 0.5, 0.5, Math.Log(0.5), true, false, false, MonsterDiceMode.StandardUniform1To10, 0, null) }, Array.Empty<LandingConditionalThreatEntry>(), 0.5, true, false, false, false, false, "", "same", false, "same", 0.5, true, false);
            Assert.False((bool)eqMi.Invoke(null, new object[] { m1, m2 }));
            Assert.True((bool)eqMi.Invoke(null, new object[] { m1, m1Copy }));

            // 5) Astra R3 MEDIUM (R1-4): Precomputed landing marker reservation pushes Step 0 header cleanly off marker (300,200)!
            var markerList = (List<LayoutRect>)typeof(DashedOverlayRenderer).GetField("_markerReservedRectsScratch", AnyInstance).GetValue(renderer);
            markerList.Clear();
            var markerRect = new LayoutRect(300f - 8f, 200f - 8f, 16f, 16f);
            markerList.Add(markerRect);
            var findPillMi = typeof(DashedOverlayRenderer).GetMethod("FindNonOverlappingPillCenter", AnyInstance);
            Assert.NotNull(findPillMi);
            var findArgs = new object[] { new Point2(300f, 200f), 110f, 24f, 4f, 720f, 400f, false };
            var chosenHeader = (Point2)findPillMi.Invoke(renderer, findArgs);
            Assert.False((bool)findArgs[6]);
            var headerRect = new LayoutRect((float)Math.Round(chosenHeader.X - 55f), (float)Math.Round(chosenHeader.Y - 12f), 110f, 24f);
            Assert.False(headerRect.Intersects(markerRect), "Step 0 monster header must not obscure a precomputed landing marker.");

            // 6) Astra R4-1: Real choice-set change & ClearLandingZoomPlacementState invalidate stale cached dense fallback!
            var recordDenseMi = typeof(DashedOverlayRenderer).GetMethod("RecordCachedDenseFallback", AnyInstance);
            var matchDenseMi = typeof(DashedOverlayRenderer).GetMethod("MatchesCachedDenseFallback", AnyInstance);
            var clearZoomMi = typeof(DashedOverlayRenderer).GetMethod("ClearLandingZoomPlacementState", AnyInstance);
            Assert.NotNull(recordDenseMi);
            Assert.NotNull(matchDenseMi);
            Assert.NotNull(clearZoomMi);
            var visSame = new List<(LandingTileThreatSummary Summary, Point2 TilePt, Color Accent, int Tag)>
            {
                (sA, new Point2(546f, 80f), accent, 1),
                (sB, new Point2(546f, 80f), accent, 2)
            };
            syncChoiceMi.Invoke(renderer, new object[] { new[] { sA, sB } });
            recordDenseMi.Invoke(renderer, new object[] { visSame, 13, 720, 400, 0, 0 });
            Assert.True((bool)matchDenseMi.Invoke(renderer, new object[] { visSame, 13, 720, 400, 0, 0 }));
            // Adding a 3rd off-screen choice changes the full input choice set -> cached dense fallback MUST invalidate!
            var sC = new LandingTileThreatSummary(12, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(), 0.30, true, false, false, false, false, "", "t", false, "t", 0.30, true, false);
            Assert.True((bool)syncChoiceMi.Invoke(renderer, new object[] { new[] { sA, sB, sC } }));
            Assert.False((bool)matchDenseMi.Invoke(renderer, new object[] { visSame, 13, 720, 400, 0, 0 }));
            // Clearing placement state also invalidates cached dense fallback!
            recordDenseMi.Invoke(renderer, new object[] { visSame, 13, 720, 400, 0, 0 });
            Assert.True((bool)matchDenseMi.Invoke(renderer, new object[] { visSame, 13, 720, 400, 0, 0 }));
            clearZoomMi.Invoke(renderer, Array.Empty<object>());
            Assert.False((bool)matchDenseMi.Invoke(renderer, new object[] { visSame, 13, 720, 400, 0, 0 }));

            // 7) Astra R4-2: Per-key upload cooldown inside GetOrCreateNineSlice holds across badge text/font changes!
            var cooldownDict = (Dictionary<int, float>)typeof(LandingGlassBackdrop).GetField("_nineSliceUploadCooldownUntil", AnyInstance).GetValue(backdrop);
            cooldownDict.Clear();
            int keyMedium = (int)makeKeyMi.Invoke(null, new object[] { LandingCardVisualStyle.FrostedGlass, LandingCardGlassTone.Gray, LandingThreatSeverity.Medium, false, false, true, 1 });
            Assert.Null(backdrop.GetOrCreateNineSlice(LandingCardVisualStyle.FrostedGlass, LandingCardGlassTone.Gray, LandingThreatSeverity.Medium, false, false, true, 1, 10.0f));
            Assert.True(cooldownDict.TryGetValue(keyMedium, out float retryAt0));
            Assert.Equal(11.0f, retryAt0, 3);
            // Calling repeatedly at 10.1s..10.4s (e.g. primary/fallback text alternation) MUST NOT re-attempt upload or push retryAt!
            Assert.Null(backdrop.GetOrCreateNineSlice(LandingCardVisualStyle.FrostedGlass, LandingCardGlassTone.Gray, LandingThreatSeverity.Medium, false, false, true, 1, 10.1f));
            Assert.Null(backdrop.GetOrCreateNineSlice(LandingCardVisualStyle.FrostedGlass, LandingCardGlassTone.Gray, LandingThreatSeverity.Medium, false, false, true, 1, 10.4f));
            Assert.Equal(11.0f, cooldownDict[keyMedium], 3);
            // After 1.0s expires (11.01s), upload IS re-attempted and sets the new cooldown window (12.01s)!
            Assert.Null(backdrop.GetOrCreateNineSlice(LandingCardVisualStyle.FrostedGlass, LandingCardGlassTone.Gray, LandingThreatSeverity.Medium, false, false, true, 1, 11.01f));
            Assert.Equal(12.01f, cooldownDict[keyMedium], 3);

            // 8) Astra R4-3 & R5-1/2/3: Transient opaque-float query/alloc failures leave capability eligible for retry,
            //    viewport stage resize dimensions are tracked, and ReleaseLiveBackdrop resets transient retry state!
            var opaqueRetryField = typeof(LandingGlassBackdrop).GetField("_opaqueFloatRetryAfterTime", AnyInstance);
            var opaqueSupportField = typeof(LandingGlassBackdrop).GetField("_supportsOpaqueFloatRtState", AnyInstance);
            var opaqueFailStageW = typeof(LandingGlassBackdrop).GetField("_lastOpaqueFloatFailStageW", AnyInstance);
            var opaqueFailStageH = typeof(LandingGlassBackdrop).GetField("_lastOpaqueFloatFailStageH", AnyInstance);
            var supportsFloatMi = typeof(LandingGlassBackdrop).GetMethod("SupportsOpaqueFloatRenderTarget", AnyInstance);
            Assert.NotNull(opaqueRetryField);
            Assert.NotNull(opaqueSupportField);
            Assert.NotNull(opaqueFailStageW);
            Assert.NotNull(opaqueFailStageH);
            Assert.NotNull(supportsFloatMi);

            // Permanent binding exception (ECall SecurityException in headless test) caches -1 and does not flag transient;
            // verify compiled IL checks IsPermanentBindingException so recoverable exceptions leave state == 0 and flag transient!
            opaqueSupportField.SetValue(backdrop, 0);
            var queryArgs = new object[] { false };
            bool queryOk = (bool)supportsFloatMi.Invoke(backdrop, queryArgs);
            Assert.False(queryOk);
            Assert.False((bool)queryArgs[0]);
            Assert.Equal(-1, (int)opaqueSupportField.GetValue(backdrop));

            var supIl = supportsFloatMi.GetMethodBody().GetILAsByteArray();
            var supMod = supportsFloatMi.Module;
            bool callsPermCheck = false;
            int sip = 0;
            while (sip < supIl.Length)
            {
                int opId = supIl[sip] == 0xFE ? (0xFE00 + supIl[++sip]) : supIl[sip];
                sip++;
                var sop = opcodes[opId];
                if (sop.OperandType == OperandType.InlineMethod && sip + 4 <= supIl.Length)
                {
                    int tok = BitConverter.ToInt32(supIl, sip);
                    try
                    {
                        var m = supMod.ResolveMethod(tok);
                        if (m != null && m.Name == "IsPermanentBindingException") callsPermCheck = true;
                    }
                    catch { }
                }
                switch (sop.OperandType)
                {
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar: sip += 1; break;
                    case OperandType.InlineVar: sip += 2; break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR: sip += 8; break;
                    case OperandType.InlineSwitch:
                        int n = BitConverter.ToInt32(supIl, sip);
                        sip += 4 + n * 4;
                        break;
                    default: sip += 4; break;
                }
            }
            Assert.True(callsPermCheck, "SupportsOpaqueFloatRenderTarget must guard permanent -1 caching with IsPermanentBindingException.");

            opaqueSupportField.SetValue(backdrop, 1);
            opaqueRetryField.SetValue(backdrop, 99f);
            opaqueFailStageW.SetValue(backdrop, 1920);
            opaqueFailStageH.SetValue(backdrop, 1080);
            var opaqueFailVpW = typeof(LandingGlassBackdrop).GetField("_lastOpaqueFloatFailVpW", AnyInstance);
            var opaqueFailPhys = typeof(LandingGlassBackdrop).GetField("_lastOpaqueFloatFailPhysRect", AnyInstance);
            var finalRtWField = typeof(LandingGlassBackdrop).GetField("_finalRtW", AnyInstance);
            var finalRtHField = typeof(LandingGlassBackdrop).GetField("_finalRtH", AnyInstance);
            Assert.NotNull(opaqueFailVpW);
            Assert.NotNull(opaqueFailPhys);
            Assert.NotNull(finalRtWField);
            Assert.NotNull(finalRtHField);
            opaqueFailVpW.SetValue(backdrop, 3840f);
            opaqueFailPhys.SetValue(backdrop, new Rect(0f, 0f, 3840f, 2160f));
            finalRtWField.SetValue(backdrop, 960);
            finalRtHField.SetValue(backdrop, 540);
            backdrop.ReleaseLiveBackdrop();
            Assert.True((float)opaqueRetryField.GetValue(backdrop) < 0f);
            Assert.Equal(0, (int)opaqueFailStageW.GetValue(backdrop));
            Assert.Equal(0, (int)opaqueFailStageH.GetValue(backdrop));
            Assert.True(float.IsNaN((float)opaqueFailVpW.GetValue(backdrop)));
            Assert.True(float.IsNaN(((Rect)opaqueFailPhys.GetValue(backdrop)).width));
            Assert.Equal(0, (int)finalRtWField.GetValue(backdrop));
            Assert.Equal(0, (int)finalRtHField.GetValue(backdrop));
            Assert.Equal(1, (int)opaqueSupportField.GetValue(backdrop));

            // Astra R7 #2: ReadPhysicalViewportRect uses physical camera/screen/UI-scale pixel bounds so 3840->3839 at 3x UI scale crosses >= 0.5px!
            var readPhysMi = typeof(LandingGlassBackdrop).GetMethod("ReadPhysicalViewportRect", AnyStatic);
            Assert.NotNull(readPhysMi);
            var sfField = typeof(FairyGUI.UIContentScaler).GetField("scaleFactor", AnyStatic);
            float prevSf = sfField != null ? (float)sfField.GetValue(null) : 1f;
            try
            {
                if (sfField != null) sfField.SetValue(null, 3f);
                var rFull = (Rect)readPhysMi.Invoke(null, new object[] { null, new Rect(0f, 0f, 1f, 1f), 1280f, 720f });
                var rMinus1 = (Rect)readPhysMi.Invoke(null, new object[] { null, new Rect(0f, 0f, 3839f / 3840f, 1f), 1280f, 720f });
                Assert.True(Math.Abs(rFull.width - rMinus1.width) >= 0.9f,
                    $"Expected >=0.9px physical delta for 3840->3839 at 3x scale, got {rFull.width:F3} -> {rMinus1.width:F3}");
            }
            finally
            {
                if (sfField != null) sfField.SetValue(null, prevSf);
            }

            // Astra R7/R8 #1/#3/#4: Verify TryUpdateLiveBackdropCore IL computes capture dims and checks failed-attempt
            // physical+target-size delta BEFORE _lastCaptureTime throttle, pre-reclaims obsolete RTs BEFORE EnsureRenderTarget,
            // and never calls native Texture.get_width/get_height!
            var updateCoreMi = typeof(LandingGlassBackdrop).GetMethod("TryUpdateLiveBackdropCore", AnyInstance);
            Assert.NotNull(updateCoreMi);
            var ucIl = updateCoreMi.GetMethodBody().GetILAsByteArray();
            var ucMod = updateCoreMi.Module;
            int capDimsOffset = -1;
            int physFailFieldOffset = -1;
            int lastCapTimeFieldOffset = -1;
            int supportFloatCallOffset = -1;
            int supportFloatCallCount = 0;
            int reclaimFinalCheckOffset = -1;
            int firstDestroyRtOffset = -1;
            int firstEnsureRtOffset = -1;
            bool callsTextureDimGetterDirectly = false;
            int uip = 0;
            while (uip < ucIl.Length)
            {
                int opStart = uip;
                int opId = ucIl[uip] == 0xFE ? (0xFE00 + ucIl[++uip]) : ucIl[uip];
                uip++;
                var uop = opcodes[opId];
                if (uop.OperandType == OperandType.InlineField && uip + 4 <= ucIl.Length)
                {
                    int ftok = BitConverter.ToInt32(ucIl, uip);
                    try
                    {
                        var fld = ucMod.ResolveField(ftok);
                        if (fld != null)
                        {
                            if (fld.Name == "_lastOpaqueFloatFailPhysRect" && physFailFieldOffset < 0) physFailFieldOffset = opStart;
                            if (fld.Name == "_lastCaptureTime" && lastCapTimeFieldOffset < 0) lastCapTimeFieldOffset = opStart;
                        }
                    }
                    catch { }
                }
                else if (uop.OperandType == OperandType.InlineMethod && uip + 4 <= ucIl.Length)
                {
                    int mtok = BitConverter.ToInt32(ucIl, uip);
                    try
                    {
                        var m = ucMod.ResolveMethod(mtok);
                        if (m != null)
                        {
                            if (m.DeclaringType != null && typeof(Texture).IsAssignableFrom(m.DeclaringType) &&
                                (m.Name == "get_width" || m.Name == "get_height"))
                                callsTextureDimGetterDirectly = true;
                            if (m.Name == "TryComputeCaptureDimensions" && capDimsOffset < 0)
                                capDimsOffset = opStart;
                            if (m.DeclaringType == typeof(LandingGlassBackdrop) && m.Name == "SupportsOpaqueFloatRenderTarget")
                            {
                                if (supportFloatCallOffset < 0) supportFloatCallOffset = opStart;
                                supportFloatCallCount++;
                            }
                            if (m.DeclaringType == typeof(LandingGlassBackdrop) && m.Name == "ShouldReclaimFinalBeforeAlloc" && reclaimFinalCheckOffset < 0)
                                reclaimFinalCheckOffset = opStart;
                            if (m.DeclaringType == typeof(LandingGlassBackdrop) && m.Name == "DestroyRenderTexture" && firstDestroyRtOffset < 0)
                                firstDestroyRtOffset = opStart;
                            if (m.DeclaringType == typeof(LandingGlassBackdrop) && m.Name == "EnsureRenderTarget" && firstEnsureRtOffset < 0)
                                firstEnsureRtOffset = opStart;
                        }
                    }
                    catch { }
                }
                switch (uop.OperandType)
                {
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar: uip += 1; break;
                    case OperandType.InlineVar: uip += 2; break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR: uip += 8; break;
                    case OperandType.InlineSwitch:
                        int n = BitConverter.ToInt32(ucIl, uip);
                        uip += 4 + n * 4;
                        break;
                    default: uip += 4; break;
                }
            }
            Assert.False(callsTextureDimGetterDirectly, "TryUpdateLiveBackdropCore must use managed RT dimension fields rather than calling native Texture.get_width/get_height.");
            Assert.True(capDimsOffset >= 0 && lastCapTimeFieldOffset > capDimsOffset, "TryComputeCaptureDimensions must run BEFORE _lastCaptureTime idle throttle so rounded target-size changes retry immediately.");
            Assert.True(physFailFieldOffset >= 0 && lastCapTimeFieldOffset > physFailFieldOffset, "Failed-attempt physical viewport delta must be evaluated BEFORE _lastCaptureTime idle throttle.");
            Assert.Equal(1, supportFloatCallCount);
            Assert.True(supportFloatCallOffset >= 0 && reclaimFinalCheckOffset > supportFloatCallOffset, "Float support must be queried ONCE BEFORE deciding whether to reclaim a compatible final RT.");
            Assert.True(firstDestroyRtOffset >= 0 && firstEnsureRtOffset > firstDestroyRtOffset, "Phase 1 must reclaim incompatible obsolete RTs BEFORE allocating replacements or blur pyramid.");

            // Astra R9: Same-size Liquid -> Enhanced entry preserves working Default final & NTexture when float is
            // unsupported or capability query threw transiently (willAttemptOpaqueFloat == false), reclaims when float
            // will actually run (willAttemptOpaqueFloat == true), and preserves Enhanced Default during retries within Enhanced!
            Assert.False(LandingGlassBackdrop.ShouldReclaimFinalBeforeAlloc(
                isCrispPrism: true, willAttemptOpaqueFloat: false, LandingCardVisualStyle.LiquidGlass,
                640, 360, RenderTextureFormat.Default, 640, 360));
            Assert.True(LandingGlassBackdrop.ShouldReclaimFinalBeforeAlloc(
                isCrispPrism: true, willAttemptOpaqueFloat: true, LandingCardVisualStyle.LiquidGlass,
                640, 360, RenderTextureFormat.Default, 640, 360));
            Assert.False(LandingGlassBackdrop.ShouldReclaimFinalBeforeAlloc(
                isCrispPrism: true, willAttemptOpaqueFloat: true, LandingCardVisualStyle.LiquidGlassEnhanced,
                640, 360, RenderTextureFormat.Default, 640, 360));
            Assert.True(LandingGlassBackdrop.ShouldReclaimFinalBeforeAlloc(
                isCrispPrism: false, willAttemptOpaqueFloat: false, LandingCardVisualStyle.LiquidGlassEnhanced,
                640, 360, RenderTextureFormat.RGB111110Float, 640, 360));
            Assert.True(LandingGlassBackdrop.ShouldReclaimFinalBeforeAlloc(
                isCrispPrism: false, willAttemptOpaqueFloat: false, LandingCardVisualStyle.LiquidGlassEnhanced,
                480, 270, RenderTextureFormat.Default, 240, 135));

            // 9) Astra R4-4: Dense legend equivalence compares expected attack-count min/max bounds!
            var expLo = new LandingTileThreatSummary(1, new[] { e1 }, Array.Empty<LandingConditionalThreatEntry>(), 0.5, true, false, false, false, false, "", "same", false, "same", 0.5, true, false)
            {
                ExpectedAttackCountMinOverride = 0.50,
                ExpectedAttackCountMaxOverride = 1.00
            };
            var expHi = new LandingTileThreatSummary(1, new[] { e1 }, Array.Empty<LandingConditionalThreatEntry>(), 0.5, true, false, false, false, false, "", "same", false, "same", 0.5, true, false)
            {
                ExpectedAttackCountMinOverride = 0.90,
                ExpectedAttackCountMaxOverride = 1.00
            };
            var expHiMax = new LandingTileThreatSummary(1, new[] { e1 }, Array.Empty<LandingConditionalThreatEntry>(), 0.5, true, false, false, false, false, "", "same", false, "same", 0.5, true, false)
            {
                ExpectedAttackCountMinOverride = 0.50,
                ExpectedAttackCountMaxOverride = 1.20
            };
            Assert.False((bool)eqMi.Invoke(null, new object[] { expLo, expHi }));
            Assert.False((bool)eqMi.Invoke(null, new object[] { expLo, expHiMax }));
        }

        [Fact]
        public void AstraR13_GlassLifecycle_Contracts_BindingValidity_Retry_Aspect_Disposal_And_CameraActive()
        {
            const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            static bool MethodCalls(MethodInfo mi, string targetName, string declaringTypeContains = null)
            {
                var il = mi.GetMethodBody().GetILAsByteArray();
                for (int i = 0; i < il.Length; i++)
                {
                    if ((il[i] == 0x28 || il[i] == 0x6F) && i + 4 < il.Length)
                    {
                        int tok = BitConverter.ToInt32(il, i + 1);
                        try
                        {
                            var m = mi.Module.ResolveMember(tok);
                            if (m != null && m.Name == targetName &&
                                (declaringTypeContains == null || (m.DeclaringType?.Name?.Contains(declaringTypeContains) ?? false)))
                                return true;
                        }
                        catch { }
                        i += 4;
                    }
                }
                return false;
            }

            // R13-M1: PrepareLandingCard checks IsPillGlassBindingValid so destroyed Texture2D / disposed NTexture triggers re-upload.
            var rendererType = typeof(MonsterPathPredictor.Runtime.DashedOverlayRenderer);
            var prepCard = rendererType.GetMethod("PrepareLandingCard", AnyInstance);
            Assert.NotNull(prepCard);
            Assert.True(MethodCalls(prepCard, "IsPillGlassBindingValid"));

            // R13-M1 direct check on IsPillGlassBindingValid with null/disposed NTexture.
            var validFn = rendererType.GetMethod("IsPillGlassBindingValid", BindingFlags.Static | BindingFlags.NonPublic);
            var pillType = rendererType.GetNestedType("PooledPill", BindingFlags.NonPublic);
            var pill = Activator.CreateInstance(pillType);
            Assert.False((bool)validFn.Invoke(null, new object[] { pill }));

            // R13-M2: PrepareLandingCard reads ActiveGlassBackdrop so a per-card mask failure retries after cooldown.
            bool readsActiveBackdrop = false;
            var prepIl = prepCard.GetMethodBody().GetILAsByteArray();
            for (int i = 0; i < prepIl.Length; i++)
            {
                if (prepIl[i] == 0x7B && i + 4 < prepIl.Length) // ldfld
                {
                    int tok = BitConverter.ToInt32(prepIl, i + 1);
                    try
                    {
                        var f = prepCard.Module.ResolveField(tok);
                        if (f != null && f.Name == "ActiveGlassBackdrop") readsActiveBackdrop = true;
                    }
                    catch { }
                    i += 4;
                }
            }
            Assert.True(readsActiveBackdrop);

            // R13-M3: TryUpdateLiveBackdropCore reads source Camera.aspect instead of overwriting fixed-aspect cameras with vpW/vpH.
            var backdropType = typeof(LandingGlassBackdrop);
            var updateCore = backdropType.GetMethod("TryUpdateLiveBackdropCore", AnyInstance);
            Assert.NotNull(updateCore);
            Assert.True(MethodCalls(updateCore, "get_aspect", "Camera"));
            Assert.True(MethodCalls(updateCore, "set_aspect", "Camera"));

            // R13-M4: GetOrCreateNineSlice removes and disposes stale/disposed cached nine-slice wrappers before replacing.
            var getOrCreate = backdropType.GetMethod("GetOrCreateNineSlice",
                new[] { typeof(LandingCardVisualStyle), typeof(LandingCardGlassTone), typeof(LandingThreatSeverity), typeof(bool), typeof(bool), typeof(bool), typeof(int), typeof(float) });
            Assert.NotNull(getOrCreate);
            Assert.True(MethodCalls(getOrCreate, "DisposeCachedNineSlice"));

            var backdrop = new LandingGlassBackdrop();
            var cacheField = backdropType.GetField("_proceduralCache", AnyInstance);
            var cacheDict = (System.Collections.IDictionary)cacheField.GetValue(backdrop);
            var makeKey = backdropType.GetMethod("MakeKey", BindingFlags.Static | BindingFlags.NonPublic);
            int key = (int)makeKey.Invoke(null, new object[] { LandingCardVisualStyle.LiquidGlassEnhanced, LandingCardGlassTone.Gray, LandingThreatSeverity.Medium, false, false, true, 2 });
            var staleEntry = new LandingGlassBackdrop.CachedGlassTexture();
            var fakeNtex = (FairyGUI.NTexture)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(FairyGUI.NTexture));
            typeof(FairyGUI.NTexture).GetField("disposed", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.SetValue(fakeNtex, true);
            staleEntry.NTex = fakeNtex;
            cacheDict.Add(key, staleEntry);
            // Requesting the same key must prune & clear the stale entry even when headless Texture2D upload fails.
            var result = backdrop.GetOrCreateNineSlice(LandingCardVisualStyle.LiquidGlassEnhanced, LandingCardGlassTone.Gray, LandingThreatSeverity.Medium, false, false, true, 2, 10f);
            Assert.Null(result);
            Assert.Empty(cacheDict);
            Assert.Null(staleEntry.NTex);
            Assert.Null(staleEntry.Texture);

            // R13-L1: Both TryUpdateLiveBackdrop and MonsterPathController.TryGetCamera reject disabled/inactive cameras.
            var tryUpdate = backdropType.GetMethod("TryUpdateLiveBackdrop", BindingFlags.Instance | BindingFlags.Public);
            var tryGetCam = typeof(MonsterPathPredictor.Runtime.MonsterPathController).GetMethod("TryGetCamera", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.True(MethodCalls(tryUpdate, "IsCameraActiveAndEnabled"));
            Assert.True(MethodCalls(tryGetCam, "IsCameraActiveAndEnabled"));
            Assert.False(LandingGlassBackdrop.IsCameraActiveAndEnabled(null));
        }
#endif

        [Fact]
        public void AstraR13_AllGlassStyles_MaintainPositiveNineSliceCenter_AcrossHeights20To120()
        {
            var styles = new[]
            {
                LandingCardVisualStyle.FrostedGlass,
                LandingCardVisualStyle.GaussianBlur,
                LandingCardVisualStyle.LiquidGlass,
                LandingCardVisualStyle.LiquidGlassEnhanced
            };
            foreach (var st in styles)
            {
                foreach (bool isQuiet in new[] { false, true })
                {
                    foreach (int scale in new[] { 1, 2 })
                    {
                        var compactBmp = LandingGlassSurface.GenerateNineSlice(st, LandingThreatSeverity.Medium, isQuiet, hasLiveBackdrop: false, LandingCardGlassTone.Gray, isCompact: true, pixelScale: scale);
                        var normalBmp = LandingGlassSurface.GenerateNineSlice(st, LandingThreatSeverity.Medium, isQuiet, hasLiveBackdrop: false, LandingCardGlassTone.Gray, isCompact: false, pixelScale: scale);
                        for (int h = 20; h <= 120; h++)
                        {
                            bool isCompact = LandingGlassSurface.IsCompactCard(h);
                            var bmp = isCompact ? compactBmp : normalBmp;
                            int logicalMargin = bmp.Scale9Y / bmp.PixelScale;
                            int imageH = h + bmp.OutsetPx * 2;
                            int centerH = imageH - logicalMargin * 2;
                            Assert.True(centerH >= 2, $"Nine-slice center collapsed ({centerH}px) for {st} quiet={isQuiet} scale={scale} h={h} compact={isCompact}");
                        }
                    }
                }
            }
            // Specifically confirm 35 -> 36 px transition remains compact without collapsing center (R13-L2).
            Assert.True(LandingGlassSurface.IsCompactCard(35f));
            Assert.True(LandingGlassSurface.IsCompactCard(36f));
            Assert.True(LandingGlassSurface.IsCompactCard(44f));
            Assert.False(LandingGlassSurface.IsCompactCard(46f));
        }
    }
}
