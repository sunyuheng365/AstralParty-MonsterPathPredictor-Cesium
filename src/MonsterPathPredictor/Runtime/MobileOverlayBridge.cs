using System;
using System.Reflection;
using CesiumLoader.SDK.Mods;
using CesiumLoader.SDK.Runtime;
using FairyGUI;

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

        private sealed class CallbackHub
        {
            private volatile bool _active = true;
            private Func<bool> _getEnabled;
            private Action<bool> _setEnabled;
            private Func<bool> _getPopupOpen;
            private Action<bool> _setPopupOpen;
            private Action _togglePopup;
            private Func<bool> _getLandingHints;
            private Action<bool> _setLandingHints;
            private Action _clearPreview;

            public CallbackHub(
                Func<bool> getEnabled,
                Action<bool> setEnabled,
                Func<bool> getPopupOpen,
                Action<bool> setPopupOpen,
                Action togglePopup,
                Func<bool> getLandingHints,
                Action<bool> setLandingHints,
                Action clearPreview)
            {
                _getEnabled = getEnabled;
                _setEnabled = setEnabled;
                _getPopupOpen = getPopupOpen;
                _setPopupOpen = setPopupOpen;
                _togglePopup = togglePopup;
                _getLandingHints = getLandingHints;
                _setLandingHints = setLandingHints;
                _clearPreview = clearPreview;
            }

            public void Detach()
            {
                _active = false;
                _getEnabled = null;
                _setEnabled = null;
                _getPopupOpen = null;
                _setPopupOpen = null;
                _togglePopup = null;
                _getLandingHints = null;
                _setLandingHints = null;
                _clearPreview = null;
            }

            public bool GetEnabled()
            {
                var fn = _active ? _getEnabled : null;
                return fn != null && fn();
            }

            public void SetEnabled(bool value)
            {
                var fn = _active ? _setEnabled : null;
                fn?.Invoke(value);
            }

            public bool GetPopupOpen()
            {
                var fn = _active ? _getPopupOpen : null;
                return fn != null && fn();
            }

            public void SetPopupOpen(bool value)
            {
                var fn = _active ? _setPopupOpen : null;
                fn?.Invoke(value);
            }

            public void TogglePopup()
            {
                var fn = _active ? _togglePopup : null;
                fn?.Invoke();
            }

            public bool GetLandingHints()
            {
                var fn = _active ? _getLandingHints : null;
                return fn != null && fn();
            }

            public void SetLandingHints(bool value)
            {
                var fn = _active ? _setLandingHints : null;
                fn?.Invoke(value);
            }

            public void ClearPreview()
            {
                var fn = _active ? _clearPreview : null;
                fn?.Invoke();
            }
        }

        private bool _registeredMod;
        private bool _registeredEnabledToggle;
        private bool _registeredPickerToggle;
        private bool _registeredLandingToggle;
        private bool _registeredClearButton;
        private bool _registeredPickerShortcut;
        private bool _registeredClearShortcut;
        private bool _attemptedExternalRegistration;
        private bool _indeterminateExternalFailure;
        private bool _disposed;
        private bool _overlayReadyCached;
        private double _nextOverlayProbeSec;
        private double _nextRegisterRetrySec;
        private Type _registeredApiType;
        private CallbackHub _activeHub;

        internal static Func<Type> TestApiTypeResolver;
        internal static Func<bool> TestOverlayPresenceResolver;

        public bool IsRegistered =>
            _registeredMod || _registeredEnabledToggle || _registeredPickerToggle ||
            _registeredLandingToggle || _registeredClearButton ||
            _registeredPickerShortcut || _registeredClearShortcut;

        public bool HasRegisteredPickerControl => _registeredPickerToggle || _registeredPickerShortcut;

        private bool IsFullyRegistered =>
            _registeredMod && _registeredEnabledToggle && _registeredPickerToggle &&
            _registeredLandingToggle && _registeredClearButton &&
            _registeredPickerShortcut && _registeredClearShortcut;

        public bool IsOverlayUiAvailable
        {
            get
            {
                if (!HasRegisteredPickerControl || _indeterminateExternalFailure || _disposed) return false;
                if (TestOverlayPresenceResolver != null)
                {
                    try { return TestOverlayPresenceResolver(); } catch { return false; }
                }
                double now = PlatformProfile.MonotonicSeconds();
                if (now >= _nextOverlayProbeSec)
                {
                    _nextOverlayProbeSec = now + 2.0;
                    _overlayReadyCached = ProbeOverlayControllerReady();
                }
                return _overlayReadyCached;
            }
        }

        private static bool ProbeOverlayControllerReady()
        {
            try
            {
                // Verify an actual Initialized, non-cleaned CesiumOverlayMod.OverlayController mod instance
                // exists in ModRegistry (and that its UI root is alive & visible when exposed), rather than
                // trusting bare assembly/type presence which stays true when the overlay is disabled or failed!
                var allMods = ModRegistry.All;
                if (allMods == null || allMods.Count == 0) return false;
                for (int i = 0; i < allMods.Count; i++)
                {
                    var ctx = allMods[i];
                    if (ctx == null || ctx.IsCleaned || ctx.State != ModLifecycleState.Initialized || ctx.Mod == null)
                        continue;
                    var modType = ctx.Mod.GetType();
                    if (!string.Equals(modType.FullName, "CesiumOverlayMod.OverlayController", StringComparison.Ordinal))
                        continue;

                    var rootField = modType.GetField("root", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    if (rootField == null) return false;
                    object rootObj = rootField.GetValue(ctx.Mod);
                    if (rootObj is GObject gRoot)
                    {
                        return !gRoot.isDisposed && gRoot.parent != null && gRoot.visible;
                    }
                    return false;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryInvokeUnregister(Type apiType)
        {
            if (apiType == null) return false;
            try
            {
                var unreg = apiType.GetMethod(
                                "UnregisterMod",
                                BindingFlags.Public | BindingFlags.Static,
                                binder: null,
                                types: new[] { typeof(string) },
                                modifiers: null)
                            ?? apiType.GetMethod(
                                "Unregister",
                                BindingFlags.Public | BindingFlags.Static,
                                binder: null,
                                types: new[] { typeof(string) },
                                modifiers: null);
                if (unreg == null) return false;
                unreg.Invoke(null, new object[] { ModId });
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void ResetRegistrationFlags()
        {
            _registeredMod = false;
            _registeredEnabledToggle = false;
            _registeredPickerToggle = false;
            _registeredLandingToggle = false;
            _registeredClearButton = false;
            _registeredPickerShortcut = false;
            _registeredClearShortcut = false;
        }

        public bool TryRegisterWithThrottle(
            double nowSec,
            Func<bool> getEnabled,
            Action<bool> setEnabled,
            Func<bool> getPopupOpen,
            Action<bool> setPopupOpen,
            Action togglePopup,
            Func<bool> getLandingHints,
            Action<bool> setLandingHints,
            Action clearPreview,
            double retryIntervalSec = 2.0)
        {
            if (IsFullyRegistered) return true;
            if (_disposed) return false;
            if (!PlatformProfile.IsMobile || nowSec < _nextRegisterRetrySec) return false;
            _nextRegisterRetrySec = nowSec + Math.Max(0.25, retryIntervalSec);
            return TryRegister(getEnabled, setEnabled, getPopupOpen, setPopupOpen, togglePopup, getLandingHints, setLandingHints, clearPreview);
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
            if (IsFullyRegistered) return true;
            if (_disposed) return false;

            Type apiType = null;
            CallbackHub hub = _activeHub;
            try
            {
                apiType = TestApiTypeResolver != null
                    ? TestApiTypeResolver()
                    : RuntimeAssemblyService.FindType("CesiumAndroid.AndroidApi");
                if (apiType == null) return false;

                // If a different API type appeared after an earlier partial registration, clean up the old one first.
                if (_registeredApiType != null && _registeredApiType != apiType)
                {
                    if (_attemptedExternalRegistration) TryInvokeUnregister(_registeredApiType);
                    _activeHub?.Detach();
                    _activeHub = null;
                    hub = null;
                    ResetRegistrationFlags();
                    _attemptedExternalRegistration = false;
                    _indeterminateExternalFailure = false;
                }
                else if (_indeterminateExternalFailure)
                {
                    // A prior registration call on this non-unregisterable API threw with uncertain external
                    // side effects: do NOT retry uncertain non-idempotent invocations (which could duplicate controls)
                    // and keep the built-in touch fallback entry visible!
                    return false;
                }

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

                if (hub == null)
                {
                    hub = new CallbackHub(
                        getEnabled,
                        setEnabled,
                        getPopupOpen,
                        setPopupOpen,
                        togglePopup,
                        getLandingHints,
                        setLandingHints,
                        clearPreview);
                }

                Func<bool> fwdGetEnabled = getEnabled != null ? (Func<bool>)hub.GetEnabled : null;
                Action<bool> fwdSetEnabled = setEnabled != null ? (Action<bool>)hub.SetEnabled : null;
                Func<bool> fwdGetPopupOpen = getPopupOpen != null ? (Func<bool>)hub.GetPopupOpen : null;
                Action<bool> fwdSetPopupOpen = setPopupOpen != null ? (Action<bool>)hub.SetPopupOpen : null;
                Action fwdTogglePopup = togglePopup != null ? (Action)hub.TogglePopup : null;
                Func<bool> fwdGetLandingHints = getLandingHints != null ? (Func<bool>)hub.GetLandingHints : null;
                Action<bool> fwdSetLandingHints = setLandingHints != null ? (Action<bool>)hub.SetLandingHints : null;
                Action fwdClearPreview = clearPreview != null ? (Action)hub.ClearPreview : null;

                // Record API identity and attempted-registration state BEFORE the first external invocation so
                // any partial failure or subsequent Detach() can cleanly unregister/recover!
                _registeredApiType = apiType;
                _attemptedExternalRegistration = true;
                _activeHub = hub;

                if (!_registeredMod && regMod != null)
                {
                    regMod.Invoke(null, new object[] { ModId, ModDisplayName });
                    _registeredMod = true;
                }
                // Register enabled first so CesiumOverlayMod's FindMainToggle picks it up as the mod master toggle.
                if (!_registeredEnabledToggle && regToggle != null && fwdGetEnabled != null && fwdSetEnabled != null)
                {
                    regToggle.Invoke(null, new object[] { ModId, "enabled", "启用模组", fwdGetEnabled, fwdSetEnabled });
                    _registeredEnabledToggle = true;
                }
                if (!_registeredPickerToggle && regToggle != null && fwdGetPopupOpen != null && fwdSetPopupOpen != null)
                {
                    regToggle.Invoke(null, new object[] { ModId, "picker", "寻路面板", fwdGetPopupOpen, fwdSetPopupOpen });
                    _registeredPickerToggle = true;
                }
                if (!_registeredLandingToggle && regToggle != null && fwdGetLandingHints != null && fwdSetLandingHints != null)
                {
                    regToggle.Invoke(null, new object[] { ModId, "landingHints", "落点风险提示", fwdGetLandingHints, fwdSetLandingHints });
                    _registeredLandingToggle = true;
                }
                if (!_registeredClearButton && regButton != null && fwdClearPreview != null)
                {
                    regButton.Invoke(null, new object[] { ModId, "clear", "清除预览", fwdClearPreview });
                    _registeredClearButton = true;
                }
                if (!_registeredPickerShortcut && regShortcut != null && fwdGetPopupOpen != null && fwdTogglePopup != null)
                {
                    regShortcut.Invoke(null, new object[] { ModId, "picker", "寻路面板", fwdGetPopupOpen, fwdTogglePopup, "展开/收起怪物寻路面板" });
                    _registeredPickerShortcut = true;
                }
                if (!_registeredClearShortcut && regShortcutButton != null && fwdClearPreview != null)
                {
                    regShortcutButton.Invoke(null, new object[] { ModId, "clear", "清除预览", fwdClearPreview, "取消锁定与虚拟走位" });
                    _registeredClearShortcut = true;
                }

                _nextOverlayProbeSec = 0.0;
                return IsRegistered;
            }
            catch
            {
                // On partial registration failure: if the API supports Unregister, unwind cleanly and reset all flags
                // so retries can start cleanly without dead controls; if no Unregister API exists, latch an indeterminate
                // state so we NEVER duplicate uncertain controls on retry and keep the built-in touch fallback visible!
                if (apiType != null && TryInvokeUnregister(apiType))
                {
                    _activeHub?.Detach();
                    _activeHub = null;
                    ResetRegistrationFlags();
                    _attemptedExternalRegistration = false;
                    _indeterminateExternalFailure = false;
                    _registeredApiType = null;
                }
                else
                {
                    _indeterminateExternalFailure = true;
                }
                return false;
            }
        }

        public void Detach()
        {
            _disposed = true;
            _overlayReadyCached = false;
            var hub = _activeHub;
            _activeHub = null;
            hub?.Detach();

            var apiType = _registeredApiType;
            _registeredApiType = null;
            bool hadExternal = _attemptedExternalRegistration || IsRegistered;
            _attemptedExternalRegistration = false;
            _indeterminateExternalFailure = false;
            ResetRegistrationFlags();
            if (hadExternal && apiType != null)
            {
                TryInvokeUnregister(apiType);
            }
        }
    }
}
