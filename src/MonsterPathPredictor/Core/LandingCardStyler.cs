using System;
using System.Collections.Generic;
using System.Text;

namespace MonsterPathPredictor.Core
{
    public enum CardTextRole
    {
        Plain = 0,
        Title,
        Header,
        Hazard,
        Threat,
        Number,
        Summary,
        Footer,
        EntryTag,
        Banner,
        SafeGroup
    }

    public sealed class StyledSegment
    {
        public string Text;
        public CardTextRole Role;
        public bool Bold;
        public OverlayRgba Color;
        public int SizeDelta;
    }

    public sealed class StyledLine
    {
        public readonly List<StyledSegment> Segments = new List<StyledSegment>(3);

        internal StyledLine Add(string text, CardTextRole role, bool bold, OverlayRgba color, int sizeDelta = 0)
        {
            if (!string.IsNullOrEmpty(text))
                Segments.Add(new StyledSegment { Text = text, Role = role, Bold = bold, Color = color, SizeDelta = sizeDelta });
            return this;
        }
    }

    /// <summary>
    /// Turns the already-formatted plain card/legend/badge strings into styled lines (hierarchy by size, weight
    /// and colour) WITHOUT changing a single character, so every number/percentage/semantic tag stays exactly
    /// what Core formatted. Also composes the risk-card title row (header · glyph+severity word · headline).
    /// </summary>
    public static class LandingCardStyler
    {
        /// <summary>
        /// Expanded risk-card text: compact severity title row (【header】 ▲高危) followed by the untouched FullCardText
        /// body (its leading header line is folded into the title row). Probabilities, two-decimal expectation, and lethal
        /// qualifiers remain solely in the body (A16: zero duplicate percentages). Safe summaries return FullCardText as-is.
        /// </summary>
        public static string BuildRiskCardText(LandingTileThreatSummary s, out bool hasTitleRow)
        {
            return BuildRiskCardText(s, out hasTitleRow, hideDirectDamage: false);
        }

        public static string BuildRiskCardText(LandingTileThreatSummary s, out bool hasTitleRow, bool hideDirectDamage)
        {
            if (s != null)
            {
                if (!hideDirectDamage && s.HasCachedRiskCard)
                {
                    hasTitleRow = s.CachedRiskCardHasTitle;
                    return s.CachedRiskCardText;
                }
                if (hideDirectDamage && s.HasCachedRiskCardHideDd)
                {
                    hasTitleRow = s.CachedRiskCardHasTitleHideDd;
                    return s.CachedRiskCardTextHideDd;
                }
            }
            hasTitleRow = false;
            string full = s != null
                ? (hideDirectDamage
                    ? LandingThreatPredictor.FormatCardText(s, maxDisplayEntries: 0, hideDirectDamage: true)
                    : (!string.IsNullOrEmpty(s.FullCardText) ? s.FullCardText : "安全"))
                : "安全";
            if (s == null || s.IsSafe)
            {
                if (s != null)
                {
                    if (hideDirectDamage)
                    {
                        s.CachedRiskCardTextHideDd = full;
                        s.CachedRiskCardHasTitleHideDd = false;
                        s.HasCachedRiskCardHideDd = true;
                    }
                    else
                    {
                        s.CachedRiskCardText = full;
                        s.CachedRiskCardHasTitle = false;
                        s.HasCachedRiskCard = true;
                    }
                }
                return full;
            }
            string header = LandingThreatPredictor.FormatCandidateHeader(s);
            string body = full;
            if (!string.IsNullOrEmpty(header))
            {
                if (string.Equals(full, header, StringComparison.Ordinal)) body = string.Empty;
                else if (full.StartsWith(header + "\n", StringComparison.Ordinal)) body = full.Substring(header.Length + 1);
            }
            if (hideDirectDamage)
            {
                // Avoid duplicating the pure severity rating line below the title row on pure-direct-damage tiles.
                string sevLine = OverlayTokens.SeverityGlyph(s.Severity) + OverlayTokens.SeverityLabel(s.Severity);
                if (string.Equals(body, sevLine, StringComparison.Ordinal)) body = string.Empty;
                else if (body.StartsWith(sevLine + "\n", StringComparison.Ordinal)) body = body.Substring(sevLine.Length + 1);
            }
            hasTitleRow = true;
            string result = BuildTitleRow(s, header) + (string.IsNullOrEmpty(body) ? string.Empty : ("\n" + body));
            if (hideDirectDamage)
            {
                s.CachedRiskCardTextHideDd = result;
                s.CachedRiskCardHasTitleHideDd = true;
                s.HasCachedRiskCardHideDd = true;
            }
            else
            {
                s.CachedRiskCardText = result;
                s.CachedRiskCardHasTitle = true;
                s.HasCachedRiskCard = true;
            }
            return result;
        }

