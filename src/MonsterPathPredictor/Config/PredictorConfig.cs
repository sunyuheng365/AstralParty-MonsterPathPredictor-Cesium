using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using CesiumLoader.SDK.Configuration;
using MonsterPathPredictor.Core;
using UnityEngine;

namespace MonsterPathPredictor.Config
{
    internal static class PredictorConfig
    {
        private static readonly ConfigPersistenceCoordinator Coordinator = new ConfigPersistenceCoordinator();
        internal static Action<string> TestHookAfterPrimaryReplaceBeforeRollback;
        private static readonly ConditionalWeakTable<ModConfig, ModConfigStoreAdapter> Adapters =
            new ConditionalWeakTable<ModConfig, ModConfigStoreAdapter>();
        private static readonly Dictionary<string, ConfigDoc> DefaultDocs =
            new Dictionary<string, ConfigDoc>(StringComparer.Ordinal);
        private static readonly object DefaultDocsLock = new object();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        private static ModConfigStoreAdapter GetAdapter(ModConfig config)
        {
            return config != null ? Adapters.GetValue(config, c => new ModConfigStoreAdapter(c)) : null;
        }

        private sealed class ModConfigStoreAdapter : IConfigStore
        {
            private readonly ModConfig _cfg;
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

            public ModConfigStoreAdapter(ModConfig cfg)
            {
                _cfg = cfg;
                _lastSyncedSdkRev = cfg.Revision;
            }

            public long StoreRevision
            {
                get { lock (_sync) { return _adapterRev; } }
            }

            public void MarkDefaultDocsApplied()
            {
                lock (_sync) { _mergeDefaultDocsOnNextSave = true; }
            }

            public bool Has(string key) => _cfg.Has(key);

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
                var all = _cfg.All;
                if (all == null || !all.TryGetValue(key, out object raw)) return false;
                return TryConvertStrictInt(raw, out value);
            }

            public bool GetBool(string key, bool defaultValue) => _cfg.GetBool(key, defaultValue);
            public int GetInt(string key, int defaultValue) => _cfg.GetInt(key, defaultValue);
            public float GetFloat(string key, float defaultValue) => _cfg.GetFloat(key, defaultValue);
            public string GetString(string key, string defaultValue) => _cfg.GetString(key, defaultValue);
            public void Set(string key, bool value) => _cfg.Set(key, value);
            public void Set(string key, int value)
            {
                _cfg.Set(key, value);
                if (string.Equals(key, "configVersion", StringComparison.Ordinal))
                {
                    lock (_sync)
                    {
                        _hasRawConfigVersionInfo = true;
                        _rawHasConfigVersionKey = true;
                        _rawConfigVersionValidInt = true;
                        _rawConfigVersionValue = value;
                    }
                }
            }
            public void Set(string key, float value) => _cfg.Set(key, value);
            public void Set(string key, string value) => _cfg.Set(key, value);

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
            }

            private void ClearValidatedSnapshotLocked()
            {
                _lastValidatedText = null;
                _lastValidatedMap = null;
                _hasRawConfigVersionInfo = false;
            }

