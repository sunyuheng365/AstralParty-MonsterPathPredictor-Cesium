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
            var coveredFirstEdges = new HashSet<int>();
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

                if (!IsValidNonBacktrackWalk(board, path)) continue;
                // D4-M5: RoadLineManager.GetPossiblePaths searches the exact same selectable first-edge set
                // that MoveArrowManager.CreateArrow builds arrows for. A valid non-backtrack leaf starting on
                // an edge outside enabledFirstEdges proves either _arrowPool is still partially constructed or
                // _SearchPossiblePaths still belongs to a prior choice generation.
                if (!validFirstEdges.Contains(path[1]))
                {
                    mismatchedSearchGeneration = true;
                    result.Clear();
                    return result;
                }

                coveredFirstEdges.Add(path[1]);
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

            // D3-M1 / D5-M7: If an enabled arrow's first edge CAN complete exact canStep steps on the board yet has
            // ZERO matching leaves in _SearchPossiblePaths, RoadLineManager still holds a prior choice's search!
            // Uses O(|E|) directed-edge cycle detection so huge canStep on cyclic graphs never allocates O(canStep).
            foreach (int firstEdge in validFirstEdges)
            {
                if (coveredFirstEdges.Contains(firstEdge)) continue;
                if (HasAnyNonBacktrackingWalk(board, standLandId, firstEdge, canStep))
                {
                    mismatchedSearchGeneration = true;
                    result.Clear();
                    return result;
                }
            }

            result.Sort();
            return result;
        }

        /// <summary>
        /// Reconstructs a full tile path from a linked <c>PreLines</c>-style segment chain with true
        /// reference-cycle detection and an explicit work cap (never silently truncating at 64 segments, D3-L4).
        /// </summary>
        public static List<int> ReconstructPathChain<TNode>(
            TNode leaf,
            Func<TNode, IReadOnlyList<int>> getPath,
            Func<TNode, TNode> getParent,
            out bool chainInvalid,
            int maxChainSegments = 4096) where TNode : class
        {
            chainInvalid = false;
            if (leaf == null || getPath == null || getParent == null) return null;
            var segments = new List<IReadOnlyList<int>>(4);
            var visited = new HashSet<TNode>(ReferenceEqualityComparer<TNode>.Instance);
            var cur = leaf;
            while (cur != null)
            {
                // D4-L2: Apply work cap to visited nodes on every iteration (including empty-path segments).
                if (visited.Count >= maxChainSegments || !visited.Add(cur))
                {
                    chainInvalid = true;
                    return null;
                }
                var path = getPath(cur);
                if (path != null && path.Count > 0)
                {
                    segments.Add(path);
                }
                cur = getParent(cur);
            }
            if (segments.Count == 0) return null;

            var merged = new List<int>(16);
            for (int si = segments.Count - 1; si >= 0; si--)
            {
                var seg = segments[si];
                for (int ni = 0; ni < seg.Count; ni++)
                {
                    int nodeId = seg[ni];
                    if (merged.Count > 0 && merged[merged.Count - 1] == nodeId) continue;
                    merged.Add(nodeId);
                }
            }
            return merged;
        }

        private sealed class ReferenceEqualityComparer<T> : IEqualityComparer<T> where T : class
        {
            public static readonly ReferenceEqualityComparer<T> Instance = new ReferenceEqualityComparer<T>();
            public bool Equals(T x, T y) => ReferenceEquals(x, y);
            public int GetHashCode(T obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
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
        /// O(|E|) existence check for a non-backtracking walk of exact length <paramref name="canStep"/>
        /// starting with <paramref name="standLandId"/> -> <paramref name="firstEdge"/> (D5-M7 / D6-M2).
        /// Uses iterative 3-color DFS on the directed non-backtracking state graph <c>(cur, prev)</c>:
        /// an ancestor on the active DFS stack (gray) proves a true directed cycle of unbounded length,
        /// whereas a finished state reached via a converging acyclic branch (black) reuses its memoized
        /// finite longest-walk length without falsely classifying a DAG merge as a cycle!
        /// </summary>
        public static bool HasAnyNonBacktrackingWalk(
            BoardGraph board,
            int standLandId,
            int firstEdge,
            int canStep)
        {
            if (board == null || canStep <= 0 || !board.IsValidNeighbor(standLandId, firstEdge))
                return false;
            if (canStep == 1) return true;

            int targetRemaining = canStep - 1;
            var start = (firstEdge, standLandId);
            // 1 = on active stack (gray), 2 = finished (black)
            var color = new Dictionary<(int CurLandId, int PrevLandId), byte>(32);
            var longest = new Dictionary<(int CurLandId, int PrevLandId), int>(32);
            var stack = new Stack<((int CurLandId, int PrevLandId) State, IReadOnlyList<int> Neighbors, int NextIdx, int Best)>(32);

            color[start] = 1;
            stack.Push((start, board.GetValidNeighbors(start.firstEdge), 0, 0));

            while (stack.Count > 0)
            {
                var frame = stack.Pop();
                var st = frame.State;
                var nbs = frame.Neighbors;
                int idx = frame.NextIdx;
                int best = frame.Best;

                bool pushedChild = false;
                while (idx < nbs.Count)
                {
                    int nb = nbs[idx++];
                    if (nb == st.PrevLandId) continue;
                    var nxt = (nb, st.CurLandId);
                    if (color.TryGetValue(nxt, out byte c))
                    {
                        if (c == 1)
                        {
                            // True directed non-backtracking cycle on active path -> arbitrary length exists!
                            return true;
                        }
                        int cand = 1 + longest[nxt];
                        if (cand > best) best = cand;
                        if (best >= targetRemaining) return true;
                        continue;
                    }
                    // Save parent progress and descend into unvisited child state.
                    stack.Push((st, nbs, idx, best));
                    color[nxt] = 1;
                    stack.Push((nxt, board.GetValidNeighbors(nb), 0, 0));
                    pushedChild = true;
                    break;
                }

                if (pushedChild) continue;

                color[st] = 2;
                longest[st] = best;
                if (best >= targetRemaining) return true;

                if (stack.Count > 0)
                {
                    var parent = stack.Pop();
                    int cand = 1 + best;
                    int parentBest = cand > parent.Best ? cand : parent.Best;
                    if (parentBest >= targetRemaining) return true;
                    stack.Push((parent.State, parent.Neighbors, parent.NextIdx, parentBest));
                }
            }

            return longest.TryGetValue(start, out int startBest) && startBest >= targetRemaining;
        }

        /// <summary>
        /// Exact-step non-backtracking terminal search matching shipped <c>RoadLineManager.FindCurPath</c>:
        /// advances strictly from <paramref name="enabledFirstEdges"/>, forbids immediate reversals after step 0,
        /// and emits terminals ONLY when remaining steps reach zero (dead ends before step 0 emit no terminal, D2-M1).
        /// Uses buffer swapping and frontier cycle jumping so huge <paramref name="canStep"/> stays bounded (D5-M7).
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
            var next = new HashSet<(int CurLandId, int PrevLandId)>();
            foreach (int firstNext in validFirstEdges)
            {
                current.Add((firstNext, standLandId));
            }

            Dictionary<string, int> seenFrontiers = null;
            List<List<(int CurLandId, int PrevLandId)>> history = null;
            bool detectCycles = canStep > 64;
            if (detectCycles)
            {
                seenFrontiers = new Dictionary<string, int>(64);
                history = new List<List<(int, int)>>(64);
                RecordFrontier(current, 1, seenFrontiers, history);
            }

            for (int step = 1; step < canStep && current.Count > 0; step++)
            {
                next.Clear();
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
                var tmp = current;
                current = next;
                next = tmp;

                if (detectCycles && current.Count > 0)
                {
                    int nextStep = step + 1;
                    string key = BuildCanonicalFrontierKey(current, out var sorted);
                    if (seenFrontiers.TryGetValue(key, out int prevStep))
                    {
                        int period = nextStep - prevStep;
                        int targetIdx = (prevStep - 1) + ((canStep - prevStep) % period);
                        var finalStates = history[targetIdx];
                        for (int fi = 0; fi < finalStates.Count; fi++)
                            terminals.Add(finalStates[fi].CurLandId);
                        return terminals;
                    }
                    seenFrontiers[key] = nextStep;
                    history.Add(sorted);
                }
            }

            foreach (var st in current)
            {
                terminals.Add(st.CurLandId);
            }
            return terminals;
        }

        private static void RecordFrontier(
            HashSet<(int CurLandId, int PrevLandId)> frontier,
            int step,
            Dictionary<string, int> seenFrontiers,
            List<List<(int CurLandId, int PrevLandId)>> history)
        {
            string key = BuildCanonicalFrontierKey(frontier, out var sorted);
            seenFrontiers[key] = step;
            history.Add(sorted);
        }

        private static string BuildCanonicalFrontierKey(
            HashSet<(int CurLandId, int PrevLandId)> frontier,
            out List<(int CurLandId, int PrevLandId)> sorted)
        {
            sorted = new List<(int, int)>(frontier.Count);
            foreach (var st in frontier) sorted.Add(st);
            sorted.Sort((a, b) =>
            {
                int c = a.CurLandId.CompareTo(b.CurLandId);
                return c != 0 ? c : a.PrevLandId.CompareTo(b.PrevLandId);
            });
            var sb = new StringBuilder(sorted.Count * 8);
            for (int i = 0; i < sorted.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(sorted[i].CurLandId).Append(':').Append(sorted[i].PrevLandId);
            }
            return sb.ToString();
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

            // D3-M6: Extract ALL trailing parenthesized clauses (e.g., distance breakdown "（2格.../3格...）",
            // reduction note "（若P2阵亡降至...）", and stacked-defender qualifier "（需怪物未被同格前序队友反杀）")
            // independently so EVERY clause wraps cleanly within maxVisualUnits without erasing named conditions!
            string core = line;
            var trailingClauses = new List<string>(3);
            while (core.Length > 2 && core[core.Length - 1] == '）')
            {
                int open = core.LastIndexOf('（');
                if (open <= 0) break;
                string body = core.Substring(open + 1, core.Length - open - 2);
                trailingClauses.Add(body);
                core = core.Substring(0, open);
            }
            trailingClauses.Reverse();

            var outLines = new List<string>(4);
            AppendWrappedCore(outLines, core, maxVisualUnits);

            for (int ci = 0; ci < trailingClauses.Count; ci++)
            {
                string body = trailingClauses[ci];
                if (body.IndexOf('/') >= 0)
                {
                    string wrapped = WrapSlashTokens(body, maxVisualUnits, indent: "  ");
                    var split = wrapped.Split('\n');
                    for (int si = 0; si < split.Length; si++) outLines.Add(EnsureMaxWidth(split[si], maxVisualUnits));
                }
                else
                {
                    string wrapped = WrapGeneralLine("  （" + body + "）", maxVisualUnits);
                    var split = wrapped.Split('\n');
                    for (int si = 0; si < split.Length; si++) outLines.Add(EnsureMaxWidth(split[si], maxVisualUnits));
                }
            }

            return string.Join("\n", outLines);
        }

        private static void AppendWrappedCore(List<string> outLines, string core, int maxVisualUnits)
        {
            if (EstimateVisualUnits(core) <= maxVisualUnits)
            {
                outLines.Add(core);
                return;
            }

            // Preserve named conditional prefix ("*若P2/P3阵亡，可能被 NAME ...") on its own line rather than erasing names!
            int condComma = core.IndexOf("，可能被 ", StringComparison.Ordinal);
            if (core.StartsWith("*若", StringComparison.Ordinal) && condComma > 2)
            {
                string condHeader = core.Substring(0, condComma) + "：";
                string body = "  被 " + core.Substring(condComma + "，可能被 ".Length);
                foreach (string h in WrapGeneralLine(condHeader, maxVisualUnits).Split('\n'))
                    outLines.Add(EnsureMaxWidth(h, maxVisualUnits));
                string fittedBody = FitHeadlinePreservingPercentage(body, maxVisualUnits);
                foreach (string b in fittedBody.Split('\n'))
                    outLines.Add(EnsureMaxWidth(b, maxVisualUnits));
                return;
            }

            string fitted = FitHeadlinePreservingPercentage(core, maxVisualUnits);
            foreach (string ln in fitted.Split('\n'))
                outLines.Add(EnsureMaxWidth(ln, maxVisualUnits));
        }

        private static string EnsureMaxWidth(string line, int maxVisualUnits)
        {
            if (EstimateVisualUnits(line) <= maxVisualUnits) return line;
            return WrapGeneralLine(line, maxVisualUnits);
        }

        private static string FitHeadlinePreservingPercentage(string line, int maxVisualUnits)
        {
            if (EstimateVisualUnits(line) <= maxVisualUnits) return line;

            string[] markers = { ThreatPrefixMarker, "  被 ", "可能被 " };
            for (int mi = 0; mi < markers.Length; mi++)
            {
                string marker = markers[mi];
                int pIdx = line.IndexOf(marker, StringComparison.Ordinal);
                if (pIdx < 0) continue;
                int nameStart = pIdx + marker.Length;
                int midIdx = line.IndexOf(ThreatMiddleMarker, nameStart, StringComparison.Ordinal);
                if (midIdx <= nameStart) continue;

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

                int pctIdx = candidate.LastIndexOf(' ');
                if (pctIdx > 0 && pctIdx < candidate.Length - 1)
                {
                    string headPart = WrapGeneralLine(candidate.Substring(0, pctIdx), maxVisualUnits);
                    string pctPart = "  " + candidate.Substring(pctIdx + 1);
                    return headPart + "\n" + pctPart;
                }
                return WrapGeneralLine(candidate, maxVisualUnits);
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
            int i = 0;
            while (i < line.Length)
            {
                char ch = line[i];
                // D4-L1 / D5-L2: Scan each numeric run ONCE in O(N) total time; keep percentage tokens
                // (e.g. 100.00%, >99.99%, <0.01%, 0.00%) atomic while emitting non-percent runs directly.
                if (ch == '<' || ch == '>' || (ch >= '0' && ch <= '9'))
                {
                    int runLen = ScanNumericOrPercentRun(line, i, out bool isPercent);
                    if (isPercent)
                    {
                        string tok = line.Substring(i, runLen);
                        int tokUnits = EstimateVisualUnits(tok);
                        if (used > 0 && used + tokUnits > maxVisualUnits)
                        {
                            sb.Append('\n').Append("  ");
                            used = 2;
                        }
                        sb.Append(tok);
                        used += tokUnits;
                        i += runLen;
                        continue;
                    }
                    // Emit scanned non-percent numeric run in one pass without re-scanning interior digits.
                    int end = i + runLen;
                    while (i < end)
                    {
                        char rc = line[i];
                        int ru = rc > 0x7F ? 2 : 1;
                        if (used > 0 && used + ru > maxVisualUnits)
                        {
                            sb.Append('\n').Append("  ");
                            used = 2;
                        }
                        sb.Append(rc);
                        used += ru;
                        i++;
                    }
                    continue;
                }
                int u = ch > 0x7F ? 2 : 1;
                if (used > 0 && used + u > maxVisualUnits)
                {
                    sb.Append('\n').Append("  ");
                    used = 2;
                }
                sb.Append(ch);
                used += u;
                i++;
            }
            return sb.ToString();
        }

        private static int ScanNumericOrPercentRun(string s, int start, out bool isPercent)
        {
            isPercent = false;
            int p = start;
            if (s[p] == '<' || s[p] == '>') p++;
            int digitStart = p;
            while (p < s.Length && s[p] >= '0' && s[p] <= '9') p++;
            if (p == digitStart) return 1;
            if (p < s.Length && s[p] == '.')
            {
                int dotPos = p;
                p++;
                int fracStart = p;
                while (p < s.Length && s[p] >= '0' && s[p] <= '9') p++;
                if (p == fracStart)
                {
                    // Trailing dot without fraction digits: emit up to dot only so any following token starts cleanly.
                    return dotPos - start;
                }
            }
            if (p < s.Length && s[p] == '%')
            {
                p++;
                isPercent = true;
                return p - start;
            }
            return p - start;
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

    /// <summary>
    /// Tracks positive choice-generation identity (<c>_actionSn</c> vs <c>RoadLineManager._SearchPossiblePaths</c>
    /// object identity and <c>DestroyRoad</c> teardown state) so a partially constructed arrow pool or missed
    /// closed frame can never validate a stale prior choice's search results (D3-M1 / D4-M5).
    /// </summary>
    public sealed class LandingChoiceGenerationGuard
    {
        private object _closedFirstRef;
        private object _closedLastRef;
        private long _lastConfirmedActionSn;
        private object _lastConfirmedFirstRef;
        private object _lastConfirmedLastRef;

        public void Reset()
        {
            _closedFirstRef = null;
            _closedLastRef = null;
            _lastConfirmedActionSn = 0;
            _lastConfirmedFirstRef = null;
            _lastConfirmedLastRef = null;
        }

        public void RecordClosed(object firstSearchRef, object lastSearchRef)
        {
            if (firstSearchRef != null)
            {
                _closedFirstRef = firstSearchRef;
                _closedLastRef = lastSearchRef;
            }
        }

        public bool IsSearchFreshForChoice(
            long actionSn,
            bool hasConsistentActionSn,
            object firstSearchRef,
            object lastSearchRef,
            bool isDestroyedPriorGeneration,
            bool hasLiveRoadVisuals = true)
        {
            // D5-H4: Require a verified positive choice serial (_actionSn) on every active arrow.
            if (!hasConsistentActionSn || actionSn <= 0)
                return false;

            if (firstSearchRef == null || isDestroyedPriorGeneration)
                return false;

            if (_closedFirstRef != null &&
                ReferenceEquals(firstSearchRef, _closedFirstRef) &&
                ReferenceEquals(lastSearchRef, _closedLastRef))
            {
                return false;
            }

            // D4-M5: Even when the closed frame was missed, a new _actionSn paired with the previous
            // choice's _SearchPossiblePaths references proves GeneratePath() has not yet run for this choice.
            if (_lastConfirmedActionSn > 0 &&
                actionSn != _lastConfirmedActionSn &&
                ReferenceEquals(firstSearchRef, _lastConfirmedFirstRef) &&
                ReferenceEquals(lastSearchRef, _lastConfirmedLastRef))
            {
                return false;
            }

            // D5-H4 / D6-H4: Always require positive completion evidence (live roadLines & stopEffects populated
            // after DestroyRoad()) so a cleared or torn-down RoadLineManager generation can NEVER validate a choice,
            // even after an unrelated prior generation closed!
            if (!hasLiveRoadVisuals)
            {
                return false;
            }

            return true;
        }

        public void CommitVerifiedChoice(
            long actionSn,
            bool hasConsistentActionSn,
            object firstSearchRef,
            object lastSearchRef)
        {
            _closedFirstRef = null;
            _closedLastRef = null;
            if (hasConsistentActionSn && actionSn > 0 && firstSearchRef != null)
            {
                _lastConfirmedActionSn = actionSn;
                _lastConfirmedFirstRef = firstSearchRef;
                _lastConfirmedLastRef = lastSearchRef;
            }
        }
    }
}