        public static string BuildTitleRow(LandingTileThreatSummary s, string header)
        {
            var sev = s.Severity;
            var sb = new StringBuilder(24);
            if (!string.IsNullOrEmpty(header)) sb.Append(header).Append(' ');
            sb.Append(OverlayTokens.SeverityGlyph(sev)).Append(OverlayTokens.SeverityLabel(sev));
            return sb.ToString();
        }

        /// <summary>Quiet pill text: shape glyph + the exact safe text (e.g. "○ 【P2 安全】").</summary>
        public static string BuildQuietSafeText(LandingTileThreatSummary s)
        {
            if (s != null && s.CachedQuietSafeText != null) return s.CachedQuietSafeText;
            string full = s != null && !string.IsNullOrEmpty(s.FullCardText) ? s.FullCardText : "安全";
            string result = OverlayTokens.SeverityGlyph(LandingThreatSeverity.Safe) + " " + full;
            if (s != null) s.CachedQuietSafeText = result;
            return result;
        }

        /// <summary>
        /// Dense-mode risk badge as displayed: severity glyph first (shape channel) and, when the side legend already
        /// shows one shared teammate banner (e.g. "【P2】"), that repeated seat tag is dropped from risk badges.
        /// Safe badges (e.g. "[1] 【P2 安全】") are returned unchanged.
        /// </summary>
        public static string BuildDenseBadgeText(string badgeText, LandingTileThreatSummary s, string sharedBanner)
        {
            if (s == null || s.IsSafe || string.IsNullOrEmpty(badgeText)) return badgeText;
            string shown = badgeText;
            if (!string.IsNullOrEmpty(sharedBanner))
            {
                int idx = shown.IndexOf("] " + sharedBanner, StringComparison.Ordinal);
                if (idx > 0 && idx <= 4) shown = shown.Substring(0, idx + 2) + shown.Substring(idx + 2 + sharedBanner.Length);
            }
            return OverlayTokens.SeverityGlyph(s.Severity) + shown;
        }

        public static bool IsFooterLine(string line)
        {
            return line == "传送门" ||
                   line.StartsWith("...另有", StringComparison.Ordinal) ||
                   (line.StartsWith("第 ", StringComparison.Ordinal) && line.EndsWith(" 页", StringComparison.Ordinal)) ||
                   line.StartsWith("[第 ", StringComparison.Ordinal) ||
                   IsCompactPageFooter(line);
        }

        private static bool IsCompactPageFooter(string line)
        {
            // "[1/3]"
            if (line.Length < 5 || line[0] != '[' || line[line.Length - 1] != ']') return false;
            int slash = line.IndexOf('/');
            if (slash <= 1) return false;
            for (int i = 1; i < line.Length - 1; i++)
            {
                if (i == slash) continue;
                if (line[i] < '0' || line[i] > '9') return false;
            }
            return true;
        }

        /// <summary>Parses a leading "[n] " entry tag; returns the tag and the remainder (or -1).</summary>
        public static int ParseEntryTag(string line, out string rest)
        {
            rest = line;
            if (string.IsNullOrEmpty(line) || line[0] != '[') return -1;
            int close = line.IndexOf(']');
            if (close <= 1 || close > 4) return -1;
            int tag = 0;
            for (int i = 1; i < close; i++)
            {
                char c = line[i];
                if (c < '0' || c > '9') return -1;
                tag = tag * 10 + (c - '0');
            }
            rest = close + 1 < line.Length ? line.Substring(close + 1) : string.Empty;
            return tag;
        }

        private static bool IsSinglePercentToken(string t, int start, int length)
        {
            if (length < 2 || t[start + length - 1] != '%') return false;
            int i = start + ((t[start] == '<' || t[start] == '>') ? 1 : 0);
            int end = start + length - 1;
            bool hasDigit = false;
            bool seenDot = false;
            for (; i < end; i++)
            {
                char c = t[i];
                if (c >= '0' && c <= '9') hasDigit = true;
                else if (c == '.' && !seenDot) seenDot = true;
                else return false;
            }
            return hasDigit;
        }