            private ConfigReloadStatus ReloadIfChangedLocked()
            {
                string path = _cfg.Path;
                if (string.IsNullOrEmpty(path)) return ConfigReloadStatus.Failed;

                if (!File.Exists(path))
                {
                    if (_hasObservedFileOnDisk) return ConfigReloadStatus.Failed;
                    ClearValidatedSnapshotLocked();
                    _lastSyncedSdkRev = _cfg.Revision;
                    return ConfigReloadStatus.Unchanged;
                }

                _hasObservedFileOnDisk = true;
                if (!TryReadTextShared(path, out string diskText))
                {
                    return ConfigReloadStatus.Failed;
                }

                if (_lastValidatedText != null && string.Equals(diskText, _lastValidatedText, StringComparison.Ordinal))
                {
                    long sdkRev = _cfg.Revision;
                    if (sdkRev != _lastSyncedSdkRev)
                    {
                        _lastSyncedSdkRev = sdkRev;
                        _adapterRev++;
                        return ConfigReloadStatus.Reloaded;
                    }
                    return ConfigReloadStatus.Unchanged;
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

                bool sdkReloaded = _cfg.ReloadIfChanged();
                long revAfter = _cfg.Revision;
                if (sdkReloaded || revAfter != _lastSyncedSdkRev)
                {
                    _lastSyncedSdkRev = revAfter;
                    _adapterRev++;
                    if (BusinessMapsEqual(diskMap, _cfg.All))
                    {
                        RecordValidatedSnapshotLocked(diskText, diskMap, hasVerKey, verValidInt, verValue);
                    }
                    else
                    {
                        ClearValidatedSnapshotLocked();
                    }
                    return ConfigReloadStatus.Reloaded;
                }

                if (_lastValidatedText == null && BusinessMapsEqual(diskMap, _cfg.All))
                {
                    RecordValidatedSnapshotLocked(diskText, diskMap, hasVerKey, verValidInt, verValue);
                    return ConfigReloadStatus.Unchanged;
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

                    string path = _cfg.Path;
                    if (string.IsNullOrEmpty(path))
                    {
                        reloadFailed = true;
                        return false;
                    }

                    if (expectedRevision != _adapterRev || _cfg.Revision != _lastSyncedSdkRev)
                    {
                        revisionConflict = true;
                        return false;
                    }

                    if (onlyIfDirty && !_cfg.IsDirty && File.Exists(path))
                    {
                        return true;
                    }

                    if (!File.Exists(path))
                    {
                        if (_hasObservedFileOnDisk)
                        {
                            reloadFailed = true;
                            return false;
                        }
                        using (AcquireCrossProcessConfigMutex(path))
                        {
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

                    _hasObservedFileOnDisk = true;
                    using (AcquireCrossProcessConfigMutex(path))
                    {
                        return TryReplaceExistingFileAtomicallyLocked(path, out revisionConflict, out reloadFailed, out externalReloadedAfterSave);
                    }
                }
            }

            private static IDisposable AcquireCrossProcessConfigMutex(string path)
            {
                try
                {
                    string norm = Path.GetFullPath(path).ToLowerInvariant();
                    string hash;
                    using (var sha = SHA256.Create())
                    {
                        byte[] digest = sha.ComputeHash(Utf8NoBom.GetBytes(norm));
                        var sb = new StringBuilder(32);
                        for (int i = 0; i < 16 && i < digest.Length; i++) sb.Append(digest[i].ToString("x2"));
                        hash = sb.ToString();
                    }
                    var mutex = new Mutex(false, "Local\\MPP_Cfg_" + hash);
                    bool acquired = false;
                    try
                    {
                        acquired = mutex.WaitOne(2000);
                    }
                    catch (AbandonedMutexException)
                    {
                        acquired = true;
                    }
                    if (!acquired)
                    {
                        mutex.Dispose();
                        return null;
                    }
                    return new MutexScope(mutex);
                }
                catch
                {
                    return null;
                }
            }

            private sealed class MutexScope : IDisposable
            {
                private Mutex _mutex;
                public MutexScope(Mutex mutex) { _mutex = mutex; }
                public void Dispose()
                {
                    var m = Interlocked.Exchange(ref _mutex, null);
                    if (m == null) return;
                    try { m.ReleaseMutex(); } catch { }
                    try { m.Dispose(); } catch { }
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
                        fs.Flush(true);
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
                string writtenJson = BuildSerializedJson(_lastValidatedMap, _mergeDefaultDocsOnNextSave, out var writtenBusiness);
                byte[] bytes = Utf8NoBom.GetBytes(writtenJson);

                try
                {
                    // Stage and flush the complete replacement file in the same directory first;
                    // the live config.json is never truncated or overwritten in-place.
                    using (var tmpFs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        tmpFs.Write(bytes, 0, bytes.Length);
                        tmpFs.Flush(true);
                    }

                    File.Replace(tmpPath, path, bakPath, ignoreMetadataErrors: true);
                }
                catch (FileNotFoundException)
                {
                    TryRecoverAfterReplaceFailure(path, tmpPath, bakPath);
                    reloadFailed = true;
                    return false;
                }
                catch (IOException)
                {
                    TryRecoverAfterReplaceFailure(path, tmpPath, bakPath);
                    reloadFailed = true;
                    return false;
                }
                catch (UnauthorizedAccessException)
                {
                    TryRecoverAfterReplaceFailure(path, tmpPath, bakPath);
                    reloadFailed = true;
                    return false;
                }
                catch
                {
                    TryRecoverAfterReplaceFailure(path, tmpPath, bakPath);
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
                    _mergeDefaultDocsOnNextSave = false;
                    SyncSdkAfterWriteLocked(writtenJson, writtenBusiness, out externalReloadedAfterSave);
                    return true;
                }

                // R8-H7: Non-destructive rollback. Preserve whatever currently occupies `path` in `rbPath`
                // so a second external edit saved between the primary File.Replace and rollback is NEVER lost!
                string rbPath = path + ".mpp." + token + ".rb.bak";
                string rb2Path = path + ".mpp." + token + ".rb2.bak";
                string restoredText = evictedText;
                bool restoredReadOk = bakReadOk;
                try
                {
                    if (File.Exists(bakPath))
                    {
                        File.Replace(bakPath, path, rbPath, ignoreMetadataErrors: true);
                        bool rbReadOk = TryReadTextShared(rbPath, out string displacedDuringRollback);
                        if (rbReadOk && string.Equals(displacedDuringRollback, writtenJson, StringComparison.Ordinal))
                        {
                            // Clean rollback: our own writtenJson was displaced; E1 is now live at `path`.
                            TryDeleteQuietly(rbPath);
                        }
                        else if (File.Exists(rbPath))
                        {
                            // A newer external edit E2 arrived after the first replace! Restore E2 over E1
                            // while preserving whatever is displaced in rb2Path so no third edit can be lost either.
                            File.Replace(rbPath, path, rb2Path, ignoreMetadataErrors: true);
                            bool rb2ReadOk = TryReadTextShared(rb2Path, out string displacedByE2);
                            if (rb2ReadOk && string.Equals(displacedByE2, evictedText, StringComparison.Ordinal))
                            {
                                TryDeleteQuietly(rb2Path);
                                restoredText = displacedDuringRollback;
                                restoredReadOk = rbReadOk;
                            }
                            else
                            {
                                // A third concurrent edit intervened; leave rb2Path intact for recovery and fail closed.
                                reloadFailed = true;
                                ClearValidatedSnapshotLocked();
                                return false;
                            }
                        }
                    }
                }
                catch
                {
                    // Keep backup files intact on disk as recovery copies if restore fails.
                    reloadFailed = true;
                    ClearValidatedSnapshotLocked();
                    return false;
                }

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

                _cfg.ReloadIfChanged();
                _lastSyncedSdkRev = _cfg.Revision;
                _adapterRev++;
                if (BusinessMapsEqual(evictedMap, _cfg.All))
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
                externalReloadedAfterSave = false;
                _cfg.ReloadIfChanged();
                _lastSyncedSdkRev = _cfg.Revision;
                _adapterRev++;
                if (BusinessMapsEqual(writtenBusiness, _cfg.All))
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
                var merged = diskMap != null
                    ? new Dictionary<string, object>(diskMap, StringComparer.Ordinal)
                    : new Dictionary<string, object>(StringComparer.Ordinal);
                businessSnapshot = new Dictionary<string, object>(StringComparer.Ordinal);

                var currentAll = _cfg.All;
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

                if (merged.TryGetValue(ModConfig.CommentsKey, out object comments) && merged.Count > 1)
                {
                    var ordered = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (var pair in merged)
                    {
                        if (string.Equals(pair.Key, ModConfig.CommentsKey, StringComparison.Ordinal)) continue;
                        ordered[pair.Key] = pair.Value;
                    }
                    ordered[ModConfig.CommentsKey] = comments;
                    return CesiumJson.SerializePretty(ordered);
                }

                return CesiumJson.SerializePretty(merged);
            }
        }

        private static bool TryReadTextShared(string path, out string text)
        {
            text = null;
            try
            {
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

        private static bool JsonValuesEqual(object a, object b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a.Equals(b)) return true;
            if (TryAsDouble(a, out double da) && TryAsDouble(b, out double db))
            {
                // ModConfig.Set stores float settings (e.g. heightOffset=0.18f) while JSON deserialization
                // returns double (0.18d); compare at float precision when either side is float so round-tripped
                // floats never trigger false external-edit mismatches!
                if (a is float || b is float)
                {
                    return ((float)da).Equals((float)db);
                }
                return da.Equals(db);
            }
            try
            {
                return string.Equals(CesiumJson.Serialize(a), CesiumJson.Serialize(b), StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }

        private static bool TryAsDouble(object v, out double d)
        {
            switch (v)
            {
                case int i: d = i; return true;
                case long l: d = l; return true;
                case float f: d = f; return true;
                case double dd: d = dd; return true;
                case decimal m: d = (double)m; return true;
                case short s: d = s; return true;
                case byte b: d = b; return true;
                case sbyte sb: d = sb; return true;
                case ushort us: d = us; return true;
                case uint ui: d = ui; return true;
                default: d = 0d; return false;
            }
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

        internal static void ResetCoordinatorForTests() => Coordinator.ResetState();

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

        public static PredictorSettings Load(ModConfig config, bool isInitial, out bool saveOk, PredictorSettings fallbackOnError = null)
        {
            var adapter = GetAdapter(config);
            return Coordinator.Load(
                adapter,
                isInitial,
                NormalizeHotkeyOrNull,
                (s, pickerDefault) => ApplyDefaultsAndDocs(config, adapter, pickerDefault),
                out saveOk,
                fallbackOnError);
        }

        public static ConfigPersistenceCoordinator.StylePersistOutcome ApplyStyleMutationAndPersist(
            ModConfig config,
            PredictorSettings currentSettings,
            StylePendingPatch pendingPatch,
            Action<PredictorSettings> mutate,
            bool isFullReset)
        {
            var adapter = GetAdapter(config);
            return Coordinator.ApplyStyleMutationAndPersist(
                adapter,
                currentSettings,
                pendingPatch,
                mutate,
                isFullReset,
                NormalizeHotkeyOrNull);
        }

        public static bool SaveStylePatch(ModConfig config, StylePendingPatch patch, out PredictorSettings mergedFromDisk)
        {
            var adapter = GetAdapter(config);
            return Coordinator.SaveStylePatch(adapter, patch, NormalizeHotkeyOrNull, out mergedFromDisk);
        }

        public static bool SaveStylePatch(ModConfig config, StylePendingPatch patch)
        {
            return SaveStylePatch(config, patch, out _);
        }

        private static void ApplyDefaultsAndDocs(ModConfig cfg, ModConfigStoreAdapter adapter, string pickerDefault = "F10")
        {
            adapter?.MarkDefaultDocsApplied();
            RegisterDefault(cfg, "enabled", true, ConfigDoc.Of(
                "是否启用怪物寻路预测模组",
                "是否啟用怪物尋路預測模組",
                "Enable the Monster Path Predictor mod"));

            RegisterDefault(cfg, "previewSteps", 12, ConfigDoc.Of(
                "点击怪物后向前延伸预测的格数 X（范围 1-30，默认 12）",
                "點擊怪物後向前延伸預測的格數 X（範圍 1-30，預設 12）",
                "Number of tiles (X) to forecast ahead from the selected monster (1-30, default 12)"));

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

            RegisterDefault(cfg, "clickRadius", 28.0f, ConfigDoc.Of(
                "点击怪物模型外缘时的容差半径（像素，8-120；点在模型内部直接命中）",
                "點擊怪物模型外緣時的容差半徑（像素，8-120；點在模型內部直接命中）",
                "Near-miss tolerance radius outside monster sprite bounds in pixels (8-120)"));

            RegisterDefault(cfg, "configVersion", 3, ConfigDoc.Of(
                "内部配置架构版本号（自动迁移用，请勿手动修改）",
                "內部設定架構版本號（自動遷移用，請勿手動修改）",
                "Internal config schema version for one-time migrations"));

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
