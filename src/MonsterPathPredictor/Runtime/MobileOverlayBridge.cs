using System;
using System.Reflection;
using CesiumLoader.SDK.Runtime;

namespace MonsterPathPredictor.Runtime
{
    /// <summary>
    /// Zero-dependency reflection bridge into <c>CesiumLoader.Mobile.API</c> (<c>CesiumAndroid.AndroidApi</c>)
    /// so Android/mobile users can toggle the monster path predictor popup, landing hints, and preview clearing
    /// directly inside <c>CesiumOverlayMod</c>'s floating tab/menu without adding any hard assembly reference.
    /// </summary>
    internal sealed class MobileOverlayBridge
    {
        private const string ModId = "MonsterPathPredictor";
        private const string ModDisplayName = "怪物寻路预测";

        private bool _registered;
        private bool _overlayPresentCached;
        private double _nextOverlayProbeSec;

        internal static Func<Type> TestApiTypeResolver;
        internal static Func<bool> TestOverlayPresenceResolver;

        public bool IsRegistered => _registered;

        public bool IsOverlayUiAvailable
        {
            get
            {
                if (!_registered) return false;
                if (TestOverlayPresenceResolver != null)
                {
                    try { return TestOverlayPresenceResolver(); } catch { return false; }
                }
                double now = PlatformProfile.MonotonicSeconds();
                if (now >= _nextOverlayProbeSec)
                {
                    _nextOverlayProbeSec = now + 2.0;
                    try
                    {
                        _overlayPresentCached = RuntimeAssemblyService.FindType("CesiumOverlayMod.OverlayController") != null;
                    }
                    catch
                    {
                        _overlayPresentCached = false;
                    }
                }
                return _overlayPresentCached;
            }
        }

        public bool TryRegister(
            Func<bool> getEnabled,
            Action<bool> setEnabled,
            Func<bool> getPopupOpen,
            Action<bool> setPopupOpen,
            Action togglePopup,
            Func<bool> getLandingHints,
            Action<bool> setLandingHints,
            Action clearPreview)
        {
            if (_registered) return true;
            try
            {
                Type apiType = TestApiTypeResolver != null
                    ? TestApiTypeResolver()
                    : RuntimeAssemblyService.FindType("CesiumAndroid.AndroidApi");
                if (apiType == null) return false;

                var regMod = apiType.GetMethod(
                    "RegisterMod",
                    BindingFlags.Public | BindingFlags.Static,
                    binder: null,
                    types: new[] { typeof(string), typeof(string) },
                    modifiers: null);
                var regToggle = apiType.GetMethod(
                    "RegisterToggle",
                    BindingFlags.Public | BindingFlags.Static,
                    binder: null,
                    types: new[] { typeof(string), typeof(string), typeof(string), typeof(Func<bool>), typeof(Action<bool>) },
                    modifiers: null);
                var regButton = apiType.GetMethod(
                    "RegisterButton",
                    BindingFlags.Public | BindingFlags.Static,
                    binder: null,
                    types: new[] { typeof(string), typeof(string), typeof(string), typeof(Action) },
                    modifiers: null);
                var regShortcut = apiType.GetMethod(
                    "RegisterShortcut",
                    BindingFlags.Public | BindingFlags.Static,
                    binder: null,
                    types: new[] { typeof(string), typeof(string), typeof(string), typeof(Func<bool>), typeof(Action), typeof(string) },
                    modifiers: null);
                var regShortcutButton = apiType.GetMethod(
                    "RegisterShortcutButton",
                    BindingFlags.Public | BindingFlags.Static,
                    binder: null,
                    types: new[] { typeof(string), typeof(string), typeof(string), typeof(Action), typeof(string) },
                    modifiers: null);

                if (regMod == null && regToggle == null && regShortcut == null) return false;

                regMod?.Invoke(null, new object[] { ModId, ModDisplayName });
                // Register enabled first so CesiumOverlayMod's FindMainToggle picks it up as the mod master toggle.
                if (regToggle != null && getEnabled != null && setEnabled != null)
                {
                    regToggle.Invoke(null, new object[] { ModId, "enabled", "启用模组", getEnabled, setEnabled });
                }
                if (regToggle != null && getPopupOpen != null && setPopupOpen != null)
                {
                    regToggle.Invoke(null, new object[] { ModId, "picker", "寻路面板", getPopupOpen, setPopupOpen });
                }
                if (regToggle != null && getLandingHints != null && setLandingHints != null)
                {
                    regToggle.Invoke(null, new object[] { ModId, "landingHints", "落点风险提示", getLandingHints, setLandingHints });
                }
                if (regButton != null && clearPreview != null)
                {
                    regButton.Invoke(null, new object[] { ModId, "clear", "清除预览", clearPreview });
                }
                if (regShortcut != null && getPopupOpen != null && togglePopup != null)
                {
                    regShortcut.Invoke(null, new object[] { ModId, "picker", "寻路面板", getPopupOpen, togglePopup, "展开/收起怪物寻路面板" });
                }
                if (regShortcutButton != null && clearPreview != null)
                {
                    regShortcutButton.Invoke(null, new object[] { ModId, "clear", "清除预览", clearPreview, "取消锁定与虚拟走位" });
                }

                _registered = true;
                _nextOverlayProbeSec = 0.0;
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