        private static bool IsStandalonePercentToken(string t)
        {
            if (string.IsNullOrEmpty(t)) return false;
            int tilde = t.IndexOf('~');
            if (tilde > 0)
            {
                if (tilde == t.Length - 1)
                    return IsSinglePercentToken(t, 0, tilde);
                return IsSinglePercentToken(t, 0, tilde) && IsSinglePercentToken(t, tilde + 1, t.Length - tilde - 1);
            }
            return IsSinglePercentToken(t, 0, t.Length);
        }

        private static void StyleDetailInto(
            StyledLine l,
            string line,
            OverlayRgba sevColor,
            ref CardTextRole activeRole,
            ref bool activeLethal,
            bool forceResetRole = false,
            bool lightSurface = false)
        {
            var textBody = lightSurface ? OverlayTokens.LightTextBody : OverlayTokens.TextBody;
            var textBright = lightSurface ? OverlayTokens.LightTextBright : OverlayTokens.TextBright;
            var textSummary = lightSurface ? OverlayTokens.LightTextSummary : OverlayTokens.TextSummary;
            var textMeta = lightSurface ? OverlayTokens.LightTextMeta : OverlayTokens.TextMeta;
            var safeCol = lightSurface ? OverlayTokens.LightSafe : OverlayTokens.Safe;

            if (string.IsNullOrEmpty(line)) return;
            int lead = 0;
            while (lead < line.Length && line[lead] == ' ') lead++;
            if (lead > 0) l.Add(line.Substring(0, lead), CardTextRole.Plain, false, textBody);
            string t = line.Substring(lead);
            if (t.Length == 0) return;

            bool isContinuation = !forceResetRole && lead >= 2;
            if (!isContinuation)
            {
                activeRole = CardTextRole.Plain;
                activeLethal = false;
            }

            if (t.StartsWith("直伤合计：", StringComparison.Ordinal) ||
                string.Equals(t, "直伤合计", StringComparison.Ordinal) ||
                string.Equals(t, "直伤合", StringComparison.Ordinal) ||
                t.StartsWith("计：", StringComparison.Ordinal) ||
                t.StartsWith("合计：", StringComparison.Ordinal))
            {
                bool lethal = t.IndexOf("致死", StringComparison.Ordinal) >= 0;
                activeRole = CardTextRole.Summary;
                activeLethal = lethal;
                l.Add(t, CardTextRole.Summary, true, lethal ? sevColor : textSummary);
            }
            else if (t[0] == '!' ||
                     t.IndexOf("致死", StringComparison.Ordinal) >= 0 ||
                     t.StartsWith("（可能", StringComparison.Ordinal) ||
                     t.StartsWith("传送 ", StringComparison.Ordinal) ||
                     string.Equals(t, "传送", StringComparison.Ordinal) ||
                     t.StartsWith("直伤 ", StringComparison.Ordinal))
            {
                activeRole = CardTextRole.Hazard;
                activeLethal = t.IndexOf("致死", StringComparison.Ordinal) >= 0 || t.StartsWith("（可能", StringComparison.Ordinal);
                l.Add(t, CardTextRole.Hazard, true, sevColor);
            }
            else if (t.StartsWith("受击率：", StringComparison.Ordinal) ||
                     string.Equals(t, "受击率", StringComparison.Ordinal) ||
                     string.Equals(t, "受击", StringComparison.Ordinal) ||
                     t.StartsWith("率：", StringComparison.Ordinal) ||
                     t.StartsWith("次数期望：", StringComparison.Ordinal) ||
                     string.Equals(t, "次数期望", StringComparison.Ordinal) ||
                     string.Equals(t, "次数期", StringComparison.Ordinal) ||
                     t.StartsWith("望：", StringComparison.Ordinal) ||
                     t.StartsWith("期望：", StringComparison.Ordinal) ||
                     string.Equals(t, "：", StringComparison.Ordinal) ||
                     (t.StartsWith("：", StringComparison.Ordinal) && t.EndsWith("点", StringComparison.Ordinal)) ||
                     IsStandaloneDamagePointSummaryToken(t))
            {
                activeRole = CardTextRole.Summary;
                activeLethal = false;
                l.Add(t, CardTextRole.Summary, true, textSummary);
            }
            else if (IsFooterLine(t))
            {
                activeRole = CardTextRole.Footer;
                activeLethal = false;
                l.Add(t, CardTextRole.Footer, false, textMeta, OverlayTokens.MetaSizeDelta);
            }
            else if (t.StartsWith("○ ", StringComparison.Ordinal))
            {
                activeRole = CardTextRole.SafeGroup;
                activeLethal = false;
                l.Add(t, CardTextRole.SafeGroup, true, safeCol);
            }
            else if (t.Length >= 2 && IsSeverityGlyph(t[0]))
            {
                activeRole = CardTextRole.Title;
                activeLethal = false;
                l.Add(t, CardTextRole.Title, true, sevColor);
            }
            else if (t[0] == '【' && t[t.Length - 1] == '】')
            {
                bool safeHeader = t.IndexOf("安全", StringComparison.Ordinal) >= 0;
                activeRole = safeHeader ? CardTextRole.SafeGroup : CardTextRole.Header;
                activeLethal = false;
                l.Add(t, activeRole, true, safeHeader ? safeCol : textBright);
            }
            else if (isContinuation && activeRole == CardTextRole.Hazard)
            {
                l.Add(t, CardTextRole.Hazard, true, sevColor);
            }
            else if (isContinuation && activeRole == CardTextRole.Summary)
            {
                bool lethal = activeLethal || t.IndexOf("致死", StringComparison.Ordinal) >= 0;
                activeLethal = lethal;
                l.Add(t, CardTextRole.Summary, true, lethal ? sevColor : textSummary);
            }
            else
            {
                activeRole = CardTextRole.Threat;
                activeLethal = false;
                int colon = t.LastIndexOf('：');
                if (colon > 0 && colon + 1 < t.Length &&
                    (t[t.Length - 1] == '%' ||
                     (t[t.Length - 1] == '~' && IsStandalonePercentToken(t.Substring(colon + 1)))))
                {
                    l.Add(t.Substring(0, colon + 1), CardTextRole.Threat, false, textBody);
                    l.Add(t.Substring(colon + 1), CardTextRole.Number, true, textBright);
                }
                else if (IsStandalonePercentToken(t))
                {
                    l.Add(t, CardTextRole.Number, true, textBright);
                }
                else
                {
                    l.Add(t, CardTextRole.Threat, false, textBody);
                }
            }
        }

