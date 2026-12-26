using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    /// <summary>
    /// Pure-C# config key normalization and idempotent schema v1/v2 -> v3 migration planner.
    /// Completely independent of Unity/CesiumLoader so every migration edge case is unit-testable.
    /// </summary>
    public static class ConfigMigrationLogic
    {
        public static readonly string[] AllKnownLegacyKeys =
        {
            "configVersion", "enabled", "previewSteps", "clickRadius", "clearOnEmptyClick",
            "showReasonTag", "showStepNumbers", "showDeterministicPercent", "showLandingThreatHints",
            "showIdleAllPlayerThreats", "hideIdleThreatsOnTeammateMove", "simulateCombatOnFork",
            "postCombatMode", "allowNonAggressiveMonsters", "pickerHotkey", "closePickerOnSelect",
            "clearHotkey", "excludedPlayerBuffIds",
            "dashLength", "gapLength", "dashSpeed", "lineWidth", "heightOffset", "fontSize"
        };

        /// <summary>
        /// Checks that a raw hotkey string is a single named token (no commas, no pure integer value).
        /// </summary>
        public static bool IsSingleNamedKeyToken(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim();
            if (s.IndexOf(',') >= 0) return false;

            bool allDigits = true;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (i == 0 && (ch == '-' || ch == '+')) continue;
                if (ch < '0' || ch > '9') { allDigits = false; break; }
            }
            return !allDigits;
        }

        public readonly struct MigrationPlan
        {
            public bool NeedsMigration { get; }
            public bool SetClearOnEmptyClickFalse { get; }
            public string SetPickerHotkeyTo { get; }
            public int TargetVersion { get; }

            public MigrationPlan(bool needsMigration, bool setClearOnEmptyClickFalse, string setPickerHotkeyTo, int targetVersion)
            {
                NeedsMigration = needsMigration;
                SetClearOnEmptyClickFalse = setClearOnEmptyClickFalse;
                SetPickerHotkeyTo = setPickerHotkeyTo;
                TargetVersion = targetVersion;
            }
        }

        /// <summary>
        /// Overload that distinguishes an absent legacy <c>configVersion</c> from a present,
        /// malformed/unreadable or out-of-range value (e.g. <c>"oops"</c>, <c>1.00000000000000001</c>,
        /// <c>0</c>, or <c>-1</c>). Only absent legacy versions or explicit legacy versions <c>1</c>/<c>2</c>
        /// trigger legacy default migrations.
        /// </summary>
        public static MigrationPlan PlanMigration(
            bool hasAnyKnownKey,
            bool hasVersionKey,
            bool hasValidVersion,
            int existingVersion,
            bool hasPickerKey,
            string rawPickerKey,
            string normalizedClearKey,
            Func<string, string> normalizeHotkeyOrNull)
        {
            if (hasVersionKey && (!hasValidVersion || existingVersion < 1))
            {
                return new MigrationPlan(false, false, null, existingVersion);
            }
            return PlanMigration(
                hasAnyKnownKey,
                hasVersionKey ? existingVersion : 1,
                hasPickerKey,
                rawPickerKey,
                normalizedClearKey,
                normalizeHotkeyOrNull);
        }

        /// <summary>
        /// Computes an idempotent migration plan for an existing config file.
        /// Prevents colliding PickerHotkey with ClearHotkey when a legacy user bound ClearHotkey=F10
        /// (explicitly pinning PickerHotkey="F8" so default registration cannot overwrite it to F10!).
        /// </summary>
        public static MigrationPlan PlanMigration(
            bool hasAnyKnownKey,
            int existingVersion,
            bool hasPickerKey,
            string rawPickerKey,
            string normalizedClearKey,
            Func<string, string> normalizeHotkeyOrNull)
        {
            if (!hasAnyKnownKey || existingVersion >= 3)
            {
                return new MigrationPlan(false, false, null, existingVersion);
            }

            bool setClearFalse = existingVersion < 2;
            string normPicker = hasPickerKey && normalizeHotkeyOrNull != null
                ? normalizeHotkeyOrNull(rawPickerKey)
                : null;
            bool clearUsesF10 = string.Equals(normalizedClearKey, "F10", StringComparison.OrdinalIgnoreCase);

            string targetPicker = null;
            bool pickerIsMissingOrLegacyF8 = !hasPickerKey ||
                                             string.IsNullOrWhiteSpace(rawPickerKey) ||
                                             string.Equals(normPicker, "F8", StringComparison.OrdinalIgnoreCase);
            bool pickerIsInvalid = hasPickerKey && !string.IsNullOrWhiteSpace(rawPickerKey) && normPicker == null;

            if (clearUsesF10)
            {
                // Keep F8 explicitly persisted whenever default/fallback resolution would otherwise collide with ClearHotkey=F10!
                if (pickerIsMissingOrLegacyF8 || pickerIsInvalid)
                {
                    targetPicker = "F8";
                }
            }
            else if (pickerIsMissingOrLegacyF8)
            {
                targetPicker = "F10";
            }

            return new MigrationPlan(true, setClearFalse, targetPicker, 3);
        }

        /// <summary>
        /// Resolves effective ClearHotkey, PickerHotkey, and registered default PickerHotkey cleanly,
        /// guaranteeing PickerHotkey never collides with ClearHotkey even on sparse v3 configs.
        /// </summary>
        public static void ResolveEffectiveHotkeys(
            string rawClearKey,
            string rawPickerKey,
            Func<string, string> normalizeHotkeyOrNull,
            out string effectiveClear,
            out string effectivePicker,
            out string registeredPickerDefault)
        {
            string normClear = normalizeHotkeyOrNull != null ? normalizeHotkeyOrNull(rawClearKey) : null;
            effectiveClear = !string.IsNullOrEmpty(normClear) ? normClear : "Escape";
            registeredPickerDefault = string.Equals(effectiveClear, "F10", StringComparison.OrdinalIgnoreCase) ? "F8" : "F10";

            string normPicker = normalizeHotkeyOrNull != null ? normalizeHotkeyOrNull(rawPickerKey) : null;
            effectivePicker = !string.IsNullOrEmpty(normPicker) ? normPicker : registeredPickerDefault;
            if (string.Equals(effectivePicker, effectiveClear, StringComparison.OrdinalIgnoreCase))
            {
                effectivePicker = registeredPickerDefault;
            }
        }

        /// <summary>
        /// Strict full-input RFC 8259 JSON object validator that rejects trailing tokens
        /// (such as torn writes like <c>{"a":1} {"fontSize":30</c>) and inspects the exact raw
        /// top-level <c>configVersion</c> token so fractional literals like <c>1.00000000000000001</c>
        /// are never silently rounded to integer <c>1</c>.
        /// </summary>
        public static bool ValidateStrictJsonObject(
            string text,
            out bool hasConfigVersionKey,
            out bool configVersionIsValidInt,
            out int configVersionValue)
        {
            hasConfigVersionKey = false;
            configVersionIsValidInt = false;
            configVersionValue = 0;
            if (string.IsNullOrEmpty(text)) return false;

            int pos = 0;
            if (text[0] == '\uFEFF') pos = 1;
            SkipWs(text, ref pos);
            if (pos >= text.Length || text[pos] != '{') return false;

            if (!ParseObject(text, ref pos, isTopLevel: true, depth: 0,
                ref hasConfigVersionKey, ref configVersionIsValidInt, ref configVersionValue))
            {
                return false;
            }

            SkipWs(text, ref pos);
            return pos == text.Length;
        }

        private static void SkipWs(string s, ref int pos)
        {
            while (pos < s.Length)
            {
                char c = s[pos];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') pos++;
                else break;
            }
        }

        private static bool ParseObject(
            string s,
            ref int pos,
            bool isTopLevel,
            int depth,
            ref bool hasConfigVersionKey,
            ref bool configVersionIsValidInt,
            ref int configVersionValue)
        {
            if (depth > 64 || pos >= s.Length || s[pos] != '{') return false;
            pos++;
            SkipWs(s, ref pos);
            if (pos < s.Length && s[pos] == '}') { pos++; return true; }

            while (pos < s.Length)
            {
                if (!ParseString(s, ref pos, out string key)) return false;
                SkipWs(s, ref pos);
                if (pos >= s.Length || s[pos] != ':') return false;
                pos++;
                SkipWs(s, ref pos);

                int valStart = pos;
                bool isVerKey = isTopLevel && string.Equals(key, "configVersion", StringComparison.Ordinal);
                if (!ParseValue(s, ref pos, depth + 1, out bool wasString, out string strVal)) return false;
                int valEnd = pos;

                if (isVerKey)
                {
                    hasConfigVersionKey = true;
                    configVersionIsValidInt = false;
                    configVersionValue = 0;
                    if (wasString)
                    {
                        if (TryParseStrictIntegerToken(strVal, out int parsedStrInt))
                        {
                            configVersionIsValidInt = true;
                            configVersionValue = parsedStrInt;
                        }
                    }
                    else
                    {
                        string rawToken = s.Substring(valStart, valEnd - valStart);
                        if (TryParseStrictIntegerToken(rawToken, out int parsedNumInt))
                        {
                            configVersionIsValidInt = true;
                            configVersionValue = parsedNumInt;
                        }
                    }
                }

                SkipWs(s, ref pos);
                if (pos >= s.Length) return false;
                if (s[pos] == '}') { pos++; return true; }
                if (s[pos] != ',') return false;
                pos++;
                SkipWs(s, ref pos);
            }
            return false;
        }

        private static bool TryParseStrictIntegerToken(string token, out int value)
        {
            value = 0;
            if (string.IsNullOrEmpty(token)) return false;
            int i = 0;
            if (token[0] == '-')
            {
                if (token.Length == 1) return false;
                i = 1;
            }
            for (; i < token.Length; i++)
            {
                char c = token[i];
                if (c < '0' || c > '9') return false;
            }
            return int.TryParse(token, System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture, out value);
        }

        /// <summary>
        /// Preserve numbers and entire composite values so nested numbers never round-trip through double.
        /// </summary>
        internal static Dictionary<string, string> ExtractTopLevelRawNumberTokens(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            int pos = 0;
            if (json.Length > 0 && json[0] == '\uFEFF') pos = 1;
            SkipWs(json, ref pos);
            if (pos >= json.Length || json[pos] != '{') return null;
            pos++;
            SkipWs(json, ref pos);
            if (pos < json.Length && json[pos] == '}') return null;

            Dictionary<string, string> tokens = null;
            while (pos < json.Length)
            {
                if (!ParseString(json, ref pos, out string key)) return null;
                SkipWs(json, ref pos);
                if (pos >= json.Length || json[pos] != ':') return null;
                pos++;
                SkipWs(json, ref pos);
                if (pos >= json.Length) return null;
                char vc = json[pos];
                int start = pos;
                if (!ParseValue(json, ref pos, depth: 1, out _, out _)) return null;
                if (vc == '{' || vc == '[' || vc == '-' || (vc >= '0' && vc <= '9'))
                {
                    (tokens ??= new Dictionary<string, string>(StringComparer.Ordinal))[key] =
                        json.Substring(start, pos - start);
                }
                else
                {
                    // The SDK keeps the last occurrence, even when it no longer needs a raw token.
                    tokens?.Remove(key);
                }
                SkipWs(json, ref pos);
                if (pos >= json.Length) return null;
                if (json[pos] == '}') return tokens;
                if (json[pos] != ',') return null;
                pos++;
                SkipWs(json, ref pos);
            }
            return null;
        }

        /// <summary>
        /// Replaces re-serialized numbers, objects and arrays in <paramref name="serializedJson"/> with their
        /// original verbatim tokens from <paramref name="rawNumberTokens"/> whenever <paramref name="shouldPreserveKey"/>
        /// returns true for that key (Astra R11 M1).
        /// </summary>
        internal static string SplicePreservedTopLevelNumberTokens(
            string serializedJson,
            IReadOnlyDictionary<string, string> rawNumberTokens,
            Func<string, bool> shouldPreserveKey)
        {
            if (string.IsNullOrEmpty(serializedJson) || rawNumberTokens == null || rawNumberTokens.Count == 0 || shouldPreserveKey == null)
                return serializedJson;
            int pos = 0;
            SkipWs(serializedJson, ref pos);
            if (pos >= serializedJson.Length || serializedJson[pos] != '{') return serializedJson;
            pos++;
            SkipWs(serializedJson, ref pos);
            if (pos < serializedJson.Length && serializedJson[pos] == '}') return serializedJson;

            System.Text.StringBuilder sb = null;
            int lastEmit = 0;
            while (pos < serializedJson.Length)
            {
                if (!ParseString(serializedJson, ref pos, out string key)) return serializedJson;
                SkipWs(serializedJson, ref pos);
                if (pos >= serializedJson.Length || serializedJson[pos] != ':') return serializedJson;
                pos++;
                SkipWs(serializedJson, ref pos);
                if (pos >= serializedJson.Length) return serializedJson;
                int start = pos;
                if (!ParseValue(serializedJson, ref pos, depth: 1, out _, out _)) return serializedJson;
                if (rawNumberTokens.TryGetValue(key, out string rawTok) &&
                    !string.IsNullOrEmpty(rawTok) && shouldPreserveKey(key))
                {
                    int curLen = pos - start;
                    if (curLen != rawTok.Length || string.CompareOrdinal(serializedJson, start, rawTok, 0, curLen) != 0)
                    {
                        sb ??= new System.Text.StringBuilder(serializedJson.Length + 32);
                        sb.Append(serializedJson, lastEmit, start - lastEmit);
                        sb.Append(rawTok);
                        lastEmit = pos;
                    }
                }
                SkipWs(serializedJson, ref pos);
                if (pos >= serializedJson.Length) return serializedJson;
                if (serializedJson[pos] == '}') break;
                if (serializedJson[pos] != ',') return serializedJson;
                pos++;
                SkipWs(serializedJson, ref pos);
            }
            if (sb == null) return serializedJson;
            sb.Append(serializedJson, lastEmit, serializedJson.Length - lastEmit);
            return sb.ToString();
        }

        private static bool ParseValue(string s, ref int pos, int depth, out bool wasString, out string strVal)
        {
            wasString = false;
            strVal = null;
            if (depth > 64 || pos >= s.Length) return false;
            char c = s[pos];
            if (c == '"')
            {
                wasString = true;
                return ParseString(s, ref pos, out strVal);
            }
            if (c == '{')
            {
                bool d1 = false, d2 = false; int d3 = 0;
                return ParseObject(s, ref pos, isTopLevel: false, depth, ref d1, ref d2, ref d3);
            }
            if (c == '[') return ParseArray(s, ref pos, depth);
            if (c == 't') return MatchLiteral(s, ref pos, "true");
            if (c == 'f') return MatchLiteral(s, ref pos, "false");
            if (c == 'n') return MatchLiteral(s, ref pos, "null");
            if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber(s, ref pos);
            return false;
        }

        private static bool ParseArray(string s, ref int pos, int depth)
        {
            if (depth > 64 || pos >= s.Length || s[pos] != '[') return false;
            pos++;
            SkipWs(s, ref pos);
            if (pos < s.Length && s[pos] == ']') { pos++; return true; }

            while (pos < s.Length)
            {
                if (!ParseValue(s, ref pos, depth + 1, out _, out _)) return false;
                SkipWs(s, ref pos);
                if (pos >= s.Length) return false;
                if (s[pos] == ']') { pos++; return true; }
                if (s[pos] != ',') return false;
                pos++;
                SkipWs(s, ref pos);
            }
            return false;
        }

        private static bool ParseString(string s, ref int pos, out string value)
        {
            value = null;
            if (pos >= s.Length || s[pos] != '"') return false;
            pos++;
            int start = pos;
            System.Text.StringBuilder sb = null;
            while (pos < s.Length)
            {
                char c = s[pos++];
                if (c == '"')
                {
                    value = sb != null ? sb.ToString() : s.Substring(start, pos - 1 - start);
                    return true;
                }
                if (c < 0x20) return false;
                if (c == '\\')
                {
                    if (sb == null) sb = new System.Text.StringBuilder(s, start, pos - 1 - start, 32);
                    if (pos >= s.Length) return false;
                    char esc = s[pos++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (pos + 4 > s.Length) return false;
                            int code = 0;
                            for (int h = 0; h < 4; h++)
                            {
                                char hc = s[pos++];
                                int d = (hc >= '0' && hc <= '9') ? (hc - '0')
                                    : (hc >= 'a' && hc <= 'f') ? (hc - 'a' + 10)
                                    : (hc >= 'A' && hc <= 'F') ? (hc - 'A' + 10)
                                    : -1;
                                if (d < 0) return false;
                                code = (code << 4) | d;
                            }
                            sb.Append((char)code);
                            break;
                        default:
                            return false;
                    }
                }
                else if (sb != null)
                {
                    sb.Append(c);
                }
            }
            return false;
        }

        private static bool ParseNumber(string s, ref int pos)
        {
            if (pos < s.Length && s[pos] == '-') pos++;
            if (pos >= s.Length) return false;
            if (s[pos] == '0')
            {
                pos++;
            }
            else if (s[pos] >= '1' && s[pos] <= '9')
            {
                while (pos < s.Length && s[pos] >= '0' && s[pos] <= '9') pos++;
            }
            else
            {
                return false;
            }
            if (pos < s.Length && s[pos] == '.')
            {
                pos++;
                if (pos >= s.Length || s[pos] < '0' || s[pos] > '9') return false;
                while (pos < s.Length && s[pos] >= '0' && s[pos] <= '9') pos++;
            }
            if (pos < s.Length && (s[pos] == 'e' || s[pos] == 'E'))
            {
                pos++;
                if (pos < s.Length && (s[pos] == '+' || s[pos] == '-')) pos++;
                if (pos >= s.Length || s[pos] < '0' || s[pos] > '9') return false;
                while (pos < s.Length && s[pos] >= '0' && s[pos] <= '9') pos++;
            }
            return true;
        }

        private static bool MatchLiteral(string s, ref int pos, string literal)
        {
            if (pos + literal.Length > s.Length) return false;
            for (int i = 0; i < literal.Length; i++)
            {
                if (s[pos + i] != literal[i]) return false;
            }
            pos += literal.Length;
            return true;
        }
    }

    /// <summary>
    /// Tracks unsaved per-key in-game style edits so a transient disk write failure followed by an
    /// external config edit never loses the user's pending edit or overwrites unrelated disk keys.
    /// </summary>
    public sealed class StylePendingPatch
    {
        private readonly Dictionary<string, object> _values = new Dictionary<string, object>(StringComparer.Ordinal);

        public bool HasPending => _values.Count > 0;
        public IReadOnlyDictionary<string, object> Entries => _values;

        public void Clear() => _values.Clear();

        public void RecordDiff(PredictorSettings before, PredictorSettings after)
        {
            if (after == null) return;
            after.ClampInPlace();
            if (before == null)
            {
                RecordAllStyleKeys(after);
                return;
            }

            if (before.PreviewSteps != after.PreviewSteps) _values["previewSteps"] = after.PreviewSteps;
            if (Math.Abs(before.DashLength - after.DashLength) >= 0.001f) _values["dashLength"] = after.DashLength;
            if (Math.Abs(before.GapLength - after.GapLength) >= 0.001f) _values["gapLength"] = after.GapLength;
            if (Math.Abs(before.DashSpeed - after.DashSpeed) >= 0.001f) _values["dashSpeed"] = after.DashSpeed;
            if (Math.Abs(before.LineWidth - after.LineWidth) >= 0.001f) _values["lineWidth"] = after.LineWidth;
            if (Math.Abs(before.HeightOffset - after.HeightOffset) >= 0.001f) _values["heightOffset"] = after.HeightOffset;
            if (before.FontSize != after.FontSize) _values["fontSize"] = after.FontSize;
            if (before.ShowReasonTag != after.ShowReasonTag) _values["showReasonTag"] = after.ShowReasonTag;
            if (before.ShowStepNumbers != after.ShowStepNumbers) _values["showStepNumbers"] = after.ShowStepNumbers;
            if (before.ShowDeterministicPercent != after.ShowDeterministicPercent) _values["showDeterministicPercent"] = after.ShowDeterministicPercent;
            if (before.ShowLandingThreatHints != after.ShowLandingThreatHints) _values["showLandingThreatHints"] = after.ShowLandingThreatHints;
            if (before.HideDirectDamageHints != after.HideDirectDamageHints) _values["hideDirectDamageHints"] = after.HideDirectDamageHints;
            if (before.CompactLandingCards != after.CompactLandingCards) _values["compactLandingCards"] = after.CompactLandingCards;
            if (before.LandingCardStyle != after.LandingCardStyle) _values["landingCardStyle"] = PredictorSettings.FormatLandingCardStyle(after.LandingCardStyle);
            if (before.LandingCardGlassTone != after.LandingCardGlassTone) _values["landingCardGlassTone"] = PredictorSettings.FormatLandingCardGlassTone(after.LandingCardGlassTone);
            if (before.ShowIdleAllPlayerThreats != after.ShowIdleAllPlayerThreats) _values["showIdleAllPlayerThreats"] = after.ShowIdleAllPlayerThreats;
            if (before.HideIdleThreatsOnTeammateMove != after.HideIdleThreatsOnTeammateMove) _values["hideIdleThreatsOnTeammateMove"] = after.HideIdleThreatsOnTeammateMove;
            if (before.PostCombatMode != after.PostCombatMode) _values["postCombatMode"] = PredictorSettings.FormatPostCombatMode(after.PostCombatMode);
            if (!string.Equals(before.DeterministicColorHex, after.DeterministicColorHex, StringComparison.Ordinal)) _values["deterministicColor"] = after.DeterministicColorHex;
            if (!string.Equals(before.MajorBranchColorHex, after.MajorBranchColorHex, StringComparison.Ordinal)) _values["majorBranchColor"] = after.MajorBranchColorHex;
            if (!string.Equals(before.MinorBranchColorHex, after.MinorBranchColorHex, StringComparison.Ordinal)) _values["minorBranchColor"] = after.MinorBranchColorHex;
            if (!string.Equals(before.PostCombatColorHex, after.PostCombatColorHex, StringComparison.Ordinal)) _values["postCombatColor"] = after.PostCombatColorHex;
            if (!string.Equals(before.GuideRedColorHex, after.GuideRedColorHex, StringComparison.Ordinal)) _values["guideRedColor"] = after.GuideRedColorHex;
            if (!string.Equals(before.GuideBlueColorHex, after.GuideBlueColorHex, StringComparison.Ordinal)) _values["guideBlueColor"] = after.GuideBlueColorHex;
        }

        /// <summary>
        /// Records the exact 21 style keys reset by <see cref="PredictorSettings.ResetStyleToDefaults"/>
        /// (deliberately excluding <c>previewSteps</c> so a failed style reset never overwrites an external depth edit).
        /// </summary>
        public void RecordAllStyleKeys(PredictorSettings settings)
        {
            if (settings == null) return;
            settings.ClampInPlace();
            _values["dashLength"] = settings.DashLength;
            _values["gapLength"] = settings.GapLength;
            _values["dashSpeed"] = settings.DashSpeed;
            _values["lineWidth"] = settings.LineWidth;
            _values["heightOffset"] = settings.HeightOffset;
            _values["fontSize"] = settings.FontSize;
            _values["showReasonTag"] = settings.ShowReasonTag;
            _values["showStepNumbers"] = settings.ShowStepNumbers;
            _values["showDeterministicPercent"] = settings.ShowDeterministicPercent;
            _values["showLandingThreatHints"] = settings.ShowLandingThreatHints;
            _values["hideDirectDamageHints"] = settings.HideDirectDamageHints;
            _values["compactLandingCards"] = settings.CompactLandingCards;
            _values["landingCardStyle"] = PredictorSettings.FormatLandingCardStyle(settings.LandingCardStyle);
            _values["landingCardGlassTone"] = PredictorSettings.FormatLandingCardGlassTone(settings.LandingCardGlassTone);
            _values["postCombatMode"] = PredictorSettings.FormatPostCombatMode(settings.PostCombatMode);
            _values["deterministicColor"] = settings.DeterministicColorHex;
            _values["majorBranchColor"] = settings.MajorBranchColorHex;
            _values["minorBranchColor"] = settings.MinorBranchColorHex;
            _values["postCombatColor"] = settings.PostCombatColorHex;
            _values["guideRedColor"] = settings.GuideRedColorHex;
            _values["guideBlueColor"] = settings.GuideBlueColorHex;
        }

        public void ApplyTo(PredictorSettings target)
        {
            if (target == null || _values.Count == 0) return;
            foreach (var kv in _values)
            {
                switch (kv.Key)
                {
                    case "previewSteps": target.PreviewSteps = (int)kv.Value; break;
                    case "dashLength": target.DashLength = (float)kv.Value; break;
                    case "gapLength": target.GapLength = (float)kv.Value; break;
                    case "dashSpeed": target.DashSpeed = (float)kv.Value; break;
                    case "lineWidth": target.LineWidth = (float)kv.Value; break;
                    case "heightOffset": target.HeightOffset = (float)kv.Value; break;
                    case "fontSize": target.FontSize = (int)kv.Value; break;
                    case "showReasonTag": target.ShowReasonTag = (bool)kv.Value; break;
                    case "showStepNumbers": target.ShowStepNumbers = (bool)kv.Value; break;
                    case "showDeterministicPercent": target.ShowDeterministicPercent = (bool)kv.Value; break;
                    case "showLandingThreatHints": target.ShowLandingThreatHints = (bool)kv.Value; break;
                    case "hideDirectDamageHints": target.HideDirectDamageHints = (bool)kv.Value; break;
                    case "compactLandingCards": target.CompactLandingCards = (bool)kv.Value; break;
                    case "landingCardStyle": target.LandingCardStyle = PredictorSettings.ParseLandingCardStyle((string)kv.Value); break;
                    case "landingCardGlassTone": target.LandingCardGlassTone = PredictorSettings.ParseLandingCardGlassTone((string)kv.Value); break;
                    case "showIdleAllPlayerThreats": target.ShowIdleAllPlayerThreats = (bool)kv.Value; break;
                    case "hideIdleThreatsOnTeammateMove": target.HideIdleThreatsOnTeammateMove = (bool)kv.Value; break;
                    case "postCombatMode": target.PostCombatMode = PredictorSettings.ParsePostCombatMode((string)kv.Value); break;
                    case "deterministicColor": target.DeterministicColorHex = (string)kv.Value; break;
                    case "majorBranchColor": target.MajorBranchColorHex = (string)kv.Value; break;
                    case "minorBranchColor": target.MinorBranchColorHex = (string)kv.Value; break;
                    case "postCombatColor": target.PostCombatColorHex = (string)kv.Value; break;
                    case "guideRedColor": target.GuideRedColorHex = (string)kv.Value; break;
                    case "guideBlueColor": target.GuideBlueColorHex = (string)kv.Value; break;
                }
            }
            target.ClampInPlace();
        }
    }

    /// <summary>
    /// Explicit outcome of checking the backing config file on disk.
    /// Distinguishes an unchanged valid file from an unreadable/corrupt file so a failed
    /// parse can never be mistaken for "unchanged" and overwritten.
    /// </summary>
    public enum ConfigReloadStatus
    {
        Unchanged = 0,
        Reloaded = 1,
        Failed = 2
    }

    /// <summary>
    /// Minimal storage abstraction wrapping CesiumLoader's ModConfig so the full load / migrate /
    /// reload-if-changed / merge / save / retry persistence boundary is directly unit-testable.
    /// </summary>
    public interface IConfigStore
    {
        long StoreRevision { get; }
        bool Has(string key);
        bool TryGetInt(string key, out int value);
        bool GetBool(string key, bool defaultValue);
        int GetInt(string key, int defaultValue);
        float GetFloat(string key, float defaultValue);
        string GetString(string key, string defaultValue);
        void Set(string key, bool value);
        void Set(string key, int value);
        void Set(string key, float value);
        void Set(string key, string value);
        ConfigReloadStatus ReloadIfChanged();
        bool TrySaveIfRevisionMatches(
            long expectedRevision,
            bool onlyIfDirty,
            out bool revisionConflict,
            out bool reloadFailed,
            out bool externalReloadedAfterSave);
    }

    /// <summary>
    /// Production config persistence coordinator shared by <c>PredictorConfig</c>, <c>MonsterPathController</c>,
    /// and unit tests. Guarantees:
    ///   - Null/unavailable storage reports <c>saveOk = false</c> and retains pending patches for retry.
    ///   - Failed migration or style saves stay pending until a subsequent save succeeds.
    ///   - External edits between reload and save are preserved for all keys outside the pending patch.
    /// </summary>
    public sealed class ConfigPersistenceCoordinator
    {
        private bool _pendingMigrationSave;

        public bool HasPendingMigrationSave => _pendingMigrationSave;

        public void ResetState() => _pendingMigrationSave = false;

        private static bool HasAnyExistingKey(IConfigStore store)
        {
            for (int i = 0; i < ConfigMigrationLogic.AllKnownLegacyKeys.Length; i++)
            {
                if (store.Has(ConfigMigrationLogic.AllKnownLegacyKeys[i])) return true;
            }
            return false;
        }

        private static bool ApplyMigrationsIfNeeded(IConfigStore store, Func<string, string> normalizeHotkeyOrNull)
        {
            if (store == null) return false;
            bool hasAny = HasAnyExistingKey(store);
            bool hasVersionKey = store.Has("configVersion");
            int existingVer = 1;
            bool hasValidVersion = !hasVersionKey || store.TryGetInt("configVersion", out existingVer);
            bool hasPicker = store.Has("pickerHotkey");
            string rawPicker = hasPicker ? store.GetString("pickerHotkey", "") : null;
            string rawClear = store.GetString("clearHotkey", "Escape");
            string normClear = (normalizeHotkeyOrNull != null ? normalizeHotkeyOrNull(rawClear) : null) ?? "Escape";

            var plan = ConfigMigrationLogic.PlanMigration(
                hasAny,
                hasVersionKey,
                hasValidVersion,
                existingVer,
                hasPicker,
                rawPicker,
                normClear,
                normalizeHotkeyOrNull);
            if (!plan.NeedsMigration) return false;

            if (plan.SetClearOnEmptyClickFalse)
            {
                store.Set("clearOnEmptyClick", false);
            }
            if (!string.IsNullOrEmpty(plan.SetPickerHotkeyTo))
            {
                store.Set("pickerHotkey", plan.SetPickerHotkeyTo);
            }
            store.Set("configVersion", plan.TargetVersion);
            return true;
        }

        public PredictorSettings Load(
            IConfigStore store,
            bool isInitial,
            Func<string, string> normalizeHotkeyOrNull,
            Action<IConfigStore, string> applyDefaultsAndDocs,
            out bool saveOk,
            PredictorSettings fallbackOnError = null,
            LandingCardGlassTone defaultGlassTone = LandingCardGlassTone.White)
        {
            var normDefaultTone = PredictorSettings.NormalizeLandingCardGlassTone(defaultGlassTone);
            var settings = new PredictorSettings { LandingCardGlassTone = normDefaultTone };
            if (store == null)
            {
                saveOk = false;
                settings.ClampInPlace();
                return settings;
            }

            const int MaxCommitAttempts = 3;
            try
            {
                saveOk = true;
                for (int attempt = 0; attempt < MaxCommitAttempts; attempt++)
                {
                    var reloadStatus = store.ReloadIfChanged();
                    if (reloadStatus == ConfigReloadStatus.Failed)
                    {
                        saveOk = false;
                        if (isInitial) _pendingMigrationSave = true;
                        // D5-M1: Never adopt unvalidated SDK values after strict JSON validation failed!
                        // Use previously validated fallback settings or safe defaults while preserving the file & warning.
                        var safe = fallbackOnError != null
                            ? fallbackOnError.Clone()
                            : new PredictorSettings { LandingCardGlassTone = normDefaultTone };
                        safe.ClampInPlace();
                        return safe;
                    }

                    long expectedRev = store.StoreRevision;
                    bool migrated = ApplyMigrationsIfNeeded(store, normalizeHotkeyOrNull);
                    if (migrated) _pendingMigrationSave = true;

                    string rawClearBefore = store.GetString("clearHotkey", "Escape");
                    string rawPickerBefore = store.Has("pickerHotkey") ? store.GetString("pickerHotkey", "") : null;
                    ConfigMigrationLogic.ResolveEffectiveHotkeys(
                        rawClearBefore,
                        rawPickerBefore,
                        normalizeHotkeyOrNull,
                        out _,
                        out _,
                        out string pickerDefault);

                    if (isInitial)
                    {
                        applyDefaultsAndDocs?.Invoke(store, pickerDefault);
                    }

                    settings = ReadSettingsOnly(store, normalizeHotkeyOrNull, normDefaultTone);

                    if (!(isInitial || migrated || _pendingMigrationSave))
                    {
                        saveOk = true;
                        return settings;
                    }

                    bool ok = store.TrySaveIfRevisionMatches(
                        expectedRev,
                        onlyIfDirty: !_pendingMigrationSave,
                        out bool conflict,
                        out bool commitReloadFailed,
                        out bool externalReloadedAfterSave);
                    if (ok)
                    {
                        _pendingMigrationSave = false;
                        saveOk = true;
                        if (externalReloadedAfterSave)
                        {
                            settings = ReadSettingsOnly(store, normalizeHotkeyOrNull, normDefaultTone);
                        }
                        return settings;
                    }

                    if (commitReloadFailed || !conflict)
                    {
                        _pendingMigrationSave = true;
                        saveOk = false;
                        return settings;
                    }
                    // Concurrent external edit landed before commit: reload and retry cleanly.
                }

                _pendingMigrationSave = true;
                saveOk = false;
                return settings;
            }
            catch
            {
                saveOk = false;
                _pendingMigrationSave = true;
                var safe = fallbackOnError != null
                    ? fallbackOnError.Clone()
                    : new PredictorSettings { LandingCardGlassTone = normDefaultTone };
                safe.ClampInPlace();
                return safe;
            }
        }

        public bool SaveStylePatch(
            IConfigStore store,
            StylePendingPatch patch,
            Func<string, string> normalizeHotkeyOrNull,
            out PredictorSettings mergedFromDisk,
            LandingCardGlassTone defaultGlassTone = LandingCardGlassTone.White)
        {
            return SaveStylePatchInternal(store, patch, normalizeHotkeyOrNull, skipInitialReload: false, out mergedFromDisk, out _, defaultGlassTone);
        }

        private bool SaveStylePatchInternal(
            IConfigStore store,
            StylePendingPatch patch,
            Func<string, string> normalizeHotkeyOrNull,
            bool skipInitialReload,
            out PredictorSettings mergedFromDisk,
            out bool reloadFailed,
            LandingCardGlassTone defaultGlassTone = LandingCardGlassTone.White)
        {
            mergedFromDisk = null;
            reloadFailed = false;
            if (store == null) return false;

            const int MaxCommitAttempts = 3;
            try
            {
                // One final read after the last conflict picks up any revision already
                // acknowledged by the adapter. Never issue a fourth commit.
                for (int attempt = 0; attempt <= MaxCommitAttempts; attempt++)
                {
                    if (!skipInitialReload || attempt > 0)
                    {
                        var status = store.ReloadIfChanged();
                        if (status == ConfigReloadStatus.Failed)
                        {
                            reloadFailed = true;
                            return false;
                        }
                        if (status == ConfigReloadStatus.Reloaded || attempt > 0)
                        {
                            bool migrated = ApplyMigrationsIfNeeded(store, normalizeHotkeyOrNull);
                            if (migrated) _pendingMigrationSave = true;
                            mergedFromDisk = ReadSettingsOnly(store, normalizeHotkeyOrNull, defaultGlassTone);
                            patch?.ApplyTo(mergedFromDisk);
                        }
                    }

                    if (attempt == MaxCommitAttempts) return false;
                    long expectedRev = store.StoreRevision;
                    bool dirty = false;
                    if (patch != null && patch.HasPending)
                    {
                        foreach (var kv in patch.Entries)
                        {
                            if (kv.Value is int iv) { store.Set(kv.Key, iv); dirty = true; }
                            else if (kv.Value is float fv) { store.Set(kv.Key, fv); dirty = true; }
                            else if (kv.Value is bool bv) { store.Set(kv.Key, bv); dirty = true; }
                            else if (kv.Value is string sv) { store.Set(kv.Key, sv); dirty = true; }
                        }
                    }

                    if (!dirty && !_pendingMigrationSave) return true;

                    bool ok = store.TrySaveIfRevisionMatches(
                        expectedRev,
                        onlyIfDirty: false,
                        out bool conflict,
                        out bool commitReloadFailed,
                        out bool externalReloadedAfterSave);
                    if (ok)
                    {
                        _pendingMigrationSave = false;
                        patch?.Clear();
                        if (externalReloadedAfterSave)
                        {
                            mergedFromDisk = ReadSettingsOnly(store, normalizeHotkeyOrNull, defaultGlassTone);
                        }
                        return true;
                    }
                    if (commitReloadFailed)
                    {
                        reloadFailed = true;
                        return false;
                    }
                    if (!conflict)
                    {
                        return false;
                    }
                    // Concurrent external edit landed between reload and commit: reload and retry cleanly.
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Persists the master <c>enabled</c> toggle using the same reload/conflict-retry path as style edits
        /// so mobile overlays never leave desktop sidecars or clobber concurrent config edits.
        /// </summary>
        public bool SaveEnabled(
            IConfigStore store,
            bool enabled,
            StylePendingPatch pendingPatch,
            Func<string, string> normalizeHotkeyOrNull,
            out PredictorSettings mergedFromDisk,
            LandingCardGlassTone defaultGlassTone = LandingCardGlassTone.White)
        {
            mergedFromDisk = null;
            if (store == null) return false;

            const int MaxCommitAttempts = 3;
            try
            {
                for (int attempt = 0; attempt <= MaxCommitAttempts; attempt++)
                {
                    var status = store.ReloadIfChanged();
                    if (status == ConfigReloadStatus.Failed) return false;

                    bool migrated = ApplyMigrationsIfNeeded(store, normalizeHotkeyOrNull);
                    if (migrated) _pendingMigrationSave = true;

                    // The reload is already acknowledged even if staging or publication fails.
                    if (status == ConfigReloadStatus.Reloaded || attempt > 0)
                    {
                        mergedFromDisk = ReadSettingsOnly(store, normalizeHotkeyOrNull, defaultGlassTone);
                        mergedFromDisk.Enabled = enabled;
                        pendingPatch?.ApplyTo(mergedFromDisk);
                    }
                    if (attempt == MaxCommitAttempts) return false;
                    long expectedRev = store.StoreRevision;
                    store.Set("enabled", enabled);

                    bool ok = store.TrySaveIfRevisionMatches(
                        expectedRev,
                        onlyIfDirty: false,
                        out bool conflict,
                        out bool commitReloadFailed,
                        out bool externalReloadedAfterSave);
                    if (ok)
                    {
                        _pendingMigrationSave = false;
                        if (externalReloadedAfterSave)
                        {
                            mergedFromDisk = ReadSettingsOnly(store, normalizeHotkeyOrNull, defaultGlassTone);
                            pendingPatch?.ApplyTo(mergedFromDisk);
                        }
                        return true;
                    }
                    if (commitReloadFailed) return false;
                    if (!conflict) return false;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        public readonly struct StylePersistOutcome
        {
            public PredictorSettings Settings { get; }
            public bool StyleChanged { get; }
            public bool PlanInputsChanged { get; }
            public bool ExternalChanged { get; }
            public bool ReloadFailed { get; }
            public bool SaveAttempted { get; }
            public bool SaveOk { get; }

            public StylePersistOutcome(
                PredictorSettings settings,
                bool styleChanged,
                bool planInputsChanged,
                bool externalChanged,
                bool reloadFailed,
                bool saveAttempted,
                bool saveOk)
            {
                Settings = settings;
                StyleChanged = styleChanged;
                PlanInputsChanged = planInputsChanged;
                ExternalChanged = externalChanged;
                ReloadFailed = reloadFailed;
                SaveAttempted = saveAttempted;
                SaveOk = saveOk;
            }
        }

        /// <summary>
        /// Production load/reload/merge/mutate/save sequence driven by <c>MonsterPathController</c>.
        /// </summary>
        public StylePersistOutcome ApplyStyleMutationAndPersist(
            IConfigStore store,
            PredictorSettings currentSettings,
            StylePendingPatch pendingPatch,
            Action<PredictorSettings> mutate,
            bool isFullReset,
            Func<string, string> normalizeHotkeyOrNull,
            LandingCardGlassTone defaultGlassTone = LandingCardGlassTone.White)
        {
            var normDefaultTone = PredictorSettings.NormalizeLandingCardGlassTone(defaultGlassTone);
            // Never report a successful mutation with a null patch: allocate a local patch if caller omitted one.
            var effectivePatch = pendingPatch ?? new StylePendingPatch();
            var working = (currentSettings ?? new PredictorSettings { LandingCardGlassTone = normDefaultTone }).Clone();
            bool externalChanged = false;
            bool reloadFailed = false;

            if (store != null)
            {
                try
                {
                    var status = store.ReloadIfChanged();
                    if (status == ConfigReloadStatus.Failed)
                    {
                        reloadFailed = true;
                    }
                    else if (status == ConfigReloadStatus.Reloaded)
                    {
                        bool migrated = ApplyMigrationsIfNeeded(store, normalizeHotkeyOrNull);
                        if (migrated) _pendingMigrationSave = true;
                        var reloaded = ReadSettingsOnly(store, normalizeHotkeyOrNull, normDefaultTone);
                        effectivePatch.ApplyTo(reloaded);
                        externalChanged = !reloaded.PlanInputsEqual(working) || !reloaded.StyleSettingsEqual(working);
                        working = reloaded;
                    }
                }
                catch
                {
                    reloadFailed = true;
                }
            }

            var before = working.Clone();
            mutate?.Invoke(working);
            working.ClampInPlace();

            bool styleChanged = !working.StyleSettingsEqual(before);
            bool planInputsChanged = externalChanged || !working.PlanInputsEqual(before);
            if (isFullReset)
            {
                effectivePatch.RecordAllStyleKeys(working);
            }
            else if (styleChanged)
            {
                effectivePatch.RecordDiff(before, working);
            }

            bool shouldPersist = isFullReset || styleChanged || effectivePatch.HasPending || _pendingMigrationSave;
            if (!shouldPersist)
            {
                return new StylePersistOutcome(working, styleChanged, planInputsChanged, externalChanged, reloadFailed, saveAttempted: false, saveOk: true);
            }

            if (store == null || reloadFailed)
            {
                return new StylePersistOutcome(working, styleChanged, planInputsChanged, externalChanged, reloadFailed, saveAttempted: true, saveOk: false);
            }

            bool saved = SaveStylePatchInternal(store, effectivePatch, normalizeHotkeyOrNull, skipInitialReload: true, out var mergedDisk, out bool saveReloadFailed, normDefaultTone);
            if (mergedDisk != null)
            {
                if (!mergedDisk.PlanInputsEqual(working)) planInputsChanged = true;
                externalChanged = true;
                working = mergedDisk;
            }

            return new StylePersistOutcome(working, styleChanged, planInputsChanged, externalChanged, reloadFailed: saveReloadFailed, saveAttempted: true, saveOk: saved);
        }

        private static PredictorSettings ReadSettingsOnly(
            IConfigStore store,
            Func<string, string> normalizeHotkeyOrNull,
            LandingCardGlassTone defaultGlassTone = LandingCardGlassTone.White)
        {
            var normDefaultTone = PredictorSettings.NormalizeLandingCardGlassTone(defaultGlassTone);
            string defaultToneStr = PredictorSettings.FormatLandingCardGlassTone(normDefaultTone);
            var settings = new PredictorSettings
            {
                Enabled = store.GetBool("enabled", true),
                PreviewSteps = store.GetInt("previewSteps", 12),
                DashLength = store.GetFloat("dashLength", 12.0f),
                GapLength = store.GetFloat("gapLength", 8.0f),
                DashSpeed = store.GetFloat("dashSpeed", 26.0f),
                LineWidth = store.GetFloat("lineWidth", 4.5f),
                HeightOffset = store.GetFloat("heightOffset", 0.45f),
                FontSize = store.GetInt("fontSize", 18),
                ClickRadius = store.GetFloat("clickRadius", 28.0f),
                ClearOnEmptyClick = store.GetBool("clearOnEmptyClick", false),
                ShowReasonTag = store.GetBool("showReasonTag", true),
                ShowStepNumbers = store.GetBool("showStepNumbers", true),
                ShowDeterministicPercent = store.GetBool("showDeterministicPercent", false),
                ShowLandingThreatHints = store.GetBool("showLandingThreatHints", true),
                HideDirectDamageHints = store.GetBool("hideDirectDamageHints", false),
                CompactLandingCards = store.GetBool("compactLandingCards", false),
                LandingCardStyle = PredictorSettings.ParseLandingCardStyle(store.GetString("landingCardStyle", "default")),
                LandingCardGlassTone = PredictorSettings.ParseLandingCardGlassTone(store.GetString("landingCardGlassTone", defaultToneStr), normDefaultTone),
                ShowIdleAllPlayerThreats = store.GetBool("showIdleAllPlayerThreats", false),
                HideIdleThreatsOnTeammateMove = store.GetBool("hideIdleThreatsOnTeammateMove", false),
                SimulateCombatOnFork = store.GetBool("simulateCombatOnFork", true),
                PostCombatMode = PredictorSettings.ParsePostCombatMode(store.GetString("postCombatMode", "continue")),
                AllowNonAggressiveMonsters = store.GetBool("allowNonAggressiveMonsters", true),
                ClosePickerOnSelect = store.GetBool("closePickerOnSelect", false),
                ExcludedPlayerBuffIds = PredictorSettings.ParseIdCsv(store.GetString("excludedPlayerBuffIds", "")),
                DeterministicColorHex = store.GetString("deterministicColor", StyleColor.DefaultDeterministicHex),
                MajorBranchColorHex = store.GetString("majorBranchColor", StyleColor.DefaultMajorBranchHex),
                MinorBranchColorHex = store.GetString("minorBranchColor", StyleColor.DefaultMinorBranchHex),
                PostCombatColorHex = store.GetString("postCombatColor", StyleColor.DefaultPostCombatHex),
                GuideRedColorHex = store.GetString("guideRedColor", StyleColor.DefaultGuideRedHex),
                GuideBlueColorHex = store.GetString("guideBlueColor", StyleColor.DefaultGuideBlueHex)
            };
            ConfigMigrationLogic.ResolveEffectiveHotkeys(
                store.GetString("clearHotkey", settings.ClearHotkey),
                store.Has("pickerHotkey") ? store.GetString("pickerHotkey", "") : null,
                normalizeHotkeyOrNull,
                out string effectiveClear,
                out string effectivePicker,
                out _);
            settings.ClearHotkey = effectiveClear;
            settings.PickerHotkey = effectivePicker;
            settings.ClampInPlace();
            return settings;
        }
    }
}
