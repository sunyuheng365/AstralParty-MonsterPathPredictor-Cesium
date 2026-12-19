using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using CesiumLoader.SDK.Configuration;
using CesiumLoader.SDK.Runtime;
using MonsterPathPredictor.Core;
using MonsterPathPredictor.Runtime;
using UnityEngine;

namespace MonsterPathPredictor.Config
{
    internal static class PredictorConfig
    {
        private static readonly ConfigPersistenceCoordinator Coordinator = new ConfigPersistenceCoordinator();
        internal static Action<string> TestHookAfterPrimaryReplaceBeforeRollback;
        internal static Action<string, string, string> TestHookRollbackReplaceOverride;
        internal static bool TestForceFileLockFallback;
        internal static int TestConfigLockTimeoutMs = 2000;
        internal static bool TestMobileForceFallbackMove;
        internal static Action<string> TestMobileHookBeforeCommit;
        internal static Action<string> TestMobileHookAfterStageWriteBeforeVerify;
        internal static Action<string> TestMobileHookAfterPreCommitCheckBeforeReplace;
        internal static Action<string> TestMobileHookBeforeRollbackReplace;
        internal static Action<string> TestMobileHookBeforeB2Promote;
        private sealed class WeakAdapterEntry
        {
            public readonly WeakReference ConfigRef;
            public readonly ModConfigStoreAdapter Adapter;

            public WeakAdapterEntry(ModConfig cfg, ModConfigStoreAdapter adapter)
            {
                ConfigRef = new WeakReference(cfg);
                Adapter = adapter;
            }
        }

        private static readonly object AdaptersLock = new object();
        private static readonly List<WeakAdapterEntry> Adapters = new List<WeakAdapterEntry>(4);
        private static readonly object PathGatesLock = new object();
        private static readonly Dictionary<string, WeakReference> PathGates =
            new Dictionary<string, WeakReference>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, ConfigDoc> DefaultDocs =
            new Dictionary<string, ConfigDoc>(StringComparer.Ordinal);
        private static readonly object DefaultDocsLock = new object();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        private static object GetCanonicalPathGate(string path)
        {
            string key;
            try { key = Path.GetFullPath(path); }
            catch { key = path ?? string.Empty; }
            lock (PathGatesLock)
            {
                if (PathGates.TryGetValue(key, out var wr))
                {
                    object existing = wr.Target;
                    if (existing != null) return existing;
                }
                if (PathGates.Count >= 32)
                {
                    List<string> deadKeys = null;
                    foreach (var kv in PathGates)
                    {
                        if (kv.Value.Target == null)
                        {
                            if (deadKeys == null) deadKeys = new List<string>(8);
                            deadKeys.Add(kv.Key);
                        }
                    }
                    if (deadKeys != null)
                    {
                        for (int i = 0; i < deadKeys.Count; i++) PathGates.Remove(deadKeys[i]);
                    }
                }
                object created = new object();
                PathGates[key] = new WeakReference(created);
                return created;
            }
        }

        internal static int PruneAndCountAdaptersForTests()
        {
            lock (AdaptersLock)
            {
                for (int i = Adapters.Count - 1; i >= 0; i--)
                {
                    if (Adapters[i].ConfigRef.Target == null)
                        Adapters.RemoveAt(i);
                }
                return Adapters.Count;
            }
        }

        private static ModConfigStoreAdapter GetAdapter(ModConfig config)
        {
            if (config == null) return null;
            lock (AdaptersLock)
            {
                for (int i = Adapters.Count - 1; i >= 0; i--)
                {
                    var entry = Adapters[i];
                    var target = entry.ConfigRef.Target;
                    if (target == null)
                    {
                        Adapters.RemoveAt(i);
                        continue;
                    }
                    if (ReferenceEquals(target, config))
                    {
                        return entry.Adapter;
                    }
                }
                var created = new ModConfigStoreAdapter(config);
                Adapters.Add(new WeakAdapterEntry(config, created));
                return created;
            }
        }

        private sealed class ModConfigStoreAdapter : IConfigStore
        {
            // Hold ModConfig weakly so the static WeakAdapterEntry list cannot pin unloaded configs in memory.
            // Every active operation pins a strong local ModConfig reference on the stack before accessing it.
            private readonly WeakReference _cfgRef;
            private readonly object _sync = new object();
            private long _adapterRev;
            private long _lastSyncedSdkRev;
            private string _lastValidatedText;
            private Dictionary<string, object> _lastValidatedMap;
            private bool _hasRawConfigVersionInfo;
            private bool _rawHasConfigVersionKey;
            private bool _rawConfigVersionValidInt;
            private int _rawConfigVersionValue;
            private bool _hasObservedFileOnDisk;
            private bool _mergeDefaultDocsOnNextSave;
            private readonly HashSet<string> _locallyModifiedKeys = new HashSet<string>(StringComparer.Ordinal);

            public ModConfigStoreAdapter(ModConfig cfg)
            {
                _cfgRef = new WeakReference(cfg);
                _lastSyncedSdkRev = cfg.Revision;
            }

            private ModConfig GetAliveConfig() => _cfgRef.Target as ModConfig;

            public long StoreRevision
            {
                get { lock (_sync) { return _adapterRev; } }
            }

            public void MarkDefaultDocsApplied()
            {
                lock (_sync) { _mergeDefaultDocsOnNextSave = true; }
            }

            public bool Has(string key)
            {
                var cfg = GetAliveConfig();
                return cfg != null && cfg.Has(key);
            }

            public bool TryGetInt(string key, out int value)
            {
                value = 0;
                if (string.IsNullOrEmpty(key)) return false;
                if (string.Equals(key, "configVersion", StringComparison.Ordinal))
                {
                    lock (_sync)
                    {
                        if (_hasRawConfigVersionInfo)
                        {
                            if (!_rawHasConfigVersionKey || !_rawConfigVersionValidInt) return false;
                            value = _rawConfigVersionValue;
                            return true;
                        }
                    }
                }
                var cfg = GetAliveConfig();
                var all = cfg != null ? cfg.All : null;
                if (all == null || !all.TryGetValue(key, out object raw)) return false;
                return TryConvertStrictInt(raw, out value);
            }

            public bool GetBool(string key, bool defaultValue)
            {
                var cfg = GetAliveConfig();
                return cfg != null ? cfg.GetBool(key, defaultValue) : defaultValue;
            }
            public int GetInt(string key, int defaultValue)
            {
                var cfg = GetAliveConfig();
                return cfg != null ? cfg.GetInt(key, defaultValue) : defaultValue;
            }
            public float GetFloat(string key, float defaultValue)
            {
                var cfg = GetAliveConfig();
                return cfg != null ? cfg.GetFloat(key, defaultValue) : defaultValue;
            }
            public string GetString(string key, string defaultValue)
            {
                var cfg = GetAliveConfig();
                return cfg != null ? cfg.GetString(key, defaultValue) : defaultValue;
            }
            public void Set(string key, bool value)
            {
                var cfg = GetAliveConfig();
                if (cfg == null) return;
                cfg.Set(key, value);
                if (!string.IsNullOrEmpty(key)) lock (_sync) { _locallyModifiedKeys.Add(key); }
            }
            public void Set(string key, int value)
            {
                var cfg = GetAliveConfig();
                if (cfg == null) return;
                cfg.Set(key, value);
                lock (_sync)
                {
                    if (!string.IsNullOrEmpty(key)) _locallyModifiedKeys.Add(key);
                    if (string.Equals(key, "configVersion", StringComparison.Ordinal))
                    {
                        _hasRawConfigVersionInfo = true;
                        _rawHasConfigVersionKey = true;
                        _rawConfigVersionValidInt = true;
                        _rawConfigVersionValue = value;
                    }
                }
            }
            public void Set(string key, float value)
            {
                var cfg = GetAliveConfig();
                if (cfg == null) return;
                cfg.Set(key, value);
                if (!string.IsNullOrEmpty(key)) lock (_sync) { _locallyModifiedKeys.Add(key); }
            }
            public void Set(string key, string value)
            {
                var cfg = GetAliveConfig();
                if (cfg == null) return;
                cfg.Set(key, value);
                if (!string.IsNullOrEmpty(key)) lock (_sync) { _locallyModifiedKeys.Add(key); }
            }

            public ConfigReloadStatus ReloadIfChanged()
            {
                lock (_sync)
                {
                    return ReloadIfChangedLocked();
                }
            }

            private void RecordValidatedSnapshotLocked(
                string diskText,
                Dictionary<string, object> diskMap,
                bool hasVerKey,
                bool verValidInt,
                int verValue)
            {
                _lastValidatedText = diskText;
                _lastValidatedMap = diskMap;
                _hasRawConfigVersionInfo = true;
                _rawHasConfigVersionKey = hasVerKey;
                _rawConfigVersionValidInt = verValidInt;
                _rawConfigVersionValue = verValue;
                _locallyModifiedKeys.Clear();
            }

            private void ClearValidatedSnapshotLocked()
            {
                _lastValidatedText = null;
                _lastValidatedMap = null;
                _hasRawConfigVersionInfo = false;
                _locallyModifiedKeys.Clear();
            }

            private ConfigReloadStatus ReloadIfChangedLocked()
            {
                var cfg = GetAliveConfig();
                if (cfg == null) return ConfigReloadStatus.Failed;
                string path = cfg.Path;
                if (string.IsNullOrEmpty(path)) return ConfigReloadStatus.Failed;

                if (!PlatformProfile.IsDesktopWindows)
                {
                    var pathGate = GetCanonicalPathGate(path);
                    lock (pathGate)
                    {
                        if (TryRecoverMobileCommitIfPresentLocked(path) == MobileRecoveryStatus.Failed)
                        {
                            return ConfigReloadStatus.Failed;
                        }
                        return ReloadIfChangedBodyLocked(cfg, path);
                    }
                }

                // R9-H9 + R10-H7: Reconcile any leftover .mpp.tx crash journal before inspecting disk state;
                // fail closed if an existing journal is unreadable or cannot be reconciled!
                if (TryReconcileCrashTransactionIfPresent(path) == CrashTxReconcileStatus.Failed)
                {
                    return ConfigReloadStatus.Failed;
                }

                return ReloadIfChangedBodyLocked(cfg, path);
            }

            private ConfigReloadStatus ReloadIfChangedBodyLocked(ModConfig cfg, string path)
            {
                if (!File.Exists(path))
                {
                    if (_hasObservedFileOnDisk) return ConfigReloadStatus.Failed;
                    ClearValidatedSnapshotLocked();
                    _lastSyncedSdkRev = cfg.Revision;
                    return ConfigReloadStatus.Unchanged;
                }

                _hasObservedFileOnDisk = true;
                if (!TryReadTextShared(path, out string diskText))
                {
                    return ConfigReloadStatus.Failed;
                }

                if (_lastValidatedText != null && string.Equals(diskText, _lastValidatedText, StringComparison.Ordinal))
                {
                    long sdkRev = cfg.Revision;
                    if (sdkRev != _lastSyncedSdkRev)
                    {
                        // R9-M3: SDK may have loaded B while disk subsequently reverted to A.
                        // Verify cfg.All matches _lastValidatedMap before acknowledging the revision!
                        if (_lastValidatedMap != null && BusinessMapsEqual(_lastValidatedMap, cfg.All))
                        {
                            _lastSyncedSdkRev = sdkRev;
                            _adapterRev++;
                            return ConfigReloadStatus.Reloaded;
                        }

                        cfg.ReloadIfChanged();
                        long revAfterReload = cfg.Revision;
                        if (_lastValidatedMap != null && BusinessMapsEqual(_lastValidatedMap, cfg.All))
                        {
                            _lastSyncedSdkRev = revAfterReload;
                            _adapterRev++;
                            return ConfigReloadStatus.Reloaded;
                        }

                        ClearValidatedSnapshotLocked();
                        return ConfigReloadStatus.Failed;
                    }
                    return ConfigReloadStatus.Unchanged;
                }

                // R10-M6: Retry bounded stable read/reload pairs so a mid-save change between strict parse and
                // cfg.ReloadIfChanged() converges cleanly; NEVER advance revision or return Reloaded on mismatch!
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (attempt > 0)
                    {
                        if (!TryReadTextShared(path, out diskText)) return ConfigReloadStatus.Failed;
                    }

                    if (!TryDeserializeStrictJsonObject(
                        diskText,
                        out var diskMap,
                        out bool hasVerKey,
                        out bool verValidInt,
                        out int verValue))
                    {
                        return ConfigReloadStatus.Failed;
                    }

                    bool sdkReloaded = cfg.ReloadIfChanged();
                    long revAfter = cfg.Revision;
                    if (BusinessMapsEqual(diskMap, cfg.All))
                    {
                        if (sdkReloaded || revAfter != _lastSyncedSdkRev)
                        {
                            _lastSyncedSdkRev = revAfter;
                            _adapterRev++;
                            RecordValidatedSnapshotLocked(diskText, diskMap, hasVerKey, verValidInt, verValue);
                            return ConfigReloadStatus.Reloaded;
                        }
                        if (_lastValidatedText == null)
                        {
                            RecordValidatedSnapshotLocked(diskText, diskMap, hasVerKey, verValidInt, verValue);
                            return ConfigReloadStatus.Unchanged;
                        }
                        // Disk comments/formatting changed while business map stayed identical to SDK:
                        RecordValidatedSnapshotLocked(diskText, diskMap, hasVerKey, verValidInt, verValue);
                        return ConfigReloadStatus.Unchanged;
                    }
                }