        internal static string NormalizeLineEndings(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('\r') < 0) return text ?? string.Empty;
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\r')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                    sb.Append('\n');
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static bool IsStandaloneDamagePointSummaryToken(string t)
        {
            if (string.IsNullOrEmpty(t) || t.Length < 2 || t[t.Length - 1] != '点')
                return false;
            int start = t[0] == '：' ? 1 : 0;
            int end = t.Length - 1;
            if (start >= end) return false;
            bool hasDigit = false;
            for (int i = start; i < end; i++)
            {
                char c = t[i];
                if (c >= '0' && c <= '9') { hasDigit = true; continue; }
                if (c == '~' || c == '/' || c == '.' || c == '+' || c == '-' || c == '<' || c == '>' || c == '?')
                    continue;
                return false;
            }
            return hasDigit;
        }

        /// <summary>Expanded risk card: first line is the title row when <paramref name="hasTitleRow"/>.</summary>
        public static List<StyledLine> StyleCard(string plainText, LandingThreatSeverity severity, bool hasTitleRow)
        {
            return StyleCard(plainText, severity, hasTitleRow, lightSurface: false);
        }

        public static List<StyledLine> StyleCard(string plainText, LandingThreatSeverity severity, bool hasTitleRow, bool lightSurface)
        {
            var sevColor = OverlayTokens.SeverityColor(severity, lightSurface);
            var textBright = lightSurface ? OverlayTokens.LightTextBright : OverlayTokens.TextBright;
            var lines = NormalizeLineEndings(plainText).Split('\n');
            var result = new List<StyledLine>(lines.Length);
            CardTextRole activeRole = CardTextRole.Plain;
            bool activeLethal = false;
            for (int i = 0; i < lines.Length; i++)
            {
                var l = new StyledLine();
                string line = lines[i];
                if (i == 0 && hasTitleRow)
                {
                    int close = line.StartsWith("【", StringComparison.Ordinal) ? line.IndexOf("】 ", StringComparison.Ordinal) : -1;
                    if (close > 0)
                    {
                        l.Add(line.Substring(0, close + 2), CardTextRole.Header, true, textBright, OverlayTokens.TitleSizeDelta);
                        l.Add(line.Substring(close + 2), CardTextRole.Title, true, sevColor, OverlayTokens.TitleSizeDelta);
                    }
                    else
                    {
                        l.Add(line, CardTextRole.Title, true, sevColor, OverlayTokens.TitleSizeDelta);
                    }
                    activeRole = CardTextRole.Title;
                    activeLethal = false;
                }
                else
                {
                    StyleDetailInto(l, line, sevColor, ref activeRole, ref activeLethal, lightSurface: lightSurface);
                }
                result.Add(l);
            }
            return result;
        }

