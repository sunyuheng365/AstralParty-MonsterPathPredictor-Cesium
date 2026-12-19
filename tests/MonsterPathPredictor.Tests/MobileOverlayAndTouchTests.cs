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

        private static class PartialModOnlyAndroidApi
        {
            public static readonly List<string> Calls = new List<string>();
            public static void Reset() => Calls.Clear();
            public static void RegisterMod(string modId, string displayName) => Calls.Add("mod:" + modId);
        }

        private static class DetachableAndroidApi
        {
            public static readonly List<string> Calls = new List<string>();
            public static Func<bool> CapturedGetEnabled;
            public static Action<bool> CapturedSetEnabled;
            public static Action CapturedClear;

            public static void Reset()
            {
                Calls.Clear();
                CapturedGetEnabled = null;
                CapturedSetEnabled = null;
                CapturedClear = null;
            }

            public static void RegisterMod(string modId, string displayName) => Calls.Add("mod:" + modId);
            public static void UnregisterMod(string modId) => Calls.Add("unreg:" + modId);

            public static void RegisterToggle(string modId, string id, string label, Func<bool> get, Action<bool> set)
            {
                Calls.Add("toggle:" + id);
                if (id == "enabled")
                {
                    CapturedGetEnabled = get;
                    CapturedSetEnabled = set;
                }
            }

            public static void RegisterButton(string modId, string id, string label, Action run)
            {
                Calls.Add("button:" + id);
                if (id == "clear") CapturedClear = run;
            }
        }

        [Fact]
        public void MobileOverlayBridge_PartialModOnlyApi_DoesNotSuppressLegacyTouchEntry_AndLateRetrySucceeds()
        {
            // Astra #16: RegisterMod alone without a picker toggle/shortcut MUST NOT suppress legacy touch entry!
            PartialModOnlyAndroidApi.Reset();
            try
            {
                MobileOverlayBridge.TestApiTypeResolver = () => typeof(PartialModOnlyAndroidApi);
                MobileOverlayBridge.TestOverlayPresenceResolver = () => true;

                var partialBridge = new MobileOverlayBridge();
                bool ok = partialBridge.TryRegister(() => true, _ => { }, () => false, _ => { }, () => { }, () => true, _ => { }, () => { });
                Assert.True(ok);
                Assert.True(partialBridge.IsRegistered);
                Assert.False(partialBridge.HasRegisteredPickerControl);
                Assert.False(partialBridge.IsOverlayUiAvailable);

                // Astra #17: Late-loading API retries cleanly on throttled schedule and succeeds once available.
                FakeAndroidApi.Reset();
                bool apiAvailable = false;
                MobileOverlayBridge.TestApiTypeResolver = () => apiAvailable ? typeof(FakeAndroidApi) : null;
                var retryBridge = new MobileOverlayBridge();
                Assert.False(retryBridge.TryRegisterWithThrottle(1.0, () => true, _ => { }, () => false, _ => { }, () => { }, () => true, _ => { }, () => { }, retryIntervalSec: 2.0));
                apiAvailable = true;
                // Before throttle window elapses: skipped.
                Assert.False(retryBridge.TryRegisterWithThrottle(2.5, () => true, _ => { }, () => false, _ => { }, () => { }, () => true, _ => { }, () => { }, retryIntervalSec: 2.0));
                Assert.False(retryBridge.IsRegistered);
                // Once throttle window elapses: registers cleanly!
                Assert.True(retryBridge.TryRegisterWithThrottle(3.1, () => true, _ => { }, () => false, _ => { }, () => { }, () => true, _ => { }, () => { }, retryIntervalSec: 2.0));
                Assert.True(retryBridge.IsRegistered);
                Assert.True(retryBridge.HasRegisteredPickerControl);
                Assert.True(retryBridge.IsOverlayUiAvailable);
            }
            finally
            {
                MobileOverlayBridge.TestApiTypeResolver = null;
                MobileOverlayBridge.TestOverlayPresenceResolver = null;
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static WeakReference RegisterBridgeWithOwnedTarget(MobileOverlayBridge bridge)
        {
            var owner = new object();
            bool enabled = true;
            bridge.TryRegister(
                getEnabled: () => owner != null && enabled,
                setEnabled: v => { if (owner != null) enabled = v; },
                getPopupOpen: () => false,
                setPopupOpen: _ => { },
                togglePopup: () => { },
                getLandingHints: () => true,
                setLandingHints: _ => { },
                clearPreview: () => { GC.KeepAlive(owner); });
            return new WeakReference(owner);
        }

        [Fact]
        public void MobileOverlayBridge_Detach_UnregistersClearsGettersAndReleasesCapturedOwner()
        {
            // Astra #18: Detach invokes UnregisterMod, makes retained getters return false, and breaks strong refs.
            DetachableAndroidApi.Reset();
            try
            {
                MobileOverlayBridge.TestApiTypeResolver = () => typeof(DetachableAndroidApi);
                MobileOverlayBridge.TestOverlayPresenceResolver = () => true;

                var bridge = new MobileOverlayBridge();
                WeakReference ownerRef = RegisterBridgeWithOwnedTarget(bridge);
                Assert.True(DetachableAndroidApi.CapturedGetEnabled());

                bridge.Detach();
                Assert.Contains("unreg:MonsterPathPredictor", DetachableAndroidApi.Calls);
                Assert.False(bridge.IsRegistered);
                Assert.False(bridge.IsOverlayUiAvailable);
                Assert.False(DetachableAndroidApi.CapturedGetEnabled());
                DetachableAndroidApi.CapturedSetEnabled(true);
                DetachableAndroidApi.CapturedClear();

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Assert.False(ownerRef.IsAlive);
            }
            finally
            {
                MobileOverlayBridge.TestApiTypeResolver = null;
                MobileOverlayBridge.TestOverlayPresenceResolver = null;
            }
        }

        private static class FailingPickerWithUnregisterApi
        {
            public static readonly List<string> Calls = new List<string>();
            public static bool ThrowOnPicker = true;
            public static void Reset() { Calls.Clear(); ThrowOnPicker = true; }
            public static void RegisterMod(string modId, string displayName) => Calls.Add("mod:" + modId);
            public static void UnregisterMod(string modId) => Calls.Add("unreg:" + modId);
            public static void RegisterToggle(string modId, string id, string label, Func<bool> get, Action<bool> set)
            {
                Calls.Add("toggle:" + id);
                if (id == "picker" && ThrowOnPicker) throw new InvalidOperationException("picker failed after side effect");
            }
        }

        private static class FailingPickerNoUnregisterApi
        {
            public static readonly List<string> Calls = new List<string>();
            public static bool ThrowOnPicker = true;
            public static void Reset() { Calls.Clear(); ThrowOnPicker = true; }
            public static void RegisterMod(string modId, string displayName) => Calls.Add("mod:" + modId);
            public static void RegisterToggle(string modId, string id, string label, Func<bool> get, Action<bool> set)
            {
                Calls.Add("toggle:" + id);
                if (id == "picker" && ThrowOnPicker) throw new InvalidOperationException("picker failed after side effect");
            }
        }

        [Fact]
        public void MobileOverlayBridge_PartialFailureUnwinds_RetriesIdempotently_AndUpgradesSameBridge()
        {
            // R2 #19 (with UnregisterMod): partial failure on picker unwinds via UnregisterMod and allows clean retry!
            FailingPickerWithUnregisterApi.Reset();
            try
            {
                MobileOverlayBridge.TestApiTypeResolver = () => typeof(FailingPickerWithUnregisterApi);
                MobileOverlayBridge.TestOverlayPresenceResolver = () => true;

                var bUnreg = new MobileOverlayBridge();
                Assert.False(bUnreg.TryRegister(() => true, _ => { }, () => false, _ => { }, () => { }, () => true, _ => { }, () => { }));
                Assert.Contains("unreg:MonsterPathPredictor", FailingPickerWithUnregisterApi.Calls);
                Assert.False(bUnreg.IsRegistered);
                Assert.False(bUnreg.HasRegisteredPickerControl);

                FailingPickerWithUnregisterApi.ThrowOnPicker = false;
                Assert.True(bUnreg.TryRegister(() => true, _ => { }, () => false, _ => { }, () => { }, () => true, _ => { }, () => { }));
                Assert.True(bUnreg.HasRegisteredPickerControl);

                // R2 #19 + R3 M6 (without UnregisterMod): partial failure after external side effect latches
                // indeterminate state so retry NEVER duplicates RegisterMod/enabled/picker AND keeps fallback visible!
                FailingPickerNoUnregisterApi.Reset();
                MobileOverlayBridge.TestApiTypeResolver = () => typeof(FailingPickerNoUnregisterApi);
                var bNoUnreg = new MobileOverlayBridge();
                Assert.False(bNoUnreg.TryRegister(() => true, _ => { }, () => false, _ => { }, () => { }, () => true, _ => { }, () => { }));
                Assert.Equal(new[] { "mod:MonsterPathPredictor", "toggle:enabled", "toggle:picker" }, FailingPickerNoUnregisterApi.Calls);
                FailingPickerNoUnregisterApi.ThrowOnPicker = false;
                Assert.False(bNoUnreg.TryRegister(() => true, _ => { }, () => false, _ => { }, () => { }, () => true, _ => { }, () => { }));
                Assert.Single(FailingPickerNoUnregisterApi.Calls.FindAll(c => c == "mod:MonsterPathPredictor"));
                Assert.Single(FailingPickerNoUnregisterApi.Calls.FindAll(c => c == "toggle:enabled"));
                Assert.Single(FailingPickerNoUnregisterApi.Calls.FindAll(c => c == "toggle:picker"));
                Assert.False(bNoUnreg.HasRegisteredPickerControl);
                Assert.False(bNoUnreg.IsOverlayUiAvailable);

                // R2 #20: Same bridge instance retries and upgrades cleanly from RegisterMod-only partial API -> full API,
                // AND without TestOverlayPresenceResolver (no live Initialized OverlayController in ModRegistry), IsOverlayUiAvailable stays false!
                PartialModOnlyAndroidApi.Reset();
                FakeAndroidApi.Reset();
                bool upgraded = false;
                MobileOverlayBridge.TestApiTypeResolver = () => upgraded ? typeof(FakeAndroidApi) : typeof(PartialModOnlyAndroidApi);
                MobileOverlayBridge.TestOverlayPresenceResolver = () => true;
                var bUpgrade = new MobileOverlayBridge();
                Assert.True(bUpgrade.TryRegisterWithThrottle(1.0, () => true, _ => { }, () => false, _ => { }, () => { }, () => true, _ => { }, () => { }, retryIntervalSec: 2.0));
                Assert.True(bUpgrade.IsRegistered);
                Assert.False(bUpgrade.HasRegisteredPickerControl);
                Assert.False(bUpgrade.IsOverlayUiAvailable);

                upgraded = true;
                Assert.True(bUpgrade.TryRegisterWithThrottle(3.5, () => true, _ => { }, () => false, _ => { }, () => { }, () => true, _ => { }, () => { }, retryIntervalSec: 2.0));
                Assert.True(bUpgrade.HasRegisteredPickerControl);
                Assert.True(bUpgrade.IsOverlayUiAvailable);

                MobileOverlayBridge.TestOverlayPresenceResolver = null;
                Assert.False(bUpgrade.IsOverlayUiAvailable);
            }
            finally
            {
                MobileOverlayBridge.TestApiTypeResolver = null;
                MobileOverlayBridge.TestOverlayPresenceResolver = null;
            }
        }

        private sealed class ThrowingConfigStore : IConfigStore
        {
            public long StoreRevision => 0;
            public bool Has(string key) => throw new InvalidOperationException("boom");
            public bool TryGetInt(string key, out int value) { value = 0; throw new InvalidOperationException("boom"); }
            public bool GetBool(string key, bool defaultValue) => throw new InvalidOperationException("boom");
            public int GetInt(string key, int defaultValue) => throw new InvalidOperationException("boom");
            public float GetFloat(string key, float defaultValue) => throw new InvalidOperationException("boom");
            public string GetString(string key, string defaultValue) => throw new InvalidOperationException("boom");
            public void Set(string key, bool value) => throw new InvalidOperationException("boom");
            public void Set(string key, int value) => throw new InvalidOperationException("boom");
            public void Set(string key, float value) => throw new InvalidOperationException("boom");
            public void Set(string key, string value) => throw new InvalidOperationException("boom");
            public ConfigReloadStatus ReloadIfChanged() => ConfigReloadStatus.Unchanged;
            public bool TrySaveIfRevisionMatches(long expectedRevision, bool onlyIfDirty, out bool revisionConflict, out bool reloadFailed, out bool externalReloadedAfterSave)
            {
                revisionConflict = false; reloadFailed = false; externalReloadedAfterSave = false; return false;
            }
        }

        [Fact]
        public void PlatformProfile_MonotonicSeconds_WrapsAcrossSignedAndUnsigned32BitTickBoundaries()
        {
            // Astra #14 + R2 #3: Wrap-safe unsigned 32-bit TickCount accumulation AND concurrent thread safety (no 49.7-day jump!).
            try
            {
                PlatformProfile.ResetTestOverrides();
                int fakeTick = int.MaxValue - 50;
                PlatformProfile.TestTickCountProvider = () => fakeTick;

                double t0 = PlatformProfile.MonotonicSeconds();
                Assert.Equal(0.0, t0, 6);

                fakeTick = unchecked(int.MinValue + 50); // +101 ms across signed 32-bit rollover
                double t1 = PlatformProfile.MonotonicSeconds();
                Assert.Equal(0.101, t1, 6);

                fakeTick = unchecked((int)0xFFFFFFF0u);
                double t2 = PlatformProfile.MonotonicSeconds();
                Assert.True(t2 > t1);

                fakeTick = 0x10; // +32 ms across unsigned 32-bit rollover
                double t3 = PlatformProfile.MonotonicSeconds();
                Assert.Equal(t2 + 0.032, t3, 6);

                // R2 #3 forced concurrent interleaving: two threads racing on MonotonicSeconds() with incrementing ticks
                // MUST NEVER experience a 49.7-day backward-subtraction jump!
                PlatformProfile.ResetTestOverrides();
                int concurrentTick = 1000;
                PlatformProfile.TestTickCountProvider = () => System.Threading.Interlocked.Increment(ref concurrentTick);
                double maxObserved = 0.0;
                object maxGate = new object();
                using var go = new System.Threading.ManualResetEventSlim(false);
                var workers = new System.Threading.Thread[4];
                for (int w = 0; w < workers.Length; w++)
                {
                    workers[w] = new System.Threading.Thread(() =>
                    {
                        go.Wait(2000);
                        double prev = 0.0;
                        for (int k = 0; k < 400; k++)
                        {
                            double cur = PlatformProfile.MonotonicSeconds();
                            Assert.True(cur >= prev);
                            prev = cur;
                            lock (maxGate) { if (cur > maxObserved) maxObserved = cur; }
                        }
                    });
                    workers[w].Start();
                }
                go.Set();
                for (int w = 0; w < workers.Length; w++) Assert.True(workers[w].Join(3000));
                Assert.True(maxObserved < 10.0, $"Expected < 10s elapsed, got {maxObserved}s (possible 49.7-day wrap jump!)");

                // R2 #22: ConfigPersistenceCoordinator exception fallback preserves mobile Gray default!
                var coord = new ConfigPersistenceCoordinator();
                var fallback = coord.Load(new ThrowingConfigStore(), isInitial: true, _ => null, null, out bool ok, fallbackOnError: null, defaultGlassTone: LandingCardGlassTone.Gray);
                Assert.False(ok);
                Assert.Equal(LandingCardGlassTone.Gray, fallback.LandingCardGlassTone);
            }
            finally
            {
                PlatformProfile.ResetTestOverrides();
            }
        }

        [Fact]
        public void MobileConfig_PackagedSeedConfigDefaultsToGrayOnMobileAndWhiteOnDesktop()
        {
            // Astra #13: Copying the real shipped src/MonsterPathPredictor/config.json yields gray on mobile and white on desktop!
            string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            string seedConfigPath = Path.Combine(repoRoot, "src", "MonsterPathPredictor", "config.json");
            Assert.True(File.Exists(seedConfigPath));

            string mobileDir = Path.Combine(Path.GetTempPath(), "mpp-seed-mob-" + Guid.NewGuid().ToString("N"));
            string desktopDir = Path.Combine(Path.GetTempPath(), "mpp-seed-pc-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(mobileDir);
            Directory.CreateDirectory(desktopDir);
            try
            {
                File.Copy(seedConfigPath, Path.Combine(mobileDir, "config.json"));
                File.Copy(seedConfigPath, Path.Combine(desktopDir, "config.json"));

                PlatformProfile.TestOverrideIsDesktopWindows = false;
                PlatformProfile.TestOverrideIsMobile = true;
                PlatformProfile.TestOverrideIsAndroid = true;
                var mobCfg = ModConfig.ForModId("SeedMobile_" + Guid.NewGuid().ToString("N"), mobileDir);
                var mobSettings = PredictorConfig.Load(mobCfg, isInitial: true, out bool mobOk);
                Assert.True(mobOk);
                Assert.Equal(LandingCardGlassTone.Gray, mobSettings.LandingCardGlassTone);
                Assert.Contains("\"landingCardGlassTone\": \"gray\"", File.ReadAllText(mobCfg.Path));

                PlatformProfile.ResetTestOverrides();
                PlatformProfile.TestOverrideIsDesktopWindows = true;
                PlatformProfile.TestOverrideIsMobile = false;
                var pcCfg = ModConfig.ForModId("SeedDesktop_" + Guid.NewGuid().ToString("N"), desktopDir);
                var pcSettings = PredictorConfig.Load(pcCfg, isInitial: true, out bool pcOk);
                Assert.True(pcOk);
                Assert.Equal(LandingCardGlassTone.White, pcSettings.LandingCardGlassTone);
                Assert.Contains("\"landingCardGlassTone\": \"white\"", File.ReadAllText(pcCfg.Path));
            }
            finally
            {
                PlatformProfile.ResetTestOverrides();
                ModConfig.ClearCache();
                PredictorConfig.ResetCoordinatorForTests();
                try { Directory.Delete(mobileDir, recursive: true); } catch { }
                try { Directory.Delete(desktopDir, recursive: true); } catch { }
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static WeakReference LoadEphemeralModConfig(string tempDir)
        {
            var cfg = ModConfig.ForModId("WeakAdapterGc_" + Guid.NewGuid().ToString("N"), tempDir);
            PredictorConfig.Load(cfg, isInitial: true, out _);
            var wr = new WeakReference(cfg);
            ModConfig.ClearCache();
            return wr;
        }

        [Fact]
        public void MobileConfig_CrashRecovery_PartialStageRejection_MidStageConflict_AndWeakAdapterGc()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "mpp-mob-safe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                PlatformProfile.TestOverrideIsDesktopWindows = false;
                PlatformProfile.TestOverrideIsMobile = true;
                PlatformProfile.TestOverrideIsAndroid = true;

                // 1. Astra #10 (Mode B): Partial stage write exception during first-file creation MUST NOT promote unverified stage!
                string dirPartial = Path.Combine(tempDir, "partial");
                Directory.CreateDirectory(dirPartial);
                PredictorConfig.TestMobileHookAfterStageWriteBeforeVerify = st =>
                {
                    File.WriteAllText(st, "{\"truncated\":");
                    throw new IOException("Simulated write interruption");
                };
                var cfgPartial = ModConfig.ForModId("MobPartial_" + Guid.NewGuid().ToString("N"), dirPartial);
                PredictorConfig.Load(cfgPartial, isInitial: true, out bool partialOk);
                PredictorConfig.TestMobileHookAfterStageWriteBeforeVerify = null;
                Assert.False(partialOk);
                Assert.False(File.Exists(cfgPartial.Path));
                Assert.Empty(Directory.GetFiles(dirPartial));

                // 2. Astra #10 (Mode A): Fallback two-step move leaves zero sidecars AND startup recovers .mpp.mobile.bak!
                string dirRec = Path.Combine(tempDir, "recovery");
                Directory.CreateDirectory(dirRec);
                PredictorConfig.TestMobileForceFallbackMove = true;
                var cfgRec = ModConfig.ForModId("MobRec_" + Guid.NewGuid().ToString("N"), dirRec);
                var s0 = PredictorConfig.Load(cfgRec, isInitial: true, out bool ok0);
                Assert.True(ok0);
                var patch = new StylePendingPatch();
                var res1 = PredictorConfig.ApplyStyleMutationAndPersist(cfgRec, s0, patch, s => s.PreviewSteps = 19, isFullReset: false);
                Assert.True(res1.SaveOk);
                Assert.Single(Directory.GetFiles(dirRec));
                Assert.Equal("config.json", Path.GetFileName(Directory.GetFiles(dirRec)[0]));

                // Simulate process killed after moving live config to .mpp.mobile.bak (plus a leftover unverified stage file):
                File.Move(cfgRec.Path, cfgRec.Path + ".mpp.mobile.bak");
                File.WriteAllText(cfgRec.Path + ".mpp.stage.dead", "{\"previewSteps\": 99}");
                ModConfig.ClearCache();
                PredictorConfig.ResetCoordinatorForTests();
                var cfgRecovered = ModConfig.ForModId("MobRecReload_" + Guid.NewGuid().ToString("N"), dirRec);
                var recovered = PredictorConfig.Load(cfgRecovered, isInitial: true, out bool okRec);
                Assert.True(okRec);
                Assert.Equal(19, recovered.PreviewSteps);
                Assert.Single(Directory.GetFiles(dirRec));
                Assert.Equal("config.json", Path.GetFileName(Directory.GetFiles(dirRec)[0]));

                // 3. Astra #11: External edit arriving during staging (after write/verify, before commit) MUST NOT be overwritten!
                bool injectedC = false;
                PredictorConfig.TestMobileHookBeforeCommit = livePath =>
                {
                    if (!injectedC)
                    {
                        injectedC = true;
                        string cur = File.ReadAllText(livePath);
                        File.WriteAllText(livePath, cur.Replace("\"previewSteps\": 19", "\"previewSteps\": 25"));
                    }
                };
                var patchC = new StylePendingPatch();
                var mergedC = PredictorConfig.ApplyStyleMutationAndPersist(cfgRecovered, recovered, patchC, s => s.LineWidth = 7.25f, isFullReset: false);
                PredictorConfig.TestMobileHookBeforeCommit = null;
                Assert.True(injectedC);
                Assert.True(mergedC.SaveOk);
                Assert.Equal(25, mergedC.Settings.PreviewSteps);
                Assert.Equal(7.25f, mergedC.Settings.LineWidth, 3);
                Assert.Single(Directory.GetFiles(dirRec));

                // 3a. R2 #1: External edit arriving AFTER final pre-commit read (right before File.Replace AND fallback File.Move)
                // MUST be detected on the displaced backup, restored, and merged — NEVER silently deleted!
                foreach (bool forceFallback in new[] { false, true })
                {
                    PredictorConfig.TestMobileForceFallbackMove = forceFallback;
                    int expectedSteps = forceFallback ? 27 : 26;
                    float expectedLine = forceFallback ? 8.25f : 7.75f;
                    bool injectedAfterPreCheck = false;
                    PredictorConfig.TestMobileHookAfterPreCommitCheckBeforeReplace = livePath =>
                    {
                        if (!injectedAfterPreCheck)
                        {
                            injectedAfterPreCheck = true;
                            string cur = File.ReadAllText(livePath);
                            int curSteps = forceFallback ? 26 : 25;
                            File.WriteAllText(livePath, cur.Replace("\"previewSteps\": " + curSteps, "\"previewSteps\": " + expectedSteps));
                        }
                    };
                    var pCas = new StylePendingPatch();
                    var casRes = PredictorConfig.ApplyStyleMutationAndPersist(cfgRecovered, mergedC.Settings, pCas, s => s.LineWidth = expectedLine, isFullReset: false);
                    PredictorConfig.TestMobileHookAfterPreCommitCheckBeforeReplace = null;
                    Assert.True(injectedAfterPreCheck);
                    Assert.True(casRes.SaveOk);
                    Assert.Equal(expectedSteps, casRes.Settings.PreviewSteps);
                    Assert.Equal(expectedLine, casRes.Settings.LineWidth, 3);
                    Assert.Single(Directory.GetFiles(dirRec));
                    mergedC = casRes;
                }
                PredictorConfig.TestMobileForceFallbackMove = false;

                // 3a-r3. R3 H1: Interrupted File.Replace between replace & CAS check (with .mpp.mobile.tx journal)
                // MUST recover displaced external edit B on startup instead of deleting .mpp.rec.<token>!
                string dirTxRec = Path.Combine(tempDir, "tx-rec");
                Directory.CreateDirectory(dirTxRec);
                string txLivePath = Path.Combine(dirTxRec, "config.json");
                string oldA = "{\"configVersion\":3,\"previewSteps\":11}";
                string extB = "{\"configVersion\":3,\"previewSteps\":28}";
                string pluginW = "{\"configVersion\":3,\"previewSteps\":12}";
                string tok = "deadbeef1234";
                Func<string, string> shaHex = text =>
                {
                    using var sha = System.Security.Cryptography.SHA256.Create();
                    byte[] h = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text));
                    return BitConverter.ToString(h).Replace("-", string.Empty).ToLowerInvariant();
                };
                File.WriteAllText(txLivePath, pluginW);
                File.WriteAllText(txLivePath + ".mpp.rec." + tok, extB);
                File.WriteAllText(txLivePath + ".mpp.mobile.tx", tok + "|" + shaHex(oldA) + "|" + shaHex(pluginW));
                ModConfig.ClearCache();
                var cfgTxRec = ModConfig.ForModId("MobTxRec_" + Guid.NewGuid().ToString("N"), dirTxRec);
                var txRecSettings = PredictorConfig.Load(cfgTxRec, isInitial: true, out bool txRecOk);
                Assert.True(txRecOk);
                Assert.Equal(28, txRecSettings.PreviewSteps);
                Assert.Single(Directory.GetFiles(dirTxRec));

                // 3a-r3b. R3 H1: If B2 lands right before rollback replace AND B2 promotion throws while B2 is in
                // .mpp.rb.<token>, MUST retain .mpp.rb.<token> + .mpp.mobile.tx, fail closed (SaveOk=false, ReloadFailed=true),
                // AND recover B2 (previewSteps=37) cleanly on next Load!
                string dirRbFail = Path.Combine(tempDir, "rb-b2-fail");
                Directory.CreateDirectory(dirRbFail);
                PredictorConfig.TestMobileForceFallbackMove = false;
                var cfgRb = ModConfig.ForModId("MobRbB2_" + Guid.NewGuid().ToString("N"), dirRbFail);
                var rbInit = PredictorConfig.Load(cfgRb, isInitial: true, out bool rbInitOk);
                Assert.True(rbInitOk);
                string rbLivePath = cfgRb.Path;
                string rbBaseJson = File.ReadAllText(rbLivePath);
                string curStepsToken = "\"previewSteps\": " + rbInit.PreviewSteps;
                Assert.Contains(curStepsToken, rbBaseJson);
                string rbB1 = rbBaseJson.Replace(curStepsToken, "\"previewSteps\": 21");
                string rbB2 = rbBaseJson.Replace(curStepsToken, "\"previewSteps\": 29");
                bool b2Injected = false;
                bool b2ThrowFired = false;
                PredictorConfig.TestMobileHookAfterPreCommitCheckBeforeReplace = livePath => File.WriteAllText(livePath, rbB1);
                PredictorConfig.TestMobileHookBeforeRollbackReplace = livePath =>
                {
                    b2Injected = true;
                    File.WriteAllText(livePath, rbB2);
                };
                PredictorConfig.TestMobileHookBeforeB2Promote = _ =>
                {
                    b2ThrowFired = true;
                    throw new IOException("Simulated B2 promote failure");
                };
                var rbPatch = new StylePendingPatch();
                var rbFailOutcome = PredictorConfig.ApplyStyleMutationAndPersist(cfgRb, rbInit, rbPatch, s => s.LineWidth = 6.5f, isFullReset: false);
                PredictorConfig.TestMobileHookAfterPreCommitCheckBeforeReplace = null;
                PredictorConfig.TestMobileHookBeforeRollbackReplace = null;
                PredictorConfig.TestMobileHookBeforeB2Promote = null;
                Assert.True(b2Injected);
                Assert.True(b2ThrowFired);
                Assert.False(rbFailOutcome.SaveOk);
                Assert.True(rbFailOutcome.ReloadFailed);
                Assert.True(File.Exists(rbLivePath + ".mpp.mobile.tx"));
                Assert.Single(Directory.GetFiles(dirRbFail, "*.mpp.rb.*"));

                ModConfig.ClearCache();
                var cfgRbRecover = ModConfig.ForModId("MobRbRec_" + Guid.NewGuid().ToString("N"), dirRbFail);
                var rbRecovered = PredictorConfig.Load(cfgRbRecover, isInitial: true, out bool rbRecOk);
                Assert.True(rbRecOk);
                Assert.Equal(29, rbRecovered.PreviewSteps);
                Assert.Single(Directory.GetFiles(dirRbFail));

                // Orphan .mpp.rb.* without journal fails closed and retains the file!
                string orphanRb = rbLivePath + ".mpp.rb.orphan1";
                File.WriteAllText(orphanRb, rbB2);
                PredictorConfig.Load(cfgRbRecover, isInitial: false, out bool rbOrphanOk);
                Assert.False(rbOrphanOk);
                Assert.True(File.Exists(orphanRb));
                File.Delete(orphanRb);

                // 3b. R2 #2: Corrupt live file alongside valid .mpp.mobile.bak MUST fail closed and retain backup;
                // missing live file alongside corrupt .mpp.mobile.bak MUST fail closed (NOT overwrite with defaults)!
                string dirCorrupt = Path.Combine(tempDir, "corrupt-bak");
                Directory.CreateDirectory(dirCorrupt);
                string liveCorruptPath = Path.Combine(dirCorrupt, "config.json");
                string bakCorruptPath = liveCorruptPath + ".mpp.mobile.bak";
                // Construct ModConfig before corrupting disk (SDK ForModId moves corrupt config.json -> config.json.bak on init).
                var cfgCorruptLive = ModConfig.ForModId("MobCorruptLive_" + Guid.NewGuid().ToString("N"), dirCorrupt);
                File.WriteAllText(liveCorruptPath, "{\"truncated\":");
                File.WriteAllText(bakCorruptPath, "{\"configVersion\":3,\"previewSteps\":29}");
                PredictorConfig.Load(cfgCorruptLive, isInitial: true, out bool corruptLiveOk);
                Assert.False(corruptLiveOk);
                Assert.True(File.Exists(bakCorruptPath));
                Assert.Contains("\"previewSteps\":29", File.ReadAllText(bakCorruptPath));

                File.Delete(liveCorruptPath);
                File.WriteAllText(bakCorruptPath, "{\"corrupt-backup\":");
                ModConfig.ClearCache();
                var cfgCorruptBak = ModConfig.ForModId("MobCorruptBak_" + Guid.NewGuid().ToString("N"), dirCorrupt);
                PredictorConfig.Load(cfgCorruptBak, isInitial: true, out bool corruptBakOk);
                Assert.False(corruptBakOk);
                Assert.False(File.Exists(liveCorruptPath));
                Assert.True(File.Exists(bakCorruptPath));

                // 3c. Astra #11 + R2 #24: Two independent ModConfig instances targeting the same config.json serialize cleanly
                // AND preserve BOTH writers' final independent edits (previewSteps == 14 and fontSize == 22)!
                string dirRace = Path.Combine(tempDir, "race");
                Directory.CreateDirectory(dirRace);
                var cfgA = ModConfig.ForModId("MobRaceA_" + Guid.NewGuid().ToString("N"), dirRace);
                var cfgB = ModConfig.ForModId("MobRaceB_" + Guid.NewGuid().ToString("N"), dirRace);
                var sA = PredictorConfig.Load(cfgA, isInitial: true, out bool okA);
                var sB = PredictorConfig.Load(cfgB, isInitial: false, out bool okB);
                Assert.True(okA && okB);
                Exception threadErr = null;
                bool anyReloadFailed = false;
                var pA = new StylePendingPatch();
                var pB = new StylePendingPatch();
                using var raceGo = new System.Threading.ManualResetEventSlim(false);
                var tA = new System.Threading.Thread(() =>
                {
                    try
                    {
                        raceGo.Wait(2000);
                        var cur = sA;
                        for (int k = 0; k < 5; k++)
                        {
                            int target = 10 + k;
                            var outA = PredictorConfig.ApplyStyleMutationAndPersist(cfgA, cur, pA, s => s.PreviewSteps = target, isFullReset: false);
                            cur = outA.Settings;
                            if (outA.ReloadFailed) anyReloadFailed = true;
                        }
                    }
                    catch (Exception ex) { threadErr = ex; }
                });
                var tB = new System.Threading.Thread(() =>
                {
                    try
                    {
                        raceGo.Wait(2000);
                        var cur = sB;
                        for (int k = 0; k < 5; k++)
                        {
                            int target = 18 + k;
                            var outB = PredictorConfig.ApplyStyleMutationAndPersist(cfgB, cur, pB, s => s.FontSize = target, isFullReset: false);
                            cur = outB.Settings;
                            if (outB.ReloadFailed) anyReloadFailed = true;
                        }
                    }
                    catch (Exception ex) { threadErr = ex; }
                });
                tA.Start();
                tB.Start();
                raceGo.Set();
                Assert.True(tA.Join(5000));
                Assert.True(tB.Join(5000));
                Assert.Null(threadErr);
                Assert.False(anyReloadFailed);
                // Flush any pending patch deferred purely by >3 simultaneous CAS conflicts during tight contention:
                if (pA.HasPending) Assert.True(PredictorConfig.SaveStylePatch(cfgA, pA, out _));
                if (pB.HasPending) Assert.True(PredictorConfig.SaveStylePatch(cfgB, pB, out _));
                Assert.Single(Directory.GetFiles(dirRace));
                Assert.Equal("config.json", Path.GetFileName(Directory.GetFiles(dirRace)[0]));
                ModConfig.ClearCache();
                var cfgRaceVerify = ModConfig.ForModId("MobRaceVerify_" + Guid.NewGuid().ToString("N"), dirRace);
                var raceFinal = PredictorConfig.Load(cfgRaceVerify, isInitial: false, out bool raceVerifyOk);
                Assert.True(raceVerifyOk);
                Assert.Equal(14, raceFinal.PreviewSteps);
                Assert.Equal(22, raceFinal.FontSize);

                // 4. Astra #12: WeakAdapterEntry releases ModConfig once callers drop strong references!
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                int adaptersBefore = PredictorConfig.PruneAndCountAdaptersForTests();
                string dirGc = Path.Combine(tempDir, "gc");
                Directory.CreateDirectory(dirGc);
                WeakReference ephemeralRef = LoadEphemeralModConfig(dirGc);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Assert.False(ephemeralRef.IsAlive);
                Assert.Equal(adaptersBefore, PredictorConfig.PruneAndCountAdaptersForTests());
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
