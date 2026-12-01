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
        private static readonly FieldInfo RoadLinesField =
            typeof(RoadLineManager).GetField("roadLines", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo RoadStopEffectsField =
            typeof(RoadLineManager).GetField("stopEffects", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo RoadTempStopEffectsField =
            typeof(RoadLineManager).GetField("_TempStopEffects", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo RoadTempRoadLinesField =
            typeof(RoadLineManager).GetField("_TempRoadLines", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo RoadSearchTerminalsField =
            typeof(RoadLineManager).GetField("_SearchTerminals", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo EventListenerBridgeField =
            typeof(FairyGUI.EventListener).GetField("_bridge", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo EventBridgeCallback1Field =
            typeof(FairyGUI.EventBridge).GetField("_callback1", BindingFlags.Instance | BindingFlags.NonPublic);
        private static FieldInfo _cachedArrowActionSnField;
        private static Type _cachedArrowClosureType;

        // Zero-allocation per-occurrence choice cache with exact sorted-edge equality (D3-L1, Structural Opt #1)
        private static BoardGraph _cachedBoard;
        private static Character _cachedChar;
        private static int _cachedStandId = -1;
        private static int _cachedCanStep = -1;
        private static long _cachedActionSn;
        private static int[] _cachedFirstEdges = Array.Empty<int>();
        private static int _cachedSearchCount;
        private static RoadLineData _cachedFirstSearchRef;
        private static RoadLineData _cachedLastSearchRef;
        private static int[] _cachedResult = Array.Empty<int>();
        private static bool _cachedWasRejected;
        private static readonly List<int> _firstEdgesScratch = new List<int>(8);

        // Positive choice-generation guard (D3-M1 / D4-M5): binds _actionSn to _SearchPossiblePaths refs
        // and detects DestroyRoad() torn-down generations even when a closed frame was missed.
        private static readonly LandingChoiceGenerationGuard _generationGuard = new LandingChoiceGenerationGuard();

        public static void ClearCache()
        {
            ClearResolvedCacheOnly();
            _generationGuard.Reset();
        }

        private static void ClearResolvedCacheOnly()
        {
            _cachedBoard = null;
            _cachedChar = null;
            _cachedStandId = -1;
            _cachedCanStep = -1;
            _cachedActionSn = 0;
            _cachedFirstEdges = Array.Empty<int>();
            _cachedSearchCount = 0;
            _cachedFirstSearchRef = null;
            _cachedLastSearchRef = null;
            _cachedResult = Array.Empty<int>();
            _cachedWasRejected = false;
        }

        private static void RecordClosedSelectionSearch(RoadLineManager roadMgr)
        {
            if (roadMgr == null || RoadSearchPossiblePathsField == null) return;
            try
            {
                var sp = RoadSearchPossiblePathsField.GetValue(roadMgr) as List<RoadLineData>;
                if (sp != null && sp.Count > 0)
                {
                    _generationGuard.RecordClosed(sp[0], sp[sp.Count - 1]);
                }
            }
            catch { }
        }

        private static bool TryReadArrowActionSn(MoveArrow arrow, out long actionSn)
        {
            actionSn = 0;
            if (arrow == null) return false;
            try
            {
                var btn = arrow.Arrow;
                if (btn == null || btn.onClick == null || EventListenerBridgeField == null || EventBridgeCallback1Field == null)
                    return false;
                var bridge = EventListenerBridgeField.GetValue(btn.onClick);
                if (bridge == null) return false;
                var cb = EventBridgeCallback1Field.GetValue(bridge) as Delegate;
                var target = cb != null ? cb.Target : null;
                if (target == null) return false;
                var t = target.GetType();
                if (!ReferenceEquals(t, _cachedArrowClosureType))
                {
                    _cachedArrowClosureType = t;
                    _cachedArrowActionSnField = t.GetField("_actionSn", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                }
                if (_cachedArrowActionSnField != null && _cachedArrowActionSnField.GetValue(target) is long sn && sn > 0)
                {
                    actionSn = sn;
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static bool HasLiveRoadVisuals(RoadLineManager roadMgr)
        {
            if (roadMgr == null) return false;
            try
            {
                var roadLines = RoadLinesField?.GetValue(roadMgr) as System.Collections.ICollection;
                var stopEffects = RoadStopEffectsField?.GetValue(roadMgr) as System.Collections.ICollection;
                return roadLines != null && roadLines.Count > 0 &&
                       stopEffects != null && stopEffects.Count > 0;
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsDestroyedPriorGeneration(RoadLineManager roadMgr)
        {
            if (roadMgr == null) return false;
            try
            {
                var roadLines = RoadLinesField?.GetValue(roadMgr) as System.Collections.ICollection;
                var stopEffects = RoadStopEffectsField?.GetValue(roadMgr) as System.Collections.ICollection;
                // DestroyRoad() clears roadLines & stopEffects while leaving _TempStopEffects / _TempRoadLines
                // populated from the finished prior GeneratePath(). Shipped StopEffectData and RoadLineData
                // implement IEquatable<T> WITHOUT overriding object.Equals (D6-H4), so compare complete
                // collections using typed List<T>.Contains (matching GeneratePath.MoveNext IL_020c/021f)!
                if (roadLines != null && roadLines.Count == 0 &&
                    stopEffects != null && stopEffects.Count == 0)
                {
                    var tempStopEffects = RoadTempStopEffectsField?.GetValue(roadMgr) as List<StopEffectData>;
                    var searchTerminals = RoadSearchTerminalsField?.GetValue(roadMgr) as List<StopEffectData>;
                    if (tempStopEffects != null && searchTerminals != null &&
                        searchTerminals.Count > 0 &&
                        tempStopEffects.Count == searchTerminals.Count &&
                        AllStopEffectsMatch(tempStopEffects, searchTerminals))
                    {
                        return true;
                    }
                    var tempRoadLines = RoadTempRoadLinesField?.GetValue(roadMgr) as List<RoadLineData>;
                    var searchPaths = RoadSearchPossiblePathsField?.GetValue(roadMgr) as List<RoadLineData>;
                    if (tempRoadLines != null && searchPaths != null &&
                        tempRoadLines.Count > 0 && searchPaths.Count > 0 &&
                        AllRoadLinesMatch(tempRoadLines, searchPaths))
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool AllStopEffectsMatch(List<StopEffectData> tempStopEffects, List<StopEffectData> searchTerminals)
        {
            for (int i = 0; i < searchTerminals.Count; i++)
            {
                var st = searchTerminals[i];
                if (st == null || !tempStopEffects.Contains(st))
                    return false;
            }
            return true;
        }

        private static bool AllRoadLinesMatch(List<RoadLineData> tempRoadLines, List<RoadLineData> searchPaths)
        {
            for (int i = 0; i < tempRoadLines.Count; i++)
            {
                var rl = tempRoadLines[i];
                if (rl == null || !searchPaths.Contains(rl))
                    return false;
            }
            return true;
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
                if (battle.curPlayerId != localPlayerId)
                {
                    if (SimpleSingletonProvider<RoadLineManager>.hasInstance)
                        RecordClosedSelectionSearch(SimpleSingletonProvider<RoadLineManager>.inst);
                    ClearResolvedCacheOnly();
                    return false;
                }

                if (SimpleSingletonProvider<GameLogicManager>.hasInstance)
                {
                    var gm = SimpleSingletonProvider<GameLogicManager>.inst;
                    if (gm != null && gm.account != null && !gm.account.IsSelf(localPlayerId))
                    {
                        ClearResolvedCacheOnly();
                        return false;
                    }
                }

                if (!SimpleSingletonProvider<MoveArrowManager>.hasInstance) { ClearResolvedCacheOnly(); return false; }
                var arrowMgr = SimpleSingletonProvider<MoveArrowManager>.inst;
                if (arrowMgr == null || !arrowMgr.IsSelectDir())
                {
                    if (SimpleSingletonProvider<RoadLineManager>.hasInstance)
                        RecordClosedSelectionSearch(SimpleSingletonProvider<RoadLineManager>.inst);
                    ClearResolvedCacheOnly();
                    return false;
                }

                if (!SimpleSingletonProvider<RoadLineManager>.hasInstance) { ClearResolvedCacheOnly(); return false; }
                var roadMgr = SimpleSingletonProvider<RoadLineManager>.inst;
                if (roadMgr == null) { ClearResolvedCacheOnly(); return false; }

                var curPd = battle.GetCurrentPlayer();
                var liveChar = curPd != null ? curPd.CharacterInst : null;
                if (liveChar == null || !UnityObject.IsAlive(liveChar)) { ClearResolvedCacheOnly(); return false; }
                if (liveChar.player == null || liveChar.player.Id != localPlayerId) { ClearResolvedCacheOnly(); return false; }

                var runningChar = RoadRunningCharField != null
                    ? RoadRunningCharField.GetValue(roadMgr) as Character
                    : null;
                // Verify object identity against current BattlePlayerData.CharacterInst to defeat same-ID replacement races (D2-M2).
                if (!ReferenceEquals(runningChar, liveChar)) { ClearResolvedCacheOnly(); return false; }

                int canStep = runningChar.canStep;
                if (canStep <= 0) { ClearResolvedCacheOnly(); return false; }

                var standLand = runningChar.standLand;
                int standId = -1;
                if (standLand != null && UnityObject.IsAlive(standLand))
                {
                    standId = standLand.Id;
                }
                if (!board.Contains(standId)) { ClearResolvedCacheOnly(); return false; }

                _firstEdgesScratch.Clear();
                long arrowActionSn = 0;
                bool hasConsistentActionSn = true;
                bool sawAnyActionSn = false;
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
                            if (TryReadArrowActionSn(arrow, out long sn))
                            {
                                if (!sawAnyActionSn)
                                {
                                    sawAnyActionSn = true;
                                    arrowActionSn = sn;
                                }
                                else if (arrowActionSn != sn)
                                {
                                    hasConsistentActionSn = false;
                                }
                            }
                            else
                            {
                                hasConsistentActionSn = false;
                            }
                        }
                    }
                }
                // D4-M5 / D5-H4: CreateArrow only builds arrows for multi-branch choices (landIds.Count >= 2) and
                // installs an EventCallback1 closure carrying positive _actionSn on every arrow. Fewer than 2 arrows,
                // missing/unreadable _actionSn, or mixed _actionSn proves partial or unverified construction!
                bool hasBoundActionSn = sawAnyActionSn && hasConsistentActionSn && arrowActionSn > 0;
                if (_firstEdgesScratch.Count < 2 || !hasBoundActionSn)
                {
                    ClearResolvedCacheOnly();
                    return false;
                }
                // Also verify every normal selectable exit from UnitLand.CanSelectedLandId(fromLandId) is already present
                // (ForceDir=true builds CanSelectedLandId(-1), which is always a superset of CanSelectedLandId(fromLandId)).
                try
                {
                    var expectedNormal = standLand.CanSelectedLandId(runningChar.fromLandId);
                    if (expectedNormal != null)
                    {
                        for (int ei = 0; ei < expectedNormal.Count; ei++)
                        {
                            int reqEnd = expectedNormal[ei];
                            if (board.IsValidNeighbor(standId, reqEnd) && !_firstEdgesScratch.Contains(reqEnd))
                            {
                                ClearResolvedCacheOnly();
                                return false;
                            }
                        }
                    }
                }
                catch { }
                _firstEdgesScratch.Sort();

                var searchPaths = RoadSearchPossiblePathsField != null
                    ? RoadSearchPossiblePathsField.GetValue(roadMgr) as List<RoadLineData>
                    : null;
                if (searchPaths == null || searchPaths.Count == 0)
                {
                    // Arrows exist before GeneratePath finishes synchronously -> hide hint cleanly until ready (D2-M2).
                    ClearResolvedCacheOnly();
                    return false;
                }

                int searchCount = searchPaths.Count;
                var firstRef = searchPaths[0];
                var lastRef = searchPaths[searchCount - 1];

                // D3-M1 / D4-M5 / D5-H4: Require positive choice-generation freshness (verified _actionSn, neither
                // closed nor torn down by DestroyRoad(), nor bound to a prior _actionSn, and backed by completed
                // road visuals on first observation when no prior generation reference exists).
                if (!_generationGuard.IsSearchFreshForChoice(
                    arrowActionSn,
                    hasBoundActionSn,
                    firstRef,
                    lastRef,
                    IsDestroyedPriorGeneration(roadMgr),
                    HasLiveRoadVisuals(roadMgr)))
                {
                    ClearResolvedCacheOnly();
                    return false;
                }

                if (ReferenceEquals(_cachedBoard, board) &&
                    ReferenceEquals(_cachedChar, runningChar) &&
                    _cachedStandId == standId &&
                    _cachedCanStep == canStep &&
                    _cachedActionSn == arrowActionSn &&
                    SameSortedEdges(_cachedFirstEdges, _firstEdgesScratch) &&
                    _cachedSearchCount == searchCount &&
                    ReferenceEquals(_cachedFirstSearchRef, firstRef) &&
                    ReferenceEquals(_cachedLastSearchRef, lastRef))
                {
                    if (_cachedWasRejected || _cachedResult.Length == 0) return false;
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
                        CacheRejectedChoice(board, runningChar, standId, canStep, arrowActionSn, _firstEdgesScratch, searchCount, firstRef, lastRef);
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
                    // D5-M7: Cache the rejected choice generation so subsequent frames on the same invalid snapshot
                    // return immediately in O(1) without repeating path reconstruction or graph validation!
                    CacheRejectedChoice(board, runningChar, standId, canStep, arrowActionSn, _firstEdgesScratch, searchCount, firstRef, lastRef);
                    return false;
                }

                _generationGuard.CommitVerifiedChoice(arrowActionSn, hasBoundActionSn, firstRef, lastRef);
                var arr = resolved.ToArray();
                _cachedBoard = board;
                _cachedChar = runningChar;
                _cachedStandId = standId;
                _cachedCanStep = canStep;
                _cachedActionSn = arrowActionSn;
                _cachedFirstEdges = _firstEdgesScratch.ToArray();
                _cachedSearchCount = searchCount;
                _cachedFirstSearchRef = firstRef;
                _cachedLastSearchRef = lastRef;
                _cachedResult = arr;
                _cachedWasRejected = false;

                for (int i = 0; i < arr.Length; i++) outLandIds.Add(arr[i]);
                return true;
            }
            catch
            {
                ClearResolvedCacheOnly();
                outLandIds.Clear();
                return false;
            }
        }

        private static void CacheRejectedChoice(
            BoardGraph board,
            Character runningChar,
            int standId,
            int canStep,
            long actionSn,
            List<int> firstEdges,
            int searchCount,
            RoadLineData firstRef,
            RoadLineData lastRef)
        {
            _cachedBoard = board;
            _cachedChar = runningChar;
            _cachedStandId = standId;
            _cachedCanStep = canStep;
            _cachedActionSn = actionSn;
            _cachedFirstEdges = firstEdges.ToArray();
            _cachedSearchCount = searchCount;
            _cachedFirstSearchRef = firstRef;
            _cachedLastSearchRef = lastRef;
            _cachedResult = Array.Empty<int>();
            _cachedWasRejected = true;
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