        /// <summary>Quiet pill (safe tiles): uniform colour, footers dimmed.</summary>
        public static List<StyledLine> StyleQuiet(string plainText, OverlayRgba color)
        {
            return StyleQuiet(plainText, color, lightSurface: false);
        }

        public static List<StyledLine> StyleQuiet(string plainText, OverlayRgba color, bool lightSurface)
        {
            var textMeta = lightSurface ? OverlayTokens.LightTextMeta : OverlayTokens.TextMeta;
            var lines = NormalizeLineEndings(plainText).Split('\n');
            var result = new List<StyledLine>(lines.Length);
            for (int i = 0; i < lines.Length; i++)
            {
                var l = new StyledLine();
                if (i > 0 && IsFooterLine(lines[i])) l.Add(lines[i], CardTextRole.Footer, false, textMeta, OverlayTokens.MetaSizeDelta);
                else l.Add(lines[i], CardTextRole.SafeGroup, true, color);
                result.Add(l);
            }
            return result;
        }

        /// <summary>Compact tile badge: "[n]" in bright, the rest in the severity colour.</summary>
        public static List<StyledLine> StyleBadge(string plainText, LandingThreatSeverity severity)
        {
            return StyleBadge(plainText, severity, lightSurface: false);
        }

        public static List<StyledLine> StyleBadge(string plainText, LandingThreatSeverity severity, bool lightSurface)
        {
            var sevColor = OverlayTokens.SeverityColor(severity, lightSurface);
            var textBright = lightSurface ? OverlayTokens.LightTextBright : OverlayTokens.TextBright;
            var result = new List<StyledLine>(1);
            foreach (var line in NormalizeLineEndings(plainText).Split('\n'))
            {
                var l = new StyledLine();
                int glyphLen = 0;
                if (line.Length > 0 && IsSeverityGlyph(line[0])) glyphLen = 1;
                if (glyphLen > 0) l.Add(line.Substring(0, 1), CardTextRole.Title, true, sevColor);
                string rest = line.Substring(glyphLen);
                int tag = ParseEntryTag(rest, out string after);
                if (tag >= 0)
                {
                    l.Add(rest.Substring(0, rest.Length - after.Length), CardTextRole.EntryTag, true, textBright);
                    l.Add(after, CardTextRole.Title, true, sevColor);
                }
                else
                {
                    l.Add(rest, CardTextRole.Title, true, sevColor);
                }
                result.Add(l);
            }
            return result;
        }

        internal static bool IsSeverityGlyph(char c) => c == '▲' || c == '◆' || c == '●' || c == '◇' || c == '○';

        /// <summary>Dense side legend: entry heads "[n] …" coloured by that entry's severity; detail lines inherit it.</summary>
        public static List<StyledLine> StyleLegend(string plainText, Func<int, LandingThreatSeverity> tagSeverity)
        {
            return StyleLegend(plainText, tagSeverity, lightSurface: false);
        }

