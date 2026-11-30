using System;
using System.Collections.Generic;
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
    /// Pure Core resolver matching shipped <c>RoadLineManager.FindCurPath</c> &amp; <c>UnitLand.CanSelectedLandId</c>:
    /// emits terminals strictly at exact remaining step 0, forbids immediate reversals after step 0,
    /// binds to current origin/budget/enabled first edges, and detects mismatched previous-choice search generations.
    /// </summary>
    public static class LandingChoiceResolver
    {
        /// <summary>
        /// Primary synchronous path resolver consuming leaves (<c>RoadLineData.Step == 0</c>) from
        /// <c>RoadLineManager._SearchPossiblePaths</c>. Detects stale previous-choice generations when
        /// leaves originate from a different tile or have a different step length than <paramref name="canStep"/>.
        /// </summary>
        public static List<int> ResolveFromSearchPaths(
            BoardGraph board,
            int standLandId,
            int canStep,
            IReadOnlyCollection<int> enabledFirstEdges,
            IReadOnlyList<IReadOnlyList<int>> searchLeafPaths,
            out bool mismatchedSearchGeneration)
        {
            mismatchedSearchGeneration = false;
            var result = new List<int>();
            if (board == null || !board.Contains(standLandId) || canStep <= 0)
                return result;

            var validFirstEdges = FilterValidFirstEdges(board, standLandId, enabledFirstEdges);
            if (validFirstEdges.Count == 0)
                return result;

            if (searchLeafPaths == null || searchLeafPaths.Count == 0)
            {
                mismatchedSearchGeneration = true;
                return result;
            }

            bool sawAnyWellFormedPath = false;
            var seen = new HashSet<int>();
            for (int i = 0; i < searchLeafPaths.Count; i++)
            {
                var path = searchLeafPaths[i];
                if (path == null || path.Count < 2) continue;
                sawAnyWellFormedPath = true;

                // Any leaf whose origin or step length disagrees with the current actor state proves
                // RoadLineManager still holds a previous choice's search results (D2-M2).
                if (path[0] != standLandId || path.Count - 1 != canStep)
                {
                    mismatchedSearchGeneration = true;
                    result.Clear();
                    return result;
                }

                if (!validFirstEdges.Contains(path[1])) continue;
                if (!IsValidNonBacktrackWalk(board, path)) continue;

                int terminal = path[path.Count - 1];
                if (board.Contains(terminal) && seen.Add(terminal))
                {
                    result.Add(terminal);
                }
            }

            if (!sawAnyWellFormedPath)
            {
                mismatchedSearchGeneration = true;
                return result;
            }

            result.Sort();
            return result;
        }

        /// <summary>
        /// Resolves selectable terminals from <c>_SearchTerminals</c> candidates, safely handling
        /// uninitialized <c>TotalStep == 0</c> effects (D2-H1) and enforcing exact-step non-backtrack parity (D2-M1).
        /// </summary>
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

                    bool accepted = false;
                    if (cand.RootToTerminalPaths != null && cand.RootToTerminalPaths.Count > 0)
                    {
                        if (cand.TotalStep == canStep || cand.TotalStep == 0)
                        {
                            for (int pi = 0; pi < cand.RootToTerminalPaths.Count; pi++)
                            {
                                var path = cand.RootToTerminalPaths[pi];
                                if (IsPathConsistentWithChoice(board, path, standLandId, canStep, cand.TerminalLandId, validFirstEdges))
                                {
                                    accepted = true;
                                    break;
                                }
                            }
                        }
                    }
                    else
                    {
                        // D2-H1: Newly created/reused StopEffectData retains TotalStep == 0 until async CreateEffect
                        // runs; validate against exact graph reachability instead of dropping the valid terminal!
                        if ((cand.TotalStep == canStep || cand.TotalStep == 0) &&
                            graphReachable.Contains(cand.TerminalLandId))
                        {
                            accepted = true;
                        }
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

        /// <summary>
        /// Exact-step non-backtracking terminal search matching shipped <c>RoadLineManager.FindCurPath</c>:
        /// advances strictly from <paramref name="enabledFirstEdges"/>, forbids immediate reversals after step 0,
        /// and emits terminals ONLY when remaining steps reach zero (dead ends before step 0 emit no terminal, D2-M1).
        /// </summary>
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
                    for (int i = 0; i < nbs.Count; i++)
                    {
                        int nb = nbs[i];
                        if (nb == st.PrevLandId) continue;
                        next.Add((nb, st.CurLandId));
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

        private static bool IsValidNonBacktrackWalk(BoardGraph board, IReadOnlyList<int> path)
        {
            if (path == null || path.Count < 2) return false;
            for (int i = 0; i < path.Count - 1; i++)
            {
                if (!board.IsValidNeighbor(path[i], path[i + 1])) return false;
                if (i > 0 && path[i + 1] == path[i - 1]) return false;
            }
            return true;
        }

        private static bool IsPathConsistentWithChoice(
            BoardGraph board,
            IReadOnlyList<int> path,
            int standLandId,
            int canStep,
            int expectedTerminal,
            HashSet<int> validFirstEdges)
        {
            if (path == null || path.Count != canStep + 1) return false;
            if (path[0] != standLandId) return false;
            if (!validFirstEdges.Contains(path[1])) return false;
            if (path[path.Count - 1] != expectedTerminal) return false;
            return IsValidNonBacktrackWalk(board, path);
        }
    }

    /// <summary>
    /// Pure Core text-fitting helper for landing-threat cards.
    /// Shortens ONLY monster display names and wraps long multi-distance breakdown clauses across
    /// indented continuation lines so EVERY line strictly fits within <c>maxVisualUnits</c> and NO
    /// trailing distance or percentage token (<c>XX.XX%</c>) is ever clipped off (D1-H8, D2-M6).
    /// </summary>
    public static class LandingCardTextFormatter
    {
        private const string ThreatPrefixMarker = ".会被 ";
        private const string ThreatMiddleMarker = " 追击 ";

        public static string FitCardTextPreservingPercentages(string cardText, int maxVisualUnits)
        {
            if (string.IsNullOrEmpty(cardText) || maxVisualUnits <= 0) return cardText ?? string.Empty;
            var lines = cardText.Split('\n');
            var sb = new StringBuilder(cardText.Length + 32);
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

            // If line has a parenthesized multi-distance detail suffix "（...）", split it onto wrapped
            // continuation lines FIRST so the headline stays concise and every distance/percentage fits (D2-M6).
            int detailOpen = line.LastIndexOf('（');
            if (detailOpen > 0 && line[line.Length - 1] == '）')
            {
                string head = line.Substring(0, detailOpen);
                string detailBody = line.Substring(detailOpen + 1, line.Length - detailOpen - 2);
                if (detailBody.IndexOf('/') >= 0)
                {
                    string fittedHead = FitHeadlinePreservingPercentage(head, maxVisualUnits);
                    string wrappedDetails = WrapSlashTokens(detailBody, maxVisualUnits, indent: "  ");
                    return fittedHead + "\n" + wrappedDetails;
                }
            }

            return FitHeadlinePreservingPercentage(line, maxVisualUnits);
        }

        private static string FitHeadlinePreservingPercentage(string line, int maxVisualUnits)
        {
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
                    if (maxVisualUnits - fixedUnits >= 4)
                    {
                        return prefix + TruncateByVisualUnits(name, maxVisualUnits - fixedUnits) + suffix;
                    }

                    string compactPrefix = prefix.Replace("会被 ", string.Empty);
                    string compactSuffix = CompactSuffixKeepingPercentage(suffix);
                    int compactFixed = EstimateVisualUnits(compactPrefix) + EstimateVisualUnits(compactSuffix);
                    int avail = Math.Max(4, maxVisualUnits - compactFixed);
                    string candidate = compactPrefix + TruncateByVisualUnits(name, avail) + compactSuffix;
                    if (EstimateVisualUnits(candidate) <= maxVisualUnits) return candidate;

                    // If multi-distance list itself (e.g. "2/3/4/5/6/7格") overflows a very narrow budget,
                    // split probability onto a second indented line so percentage is NEVER clipped.
                    int pctIdx = candidate.LastIndexOf(' ');
                    if (pctIdx > 0 && pctIdx < candidate.Length - 1)
                    {
                        return candidate.Substring(0, pctIdx) + "\n  " + candidate.Substring(pctIdx + 1);
                    }
                    return candidate;
                }
            }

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
                    string shortPrefix = "*条件→";
                    string compactSuffix = CompactSuffixKeepingPercentage(suffix);
                    int avail = Math.Max(4, maxVisualUnits - EstimateVisualUnits(shortPrefix) - EstimateVisualUnits(compactSuffix));
                    return shortPrefix + TruncateByVisualUnits(name, avail) + compactSuffix;
                }
            }

            return WrapGeneralLine(line, maxVisualUnits);
        }

        private static string WrapSlashTokens(string body, int maxVisualUnits, string indent)
        {
            var tokens = body.Split('/');
            var sb = new StringBuilder(body.Length + 16);
            int indentUnits = EstimateVisualUnits(indent);
            int curUnits = 0;
            for (int i = 0; i < tokens.Length; i++)
            {
                string tok = tokens[i];
                int tokUnits = EstimateVisualUnits(tok);
                if (curUnits == 0)
                {
                    sb.Append(indent).Append(tok);
                    curUnits = indentUnits + tokUnits;
                }
                else if (curUnits + 1 + tokUnits <= maxVisualUnits)
                {
                    sb.Append('/').Append(tok);
                    curUnits += 1 + tokUnits;
                }
                else
                {
                    sb.Append('\n').Append(indent).Append(tok);
                    curUnits = indentUnits + tokUnits;
                }
            }
            return sb.ToString();
        }

        private static string WrapGeneralLine(string line, int maxVisualUnits)
        {
            if (EstimateVisualUnits(line) <= maxVisualUnits || maxVisualUnits < 6) return line;
            var sb = new StringBuilder(line.Length + 8);
            int used = 0;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                int u = ch > 0x7F ? 2 : 1;
                if (used > 0 && used + u > maxVisualUnits)
                {
                    sb.Append('\n').Append("  ");
                    used = 2;
                }
                sb.Append(ch);
                used += u;
            }
            return sb.ToString();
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

            int budget = maxUnits - 2;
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
