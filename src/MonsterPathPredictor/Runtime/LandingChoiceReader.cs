using System;
using System.Collections.Generic;
using System.Reflection;
using CesiumLoader.SDK.Engine;
using Core;
using Core.Unit;
using GameLogic;
using Tools;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Runtime
{
    /// <summary>
    /// Reads the live local player's active post-dice selectable landing tiles directly from the game's
    /// <see cref="MoveArrowManager"/> and <see cref="RoadLineManager"/> singletons.
    /// Reads synchronously populated <c>_SearchPossiblePaths</c> (<c>RoadLineData.Step == 0</c>) instead
    /// of async presentation <c>stopEffects</c> (D2-H1), verifies live <c>CharacterInst</c> object
    /// identity (D2-M2), and caches the resolved choice per occurrence (Structural Opt #1).
    /// </summary>
    internal static class LandingChoiceReader
    {
        private static readonly FieldInfo RoadRunningCharField =
            typeof(RoadLineManager).GetField("_RunningCharacter", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo RoadSearchPossiblePathsField =
            typeof(RoadLineManager).GetField("_SearchPossiblePaths", BindingFlags.Instance | BindingFlags.NonPublic);

        // Zero-allocation per-occurrence choice cache with exact sorted-edge equality (D3-L1, Structural Opt #1)
        private static BoardGraph _cachedBoard;
        private static Character _cachedChar;
        private static int _cachedStandId = -1;
        private static int _cachedCanStep = -1;
        private static int[] _cachedFirstEdges = Array.Empty<int>();
        private static int _cachedSearchCount;
        private static RoadLineData _cachedFirstSearchRef;
        private static RoadLineData _cachedLastSearchRef;
        private static int[] _cachedResult = Array.Empty<int>();
        private static readonly List<int> _firstEdgesScratch = new List<int>(8);

        // Stale-occurrence guard (D3-M1): tracks the last search-list objects observed when selection was closed
        // so a new choice's arrows never read an unregenerated previous choice's _SearchPossiblePaths!
        private static RoadLineData _staleClosedFirstSearchRef;
        private static RoadLineData _staleClosedLastSearchRef;

        public static void ClearCache()
        {
            _cachedBoard = null;
            _cachedChar = null;
            _cachedStandId = -1;
            _cachedCanStep = -1;
            _cachedFirstEdges = Array.Empty<int>();
            _cachedSearchCount = 0;
            _cachedFirstSearchRef = null;
            _cachedLastSearchRef = null;
            _cachedResult = Array.Empty<int>();
            _staleClosedFirstSearchRef = null;
            _staleClosedLastSearchRef = null;
        }

        private static void RecordClosedSelectionSearch(RoadLineManager roadMgr)
        {
            if (roadMgr == null || RoadSearchPossiblePathsField == null) return;
            try
            {
                var sp = RoadSearchPossiblePathsField.GetValue(roadMgr) as List<RoadLineData>;
                if (sp != null && sp.Count > 0)
                {
                    _staleClosedFirstSearchRef = sp[0];
                    _staleClosedLastSearchRef = sp[sp.Count - 1];
                }
            }
            catch { }
        }

        private static bool SameSortedEdges(int[] cached, List<int> live)
        {
            if (cached == null || live == null || cached.Length != live.Count) return false;
            for (int i = 0; i < cached.Length; i++)
            {
                if (cached[i] != live[i]) return false;
            }
            return true;
        }

        public static bool TryReadSelectableLandingTiles(
            BoardGraph board,
            BattleLogic battle,
            long localPlayerId,
            List<int> outLandIds)
        {
            if (outLandIds == null) return false;
            outLandIds.Clear();
            if (board == null || battle == null || localPlayerId == 0)
            {
                ClearCache();
                return false;
            }

            try
            {
                if (battle.curPlayerId != localPlayerId) { ClearCache(); return false; }

                if (SimpleSingletonProvider<GameLogicManager>.hasInstance)
                {
                    var gm = SimpleSingletonProvider<GameLogicManager>.inst;
                    if (gm != null && gm.account != null && !gm.account.IsSelf(localPlayerId))
                    {
                        ClearCache();
                        return false;
                    }
                }

                if (!SimpleSingletonProvider<MoveArrowManager>.hasInstance) { ClearCache(); return false; }
                var arrowMgr = SimpleSingletonProvider<MoveArrowManager>.inst;
                if (arrowMgr == null || !arrowMgr.IsSelectDir())
                {
                    if (SimpleSingletonProvider<RoadLineManager>.hasInstance)
                        RecordClosedSelectionSearch(SimpleSingletonProvider<RoadLineManager>.inst);
                    _cachedResult = Array.Empty<int>();
                    return false;
                }

                if (!SimpleSingletonProvider<RoadLineManager>.hasInstance) { ClearCache(); return false; }
                var roadMgr = SimpleSingletonProvider<RoadLineManager>.inst;
                if (roadMgr == null) { ClearCache(); return false; }

                var curPd = battle.GetCurrentPlayer();
                var liveChar = curPd != null ? curPd.CharacterInst : null;
                if (liveChar == null || !UnityObject.IsAlive(liveChar)) { ClearCache(); return false; }
                if (liveChar.player == null || liveChar.player.Id != localPlayerId) { ClearCache(); return false; }

                var runningChar = RoadRunningCharField != null
                    ? RoadRunningCharField.GetValue(roadMgr) as Character
                    : null;
                // Verify object identity against current BattlePlayerData.CharacterInst to defeat same-ID replacement races (D2-M2).
                if (!ReferenceEquals(runningChar, liveChar)) { ClearCache(); return false; }

                int canStep = runningChar.canStep;
                if (canStep <= 0) { ClearCache(); return false; }

                int standId = -1;
                if (runningChar.standLand != null && UnityObject.IsAlive(runningChar.standLand))
                {
                    standId = runningChar.standLand.Id;
                }
                if (!board.Contains(standId)) { ClearCache(); return false; }

                _firstEdgesScratch.Clear();
                var pool = arrowMgr.ArrowPool;
                if (pool != null)
                {
                    for (int i = 0; i < pool.Count; i++)
                    {
                        var arrow = pool[i];
                        if (arrow == null || !UnityObject.IsAlive(arrow)) continue;
                        if (arrow.gameObject == null || !arrow.gameObject.activeInHierarchy) continue;
                        if (arrow.StartLandId != standId) continue;
                        int endId = arrow.EndLandId;
                        if (board.IsValidNeighbor(standId, endId) && !_firstEdgesScratch.Contains(endId))
                        {
                            _firstEdgesScratch.Add(endId);
                        }
                    }
                }
                if (_firstEdgesScratch.Count == 0) { ClearCache(); return false; }
                _firstEdgesScratch.Sort();

                var searchPaths = RoadSearchPossiblePathsField != null
                    ? RoadSearchPossiblePathsField.GetValue(roadMgr) as List<RoadLineData>
                    : null;
                if (searchPaths == null || searchPaths.Count == 0)
                {
                    // Arrows exist before GeneratePath finishes synchronously -> hide hint cleanly until ready (D2-M2).
                    ClearCache();
                    return false;
                }

                int searchCount = searchPaths.Count;
                var firstRef = searchPaths[0];
                var lastRef = searchPaths[searchCount - 1];

                // D3-M1: DestroyRoad() leaves the previous choice's RoadLineData objects intact while DealMove
                // awaits arrow creation before GeneratePath(). Hide hints while the search objects match a closed choice!
                if (_staleClosedFirstSearchRef != null &&
                    ReferenceEquals(firstRef, _staleClosedFirstSearchRef) &&
                    ReferenceEquals(lastRef, _staleClosedLastSearchRef))
                {
                    return false;
                }
                _staleClosedFirstSearchRef = null;
                _staleClosedLastSearchRef = null;

                if (ReferenceEquals(_cachedBoard, board) &&
                    ReferenceEquals(_cachedChar, runningChar) &&
                    _cachedStandId == standId &&
                    _cachedCanStep == canStep &&
                    SameSortedEdges(_cachedFirstEdges, _firstEdgesScratch) &&
                    _cachedSearchCount == searchCount &&
                    ReferenceEquals(_cachedFirstSearchRef, firstRef) &&
                    ReferenceEquals(_cachedLastSearchRef, lastRef))
                {
                    if (_cachedResult.Length == 0) return false;
                    for (int i = 0; i < _cachedResult.Length; i++) outLandIds.Add(_cachedResult[i]);
                    return true;
                }

                var leafPaths = new List<IReadOnlyList<int>>(searchCount);
                for (int i = 0; i < searchCount; i++)
                {
                    var node = searchPaths[i];
                    if (node == null || node.Step != 0) continue;
                    var fullPath = ReconstructFullPath(node, out bool chainInvalid);
                    if (chainInvalid)
                    {
                        ClearCache();
                        return false;
                    }
                    if (fullPath != null && fullPath.Count >= 2)
                    {
                        leafPaths.Add(fullPath);
                    }
                }

                var resolved = LandingChoiceResolver.ResolveFromSearchPaths(
                    board,
                    standId,
                    canStep,
                    _firstEdgesScratch,
                    leafPaths,
                    out bool mismatchedGen);

                if (mismatchedGen || resolved.Count == 0)
                {
                    ClearCache();
                    return false;
                }

                var arr = resolved.ToArray();
                _cachedBoard = board;
                _cachedChar = runningChar;
                _cachedStandId = standId;
                _cachedCanStep = canStep;
                _cachedFirstEdges = _firstEdgesScratch.ToArray();
                _cachedSearchCount = searchCount;
                _cachedFirstSearchRef = firstRef;
                _cachedLastSearchRef = lastRef;
                _cachedResult = arr;

                for (int i = 0; i < arr.Length; i++) outLandIds.Add(arr[i]);
                return true;
            }
            catch
            {
                ClearCache();
                outLandIds.Clear();
                return false;
            }
        }

        private static List<int> ReconstructFullPath(RoadLineData leaf, out bool chainInvalid)
        {
            return LandingChoiceResolver.ReconstructPathChain(
                leaf,
                node => node.Path,
                node => node.PreLines,
                out chainInvalid);
        }
    }
}
