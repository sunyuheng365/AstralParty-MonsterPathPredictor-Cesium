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
    /// <see cref="MoveArrowManager"/> and <see cref="RoadLineManager"/> singletons, binding candidates
    /// strictly to the current tile, remaining steps, enabled first-step arrows, and synchronously
    /// computed <c>_SearchTerminals</c> (avoiding stale async <c>stopEffects</c> leakage, D1-H7/D1-M5).
    /// </summary>
    internal static class LandingChoiceReader
    {
        private static readonly FieldInfo RoadRunningCharField =
            typeof(RoadLineManager).GetField("_RunningCharacter", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo RoadSearchTerminalsField =
            typeof(RoadLineManager).GetField("_SearchTerminals", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo StopPathsDataField =
            typeof(StopEffectData).GetField("PathsData", BindingFlags.Instance | BindingFlags.NonPublic);

        public static bool TryReadSelectableLandingTiles(
            BoardGraph board,
            BattleLogic battle,
            long localPlayerId,
            List<int> outLandIds)
        {
            if (outLandIds == null) return false;
            outLandIds.Clear();
            if (board == null || battle == null || localPlayerId == 0) return false;

            try
            {
                if (battle.curPlayerId != localPlayerId) return false;

                if (SimpleSingletonProvider<GameLogicManager>.hasInstance)
                {
                    var gm = SimpleSingletonProvider<GameLogicManager>.inst;
                    if (gm != null && gm.account != null && !gm.account.IsSelf(localPlayerId))
                        return false;
                }

                if (!SimpleSingletonProvider<MoveArrowManager>.hasInstance) return false;
                var arrowMgr = SimpleSingletonProvider<MoveArrowManager>.inst;
                if (arrowMgr == null || !arrowMgr.IsSelectDir()) return false;

                if (!SimpleSingletonProvider<RoadLineManager>.hasInstance) return false;
                var roadMgr = SimpleSingletonProvider<RoadLineManager>.inst;
                if (roadMgr == null) return false;

                var runningChar = RoadRunningCharField != null
                    ? RoadRunningCharField.GetValue(roadMgr) as Character
                    : null;
                if (runningChar == null || !UnityObject.IsAlive(runningChar)) return false;
                if (runningChar.player == null || runningChar.player.Id != localPlayerId) return false;

                int canStep = runningChar.canStep;
                if (canStep <= 0) return false;

                int standId = -1;
                if (runningChar.standLand != null && UnityObject.IsAlive(runningChar.standLand))
                {
                    standId = runningChar.standLand.Id;
                }
                if (!board.Contains(standId)) return false;

                var enabledFirstEdges = new HashSet<int>();
                var pool = arrowMgr.ArrowPool;
                if (pool != null)
                {
                    for (int i = 0; i < pool.Count; i++)
                    {
                        var arrow = pool[i];
                        if (arrow == null || !UnityObject.IsAlive(arrow)) continue;
                        if (arrow.gameObject == null || !arrow.gameObject.activeInHierarchy) continue;
                        // Only accept arrows originating from the current standing tile; reject stale/mismatched arrows.
                        if (arrow.StartLandId != standId) continue;
                        if (board.IsValidNeighbor(standId, arrow.EndLandId))
                        {
                            enabledFirstEdges.Add(arrow.EndLandId);
                        }
                    }
                }
                if (enabledFirstEdges.Count == 0) return false;

                var parsedTerminals = ReadSearchTerminalCandidates(roadMgr);
                var resolved = LandingChoiceResolver.ResolveCandidates(
                    board,
                    standId,
                    canStep,
                    enabledFirstEdges,
                    parsedTerminals);
                if (resolved.Count == 0) return false;

                for (int i = 0; i < resolved.Count; i++)
                {
                    outLandIds.Add(resolved[i]);
                }
                return true;
            }
            catch
            {
                outLandIds.Clear();
                return false;
            }
        }

        private static List<LandingTerminalCandidate> ReadSearchTerminalCandidates(RoadLineManager roadMgr)
        {
            var result = new List<LandingTerminalCandidate>();
            if (roadMgr == null || RoadSearchTerminalsField == null) return result;

            var searchTerminals = RoadSearchTerminalsField.GetValue(roadMgr) as List<StopEffectData>;
            if (searchTerminals == null || searchTerminals.Count == 0) return result;

            for (int i = 0; i < searchTerminals.Count; i++)
            {
                var sed = searchTerminals[i];
                if (sed == null) continue;

                List<IReadOnlyList<int>> rootPaths = null;
                var pathsData = StopPathsDataField != null
                    ? StopPathsDataField.GetValue(sed) as List<RoadLineData>
                    : null;
                if (pathsData != null && pathsData.Count > 0)
                {
                    rootPaths = new List<IReadOnlyList<int>>(pathsData.Count);
                    for (int pi = 0; pi < pathsData.Count; pi++)
                    {
                        var fullPath = ReconstructFullPath(pathsData[pi]);
                        if (fullPath != null && fullPath.Count >= 2)
                        {
                            rootPaths.Add(fullPath);
                        }
                    }
                }

                result.Add(new LandingTerminalCandidate(sed.Terminal, sed.TotalStep, rootPaths));
            }
            return result;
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
