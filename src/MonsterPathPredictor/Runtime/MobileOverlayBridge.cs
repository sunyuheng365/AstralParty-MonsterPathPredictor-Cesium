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

        private bool _registered;
        private bool _hasPickerControl;
        private bool _disposed;
        private bool _overlayPresentCached;
        private double _nextOverlayProbeSec;
        private double _nextRegisterRetrySec;
        private Type _registeredApiType;
        private CallbackHub _activeHub;

        internal static Func<Type> TestApiTypeResolver;
        internal static Func<bool> TestOverlayPresenceResolver;

        public bool IsRegistered => _registered;
        public bool HasRegisteredPickerControl => _hasPickerControl;

        public bool IsOverlayUiAvailable
        {
            get
            {
                if (!_registered || !_hasPickerControl || _disposed) return false;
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
            if (_registered) return true;
            if (_disposed) return false;
            if (nowSec < _nextRegisterRetrySec) return false;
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
            if (_registered) return true;
            if (_disposed) return false;
            CallbackHub hub = null;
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

                hub = new CallbackHub(
                    getEnabled,
                    setEnabled,
                    getPopupOpen,
                    setPopupOpen,
                    togglePopup,
                    getLandingHints,
                    setLandingHints,
                    clearPreview);

                Func<bool> fwdGetEnabled = getEnabled != null ? (Func<bool>)hub.GetEnabled : null;
                Action<bool> fwdSetEnabled = setEnabled != null ? (Action<bool>)hub.SetEnabled : null;
                Func<bool> fwdGetPopupOpen = getPopupOpen != null ? (Func<bool>)hub.GetPopupOpen : null;
                Action<bool> fwdSetPopupOpen = setPopupOpen != null ? (Action<bool>)hub.SetPopupOpen : null;
                Action fwdTogglePopup = togglePopup != null ? (Action)hub.TogglePopup : null;
                Func<bool> fwdGetLandingHints = getLandingHints != null ? (Func<bool>)hub.GetLandingHints : null;
                Action<bool> fwdSetLandingHints = setLandingHints != null ? (Action<bool>)hub.SetLandingHints : null;
                Action fwdClearPreview = clearPreview != null ? (Action)hub.ClearPreview : null;

                bool registeredPickerControl = false;
                regMod?.Invoke(null, new object[] { ModId, ModDisplayName });
                // Register enabled first so CesiumOverlayMod's FindMainToggle picks it up as the mod master toggle.
                if (regToggle != null && fwdGetEnabled != null && fwdSetEnabled != null)
                {
                    regToggle.Invoke(null, new object[] { ModId, "enabled", "启用模组", fwdGetEnabled, fwdSetEnabled });
                }
                if (regToggle != null && fwdGetPopupOpen != null && fwdSetPopupOpen != null)
                {
                    regToggle.Invoke(null, new object[] { ModId, "picker", "寻路面板", fwdGetPopupOpen, fwdSetPopupOpen });
                    registeredPickerControl = true;
                }
                if (regToggle != null && fwdGetLandingHints != null && fwdSetLandingHints != null)
                {
                    regToggle.Invoke(null, new object[] { ModId, "landingHints", "落点风险提示", fwdGetLandingHints, fwdSetLandingHints });
                }
                if (regButton != null && fwdClearPreview != null)
                {
                    regButton.Invoke(null, new object[] { ModId, "clear", "清除预览", fwdClearPreview });
                }
                if (regShortcut != null && fwdGetPopupOpen != null && fwdTogglePopup != null)
                {
                    regShortcut.Invoke(null, new object[] { ModId, "picker", "寻路面板", fwdGetPopupOpen, fwdTogglePopup, "展开/收起怪物寻路面板" });
                    registeredPickerControl = true;
                }
                if (regShortcutButton != null && fwdClearPreview != null)
                {
                    regShortcutButton.Invoke(null, new object[] { ModId, "clear", "清除预览", fwdClearPreview, "取消锁定与虚拟走位" });
                }

                _activeHub?.Detach();
                _activeHub = hub;
                _registeredApiType = apiType;
                _registered = true;
                _hasPickerControl = registeredPickerControl;
                _nextOverlayProbeSec = 0.0;
                return true;
            }
            catch
            {
                hub?.Detach();
                return false;
            }
        }

        public void Detach()
        {
            _disposed = true;
            _hasPickerControl = false;
            _overlayPresentCached = false;
            var hub = _activeHub;
            _activeHub = null;
            hub?.Detach();

            var apiType = _registeredApiType;
            _registeredApiType = null;
            if (_registered && apiType != null)
            {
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
                    unreg?.Invoke(null, new object[] { ModId });
                }
                catch { }
            }
            _registered = false;
        }
    }
}
