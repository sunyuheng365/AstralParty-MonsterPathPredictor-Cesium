using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using CesiumLoader.SDK.Engine;
using CesiumLoader.SDK.Gameplay;
using Core.Unit;
using GameLogic;
using party.model;
using party.protocol;
using UnityEngine;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Runtime
{
    internal sealed partial class MonsterStateTracker
    {
        private static readonly FieldInfo CharacterMoveField = typeof(Character).GetField(
            "move",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static FieldInfo _walkDirectionsField;
        private static bool _walkDirectionsFieldResolved;
        private static FieldInfo _nextStandLandField;
        private static bool _nextStandLandFieldResolved;

        private static int TryReadNextStandLandId(Character ch)
        {
            if (!UnityObject.IsAlive(ch) || CharacterMoveField == null) return -1;
            try
            {
                object moveComp = CharacterMoveField.GetValue(ch);
                if (moveComp == null) return -1;
                if (!_nextStandLandFieldResolved)
                {
                    _nextStandLandFieldResolved = true;
                    _nextStandLandField = moveComp.GetType().GetField(
                        "nextStandLand",
                        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                }
                if (_nextStandLandField == null) return -1;
                if (_nextStandLandField.GetValue(moveComp) is UnitLand nextLand && UnityObject.IsAlive(nextLand))
                {
                    return nextLand.Id;
                }
            }
            catch { }
            return -1;
        }

        private void TryReadLiveArrowSignature(
            Character ch,
            BoardGraph board,
            int landId,
            out int arrowCount,
            out int directionHash,
            out int resolvedArrowsHash,
            out VisualArrowReadStatus readStatus,
            out int firstEffectInstanceId)
        {
            arrowCount = 0;
            directionHash = 0;
            resolvedArrowsHash = 0;
            readStatus = VisualArrowReadStatus.Unreadable;
            firstEffectInstanceId = 0;
            if (!UnityObject.IsAlive(ch) || CharacterMoveField == null) return;
            try
            {
                object moveComp = CharacterMoveField.GetValue(ch);
                if (moveComp == null) return;
                if (!_walkDirectionsFieldResolved)
                {
                    _walkDirectionsFieldResolved = true;
                    _walkDirectionsField = moveComp.GetType().GetField(
                        "_walkDirections",
                        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                }
                if (_walkDirectionsField == null) return;
                object rawVal = _walkDirectionsField.GetValue(moveComp);
                if (rawVal == null)
                {
                    readStatus = VisualArrowReadStatus.Empty;
                    return;
                }
                if (!(rawVal is System.Collections.IList arrows))
                {
                    readStatus = VisualArrowReadStatus.Unreadable;
                    return;
                }
                if (arrows.Count == 0)
                {
                    readStatus = VisualArrowReadStatus.Empty;
                    return;
                }

                arrowCount = arrows.Count;
                int sum = 0;
                int xor = 0;
                bool canMatch = board != null && landId >= 0 && board.Contains(landId);
                _probeForwardsBuf.Clear();
                for (int i = 0; i < arrows.Count; i++)
                {
                    // Every expected entry must be readable: a destroyed or transform-less entry renders the sample Unreadable!
                    if (!(arrows[i] is UnityEngine.Object uObj) || !UnityObject.IsAlive(uObj))
                    {
                        readStatus = VisualArrowReadStatus.Unreadable;
                        directionHash = 0;
                        resolvedArrowsHash = 0;
                        return;
                    }
                    if (i == 0)
                    {
                        try { firstEffectInstanceId = uObj.GetInstanceID(); } catch { }
                    }
                    var tr = UnityObject.GetTransform(uObj);
                    if (tr == null)
                    {
                        readStatus = VisualArrowReadStatus.Unreadable;
                        directionHash = 0;
                        resolvedArrowsHash = 0;
                        return;
                    }
                    Vector3 fwd = TransformService.GetForward(tr);
                    if (canMatch) _probeForwardsBuf.Add((fwd.x, fwd.z));
                    int tok = UnitSyncDirtyTracker.QuantizeDirectionToken(fwd.x, fwd.z);
                    unchecked
                    {
                        sum += tok;
                        xor ^= tok;
                    }
                }
                directionHash = UnitSyncDirtyTracker.CombineDirectionSignature(sum, xor);
                if (canMatch && _probeForwardsBuf.Count == arrows.Count)
                {
                    // Zero-allocation unquantized resolver output hash so threshold crossings around
                    // MinArrowCosine=0.85 always trigger sync without allocating on idle frames!
                    bool matchedOk = LiveFacingResolver.MatchVisualArrowsToNeighborsInto(
                        board, landId, _probeForwardsBuf, _probeScratchMatched, _probeOrderedOut);
                    resolvedArrowsHash = matchedOk
                        ? UnitSyncDirtyTracker.HashResolvedArrows(_probeOrderedOut)
                        : UnitSyncDirtyTracker.HashResolvedArrows(null);
                    readStatus = matchedOk ? VisualArrowReadStatus.Matched : VisualArrowReadStatus.Ambiguous;
                }
                else if (!canMatch)
                {
                    readStatus = VisualArrowReadStatus.Unreadable;
                }
            }
            catch
            {
                readStatus = VisualArrowReadStatus.Unreadable;
            }
        }

        private static int[] TryReadLiveWalkDirectionArrows(
            BoardGraph board,
            Character ch,
            int landId,
            out int rawArrowCount,
            out VisualArrowReadStatus readStatus,
            out int firstEffectInstanceId)
        {
            rawArrowCount = 0;
            readStatus = VisualArrowReadStatus.Unreadable;
            firstEffectInstanceId = 0;
            if (board == null || !UnityObject.IsAlive(ch) || CharacterMoveField == null) return null;
            try
            {
                object moveComp = CharacterMoveField.GetValue(ch);
                if (moveComp == null) return null;
                if (!_walkDirectionsFieldResolved)
                {
                    _walkDirectionsFieldResolved = true;
                    _walkDirectionsField = moveComp.GetType().GetField(
                        "_walkDirections",
                        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                }
                if (_walkDirectionsField == null) return null;
                object rawVal = _walkDirectionsField.GetValue(moveComp);
                if (rawVal == null)
                {
                    readStatus = VisualArrowReadStatus.Empty;
                    return null;
                }
                if (!(rawVal is System.Collections.IList arrows))
                {
                    readStatus = VisualArrowReadStatus.Unreadable;
                    return null;
                }
                if (arrows.Count == 0)
                {
                    readStatus = VisualArrowReadStatus.Empty;
                    return null;
                }
                rawArrowCount = arrows.Count;

                var forwards = new List<(float ForwardX, float ForwardZ)>(arrows.Count);
                for (int i = 0; i < arrows.Count; i++)
                {
                    // NEVER silently skip a destroyed or transform-less entry in a multi-arrow list: report Unreadable
                    // so a completed tracker never narrows a 2-way fork to 1 exit!
                    if (!(arrows[i] is UnityEngine.Object uObj) || !UnityObject.IsAlive(uObj))
                    {
                        readStatus = VisualArrowReadStatus.Unreadable;
                        return null;
                    }
                    if (i == 0)
                    {
                        try { firstEffectInstanceId = uObj.GetInstanceID(); } catch { }
                    }
                    var tr = UnityObject.GetTransform(uObj);
                    if (tr == null)
                    {
                        readStatus = VisualArrowReadStatus.Unreadable;
                        return null;
                    }
                    Vector3 fwd = TransformService.GetForward(tr);
                    forwards.Add((fwd.x, fwd.z));
                }
                if (forwards.Count != arrows.Count)
                {
                    readStatus = VisualArrowReadStatus.Unreadable;
                    return null;
                }
                int[] matched = LiveFacingResolver.MatchVisualArrowsToNeighbors(board, landId, forwards);
                if (matched == null || matched.Length == 0)
                {
                    readStatus = VisualArrowReadStatus.Ambiguous;
                    return null;
                }
                readStatus = VisualArrowReadStatus.Matched;
                return matched;
            }
            catch
            {
                readStatus = VisualArrowReadStatus.Unreadable;
                return null;
            }
        }

        private static int[] ResolveMonsterFrontNodeIds(
            BoardGraph board,
            bool hasLiveChar,
            int layoutGeneration,
            object characterRef,
            int landId,
            int fromLandId,
            int rawFromLandId,
            MonsterMemory mem,
            int[] visualArrows,
            VisualArrowReadStatus arrowReadStatus,
            int firstEffectInstanceId,
            double nowSec,
            int[] inFlightFrontOverride = null)
        {
            if (inFlightFrontOverride != null && inFlightFrontOverride.Length > 0)
            {
                // Reset arrow-load tracking across in-flight movement overrides so stale completion never carries over.
                mem?.ArrowLoad.Reset();
                return inFlightFrontOverride;
            }

            int[] explicitFront = null;
            if (mem != null && mem.ExplicitFrontNodeIds != null && mem.ExplicitFrontLandId == landId)
            {
                if (!mem.ExplicitFrontFromUpdateLand && visualArrows != null && visualArrows.Length > 0)
                {
                    // An unwitnessed late-enable protocol fallback yields immediately once live arrows appear!
                    mem.ExplicitFrontNodeIds = null;
                    mem.ExplicitFrontLandId = -1;
                    mem.ExplicitFrontFromLandId = -1;
                }
                else if (mem.ExplicitFrontFromLandId == fromLandId && !mem.HasPendingExpectedFrom)
                {
                    explicitFront = mem.ExplicitFrontNodeIds;
                }
                else if (mem.ExplicitFrontFromLandId < 0 &&
                         (mem.HasPendingExpectedFrom ||
                          LiveFacingResolver.IsExplicitFrontConsistentWithFrom(board, landId, fromLandId, mem.ExplicitFrontNodeIds)))
                {
                    explicitFront = mem.ExplicitFrontNodeIds;
                    if (hasLiveChar)
                    {
                        if (!mem.HasPendingExpectedFrom)
                        {
                            if (fromLandId >= 0) mem.ExplicitFrontFromLandId = fromLandId;
                        }
                        else
                        {
                            bool caughtUp = mem.PendingExpectedCoversAll
                                ? (mem.PendingExpectedIsPursuit ? (rawFromLandId < 0) : (fromLandId < 0 && rawFromLandId <= 0))
                                : (fromLandId == mem.PendingExpectedVisualFromLandId);
                            if (caughtUp)
                            {
                                if (fromLandId >= 0) mem.ExplicitFrontFromLandId = fromLandId;
                                mem.HasPendingExpectedFrom = false;
                                mem.PendingExpectedCoversAll = false;
                                mem.PendingExpectedIsPursuit = false;
                                mem.PendingExpectedVisualFromLandId = -1;
                            }
                        }
                    }
                }
            }

            bool arrivedByNormalWalk = mem != null && mem.ArrivedByNormalWalk;
            bool allowPartialVisualGuard = mem == null ||
                mem.ArrowLoad.ShouldGuardPartialVisual(
                    board,
                    layoutGeneration,
                    landId,
                    fromLandId,
                    mem.FacingOccurrenceEpoch,
                    characterRef,
                    arrowReadStatus,
                    firstEffectInstanceId,
                    visualArrows,
                    explicitFront,
                    arrivedByNormalWalk,
                    nowSec,
                    rawFromLandId: rawFromLandId);

            bool isSkillDisplacedOnTile = mem != null &&
                                          mem.SkillMoveKind != SkillMoveKind.None &&
                                          mem.SkillMoveLandId == landId;
            return LiveFacingResolver.ResolveLiveFrontNodeIds(
                board,
                landId,
                hasLiveChar,
                fromLandId,
                visualArrows,
                explicitFront,
                arrivedByNormalWalk,
                allowPartialVisualGuard,
                hasPendingExpectedBack: mem != null && mem.HasPendingExpectedFrom,
                allowTopologicalFallback: !isSkillDisplacedOnTile);
        }

        private static int[] SafeRawProtocolFrontNodeIds(BattlePlayerData pd)
        {
            try
            {
                // Honor live RoomPlayer.FrontIds directly (including an explicit empty list!) without
                // falling through to frozen Hero.FrontNodeIds!
                if (pd != null && pd.player != null && pd.player.FrontIds != null)
                {
                    var list = pd.player.FrontIds;
                    if (list.Count == 0) return Array.Empty<int>();
                    var arr = new int[list.Count];
                    for (int i = 0; i < list.Count; i++) arr[i] = list[i];
                    return arr;
                }
            }
            catch { }

            return Array.Empty<int>();
        }
    }
}
