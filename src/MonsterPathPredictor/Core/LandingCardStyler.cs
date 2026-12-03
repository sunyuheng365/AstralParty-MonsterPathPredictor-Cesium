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
        /// Expanded risk-card text: title row (【header】 ▲高危 88.00% …) followed by the untouched FullCardText
        /// body (its leading header line is folded into the title row). Safe summaries return FullCardText as-is.
        /// </summary>
        public static string BuildRiskCardText(LandingTileThreatSummary s, out bool hasTitleRow)
        {
            hasTitleRow = false;
            string full = s != null && !string.IsNullOrEmpty(s.FullCardText) ? s.FullCardText : "安全";
            if (s == null || s.IsSafe) return full;
            string header = LandingThreatPredictor.FormatCandidateHeader(s);
            string body = full;
            if (!string.IsNullOrEmpty(header))
            {
                if (string.Equals(full, header, StringComparison.Ordinal)) body = string.Empty;
                else if (full.StartsWith(header + "\n", StringComparison.Ordinal)) body = full.Substring(header.Length + 1);
            }
            hasTitleRow = true;
            return BuildTitleRow(s, header) + (string.IsNullOrEmpty(body) ? string.Empty : ("\n" + body));
        }

        public static string BuildTitleRow(LandingTileThreatSummary s, string header)
        {
            var sev = s.Severity;
            string core = LandingBadgeFormatter.FormatThreatCore(s);
            var sb = new StringBuilder(48);
            if (!string.IsNullOrEmpty(header)) sb.Append(header).Append(' ');
            sb.Append(OverlayTokens.SeverityGlyph(sev)).Append(OverlayTokens.SeverityLabel(sev));
            if (!string.IsNullOrEmpty(core)) sb.Append(' ').Append(core);
            return sb.ToString();
        }

        /// <summary>Quiet pill text: shape glyph + the exact safe text (e.g. "○ 【P2 安全】").</summary>
        public static string BuildQuietSafeText(LandingTileThreatSummary s)
        {
            string full = s != null && !string.IsNullOrEmpty(s.FullCardText) ? s.FullCardText : "安全";
            return OverlayTokens.SeverityGlyph(LandingThreatSeverity.Safe) + " " + full;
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

        private static void StyleDetailInto(StyledLine l, string line, OverlayRgba sevColor)
        {
            if (string.IsNullOrEmpty(line)) return;
            int lead = 0;
            while (lead < line.Length && line[lead] == ' ') lead++;
            if (lead > 0) l.Add(line.Substring(0, lead), CardTextRole.Plain, false, OverlayTokens.TextBody);
            string t = line.Substring(lead);
            if (t.Length == 0) return;

            if (t[0] == '!')
            {
                l.Add(t, CardTextRole.Hazard, true, sevColor);
            }
            else if (t.StartsWith("受击率：", StringComparison.Ordinal))
            {
                l.Add(t, CardTextRole.Summary, true, OverlayTokens.TextSummary);
            }
            else if (t.StartsWith("直伤合计：", StringComparison.Ordinal))
            {
                bool lethal = t.IndexOf("致死", StringComparison.Ordinal) >= 0;
                l.Add(t, CardTextRole.Summary, true, lethal ? sevColor : OverlayTokens.TextSummary);
            }
            else if (IsFooterLine(t))
            {
                l.Add(t, CardTextRole.Footer, false, OverlayTokens.TextMeta, OverlayTokens.MetaSizeDelta);
            }
            else if (t.StartsWith("○ ", StringComparison.Ordinal))
            {
                l.Add(t, CardTextRole.SafeGroup, true, OverlayTokens.Safe);
            }
            else if (t[0] == '【' && t[t.Length - 1] == '】')
            {
                l.Add(t, t.IndexOf("安全", StringComparison.Ordinal) >= 0 ? CardTextRole.SafeGroup : CardTextRole.Header, true,
                    t.IndexOf("安全", StringComparison.Ordinal) >= 0 ? OverlayTokens.Safe : OverlayTokens.TextBright);
            }
            else
            {
                int colon = t.LastIndexOf('：');
                if (colon > 0 && colon + 1 < t.Length && t[t.Length - 1] == '%')
                {
                    l.Add(t.Substring(0, colon + 1), CardTextRole.Threat, false, OverlayTokens.TextBody);
                    l.Add(t.Substring(colon + 1), CardTextRole.Number, true, OverlayTokens.TextBright);
                }
                else
                {
                    l.Add(t, CardTextRole.Threat, false, OverlayTokens.TextBody);
                }
            }
        }

        /// <summary>Expanded risk card: first line is the title row when <paramref name="hasTitleRow"/>.</summary>
        public static List<StyledLine> StyleCard(string plainText, LandingThreatSeverity severity, bool hasTitleRow)
        {
            var sevColor = OverlayTokens.SeverityColor(severity);
            var lines = (plainText ?? string.Empty).Split('\n');
            var result = new List<StyledLine>(lines.Length);
            for (int i = 0; i < lines.Length; i++)
            {
                var l = new StyledLine();
                string line = lines[i];
                if (i == 0 && hasTitleRow)
                {
                    int close = line.StartsWith("【", StringComparison.Ordinal) ? line.IndexOf("】 ", StringComparison.Ordinal) : -1;
                    if (close > 0)
                    {
                        l.Add(line.Substring(0, close + 2), CardTextRole.Header, true, OverlayTokens.TextBright, OverlayTokens.TitleSizeDelta);
                        l.Add(line.Substring(close + 2), CardTextRole.Title, true, sevColor, OverlayTokens.TitleSizeDelta);
                    }
                    else
                    {
                        l.Add(line, CardTextRole.Title, true, sevColor, OverlayTokens.TitleSizeDelta);
                    }
                }
                else
                {
                    StyleDetailInto(l, line, sevColor);
                }
                result.Add(l);
            }
            return result;
        }

        /// <summary>Quiet pill (safe tiles): uniform colour, footers dimmed.</summary>
        public static List<StyledLine> StyleQuiet(string plainText, OverlayRgba color)
        {
            var lines = (plainText ?? string.Empty).Split('\n');
            var result = new List<StyledLine>(lines.Length);
            for (int i = 0; i < lines.Length; i++)
            {
                var l = new StyledLine();
                if (i > 0 && IsFooterLine(lines[i])) l.Add(lines[i], CardTextRole.Footer, false, OverlayTokens.TextMeta, OverlayTokens.MetaSizeDelta);
                else l.Add(lines[i], CardTextRole.SafeGroup, true, color);
                result.Add(l);
            }
            return result;
        }

        /// <summary>Compact tile badge: "[n]" in bright, the rest in the severity colour.</summary>
        public static List<StyledLine> StyleBadge(string plainText, LandingThreatSeverity severity)
        {
            var sevColor = OverlayTokens.SeverityColor(severity);
            var result = new List<StyledLine>(1);
            foreach (var line in (plainText ?? string.Empty).Split('\n'))
            {
                var l = new StyledLine();
                int glyphLen = 0;
                if (line.Length > 0 && IsSeverityGlyph(line[0])) glyphLen = 1;
                if (glyphLen > 0) l.Add(line.Substring(0, 1), CardTextRole.Title, true, sevColor);
                string rest = line.Substring(glyphLen);
                int tag = ParseEntryTag(rest, out string after);
                if (tag >= 0)
                {
                    l.Add(rest.Substring(0, rest.Length - after.Length), CardTextRole.EntryTag, true, OverlayTokens.TextBright);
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
            var lines = (plainText ?? string.Empty).Split('\n');
            var result = new List<StyledLine>(lines.Length);
            var current = OverlayTokens.TextBody;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                var l = new StyledLine();
                string rest = line;
                int tag = IsFooterLine(line) ? -1 : ParseEntryTag(line, out rest);
                if (tag >= 0)
                {
                    current = OverlayTokens.SeverityColor(tagSeverity != null ? tagSeverity(tag) : LandingThreatSeverity.Low);
                    string tagText = line.Substring(0, line.Length - rest.Length);
                    l.Add(tagText, CardTextRole.EntryTag, true, current);
                    string restTrim = rest.TrimStart(' ');
                    bool isKindLabel = restTrim == "候选落点" || IsCandidateKindLabel(restTrim);
                    if (isKindLabel) l.Add(rest, CardTextRole.Header, true, OverlayTokens.TextBright);
                    else StyleDetailInto(l, rest, current);
                }
                else
                {
                    StyleDetailInto(l, line, current);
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

        /// <summary>FairyGUI UBB markup ([size]/[b]/[color]); GTextField XML-escapes the raw text before UBB parsing.</summary>
        public static string ToUbb(IReadOnlyList<StyledLine> lines, int baseFont)
        {
            var sb = new StringBuilder(128);
            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                foreach (var s in lines[i].Segments)
                {
                    bool sized = s.SizeDelta != 0;
                    if (sized) sb.Append("[size=").Append(Math.Max(8, baseFont + s.SizeDelta)).Append(']');
                    if (s.Bold) sb.Append("[b]");
                    sb.Append("[color=").Append(s.Color.ToHexRgb()).Append(']');
                    sb.Append(s.Text);
                    sb.Append("[/color]");
                    if (s.Bold) sb.Append("[/b]");
                    if (sized) sb.Append("[/size]");
                }
            }
            return sb.ToString();
        }
    }
}