        public static List<StyledLine> StyleLegend(string plainText, Func<int, LandingThreatSeverity> tagSeverity, bool lightSurface)
        {
            var textBody = lightSurface ? OverlayTokens.LightTextBody : OverlayTokens.TextBody;
            var textBright = lightSurface ? OverlayTokens.LightTextBright : OverlayTokens.TextBright;
            var lines = NormalizeLineEndings(plainText).Split('\n');
            var result = new List<StyledLine>(lines.Length);
            var current = textBody;
            CardTextRole activeRole = CardTextRole.Plain;
            bool activeLethal = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                var l = new StyledLine();
                string rest = line;
                int tag = IsFooterLine(line) ? -1 : ParseEntryTag(line, out rest);
                if (tag >= 0)
                {
                    current = OverlayTokens.SeverityColor(tagSeverity != null ? tagSeverity(tag) : LandingThreatSeverity.Low, lightSurface);
                    string tagText = line.Substring(0, line.Length - rest.Length);
                    l.Add(tagText, CardTextRole.EntryTag, true, current);
                    string restTrim = rest.TrimStart(' ');
                    bool isKindLabel = restTrim == "候选落点" || IsCandidateKindLabel(restTrim);
                    if (isKindLabel)
                    {
                        activeRole = CardTextRole.Header;
                        activeLethal = false;
                        l.Add(rest, CardTextRole.Header, true, textBright);
                    }
                    else
                    {
                        StyleDetailInto(l, rest, current, ref activeRole, ref activeLethal, forceResetRole: true, lightSurface: lightSurface);
                    }
                }
                else
                {
                    StyleDetailInto(l, line, current, ref activeRole, ref activeLethal, lightSurface: lightSurface);
                }
                result.Add(l);
            }
            return result;
        }

        private static bool IsCandidateKindLabel(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (LandingCandidateKind k in Enum.GetValues(typeof(LandingCandidateKind)))
            {
                string tag = LandingThreatPredictor.FormatCandidateKindTag(k);
                if (!string.IsNullOrEmpty(tag) && string.Equals(tag, text, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>Concatenated plain text of styled lines (must equal the input; used by tests).</summary>
        public static string ToPlainText(IReadOnlyList<StyledLine> lines)
        {
            var sb = new StringBuilder(64);
            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                foreach (var s in lines[i].Segments) sb.Append(s.Text);
            }
            return sb.ToString();
        }

        /// <summary>
        /// XML-encodes literal text for FairyGUI's <c>GRichTextField</c> HTML path (<c>UBBEnabled = false</c>).
        /// Matches <c>FairyGUI.Utils.XMLUtils.EncodeString(str, false)</c>: encodes &amp;, &lt;, &gt; so raw
        /// brackets (<c>[b]</c>, <c>[color=...]</c>, <c>[img]</c>), unmatched <c>[</c>, and trailing <c>\</c>
        /// can never inject markup or consume closing tags (A07).
        /// </summary>
        public static string EscapeHtml(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length + 8);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '&') sb.Append("&amp;");
                else if (c == '<') sb.Append("&lt;");
                else if (c == '>') sb.Append("&gt;");
                else if (c == '\r')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                    sb.Append('\n');
                }
                else if (char.IsHighSurrogate(c))
                {
                    // FairyGUI TextField.ParseText unconditionally collapses any high surrogate + following char to ' '
                    // when emojies is unset (and BaseFont.GetGlyph takes 16-bit BMP char only). Emit distinct BMP code-point
                    // tags for valid supplementary scalars and U+FFFD for lone surrogates without consuming the next char (Astra R10 H1).
                    if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    {
                        int cp = char.ConvertToUtf32(c, text[i + 1]);
                        sb.Append("[U+").Append(cp.ToString("X", System.Globalization.CultureInfo.InvariantCulture)).Append(']');
                        i++;
                    }
                    else
                    {
                        sb.Append('\uFFFD');
                    }
                }
                else if (char.IsLowSurrogate(c))
                {
                    sb.Append('\uFFFD');
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Trusted FairyGUI HTML markup (<c>&lt;font&gt;</c>/<c>&lt;b&gt;</c>) with individually XML-encoded literal
        /// text segments for <c>GRichTextField</c> (<c>UBBEnabled = false</c>), immune to UBB injection and backslash escapes (A07).
        /// </summary>
        public static string ToHtml(IReadOnlyList<StyledLine> lines, int baseFont)
        {
            var sb = new StringBuilder(128);
            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                var segs = lines[i].Segments;
                for (int si = 0; si < segs.Count; si++)
                {
                    var s = segs[si];
                    bool sized = s.SizeDelta != 0;
                    sb.Append("<font color=\"").Append(s.Color.ToHexRgb()).Append('"');
                    if (sized) sb.Append(" size=\"").Append(Math.Max(8, baseFont + s.SizeDelta)).Append('"');
                    sb.Append('>');
                    if (s.Bold) sb.Append("<b>");
                    sb.Append(EscapeHtml(s.Text));
                    if (s.Bold) sb.Append("</b>");
                    sb.Append("</font>");
                }
            }
            return sb.ToString();
        }
    }
}
