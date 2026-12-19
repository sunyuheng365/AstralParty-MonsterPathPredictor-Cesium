#if HAS_GAME_REFS
using System;
using System.Collections.Generic;
using System.IO;
using CesiumLoader.SDK.Configuration;
using MonsterPathPredictor.Config;
using MonsterPathPredictor.Core;
using MonsterPathPredictor.Runtime;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    [Collection("PlatformProfileState")]
    public sealed class MobileOverlayAndTouchTests
    {
        private static class FakeAndroidApi
        {
            public static readonly List<string> Calls = new List<string>();
            public static readonly Dictionary<string, (Func<bool> Get, Action<bool> Set)> Toggles = new Dictionary<string, (Func<bool>, Action<bool>)>();
            public static readonly Dictionary<string, Action> Buttons = new Dictionary<string, Action>();
            public static readonly Dictionary<string, (Func<bool> Get, Action Run, string Detail)> Shortcuts = new Dictionary<string, (Func<bool>, Action, string)>();
            public static readonly Dictionary<string, (Action Run, string Detail)> ShortcutButtons = new Dictionary<string, (Action, string)>();

            public static void Reset()
            {
                Calls.Clear();
                Toggles.Clear();
                Buttons.Clear();
                Shortcuts.Clear();
                ShortcutButtons.Clear();
            }

            public static void RegisterMod(string modId, string displayName)
                => Calls.Add("mod:" + modId + ":" + displayName);

            public static void RegisterToggle(string modId, string id, string label, Func<bool> get, Action<bool> set)
            {
                Calls.Add("toggle:" + id);
                Toggles[id] = (get, set);
            }

            public static void RegisterButton(string modId, string id, string label, Action run)
            {
                Calls.Add("button:" + id);
                Buttons[id] = run;
            }

            public static void RegisterShortcut(string modId, string id, string label, Func<bool> get, Action run, string detail)
            {
                Calls.Add("shortcut:" + id);
                Shortcuts[id] = (get, run, detail);
            }

            public static void RegisterShortcutButton(string modId, string id, string label, Action run, string detail)
            {
                Calls.Add("shortcutBtn:" + id);
                ShortcutButtons[id] = (run, detail);
            }
        }

        [Fact]
        public void MobileOverlayBridge_MissingApiType_ReturnsFalseSafely()
        {
            try
            {
                MobileOverlayBridge.TestApiTypeResolver = () => null;
                MobileOverlayBridge.TestOverlayPresenceResolver = () => true;
                var bridge = new MobileOverlayBridge();
                bool ok = bridge.TryRegister(() => true, _ => { }, () => false, _ => { }, () => { }, () => true, _ => { }, () => { });
                Assert.False(ok);
                Assert.False(bridge.IsRegistered);
                Assert.False(bridge.IsOverlayUiAvailable);
            }
            finally
            {
                MobileOverlayBridge.TestApiTypeResolver = null;
                MobileOverlayBridge.TestOverlayPresenceResolver = null;
            }
        }

        [Fact]
        public void MobileOverlayBridge_RegistersEnabledFirstAndWiresAllCallbacks()
        {
            FakeAndroidApi.Reset();
            bool enabled = true;
            bool popupOpen = false;
            bool landingHints = true;
            int clearCount = 0;

            try
            {
                MobileOverlayBridge.TestApiTypeResolver = () => typeof(FakeAndroidApi);
                MobileOverlayBridge.TestOverlayPresenceResolver = () => true;

                var bridge = new MobileOverlayBridge();
                bool ok = bridge.TryRegister(
                    getEnabled: () => enabled,
                    setEnabled: v => enabled = v,
                    getPopupOpen: () => popupOpen,
                    setPopupOpen: v => popupOpen = v,
                    togglePopup: () => popupOpen = !popupOpen,
                    getLandingHints: () => landingHints,
                    setLandingHints: v => landingHints = v,
                    clearPreview: () => clearCount++);

                Assert.True(ok);
                Assert.True(bridge.IsRegistered);
                Assert.True(bridge.IsOverlayUiAvailable);

                // First toggle MUST be "enabled" so CesiumOverlayMod.FindMainToggle binds it as the master switch.
                Assert.Equal("mod:MonsterPathPredictor:怪物寻路预测", FakeAndroidApi.Calls[0]);
                Assert.Equal("toggle:enabled", FakeAndroidApi.Calls[1]);
                Assert.Contains("toggle:picker", FakeAndroidApi.Calls);
                Assert.Contains("toggle:landingHints", FakeAndroidApi.Calls);
                Assert.Contains("button:clear", FakeAndroidApi.Calls);
                Assert.Contains("shortcut:picker", FakeAndroidApi.Calls);
                Assert.Contains("shortcutBtn:clear", FakeAndroidApi.Calls);

                FakeAndroidApi.Toggles["enabled"].Set(false);
                Assert.False(FakeAndroidApi.Toggles["enabled"].Get());
                FakeAndroidApi.Shortcuts["picker"].Run();
                Assert.True(popupOpen);
                FakeAndroidApi.Toggles["picker"].Set(false);
                Assert.False(popupOpen);
                FakeAndroidApi.Toggles["landingHints"].Set(false);
                Assert.False(landingHints);
                FakeAndroidApi.Buttons["clear"]();
                FakeAndroidApi.ShortcutButtons["clear"].Run();
                Assert.Equal(2, clearCount);

                MobileOverlayBridge.TestOverlayPresenceResolver = () => false;
                Assert.False(bridge.IsOverlayUiAvailable);
            }
            finally
            {
                MobileOverlayBridge.TestApiTypeResolver = null;
                MobileOverlayBridge.TestOverlayPresenceResolver = null;
            }
        }

        [Fact]
        public void MonsterPicker_TouchToleranceHelpers_ScaleForTouchWithoutAffectingDesktop()
        {
            Assert.Equal(8f, MonsterPicker.ComputeEffectiveDragThresholdPx(isTouch: false));
            Assert.Equal(18f, MonsterPicker.ComputeEffectiveDragThresholdPx(isTouch: true));
            Assert.Equal(44f, MonsterPicker.ComputeEffectiveBoardTilePickRadiusPx(isTouch: false));
            Assert.Equal(56f, MonsterPicker.ComputeEffectiveBoardTilePickRadiusPx(isTouch: true));
            Assert.Equal(28f, MonsterPicker.ComputeEffectiveMonsterClickRadius(28f, isTouch: false));
            Assert.Equal(36f, MonsterPicker.ComputeEffectiveMonsterClickRadius(28f, isTouch: true));
            Assert.Equal(48f, MonsterPicker.ComputeEffectiveMonsterClickRadius(48f, isTouch: true));
        }

        [Fact]
        public void MonsterPickerPopup_SuppressTouchEntryForExternalOverlay_HidesFloatingButton()
        {
            var popup = new MonsterPickerPopup { SuppressTouchEntryForExternalOverlay = true };
            popup.SyncTouchEntryButton(true);
            Assert.False(popup.TryGetVisibleTouchEntryRect(out _));
        }

        [Fact]
        public void MobileConfig_SetEnabledAndPersist_RoundTripsAndPreservesExternalEditsWithoutSidecars()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "mpp-enabled-cfg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                PlatformProfile.TestOverrideIsDesktopWindows = false;
                PlatformProfile.TestOverrideIsMobile = true;
                PlatformProfile.TestOverrideIsAndroid = true;

                var cfg = ModConfig.ForModId("MobileEnabledTest_" + Guid.NewGuid().ToString("N"), tempDir);
                var settings = PredictorConfig.Load(cfg, isInitial: true, out bool initOk);
                Assert.True(initOk);
                Assert.True(settings.Enabled);

                string diskJson = File.ReadAllText(cfg.Path);
                File.WriteAllText(cfg.Path, diskJson.Replace("\"previewSteps\": 12", "\"previewSteps\": 21"));

                var patch = new StylePendingPatch();
                bool ok = PredictorConfig.SetEnabledAndPersist(cfg, false, patch, out var merged);
                Assert.True(ok);
                Assert.NotNull(merged);
                Assert.False(merged.Enabled);
                Assert.Equal(21, merged.PreviewSteps);
                Assert.Single(Directory.GetFiles(tempDir));
                Assert.Equal("config.json", Path.GetFileName(Directory.GetFiles(tempDir)[0]));

                var cfgReload = ModConfig.ForModId("MobileEnabledReload_" + Guid.NewGuid().ToString("N"), tempDir);
                var reloaded = PredictorConfig.Load(cfgReload, isInitial: false, out bool reloadOk);
                Assert.True(reloadOk);
                Assert.False(reloaded.Enabled);
                Assert.Equal(21, reloaded.PreviewSteps);
            }
            finally
            {
                PlatformProfile.ResetTestOverrides();
                ModConfig.ClearCache();
                PredictorConfig.ResetCoordinatorForTests();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void MobileConfig_DefaultGlassToneIsGray_WhileRespectingExplicitWhite()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "mpp-gray-default-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                PlatformProfile.TestOverrideIsDesktopWindows = false;
                PlatformProfile.TestOverrideIsMobile = true;
                PlatformProfile.TestOverrideIsAndroid = true;

                var cfg = ModConfig.ForModId("MobileGrayDefault_" + Guid.NewGuid().ToString("N"), tempDir);
                var settings = PredictorConfig.Load(cfg, isInitial: true, out bool initOk);
                Assert.True(initOk);
                Assert.Equal(LandingCardGlassTone.Gray, settings.LandingCardGlassTone);
                Assert.Contains("\"landingCardGlassTone\": \"gray\"", File.ReadAllText(cfg.Path));

                Assert.Equal(LandingCardGlassTone.Gray, PredictorSettings.ParseLandingCardGlassTone("", LandingCardGlassTone.Gray));
                Assert.Equal(LandingCardGlassTone.White, PredictorSettings.ParseLandingCardGlassTone("white", LandingCardGlassTone.Gray));
                settings.LandingCardGlassTone = LandingCardGlassTone.White;
                settings.ResetStyleToDefaults(LandingCardGlassTone.Gray);
                Assert.Equal(LandingCardGlassTone.Gray, settings.LandingCardGlassTone);

                // Explicit white written on disk must be preserved instead of overridden.
                File.WriteAllText(cfg.Path, File.ReadAllText(cfg.Path).Replace("\"landingCardGlassTone\": \"gray\"", "\"landingCardGlassTone\": \"white\""));
                var cfgExplicit = ModConfig.ForModId("MobileExplicitWhite_" + Guid.NewGuid().ToString("N"), tempDir);
                var explicitSettings = PredictorConfig.Load(cfgExplicit, isInitial: true, out bool explicitOk);
                Assert.True(explicitOk);
                Assert.Equal(LandingCardGlassTone.White, explicitSettings.LandingCardGlassTone);
            }
            finally
            {
                PlatformProfile.ResetTestOverrides();
                ModConfig.ClearCache();
                PredictorConfig.ResetCoordinatorForTests();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }
}
#endif
