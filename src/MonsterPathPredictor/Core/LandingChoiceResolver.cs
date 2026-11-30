using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MonsterPathPredictor.Core
{
    /// <summary>
    /// Snapshot of a single game-computed terminal candidate (from <c>RoadLineManager._SearchTerminals</c>)
    /// along with its root-to-terminal node paths reconstructed via <c>RoadLineData.PreLines</c>.
    /// </summary>
    public readonly struct LandingTerminalCandidate
    {
        public int TerminalLandId { get; }
        public int TotalStep { get; }
        public IReadOnlyList<IReadOnlyList<int>> RootToTerminalPaths { get; }

        public LandingTerminalCandidate(
            int terminalLandId,
            int totalStep,
            IReadOnlyList<IReadOnlyList<int>> rootToTerminalPaths)
        {
            TerminalLandId = terminalLandId;
            TotalStep = totalStep;
            RootToTerminalPaths = rootToTerminalPaths ?? Array.Empty<IReadOnlyList<int>>();
        }
    }

    /// <summary>
    /// Pure Core resolver that binds post-dice selectable landing terminals strictly to the current
    /// actor tile (<paramref name="standLandId"/>), remaining steps (<paramref name="canStep"/>),
    /// and currently enabled first-step arrows (<paramref name="enabledFirstEdges"/>).
    /// Prevents stale async <c>stopEffects</c> leakage and enforces restricted/tutorial arrow forks.
    /// </summary>
    public static class LandingChoiceResolver
    {
        public static List<int> ResolveCandidates(
            BoardGraph board,
            int standLandId,
            int canStep,
            IReadOnlyCollection<int> enabledFirstEdges,
            IReadOnlyList<LandingTerminalCandidate> searchTerminals)
        {
            var result = new List<int>();
            if (board == null || !board.Contains(standLandId) || canStep <= 0)
                return result;

            var validFirstEdges = FilterValidFirstEdges(board, standLandId, enabledFirstEdges);
            if (validFirstEdges.Count == 0)
                return result;

            var graphReachable = ComputeGraphReachableTerminals(board, standLandId, canStep, validFirstEdges);

            if (searchTerminals != null && searchTerminals.Count > 0)
            {
                var seen = new HashSet<int>();
                for (int i = 0; i < searchTerminals.Count; i++)
                {
                    var cand = searchTerminals[i];
                    if (!board.Contains(cand.TerminalLandId)) continue;
                    if (cand.TotalStep <= 0 || cand.TotalStep > canStep) continue;

                    bool accepted = false;
                    if (cand.RootToTerminalPaths != null && cand.RootToTerminalPaths.Count > 0)
                    {
                        for (int pi = 0; pi < cand.RootToTerminalPaths.Count; pi++)
                        {
                            var path = cand.RootToTerminalPaths[pi];
                            if (IsPathConsistentWithChoice(board, path, standLandId, canStep, cand.TerminalLandId, cand.TotalStep, validFirstEdges))
                            {
                                accepted = true;
                                break;
                            }
                        }
                    }
                    else
                    {
                        // Path chains unavailable: accept only if TotalStep matches and the terminal is
                        // genuinely reachable on the current board through an enabled first edge.
                        accepted = cand.TotalStep == canStep && graphReachable.Contains(cand.TerminalLandId);
                    }

                    if (accepted && seen.Add(cand.TerminalLandId))
                    {
                        result.Add(cand.TerminalLandId);
                    }
                }
            }

            if (result.Count == 0 && graphReachable.Count > 0)
            {
                foreach (int tid in graphReachable)
                {
                    result.Add(tid);
                }
            }

            result.Sort();
            return result;
        }

        public static HashSet<int> ComputeGraphReachableTerminals(
            BoardGraph board,
            int standLandId,
            int canStep,
            IReadOnlyCollection<int> enabledFirstEdges)
        {
            var terminals = new HashSet<int>();
            if (board == null || !board.Contains(standLandId) || canStep <= 0)
                return terminals;

            var validFirstEdges = FilterValidFirstEdges(board, standLandId, enabledFirstEdges);
            if (validFirstEdges.Count == 0)
                return terminals;

            var current = new HashSet<(int CurLandId, int PrevLandId)>();
            foreach (int firstNext in validFirstEdges)
            {
                current.Add((firstNext, standLandId));
            }

            for (int step = 1; step < canStep && current.Count > 0; step++)
            {
                var next = new HashSet<(int CurLandId, int PrevLandId)>();
                foreach (var st in current)
                {
                    var nbs = board.GetValidNeighbors(st.CurLandId);
                    bool advanced = false;
                    for (int i = 0; i < nbs.Count; i++)
                    {
                        int nb = nbs[i];
                        if (nb == st.PrevLandId) continue;
                        next.Add((nb, st.CurLandId));
                        advanced = true;
                    }
                    if (!advanced)
                    {
                        // Dead-end tile with no non-backtrack continuation: player stops here early.
                        terminals.Add(st.CurLandId);
                    }
                }
                current = next;
            }

            foreach (var st in current)
            {
                terminals.Add(st.CurLandId);
            }
            return terminals;
        }

        private static HashSet<int> FilterValidFirstEdges(
            BoardGraph board,
            int standLandId,
            IReadOnlyCollection<int> enabledFirstEdges)
        {
            var set = new HashSet<int>();
            if (enabledFirstEdges == null) return set;
            foreach (int nextId in enabledFirstEdges)
            {
                if (board.IsValidNeighbor(standLandId, nextId))
                {
                    set.Add(nextId);
                }
            }
            return set;
        }

        private static bool IsPathConsistentWithChoice(
            BoardGraph board,
            IReadOnlyList<int> path,
            int standLandId,
            int canStep,
            int expectedTerminal,
            int expectedTotalStep,
            HashSet<int> validFirstEdges)
        {
            if (path == null || path.Count < 2) return false;
            if (path[0] != standLandId) return false;
            if (!validFirstEdges.Contains(path[1])) return false;
            if (path[path.Count - 1] != expectedTerminal) return false;

            int walkedSteps = path.Count - 1;
            if (walkedSteps != expectedTotalStep) return false;

            for (int i = 0; i < path.Count - 1; i++)
            {
                if (!board.IsValidNeighbor(path[i], path[i + 1])) return false;
            }

            if (walkedSteps == canStep) return true;

            // Shorter path than canStep is only valid if it stopped at a dead-end tile (no non-backtrack neighbor).
            int prev = path[path.Count - 2];
            int last = path[path.Count - 1];
            var nbs = board.GetValidNeighbors(last);
            for (int i = 0; i < nbs.Count; i++)
            {
                if (nbs[i] != prev) return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Pure Core text-fitting helper for landing-threat cards.
    /// Shortens ONLY the monster display name when horizontal width is tight so the trailing
    /// distance and percentage (<c>追击 X 格后攻击，概率：XX.XX%</c>) are NEVER clipped off.
    /// </summary>
    public static class LandingCardTextFormatter
    {
        private const string ThreatPrefixMarker = ".会被 ";
        private const string ThreatMiddleMarker = " 追击 ";

        /// <summary>
        /// Shortens monster names inside threat lines to fit within <paramref name="maxVisualUnits"/>
        /// (CJK chars count as 2 units, ASCII as 1 unit) while preserving every distance and percentage token.
        /// </summary>
        public static string FitCardTextPreservingPercentages(string cardText, int maxVisualUnits)
        {
            if (string.IsNullOrEmpty(cardText) || maxVisualUnits <= 0) return cardText ?? string.Empty;
            var lines = cardText.Split('\n');
            var sb = new StringBuilder(cardText.Length);
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) sb.Append('\n');
                sb.Append(FitSingleLinePreservingPercentage(lines[i], maxVisualUnits));
            }
            return sb.ToString();
        }

        public static string FitSingleLinePreservingPercentage(string line, int maxVisualUnits)
        {
            if (string.IsNullOrEmpty(line) || maxVisualUnits <= 0) return line ?? string.Empty;
            if (EstimateVisualUnits(line) <= maxVisualUnits) return line;

            int pIdx = line.IndexOf(ThreatPrefixMarker, StringComparison.Ordinal);
            if (pIdx >= 0)
            {
                int nameStart = pIdx + ThreatPrefixMarker.Length;
                int midIdx = line.IndexOf(ThreatMiddleMarker, nameStart, StringComparison.Ordinal);
                if (midIdx > nameStart)
                {
                    string prefix = line.Substring(0, nameStart);
                    string name = line.Substring(nameStart, midIdx - nameStart);
                    string suffix = line.Substring(midIdx);
                    int fixedUnits = EstimateVisualUnits(prefix) + EstimateVisualUnits(suffix);
                    int availForName = Math.Max(4, maxVisualUnits - fixedUnits);
                    string shortName = TruncateByVisualUnits(name, availForName);
                    string candidate = prefix + shortName + suffix;
                    if (EstimateVisualUnits(candidate) <= maxVisualUnits) return candidate;

                    // Extreme narrow viewport: compact boilerplate wording while keeping index, short name, distance, and exact percentage!
                    string compactSuffix = CompactSuffixKeepingPercentage(suffix);
                    int compactFixed = EstimateVisualUnits(prefix.Replace("会被 ", string.Empty)) + EstimateVisualUnits(compactSuffix);
                    string compactPrefix = prefix.Replace("会被 ", string.Empty);
                    int availCompact = Math.Max(4, maxVisualUnits - compactFixed);
                    return compactPrefix + TruncateByVisualUnits(name, availCompact) + compactSuffix;
                }
            }

            // Conditional threat line ("*若前序队友阵亡，可能被 NAME 追击 ...")
            int condBe = line.IndexOf("可能被 ", StringComparison.Ordinal);
            if (condBe >= 0)
            {
                int nameStart = condBe + "可能被 ".Length;
                int midIdx = line.IndexOf(ThreatMiddleMarker, nameStart, StringComparison.Ordinal);
                if (midIdx > nameStart)
                {
                    string prefix = line.Substring(0, nameStart);
                    string name = line.Substring(nameStart, midIdx - nameStart);
                    string suffix = line.Substring(midIdx);
                    int fixedUnits = EstimateVisualUnits(prefix) + EstimateVisualUnits(suffix);
                    if (maxVisualUnits - fixedUnits >= 4)
                    {
                        return prefix + TruncateByVisualUnits(name, maxVisualUnits - fixedUnits) + suffix;
                    }
                    string shortPrefix = "*队友亡→";
                    string compactSuffix = CompactSuffixKeepingPercentage(suffix);
                    int avail = Math.Max(4, maxVisualUnits - EstimateVisualUnits(shortPrefix) - EstimateVisualUnits(compactSuffix));
                    return shortPrefix + TruncateByVisualUnits(name, avail) + compactSuffix;
                }
            }

            return line;
        }

        private static string CompactSuffixKeepingPercentage(string suffix)
        {
            if (string.IsNullOrEmpty(suffix)) return string.Empty;
            return suffix
                .Replace(" 追击 ", " 追")
                .Replace(" 格后攻击，概率：", "格 ")
                .Replace(" 格后攻击（概率：", "格 ")
                .Replace("）", string.Empty);
        }

        public static int EstimateVisualUnits(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int units = 0;
            for (int i = 0; i < text.Length; i++)
            {
                units += text[i] > 0x7F ? 2 : 1;
            }
            return units;
        }

        public static string TruncateByVisualUnits(string text, int maxUnits)
        {
            if (string.IsNullOrEmpty(text) || maxUnits <= 0) return string.Empty;
            if (EstimateVisualUnits(text) <= maxUnits) return text;
            if (maxUnits <= 2) return text.Substring(0, 1);

            int budget = maxUnits - 2; // reserve 2 visual units for '…'
            int used = 0;
            int end = 0;
            while (end < text.Length)
            {
                int charUnits = text[end] > 0x7F ? 2 : 1;
                if (used + charUnits > budget) break;
                used += charUnits;
                end++;
            }
            if (end <= 0) end = 1;
            return text.Substring(0, end) + "…";
        }
    }
}
