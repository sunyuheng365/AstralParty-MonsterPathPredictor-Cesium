using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    [Collection("PlatformProfileState")]
    public class ConfigMigrationLogicTests
    {
        private static string FakeNormalizeKey(string raw)
        {
            if (!ConfigMigrationLogic.IsSingleNamedKeyToken(raw)) return null;
            string t = raw.Trim();
            if (t.Equals("F8", System.StringComparison.OrdinalIgnoreCase)) return "F8";
            if (t.Equals("F10", System.StringComparison.OrdinalIgnoreCase)) return "F10";
            if (t.Equals("F7", System.StringComparison.OrdinalIgnoreCase)) return "F7";
            if (t.Equals("Escape", System.StringComparison.OrdinalIgnoreCase)) return "Escape";
            return null;
        }

        [Theory]
        [InlineData("F10", true)]
        [InlineData("  Escape ", true)]
        [InlineData("F10, F10", false)]
        [InlineData("F8,Escape", false)]
        [InlineData("123", false)]
        [InlineData("-1", false)]
        [InlineData("", false)]
        [InlineData("   ", false)]
        public void ValidatesSingleNamedKeyTokensStrictly(string raw, bool expected)
        {
            Assert.Equal(expected, ConfigMigrationLogic.IsSingleNamedKeyToken(raw));
        }

        [Theory]
        [InlineData(false, null)]
        [InlineData(true, "")]
        [InlineData(true, "F8")]
        [InlineData(true, "InvalidKey")]
        public void PreventsF10CollisionWhenLegacyClearHotkeyIsF10(bool hasPickerKey, string rawPickerKey)
        {
            var plan = ConfigMigrationLogic.PlanMigration(
                hasAnyKnownKey: true,
                existingVersion: 2,
                hasPickerKey: hasPickerKey,
                rawPickerKey: rawPickerKey,
                normalizedClearKey: "F10",
                normalizeHotkeyOrNull: FakeNormalizeKey);

            Assert.True(plan.NeedsMigration);
            Assert.Equal(3, plan.TargetVersion);
            // Explicitly persists F8 so defaults cannot later assign F10 and collide with ClearHotkey=F10
            Assert.Equal("F8", plan.SetPickerHotkeyTo);
        }

        [Fact]
        public void MigratesLegacyF8AndSparseConfigsToF10WhilePreservingCustomHotkeyAndIdempotency()
        {
            Assert.Contains("heightOffset", ConfigMigrationLogic.AllKnownLegacyKeys);
            Assert.Contains("fontSize", ConfigMigrationLogic.AllKnownLegacyKeys);

            // Sparse v1 config with no pickerHotkey -> migrates to F10 and clearOnEmptyClick=false
            var sparse = ConfigMigrationLogic.PlanMigration(true, 1, false, null, "Escape", FakeNormalizeKey);
            Assert.True(sparse.NeedsMigration);
            Assert.True(sparse.SetClearOnEmptyClickFalse);
            Assert.Equal("F10", sparse.SetPickerHotkeyTo);
            Assert.Equal(3, sparse.TargetVersion);

            // Custom user pickerHotkey F7 preserved untouched
            var custom = ConfigMigrationLogic.PlanMigration(true, 2, true, "F7", "Escape", FakeNormalizeKey);
            Assert.True(custom.NeedsMigration);
            Assert.False(custom.SetClearOnEmptyClickFalse);
            Assert.Null(custom.SetPickerHotkeyTo);

            // Second pass on v3 is a no-op
            var v3 = ConfigMigrationLogic.PlanMigration(true, 3, true, "F8", "Escape", FakeNormalizeKey);
            Assert.False(v3.NeedsMigration);
        }

        [Fact]
        public void SparseV3WithClearHotkeyF10NeverCollidesPickerHotkey()
        {
            ConfigMigrationLogic.ResolveEffectiveHotkeys(
                rawClearKey: "F10",
                rawPickerKey: null,
                FakeNormalizeKey,
                out string effectiveClear,
                out string effectivePicker,
                out string registeredDefault);

            Assert.Equal("F10", effectiveClear);
            Assert.Equal("F8", registeredDefault);
            Assert.Equal("F8", effectivePicker);

            // Explicit same-key collision F10/F10 also resolves cleanly
            ConfigMigrationLogic.ResolveEffectiveHotkeys(
                rawClearKey: "F10",
                rawPickerKey: "F10",
                FakeNormalizeKey,
                out effectiveClear,
                out effectivePicker,
                out registeredDefault);
            Assert.Equal("F10", effectiveClear);
            Assert.Equal("F8", effectivePicker);
        }

        [Fact]
        public void StylePendingPatchPreservesUnsavedLocalEditsAcrossExternalReloadAndFullReset()
        {
            var patch = new StylePendingPatch();
            var initial = new PredictorSettings();
            var afterLocalWidthEdit = initial.Clone();
            afterLocalWidthEdit.LineWidth = 6.5f;

            // Local LineWidth edit fails to save -> recorded in patch
            patch.RecordDiff(initial, afterLocalWidthEdit);
            Assert.True(patch.HasPending);
            Assert.Single(patch.Entries);
            Assert.Equal(6.5f, patch.Entries["lineWidth"]);

            // External disk edit changes FontSize=24 while disk still has LineWidth=4.5
            var reloadedFromDisk = new PredictorSettings { FontSize = 24, LineWidth = 4.5f };
            patch.ApplyTo(reloadedFromDisk);
            Assert.Equal(24, reloadedFromDisk.FontSize);
            Assert.Equal(6.5f, reloadedFromDisk.LineWidth);

            // Second local edit changes DashSpeed=40 before retry
            var beforeSecond = reloadedFromDisk.Clone();
            reloadedFromDisk.DashSpeed = 40f;
            patch.RecordDiff(beforeSecond, reloadedFromDisk);
            Assert.Equal(2, patch.Entries.Count);
            Assert.Equal(6.5f, patch.Entries["lineWidth"]);
            Assert.Equal(40f, patch.Entries["dashSpeed"]);
            Assert.False(patch.Entries.ContainsKey("fontSize")); // External edit NOT overwritten!

            // Explicit full reset queues exact 21 route-style keys (deliberately EXCLUDING previewSteps so a
            // failed style reset never overwrites an external previewSteps edit!).
            patch.Clear();
            Assert.False(patch.HasPending);
            var resetWithCustomDepth = new PredictorSettings { PreviewSteps = 20 };
            resetWithCustomDepth.ResetStyleToDefaults();
            patch.RecordAllStyleKeys(resetWithCustomDepth);
            Assert.True(patch.HasPending);
            Assert.Equal(21, patch.Entries.Count);
            Assert.True(patch.Entries.ContainsKey("showLandingThreatHints"));
            Assert.Equal(false, patch.Entries["hideDirectDamageHints"]);
            Assert.Equal(false, patch.Entries["compactLandingCards"]);
            Assert.Equal("default", patch.Entries["landingCardStyle"]);
            Assert.Equal("white", patch.Entries["landingCardGlassTone"]);
            Assert.False(patch.Entries.ContainsKey("previewSteps"));

            // Simulate failed reset followed by external previewSteps=8 edit on disk -> replay preserves 8!
            var externalAfterFailedReset = new PredictorSettings { PreviewSteps = 8, LineWidth = 9.0f };
            patch.ApplyTo(externalAfterFailedReset);
            Assert.Equal(8, externalAfterFailedReset.PreviewSteps);
            Assert.Equal(4.5f, externalAfterFailedReset.LineWidth);
        }

        private sealed class FakeConfigStore : IConfigStore
        {
            public readonly System.Collections.Generic.Dictionary<string, object> Disk =
                new System.Collections.Generic.Dictionary<string, object>(System.StringComparer.Ordinal);
            private System.Collections.Generic.Dictionary<string, object> _mem =
                new System.Collections.Generic.Dictionary<string, object>(System.StringComparer.Ordinal);
            private long _diskRevision;
            private long _memRevision;
            private bool _diskChangedExternally;
            private bool _memDirty;
            public bool FailSave;
            public bool ThrowOnReload;
            public bool FailReloadParse;
            public bool FailCommitParse;
            public bool ThrowOnHas;
            public bool ThrowOnSet;
            public int ReloadCallCount;
            public int CommitAttemptCount;
            public System.Action<FakeConfigStore> OnBeforeCommit;

            public long StoreRevision => _memRevision;

            public void SeedDisk(string key, object value)
            {
                Disk[key] = value;
                _mem[key] = value;
                _diskRevision++;
                _memRevision = _diskRevision;
            }

            public void ExternalEditDisk(string key, object value)
            {
                Disk[key] = value;
                _diskRevision++;
                _diskChangedExternally = true;
            }

            public bool Has(string key)
            {
                if (ThrowOnHas) throw new System.InvalidOperationException("simulated Has failure");
                return _mem.ContainsKey(key);
            }
            public bool TryGetInt(string key, out int value)
            {
                value = 0;
                if (!_mem.TryGetValue(key, out var v) || v == null) return false;
                if (v is int i) { value = i; return true; }
                if (v is long l && l >= int.MinValue && l <= int.MaxValue) { value = (int)l; return true; }
                if (v is string s) return int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out value);
                return false;
            }
            public bool GetBool(string key, bool defaultValue) => _mem.TryGetValue(key, out var v) && v is bool b ? b : defaultValue;
            public int GetInt(string key, int defaultValue) => TryGetInt(key, out int i) ? i : defaultValue;
            public float GetFloat(string key, float defaultValue) => _mem.TryGetValue(key, out var v) && v is float f ? f : defaultValue;
            public string GetString(string key, string defaultValue) => _mem.TryGetValue(key, out var v) && v is string s ? s : defaultValue;
            public void Set(string key, bool value) { if (ThrowOnSet) throw new System.InvalidOperationException("simulated Set failure"); _mem[key] = value; _memDirty = true; }
            public void Set(string key, int value) { if (ThrowOnSet) throw new System.InvalidOperationException("simulated Set failure"); _mem[key] = value; _memDirty = true; }
            public void Set(string key, float value) { if (ThrowOnSet) throw new System.InvalidOperationException("simulated Set failure"); _mem[key] = value; _memDirty = true; }
            public void Set(string key, string value) { if (ThrowOnSet) throw new System.InvalidOperationException("simulated Set failure"); _mem[key] = value; _memDirty = true; }

            public ConfigReloadStatus ReloadIfChanged()
            {
                ReloadCallCount++;
                if (ThrowOnReload) throw new System.IO.IOException("simulated disk read error");
                if (FailReloadParse) return ConfigReloadStatus.Failed;
                if (!_diskChangedExternally) return ConfigReloadStatus.Unchanged;
                _mem = new System.Collections.Generic.Dictionary<string, object>(Disk, System.StringComparer.Ordinal);
                _memRevision = _diskRevision;
                _diskChangedExternally = false;
                _memDirty = false;
                return ConfigReloadStatus.Reloaded;
            }

            private bool WriteDisk()
            {
                if (FailSave) return false;
                Disk.Clear();
                foreach (var kv in _mem) Disk[kv.Key] = kv.Value;
                _diskRevision++;
                _memRevision = _diskRevision;
                _memDirty = false;
                return true;
            }

            public bool TrySaveIfRevisionMatches(
                long expectedRevision,
                bool onlyIfDirty,
                out bool revisionConflict,
                out bool reloadFailed,
                out bool externalReloadedAfterSave)
            {
                CommitAttemptCount++;
                revisionConflict = false;
                reloadFailed = false;
                externalReloadedAfterSave = false;
                OnBeforeCommit?.Invoke(this);
                if (FailCommitParse || FailReloadParse)
                {
                    reloadFailed = true;
                    return false;
                }
                if (_diskRevision != expectedRevision)
                {
                    revisionConflict = true;
                    return false;
                }
                if (onlyIfDirty && !_memDirty)
                {
                    return true;
                }
                return WriteDisk();
            }
        }

        [Fact]
        public void ProductionConfigCoordinatorHandlesNullStoreFailedMigrationRetryAndConcurrentExternalEdits()
        {
            var coord = new ConfigPersistenceCoordinator();
            var patch = new StylePendingPatch();

            // 1. Null storage MUST report saveOk=false on both Load and style edits while retaining pending patch.
            var nullSettings = coord.Load(null, isInitial: true, FakeNormalizeKey, null, out bool nullLoadSaveOk);
            Assert.False(nullLoadSaveOk);
            var nullEdit = coord.ApplyStyleMutationAndPersist(null, nullSettings, patch, s => s.LineWidth = 7.0f, isFullReset: false, FakeNormalizeKey);
            Assert.True(nullEdit.SaveAttempted);
            Assert.False(nullEdit.SaveOk);
            Assert.True(patch.HasPending);
            patch.Clear();

            // 2. Legacy v1 config migration with failed initial Save(): migration stays pending and disk stays untouched.
            var store = new FakeConfigStore { FailSave = true };
            store.SeedDisk("configVersion", 1);
            store.SeedDisk("pickerHotkey", "F8");
            store.SeedDisk("clearHotkey", "Escape");
            store.SeedDisk("clearOnEmptyClick", true);
            store.SeedDisk("lineWidth", 4.5f);
            store.SeedDisk("fontSize", 18);
            store.SeedDisk("previewSteps", 12);

            var loaded = coord.Load(store, isInitial: true, FakeNormalizeKey, null, out bool initSaveOk);
            Assert.False(initSaveOk);
            Assert.True(coord.HasPendingMigrationSave);
            Assert.Equal("F10", loaded.PickerHotkey);
            Assert.Equal(1, (int)store.Disk["configVersion"]); // Disk unchanged on failed save

            // 3. User edits lineWidth=7.0 while Save() still fails -> patch retained, disk unchanged.
            var r1 = coord.ApplyStyleMutationAndPersist(store, loaded, patch, s => s.LineWidth = 7.0f, isFullReset: false, FakeNormalizeKey);
            Assert.False(r1.SaveOk);
            Assert.True(patch.HasPending);
            Assert.Equal(4.5f, (float)store.Disk["lineWidth"]);

            // 4. External editor modifies fontSize=24 and previewSteps=16 on disk BEFORE next edit.
            store.ExternalEditDisk("fontSize", 24);
            store.ExternalEditDisk("previewSteps", 16);

            // 5. Simulate an additional external edit arriving BETWEEN the pre-mutate reload and commit!
            bool injectedGap = false;
            store.OnBeforeCommit = st =>
            {
                if (!injectedGap)
                {
                    injectedGap = true;
                    st.ExternalEditDisk("gapLength", 14.0f);
                }
            };

            // Save now succeeds: MUST preserve fontSize=24, previewSteps=16, gapLength=14.0,
            // apply pending lineWidth=7.0 + new dashSpeed=44.0, AND commit the pending v1->v3 migration!
            store.FailSave = false;
            var r2 = coord.ApplyStyleMutationAndPersist(store, r1.Settings, patch, s => s.DashSpeed = 44.0f, isFullReset: false, FakeNormalizeKey);
            Assert.True(r2.SaveOk);
            Assert.False(patch.HasPending);
            Assert.False(coord.HasPendingMigrationSave);

            Assert.Equal(3, (int)store.Disk["configVersion"]);
            Assert.Equal("F10", (string)store.Disk["pickerHotkey"]);
            Assert.False((bool)store.Disk["clearOnEmptyClick"]);
            Assert.Equal(7.0f, (float)store.Disk["lineWidth"]);
            Assert.Equal(44.0f, (float)store.Disk["dashSpeed"]);
            Assert.Equal(24, (int)store.Disk["fontSize"]);
            Assert.Equal(16, (int)store.Disk["previewSteps"]);
            Assert.Equal(14.0f, (float)store.Disk["gapLength"]);
            Assert.Equal(14.0f, r2.Settings.GapLength);
            Assert.Equal(24, r2.Settings.FontSize);
            Assert.Equal(16, r2.Settings.PreviewSteps);

            // 6. Reload failure aborts save cleanly without clobbering disk and retains pending edit for later retry.
            store.OnBeforeCommit = null;
            store.ThrowOnReload = true;
            var r3 = coord.ApplyStyleMutationAndPersist(store, r2.Settings, patch, s => s.DashLength = 20.0f, isFullReset: false, FakeNormalizeKey);
            Assert.True(r3.ReloadFailed);
            Assert.False(r3.SaveOk);
            Assert.True(patch.HasPending);
            Assert.False(store.Disk.ContainsKey("dashLength"));
            store.ThrowOnReload = false;
            int reloadsBeforeOrdinary = store.ReloadCallCount;
            var r4 = coord.ApplyStyleMutationAndPersist(store, r3.Settings, patch, _ => { }, isFullReset: false, FakeNormalizeKey);
            Assert.True(r4.SaveOk);
            Assert.False(patch.HasPending);
            Assert.Equal(20.0f, (float)store.Disk["dashLength"]);
            // R6 Perf #3: unconflicted style click performs exactly ONE ReloadIfChanged() read!
            Assert.Equal(1, store.ReloadCallCount - reloadsBeforeOrdinary);
        }

        [Fact]
        public void CommitTimeRevisionConflictRetriesWithoutLosingExternalEditAndLoadErrorsFallBackCleanly()
        {
            var coord = new ConfigPersistenceCoordinator();
            var patch = new StylePendingPatch();
            var store = new FakeConfigStore();
            store.SeedDisk("configVersion", 3);
            store.SeedDisk("pickerHotkey", "F10");
            store.SeedDisk("clearHotkey", "Escape");
            store.SeedDisk("lineWidth", 4.5f);
            store.SeedDisk("heightOffset", 0.18f);

            var current = coord.Load(store, isInitial: true, FakeNormalizeKey, null, out bool initOk);
            Assert.True(initOk);

            // R6-H13: Inject an external edit AFTER ReloadIfChanged() returns and IMMEDIATELY BEFORE commit!
            bool injectedConflict = false;
            store.OnBeforeCommit = st =>
            {
                if (!injectedConflict)
                {
                    injectedConflict = true;
                    st.ExternalEditDisk("heightOffset", 0.65f);
                }
            };

            var res = coord.ApplyStyleMutationAndPersist(store, current, patch, s => s.LineWidth = 8.0f, isFullReset: false, FakeNormalizeKey);
            Assert.True(injectedConflict);
            Assert.True(store.CommitAttemptCount >= 2);
            Assert.True(res.SaveOk);
            Assert.False(patch.HasPending);
            Assert.Equal(8.0f, (float)store.Disk["lineWidth"]);
            Assert.Equal(0.65f, (float)store.Disk["heightOffset"]); // Concurrent edit preserved!
            Assert.Equal(0.65f, res.Settings.HeightOffset);

            // R6-L10: Calling ApplyStyleMutationAndPersist with pendingPatch=null MUST still persist the edit!
            store.OnBeforeCommit = null;
            var nullPatchRes = coord.ApplyStyleMutationAndPersist(store, res.Settings, pendingPatch: null, s => s.DashSpeed = 52.0f, isFullReset: false, FakeNormalizeKey);
            Assert.True(nullPatchRes.SaveAttempted);
            Assert.True(nullPatchRes.SaveOk);
            Assert.Equal(52.0f, (float)store.Disk["dashSpeed"]);

            // R6-M22: Throwing Has() on first load returns clamped defaults cleanly with saveOk=false.
            var brokenStore = new FakeConfigStore { ThrowOnHas = true };
            var firstFallback = coord.Load(brokenStore, isInitial: true, FakeNormalizeKey, null, out bool brokenInitOk);
            Assert.False(brokenInitOk);
            Assert.Equal("F10", firstFallback.PickerHotkey);
            Assert.True(coord.HasPendingMigrationSave);

            // R6-M22: Throwing Set() during migration on reload preserves fallbackOnError without crashing.
            var migStore = new FakeConfigStore { ThrowOnSet = true };
            migStore.SeedDisk("configVersion", 1);
            migStore.SeedDisk("pickerHotkey", "F8");
            var prevAccepted = new PredictorSettings { LineWidth = 6.5f, PreviewSteps = 18 };
            var reloadFallback = coord.Load(migStore, isInitial: false, FakeNormalizeKey, null, out bool migOk, fallbackOnError: prevAccepted);
            Assert.False(migOk);
            Assert.Equal(6.5f, reloadFallback.LineWidth);
            Assert.Equal(18, reloadFallback.PreviewSteps);
            Assert.True(coord.HasPendingMigrationSave);
        }

        [Fact]
        public void NonThrowingParseFailureMalformedSchemaVersionAndMigrationCommitConflictAreHandledSafely()
        {
            var coord = new ConfigPersistenceCoordinator();
            var patch = new StylePendingPatch();
            var store = new FakeConfigStore();
            store.SeedDisk("configVersion", 3);
            store.SeedDisk("pickerHotkey", "F8");
            store.SeedDisk("clearHotkey", "Escape");
            store.SeedDisk("clearOnEmptyClick", true);
            store.SeedDisk("lineWidth", 4.5f);
            store.SeedDisk("fontSize", 18);

            var current = coord.Load(store, isInitial: false, FakeNormalizeKey, null, out bool loadOk);
            Assert.True(loadOk);

            // R6-H1: Non-throwing reload parse failure (like truncated config.json) MUST refuse to overwrite disk!
            store.FailReloadParse = true;
            var rFail1 = coord.ApplyStyleMutationAndPersist(store, current, patch, s => s.LineWidth = 6.0f, isFullReset: false, FakeNormalizeKey);
            Assert.True(rFail1.ReloadFailed);
            Assert.False(rFail1.SaveOk);
            Assert.True(patch.HasPending);
            Assert.Equal(4.5f, (float)store.Disk["lineWidth"]);

            // R6-H1: Commit-time truncation (valid during initial read, truncated before commit) also refuses to overwrite!
            store.FailReloadParse = false;
            store.FailCommitParse = true;
            var rFail2 = coord.ApplyStyleMutationAndPersist(store, rFail1.Settings, patch, _ => { }, isFullReset: false, FakeNormalizeKey);
            Assert.True(rFail2.ReloadFailed);
            Assert.False(rFail2.SaveOk);
            Assert.True(patch.HasPending);
            Assert.Equal(4.5f, (float)store.Disk["lineWidth"]);

            // Recovery once file becomes valid again commits pending edit with 1 ReloadIfChanged read (Perf #3).
            store.FailCommitParse = false;
            int reloadsBefore = store.ReloadCallCount;
            var rOk = coord.ApplyStyleMutationAndPersist(store, rFail2.Settings, patch, _ => { }, isFullReset: false, FakeNormalizeKey);
            Assert.False(rOk.ReloadFailed);
            Assert.True(rOk.SaveOk);
            Assert.False(patch.HasPending);
            Assert.Equal(6.0f, (float)store.Disk["lineWidth"]);
            Assert.Equal(1, store.ReloadCallCount - reloadsBefore);

            // R6-M4: Present but malformed configVersion ("oops") MUST NOT trigger destructive v1->v3 migration!
            var malformedStore = new FakeConfigStore();
            malformedStore.SeedDisk("configVersion", "oops");
            malformedStore.SeedDisk("clearOnEmptyClick", true);
            malformedStore.SeedDisk("pickerHotkey", "F8");
            malformedStore.SeedDisk("clearHotkey", "Escape");
            var malformedCoord = new ConfigPersistenceCoordinator();
            var malformedLoaded = malformedCoord.Load(malformedStore, isInitial: false, FakeNormalizeKey, null, out bool malformedOk);
            Assert.True(malformedOk);
            Assert.True(malformedLoaded.ClearOnEmptyClick);
            Assert.Equal("F8", malformedLoaded.PickerHotkey);
            Assert.Equal("oops", malformedStore.Disk["configVersion"]);
            Assert.Equal(0, malformedStore.CommitAttemptCount);

            // Direct PlanMigration overload check for present-but-unreadable version.
            var malformedPlan = ConfigMigrationLogic.PlanMigration(
                hasAnyKnownKey: true,
                hasVersionKey: true,
                hasValidVersion: false,
                existingVersion: 1,
                hasPickerKey: true,
                rawPickerKey: "F8",
                normalizedClearKey: "Escape",
                normalizeHotkeyOrNull: FakeNormalizeKey);
            Assert.False(malformedPlan.NeedsMigration);

            // R6-H2: Migration save inside Load() detects concurrent external edit at commit and preserves it!
            var migConflictStore = new FakeConfigStore();
            migConflictStore.SeedDisk("configVersion", 1);
            migConflictStore.SeedDisk("pickerHotkey", "F8");
            migConflictStore.SeedDisk("clearHotkey", "Escape");
            migConflictStore.SeedDisk("fontSize", 18);
            bool injectedFont = false;
            migConflictStore.OnBeforeCommit = st =>
            {
                if (!injectedFont)
                {
                    injectedFont = true;
                    st.ExternalEditDisk("fontSize", 30);
                }
            };
            var migConflictCoord = new ConfigPersistenceCoordinator();
            var migLoaded = migConflictCoord.Load(migConflictStore, isInitial: true, FakeNormalizeKey, null, out bool migSaveOk);
            Assert.True(injectedFont);
            Assert.True(migSaveOk);
            Assert.True(migConflictStore.CommitAttemptCount >= 2);
            Assert.Equal(3, (int)migConflictStore.Disk["configVersion"]);
            Assert.Equal("F10", (string)migConflictStore.Disk["pickerHotkey"]);
            Assert.Equal(30, (int)migConflictStore.Disk["fontSize"]);
            Assert.Equal(30, migLoaded.FontSize);
        }

        [Fact]
        public void R7_StrictJsonValidator_RejectsTrailingGarbage_And_FractionalOrNonPositiveConfigVersion()
        {
            // R7-C4: Trailing garbage after valid first JSON object MUST be rejected!
            Assert.False(ConfigMigrationLogic.ValidateStrictJsonObject("{\"a\":1} {\"fontSize\":30", out _, out _, out _));
            Assert.False(ConfigMigrationLogic.ValidateStrictJsonObject("{\"a\":1} trailing", out _, out _, out _));
            Assert.False(ConfigMigrationLogic.ValidateStrictJsonObject("[1,2,3]", out _, out _, out _));
            Assert.False(ConfigMigrationLogic.ValidateStrictJsonObject("{\"a\":01}", out _, out _, out _));
            Assert.True(ConfigMigrationLogic.ValidateStrictJsonObject("\uFEFF{\"configVersion\":3,\"nested\":{\"arr\":[1,-2.5e+2,true,false,null,\"\\u0041\\\"\"]}} ", out bool hasVer, out bool validVer, out int ver));
            Assert.True(hasVer);
            Assert.True(validVer);
            Assert.Equal(3, ver);

            // R7-M2: Fractional configVersion=1.00000000000000001 MUST NOT round to int 1; 0 and -1 MUST NOT migrate!
            Assert.True(ConfigMigrationLogic.ValidateStrictJsonObject("{\"configVersion\":1.00000000000000001}", out bool hasFrac, out bool validFrac, out _));
            Assert.True(hasFrac);
            Assert.False(validFrac);
            Assert.True(ConfigMigrationLogic.ValidateStrictJsonObject("{\"configVersion\":0}", out bool hasZero, out bool validZero, out int zeroVal));
            Assert.True(hasZero);
            Assert.True(validZero);
            Assert.Equal(0, zeroVal);

            var zeroPlan = ConfigMigrationLogic.PlanMigration(true, true, true, 0, true, "F8", "Escape", FakeNormalizeKey);
            Assert.False(zeroPlan.NeedsMigration);
            var negPlan = ConfigMigrationLogic.PlanMigration(true, true, true, -1, true, "F8", "Escape", FakeNormalizeKey);
            Assert.False(negPlan.NeedsMigration);
            var fracPlan = ConfigMigrationLogic.PlanMigration(true, true, false, 1, true, "F8", "Escape", FakeNormalizeKey);
            Assert.False(fracPlan.NeedsMigration);
        }

        [Fact]
        public void AstraR11_RawNumberTokenPreservation_StylePagerSaveWarning_And_TouchEntryRect()
        {
            // R11-M1 Core token extractor & splicer.
            string orig = "{\"configVersion\": 1.00000000000000001, \"future\": 18446744073709551615, \"fontSize\": 18}";
            var raw = ConfigMigrationLogic.ExtractTopLevelRawNumberTokens(orig);
            Assert.NotNull(raw);
            Assert.Equal("1.00000000000000001", raw["configVersion"]);
            Assert.Equal("18446744073709551615", raw["future"]);
            Assert.Equal("18", raw["fontSize"]);

            string reserialized = "{\n  \"configVersion\": 1,\n  \"future\": 1.8446744073709552E+19,\n  \"fontSize\": 22,\n  \"compactLandingCards\": true\n}";
            string spliced = ConfigMigrationLogic.SplicePreservedTopLevelNumberTokens(reserialized, raw, k => k != "fontSize");
            Assert.Contains("\"configVersion\": 1.00000000000000001", spliced);
            Assert.Contains("\"future\": 18446744073709551615", spliced);
            Assert.Contains("\"fontSize\": 22", spliced);
            Assert.Contains("\"compactLandingCards\": true", spliced);

            // R11-M2 persistent save-warning pager label & anchor-page retention across warning insertion.
            var warnLabels = PopupPagination.FormatStylePagerLabelCandidates(2, 2, hasSaveWarn: true);
            Assert.All(warnLabels, lbl => Assert.Contains("⚠", lbl));
            Assert.Contains("未保存", warnLabels[0]);
            var normalLabels = PopupPagination.FormatStylePagerLabelCandidates(2, 2, hasSaveWarn: false);
            Assert.All(normalLabels, lbl => Assert.DoesNotContain("⚠", lbl));

            var rowsNoWarn = PopupPagination.BuildStyleRows(24f, 180f, hasSaveWarn: false, out float gapNoWarn);
            var pagesNoWarn = PopupPagination.PaginateStyleRows(rowsNoWarn, gapNoWarn, 24f);
            var rowsWarn = PopupPagination.BuildStyleRows(24f, 180f, hasSaveWarn: true, out float gapWarn);
            var pagesWarn = PopupPagination.PaginateStyleRows(rowsWarn, gapWarn, 24f);
            int compactBefore = PopupPagination.ResolveStylePageIndexPreservingAnchor(rowsNoWarn, pagesNoWarn, PopupPagination.StyleRowKind.CompactLandingCardsToggle, 0);
            int compactAfter = PopupPagination.ResolveStylePageIndexPreservingAnchor(rowsWarn, pagesWarn, PopupPagination.StyleRowKind.CompactLandingCardsToggle, compactBefore);
            var sliceAfter = pagesWarn[compactAfter];
            bool foundOnAfterPage = false;
            for (int i = sliceAfter.StartIndex; i < sliceAfter.StartIndex + sliceAfter.Count; i++)
                if (rowsWarn[i].Kind == PopupPagination.StyleRowKind.CompactLandingCardsToggle) foundOnAfterPage = true;
            Assert.True(foundOnAfterPage);

            // R11-L4 shared touch-entry rect matches production (1214,10,56,26) at 1280x720.
            Assert.True(PopupPagination.TryComputeTouchEntryButtonRect(1280f, 720f, out LayoutRect tr));
            Assert.Equal(1214f, tr.XMin);
            Assert.Equal(10f, tr.YMin);
            Assert.Equal(56f, tr.Width);
            Assert.Equal(26f, tr.Height);
        }

