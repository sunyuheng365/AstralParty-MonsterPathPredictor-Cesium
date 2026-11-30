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

        // Zero-allocation per-occurrence choice cache (Structural Opt #1)
        private static BoardGraph _cachedBoard;
        private static Character _cachedChar;
        private static int _cachedStandId = -1;
        private static int _cachedCanStep = -1;
        private static int _cachedFirstEdgesHash;
        private static int _cachedFirstEdgesCount;
        private static int _cachedSearchCount;
        private static RoadLineData _cachedFirstSearchRef;
        private static RoadLineData _cachedLastSearchRef;
        private static int[] _cachedResult = Array.Empty<int>();
        private static readonly List<int> _firstEdgesScratch = new List<int>(8);

        public static void ClearCache()
        {
            _cachedBoard = null;
            _cachedChar = null;
            _cachedStandId = -1;
            _cachedCanStep = -1;
            _cachedFirstEdgesHash = 0;
            _cachedFirstEdgesCount = 0;
            _cachedSearchCount = 0;
            _cachedFirstSearchRef = null;
            _cachedLastSearchRef = null;
            _cachedResult = Array.Empty<int>();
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
                if (arrowMgr == null || !arrowMgr.IsSelectDir()) { ClearCache(); return false; }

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

                int firstEdgesHash = 17;
                for (int i = 0; i < _firstEdgesScratch.Count; i++)
                {
                    firstEdgesHash = unchecked(firstEdgesHash * 31 + _firstEdgesScratch[i]);
                }

                int searchCount = searchPaths.Count;
                var firstRef = searchPaths[0];
                var lastRef = searchPaths[searchCount - 1];

                if (ReferenceEquals(_cachedBoard, board) &&
                    ReferenceEquals(_cachedChar, runningChar) &&
                    _cachedStandId == standId &&
                    _cachedCanStep == canStep &&
                    _cachedFirstEdgesCount == _firstEdgesScratch.Count &&
                    _cachedFirstEdgesHash == firstEdgesHash &&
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
                    var fullPath = ReconstructFullPath(node);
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
                _cachedFirstEdgesCount = _firstEdgesScratch.Count;
                _cachedFirstEdgesHash = firstEdgesHash;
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

        private static List<int> ReconstructFullPath(RoadLineData leaf)
        {
            if (leaf == null) return null;
            var segments = new List<List<int>>(4);
            var cur = leaf;
            int guard = 0;
            while (cur != null && guard++ < 64)
            {
                if (cur.Path != null && cur.Path.Count > 0)
                {
                    segments.Add(cur.Path);
                }
                cur = cur.PreLines;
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
    }
}