                return ConfigReloadStatus.Failed;
            }

            public bool TrySaveIfRevisionMatches(
                long expectedRevision,
                bool onlyIfDirty,
                out bool revisionConflict,
                out bool reloadFailed,
                out bool externalReloadedAfterSave)
            {
                lock (_sync)
                {
                    revisionConflict = false;
                    reloadFailed = false;
                    externalReloadedAfterSave = false;

                    var cfg = GetAliveConfig();
                    string path = cfg != null ? cfg.Path : null;
                    if (cfg == null || string.IsNullOrEmpty(path))
                    {
                        reloadFailed = true;
                        return false;
                    }

                    try
                    {
                        if (expectedRevision != _adapterRev || cfg.Revision != _lastSyncedSdkRev)
                        {
                            revisionConflict = true;
                            return false;
                        }

                        if (onlyIfDirty && !cfg.IsDirty && File.Exists(path))
                        {
                            return true;
                        }

                        // Mobile (Android/iOS) runs single-process inside the app sandbox; serialize by canonical
                        // destination path, stage to unique temp files, revalidate before commit, use atomic replace
                        // with recoverable backup fallback, and leave zero sidecar clutter on success.
                        if (!PlatformProfile.IsDesktopWindows)
                        {
                            return TrySaveSimpleMobileLocked(cfg, path, out revisionConflict, out reloadFailed, out externalReloadedAfterSave);
                        }

                        if (!File.Exists(path))
                        {
                            var preRec = TryReconcileCrashTransactionIfPresent(path);
                            if (preRec == CrashTxReconcileStatus.Failed)
                            {
                                return false;
                            }
                            if (!File.Exists(path))
                            {
                                if (_hasObservedFileOnDisk)
                                {
                                    reloadFailed = true;
                                    return false;
                                }
                                if (!TryAcquireCrossProcessConfigLock(path, out var createLock))
                                {
                                    // R9-H8: Contended or lock acquisition failed — fail retryably without saving unprotected!
                                    return false;
                                }
                                using (createLock)
                                {
                                    var lockedRec = TryReconcileCrashTransactionLocked(path);
                                    if (lockedRec == CrashTxReconcileStatus.Failed) return false;
                                    if (File.Exists(path))
                                    {
                                        _hasObservedFileOnDisk = true;
                                        var st = ReloadIfChangedLocked();
                                        if (st == ConfigReloadStatus.Failed) reloadFailed = true;
                                        else revisionConflict = true;
                                        return false;
                                    }
                                    return TryCreateNewFileLocked(path, out revisionConflict, out reloadFailed, out externalReloadedAfterSave);
                                }
                            }
                        }

                        _hasObservedFileOnDisk = true;
                        if (!TryAcquireCrossProcessConfigLock(path, out var replaceLock))
                        {
                            // R9-H8: Never run replace/rollback without holding the cross-process lock!
                            return false;
                        }
                        using (replaceLock)
                        {
                            var recStatus = TryReconcileCrashTransactionLocked(path);
                            if (recStatus == CrashTxReconcileStatus.Failed)
                            {
                                // R10-H7: Prior crash journal is unreadable/unresolved — fail retryably without overwriting!
                                return false;
                            }
                            if (recStatus == CrashTxReconcileStatus.Recovered)
                            {
                                var st = ReloadIfChangedLocked();
                                if (st == ConfigReloadStatus.Failed) reloadFailed = true;
                                else revisionConflict = true;
                                return false;
                            }
                            return TryReplaceExistingFileAtomicallyLocked(path, out revisionConflict, out reloadFailed, out externalReloadedAfterSave);
                        }
                    }
                    finally
                    {
                        GC.KeepAlive(cfg);
                    }
                }
            }

            internal static string ComputeConfigMutexName(string path)
            {
                string norm = Path.GetFullPath(path).ToLowerInvariant();
                using (var sha = SHA256.Create())
                {
                    byte[] digest = sha.ComputeHash(Utf8NoBom.GetBytes(norm));
                    var sb = new StringBuilder(32);
                    for (int i = 0; i < 16 && i < digest.Length; i++) sb.Append(digest[i].ToString("x2"));
                    return "Local\\MPP_Cfg_" + sb;
                }
            }

            // IL2CPP/HybridCLR strips Assembly.GetType and System.Threading.Mutex(bool, string).
            // Never probe named mutexes on mobile; on desktop probe lazily via RuntimeAssemblyService.FindType
            // so the compiled PE emits zero System.Reflection.Assembly::GetType MemberRefs!
            private static bool _namedMutexProbed;
            private static ConstructorInfo _namedMutexCtor;
            private static MethodInfo _mutexReleaseMethod;

            private static bool EnsureNamedMutexProbed()
            {
                if (_namedMutexProbed) return _namedMutexCtor != null && _mutexReleaseMethod != null;
                if (!PlatformProfile.IsDesktopWindows)
                {
                    _namedMutexProbed = true;
                    return false;
                }
                try
                {
                    var t = RuntimeAssemblyService.FindType("System.Threading.Mutex");
                    if (t != null)
                    {
                        var ctor = t.GetConstructor(new[] { typeof(bool), typeof(string) });
                        var rel = t.GetMethod("ReleaseMutex", Type.EmptyTypes);
                        if (ctor != null && rel != null)
                        {
                            _namedMutexCtor = ctor;
                            _mutexReleaseMethod = rel;
                        }
                    }
                }
                catch { }
                _namedMutexProbed = true;
                return _namedMutexCtor != null && _mutexReleaseMethod != null;
            }

            private static bool TryAcquireCrossProcessConfigLock(string path, out IDisposable scope)
            {
                scope = null;
                int timeoutMs = Math.Max(0, TestConfigLockTimeoutMs);
                if (!TestForceFileLockFallback && EnsureNamedMutexProbed())
                {
                    WaitHandle mutex = null;
                    bool acquired = false;
                    try
                    {
                        mutex = (WaitHandle)_namedMutexCtor.Invoke(new object[] { false, ComputeConfigMutexName(path) });
                        try
                        {
                            acquired = mutex.WaitOne(timeoutMs);
                        }
                        catch (Exception ex) when (string.Equals(ex.GetType().Name, "AbandonedMutexException", StringComparison.Ordinal))
                        {
                            acquired = true;
                        }

                        if (!acquired)
                        {
                            mutex.Dispose();
                            return false;
                        }

                        scope = new MutexScope(mutex);
                        mutex = null;
                        return true;
                    }
                    catch (TargetInvocationException tie) when (tie.InnerException is PlatformNotSupportedException)
                    {
                        ReleaseAndDisposeMutexQuietly(mutex, acquired);
                        // Fall through to tested exclusive lock-file fallback on platforms lacking named mutexes.
                    }
                    catch (PlatformNotSupportedException)
                    {
                        ReleaseAndDisposeMutexQuietly(mutex, acquired);
                        // Fall through to tested exclusive lock-file fallback on platforms lacking named mutexes.
                    }
                    catch
                    {
                        ReleaseAndDisposeMutexQuietly(mutex, acquired);
                        return false;
                    }
                }

                return TryAcquireFileLockFallback(path, timeoutMs, out scope);
            }

            private static void ReleaseAndDisposeMutexQuietly(WaitHandle mutex, bool acquired)
            {
                if (mutex == null) return;
                if (acquired && _mutexReleaseMethod != null)
                {
                    try { _mutexReleaseMethod.Invoke(mutex, null); } catch { }
                }
                try { mutex.Dispose(); } catch { }
            }

            private static bool TryAcquireFileLockFallback(string path, int timeoutMs, out IDisposable scope)
            {
                scope = null;
                string lockPath = path + ".mpp.lock";
                string dir = Path.GetDirectoryName(lockPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    try { Directory.CreateDirectory(dir); } catch { return false; }
                }

                int deadline = Environment.TickCount + timeoutMs;
                while (true)
                {
                    try
                    {
                        var fs = new FileStream(
                            lockPath,
                            FileMode.OpenOrCreate,
                            FileAccess.ReadWrite,
                            FileShare.None);
                        scope = new FileLockScope(fs);
                        return true;
                    }
                    catch (IOException)
                    {
                        if (timeoutMs <= 0 || unchecked(Environment.TickCount - deadline) >= 0)
                            return false;
                        Thread.Sleep(10);
                    }
                    catch
                    {
                        return false;
                    }
                }
            }

            private sealed class FileLockScope : IDisposable
            {
                private FileStream _stream;
                public FileLockScope(FileStream stream) { _stream = stream; }
                public void Dispose()
                {
                    var s = Interlocked.Exchange(ref _stream, null);
                    if (s == null) return;
                    try { s.Dispose(); } catch { }
                }
            }

            private sealed class MutexScope : IDisposable
            {
                private WaitHandle _mutex;
                public MutexScope(WaitHandle mutex) { _mutex = mutex; }
                public void Dispose()
                {
                    var m = Interlocked.Exchange(ref _mutex, null);
                    if (m == null) return;
                    ReleaseAndDisposeMutexQuietly(m, acquired: true);
                }
            }

            private enum MobileRecoveryStatus
            {
                None,
                Recovered,
                Failed
            }

            private static bool TryWriteMobileCasJournalLocked(
                string txPath,
                string token,
                string expectedOldHash,
                string writtenHash,
                string displacedHash = "")
            {
                try
                {
                    string payload = token + "|" + expectedOldHash + "|" + writtenHash + "|" + (displacedHash ?? string.Empty);
                    string tmpTx = txPath + ".tmp";
                    TryDeleteQuietly(tmpTx);
                    File.WriteAllText(tmpTx, payload, Utf8NoBom);
                    if (File.Exists(txPath))
                    {
                        TryDeleteQuietly(txPath);
                    }
                    File.Move(tmpTx, txPath);
                    return File.Exists(txPath);
                }
                catch
                {
                    return false;
                }
            }

            private static bool TryParseMobileCasJournal(
                string txPath,
                out string token,
                out string expectedOldHash,
                out string writtenHash,
                out string displacedHash)
            {
                token = null;
                expectedOldHash = null;
                writtenHash = null;
                displacedHash = string.Empty;
                if (!TryReadTextShared(txPath, out string text) || string.IsNullOrWhiteSpace(text))
                    return false;
                string[] parts = text.Trim().Split('|');
                if ((parts.Length != 3 && parts.Length != 4) ||
                    string.IsNullOrEmpty(parts[0]) ||
                    string.IsNullOrEmpty(parts[1]) ||
                    string.IsNullOrEmpty(parts[2]))
                {
                    return false;
                }
                token = parts[0];
                expectedOldHash = parts[1];
                writtenHash = parts[2];
                displacedHash = parts.Length == 4 ? parts[3] : string.Empty;
                return true;
            }

            private static bool TryPromoteMobileArtifactLocked(string srcPath, string destPath, string discardPath)
            {
                if (!File.Exists(srcPath)) return false;
                try
                {
                    if (!File.Exists(destPath))
                    {
                        File.Move(srcPath, destPath);
                        return File.Exists(destPath);
                    }
                    TryDeleteQuietly(discardPath);
                    if (!TestMobileForceFallbackMove)
                    {
                        File.Replace(srcPath, destPath, discardPath, ignoreMetadataErrors: true);
                    }
                    else
                    {
                        File.Move(destPath, discardPath);
                        File.Move(srcPath, destPath);
                    }
                    TryDeleteQuietly(discardPath);
                    return File.Exists(destPath);
                }
                catch
                {
                    if (!File.Exists(destPath) && File.Exists(srcPath))
                    {
                        try { File.Move(srcPath, destPath); return File.Exists(destPath); } catch { }
                    }
                    if (!File.Exists(destPath) && File.Exists(discardPath))
                    {
                        try { File.Move(discardPath, destPath); } catch { }
                    }
                    return false;
                }
            }

            private static MobileRecoveryStatus TryRecoverMobileCommitIfPresentLocked(string path)
            {
                if (string.IsNullOrEmpty(path)) return MobileRecoveryStatus.None;
                string dir = Path.GetDirectoryName(path);
                string fileName = Path.GetFileName(path);
                if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(fileName) || !Directory.Exists(dir))
                    return MobileRecoveryStatus.None;

                string mobileTx = path + ".mpp.mobile.tx";
                string mobileBak = path + ".mpp.mobile.bak";
                string recPrefix = fileName + ".mpp.rec.";
                string rbPrefix = fileName + ".mpp.rb.";
                string stagePrefix = fileName + ".mpp.stage.";