#if HAS_GAME_REFS
        [Fact]
        public void RealModConfigAdapterProtectsTruncatedDiskFilePreservesExternalEditsAndSkipsMalformedVersion()
        {
            string tempDir = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "mpp_r6_cfg_" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(tempDir);
            try
            {
                string cfgPath = System.IO.Path.Combine(tempDir, "config.json");
                string modId = "TestMpp_" + System.Guid.NewGuid().ToString("N");
                MonsterPathPredictor.Config.PredictorConfig.ResetCoordinatorForTests();

                // 1. Fresh install creates config.json with _comments and defaults cleanly.
                var cfg = CesiumLoader.SDK.Configuration.ModConfig.ForModId(modId, tempDir);
                var initSettings = MonsterPathPredictor.Config.PredictorConfig.Load(cfg, isInitial: true, out bool initOk);
                Assert.True(initOk);
                Assert.True(System.IO.File.Exists(cfgPath));
                string initialJson = System.IO.File.ReadAllText(cfgPath);
                Assert.Contains("\"_comments\"", initialJson);

                // 2. R6-H1: Leave config.json truncated to invalid JSON, then attempt a lineWidth edit!
                string truncated = "{\"pickerHotkey\":";
                System.IO.File.WriteAllText(cfgPath, truncated);
                var patch = new StylePendingPatch();
                var truncOutcome = MonsterPathPredictor.Config.PredictorConfig.ApplyStyleMutationAndPersist(
                    cfg,
                    initSettings,
                    patch,
                    s => s.LineWidth = 7.5f,
                    isFullReset: false);
                Assert.True(truncOutcome.ReloadFailed);
                Assert.False(truncOutcome.SaveOk);
                Assert.True(patch.HasPending);
                // Disk MUST STILL contain the exact truncated text untouched!
                Assert.Equal(truncated, System.IO.File.ReadAllText(cfgPath));

                // 2b. R7-C4: Trailing garbage after valid JSON object MUST also refuse overwrite!
                string trailingGarbage = "{\"configVersion\":3,\"fontSize\":20} {\"fontSize\":30";
                System.IO.File.WriteAllText(cfgPath, trailingGarbage);
                var trailingOutcome = MonsterPathPredictor.Config.PredictorConfig.ApplyStyleMutationAndPersist(
                    cfg,
                    truncOutcome.Settings,
                    patch,
                    _ => { },
                    isFullReset: false);
                Assert.True(trailingOutcome.ReloadFailed);
                Assert.False(trailingOutcome.SaveOk);
                Assert.True(patch.HasPending);
                Assert.Equal(trailingGarbage, System.IO.File.ReadAllText(cfgPath));

                // 3. Editor finishes writing valid JSON with fontSize=30, custom key, AND custom _comments translation; retry commits & preserves ALL!
                string externalValid = "{\"_comments\":{\"enabled\":{\"zh\":\"自定义开关\",\"en\":\"Custom toggle\"}},\"configVersion\":3,\"pickerHotkey\":\"F10\",\"clearHotkey\":\"Escape\",\"fontSize\":30,\"lineWidth\":4.5,\"customUserNote\":\"keep-me\"}";
                System.IO.File.WriteAllText(cfgPath, externalValid);
                var recoveredOutcome = MonsterPathPredictor.Config.PredictorConfig.ApplyStyleMutationAndPersist(
                    cfg,
                    trailingOutcome.Settings,
                    patch,
                    _ => { },
                    isFullReset: false);
                Assert.False(recoveredOutcome.ReloadFailed);
                Assert.True(recoveredOutcome.SaveOk);
                Assert.False(patch.HasPending);
                Assert.Equal(30, recoveredOutcome.Settings.FontSize);
                Assert.Equal(7.5f, recoveredOutcome.Settings.LineWidth);
                string finalJson = System.IO.File.ReadAllText(cfgPath);
                Assert.Contains("\"fontSize\": 30", finalJson);
                Assert.Contains("\"lineWidth\": 7.5", finalJson);
                Assert.Contains("\"customUserNote\": \"keep-me\"", finalJson);
                // R7-M3: Existing non-empty user _comments translation MUST be preserved!
                Assert.Contains("Custom toggle", finalJson);
                Assert.Contains("自定义开关", finalJson);

                // 4. R6-M4 + R7-M2: Malformed ("oops"), fractional (1.00000000000000001), and zero (0) configVersion MUST NOT run destructive v1->v3 migration!
                string[] badVersions = { "\"oops\"", "1.00000000000000001", "0", "-1" };
                for (int i = 0; i < badVersions.Length; i++)
                {
                    string modIdBad = "TestMppMalformed_" + i + "_" + System.Guid.NewGuid().ToString("N");
                    string tempDirBad = System.IO.Path.Combine(tempDir, "malformed_" + i);
                    System.IO.Directory.CreateDirectory(tempDirBad);
                    string cfgPathBad = System.IO.Path.Combine(tempDirBad, "config.json");
                    string badJson = "{\"configVersion\":" + badVersions[i] + ",\"clearOnEmptyClick\":true,\"pickerHotkey\":\"F8\",\"clearHotkey\":\"Escape\"}";
                    System.IO.File.WriteAllText(cfgPathBad, badJson);
                    MonsterPathPredictor.Config.PredictorConfig.ResetCoordinatorForTests();
                    var cfgBad = CesiumLoader.SDK.Configuration.ModConfig.ForModId(modIdBad, tempDirBad);
                    var badSettings = MonsterPathPredictor.Config.PredictorConfig.Load(cfgBad, isInitial: false, out bool badOk);
                    Assert.True(badOk);
                    Assert.True(badSettings.ClearOnEmptyClick);
                    Assert.Equal("F8", badSettings.PickerHotkey);
                    Assert.Equal(badJson, System.IO.File.ReadAllText(cfgPathBad));
                }

                // 5. Astra R11-M1: Saving compactLandingCards=true preserves raw configVersion=1.00000000000000001
                // and future=18446744073709551615 verbatim so subsequent load does NOT trigger unintended v1->v3 migration!
                string tempDirPrec = System.IO.Path.Combine(tempDir, "r11_precision");
                System.IO.Directory.CreateDirectory(tempDirPrec);
                string cfgPathPrec = System.IO.Path.Combine(tempDirPrec, "config.json");
                string modIdPrec = "TestMppR11Prec_" + System.Guid.NewGuid().ToString("N");
                string precJson = "{\"configVersion\":1.00000000000000001,\"clearOnEmptyClick\":true,\"pickerHotkey\":\"F8\",\"clearHotkey\":\"Escape\",\"future\":18446744073709551615}";
                System.IO.File.WriteAllText(cfgPathPrec, precJson);
                MonsterPathPredictor.Config.PredictorConfig.ResetCoordinatorForTests();
                var cfgPrec = CesiumLoader.SDK.Configuration.ModConfig.ForModId(modIdPrec, tempDirPrec);
                var precLoaded1 = MonsterPathPredictor.Config.PredictorConfig.Load(cfgPrec, isInitial: true, out bool precOk1);
                Assert.True(precOk1);
                Assert.True(precLoaded1.ClearOnEmptyClick);
                Assert.Equal("F8", precLoaded1.PickerHotkey);
                Assert.False(precLoaded1.CompactLandingCards);

                var precPatch = new StylePendingPatch();
                var precSave = MonsterPathPredictor.Config.PredictorConfig.ApplyStyleMutationAndPersist(
                    cfgPrec, precLoaded1, precPatch, s => s.CompactLandingCards = true, isFullReset: false);
                Assert.True(precSave.SaveOk);
                string savedPrecJson = System.IO.File.ReadAllText(cfgPathPrec);
                Assert.Contains("1.00000000000000001", savedPrecJson);
                Assert.Contains("18446744073709551615", savedPrecJson);
                Assert.Contains("\"compactLandingCards\": true", savedPrecJson);

                CesiumLoader.SDK.Configuration.ModConfig.ClearCache();
                MonsterPathPredictor.Config.PredictorConfig.ResetCoordinatorForTests();
                var cfgPrec2 = CesiumLoader.SDK.Configuration.ModConfig.ForModId(modIdPrec + "_r2", tempDirPrec);
                var precLoaded2 = MonsterPathPredictor.Config.PredictorConfig.Load(cfgPrec2, isInitial: true, out bool precOk2);
                Assert.True(precOk2);
                Assert.True(precLoaded2.ClearOnEmptyClick);
                Assert.Equal("F8", precLoaded2.PickerHotkey);
                Assert.True(precLoaded2.CompactLandingCards);
                string reloadedPrecJson = System.IO.File.ReadAllText(cfgPathPrec);
                Assert.Contains("1.00000000000000001", reloadedPrecJson);
                Assert.Contains("18446744073709551615", reloadedPrecJson);
            }
            finally
            {
                CesiumLoader.SDK.Configuration.ModConfig.ClearCache();
                MonsterPathPredictor.Config.PredictorConfig.ResetCoordinatorForTests();
                try { System.IO.Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
#endif
    }
}
