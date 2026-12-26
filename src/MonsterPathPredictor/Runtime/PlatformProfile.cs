using System;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace MonsterPathPredictor.Runtime
{
    /// <summary>
    /// Centralized runtime platform &amp; monotonic clock helper for Windows / Android / iOS.
    /// Avoids SDK.AndroidPlatform (Android-only in SDK 4.1.14 / 4.2.0) and isolates all Unity
    /// ECalls inside <see cref="MethodImplOptions.NoInlining"/> helpers so headless .NET tests
    /// run safely without ECall SecurityExceptions.
    /// </summary>
    internal static class PlatformProfile
    {
        private static readonly object ClockLock = new object();
        private static bool _clockInitialized;
        private static long _lastUtcTicks;
        private static long _elapsedTicks;
        internal static Func<long> TestUtcTicksProvider;

        private static bool _platformProbed;
        private static int _cachedRuntimePlatform = -1;
        private static bool _cachedIsMobilePlatform;
        private static int _cachedDeviceType = -1;

        internal static bool? TestOverrideIsDesktopWindows;
        internal static bool? TestOverrideIsAndroid;
        internal static bool? TestOverrideIsIos;
        internal static bool? TestOverrideIsMobile;
        internal static bool? TestOverrideIsTouchScreen;

        internal static void ResetTestOverrides()
        {
            TestOverrideIsDesktopWindows = null;
            TestOverrideIsAndroid = null;
            TestOverrideIsIos = null;
            TestOverrideIsMobile = null;
            TestOverrideIsTouchScreen = null;
            TestUtcTicksProvider = null;
            lock (ClockLock)
            {
                _clockInitialized = false;
                _lastUtcTicks = 0;
                _elapsedTicks = 0;
            }
        }

        private static void EnsurePlatformProbed()
        {
            if (_platformProbed) return;
            try
            {
                _cachedRuntimePlatform = (int)ReadRuntimePlatformCore();
            }
            catch
            {
                _cachedRuntimePlatform = -1;
            }
            try
            {
                _cachedIsMobilePlatform = ReadIsMobilePlatformCore();
            }
            catch
            {
                _cachedIsMobilePlatform = false;
            }
            try
            {
                _cachedDeviceType = (int)ReadDeviceTypeCore();
            }
            catch
            {
                _cachedDeviceType = -1;
            }
            _platformProbed = true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static RuntimePlatform ReadRuntimePlatformCore() => Application.platform;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ReadIsMobilePlatformCore() => Application.isMobilePlatform;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static DeviceType ReadDeviceTypeCore() => SystemInfo.deviceType;

        public static bool IsAndroid
        {
            get
            {
                if (TestOverrideIsAndroid.HasValue) return TestOverrideIsAndroid.Value;
                EnsurePlatformProbed();
                return _cachedRuntimePlatform == (int)RuntimePlatform.Android;
            }
        }

        public static bool IsIos
        {
            get
            {
                if (TestOverrideIsIos.HasValue) return TestOverrideIsIos.Value;
                EnsurePlatformProbed();
                return _cachedRuntimePlatform == (int)RuntimePlatform.IPhonePlayer;
            }
        }

        public static bool IsMobile
        {
            get
            {
                if (TestOverrideIsMobile.HasValue) return TestOverrideIsMobile.Value;
                if (IsAndroid || IsIos) return true;
                EnsurePlatformProbed();
                return _cachedIsMobilePlatform || _cachedDeviceType == (int)DeviceType.Handheld;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ReadStageTouchScreenCore() => FairyGUI.Stage.touchScreen;

        public static bool IsTouchScreen
        {
            get
            {
                if (TestOverrideIsTouchScreen.HasValue) return TestOverrideIsTouchScreen.Value;
                try { return ReadStageTouchScreenCore(); } catch { return false; }
            }
        }

        public static bool IsTouchPrimary => IsMobile || IsTouchScreen;

        public static bool IsDesktopWindows
        {
            get
            {
                if (TestOverrideIsDesktopWindows.HasValue) return TestOverrideIsDesktopWindows.Value;
                EnsurePlatformProbed();
                if (_cachedRuntimePlatform >= 0)
                {
                    return _cachedRuntimePlatform == (int)RuntimePlatform.WindowsPlayer ||
                           _cachedRuntimePlatform == (int)RuntimePlatform.WindowsEditor;
                }
                // Headless .NET test host fallback when Unity ECalls are unavailable.
                var os = Environment.OSVersion.Platform;
                return !IsMobile &&
                       (os == PlatformID.Win32NT || os == PlatformID.Win32S ||
                        os == PlatformID.Win32Windows || os == PlatformID.WinCE);
            }
        }

        // This clock is sampled every frame. Treat gaps over five seconds as
        // discontinuities (including resume from sleep), so even a nearly expired
        // revival window survives a UTC correction. Always rebase on the new sample.
        private const long MaxContinuousDeltaTicks = 5 * TimeSpan.TicksPerSecond;

        public static double MonotonicSeconds()
        {
            lock (ClockLock)
            {
                long now = TestUtcTicksProvider != null ? TestUtcTicksProvider() : DateTime.UtcNow.Ticks;
                long delta = now - _lastUtcTicks;
                if (_clockInitialized && delta > 0 && delta <= MaxContinuousDeltaTicks)
                    _elapsedTicks += delta;
                _lastUtcTicks = now;
                _clockInitialized = true;
                return _elapsedTicks / (double)TimeSpan.TicksPerSecond;
            }
        }
    }
}