                try
                {
                    // Reconcile an interrupted primary File.Replace or B2 rollback journal BEFORE cleaning backups so
                    // an external edit B (displaced into .mpp.rec.<token>) or B2 (.mpp.rb.<token>) is NEVER destroyed!
                    if (File.Exists(mobileTx))
                    {
                        if (!TryParseMobileCasJournal(mobileTx, out string txToken, out string expectedOldHash, out string writtenHash, out string displacedHash))
                            return MobileRecoveryStatus.Failed;

                        string txBak = path + ".mpp.rec." + txToken;
                        string txRb = path + ".mpp.rb." + txToken;
                        string txDiscard = path + ".mpp.txd." + txToken;
                        bool recoveredFromTx = false;

                        if (File.Exists(txRb))
                        {
                            if (!TryReadTextShared(txRb, out string rbText))
                                return MobileRecoveryStatus.Failed;
                            string rbHash = ComputeSha256Hex(rbText);
                            if (!string.Equals(rbHash, writtenHash, StringComparison.Ordinal))
                            {
                                bool liveIsNewerExternal = false;
                                if (File.Exists(path) &&
                                    TryReadTextShared(path, out string curLiveText) &&
                                    TryDeserializeStrictJsonObject(curLiveText, out _, out _, out _, out _))
                                {
                                    string curLiveHash = ComputeSha256Hex(curLiveText);
                                    bool isKnownOlderState =
                                        string.Equals(curLiveHash, writtenHash, StringComparison.Ordinal) ||
                                        string.Equals(curLiveHash, expectedOldHash, StringComparison.Ordinal) ||
                                        (!string.IsNullOrEmpty(displacedHash) && string.Equals(curLiveHash, displacedHash, StringComparison.Ordinal));
                                    liveIsNewerExternal = !isKnownOlderState;
                                }
                                if (!liveIsNewerExternal)
                                {
                                    if (!TryDeserializeStrictJsonObject(rbText, out _, out _, out _, out _) ||
                                        !TryPromoteMobileArtifactLocked(txRb, path, txDiscard))
                                    {
                                        return MobileRecoveryStatus.Failed;
                                    }
                                    recoveredFromTx = true;
                                }
                            }
                            TryDeleteQuietly(txRb);
                        }
                        else if (File.Exists(txBak))
                        {
                            if (!TryReadTextShared(txBak, out string bakText))
                                return MobileRecoveryStatus.Failed;
                            string bakHash = ComputeSha256Hex(bakText);
                            if (!string.Equals(bakHash, expectedOldHash, StringComparison.Ordinal))
                            {
                                // Displaced backup holds an external edit B that raced right before File.Replace!
                                bool liveAlreadyReplacedWritten =
                                    File.Exists(path) &&
                                    TryReadTextShared(path, out string curLiveText) &&
                                    !string.Equals(ComputeSha256Hex(curLiveText), writtenHash, StringComparison.Ordinal) &&
                                    TryDeserializeStrictJsonObject(curLiveText, out _, out _, out _, out _);
                                if (!liveAlreadyReplacedWritten)
                                {
                                    if (!TryPromoteMobileArtifactLocked(txBak, path, txDiscard))
                                        return MobileRecoveryStatus.Failed;
                                    recoveredFromTx = true;
                                }
                                TryDeleteQuietly(txBak);
                            }
                            else
                            {
                                // CAS succeeded before crash: restore backup only if live path is missing.
                                if (!File.Exists(path))
                                {
                                    if (!TryPromoteMobileArtifactLocked(txBak, path, txDiscard))
                                        return MobileRecoveryStatus.Failed;
                                    recoveredFromTx = true;
                                }
                                else if (!TryReadTextShared(path, out string curLiveText) ||
                                         !TryDeserializeStrictJsonObject(curLiveText, out _, out _, out _, out _))
                                {
                                    return MobileRecoveryStatus.Failed;
                                }
                                TryDeleteQuietly(txBak);
                            }
                        }
                        else if (File.Exists(path))
                        {
                            if (!TryReadTextShared(path, out string curLiveText) ||
                                !TryDeserializeStrictJsonObject(curLiveText, out _, out _, out _, out _))
                            {
                                return MobileRecoveryStatus.Failed;
                            }
                        }

                        TryDeleteQuietly(mobileTx);
                        TryDeleteQuietly(txDiscard);
                        if (recoveredFromTx)
                        {
                            TryDeleteQuietly(mobileBak);
                            string[] stagesAfterTx = Directory.GetFiles(dir, stagePrefix + "*");
                            for (int i = 0; i < stagesAfterTx.Length; i++) TryDeleteQuietly(stagesAfterTx[i]);
                            return MobileRecoveryStatus.Recovered;
                        }
                    }

                    // Retain any unresolved .mpp.rb.* rollback artifacts that lack a journal (fail closed instead of deleting!).
                    string[] orphanRbFiles = Directory.GetFiles(dir, rbPrefix + "*");
                    if (orphanRbFiles.Length > 0)
                    {
                        return MobileRecoveryStatus.Failed;
                    }

                    bool hasMobileBak = File.Exists(mobileBak);
                    string[] recFiles = Directory.GetFiles(dir, recPrefix + "*");
                    bool hasAnyBackup = hasMobileBak || recFiles.Length > 0;

                    if (!File.Exists(path))
                    {
                        if (!hasAnyBackup)
                        {
                            string[] strayStages = Directory.GetFiles(dir, stagePrefix + "*");
                            for (int i = 0; i < strayStages.Length; i++) TryDeleteQuietly(strayStages[i]);
                            return MobileRecoveryStatus.None;
                        }

                        // Recover a verified live backup; never promote unverified .mpp.stage.* files.
                        // Fail closed whenever backup artifacts exist but cannot be validated/restored!
                        string chosenBackup = null;
                        if (hasMobileBak && TryReadTextShared(mobileBak, out string bakText) &&
                            TryDeserializeStrictJsonObject(bakText, out _, out _, out _, out _))
                        {
                            chosenBackup = mobileBak;
                        }
                        if (chosenBackup == null && recFiles.Length > 0)
                        {
                            Array.Sort(recFiles, (a, b) => File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)));
                            for (int i = 0; i < recFiles.Length; i++)
                            {
                                string rf = recFiles[i];
                                if (TryReadTextShared(rf, out string recText) &&
                                    TryDeserializeStrictJsonObject(recText, out _, out _, out _, out _))
                                {
                                    chosenBackup = rf;
                                    break;
                                }
                            }
                        }

                        if (chosenBackup == null)
                        {
                            return MobileRecoveryStatus.Failed;
                        }

                        File.Move(chosenBackup, path);
                        if (!File.Exists(path) ||
                            !TryReadTextShared(path, out string restoredText) ||
                            !TryDeserializeStrictJsonObject(restoredText, out _, out _, out _, out _))
                        {
                            return MobileRecoveryStatus.Failed;
                        }

                        TryDeleteQuietly(mobileBak);
                        for (int i = 0; i < recFiles.Length; i++) TryDeleteQuietly(recFiles[i]);
                        string[] stageFilesAfterRec = Directory.GetFiles(dir, stagePrefix + "*");
                        for (int i = 0; i < stageFilesAfterRec.Length; i++) TryDeleteQuietly(stageFilesAfterRec[i]);
                        return MobileRecoveryStatus.Recovered;
                    }

                    if (!hasAnyBackup)
                    {
                        string[] strayStages = Directory.GetFiles(dir, stagePrefix + "*");
                        for (int i = 0; i < strayStages.Length; i++) TryDeleteQuietly(strayStages[i]);
                        return MobileRecoveryStatus.None;
                    }

                    // Destination exists alongside recovery backup(s): strictly validate destination JSON BEFORE
                    // deleting any backup so a truncated/corrupt live file NEVER destroys the last valid backup!
                    if (!TryReadTextShared(path, out string liveText) ||
                        !TryDeserializeStrictJsonObject(liveText, out _, out _, out _, out _))
                    {
                        return MobileRecoveryStatus.Failed;
                    }

