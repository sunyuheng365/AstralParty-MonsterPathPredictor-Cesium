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

        private static int GetCandidateKindPrecedence(LandingCandidateKind kind)
        {
            switch (kind)
            {
                case LandingCandidateKind.CurrentStopPrompt: return 7;
                case LandingCandidateKind.ForcedReinforcedRoadblock: return 6;
                case LandingCandidateKind.ForcedRoadblock: return 5;
                case LandingCandidateKind.ForcedImmortalBrew: return 4;
                case LandingCandidateKind.ForcedGourdDrink: return 3;
                case LandingCandidateKind.OptionalFillingStation: return 2;
                case LandingCandidateKind.OptionalOwnBorn: return 1;
                default: return 0;
            }
        }

        private static void MergeCandidateKind(Dictionary<int, LandingCandidateKind> map, int landId, LandingCandidateKind kind)
        {
            if (!map.TryGetValue(landId, out var prev) || GetCandidateKindPrecedence(kind) > GetCandidateKindPrecedence(prev))
            {
                map[landId] = kind;
            }
        }

        /// <summary>
        /// Validates the live search generation first (preserving full-step &amp; first-edge invariants, plus
        /// dead-end partial-path validation when no branch can complete <paramref name="canStep"/>), then runs a
        /// bounded stop-aware non-backtracking traversal for hero movement (handling forced roadblocks, optional
        /// 保障点, own 起始点, floating pass-through, and alternate unobstructed bypasses, Codex #6).
        /// </summary>
        public static List<LandingCandidateSpec> ResolveCandidatesWithSpecialStops(
            BoardGraph board,
            int standLandId,
            int canStep,
            IReadOnlyCollection<int> enabledFirstEdges,
            IReadOnlyList<IReadOnlyList<int>> searchLeafPaths,
            IReadOnlyList<IReadOnlyList<int>> partialSearchPaths,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            int actorBornLandId,
            bool actorIgnoresRoadblocks,
            out bool mismatchedSearchGeneration)
        {
            mismatchedSearchGeneration = false;
            var specs = new List<LandingCandidateSpec>();
            if (board == null || !board.Contains(standLandId) || canStep <= 0)
                return specs;

            var validFirstEdges = FilterValidFirstEdges(board, standLandId, enabledFirstEdges);
            if (validFirstEdges.Count == 0)
                return specs;

            bool anyFullWalkPossible = false;
            foreach (int fe in validFirstEdges)
            {
                if (HasAnyNonBacktrackingWalk(board, standLandId, fe, canStep))
                {
                    anyFullWalkPossible = true;
                    break;
                }
            }

            var merged = new Dictionary<int, LandingCandidateKind>(16);
            if (anyFullWalkPossible)
            {
                ResolveFromSearchPaths(board, standLandId, canStep, validFirstEdges, searchLeafPaths, out mismatchedSearchGeneration);
                if (mismatchedSearchGeneration) return specs;
                // R1-M12 + R2-H3: Derive stops and terminals strictly from edge-validated searchLeafPaths,
                // AND also merge evidenced stops from valid partialSearchPaths (e.g., a dead-end roadblock branch
                // coexisting with a full-walk branch in another direction!).
                CollectStopsFromValidatedPaths(
                    board, searchLeafPaths, standLandId, canStep, validFirstEdges, tileStops, actorBornLandId, actorIgnoresRoadblocks,
                    requireExactStep: true, merged);
                if (partialSearchPaths != null && partialSearchPaths.Count > 0)
                {
                    CollectStopsFromValidatedPaths(
                        board, partialSearchPaths, standLandId, canStep, validFirstEdges, tileStops, actorBornLandId, actorIgnoresRoadblocks,
                        requireExactStep: false, merged);
                }
            }
            else
            {
                // All branches hit dead ends before canStep (e.g. a roadblock before a dead end): validate EVERY partial path
                // and derive candidates strictly from those validated partial path prefixes (R1-M12 + R2-H3)!
                if (!ValidatePartialSearchPaths(board, standLandId, canStep, validFirstEdges, partialSearchPaths))
                {
                    mismatchedSearchGeneration = true;
                    return specs;
                }
                CollectStopsFromValidatedPaths(
                    board, partialSearchPaths, standLandId, canStep, validFirstEdges, tileStops, actorBornLandId, actorIgnoresRoadblocks,
                    requireExactStep: false, merged);
            }

            foreach (var kv in merged)
            {
                specs.Add(new LandingCandidateSpec(kv.Key, kv.Value));
            }
            specs.Sort((a, b) => a.LandId.CompareTo(b.LandId));
            return specs;
        }

        internal static bool IsOptionalStop(IReadOnlyDictionary<int, TileStopFlags> stops, int node, int born)
        {
            return node >= 0 && stops != null && stops.TryGetValue(node, out var flags) &&
                ((flags & TileStopFlags.OptionalFillingStation) != 0 ||
                 (node == born && (flags & TileStopFlags.BornTile) != 0));
        }

        /// <summary>
        /// Resolves candidates for an active <c>StopOrContinue</c> (<c>5077</c>) prompt: always includes the
        /// standing tile as <see cref="LandingCandidateKind.CurrentStopPrompt"/>, plus all reachable downstream
        /// stops/terminals when valid forward edges and remaining steps exist (Codex #1).
        /// </summary>
        public static List<LandingCandidateSpec> ResolveStopPromptCandidates(
            BoardGraph board,
            int standLandId,
            int canStep,
            IReadOnlyCollection<int> forwardFirstEdges,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            int actorBornLandId,
            bool actorIgnoresRoadblocks)
        {
            var specs = new List<LandingCandidateSpec>();
            if (board == null || !board.Contains(standLandId))
                return specs;

            var merged = new Dictionary<int, LandingCandidateKind>(16);
            MergeCandidateKind(merged, standLandId, LandingCandidateKind.CurrentStopPrompt);

            if (canStep > 0 && forwardFirstEdges != null)
            {
                var validFirstEdges = FilterValidFirstEdges(board, standLandId, forwardFirstEdges);
                if (validFirstEdges.Count > 0)
                {
                    CollectStopAwareCandidates(board, standLandId, canStep, validFirstEdges, tileStops, actorBornLandId, actorIgnoresRoadblocks, merged);
                }
            }

            foreach (var kv in merged)
            {
                specs.Add(new LandingCandidateSpec(kv.Key, kv.Value));
            }
            specs.Sort((a, b) => a.LandId.CompareTo(b.LandId));
            return specs;
        }

        /// <summary>
        /// Resolves candidates for an active teammate <c>Move</c> (<c>5027</c>) prompt directly from the board graph
        /// when <c>RoadLineManager</c> is not actively running for a non-local teammate (Codex #9).
        /// Shares the exact same stop-aware traversal and forced-stop precedence as local movement.
        /// </summary>
        public static List<LandingCandidateSpec> ResolveTeammateMoveCandidates(
            BoardGraph board,
            int standLandId,
            int canStep,
            IReadOnlyCollection<int> allowedFirstEdges,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            int actorBornLandId,
            bool actorIgnoresRoadblocks)
        {
            var specs = new List<LandingCandidateSpec>();
            if (board == null || !board.Contains(standLandId) || canStep <= 0 || allowedFirstEdges == null)
                return specs;

            var validFirstEdges = FilterValidFirstEdges(board, standLandId, allowedFirstEdges);
            if (validFirstEdges.Count == 0)
                return specs;

            var merged = new Dictionary<int, LandingCandidateKind>(16);
            CollectStopAwareCandidates(board, standLandId, canStep, validFirstEdges, tileStops, actorBornLandId, actorIgnoresRoadblocks, merged);
            foreach (var kv in merged)
            {
                specs.Add(new LandingCandidateSpec(kv.Key, kv.Value));
            }
            specs.Sort((a, b) => a.LandId.CompareTo(b.LandId));
            return specs;
        }

        private static bool ValidatePartialSearchPaths(
            BoardGraph board,
            int standLandId,
            int canStep,
            HashSet<int> validFirstEdges,
            IReadOnlyList<IReadOnlyList<int>> partialPaths)
        {
            if (partialPaths == null || partialPaths.Count == 0) return false;
            bool sawValid = false;
            for (int i = 0; i < partialPaths.Count; i++)
            {
                var p = partialPaths[i];
                if (p == null || p.Count < 2) return false;
                if (p[0] != standLandId || p.Count - 1 > canStep) return false;
                if (!IsValidNonBacktrackWalk(board, p)) return false;
                if (!validFirstEdges.Contains(p[1])) return false;
                sawValid = true;
            }
            return sawValid;
        }

        private static void CollectStopsFromValidatedPaths(
            BoardGraph board,
            IReadOnlyList<IReadOnlyList<int>> candidatePaths,
            int standLandId,
            int canStep,
            HashSet<int> validFirstEdges,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            int actorBornLandId,
            bool actorIgnoresRoadblocks,
            bool requireExactStep,
            Dictionary<int, LandingCandidateKind> merged)
        {
            if (candidatePaths == null) return;
            for (int pi = 0; pi < candidatePaths.Count; pi++)
            {
                var path = candidatePaths[pi];
                if (path == null || path.Count < 2 || path[0] != standLandId || !validFirstEdges.Contains(path[1]))
                    continue;
                int pathSteps = path.Count - 1;
                if (requireExactStep ? (pathSteps != canStep) : (pathSteps > canStep))
                    continue;
                // R2-H3: Strictly verify every edge of the path on the board before emitting any stop/terminal!
                if (!IsValidNonBacktrackWalk(board, path))
                    continue;
                int lastIdx = pathSteps;
                bool truncatedByRoadblock = false;
                for (int si = 1; si <= lastIdx; si++)
                {
                    int cur = path[si];
                    TileStopFlags flags = TileStopFlags.None;
                    if (tileStops != null) tileStops.TryGetValue(cur, out flags);
                    var forcedKind = !actorIgnoresRoadblocks
                        ? LandingCandidateSpec.SelectHighestForcedStopKind(flags)
                        : LandingCandidateKind.Terminal;
                    if (forcedKind != LandingCandidateKind.Terminal)
                    {
                        MergeCandidateKind(merged, cur, forcedKind);
                        truncatedByRoadblock = true;
                        break;
                    }
                    if (si < canStep)
                    {
                        if ((flags & TileStopFlags.OptionalFillingStation) != 0)
                        {
                            MergeCandidateKind(merged, cur, LandingCandidateKind.OptionalFillingStation);
                        }
                        else if (actorBornLandId >= 0 && cur == actorBornLandId && (flags & TileStopFlags.BornTile) != 0)
                        {
                            MergeCandidateKind(merged, cur, LandingCandidateKind.OptionalOwnBorn);
                        }
                    }
                }
                if (!truncatedByRoadblock && lastIdx == canStep)
                {
                    MergeCandidateKind(merged, path[lastIdx], LandingCandidateKind.Terminal);
                }
            }
        }

        private static void CollectStopAwareCandidates(
            BoardGraph board,
            int standLandId,
            int canStep,
            HashSet<int> validFirstEdges,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            int actorBornLandId,
            bool actorIgnoresRoadblocks,
            Dictionary<int, LandingCandidateKind> merged)
        {
            if (canStep <= 0) return;

            // R5-M9 + R4-M12: O(1)-space Brent cycle fast-path whenever each initial choice leads into a deterministic
            // corridor/cycle (0 heap arrays, handles 8,192-tile rings and multi-cycle branches in < 1 KiB!).
            bool preserveStandingPrompt = merged.TryGetValue(standLandId, out var standingKind)
                && standingKind == LandingCandidateKind.CurrentStopPrompt;
            if (TryCollectDeterministicBranchesInConstantSpace(
                board, standLandId, canStep, validFirstEdges, tileStops, actorBornLandId, actorIgnoresRoadblocks, merged))
            {
                return;
            }
            merged.Clear();
            // R6-H3: Preserve the active standing stop-prompt option ("Stay") when falling back to the branching solver.
            if (preserveStandingPrompt)
            {
                merged[standLandId] = LandingCandidateKind.CurrentStopPrompt;
            }

            // General branching fallback with flat CSR transitions (zero per-node List/int[] allocations)
            // + bounded matrix squaring (n <= 256) / 2-vector bitset stepping (n > 256).
            var edgeIndexByPair = new Dictionary<long, int>(Math.Min(canStep, 128));
            var edgeCur = new List<int>(32);
            var edgeForcedKind = new List<LandingCandidateKind>(32);
            var edgeFirstSucc = new List<int>(32);
            var edgeExtraStart = new List<int>(32);
            var edgeExtraCount = new List<int>(32);
            List<int> edgeExtraDest = null;
            var initialIndices = new List<int>(validFirstEdges.Count);
            var bfsQueue = new Queue<(int EdgeIdx, int Dist)>();

            int GetOrRegisterEdge(int prev, int cur, out bool added)
            {
                long key = ((long)(uint)prev << 32) | (uint)cur;
                if (edgeIndexByPair.TryGetValue(key, out int idx))
                {
                    added = false;
                    return idx;
                }
                idx = edgeCur.Count;
                edgeIndexByPair[key] = idx;
                edgeCur.Add(cur);
                TileStopFlags fl = TileStopFlags.None;
                if (tileStops != null) tileStops.TryGetValue(cur, out fl);
                var fk = !actorIgnoresRoadblocks
                    ? LandingCandidateSpec.SelectHighestForcedStopKind(fl)
                    : LandingCandidateKind.Terminal;
                edgeForcedKind.Add(fk);
                edgeFirstSucc.Add(-1);
                edgeExtraStart.Add(-1);
                edgeExtraCount.Add(0);
                added = true;
                return idx;
            }

            foreach (int fe in validFirstEdges)
            {
                if (!board.IsValidNeighbor(standLandId, fe)) continue;
                int idx = GetOrRegisterEdge(standLandId, fe, out bool added);
                if (added)
                {
                    initialIndices.Add(idx);
                    bfsQueue.Enqueue((idx, 1));
                }
            }
            if (initialIndices.Count == 0) return;

            if (canStep == 1)
            {
                for (int i = 0; i < initialIndices.Count; i++)
                {
                    int idx = initialIndices[i];
                    MergeCandidateKind(merged, edgeCur[idx], edgeForcedKind[idx]);
                }
                return;
            }

            var edgePrev = new List<int>(32);
            for (int i = 0; i < initialIndices.Count; i++) edgePrev.Add(standLandId);

            // 1. BFS up to depth (canStep - 1) discovers ALL reachable directed edges, records ALL intermediate
            //    forced stops (roadblocks/brews) and optional stops, and builds the exact transition list edgeOut[idx]!
            while (bfsQueue.Count > 0)
            {
                var (idx, dist) = bfsQueue.Dequeue();
                int cur = edgeCur[idx];
                int prev = edgePrev[idx];

                if (dist < canStep)
                {
                    if (edgeForcedKind[idx] != LandingCandidateKind.Terminal)
                    {
                        MergeCandidateKind(merged, cur, edgeForcedKind[idx]);
                        continue; // Forced stop truncates this branch
                    }

                    TileStopFlags fl = TileStopFlags.None;
                    if (tileStops != null) tileStops.TryGetValue(cur, out fl);
                    if ((fl & TileStopFlags.OptionalFillingStation) != 0)
                    {
                        MergeCandidateKind(merged, cur, LandingCandidateKind.OptionalFillingStation);
                    }
                    else if ((fl & TileStopFlags.BornTile) != 0 && actorBornLandId >= 0 && cur == actorBornLandId)
                    {
                        MergeCandidateKind(merged, cur, LandingCandidateKind.OptionalOwnBorn);
                    }

                    var nbs = board.GetValidNeighbors(cur);
                    int firstDst = -1;
                    int extraStart = -1;
                    int extraCnt = 0;
                    for (int ni = 0; ni < nbs.Count; ni++)
                    {
                        int nxt = nbs[ni];
                        if (nxt == prev) continue;
                        int nxtIdx = GetOrRegisterEdge(cur, nxt, out bool added);
                        if (added)
                        {
                            edgePrev.Add(cur);
                            if (dist + 1 < canStep) bfsQueue.Enqueue((nxtIdx, dist + 1));
                        }
                        if (firstDst < 0)
                        {
                            firstDst = nxtIdx;
                        }
                        else
                        {
                            if (edgeExtraDest == null) edgeExtraDest = new List<int>(16);
                            if (extraStart < 0) extraStart = edgeExtraDest.Count;
                            edgeExtraDest.Add(nxtIdx);
                            extraCnt++;
                        }
                    }
                    edgeFirstSucc[idx] = firstDst;
                    edgeExtraStart[idx] = extraStart;
                    edgeExtraCount[idx] = extraCnt;
                }
            }

            int n = edgeCur.Count;
            int remainingSteps = canStep - 1;
            int words = (n + 63) >> 6;
            var vec = new ulong[words];
            for (int i = 0; i < initialIndices.Count; i++)
            {
                int idx = initialIndices[i];
                vec[idx >> 6] |= 1UL << (idx & 63);
            }

            // R6-M4: Binary matrix squaring up to n <= 1024 (at most 256 KiB total for mat + matSq, O(log steps) time),
            // and Brent repeated-reachable-set cycle skipping when n > 1024 so huge step counts never stall HUD threads!
            if (remainingSteps <= 32 || n > 1024)
            {
                var nextVec = new ulong[words];
                ulong[] tortVec = remainingSteps > 32 ? new ulong[words] : null;
                int tortStep = -1;
                int power = 1;
                int stepsSincePower = 0;
                for (int s = 0; s < remainingSteps; s++)
                {
                    Array.Clear(nextVec, 0, words);
                    bool anyAlive = false;
                    for (int w = 0; w < words; w++)
                    {
                        ulong bits = vec[w];
                        while (bits != 0UL)
                        {
                            int bit = TrailingZeroCount64(bits);
                            bits &= bits - 1UL;
                            int src = (w << 6) + bit;
                            int d0 = edgeFirstSucc[src];
                            if (d0 < 0) continue;
                            nextVec[d0 >> 6] |= 1UL << (d0 & 63);
                            anyAlive = true;
                            int ec = edgeExtraCount[src];
                            if (ec > 0)
                            {
                                int es = edgeExtraStart[src];
                                for (int oi = 0; oi < ec; oi++)
                                {
                                    int dst = edgeExtraDest[es + oi];
                                    nextVec[dst >> 6] |= 1UL << (dst & 63);
                                }
                            }
                        }
                    }
                    var tmp = vec; vec = nextVec; nextVec = tmp;
                    if (!anyAlive) break;
                    if (tortVec != null)
                    {
                        if (tortStep >= 0 && BitsetEquals(vec, tortVec, words))
                        {
                            int cycleLen = (s + 1) - tortStep;
                            if (cycleLen > 0)
                            {
                                int rem = remainingSteps - 1 - s;
                                s += (rem / cycleLen) * cycleLen;
                                tortVec = null;
                                continue;
                            }
                        }
                        if (stepsSincePower == power)
                        {
                            Array.Copy(vec, tortVec, words);
                            tortStep = s + 1;
                            if (power < (1 << 29)) power <<= 1;
                            stepsSincePower = 0;
                        }
                        stepsSincePower++;
                    }
                }
            }
            else
            {
                // Build N x N boolean transition matrix M (rows = src edge, bits = dst edges) and compute vec * M^remainingSteps.
                var mat = new ulong[n * words];
                for (int src = 0; src < n; src++)
                {
                    int d0 = edgeFirstSucc[src];
                    if (d0 < 0) continue;
                    int rowOff = src * words;
                    mat[rowOff + (d0 >> 6)] |= 1UL << (d0 & 63);
                    int ec = edgeExtraCount[src];
                    if (ec > 0)
                    {
                        int es = edgeExtraStart[src];
                        for (int oi = 0; oi < ec; oi++)
                        {
                            int dst = edgeExtraDest[es + oi];
                            mat[rowOff + (dst >> 6)] |= 1UL << (dst & 63);
                        }
                    }
                }

                var nextVec = new ulong[words];
                var matSq = new ulong[n * words];
                int exp = remainingSteps;
                while (exp > 0)
                {
                    if ((exp & 1) != 0)
                    {
                        // vec = vec * mat
                        Array.Clear(nextVec, 0, words);
                        for (int w = 0; w < words; w++)
                        {
                            ulong bits = vec[w];
                            while (bits != 0UL)
                            {
                                int bit = TrailingZeroCount64(bits);
                                bits &= bits - 1UL;
                                int src = (w << 6) + bit;
                                int rowOff = src * words;
                                for (int dw = 0; dw < words; dw++)
                                    nextVec[dw] |= mat[rowOff + dw];
                            }
                        }
                        var tv = vec; vec = nextVec; nextVec = tv;
                    }
                    exp >>= 1;
                    if (exp == 0) break;

                    // matSq = mat * mat
                    Array.Clear(matSq, 0, matSq.Length);
                    for (int src = 0; src < n; src++)
                    {
                        int srcOff = src * words;
                        for (int w = 0; w < words; w++)
                        {
                            ulong bits = mat[srcOff + w];
                            while (bits != 0UL)
                            {
                                int bit = TrailingZeroCount64(bits);
                                bits &= bits - 1UL;
                                int mid = (w << 6) + bit;
                                int midOff = mid * words;
                                for (int dw = 0; dw < words; dw++)
                                    matSq[srcOff + dw] |= mat[midOff + dw];
                            }
                        }
                    }
                    var tm = mat; mat = matSq; matSq = tm;
                }
            }

            for (int w = 0; w < words; w++)
            {
                ulong bits = vec[w];
                while (bits != 0UL)
                {
                    int bit = TrailingZeroCount64(bits);
                    bits &= bits - 1UL;
                    int idx = (w << 6) + bit;
                    if (idx < n)
                    {
                        MergeCandidateKind(merged, edgeCur[idx], edgeForcedKind[idx]);
                    }
                }
            }
        }

        private static bool TryCollectDeterministicBranchesInConstantSpace(
            BoardGraph board,
            int standLandId,
            int canStep,
            HashSet<int> validFirstEdges,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            int actorBornLandId,
            bool actorIgnoresRoadblocks,
            Dictionary<int, LandingCandidateKind> merged)
        {
            foreach (int fe in validFirstEdges)
            {
                if (!board.IsValidNeighbor(standLandId, fe)) continue;
                int prev = standLandId;
                int cur = fe;
                int dist = 1;
                int tortPrev = int.MinValue;
                int tortCur = int.MinValue;
                int tortDist = 0;
                int power = 1;
                int stepsSincePower = 0;

                while (true)
                {
                    TileStopFlags fl = TileStopFlags.None;
                    if (tileStops != null) tileStops.TryGetValue(cur, out fl);
                    var forcedKind = !actorIgnoresRoadblocks
                        ? LandingCandidateSpec.SelectHighestForcedStopKind(fl)
                        : LandingCandidateKind.Terminal;

                    if (dist >= canStep)
                    {
                        MergeCandidateKind(merged, cur, forcedKind);
                        break;
                    }
                    if (forcedKind != LandingCandidateKind.Terminal)
                    {
                        MergeCandidateKind(merged, cur, forcedKind);
                        break;
                    }
                    if ((fl & TileStopFlags.OptionalFillingStation) != 0)
                    {
                        MergeCandidateKind(merged, cur, LandingCandidateKind.OptionalFillingStation);
                    }
                    else if ((fl & TileStopFlags.BornTile) != 0 && actorBornLandId >= 0 && cur == actorBornLandId)
                    {
                        MergeCandidateKind(merged, cur, LandingCandidateKind.OptionalOwnBorn);
                    }

                    var nbs = board.GetValidNeighbors(cur);
                    int next = -1;
                    bool hasNext = false;
                    for (int ni = 0; ni < nbs.Count; ni++)
                    {
                        int cand = nbs[ni];
                        if (cand == prev) continue;
                        if (hasNext) return false; // Branching fork encountered -> fall back to general solver!
                        next = cand;
                        hasNext = true;
                    }
                    if (!hasNext) break; // Dead end before reaching canStep

                    if (cur == tortPrev && next == tortCur)
                    {
                        int cycleLen = dist - tortDist;
                        if (cycleLen > 0)
                        {
                            int rem = (canStep - dist) % cycleLen;
                            prev = cur;
                            cur = next;
                            for (int r = 1; r < rem; r++)
                            {
                                var cNbs = board.GetValidNeighbors(cur);
                                int cNext = -1;
                                for (int ni = 0; ni < cNbs.Count; ni++)
                                {
                                    if (cNbs[ni] != prev) { cNext = cNbs[ni]; break; }
                                }
                                prev = cur;
                                cur = cNext;
                            }
                            if (rem == 0)
                            {
                                // Terminal at step == dist + k*cycleLen == tortPrev!
                                cur = prev;
                            }
                            TileStopFlags termFl = TileStopFlags.None;
                            if (tileStops != null) tileStops.TryGetValue(cur, out termFl);
                            var termKind = !actorIgnoresRoadblocks
                                ? LandingCandidateSpec.SelectHighestForcedStopKind(termFl)
                                : LandingCandidateKind.Terminal;
                            MergeCandidateKind(merged, cur, termKind);
                            break;
                        }
                    }

                    if (stepsSincePower == power)
                    {
                        tortPrev = cur;
                        tortCur = next;
                        tortDist = dist;
                        if (power < (1 << 29)) power <<= 1;
                        stepsSincePower = 0;
                    }
                    stepsSincePower++;
                    prev = cur;
                    cur = next;
                    dist++;
                }
            }
            return true;
        }

        private static bool BitsetEquals(ulong[] a, ulong[] b, int words)
        {
            for (int w = 0; w < words; w++)
            {
                if (a[w] != b[w]) return false;
            }
            return true;
        }

        private static int TrailingZeroCount64(ulong v)
        {
            // Pure netstandard2.0 / IL2CPP-safe De Bruijn CTZ (zero BitOperations dependency!).
            int c = 0;
            if ((v & 0xFFFFFFFFUL) == 0UL) { v >>= 32; c += 32; }
            if ((v & 0xFFFFUL) == 0UL) { v >>= 16; c += 16; }
            if ((v & 0xFFUL) == 0UL) { v >>= 8; c += 8; }
            if ((v & 0xFUL) == 0UL) { v >>= 4; c += 4; }
            if ((v & 0x3UL) == 0UL) { v >>= 2; c += 2; }
            if ((v & 0x1UL) == 0UL) { c += 1; }
            return c;
        }

        private static int CompareEdgePairs((int Prev, int Cur) a, (int Prev, int Cur) b)
        {
            int c = a.Prev.CompareTo(b.Prev);
            return c != 0 ? c : a.Cur.CompareTo(b.Cur);
        }

        private static string BuildFrontierKey(List<(int Prev, int Cur)> frontier)
        {
            var sb = new StringBuilder(frontier.Count * 8);
            for (int i = 0; i < frontier.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(frontier[i].Prev).Append('>').Append(frontier[i].Cur);
            }
            return sb.ToString();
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

            // A08: Keep combined summary ("受击率：30.00%，次数期望：0.33" / "0.70~1.00") split cleanly at the
            // semantic comma boundary instead of character-wrapping inside a decimal number.
            int expectIdx = line.IndexOf("，次数期望：", StringComparison.Ordinal);
            if (expectIdx > 0)
            {
                string left = line.Substring(0, expectIdx + 1);
                string right = "  " + line.Substring(expectIdx + 1);
                return WrapGeneralLine(left, maxVisualUnits) + "\n" + WrapGeneralLine(right, maxVisualUnits);
            }

            // A08: Current v1.4 chase format ("NAME 追 DIST 格：PROB%" / "[1] NAME 追 4/6 格：<0.01%"):
            // wrap at the semantic boundary before "追 " so "追 DIST 格：PROB%" stays together on the continuation line.
            int v14ChaseIdx = line.IndexOf(" 追 ", StringComparison.Ordinal);
            if (v14ChaseIdx > 0)
            {
                int gridColonIdx = line.IndexOf(" 格：", v14ChaseIdx + 3, StringComparison.Ordinal);
                if (gridColonIdx > v14ChaseIdx + 3)
                {
                    string namePart = line.Substring(0, v14ChaseIdx);
                    string tailPart = line.Substring(v14ChaseIdx + 1); // "追 4 格：6.67%"
                    string indentedTail = "  " + tailPart;
                    string wrappedHead = WrapGeneralLine(namePart, maxVisualUnits);
                    if (EstimateVisualUnits(indentedTail) <= maxVisualUnits)
                    {
                        return wrappedHead + "\n" + indentedTail;
                    }
                    int tailColon = tailPart.IndexOf('：');
                    if (tailColon > 0 && tailColon + 1 < tailPart.Length)
                    {
                        string distHead = "  " + tailPart.Substring(0, tailColon + 1);
                        string pctTail = "  " + tailPart.Substring(tailColon + 1);
                        return wrappedHead + "\n" + WrapGeneralLine(distHead, maxVisualUnits) + "\n" + WrapGeneralLine(pctTail, maxVisualUnits);
                    }
                    return wrappedHead + "\n" + WrapGeneralLine(indentedTail, maxVisualUnits);
                }
            }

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

        private static bool IsAllSpaces(StringBuilder sb)
        {
            for (int k = 0; k < sb.Length; k++)
            {
                if (sb[k] != ' ') return false;
            }
            return true;
        }

        private static bool IsLeadingEntryTagSpace(string line, int spaceIndex)
        {
            // Never split immediately after a leading "[n]" entry tag (e.g. "[1] ABCDEFGHIJK") into a bare "[1]" line (A09).
            if (spaceIndex < 3 || spaceIndex > 5 || line[0] != '[' || line[spaceIndex - 1] != ']') return false;
            for (int k = 1; k < spaceIndex - 1; k++)
            {
                if (line[k] < '0' || line[k] > '9') return false;
            }
            return true;
        }

        private static void EmitAtomicToken(
            StringBuilder sb, string line, int start, int tokLen, int tokUnits, int maxVisualUnits, ref int used)
        {
            if (used + tokUnits > maxVisualUnits)
            {
                int indent = Math.Min(2, maxVisualUnits - tokUnits);
                if (sb.Length == used && IsAllSpaces(sb))
                {
                    sb.Length = indent;
                    used = indent;
                }
                else
                {
                    sb.Append('\n');
                    for (int sp = 0; sp < indent; sp++) sb.Append(' ');
                    used = indent;
                }
            }
            sb.Append(line, start, tokLen);
            used += tokUnits;
        }

        private static bool TryEmitSplitRangeToken(
            StringBuilder sb, string line, int start, int tokLen, int maxVisualUnits, ref int used)
        {
            int tildePos = line.IndexOf('~', start, tokLen);
            if (tildePos <= start || tildePos + 1 >= start + tokLen) return false;
            int part1Len = tildePos - start + 1;
            int part2Start = tildePos + 1;
            int part2Len = start + tokLen - part2Start;
            int p1Units = EstimateVisualUnitsSlice(line, start, part1Len);
            int p2Units = EstimateVisualUnitsSlice(line, part2Start, part2Len);
            if (p1Units > maxVisualUnits || p2Units > maxVisualUnits) return false;
            EmitAtomicToken(sb, line, start, part1Len, p1Units, maxVisualUnits, ref used);
            int indent2 = Math.Min(2, maxVisualUnits - p2Units);
            sb.Append('\n');
            for (int sp = 0; sp < indent2; sp++) sb.Append(' ');
            sb.Append(line, part2Start, part2Len);
            used = indent2 + p2Units;
            return true;
        }

        private static void EmitOversizedIntactToken(
            StringBuilder sb, string line, int start, int tokLen, int tokUnits, ref int used)
        {
            if (used > 0)
            {
                if (sb.Length == used && IsAllSpaces(sb))
                {
                    sb.Length = 0;
                    used = 0;
                }
                else
                {
                    sb.Append('\n');
                    used = 0;
                }
            }
            sb.Append(line, start, tokLen);
            used += tokUnits;
        }

        internal static int FindNextGraphemeBoundary(int[] bounds, int textLen, int index)
        {
            if (bounds == null || bounds.Length == 0) return Math.Min(textLen, index + 1);
            int lo = 0;
            int hi = bounds.Length - 1;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (bounds[mid] <= index) lo = mid + 1;
                else hi = mid;
            }
            return bounds[lo] > index ? bounds[lo] : textLen;
        }

        internal static bool IsGraphemeBoundary(int[] bounds, int pos)
        {
            if (bounds == null || bounds.Length == 0) return true;
            int lo = 0;
            int hi = bounds.Length - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                int v = bounds[mid];
                if (v == pos) return true;
                if (v < pos) lo = mid + 1;
                else hi = mid - 1;
            }
            return false;
        }

        internal static int AlignEndToGraphemeBoundary(int[] bounds, int textLen, int endPos)
        {
            if (endPos <= 0 || endPos >= textLen || IsGraphemeBoundary(bounds, endPos))
                return endPos;
            return FindNextGraphemeBoundary(bounds, textLen, endPos - 1);
        }

        private static bool CurrentLineHasNonSpace(StringBuilder sb)
        {
            for (int k = sb.Length - 1; k >= 0; k--)
            {
                char c = sb[k];
                if (c == '\n') return false;
                if (c != ' ') return true;
            }
            return false;
        }

        private static void TrimCurrentLineSpaces(StringBuilder sb, ref int used)
        {
            while (sb.Length > 0 && sb[sb.Length - 1] == ' ')
            {
                sb.Length--;
                if (used > 0) used--;
            }
        }

        private static string WrapGeneralLine(string line, int maxVisualUnits)
        {
            if (EstimateVisualUnits(line) <= maxVisualUnits || maxVisualUnits < 6) return line;
            int[] graphemeBounds = UnicodeGraphemeSegmenter.GetGraphemeBoundaries(line);
            var sb = new StringBuilder(line.Length + 8);
            int used = 0;
            int i = 0;
            while (i < line.Length)
            {
                char ch = line[i];
                // A08: Keep parenthesized ASCII percent "(33.33%)" / "(100.00%)" atomic without ever exceeding maxVisualUnits.
                if (ch == '(' && i + 2 < line.Length &&
                    (line[i + 1] == '<' || line[i + 1] == '>' || (line[i + 1] >= '0' && line[i + 1] <= '9')))
                {
                    int innerLen = ScanAtomicNumericToken(line, i + 1, out bool innerIsAtomic);
                    int closePos = i + 1 + innerLen;
                    if (innerIsAtomic && closePos < line.Length && line[closePos] == ')')
                    {
                        int tokEnd = AlignEndToGraphemeBoundary(graphemeBounds, line.Length, closePos + 1);
                        int tokLen = tokEnd - i;
                        int tokUnits = EstimateVisualUnitsSlice(line, i, tokLen);
                        if (tokUnits <= maxVisualUnits)
                        {
                            EmitAtomicToken(sb, line, i, tokLen, tokUnits, maxVisualUnits, ref used);
                            i = tokEnd;
                            continue;
                        }
                        if (TryEmitSplitRangeToken(sb, line, i, tokLen, maxVisualUnits, ref used))
                        {
                            i = tokEnd;
                            continue;
                        }
                        if (tokLen <= 24 && line.IndexOf('%', i, tokLen) >= 0)
                        {
                            EmitOversizedIntactToken(sb, line, i, tokLen, tokUnits, ref used);
                            i = tokEnd;
                            continue;
                        }
                    }
                }
                // D4-L1 / D5-L2 / A08: Keep numeric, decimal, range, and percent tokens atomic (e.g. 0.33, 0.70~1.00,
                // 4~6点, 2伤, 4/6, 100.00%, >99.99%, <0.01%) using reduced indent when needed to fit narrow widths!
                if (ch == '<' || ch == '>' || (ch >= '0' && ch <= '9'))
                {
                    int runLen = ScanAtomicNumericToken(line, i, out bool isAtomic);
                    if (isAtomic && i + runLen < line.Length && !IsGraphemeBoundary(graphemeBounds, i + runLen))
                    {
                        int alignedEnd = FindNextGraphemeBoundary(graphemeBounds, line.Length, i + runLen - 1);
                        runLen = Math.Max(runLen, alignedEnd - i);
                    }
                    if (isAtomic && runLen <= maxVisualUnits)
                    {
                        int tokUnits = EstimateVisualUnitsSlice(line, i, runLen);
                        if (tokUnits <= maxVisualUnits)
                        {
                            EmitAtomicToken(sb, line, i, runLen, tokUnits, maxVisualUnits, ref used);
                            i += runLen;
                            continue;
                        }
                    }
                    if (isAtomic && TryEmitSplitRangeToken(sb, line, i, runLen, maxVisualUnits, ref used))
                    {
                        i += runLen;
                        continue;
                    }
                    if (isAtomic && runLen <= 24 && line.IndexOf('%', i, runLen) >= 0)
                    {
                        int tokUnits = EstimateVisualUnitsSlice(line, i, runLen);
                        EmitOversizedIntactToken(sb, line, i, runLen, tokUnits, ref used);
                        i += runLen;
                        continue;
                    }
                    // Fallback for oversized non-fittable non-percent numeric run: emit by grapheme cluster.
                    int end = i + runLen;
                    while (i < end)
                    {
                        int gEnd = FindNextGraphemeBoundary(graphemeBounds, line.Length, i);
                        int gLen = Math.Max(1, gEnd - i);
                        int ru = EstimateVisualUnitsSlice(line, i, gLen);
                        if (used > 0 && used + ru > maxVisualUnits && CurrentLineHasNonSpace(sb))
                        {
                            sb.Append('\n').Append("  ");
                            used = 2;
                        }
                        sb.Append(line, i, gLen);
                        used += ru;
                        i = gEnd;
                    }
                    continue;
                }
                // Re-review #4 (#7): Keep "致死!" / "致死?" / "致死" (and closing "）" when it fits) atomic
                // so wrapped lethal warnings never split "致" and "死" across lines or lose hazard styling!
                if (ch == '致' && i + 1 < line.Length && line[i + 1] == '死')
                {
                    int lethalLen = (i + 2 < line.Length && (line[i + 2] == '!' || line[i + 2] == '?')) ? 3 : 2;
                    if (i + lethalLen < line.Length && line[i + lethalLen] == '）')
                    {
                        int withCloseEnd = AlignEndToGraphemeBoundary(graphemeBounds, line.Length, i + lethalLen + 1);
                        int withCloseLen = withCloseEnd - i;
                        int withCloseUnits = EstimateVisualUnitsSlice(line, i, withCloseLen);
                        if (withCloseUnits <= maxVisualUnits)
                        {
                            EmitAtomicToken(sb, line, i, withCloseLen, withCloseUnits, maxVisualUnits, ref used);
                            i = withCloseEnd;
                            continue;
                        }
                    }
                    int lethalEnd = AlignEndToGraphemeBoundary(graphemeBounds, line.Length, i + lethalLen);
                    int alignedLethalLen = lethalEnd - i;
                    int lethalUnits = EstimateVisualUnitsSlice(line, i, alignedLethalLen);
                    if (lethalUnits <= maxVisualUnits)
                    {
                        EmitAtomicToken(sb, line, i, alignedLethalLen, lethalUnits, maxVisualUnits, ref used);
                        i = lethalEnd;
                        continue;
                    }
                }
                // Prefer breaking at a space before a short next segment so hazard labels ("!名称 传送 2伤") stay intact,
                // but never split right after a leading "[n]" entry tag (A09).
                if (ch == ' ' && used > 2 && !IsLeadingEntryTagSpace(line, i) && IsGraphemeBoundary(graphemeBounds, i + 1))
                {
                    int nextStart = i + 1;
                    int nextEnd = nextStart;
                    while (nextEnd < line.Length && line[nextEnd] != ' ') nextEnd++;
                    if (nextEnd > nextStart)
                    {
                        int nextWordUnits = EstimateVisualUnitsSlice(line, nextStart, nextEnd - nextStart);
                        if (used + 1 + nextWordUnits > maxVisualUnits && nextWordUnits <= maxVisualUnits - 2)
                        {
                            sb.Append('\n').Append("  ");
                            used = 2;
                            i = nextStart;
                            continue;
                        }
                    }
                }
                // Never split a UAX #29 extended grapheme cluster (ZWJ emoji, combining marks, surrogate pairs) across wrapped lines (Astra R3 L2).
                int clusterEnd = FindNextGraphemeBoundary(graphemeBounds, line.Length, i);
                int clusterLen = Math.Max(1, clusterEnd - i);
                int u = EstimateVisualUnitsSlice(line, i, clusterLen);
                if (used > 0 && used + u > maxVisualUnits)
                {
                    if (u <= maxVisualUnits - 2)
                    {
                        sb.Append('\n').Append("  ");
                        used = 2;
                    }
                    else if (u <= maxVisualUnits)
                    {
                        EmitAtomicToken(sb, line, i, clusterLen, u, maxVisualUnits, ref used);
                        i = clusterEnd;
                        continue;
                    }
                    else if (CurrentLineHasNonSpace(sb))
                    {
                        sb.Append('\n');
                        used = 0;
                    }
                    else
                    {
                        TrimCurrentLineSpaces(sb, ref used);
                    }
                }
                sb.Append(line, i, clusterLen);
                i = clusterEnd;
                used += u;
            }
            return sb.ToString();
        }

        internal static int EstimateVisualUnitsSlice(string s, int start, int length)
        {
            int units = 0;
            int end = start + length;
            for (int k = start; k < end; k++)
            {
                if (char.IsHighSurrogate(s[k]) && k + 1 < end && char.IsLowSurrogate(s[k + 1]))
                {
                    units += 2;
                    k++;
                }
                else
                {
                    units += s[k] > 0x7F ? 2 : 1;
                }
            }
            return units;
        }

        internal static int ScanAtomicNumericToken(string s, int start, out bool isAtomic)
        {
            isAtomic = false;
            int p = start;
            if (s[p] == '<' || s[p] == '>' || s[p] == '+' || s[p] == '-') p++;
            int digitStart = p;
            while (p < s.Length && s[p] >= '0' && s[p] <= '9') p++;
            if (p == digitStart) return 1;
            isAtomic = true;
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
                // Allow percent range continuation like "0.00%~100.00%" or "<0.01%~>99.99%" as one atomic token!
                if (p + 1 < s.Length && s[p] == '~' &&
                    (s[p + 1] == '<' || s[p + 1] == '>' || (s[p + 1] >= '0' && s[p + 1] <= '9')))
                {
                    int rhsLen = ScanAtomicNumericToken(s, p + 1, out bool rhsAtomic);
                    if (rhsAtomic) return (p + 1 + rhsLen) - start;
                }
                return p - start;
            }
            // Optional range continuation (~number or /number, e.g. 0.70~1.00, 4~6, 4/6/8).
            while (p + 1 < s.Length && (s[p] == '~' || s[p] == '/') &&
                   ((s[p + 1] >= '0' && s[p + 1] <= '9') || s[p + 1] == '?'))
            {
                p++;
                if (s[p] == '?')
                {
                    p++;
                    break;
                }
                while (p < s.Length && s[p] >= '0' && s[p] <= '9') p++;
                if (p < s.Length && s[p] == '.')
                {
                    int dotPos = p;
                    p++;
                    int fracStart = p;
                    while (p < s.Length && s[p] >= '0' && s[p] <= '9') p++;
                    if (p == fracStart)
                    {
                        p = dotPos;
                        break;
                    }
                }
            }
            if (p < s.Length)
            {
                char u = s[p];
                if (u == '%' || u == '伤' || u == '点' || u == '血' || u == '盾' || u == '层')
                {
                    p++;
                }
                else if (p + 1 < s.Length &&
                         ((u == '治' && s[p + 1] == '疗') ||
                          (u == '护' && s[p + 1] == '盾') ||
                          ((u == 'H' || u == 'h') && (s[p + 1] == 'P' || s[p + 1] == 'p') &&
                           (p + 2 >= s.Length || !((s[p + 2] >= 'A' && s[p + 2] <= 'Z') || (s[p + 2] >= 'a' && s[p + 2] <= 'z'))))))
                {
                    p += 2;
                }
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
            return EstimateVisualUnitsSlice(text, 0, text.Length);
        }

        public static string TruncateByVisualUnits(string text, int maxUnits)
        {
            if (string.IsNullOrEmpty(text) || maxUnits <= 0) return string.Empty;
            if (EstimateVisualUnits(text) <= maxUnits) return text;
            int[] bounds = UnicodeGraphemeSegmenter.GetGraphemeBoundaries(text);
            int firstEnd = bounds.Length > 1 ? bounds[1] : text.Length;
            int firstUnits = EstimateVisualUnitsSlice(text, 0, firstEnd);
            if (maxUnits <= 2)
            {
                if (firstUnits <= maxUnits) return text.Substring(0, firstEnd);
                return maxUnits >= 2 ? "…" : string.Empty;
            }

            int budget = maxUnits - 2; // reserve 2 visual units for trailing "…"
            int used = 0;
            int end = 0;
            for (int bi = 0; bi + 1 < bounds.Length; bi++)
            {
                int cStart = bounds[bi];
                int cEnd = bounds[bi + 1];
                int clusterUnits = EstimateVisualUnitsSlice(text, cStart, cEnd - cStart);
                if (used + clusterUnits > budget) break;
                used += clusterUnits;
                end = cEnd;
            }
            // Never exceed maxUnits when even the first extended grapheme cluster cannot fit beside "…" (Astra R4 L5).
            if (end <= 0) return "…";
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

    /// <summary>
    /// Pure, engine-neutral mid-walk suppression and idle-card exclusion rules derived directly from
    /// <c>Core.Unit.CharacterMove</c> (<c>ExecuteMove</c> / <c>Move</c> / <c>GetNextLandId</c> /
    /// <c>MoveToPositionAsync</c>) and <c>5028 MoveS2C</c> wire semantics.
    /// </summary>
    internal static class MidWalkLandingGuard
    {
        /// <summary>
        /// Returns <c>true</c> while a character is physically mid-walk between tiles:
        /// either <c>CharacterMove.pathQueue</c> still has queued tiles, or the final tile tween
        /// is in flight (<c>nextStandLand != standLand</c> and <c>GetNextLandId</c> has already set
        /// the transient self-loop <c>fromLandId == standLand.Id</c> prior to <c>ResetStandLand</c>).
        /// Returns <c>false</c> immediately on normal arrival, <c>isCancel</c> snap, or <c>SendCharacter</c>.
        /// </summary>
        public static bool IsCharacterMovingState(
            int pathQueueCount,
            int standLandId,
            int nextStandLandId,
            int fromLandId)
        {
            if (pathQueueCount > 0) return true;
            return standLandId >= 0 &&
                   nextStandLandId >= 0 &&
                   nextStandLandId != standLandId &&
                   fromLandId == standLandId;
        }

        /// <summary>
        /// Returns <c>true</c> when a <c>5028 MoveS2C</c> segment has already arrived on the wire for
        /// this actor (including during <c>SwitchCamera()</c> before <c>ExecuteMove</c> populates
        /// <c>pathQueue</c>) and the character's visual <c>standLand</c> has not yet reached the
        /// segment's destination node.
        /// </summary>
        public static bool IsProtocolWalkInFlight(
            BoardGraph board,
            int visualStandId,
            int protocolTargetNodeId)
        {
            if (board == null || visualStandId < 0 || protocolTargetNodeId < 0)
                return false;
            if (!board.Contains(protocolTargetNodeId))
                return false;
            return protocolTargetNodeId != visualStandId;
        }

        /// <summary>
        /// Resolves the authoritative upcoming fork/stop origin and incoming edge while an actor is
        /// physically mid-walk toward <paramref name="protocolNodeId"/>, avoiding lagging visual
        /// <c>standLand</c> tiles and <c>CharacterMove.GetNextLandId</c>'s transient self-loop
        /// (<c>fromLandId == standLand.Id</c>).
        /// </summary>
        public static bool TryResolveMidWalkProtocolOrigin(
            BoardGraph board,
            int visualStandId,
            int visualFromLandId,
            bool forceDir,
            int protocolNodeId,
            int protocolFromNodeId,
            out int resolvedOriginId,
            out int resolvedFromId)
        {
            resolvedOriginId = -1;
            resolvedFromId = -1;
            if (board == null || protocolNodeId < 0 || !board.Contains(protocolNodeId))
                return false;

            resolvedOriginId = protocolNodeId;
            if (forceDir)
            {
                resolvedFromId = -1;
                return true;
            }

            if (protocolFromNodeId >= 0 &&
                protocolFromNodeId != protocolNodeId &&
                board.IsValidNeighbor(protocolFromNodeId, protocolNodeId))
            {
                resolvedFromId = protocolFromNodeId;
                return true;
            }

            // Single-step move whose 5028 payload only named the destination tile:
            // the actor's current visual stand tile is the exact incoming neighbor.
            if (visualStandId >= 0 &&
                visualStandId != protocolNodeId &&
                board.IsValidNeighbor(visualStandId, protocolNodeId))
            {
                resolvedFromId = visualStandId;
                return true;
            }

            // 1-frame arrival overlap where visual stand already reached protocolNodeId with clean facing.
            if (visualStandId == protocolNodeId &&
                visualFromLandId >= 0 &&
                visualFromLandId != protocolNodeId &&
                board.IsValidNeighbor(visualFromLandId, protocolNodeId))
            {
                resolvedFromId = visualFromLandId;
                return true;
            }

            resolvedOriginId = -1;
            return false;
        }

        /// <summary>
        /// Decides whether a confirmed final mid-walk destination (<c>5028 End=true</c>) must be
        /// evaluated directly through the full landing context (<c>SuppressLandingTileEffects=false</c>)
        /// so portals, brew heals, and BloodLoss tiles behave identically regardless of idle settings,
        /// and whether other stationary players' idle cards should be appended alongside it.
        /// </summary>
        public static bool ResolveConfirmedWalkDestinationPolicy(
            bool showLandingThreatHints,
            bool showIdleAllPlayerThreats,
            bool hideIdleThreatsOnTeammateMove,
            long localPlayerId,
            long currentTurnHeroId,
            bool hasProjectedDestination,
            bool protocolWalkIsEnd,
            out bool appendOtherPlayersIdleCards)
        {
            appendOtherPlayersIdleCards = false;
            if (!showLandingThreatHints || !hasProjectedDestination || !protocolWalkIsEnd || currentTurnHeroId <= 0)
                return false;
            bool isTeammateActor = currentTurnHeroId != localPlayerId;
            appendOtherPlayersIdleCards = showIdleAllPlayerThreats && !(isTeammateActor && hideIdleThreatsOnTeammateMove);
            return true;
        }

        /// <summary>
        /// Resolves whether stationary idle threat cards should be shown when no active choice is
        /// rendered, whether the moving player should be projected directly onto their protocol
        /// destination tile (so their landing box stays steady on the true destination rather than
        /// jumping intermediate tiles or disappearing), and which player ID (if any) must be excluded.
        /// </summary>
        public static bool ResolveIdleFallbackPolicy(
            bool showIdleAllPlayerThreats,
            bool hideIdleThreatsOnTeammateMove,
            long localPlayerId,
            long currentTurnHeroId,
            bool currentHeroMidWalk,
            bool hasActiveTeammatePrompt,
            bool hasProjectedDestination,
            out long excludePlayerId,
            out bool useProjectedDestinationForMovingHero)
        {
            excludePlayerId = 0L;
            useProjectedDestinationForMovingHero = false;
            if (!showIdleAllPlayerThreats)
                return false;

            bool isTeammateMidWalk = currentHeroMidWalk &&
                                     currentTurnHeroId > 0 &&
                                     currentTurnHeroId != localPlayerId;
            if ((hasActiveTeammatePrompt || isTeammateMidWalk) && hideIdleThreatsOnTeammateMove)
                return false;

            if (currentHeroMidWalk && currentTurnHeroId > 0)
            {
                if (hasProjectedDestination)
                {
                    useProjectedDestinationForMovingHero = true;
                }
                else
                {
                    excludePlayerId = currentTurnHeroId;
                }
            }
            return true;
        }
    }
}
