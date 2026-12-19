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
        private static long _lastMonotonicTicks;
        private static readonly long ClockEpochTicks = DateTime.UtcNow.Ticks;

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

        /// <summary>
        /// Monotonic wall-independent seconds unaffected by Unity Time.timeScale.
        /// Clamps against backward NTP clock adjustments and avoids System.Diagnostics.Stopwatch.
        /// </summary>
        public static double MonotonicSeconds()
        {
            long raw = DateTime.UtcNow.Ticks - ClockEpochTicks;
            lock (ClockLock)
            {
                if (raw < _lastMonotonicTicks) raw = _lastMonotonicTicks;
                else _lastMonotonicTicks = raw;
            }
            return raw / (double)TimeSpan.TicksPerSecond;
        }
    }
}