                    TryDeleteQuietly(mobileBak);
                    for (int i = 0; i < recFiles.Length; i++) TryDeleteQuietly(recFiles[i]);
                    string[] stageFiles = Directory.GetFiles(dir, stagePrefix + "*");
                    for (int i = 0; i < stageFiles.Length; i++) TryDeleteQuietly(stageFiles[i]);
                    return MobileRecoveryStatus.None;
                }
                catch
                {
                    return MobileRecoveryStatus.Failed;
                }
            }

            private bool RestoreDisplacedMobileBackupLocked(
                ModConfig cfg,
                string path,
                string token,
                string expectedOldHash,
                string writtenHash,
                string displacedBackupPath,
                string writtenJson,
                string rollbackTmpPath,
                string mobileTxPath,
                out bool revisionConflict,
                out bool reloadFailed)
            {
                revisionConflict = false;
                reloadFailed = false;
                try
                {
                    if (File.Exists(path) &&
                        TryReadTextShared(path, out string currentLiveText) &&
                        !string.Equals(currentLiveText, writtenJson, StringComparison.Ordinal))
                    {
                        // An even newer external edit already replaced our writtenJson on disk: preserve it!
                        TryDeleteQuietly(displacedBackupPath);
                        TryDeleteQuietly(mobileTxPath);
                    }
                    else if (File.Exists(displacedBackupPath))
                    {
                        if (!File.Exists(path))
                        {
                            File.Move(displacedBackupPath, path);
                            TryDeleteQuietly(mobileTxPath);
                        }
                        else
                        {
                            if (TryReadTextShared(displacedBackupPath, out string displacedB1Text))
                            {
                                TryWriteMobileCasJournalLocked(mobileTxPath, token, expectedOldHash, writtenHash, ComputeSha256Hex(displacedB1Text));
                            }
                            TestMobileHookBeforeRollbackReplace?.Invoke(path);
                            bool restoredByReplace = false;
                            if (!TestMobileForceFallbackMove)
                            {
                                try
                                {
                                    TryDeleteQuietly(rollbackTmpPath);
                                    File.Replace(displacedBackupPath, path, rollbackTmpPath, ignoreMetadataErrors: true);
                                    restoredByReplace = true;
                                }
                                catch
                                {
                                    if (!File.Exists(path) && File.Exists(displacedBackupPath))
                                    {
                                        File.Move(displacedBackupPath, path);
                                        restoredByReplace = true;
                                    }
                                }
                            }
                            if (!restoredByReplace)
                            {
                                TryDeleteQuietly(rollbackTmpPath);
                                File.Move(path, rollbackTmpPath);
                                File.Move(displacedBackupPath, path);
                            }

                            // If an even newer external edit B2 landed right before rollback, promote B2!
                            // Retain rollbackTmpPath + mobileTxPath and fail closed (reloadFailed=true) whenever B2
                            // cannot be positively read or promoted onto path — NEVER delete an unpromoted external edit!
                            if (File.Exists(rollbackTmpPath))
                            {
                                if (!TryReadTextShared(rollbackTmpPath, out string rbText))
                                {
                                    ClearValidatedSnapshotLocked();
                                    reloadFailed = true;
                                    return false;
                                }
                                if (string.Equals(rbText, writtenJson, StringComparison.Ordinal))
                                {
                                    TryDeleteQuietly(rollbackTmpPath);
                                    TryDeleteQuietly(mobileTxPath);
                                }
                                else if (TryDeserializeStrictJsonObject(rbText, out _, out _, out _, out _))
                                {
                                    bool promotedB2 = false;
                                    string tmpDiscard = rollbackTmpPath + ".old";
                                    try
                                    {
                                        TestMobileHookBeforeB2Promote?.Invoke(rollbackTmpPath);
                                        TryDeleteQuietly(tmpDiscard);
                                        if (!TestMobileForceFallbackMove)
                                        {
                                            File.Replace(rollbackTmpPath, path, tmpDiscard, ignoreMetadataErrors: true);
                                        }
                                        else
                                        {
                                            File.Move(path, tmpDiscard);
                                            File.Move(rollbackTmpPath, path);
                                        }
                                        TryDeleteQuietly(tmpDiscard);
                                        promotedB2 = File.Exists(path);
                                    }
                                    catch
                                    {
                                        if (!File.Exists(path) && File.Exists(rollbackTmpPath))
                                        {
                                            try
                                            {
                                                File.Move(rollbackTmpPath, path);
                                                promotedB2 = File.Exists(path);
                                            }
                                            catch { }
                                        }
                                    }
                                    if (!promotedB2)
                                    {
                                        ClearValidatedSnapshotLocked();
                                        reloadFailed = true;
                                        return false;
                                    }
                                    TryDeleteQuietly(rollbackTmpPath);
                                    TryDeleteQuietly(mobileTxPath);
                                }
                                else
                                {
                                    // Unrecognized non-plugin external payload displaced into rollbackTmpPath:
                                    // preserve it and fail closed instead of deleting!
                                    ClearValidatedSnapshotLocked();
                                    reloadFailed = true;
                                    return false;
                                }
                            }
                            else
                            {
                                TryDeleteQuietly(mobileTxPath);
                            }
                        }
                    }

                    var st = ReloadIfChangedBodyLocked(cfg, path);
                    if (st == ConfigReloadStatus.Failed) reloadFailed = true;
                    else revisionConflict = true;
                    return false;
                }
                catch
                {
                    if (!File.Exists(path) && File.Exists(displacedBackupPath))
                    {
                        try { File.Move(displacedBackupPath, path); } catch { }
                    }
                    ClearValidatedSnapshotLocked();
                    reloadFailed = true;
                    return false;
                }
            }

            private bool TrySaveSimpleMobileLocked(
                ModConfig cfg,
                string path,
                out bool revisionConflict,
                out bool reloadFailed,
                out bool externalReloadedAfterSave)
            {
                revisionConflict = false;
                reloadFailed = false;
                externalReloadedAfterSave = false;

                var pathGate = GetCanonicalPathGate(path);
                lock (pathGate)
                {
                    var recStatus = TryRecoverMobileCommitIfPresentLocked(path);
                    if (recStatus == MobileRecoveryStatus.Failed)
                    {
                        reloadFailed = true;
                        return false;
                    }
                    if (recStatus == MobileRecoveryStatus.Recovered)
                    {
                        var recReload = ReloadIfChangedBodyLocked(cfg, path);
                        if (recReload == ConfigReloadStatus.Failed) reloadFailed = true;
                        else revisionConflict = true;
                        return false;
                    }

                    string token = Guid.NewGuid().ToString("N");
                    string stagePath = path + ".mpp.stage." + token;
                    string backupPath = path + ".mpp.rec." + token;
                    string rollbackTmpPath = path + ".mpp.rb." + token;
                    string mobileTxPath = path + ".mpp.mobile.tx";
                    string recoveryPath = path + ".mpp.mobile.bak";
                    string writtenJsonForCleanup = null;
                    bool movedLiveToRecovery = false;
                    try
                    {
                        bool existed = File.Exists(path);
                        if (!existed && _hasObservedFileOnDisk)
                        {
                            reloadFailed = true;
                            return false;
                        }
                        if (existed)
                        {
                            if (_lastValidatedText == null || _lastValidatedMap == null)
                            {
                                var pre = ReloadIfChangedBodyLocked(cfg, path);
                                if (pre == ConfigReloadStatus.Failed) { reloadFailed = true; return false; }
                                if (pre == ConfigReloadStatus.Reloaded) { revisionConflict = true; return false; }
                                if (_lastValidatedText == null || _lastValidatedMap == null) { reloadFailed = true; return false; }
                            }
                            if (!TryReadTextShared(path, out string currentDiskText))
                            {
                                reloadFailed = true;
                                return false;
                            }
                            if (!string.Equals(currentDiskText, _lastValidatedText, StringComparison.Ordinal))
                            {
                                var st = ReloadIfChangedBodyLocked(cfg, path);
                                if (st == ConfigReloadStatus.Failed) reloadFailed = true;
                                else revisionConflict = true;
                                return false;
                            }
                        }

                        string dir = Path.GetDirectoryName(path);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                        string writtenJson = BuildSerializedJson(cfg, existed ? _lastValidatedMap : null, _mergeDefaultDocsOnNextSave, out var writtenBusiness);
                        writtenJsonForCleanup = writtenJson;
                        TryDeleteQuietly(stagePath);
                        File.WriteAllText(stagePath, writtenJson, Utf8NoBom);
                        TestMobileHookAfterStageWriteBeforeVerify?.Invoke(stagePath);

                        // Verify staged file was completely flushed and readable before touching the live config.
                        if (!File.Exists(stagePath) || !string.Equals(File.ReadAllText(stagePath, Encoding.UTF8), writtenJson, StringComparison.Ordinal))
                        {
                            TryDeleteQuietly(stagePath);
                            return false;
                        }

                        TestMobileHookBeforeCommit?.Invoke(path);

                        // Revalidate live destination immediately before commit so concurrent edits arriving
                        // during serialization or staging are NEVER silently overwritten.
                        if (existed)
                        {
                            if (!TryReadTextShared(path, out string preCommitDiskText))
                            {
                                TryDeleteQuietly(stagePath);
                                reloadFailed = true;
                                return false;
                            }
                            if (!string.Equals(preCommitDiskText, _lastValidatedText, StringComparison.Ordinal))
                            {
                                TryDeleteQuietly(stagePath);
                                var st = ReloadIfChangedBodyLocked(cfg, path);
                                if (st == ConfigReloadStatus.Failed) reloadFailed = true;
                                else revisionConflict = true;
                                return false;
                            }
                        }
                        else if (File.Exists(path))
                        {
                            TryDeleteQuietly(stagePath);
                            _hasObservedFileOnDisk = true;
                            var st = ReloadIfChangedBodyLocked(cfg, path);
                            if (st == ConfigReloadStatus.Failed) reloadFailed = true;
                            else revisionConflict = true;
                            return false;
                        }

                        TestMobileHookAfterPreCommitCheckBeforeReplace?.Invoke(path);

                        if (!existed)
                        {
                            File.Move(stagePath, path);
                        }
                        else
                        {
                            bool replaced = false;
                            if (!TestMobileForceFallbackMove)
                            {
                                string expectedOldHash = ComputeSha256Hex(_lastValidatedText);
                                string writtenHash = ComputeSha256Hex(writtenJson);
                                bool journalWritten = TryWriteMobileCasJournalLocked(mobileTxPath, token, expectedOldHash, writtenHash);
                                if (journalWritten)
                                {
                                    try
                                    {
                                        TryDeleteQuietly(backupPath);
                                        File.Replace(stagePath, path, backupPath, ignoreMetadataErrors: true);
                                        replaced = true;
                                    }
                                    catch
                                    {
                                        if (!File.Exists(path) && File.Exists(backupPath))
                                        {
                                            try { File.Move(backupPath, path); } catch { }
                                            TryDeleteQuietly(mobileTxPath);
                                            TryDeleteQuietly(stagePath);
                                            return false;
                                        }
                                        TryDeleteQuietly(backupPath);
                                        TryDeleteQuietly(mobileTxPath);
                                        if (!File.Exists(path) || !File.Exists(stagePath))
                                            throw;
                                    }
                                }

                                if (replaced)
                                {
                                    // CAS check on displaced backup: if an external edit landed after pre-commit read,
                                    // restore the displaced external version instead of silently deleting it!
                                    bool bakReadOk = TryReadTextShared(backupPath, out string displacedText);
                                    if (!bakReadOk || !string.Equals(displacedText, _lastValidatedText, StringComparison.Ordinal))
                                    {
                                        return RestoreDisplacedMobileBackupLocked(
                                            cfg, path, token, expectedOldHash, writtenHash, backupPath, writtenJson, rollbackTmpPath, mobileTxPath,
                                            out revisionConflict, out reloadFailed);
                                    }
                                    TryDeleteQuietly(backupPath);
                                    TryDeleteQuietly(mobileTxPath);
                                }
                            }

                            if (!replaced)
                            {
                                // Explicit recoverable fallback when File.Replace is unavailable on mobile FUSE:
                                // move live config to recoveryPath, CAS-verify its exact contents BEFORE publishing stagePath,
                                // then promote verified stagePath and clean up recoveryPath.
                                TryDeleteQuietly(recoveryPath);
                                File.Move(path, recoveryPath);
                                movedLiveToRecovery = true;

                                bool recReadOk = TryReadTextShared(recoveryPath, out string displacedText);
                                if (!recReadOk || !string.Equals(displacedText, _lastValidatedText, StringComparison.Ordinal))
                                {
                                    TryDeleteQuietly(stagePath);
                                    if (!File.Exists(path))
                                    {
                                        File.Move(recoveryPath, path);
                                        movedLiveToRecovery = false;
                                    }
                                    var st = ReloadIfChangedBodyLocked(cfg, path);
                                    if (st == ConfigReloadStatus.Failed) reloadFailed = true;
                                    else revisionConflict = true;
                                    return false;
                                }

                                File.Move(stagePath, path);
                                TryDeleteQuietly(recoveryPath);
                                movedLiveToRecovery = false;
                            }
                        }

                        _hasObservedFileOnDisk = true;
                        _mergeDefaultDocsOnNextSave = false;
                        SyncSdkAfterWriteLocked(cfg, writtenJson, writtenBusiness, out externalReloadedAfterSave);
                        return true;
                    }
                    catch
                    {
                        try
                        {
                            // Never promote an unverified staging file; only restore the prior live config backup!
                            if (!File.Exists(path))
                            {
                                if (movedLiveToRecovery && File.Exists(recoveryPath))
                                {
                                    File.Move(recoveryPath, path);
                                }
                                else if (File.Exists(backupPath))
                                {
                                    File.Move(backupPath, path);
                                }
                            }
                            if (File.Exists(path) &&
                                !File.Exists(mobileTxPath) &&
                                TryReadTextShared(path, out string checkLive) &&
                                TryDeserializeStrictJsonObject(checkLive, out _, out _, out _, out _))
                            {
                                TryDeleteQuietly(recoveryPath);
                                TryDeleteQuietly(backupPath);
                            }
                            if (File.Exists(rollbackTmpPath) &&
                                writtenJsonForCleanup != null &&
                                TryReadTextShared(rollbackTmpPath, out string rbCleanupText) &&
                                string.Equals(rbCleanupText, writtenJsonForCleanup, StringComparison.Ordinal))
                            {
                                TryDeleteQuietly(rollbackTmpPath);
                            }
                            TryDeleteQuietly(stagePath);
                        }
                        catch { }
                        return false;
                    }
                }
            }

            private bool TryCreateNewFileLocked(
                string path,
                out bool revisionConflict,
                out bool reloadFailed,
                out bool externalReloadedAfterSave)
            {
                revisionConflict = false;
                reloadFailed = false;
                externalReloadedAfterSave = false;
                string tmpPath = null;
                try
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                    string json = BuildSerializedJson(null, _mergeDefaultDocsOnNextSave, out var writtenBusiness);
                    byte[] bytes = Utf8NoBom.GetBytes(json);

                    // R8-L1: Stage and flush into a private temp file first, then atomically publish
                    // via no-overwrite File.Move so readers never observe a half-written first-time file.
                    tmpPath = path + ".mpp." + Guid.NewGuid().ToString("N") + ".tmp";
                    using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        fs.Write(bytes, 0, bytes.Length);
                        fs.Flush();
                    }

                    File.Move(tmpPath, path);
                    tmpPath = null;

                    _hasObservedFileOnDisk = true;
                    _mergeDefaultDocsOnNextSave = false;
                    SyncSdkAfterWriteLocked(json, writtenBusiness, out externalReloadedAfterSave);
                    return true;
                }
                catch (IOException)
                {
                    TryDeleteQuietly(tmpPath);
                    if (File.Exists(path))
                    {
                        _hasObservedFileOnDisk = true;
                        var status = ReloadIfChangedLocked();
                        if (status == ConfigReloadStatus.Failed) reloadFailed = true;
                        else revisionConflict = true;
                        return false;
                    }
                    return false;
                }
                catch
                {
                    TryDeleteQuietly(tmpPath);
                    return false;
                }
            }

            private static void TryDeleteQuietly(string filePath)
            {
                if (string.IsNullOrEmpty(filePath)) return;
                try { if (File.Exists(filePath)) File.Delete(filePath); } catch { }
            }

            private bool TryReplaceExistingFileAtomicallyLocked(
                string path,
                out bool revisionConflict,
                out bool reloadFailed,
                out bool externalReloadedAfterSave)
            {
                revisionConflict = false;
                reloadFailed = false;
                externalReloadedAfterSave = false;

                if (_lastValidatedText == null || _lastValidatedMap == null)
                {
                    var pre = ReloadIfChangedLocked();
                    if (pre == ConfigReloadStatus.Failed) { reloadFailed = true; return false; }
                    if (pre == ConfigReloadStatus.Reloaded) { revisionConflict = true; return false; }
                    if (_lastValidatedText == null || _lastValidatedMap == null) { reloadFailed = true; return false; }
                }

                string token = Guid.NewGuid().ToString("N");
                string tmpPath = path + ".mpp." + token + ".tmp";
                string bakPath = path + ".mpp." + token + ".bak";
                string rbPath = path + ".mpp." + token + ".rb.bak";
                string rb2Path = path + ".mpp." + token + ".rb2.bak";
                string txPath = path + ".mpp.tx";
                string writtenJson = BuildSerializedJson(_lastValidatedMap, _mergeDefaultDocsOnNextSave, out var writtenBusiness);
                byte[] bytes = Utf8NoBom.GetBytes(writtenJson);
                string expectedOldHash = ComputeSha256Hex(_lastValidatedText);
                string writtenHash = ComputeSha256Hex(writtenJson);
                bool txSettled = false;

                try
                {
                    // Stage and flush the complete replacement file in the same directory first;
                    // the live config.json is never truncated or overwritten in-place.
                    using (var tmpFs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        tmpFs.Write(bytes, 0, bytes.Length);
                        tmpFs.Flush();
                    }

                    // R10-H7: Require a flushed crash journal BEFORE executing the destructive File.Replace!
                    if (!TryWriteCrashTxJournal(txPath, token, "primary", expectedOldHash, writtenHash, string.Empty, string.Empty))
                    {
                        TryDeleteQuietly(tmpPath);
                        return false;
                    }
                    File.Replace(tmpPath, path, bakPath, ignoreMetadataErrors: true);
                }
                catch (FileNotFoundException)
                {
                    TryRecoverAfterReplaceFailure(path, tmpPath, bakPath);
                    if (File.Exists(path) && !File.Exists(bakPath)) TryDeleteQuietly(txPath);
                    reloadFailed = true;
                    return false;
                }
                catch (IOException)
                {
                    TryRecoverAfterReplaceFailure(path, tmpPath, bakPath);
                    if (File.Exists(path) && !File.Exists(bakPath)) TryDeleteQuietly(txPath);
                    reloadFailed = true;
                    return false;
                }
                catch (UnauthorizedAccessException)
                {
                    TryRecoverAfterReplaceFailure(path, tmpPath, bakPath);
                    if (File.Exists(path) && !File.Exists(bakPath)) TryDeleteQuietly(txPath);
                    reloadFailed = true;
                    return false;
                }
                catch
                {
                    TryRecoverAfterReplaceFailure(path, tmpPath, bakPath);
                    if (File.Exists(path) && !File.Exists(bakPath)) TryDeleteQuietly(txPath);
                    return false;
                }

                // Atomic CAS verification: File.Replace atomically moved whatever occupied `path` at the
                // exact moment of replacement into `bakPath`. Verify it matches `_lastValidatedText`!
                var hook = TestHookAfterPrimaryReplaceBeforeRollback;
                if (hook != null) hook(path);

                bool bakReadOk = TryReadTextShared(bakPath, out string evictedText);
                if (bakReadOk && string.Equals(evictedText, _lastValidatedText, StringComparison.Ordinal))
                {
                    TryDeleteQuietly(bakPath);
                    TryDeleteQuietly(txPath);
                    _mergeDefaultDocsOnNextSave = false;
                    SyncSdkAfterWriteLocked(writtenJson, writtenBusiness, out externalReloadedAfterSave);
                    return true;
                }

                // R8-H7 + R9-H9 + R10-H6: Non-destructive rollback recording each phase & backup hash in .mpp.tx
                // so a crash at ANY point (including after phase 1 displaces E2 into .rb.bak) recovers the newest edit!
                string evictedHash = bakReadOk ? ComputeSha256Hex(evictedText) : string.Empty;
                string restoredText = evictedText;
                bool restoredReadOk = bakReadOk;
                if (File.Exists(bakPath))
                {
                    TryWriteCrashTxJournal(txPath, token, "rb1", expectedOldHash, writtenHash, evictedHash, string.Empty);
                    // Phase 1: restore E1 (`bakPath`) onto `path`, capturing current `path` in `rbPath`.
                    try
                    {
                        ExecuteRollbackReplace(bakPath, path, rbPath);
                    }
                    catch
                    {
                        // Phase 1 error-1177 recovery: NEVER restore our failed writtenJson before an external edit!
                        bool rbIsNewerExternal =
                            TryReadTextShared(rbPath, out string rbSnap) &&
                            !string.Equals(rbSnap, writtenJson, StringComparison.Ordinal);
                        TryRestoreMissingPublicPath(
                            path,
                            rbIsNewerExternal ? rbPath : bakPath,
                            rbIsNewerExternal ? bakPath : rbPath);
                        if (File.Exists(path) && !File.Exists(bakPath) && !File.Exists(rbPath))
                            TryDeleteQuietly(txPath);
                        reloadFailed = true;
                        ClearValidatedSnapshotLocked();
                        return false;
                    }

                    bool rbReadOk = TryReadTextShared(rbPath, out string displacedDuringRollback);
                    if (rbReadOk && string.Equals(displacedDuringRollback, writtenJson, StringComparison.Ordinal))
                    {
                        // Clean rollback: our own writtenJson was displaced; E1 is now live at `path`.
                        TryDeleteQuietly(rbPath);
                        txSettled = true;
                    }
                    else if (File.Exists(rbPath))
                    {
                        string rbHash = rbReadOk ? ComputeSha256Hex(displacedDuringRollback) : string.Empty;
                        TryWriteCrashTxJournal(txPath, token, "rb2", expectedOldHash, writtenHash, evictedHash, rbHash);
                        // Phase 2: a newer external edit E2 arrived after primary replace! Restore E2 (`rbPath`)
                        // onto `path`, preserving whatever is displaced in `rb2Path` with its own 1177 recovery.
                        try
                        {
                            ExecuteRollbackReplace(rbPath, path, rb2Path);
                        }
                        catch
                        {
                            bool rb2IsNewerExternal =
                                TryReadTextShared(rb2Path, out string rb2Snap) &&
                                !string.Equals(rb2Snap, evictedText, StringComparison.Ordinal) &&
                                !string.Equals(rb2Snap, writtenJson, StringComparison.Ordinal);
                            TryRestoreMissingPublicPath(
                                path,
                                rb2IsNewerExternal ? rb2Path : rbPath,
                                rb2IsNewerExternal ? rbPath : rb2Path);
                            reloadFailed = true;
                            ClearValidatedSnapshotLocked();
                            return false;
                        }

                        bool rb2ReadOk = TryReadTextShared(rb2Path, out string displacedByE2);
                        if (rb2ReadOk && string.Equals(displacedByE2, evictedText, StringComparison.Ordinal))
                        {
                            TryDeleteQuietly(rb2Path);
                            restoredText = displacedDuringRollback;
                            restoredReadOk = rbReadOk;
                            txSettled = true;
                        }
                        else
                        {
                            // A third concurrent edit intervened; leave rb2Path & journal intact for recovery and fail closed.
                            reloadFailed = true;
                            ClearValidatedSnapshotLocked();
                            return false;
                        }
                    }
                    else
                    {
                        txSettled = true;
                    }
                }
                else
                {
                    txSettled = File.Exists(path);
                }

                if (txSettled) TryDeleteQuietly(txPath);

                if (!restoredReadOk || !TryDeserializeStrictJsonObject(
                    restoredText,
                    out var evictedMap,
                    out bool evHasVer,
                    out bool evVerValid,
                    out int evVerVal))
                {
                    ClearValidatedSnapshotLocked();
                    reloadFailed = true;
                    return false;
                }

                var cfg = GetAliveConfig();
                if (cfg == null)
                {
                    ClearValidatedSnapshotLocked();
                    reloadFailed = true;
                    return false;
                }
                cfg.ReloadIfChanged();
                _lastSyncedSdkRev = cfg.Revision;
                _adapterRev++;
                if (BusinessMapsEqual(evictedMap, cfg.All))
                {
                    RecordValidatedSnapshotLocked(restoredText, evictedMap, evHasVer, evVerValid, evVerVal);
                }
                else
                {
                    ClearValidatedSnapshotLocked();
                }
                revisionConflict = true;
                return false;
            }

            private static void ExecuteRollbackReplace(string sourcePath, string destPath, string backupPath)
            {
                var overrideHook = TestHookRollbackReplaceOverride;
                if (overrideHook != null)
                {
                    overrideHook(sourcePath, destPath, backupPath);
                    return;
                }
                File.Replace(sourcePath, destPath, backupPath, ignoreMetadataErrors: true);
            }

            private static void TryRestoreMissingPublicPath(string publicPath, string primaryCandidate, string fallbackCandidate)
            {
                try
                {
                    if (!File.Exists(publicPath) && !string.IsNullOrEmpty(primaryCandidate) && File.Exists(primaryCandidate))
                    {
                        File.Move(primaryCandidate, publicPath);
                    }
                }
                catch { }
                try
                {
                    if (!File.Exists(publicPath) && !string.IsNullOrEmpty(fallbackCandidate) && File.Exists(fallbackCandidate))
                    {
                        File.Move(fallbackCandidate, publicPath);
                    }
                }
                catch { }
            }

            private static string ComputeSha256Hex(string text)
            {
                using (var sha = SHA256.Create())
                {
                    byte[] hash = sha.ComputeHash(Utf8NoBom.GetBytes(text ?? string.Empty));
                    var sb = new StringBuilder(64);
                    for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                    return sb.ToString();
                }
            }

            private enum CrashTxReconcileStatus
            {
                None = 0,
                Recovered = 1,
                Failed = 2
            }

            private static bool TryWriteCrashTxJournal(
                string txPath,
                string token,
                string phase,
                string expectedOldHash,
                string writtenHash,
                string evictedHash,
                string rbDisplacedHash)
            {
                try
                {
                    string payload =
                        "v2\n" +
                        (token ?? string.Empty) + "\n" +
                        (phase ?? string.Empty) + "\n" +
                        (expectedOldHash ?? string.Empty) + "\n" +
                        (writtenHash ?? string.Empty) + "\n" +
                        (evictedHash ?? string.Empty) + "\n" +
                        (rbDisplacedHash ?? string.Empty) + "\n";
                    byte[] data = Utf8NoBom.GetBytes(payload);
                    using (var fs = new FileStream(txPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        fs.Write(data, 0, data.Length);
                        fs.Flush();
                    }
                    return true;
                }
                catch
                {
                    return false;
                }
            }

            private static CrashTxReconcileStatus TryReconcileCrashTransactionIfPresent(string path)
            {
                string txPath = path + ".mpp.tx";
                if (!File.Exists(txPath)) return CrashTxReconcileStatus.None;
                if (!TryAcquireCrossProcessConfigLock(path, out var lockScope)) return CrashTxReconcileStatus.Failed;
                using (lockScope)
                {
                    return TryReconcileCrashTransactionLocked(path);
                }
            }

            private static bool TryReadHash(string filePath, out string hash)
            {
                hash = null;
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return false;
                if (!TryReadTextShared(filePath, out string txt)) return false;
                hash = ComputeSha256Hex(txt);
                return true;
            }

            /// <summary>
            /// R9-H9 + R10-H6 + R10-H7: Reconciles a leftover <c>.mpp.tx</c> crash journal from a previous interrupted save
            /// while holding the cross-process config lock. Reconciles ALL rollback backups by content hash so a newest
            /// external edit (E2 in <c>.rb.bak</c>, E3 in <c>.rb2.bak</c>, or E1 in <c>.bak</c>) is ALWAYS preferred over
            /// the plugin's failed <c>writtenHash</c>, and fails closed if the journal is unreadable or cannot settle!
            /// </summary>
            private static CrashTxReconcileStatus TryReconcileCrashTransactionLocked(string path)
            {
                string txPath = path + ".mpp.tx";
                if (!File.Exists(txPath)) return CrashTxReconcileStatus.None;
                if (!TryReadTextShared(txPath, out string txContent)) return CrashTxReconcileStatus.Failed;

                string[] lines = txContent.Replace("\r\n", "\n").Split('\n');
                string token, expectedOldHash, writtenHash, evictedHash = string.Empty, rbDisplacedHash = string.Empty;
                if (lines.Length >= 7 && string.Equals(lines[0].Trim(), "v2", StringComparison.Ordinal))
                {
                    token = lines[1].Trim();
                    expectedOldHash = lines[3].Trim();
                    writtenHash = lines[4].Trim();
                    evictedHash = lines[5].Trim();
                    rbDisplacedHash = lines[6].Trim();
                }
                else if (lines.Length >= 3)
                {
                    token = lines[0].Trim();
                    expectedOldHash = lines[1].Trim();
                    writtenHash = lines[2].Trim();
                }
                else
                {
                    return CrashTxReconcileStatus.Failed;
                }

                if (string.IsNullOrEmpty(token) || token.IndexOfAny(new[] { '/', '\\', '.' }) >= 0)
                {
                    return CrashTxReconcileStatus.Failed;
                }

                string tmpPath = path + ".mpp." + token + ".tmp";
                string bakPath = path + ".mpp." + token + ".bak";
                string rbPath = path + ".mpp." + token + ".rb.bak";
                string rb2Path = path + ".mpp." + token + ".rb2.bak";
                bool modifiedPublic = false;

                bool IsOwnFailedWrite(string h) => !string.IsNullOrEmpty(writtenHash) && string.Equals(h, writtenHash, StringComparison.Ordinal);
                bool IsKnownPreConflict(string h) => !string.IsNullOrEmpty(expectedOldHash) && string.Equals(h, expectedOldHash, StringComparison.Ordinal);
                bool IsKnownEvicted(string h) => !string.IsNullOrEmpty(evictedHash) && string.Equals(h, evictedHash, StringComparison.Ordinal);

                // Case 1: Crash left `config.json` missing — pick the highest-priority external edit by content hash!
                // Priority: (1) newest external edit in rb2/rb/bak (!= writtenHash && != evictedHash && != expectedOldHash),
                // (2) external edit E1 in rb/bak/rb2 (!= writtenHash && != expectedOldHash),
                // (3) expectedOldHash, (4) only as last resort, writtenHash/tmpPath!
                if (!File.Exists(path))
                {
                    var candidates = new List<(string FilePath, int Priority, string Hash)>(4);
                    string[] probeOrder = { rb2Path, rbPath, bakPath, tmpPath };
                    for (int i = 0; i < probeOrder.Length; i++)
                    {
                        string cand = probeOrder[i];
                        if (!TryReadHash(cand, out string h)) continue;
                        int prio;
                        if (!IsOwnFailedWrite(h) && !IsKnownEvicted(h) && !IsKnownPreConflict(h)) prio = 1;
                        else if (!IsOwnFailedWrite(h) && !IsKnownPreConflict(h)) prio = 2;
                        else if (!IsOwnFailedWrite(h)) prio = 3;
                        else prio = 4;
                        candidates.Add((cand, prio, h));
                    }
                    candidates.Sort((a, b) => a.Priority.CompareTo(b.Priority));
                    for (int i = 0; i < candidates.Count && !File.Exists(path); i++)
                    {
                        TryRestoreMissingPublicPath(path, candidates[i].FilePath, null);
                    }
                    if (!File.Exists(path)) return CrashTxReconcileStatus.Failed;
                    modifiedPublic = true;
                }

                // Case 2: Public `path` exists — reconcile ALL surviving backups (bak, rb, rb2) by content hash!
                if (!TryReadHash(path, out string liveHash)) return CrashTxReconcileStatus.Failed;

                // 2a: If our uncommitted writtenHash is still live at `path` while an external backup (!= expectedOldHash, != writtenHash)
                // exists in rbPath or bakPath, restore that external edit atomically!
                string preferredExternalBackup = null;
                if (TryReadHash(rb2Path, out string rb2Hash) && !IsOwnFailedWrite(rb2Hash) && !IsKnownEvicted(rb2Hash) && !IsKnownPreConflict(rb2Hash))
                    preferredExternalBackup = rb2Path;
                else if (TryReadHash(rbPath, out string rbHash) && !IsOwnFailedWrite(rbHash) && !IsKnownPreConflict(rbHash))
                    preferredExternalBackup = rbPath;
                else if (TryReadHash(bakPath, out string bakHash) && !IsOwnFailedWrite(bakHash) && !IsKnownPreConflict(bakHash))
                    preferredExternalBackup = bakPath;

                bool liveShouldYieldToPreferred =
                    preferredExternalBackup != null &&
                    (IsOwnFailedWrite(liveHash) ||
                     (string.Equals(preferredExternalBackup, rbPath, StringComparison.Ordinal) &&
                      (IsKnownEvicted(liveHash) || IsKnownPreConflict(liveHash))) ||
                     (string.Equals(preferredExternalBackup, rb2Path, StringComparison.Ordinal) &&
                      (IsKnownEvicted(liveHash) || IsKnownPreConflict(liveHash) ||
                       (!string.IsNullOrEmpty(rbDisplacedHash) && string.Equals(liveHash, rbDisplacedHash, StringComparison.Ordinal)))));

                if (liveShouldYieldToPreferred)
                {
                    string recBak = path + ".mpp." + token + ".rec.rb.bak";
                    try
                    {
                        File.Replace(preferredExternalBackup, path, recBak, ignoreMetadataErrors: true);
                        if (TryReadHash(recBak, out string dispHash) &&
                            (IsOwnFailedWrite(dispHash) || IsKnownEvicted(dispHash) || IsKnownPreConflict(dispHash)))
                        {
                            TryDeleteQuietly(recBak);
                        }
                        modifiedPublic = true;
                        if (!TryReadHash(path, out liveHash)) return CrashTxReconcileStatus.Failed;
                    }
                    catch
                    {
                        TryRestoreMissingPublicPath(path, preferredExternalBackup, recBak);
                        return CrashTxReconcileStatus.Failed;
                    }
                }

                // Prune backups known to be obsolete (matching writtenHash, expectedOldHash, or evictedHash superseded by liveHash)
                // while retaining any unrecognized external backup copy!
                void PruneIfObsolete(string bPath)
                {
                    if (!TryReadHash(bPath, out string bh)) return;
                    if (IsOwnFailedWrite(bh) || IsKnownPreConflict(bh) || string.Equals(bh, liveHash, StringComparison.Ordinal))
                    {
                        TryDeleteQuietly(bPath);
                    }
                    else if (IsKnownEvicted(bh) && !IsOwnFailedWrite(liveHash) && !IsKnownPreConflict(liveHash))
                    {
                        // E2/newer edit is confirmed public at `path`; E1 in bakPath is now superseded.
                        TryDeleteQuietly(bPath);
                    }
                }

                TryDeleteQuietly(tmpPath);
                PruneIfObsolete(bakPath);
                PruneIfObsolete(rbPath);
                PruneIfObsolete(rb2Path);

                // Retire journal ONLY when public `path` exists AND no unreconciled external rollback backup remains!
                bool hasUnreconciledExternalRb =
                    (TryReadHash(rbPath, out string remRb) && !IsOwnFailedWrite(remRb) && !string.Equals(remRb, liveHash, StringComparison.Ordinal)) ||
                    (TryReadHash(rb2Path, out string remRb2) && !IsOwnFailedWrite(remRb2) && !string.Equals(remRb2, liveHash, StringComparison.Ordinal));
                if (hasUnreconciledExternalRb)
                {
                    return CrashTxReconcileStatus.Failed;
                }

                TryDeleteQuietly(txPath);
                return modifiedPublic ? CrashTxReconcileStatus.Recovered : CrashTxReconcileStatus.None;
            }

            private static void TryRecoverAfterReplaceFailure(string path, string tmpPath, string bakPath)
            {
                try
                {
                    // Handle Windows ReplaceFileW error 1177: destination missing while backup holds original!
                    if (!File.Exists(path) && File.Exists(bakPath))
                    {
                        File.Move(bakPath, path);
                    }
                }
                catch { }
                try
                {
                    // Only delete staging temp if destination exists; otherwise keep staging as recovery copy.
                    if (File.Exists(path) && File.Exists(tmpPath))
                    {
                        File.Delete(tmpPath);
                    }
                }
                catch { }
            }

            private void SyncSdkAfterWriteLocked(
                string writtenJson,
                Dictionary<string, object> writtenBusiness,
                out bool externalReloadedAfterSave)
            {
                SyncSdkAfterWriteLocked(GetAliveConfig(), writtenJson, writtenBusiness, out externalReloadedAfterSave);
            }

            private void SyncSdkAfterWriteLocked(
                ModConfig cfg,
                string writtenJson,
                Dictionary<string, object> writtenBusiness,
                out bool externalReloadedAfterSave)
            {
                externalReloadedAfterSave = false;
                if (cfg == null)
                {
                    ClearValidatedSnapshotLocked();
                    return;
                }
                cfg.ReloadIfChanged();
                _lastSyncedSdkRev = cfg.Revision;
                _adapterRev++;
                if (BusinessMapsEqual(writtenBusiness, cfg.All))
                {
                    if (TryDeserializeStrictJsonObject(writtenJson, out var parsedWritten, out bool hv, out bool vv, out int v))
                    {
                        RecordValidatedSnapshotLocked(writtenJson, parsedWritten, hv, vv, v);
                    }
                    else
                    {
                        ClearValidatedSnapshotLocked();
                    }
                }
                else
                {
                    // An external edit landed after File.Replace and was already loaded by SDK's ReloadIfChanged()
                    // while _savingSelfConfig suppressed OnConfigChanged: report it so caller immediately reconciles!
                    ClearValidatedSnapshotLocked();
                    externalReloadedAfterSave = true;
                }
            }

            private string BuildSerializedJson(
                Dictionary<string, object> diskMap,
                bool mergeDefaultDocs,
                out Dictionary<string, object> businessSnapshot)
            {
                return BuildSerializedJson(GetAliveConfig(), diskMap, mergeDefaultDocs, out businessSnapshot);
            }

            private string BuildSerializedJson(
                ModConfig cfg,
                Dictionary<string, object> diskMap,
                bool mergeDefaultDocs,
                out Dictionary<string, object> businessSnapshot)
            {
                var merged = diskMap != null
                    ? new Dictionary<string, object>(diskMap, StringComparer.Ordinal)
                    : new Dictionary<string, object>(StringComparer.Ordinal);
                businessSnapshot = new Dictionary<string, object>(StringComparer.Ordinal);

                if (cfg == null) throw new InvalidOperationException("ModConfig was collected before serialization.");
                var currentAll = cfg.All;
                if (currentAll != null)
                {
                    foreach (var pair in currentAll)
                    {
                        merged[pair.Key] = pair.Value;
                        businessSnapshot[pair.Key] = pair.Value;
                    }
                }

                if (mergeDefaultDocs)
                {
                    MergeDefaultComments(merged);
                }

                var ordered = OrderConfigEntriesForSave(merged);
                string serialized = CesiumJson.SerializePretty(ordered);
                if (!string.IsNullOrEmpty(_lastValidatedText) && diskMap != null)
                {
                    var rawNumbers = ConfigMigrationLogic.ExtractTopLevelRawNumberTokens(_lastValidatedText);
                    if (rawNumbers != null && rawNumbers.Count > 0)
                    {
                        serialized = ConfigMigrationLogic.SplicePreservedTopLevelNumberTokens(
                            serialized,
                            rawNumbers,
                            k => !_locallyModifiedKeys.Contains(k) &&
                                 diskMap.TryGetValue(k, out object diskVal) &&
                                 merged.TryGetValue(k, out object curVal) &&
                                 JsonValuesEqual(diskVal, curVal));
                    }
                }
                return serialized;
            }

            // NOTE FOR MAINTAINERS: All dashed-line & visual style keys MUST stay grouped at the end of config.json
            // right before "_comments". Add any future dashed-line/style keys to TrailingStyleKeys below.
            internal static readonly string[] TrailingStyleKeys =
            {
                "landingCardStyle", "landingCardGlassTone", "compactLandingCards",
                "dashLength", "gapLength", "dashSpeed", "lineWidth", "heightOffset", "fontSize",
                "deterministicColor", "majorBranchColor", "minorBranchColor",
                "postCombatColor", "guideRedColor", "guideBlueColor"
            };

            private static readonly HashSet<string> TrailingStyleKeySet =
                new HashSet<string>(TrailingStyleKeys, StringComparer.Ordinal);

            internal static Dictionary<string, object> OrderConfigEntriesForSave(IDictionary<string, object> source)
            {
                var ordered = new Dictionary<string, object>(StringComparer.Ordinal);
                if (source == null) return ordered;

                foreach (var pair in source)
                {
                    if (string.Equals(pair.Key, ModConfig.CommentsKey, StringComparison.Ordinal)) continue;
                    if (TrailingStyleKeySet.Contains(pair.Key)) continue;
                    ordered[pair.Key] = pair.Value;
                }
                for (int i = 0; i < TrailingStyleKeys.Length; i++)
                {
                    string styleKey = TrailingStyleKeys[i];
                    if (source.TryGetValue(styleKey, out object val))
                        ordered[styleKey] = val;
                }
                if (source.TryGetValue(ModConfig.CommentsKey, out object rawComments))
                {
                    if (rawComments is IDictionary<string, object> commentsDict)
                    {
                        var orderedComments = new Dictionary<string, object>(StringComparer.Ordinal);
                        foreach (var pair in commentsDict)
                        {
                            if (TrailingStyleKeySet.Contains(pair.Key)) continue;
                            orderedComments[pair.Key] = pair.Value;
                        }
                        for (int i = 0; i < TrailingStyleKeys.Length; i++)
                        {
                            string styleKey = TrailingStyleKeys[i];
                            if (commentsDict.TryGetValue(styleKey, out object cVal))
                                orderedComments[styleKey] = cVal;
                        }
                        ordered[ModConfig.CommentsKey] = orderedComments;
                    }
                    else
                    {
                        ordered[ModConfig.CommentsKey] = rawComments;
                    }
                }
                return ordered;
            }
        }

        private static bool TryReadTextShared(string path, out string text)
        {
            text = null;
            try
            {
                if (!PlatformProfile.IsDesktopWindows)
                {
                    text = File.ReadAllText(path, Encoding.UTF8);
                    return true;
                }
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                {
                    text = reader.ReadToEnd();
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool TryDeserializeStrictJsonObject(
            string text,
            out Dictionary<string, object> map,
            out bool hasConfigVersionKey,
            out bool configVersionValidInt,
            out int configVersionValue)
        {
            map = null;
            hasConfigVersionKey = false;
            configVersionValidInt = false;
            configVersionValue = 0;
            if (!ConfigMigrationLogic.ValidateStrictJsonObject(
                text,
                out hasConfigVersionKey,
                out configVersionValidInt,
                out configVersionValue))
            {
                return false;
            }
            try
            {
                if (!CesiumJson.TryDeserialize(text, out object parsed)) return false;
                map = parsed as Dictionary<string, object>;
                return map != null;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryConvertStrictInt(object raw, out int value)
        {
            value = 0;
            if (raw == null) return false;
            if (raw is int i) { value = i; return true; }
            if (raw is long l)
            {
                if (l < int.MinValue || l > int.MaxValue) return false;
                value = (int)l;
                return true;
            }
            if (raw is short s) { value = s; return true; }
            if (raw is byte b) { value = b; return true; }
            if (raw is sbyte sb) { value = sb; return true; }
            if (raw is ushort us) { value = us; return true; }
            if (raw is uint ui)
            {
                if (ui > int.MaxValue) return false;
                value = (int)ui;
                return true;
            }
            if (raw is double d)
            {
                if (double.IsNaN(d) || double.IsInfinity(d) || d < int.MinValue || d > int.MaxValue || Math.Truncate(d) != d)
                    return false;
                value = (int)d;
                return true;
            }
            if (raw is float f)
            {
                if (float.IsNaN(f) || float.IsInfinity(f) || f < int.MinValue || f > int.MaxValue || Math.Truncate(f) != f)
                    return false;
                value = (int)f;
                return true;
            }
            if (raw is decimal m)
            {
                if (m < int.MinValue || m > int.MaxValue || Math.Truncate(m) != m) return false;
                value = (int)m;
                return true;
            }
            if (raw is string str)
            {
                return int.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            }
            return false;
        }

        private static bool BusinessMapsEqual(
            IReadOnlyDictionary<string, object> a,
            IReadOnlyDictionary<string, object> b)
        {
            if (a == null || b == null) return false;
            int countA = 0;
            foreach (var kv in a)
            {
                if (string.Equals(kv.Key, ModConfig.CommentsKey, StringComparison.Ordinal)) continue;
                countA++;
                if (!b.TryGetValue(kv.Key, out object bv)) return false;
                if (!JsonValuesEqual(kv.Value, bv)) return false;
            }
            int countB = 0;
            foreach (var kv in b)
            {
                if (string.Equals(kv.Key, ModConfig.CommentsKey, StringComparison.Ordinal)) continue;
                countB++;
            }
            return countA == countB;
        }

        internal static bool JsonValuesEqual(object a, object b)
        {
            // R9-M4: Reject non-finite floating point values BEFORE any equality fast-paths
            // so NaN == NaN or Infinity == 1e300d can never falsely match valid config snapshots.
            if (IsNonFiniteNumber(a) || IsNonFiniteNumber(b)) return false;
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;

            // Exact 64-bit integer & decimal comparisons (prevents double-cast collision on 2^53 vs 2^53+1, R10-L1!).
            bool aIsInt = TryAsExactInt64(a, out long la);
            bool bIsInt = TryAsExactInt64(b, out long lb);
            if (aIsInt && bIsInt) return la == lb;
            if (a is ulong ua && b is ulong ub) return ua == ub;
            if (a is ulong ua2 && bIsInt) return lb >= 0 && ua2 == (ulong)lb;
            if (b is ulong ub2 && aIsInt) return la >= 0 && ub2 == (ulong)la;

            if (a is decimal ma && b is decimal mb) return ma == mb;
            if (a is decimal maInt && bIsInt) return maInt == (decimal)lb;
            if (b is decimal mbInt && aIsInt) return mbInt == (decimal)la;
            if (a is decimal maUlong && b is ulong ubDec) return maUlong == (decimal)ubDec;
            if (b is decimal mbUlong && a is ulong uaDec) return mbUlong == (decimal)uaDec;

            if (aIsInt && TryAsFiniteFloating(b, out double fbFromInt))
                return ExactInt64EqualsFiniteDouble(la, fbFromInt);
            if (bIsInt && TryAsFiniteFloating(a, out double faFromInt))
                return ExactInt64EqualsFiniteDouble(lb, faFromInt);

            if (TryAsFiniteFloating(a, out double da) && TryAsFiniteFloating(b, out double db))
            {
                // ModConfig.Set stores float settings (e.g. heightOffset=0.18f) while JSON deserialization
                // returns double (0.18d); compare at float precision ONLY for finite values representable in float!
                if (a is float || b is float)
                {
                    if (da < float.MinValue || da > float.MaxValue || db < float.MinValue || db > float.MaxValue)
                        return false;
                    float fa = a is float f1 ? f1 : (float)da;
                    float fb = b is float f2 ? f2 : (float)db;
                    if (float.IsNaN(fa) || float.IsInfinity(fa) || float.IsNaN(fb) || float.IsInfinity(fb))
                        return false;
                    return fa == fb;
                }
                return da == db;
            }

            if (a.Equals(b)) return true;
            try
            {
                return string.Equals(CesiumJson.Serialize(a), CesiumJson.Serialize(b), StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsNonFiniteNumber(object v)
        {
            if (v is double d) return double.IsNaN(d) || double.IsInfinity(d);
            if (v is float f) return float.IsNaN(f) || float.IsInfinity(f);
            return false;
        }

        private static bool TryAsExactInt64(object v, out long value)
        {
            switch (v)
            {
                case int i: value = i; return true;
                case long l: value = l; return true;
                case short s: value = s; return true;
                case byte b: value = b; return true;
                case sbyte sb: value = sb; return true;
                case ushort us: value = us; return true;
                case uint ui: value = ui; return true;
                default: value = 0L; return false;
            }
        }

        private static bool TryAsFiniteFloating(object v, out double d)
        {
            switch (v)
            {
                case float f:
                    if (float.IsNaN(f) || float.IsInfinity(f)) { d = 0d; return false; }
                    d = f;
                    return true;
                case double dd:
                    if (double.IsNaN(dd) || double.IsInfinity(dd)) { d = 0d; return false; }
                    d = dd;
                    return true;
                case decimal m:
                    d = (double)m;
                    return !double.IsNaN(d) && !double.IsInfinity(d);
                default:
                    d = 0d;
                    return false;
            }
        }

        private static bool ExactInt64EqualsFiniteDouble(long l, double d)
        {
            // (double)long.MaxValue rounds up to 2^63 = 9223372036854775808.0, strictly above Int64.MaxValue.
            if (double.IsNaN(d) || double.IsInfinity(d) || Math.Truncate(d) != d) return false;
            if (d < -9223372036854775808.0 || d >= 9223372036854775808.0) return false;
            return (long)d == l;
        }

        private static void MergeDefaultComments(Dictionary<string, object> target)
        {
            List<KeyValuePair<string, ConfigDoc>> docsSnapshot;
            lock (DefaultDocsLock)
            {
                if (DefaultDocs.Count == 0) return;
                docsSnapshot = new List<KeyValuePair<string, ConfigDoc>>(DefaultDocs);
            }

            target.TryGetValue(ModConfig.CommentsKey, out object rawComments);
            var comments = rawComments as IDictionary<string, object>;
            if (comments == null)
            {
                comments = new Dictionary<string, object>(StringComparer.Ordinal);
                target[ModConfig.CommentsKey] = comments;
            }

            for (int i = 0; i < docsSnapshot.Count; i++)
            {
                string key = docsSnapshot[i].Key;
                ConfigDoc doc = docsSnapshot[i].Value;
                if (doc == null || doc.IsEmpty) continue;

                comments.TryGetValue(key, out object rawEntry);
                var entry = rawEntry as IDictionary<string, object>;
                if (entry == null)
                {
                    entry = new Dictionary<string, object>(StringComparer.Ordinal);
                    if (rawEntry is string shorthand && !string.IsNullOrWhiteSpace(shorthand))
                    {
                        entry["zh-Hans"] = shorthand;
                        entry["zh-Hant"] = shorthand;
                        entry["en"] = shorthand;
                        entry["ja"] = shorthand;
                    }
                    comments[key] = entry;
                }

                // Preserve user-customized translations for built-in languages; only fill missing/blank entries!
                SetCommentIfMissing(entry, "zh-Hans", doc.ZhHans);
                SetCommentIfMissing(entry, "zh-Hant", doc.ZhHant);
                SetCommentIfMissing(entry, "en", doc.En);
                SetCommentIfMissing(entry, "ja", doc.Ja);
            }
        }

        private static void SetCommentIfMissing(IDictionary<string, object> entry, string lang, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            if (entry.TryGetValue(lang, out object existing) && existing is string s && !string.IsNullOrWhiteSpace(s))
                return;
            entry[lang] = value;
        }

        private static void RegisterDefault<T>(ModConfig cfg, string key, T defaultValue, ConfigDoc doc)
        {
            cfg.SetDefault(key, defaultValue, doc);
            if (doc != null && !doc.IsEmpty)
            {
                lock (DefaultDocsLock) { DefaultDocs[key] = doc; }
            }
        }

        public static bool HasPendingMigrationSave => Coordinator.HasPendingMigrationSave;

        internal static void ResetCoordinatorForTests()
        {
            Coordinator.ResetState();
            TestMobileForceFallbackMove = false;
            TestMobileHookBeforeCommit = null;
            TestMobileHookAfterStageWriteBeforeVerify = null;
            TestMobileHookAfterPreCommitCheckBeforeReplace = null;
            TestMobileHookBeforeRollbackReplace = null;
            TestMobileHookBeforeB2Promote = null;
            lock (PathGatesLock) { PathGates.Clear(); }
        }

        internal static Dictionary<string, object> OrderConfigEntriesForSave(IDictionary<string, object> source) =>
            ModConfigStoreAdapter.OrderConfigEntriesForSave(source);

        public static bool TryParseValidKeyCode(string raw, out KeyCode code)
        {
            code = KeyCode.None;
            if (!ConfigMigrationLogic.IsSingleNamedKeyToken(raw)) return false;
            string s = raw.Trim();
            return Enum.TryParse(s, ignoreCase: true, out code) &&
                   code != KeyCode.None &&
                   Enum.IsDefined(typeof(KeyCode), code);
        }

        private static string NormalizeHotkeyOrNull(string raw)
        {
            return TryParseValidKeyCode(raw, out var code) ? code.ToString() : null;
        }

        public static PredictorSettings Load(ModConfig config, bool isInitial)
        {
            return Load(config, isInitial, out _, fallbackOnError: null);
        }

        private static LandingCardGlassTone PlatformDefaultGlassTone
            => PlatformProfile.IsMobile ? LandingCardGlassTone.Gray : LandingCardGlassTone.White;

        public static PredictorSettings Load(ModConfig config, bool isInitial, out bool saveOk, PredictorSettings fallbackOnError = null)
        {
            try
            {
                var adapter = GetAdapter(config);
                return Coordinator.Load(
                    adapter,
                    isInitial,
                    NormalizeHotkeyOrNull,
                    (s, pickerDefault) => ApplyDefaultsAndDocs(config, adapter, pickerDefault),
                    out saveOk,
                    fallbackOnError,
                    PlatformDefaultGlassTone);
            }
            finally
            {
                GC.KeepAlive(config);
            }
        }

        public static ConfigPersistenceCoordinator.StylePersistOutcome ApplyStyleMutationAndPersist(
            ModConfig config,
            PredictorSettings currentSettings,
            StylePendingPatch pendingPatch,
            Action<PredictorSettings> mutate,
            bool isFullReset)
        {
            try
            {
                var adapter = GetAdapter(config);
                return Coordinator.ApplyStyleMutationAndPersist(
                    adapter,
                    currentSettings,
                    pendingPatch,
                    mutate,
                    isFullReset,
                    NormalizeHotkeyOrNull,
                    PlatformDefaultGlassTone);
            }
            finally
            {
                GC.KeepAlive(config);
            }
        }

        public static bool SaveStylePatch(ModConfig config, StylePendingPatch patch, out PredictorSettings mergedFromDisk)
        {
            try
            {
                var adapter = GetAdapter(config);
                return Coordinator.SaveStylePatch(adapter, patch, NormalizeHotkeyOrNull, out mergedFromDisk, PlatformDefaultGlassTone);
            }
            finally
            {
                GC.KeepAlive(config);
            }
        }

        public static bool SaveStylePatch(ModConfig config, StylePendingPatch patch)
        {
            return SaveStylePatch(config, patch, out _);
        }

        public static bool SetEnabledAndPersist(
            ModConfig config,
            bool enabled,
            StylePendingPatch pendingPatch,
            out PredictorSettings mergedFromDisk)
        {
            try
            {
                var adapter = GetAdapter(config);
                return Coordinator.SaveEnabled(adapter, enabled, pendingPatch, NormalizeHotkeyOrNull, out mergedFromDisk, PlatformDefaultGlassTone);
            }
            finally
            {
                GC.KeepAlive(config);
            }
        }

        private static void ApplyDefaultsAndDocs(ModConfig cfg, ModConfigStoreAdapter adapter, string pickerDefault = "F10")
        {
            adapter?.MarkDefaultDocsApplied();
            RegisterDefault(cfg, "configVersion", 3, ConfigDoc.Of(
                "内部配置架构版本号（自动迁移用，请勿手动修改）",
                "內部設定架構版本號（自動遷移用，請勿手動修改）",
                "Internal config schema version for one-time migrations"));

            RegisterDefault(cfg, "enabled", true, ConfigDoc.Of(
                "是否启用怪物寻路预测模组",
                "是否啟用怪物尋路預測模組",
                "Enable the Monster Path Predictor mod"));

            RegisterDefault(cfg, "previewSteps", 12, ConfigDoc.Of(
                "点击怪物后向前延伸预测的格数 X（范围 1-30，默认 12）",
                "點擊怪物後向前延伸預測的格數 X（範圍 1-30，預設 12）",
                "Number of tiles (X) to forecast ahead from the selected monster (1-30, default 12)"));

            RegisterDefault(cfg, "clickRadius", 28.0f, ConfigDoc.Of(
                "点击怪物模型外缘时的容差半径（像素，8-120；点在模型内部直接命中）",
                "點擊怪物模型外緣時的容差半徑（像素，8-120；點在模型內部直接命中）",
                "Near-miss tolerance radius outside monster sprite bounds in pixels (8-120)"));

            RegisterDefault(cfg, "clearOnEmptyClick", false, ConfigDoc.Of(
                "点击棋盘空白处时是否取消当前选中的怪物（默认 false：路线常驻跟踪，直到再次点击该怪/点击其他怪/怪物死亡或按清除键）",
                "點擊棋盤空白處時是否取消目前選中的怪物（預設 false：路線常駐追蹤，直到再次點擊該怪/點擊其他怪/怪物死亡或按清除鍵）",
                "Clear selected monster when clicking empty board space (default false: stay locked until re-clicked, switched, or dead)"));

            RegisterDefault(cfg, "showReasonTag", true, ConfigDoc.Of(
                "在岔路口旁显示简短判定依据（如 起步·红箭 / 追P1·距2 / 掉头平分）",
                "在岔路口旁顯示簡短判定依據（如 起步·紅箭 / 追P1·距2 / 掉頭平分）",
                "Show concise decision tags at forks"));

            RegisterDefault(cfg, "showStepNumbers", true, ConfigDoc.Of(
                "沿预测路径每格显示正计数步数（起点 0，依次递增至终点 X 格）",
                "沿預測路徑每格顯示正計數步數（起點 0，依序遞增至終點 X 格）",
                "Show forward step numbers (0 at start up to X at endpoint) on each predicted tile"));

            RegisterDefault(cfg, "showDeterministicPercent", false, ConfigDoc.Of(
                "岔路口只有唯一确定方向时是否也显示 100%（多分支时始终显示百分比）",
                "岔路口只有唯一確定方向時是否也顯示 100%（多分支時始終顯示百分比）",
                "Also show 100% at deterministic forks (multi-branch forks always show percentages)"));

            RegisterDefault(cfg, "showLandingThreatHints", true, ConfigDoc.Of(
                "己方掷完骰子选择落点时，在每个可选落点旁自动显示会被怪物追击攻击的概率提示",
                "己方擲完骰子選擇落點時，在每個可選落點旁自動顯示會被怪物追擊攻擊的機率提示",
                "Automatically display per-tile monster attack probability hints next to each selectable landing tile after rolling dice"));

            RegisterDefault(cfg, "hideDirectDamageHints", false, ConfigDoc.Of(
                "在怪物攻击概率框与简标中隐藏所有直伤明细与直伤合计（保留铜盏仙鹤传送提示及直伤对格子安全/低/中/高危等级的影响）",
                "在怪物攻擊機率框與簡標中隱藏所有直傷明細與直傷合計（保留銅盞仙鶴傳送提示及直傷對格子安全/低/中/高危等級的影響）",
                "Hide all direct-damage lines and totals in landing threat cards/badges while keeping Crane teleport hints and tile severity tiers"));

            RegisterDefault(cfg, "showIdleAllPlayerThreats", false, ConfigDoc.Of(
                "在玩家非移动时也显示怪物对所有玩家当前位置的攻击概率（默认 false）",
                "在玩家非移動時也顯示怪物對所有玩家目前位置的攻擊機率（預設 false）",
                "Show monster attack probabilities for all players' current tiles while idle (default false)"));

            RegisterDefault(cfg, "hideIdleThreatsOnTeammateMove", false, ConfigDoc.Of(
                "队友移动时是否关闭常驻全员受击率提示（默认 false）",
                "隊友移動時是否關閉常駐全員受擊率提示（預設 false）",
                "Hide standing all-player threat hints while a teammate is choosing a move (default false)"));

            RegisterDefault(cfg, "simulateCombatOnFork", true, ConfigDoc.Of(
                "路径经过站有存活玩家的岔路口时，离开该岔路口按战后续走（红蓝箭头）推演",
                "路徑經過站有存活玩家的岔路口時，離開該岔路口按戰後續走（紅藍箭頭）推演",
                "Apply post-combat Red>Blue priority when leaving a fork occupied by a living player"));

            RegisterDefault(cfg, "postCombatMode", "continue", ConfigDoc.Of(
                "路径遭遇存活玩家后的续行策略：continue（按攻略实测：标出交战点并以半透明虚线继续按站位预测后续岔路）/ stop（在首次遇敌格截断）/ redBlue（遇敌后后续岔路一律改按红蓝箭头）",
                "路徑遭遇存活玩家後的續行策略：continue（按攻略實測：標出交戰點並以半透明虛線繼續按站位預測後續岔路）/ stop（在首次遇敵格截斷）/ redBlue（遇敵後後續岔路一律改按紅藍箭頭）",
                "Behavior after encountering a living player: continue | stop | redBlue"));

            RegisterDefault(cfg, "allowNonAggressiveMonsters", true, ConfigDoc.Of(
                "允许点击小偷等非普通主动攻击怪（会在顶部提示非主动怪）",
                "允許點擊小偷等非普通主動攻擊怪（會在頂部提示非主動怪）",
                "Allow selecting non-aggressive monsters (with an informational banner note)"));

            RegisterDefault(cfg, "pickerHotkey", pickerDefault, ConfigDoc.Of(
                "打开/关闭怪物寻路面板的热键（Unity KeyCode 名称，默认 F10）",
                "開啟/關閉怪物尋路面板的熱鍵（Unity KeyCode 名稱，預設 F10）",
                "Hotkey to toggle the monster path predictor popup (Unity KeyCode name, default F10)"));

            RegisterDefault(cfg, "closePickerOnSelect", false, ConfigDoc.Of(
                "在选怪弹窗中点击某个怪物后是否自动关闭弹窗（默认 false，方便连续切换对比不同怪物）",
                "在選怪彈窗中點擊某個怪物後是否自動關閉彈窗（預設 false，方便連續切換對比不同怪物）",
                "Auto-close the monster picker popup after selecting a monster"));

            RegisterDefault(cfg, "clearHotkey", "Escape", ConfigDoc.Of(
                "快速关闭弹窗或取消当前预览的快捷键（Unity KeyCode 名称，默认 Escape）",
                "快速關閉彈窗或取消目前預覽的快捷鍵（Unity KeyCode 名稱，預設 Escape）",
                "Hotkey to close popup or clear active preview (Unity KeyCode name, default Escape)"));

            RegisterDefault(cfg, "excludedPlayerBuffIds", "", ConfigDoc.Of(
                "额外排除出怪物追踪名单的玩家 Buff ID（逗号分隔，例如隐身类特殊 Buff）",
                "額外排除出怪物追蹤名單的玩家 Buff ID（逗號分隔，例如隱身類特殊 Buff）",
                "Extra comma-separated player Buff IDs excluded from monster tracking"));

            // NOTE FOR MAINTAINERS: Keep ALL dashed-line & visual style keys grouped at the very end of config.json
            // right before "_comments" (matching ModConfigStoreAdapter.TrailingStyleKeys).
            RegisterDefault(cfg, "landingCardStyle", "default", ConfigDoc.Of(
                "【实验性】怪物攻击概率样式框材质：default（默认）/ frosted（磨砂玻璃）/ gaussian（高斯模糊）/ liquid（液态玻璃）/ liquid_enhanced（液态玻璃增强）",
                "【實驗性】怪物攻擊機率樣式框材質：default（預設）/ frosted（磨砂玻璃）/ gaussian（高斯模糊）/ liquid（液態玻璃）/ liquid_enhanced（液態玻璃增強）",
                "Experimental landing attack-probability card style: default | frosted | gaussian | liquid | liquid_enhanced"));

            RegisterDefault(cfg, "landingCardGlassTone", PredictorSettings.FormatLandingCardGlassTone(PlatformDefaultGlassTone), ConfigDoc.Of(
                "玻璃样式框的背景基色：white（白色基调，配深色文字）/ gray（灰色基调，配浅色文字；移动端默认）",
                "玻璃樣式框的背景基色：white（白色基調，配深色文字）/ gray（灰色基調，配淺色文字；行動端預設）",
                "Glass card background base tone: white (light glass) | gray (smoky dark glass; mobile default)"));

            RegisterDefault(cfg, "compactLandingCards", false, ConfigDoc.Of(
                "使用更小的紧凑样式显示落点怪物攻击概率框（缩小字号、内边距、行距与最大宽高，保留完整信息）",
                "使用更小的緊湊樣式顯示落點怪物攻擊機率框（縮小字號、內邊距、行距與最大寬高，保留完整資訊）",
                "Use a smaller compact style for landing threat cards (tighter font, padding, line spacing, and max bounds)"));

            RegisterDefault(cfg, "dashLength", 12.0f, ConfigDoc.Of(
                "虚线单段长度（像素，范围 4-40）",
                "虛線單段長度（像素，範圍 4-40）",
                "Length of each dash segment in UI pixels (4-40)"));

            RegisterDefault(cfg, "gapLength", 8.0f, ConfigDoc.Of(
                "虚线间隔长度（像素，范围 2-30）",
                "虛線間隔長度（像素，範圍 2-30）",
                "Gap length between dash segments in UI pixels (2-30)"));

            RegisterDefault(cfg, "dashSpeed", 26.0f, ConfigDoc.Of(
                "虚线缓慢向前流动的速度（像素/秒，范围 0-150，0 为静态虚线）",
                "虛線緩慢向前流動的速度（像素/秒，範圍 0-150，0 為靜態虛線）",
                "Forward marching animation speed of dashes in px/sec (0-150, 0 = static)"));

            RegisterDefault(cfg, "lineWidth", 4.5f, ConfigDoc.Of(
                "虚线线条粗细（像素，范围 1.5-14）",
                "虛線線條粗細（像素，範圍 1.5-14）",
                "Stroke thickness of dashed preview lines (1.5-14)"));

            RegisterDefault(cfg, "heightOffset", 0.45f, ConfigDoc.Of(
                "路线与标签相对地块的 3D 高度偏移（0-5）",
                "路線與標籤相對地塊的 3D 高度偏移（0-5）",
                "3D world Y height offset above tiles (0-5)"));

            RegisterDefault(cfg, "fontSize", 18, ConfigDoc.Of(
                "岔路口概率百分比与说明标签字号（12-36）",
                "岔路口機率百分比與說明標籤字號（12-36）",
                "Font size for fork probability badges and tags (12-36)"));

            RegisterDefault(cfg, "deterministicColor", StyleColor.DefaultDeterministicHex, ConfigDoc.Of(
                "确定主路线颜色（#RRGGBB 或 #RRGGBBAA）",
                "確定主路線顏色（#RRGGBB 或 #RRGGBBAA）",
                "Deterministic route color (#RRGGBB or #RRGGBBAA)"));

            RegisterDefault(cfg, "majorBranchColor", StyleColor.DefaultMajorBranchHex, ConfigDoc.Of(
                "高概率分支路线颜色（概率 ≥ 50%，#RRGGBB 或 #RRGGBBAA）",
                "高機率分支路線顏色（機率 ≥ 50%，#RRGGBB 或 #RRGGBBAA）",
                "Major branch color (probability >= 50%, #RRGGBB or #RRGGBBAA)"));

            RegisterDefault(cfg, "minorBranchColor", StyleColor.DefaultMinorBranchHex, ConfigDoc.Of(
                "低概率分支路线颜色（概率 < 50%，#RRGGBB 或 #RRGGBBAA）",
                "低機率分支路線顏色（機率 < 50%，#RRGGBB 或 #RRGGBBAA）",
                "Minor branch color (probability < 50%, #RRGGBB or #RRGGBBAA)"));

            RegisterDefault(cfg, "postCombatColor", StyleColor.DefaultPostCombatHex, ConfigDoc.Of(
                "交战后续行路线颜色（#RRGGBB 或 #RRGGBBAA）",
                "交戰後續行路線顏色（#RRGGBB 或 #RRGGBBAA）",
                "Post-combat continuation route color (#RRGGBB or #RRGGBBAA)"));

            RegisterDefault(cfg, "guideRedColor", StyleColor.DefaultGuideRedHex, ConfigDoc.Of(
                "岔路红箭标记颜色（#RRGGBB 或 #RRGGBBAA）",
                "岔路紅箭標記顏色（#RRGGBB 或 #RRGGBBAA）",
                "Fork red-arrow highlight color (#RRGGBB or #RRGGBBAA)"));

            RegisterDefault(cfg, "guideBlueColor", StyleColor.DefaultGuideBlueHex, ConfigDoc.Of(
                "岔路蓝箭标记颜色（#RRGGBB 或 #RRGGBBAA）",
                "岔路藍箭標記顏色（#RRGGBB 或 #RRGGBBAA）",
                "Fork blue-arrow highlight color (#RRGGBB or #RRGGBBAA)"));
        }
    }
}
