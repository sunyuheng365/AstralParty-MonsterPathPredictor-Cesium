using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using CesiumLoader.SDK.Engine;
using Core;
using Core.Unit;
using GameLogic;
using Tools;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Runtime
{
    internal sealed class ActiveLandingChoice
    {
        public long ActorPlayerId;
        public bool IsTeammate;
        public string ActorDisplayLabel = string.Empty;
        public readonly List<LandingCandidateSpec> CandidateSpecs = new List<LandingCandidateSpec>(8);

        public void Clear()
        {
            ActorPlayerId = 0;
            IsTeammate = false;
            ActorDisplayLabel = string.Empty;
            CandidateSpecs.Clear();
        }
    }

    /// <summary>
    /// Reads the live active post-dice selectable landing tiles (for both the local player and teammates,
    /// including <c>StopOrContinue</c> prompts and special-stop tiles like 保障点/起始点/路障) directly from
    /// <see cref="MoveArrowManager"/>, <see cref="RoadLineManager"/>, and protocol-bound <see cref="ActiveMovePrompt"/>.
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
        private static readonly FieldInfo CharacterMoveField =
            typeof(Character).GetField("move", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo CharacterMovePathQueueField =
            typeof(CharacterMove).GetField("pathQueue", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo CharacterMoveNextStandLandField =
            typeof(CharacterMove).GetField("nextStandLand", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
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
        private static ulong _cachedSearchFingerprint;
        private static RoadLineData _cachedFirstSearchRef;
        private static RoadLineData _cachedLastSearchRef;
        private static long _cachedTileStopRevision = -1;
        private static int _cachedActorBornLandId = -1;
        private static bool _cachedActorIgnoresRoadblocks;
        private static ActiveMovePromptKind _cachedPromptKind;
        private static bool _cachedIsTeammate;
        private static LandingCandidateSpec[] _cachedSpecResult = Array.Empty<LandingCandidateSpec>();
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

        internal static void ClearResolvedCacheForMidWalk()
        {
            ClearResolvedCacheOnly();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ReadCharacterMoveSnapshotNoInline(
            Character ch,
            out int pathQueueCount,
            out int standLandId,
            out int nextStandLandId,
            out int fromLandId)
        {
            pathQueueCount = 0;
            standLandId = -1;
            nextStandLandId = -1;
            fromLandId = -1;
            if (ch == null || !UnityObject.IsAlive(ch)) return false;

            var standLand = ch.standLand;
            if (standLand != null && UnityObject.IsAlive(standLand))
                standLandId = standLand.Id;
            fromLandId = ch.fromLandId;

            var move = CharacterMoveField != null ? CharacterMoveField.GetValue(ch) as CharacterMove : null;
            if (move != null)
            {
                if (CharacterMovePathQueueField != null &&
                    CharacterMovePathQueueField.GetValue(move) is Queue<int> q)
                {
                    pathQueueCount = q.Count;
                }
                if (CharacterMoveNextStandLandField != null &&
                    CharacterMoveNextStandLandField.GetValue(move) is UnitLand nextLand &&
                    nextLand != null && UnityObject.IsAlive(nextLand))
                {
                    nextStandLandId = nextLand.Id;
                }
            }
            return true;
        }

        internal static bool IsCharacterActivelyMoving(Character ch)
        {
            try
            {
                if (!ReadCharacterMoveSnapshotNoInline(
                        ch, out int pathQueueCount, out int standLandId, out int nextStandLandId, out int fromLandId))
                    return false;
                return MidWalkLandingGuard.IsCharacterMovingState(
                    pathQueueCount, standLandId, nextStandLandId, fromLandId);
            }
            catch
            {
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ReadCurrentTurnHeroMoveStateNoInline(
            BattleLogic battle,
            out long curHeroId,
            out int visualStandLandId,
            out int visualFromLandId,
            out bool isVisuallyMoving)
        {
            curHeroId = 0L;
            visualStandLandId = -1;
            visualFromLandId = -1;
            isVisuallyMoving = false;
            if (battle == null) return false;
            long curPlayerId = battle.curPlayerId;
            if (curPlayerId <= 0) return false;
            // Keep the actor identity through camera switches even when the visual object is not bound.
            curHeroId = curPlayerId;
            var curPd = battle.GetCurrentPlayer();
            if (curPd == null) return false;
            if (curPd.characterType != CharacterType.Hero)
            {
                curHeroId = 0L;
                return false;
            }
            var liveChar = curPd.CharacterInst;
            if (liveChar == null || !UnityObject.IsAlive(liveChar) || liveChar.player == null || liveChar.player.Id != curPlayerId)
                return false;
            if (!ReadCharacterMoveSnapshotNoInline(
                    liveChar, out int pathQueueCount, out int standLandId, out int nextStandLandId, out int fromLandId))
                return false;
            visualStandLandId = standLandId;
            visualFromLandId = fromLandId;
            isVisuallyMoving = MidWalkLandingGuard.IsCharacterMovingState(
                pathQueueCount, standLandId, nextStandLandId, fromLandId);
            return true;
        }

        internal static bool TryReadCurrentTurnHeroMoveState(
            BattleLogic battle,
            out long curHeroId,
            out int visualStandLandId,
            out int visualFromLandId,
            out bool isVisuallyMoving)
        {
            curHeroId = 0L;
            try
            {
                return ReadCurrentTurnHeroMoveStateNoInline(
                    battle, out curHeroId, out visualStandLandId, out visualFromLandId, out isVisuallyMoving);
            }
            catch
            {
                visualStandLandId = -1;
                visualFromLandId = -1;
                isVisuallyMoving = false;
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool CollectLegalFirstEdgesByLandIdNoInline(
            BoardGraph board,
            int originId,
            int fromId,
            bool forceDir)
        {
            if (SimpleSingletonProvider<LandManager>.hasInstance)
            {
                var lm = SimpleSingletonProvider<LandManager>.inst;
                var originLand = lm != null ? lm.GetLandById(originId) : null;
                if (originLand != null && UnityObject.IsAlive(originLand))
                {
                    var legal = originLand.CanSelectedLandId(forceDir ? -1 : fromId);
                    if (legal != null && legal.Count > 0)
                    {
                        for (int i = 0; i < legal.Count; i++)
                        {
                            int endId = legal[i];
                            if (board.IsValidNeighbor(originId, endId) && !_firstEdgesScratch.Contains(endId))
                                _firstEdgesScratch.Add(endId);
                        }
                    }
                }
            }
            if (_firstEdgesScratch.Count == 0)
            {
                var fallback = forceDir ? board.GetValidNeighbors(originId) : board.GetForwardNeighbors(originId, fromId);
                for (int i = 0; i < fallback.Count; i++)
                {
                    if (!_firstEdgesScratch.Contains(fallback[i])) _firstEdgesScratch.Add(fallback[i]);
                }
            }
            return _firstEdgesScratch.Count > 0;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ResolveMidWalkActorMetaNoInline(
            BattleLogic battle,
            long localPlayerId,
            IReadOnlyList<TrackedPlayer> players,
            BoardGraph board,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            out long curPlayerId,
            out bool isLocalActor,
            out Character liveChar,
            out string actorLabel,
            out int actorBornLandId,
            out bool actorIgnoresRoadblocks)
        {
            curPlayerId = 0L;
            isLocalActor = false;
            liveChar = null;
            actorLabel = string.Empty;
            actorBornLandId = -1;
            actorIgnoresRoadblocks = false;

            curPlayerId = battle.curPlayerId;
            if (curPlayerId <= 0) return false;

            isLocalActor = localPlayerId > 0 && curPlayerId == localPlayerId;
            if (isLocalActor && SimpleSingletonProvider<GameLogicManager>.hasInstance)
            {
                var gm = SimpleSingletonProvider<GameLogicManager>.inst;
                if (gm != null && gm.account != null && !gm.account.IsSelf(localPlayerId))
                    isLocalActor = false;
            }

            TrackedPlayer actorPlayer = FindTrackedPlayer(players, curPlayerId);
            if (!isLocalActor && (actorPlayer == null || !actorPlayer.IsAlive || actorPlayer.IsConfirmedAbsent || actorPlayer.IsPresenceQuarantined))
                return false;

            actorBornLandId = actorPlayer != null ? actorPlayer.BornLandId : -1;
            actorIgnoresRoadblocks = actorPlayer != null && actorPlayer.IgnoresRoadblocks;
            actorLabel = actorPlayer != null
                ? (!string.IsNullOrEmpty(actorPlayer.SeatTag) ? actorPlayer.SeatTag : actorPlayer.Name)
                : string.Empty;

            var curPd = battle.GetCurrentPlayer();
            liveChar = curPd != null ? curPd.CharacterInst : null;
            if (liveChar == null || !UnityObject.IsAlive(liveChar) || liveChar.player == null || liveChar.player.Id != curPlayerId)
                return false;

            if (actorBornLandId < 0)
                actorBornLandId = ResolveValidatedBornLandId(curPd, curPd.player, board, tileStops);
            return true;
        }

        /// <summary>
        /// While the current hero is physically mid-walk toward an upcoming fork (<c>5027</c>) or
        /// special stop (<c>5077</c>), computes the exact landing choice candidates directly from the
        /// protocol-known arrival origin and incoming edge (<paramref name="protocolNodeId"/>,
        /// <paramref name="protocolFromNodeId"/>, <paramref name="protocolRemainingSteps"/>) so threat
        /// cards remain visible and rock-solid on their true destinations without jumping along
        /// intermediate walked tiles.
        /// </summary>
        internal static bool TryReadMidWalkProtocolChoice(
            BoardGraph board,
            BattleLogic battle,
            long localPlayerId,
            IReadOnlyList<TrackedPlayer> players,
            ActiveMovePrompt activePrompt,
            int currentLayoutGen,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            long tileStopRevision,
            int visualStandId,
            int visualFromLandId,
            int protocolRemainingSteps,
            int protocolNodeId,
            int protocolFromNodeId,
            ActiveLandingChoice outChoice,
            out bool hasActiveTeammatePrompt, bool awaitingPrompt = false)
        {
            const ulong MidWalkProtocolFingerprint = 0x4D494457414C4B50UL;
            hasActiveTeammatePrompt = false;
            if (outChoice == null) return false;
            outChoice.Clear();
            if (board == null || battle == null)
            {
                ClearResolvedCacheOnly();
                return false;
            }

            try
            {
                if (!ResolveMidWalkActorMetaNoInline(
                        battle, localPlayerId, players, board, tileStops,
                        out long curPlayerId, out bool isLocalActor, out var liveChar,
                        out string actorLabel, out int actorBornLandId, out bool actorIgnoresRoadblocks))
                {
                    ClearResolvedCacheOnly();
                    return false;
                }

                bool hasMatchingPrompt = activePrompt.IsActive &&
                                         activePrompt.ActorPlayerId == curPlayerId &&
                                         activePrompt.LayoutGeneration == currentLayoutGen;
                hasActiveTeammatePrompt = !isLocalActor && (hasMatchingPrompt || awaitingPrompt);
                if (!hasMatchingPrompt && !awaitingPrompt)
                {
                    ClearResolvedCacheOnly();
                    return false;
                }

                if (activePrompt.Kind == ActiveMovePromptKind.StopOrContinue ||
                    (awaitingPrompt && LandingChoiceResolver.IsOptionalStop(tileStops, protocolNodeId, actorBornLandId)))
                {
                    int stopOriginId = (protocolNodeId >= 0 && board.Contains(protocolNodeId)) ? protocolNodeId : -1;
                    if (stopOriginId < 0)
                    {
                        ClearResolvedCacheOnly();
                        return false;
                    }
                    int effectiveStopSteps = (protocolRemainingSteps > 0 && protocolRemainingSteps <= 40)
                        ? protocolRemainingSteps
                        : 0;
                    _firstEdgesScratch.Clear();
                    if (effectiveStopSteps > 0 &&
                        MidWalkLandingGuard.TryResolveMidWalkProtocolOrigin(
                            board, visualStandId, visualFromLandId, forceDir: false,
                            protocolNodeId, protocolFromNodeId,
                            out int resolvedStopOrigin, out int resolvedStopFrom) &&
                        resolvedStopOrigin == stopOriginId)
                    {
                        CollectLegalFirstEdgesByLandIdNoInline(board, stopOriginId, resolvedStopFrom, forceDir: false);
                        _firstEdgesScratch.Sort();
                    }
                    else
                    {
                        // Preserve guaranteed CurrentStopPrompt (Stay) even when remaining budget or incoming edge is unavailable.
                        effectiveStopSteps = 0;
                    }
                    if (MatchesResolvedCache(
                        board, liveChar, stopOriginId, effectiveStopSteps, activePrompt.ActionSn, _firstEdgesScratch,
                        0, MidWalkProtocolFingerprint, null, null, tileStopRevision, actorBornLandId,
                        actorIgnoresRoadblocks, ActiveMovePromptKind.StopOrContinue, !isLocalActor))
                    {
                        if (_cachedWasRejected || _cachedSpecResult.Length == 0) return false;
                        PopulateChoice(outChoice, curPlayerId, !isLocalActor, actorLabel, _cachedSpecResult);
                        return true;
                    }
                    var resolvedStop = LandingChoiceResolver.ResolveStopPromptCandidates(
                        board, stopOriginId, effectiveStopSteps, _firstEdgesScratch, tileStops, actorBornLandId, actorIgnoresRoadblocks);
                    if (resolvedStop.Count == 0)
                    {
                        CacheChoiceResult(
                            board, liveChar, stopOriginId, effectiveStopSteps, activePrompt.ActionSn, _firstEdgesScratch,
                            0, MidWalkProtocolFingerprint, null, null, tileStopRevision, actorBornLandId,
                            actorIgnoresRoadblocks, ActiveMovePromptKind.StopOrContinue, !isLocalActor,
                            Array.Empty<LandingCandidateSpec>(), rejected: true);
                        return false;
                    }
                    var stopArr = resolvedStop.ToArray();
                    CacheChoiceResult(
                        board, liveChar, stopOriginId, effectiveStopSteps, activePrompt.ActionSn, _firstEdgesScratch,
                        0, MidWalkProtocolFingerprint, null, null, tileStopRevision, actorBornLandId,
                        actorIgnoresRoadblocks, ActiveMovePromptKind.StopOrContinue, !isLocalActor,
                        stopArr, rejected: false);
                    PopulateChoice(outChoice, curPlayerId, !isLocalActor, actorLabel, stopArr);
                    return true;
                }

                bool forceDir = activePrompt.Kind == ActiveMovePromptKind.Move && activePrompt.ForceDir;
                if (!MidWalkLandingGuard.TryResolveMidWalkProtocolOrigin(
                        board, visualStandId, visualFromLandId, forceDir,
                        protocolNodeId, protocolFromNodeId,
                        out int originId, out int originFromId))
                {
                    ClearResolvedCacheOnly();
                    return false;
                }

                if (awaitingPrompt || activePrompt.Kind == ActiveMovePromptKind.Move)
                {
                    if ((!awaitingPrompt && activePrompt.ActionSn <= 0) || protocolRemainingSteps <= 0 || protocolRemainingSteps > 40)
                    {
                        ClearResolvedCacheOnly();
                        return false;
                    }
                    _firstEdgesScratch.Clear();
                    if (!CollectLegalFirstEdgesByLandIdNoInline(board, originId, originFromId, activePrompt.ForceDir))
                    {
                        ClearResolvedCacheOnly();
                        return false;
                    }
                    _firstEdgesScratch.Sort();

                    if (MatchesResolvedCache(
                        board, liveChar, originId, protocolRemainingSteps, activePrompt.ActionSn, _firstEdgesScratch,
                        0, MidWalkProtocolFingerprint, null, null, tileStopRevision, actorBornLandId,
                        actorIgnoresRoadblocks, ActiveMovePromptKind.Move, !isLocalActor))
                    {
                        if (_cachedWasRejected || _cachedSpecResult.Length == 0) return false;
                        PopulateChoice(outChoice, curPlayerId, !isLocalActor, actorLabel, _cachedSpecResult);
                        return true;
                    }
                    var resolvedMove = LandingChoiceResolver.ResolveTeammateMoveCandidates(
                        board, originId, protocolRemainingSteps, _firstEdgesScratch, tileStops, actorBornLandId, actorIgnoresRoadblocks);
                    if (resolvedMove.Count == 0)
                    {
                        CacheChoiceResult(
                            board, liveChar, originId, protocolRemainingSteps, activePrompt.ActionSn, _firstEdgesScratch,
                            0, MidWalkProtocolFingerprint, null, null, tileStopRevision, actorBornLandId,
                            actorIgnoresRoadblocks, ActiveMovePromptKind.Move, !isLocalActor,
                            Array.Empty<LandingCandidateSpec>(), rejected: true);
                        return false;
                    }
                    var moveArr = resolvedMove.ToArray();
                    CacheChoiceResult(
                        board, liveChar, originId, protocolRemainingSteps, activePrompt.ActionSn, _firstEdgesScratch,
                        0, MidWalkProtocolFingerprint, null, null, tileStopRevision, actorBornLandId,
                        actorIgnoresRoadblocks, ActiveMovePromptKind.Move, !isLocalActor,
                        moveArr, rejected: false);
                    PopulateChoice(outChoice, curPlayerId, !isLocalActor, actorLabel, moveArr);
                    return true;
                }

                ClearResolvedCacheOnly();
                return false;
            }
            catch
            {
                ClearResolvedCacheOnly();
                outChoice.Clear();
                return false;
            }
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
            _cachedSearchFingerprint = 0UL;
            _cachedFirstSearchRef = null;
            _cachedLastSearchRef = null;
            _cachedTileStopRevision = -1;
            _cachedActorBornLandId = -1;
            _cachedActorIgnoresRoadblocks = false;
            _cachedPromptKind = ActiveMovePromptKind.None;
            _cachedIsTeammate = false;
            _cachedSpecResult = Array.Empty<LandingCandidateSpec>();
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
            var choice = new ActiveLandingChoice();
            if (!TryReadActiveLandingChoice(board, battle, localPlayerId, null, default, 0, null, 0L, choice))
                return false;
            if (choice.IsTeammate) return false;
            for (int i = 0; i < choice.CandidateSpecs.Count; i++)
                outLandIds.Add(choice.CandidateSpecs[i].LandId);
            return outLandIds.Count > 0;
        }

        public static bool TryReadActiveLandingChoice(
            BoardGraph board,
            BattleLogic battle,
            long localPlayerId,
            IReadOnlyList<TrackedPlayer> players,
            ActiveMovePrompt activePrompt,
            int currentLayoutGen,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            long tileStopRevision,
            ActiveLandingChoice outChoice)
        {
            return TryReadActiveLandingChoice(
                board,
                battle,
                localPlayerId,
                players,
                activePrompt,
                currentLayoutGen,
                tileStops,
                tileStopRevision,
                outChoice,
                protocolRemainingSteps: -1,
                out _);
        }

        public static bool TryReadActiveLandingChoice(
            BoardGraph board,
            BattleLogic battle,
            long localPlayerId,
            IReadOnlyList<TrackedPlayer> players,
            ActiveMovePrompt activePrompt,
            int currentLayoutGen,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            long tileStopRevision,
            ActiveLandingChoice outChoice,
            int protocolRemainingSteps,
            out bool hasActiveTeammatePrompt,
            int protocolNodeId = -1,
            int protocolFromNodeId = -1)
        {
            hasActiveTeammatePrompt = false;
            if (outChoice == null) return false;
            outChoice.Clear();
            if (board == null || battle == null)
            {
                ClearCache();
                return false;
            }

            try
            {
                long curPlayerId = battle.curPlayerId;
                if (curPlayerId <= 0)
                {
                    if (SimpleSingletonProvider<RoadLineManager>.hasInstance)
                        RecordClosedSelectionSearch(SimpleSingletonProvider<RoadLineManager>.inst);
                    ClearResolvedCacheOnly();
                    return false;
                }

                bool isLocalActor = localPlayerId > 0 && curPlayerId == localPlayerId;
                if (isLocalActor && SimpleSingletonProvider<GameLogicManager>.hasInstance)
                {
                    var gm = SimpleSingletonProvider<GameLogicManager>.inst;
                    if (gm != null && gm.account != null && !gm.account.IsSelf(localPlayerId))
                    {
                        isLocalActor = false;
                    }
                }

                TrackedPlayer actorPlayer = FindTrackedPlayer(players, curPlayerId);
                if (!isLocalActor && (actorPlayer == null || !actorPlayer.IsAlive || actorPlayer.IsConfirmedAbsent || actorPlayer.IsPresenceQuarantined))
                {
                    // Must be a tracked living hero to show teammate hints (never a monster!).
                    if (SimpleSingletonProvider<RoadLineManager>.hasInstance)
                        RecordClosedSelectionSearch(SimpleSingletonProvider<RoadLineManager>.inst);
                    ClearResolvedCacheOnly();
                    return false;
                }

                // A confirmed teammate prompt remains active even when the live character,
                // road search or remaining steps are unavailable this frame.
                bool hasMatchingPrompt = activePrompt.IsActive &&
                                         activePrompt.ActorPlayerId == curPlayerId &&
                                         activePrompt.LayoutGeneration == currentLayoutGen;
                hasActiveTeammatePrompt = !isLocalActor && hasMatchingPrompt;

                int actorBornLandId = actorPlayer != null ? actorPlayer.BornLandId : -1;
                bool actorIgnoresRoadblocks = actorPlayer != null && actorPlayer.IgnoresRoadblocks;
                string actorLabel = actorPlayer != null
                    ? (!string.IsNullOrEmpty(actorPlayer.SeatTag) ? actorPlayer.SeatTag : actorPlayer.Name)
                    : string.Empty;

                var curPd = battle.GetCurrentPlayer();
                var liveChar = curPd != null ? curPd.CharacterInst : null;
                if (liveChar == null || !UnityObject.IsAlive(liveChar) || liveChar.player == null || liveChar.player.Id != curPlayerId)
                {
                    ClearResolvedCacheOnly();
                    return false;
                }
                if (IsCharacterActivelyMoving(liveChar))
                {
                    ClearResolvedCacheOnly();
                    return false;
                }
                if (actorBornLandId < 0)
                {
                    actorBornLandId = ResolveValidatedBornLandId(curPd, curPd.player, board, tileStops);
                }

                // Branch B: Active StopOrContinue (5077) prompt for local OR teammate (Codex #1, #9).
                if (hasMatchingPrompt && activePrompt.Kind == ActiveMovePromptKind.StopOrContinue)
                {
                    return TryReadStopOrContinueChoice(
                        board, liveChar, curPlayerId, !isLocalActor, actorLabel,
                        activePrompt.ActionSn, tileStops, tileStopRevision,
                        actorBornLandId, actorIgnoresRoadblocks, protocolRemainingSteps, protocolNodeId, protocolFromNodeId, outChoice);
                }

                bool localSelectDir = isLocalActor &&
                                      SimpleSingletonProvider<MoveArrowManager>.hasInstance &&
                                      SimpleSingletonProvider<MoveArrowManager>.inst != null &&
                                      SimpleSingletonProvider<MoveArrowManager>.inst.IsSelectDir();
                bool teammateMovePrompt = hasActiveTeammatePrompt && activePrompt.Kind == ActiveMovePromptKind.Move;

                if (!localSelectDir && !teammateMovePrompt)
                {
                    if (SimpleSingletonProvider<RoadLineManager>.hasInstance)
                        RecordClosedSelectionSearch(SimpleSingletonProvider<RoadLineManager>.inst);
                    ClearResolvedCacheOnly();
                    return false;
                }

                // Codex #9: For teammate 5027 prompts, enter graph fallback BEFORE RoadLineManager presence,
                // running-character identity, or search-path bailouts whenever RoadLineManager is not actively
                // holding a fresh path search for that teammate!
                RoadLineManager roadMgr = SimpleSingletonProvider<RoadLineManager>.hasInstance
                    ? SimpleSingletonProvider<RoadLineManager>.inst
                    : null;
                Character runningChar = (roadMgr != null && RoadRunningCharField != null)
                    ? RoadRunningCharField.GetValue(roadMgr) as Character
                    : null;
                List<RoadLineData> searchPaths = (roadMgr != null && ReferenceEquals(runningChar, liveChar) && RoadSearchPossiblePathsField != null)
                    ? RoadSearchPossiblePathsField.GetValue(roadMgr) as List<RoadLineData>
                    : null;

                if (teammateMovePrompt &&
                    (roadMgr == null || !ReferenceEquals(runningChar, liveChar) || searchPaths == null || searchPaths.Count == 0 ||
                     runningChar.canStep <= 0 || (protocolRemainingSteps > 0 && runningChar.canStep != protocolRemainingSteps)))
                {
                    return TryReadTeammateMoveGraphFallback(
                        board, liveChar, curPlayerId, actorLabel,
                        activePrompt, tileStops, tileStopRevision,
                        actorBornLandId, actorIgnoresRoadblocks, protocolRemainingSteps, protocolNodeId, protocolFromNodeId, outChoice);
                }

                if (roadMgr == null || !ReferenceEquals(runningChar, liveChar)) { ClearResolvedCacheOnly(); return false; }

                int canStep = runningChar.canStep;
                if (canStep <= 0) { ClearResolvedCacheOnly(); return false; }

                var standLand = runningChar.standLand;
                int standId = (standLand != null && UnityObject.IsAlive(standLand)) ? standLand.Id : -1;
                if (!ValidatePromptOrigin(board, standId, teammateMovePrompt, protocolRemainingSteps, protocolNodeId))
                    return false;

                _firstEdgesScratch.Clear();
                long choiceActionSn = 0;
                bool hasBoundActionSn = false;

                if (localSelectDir)
                {
                    var arrowMgr = SimpleSingletonProvider<MoveArrowManager>.inst;
                    if (!CollectLocalArrowFirstEdges(board, arrowMgr, standLand, runningChar, standId, out choiceActionSn))
                    {
                        ClearResolvedCacheOnly();
                        return false;
                    }
                    hasBoundActionSn = choiceActionSn > 0;
                }
                else
                {
                    // Teammate Move (5027): validate legal exits from CanSelectedLandId(ForceDir ? -1 : fromLandId) (Codex #1).
                    // R2-19: On same-tile loop arrivals where visual fromLandId is stale, prefer valid protocolFromNodeId.
                    choiceActionSn = activePrompt.ActionSn;
                    hasBoundActionSn = choiceActionSn > 0;
                    bool useProtoFrom = !activePrompt.ForceDir &&
                        protocolNodeId == standId &&
                        protocolFromNodeId >= 0 &&
                        protocolFromNodeId != standId &&
                        board.IsValidNeighbor(protocolFromNodeId, standId);
                    bool gotEdges = useProtoFrom
                        ? CollectLegalFirstEdgesByLandIdNoInline(board, standId, protocolFromNodeId, forceDir: false)
                        : CollectLegalFirstEdgesForMove(board, standLand, runningChar, standId, activePrompt.ForceDir);
                    if (!hasBoundActionSn || !gotEdges)
                    {
                        ClearResolvedCacheOnly();
                        return false;
                    }
                }
                _firstEdgesScratch.Sort();

                if (searchPaths == null || searchPaths.Count == 0)
                {
                    ClearResolvedCacheOnly();
                    return false;
                }

                int searchCount = searchPaths.Count;
                var firstRef = searchPaths[0];
                var lastRef = searchPaths[searchCount - 1];
                ulong searchFp = ComputeSearchPathsFingerprint(searchPaths);

                if (!_generationGuard.IsSearchFreshForChoice(
                    choiceActionSn,
                    hasBoundActionSn,
                    firstRef,
                    lastRef,
                    IsDestroyedPriorGeneration(roadMgr),
                    HasLiveRoadVisuals(roadMgr)))
                {
                    if (teammateMovePrompt)
                    {
                        return TryReadTeammateMoveGraphFallback(
                            board, liveChar, curPlayerId, actorLabel,
                            activePrompt, tileStops, tileStopRevision,
                            actorBornLandId, actorIgnoresRoadblocks, protocolRemainingSteps, protocolNodeId, protocolFromNodeId, outChoice);
                    }
                    ClearResolvedCacheOnly();
                    return false;
                }

                if (MatchesResolvedCache(
                    board, runningChar, standId, canStep, choiceActionSn, _firstEdgesScratch,
                    searchCount, searchFp, firstRef, lastRef, tileStopRevision, actorBornLandId,
                    actorIgnoresRoadblocks, ActiveMovePromptKind.Move, !isLocalActor))
                {
                    if (_cachedWasRejected || _cachedSpecResult.Length == 0) return false;
                    PopulateChoice(outChoice, curPlayerId, !isLocalActor, actorLabel, _cachedSpecResult);
                    return true;
                }

                var leafPaths = new List<IReadOnlyList<int>>(searchCount);
                var partialPaths = new List<IReadOnlyList<int>>(searchCount);
                for (int i = 0; i < searchCount; i++)
                {
                    var node = searchPaths[i];
                    if (node == null) continue;
                    var fullPath = ReconstructFullPath(node, out bool chainInvalid);
                    if (chainInvalid)
                    {
                        CacheChoiceResult(
                            board, runningChar, standId, canStep, choiceActionSn, _firstEdgesScratch,
                            searchCount, searchFp, firstRef, lastRef, tileStopRevision, actorBornLandId,
                            actorIgnoresRoadblocks, ActiveMovePromptKind.Move, !isLocalActor,
                            Array.Empty<LandingCandidateSpec>(), rejected: true);
                        return false;
                    }
                    if (fullPath != null && fullPath.Count >= 2)
                    {
                        if (node.Step == 0) leafPaths.Add(fullPath);
                        else partialPaths.Add(fullPath);
                    }
                }

                var resolved = LandingChoiceResolver.ResolveCandidatesWithSpecialStops(
                    board,
                    standId,
                    canStep,
                    _firstEdgesScratch,
                    leafPaths,
                    partialPaths,
                    tileStops,
                    actorBornLandId,
                    actorIgnoresRoadblocks,
                    out bool mismatchedGen);

                if (mismatchedGen || resolved.Count == 0)
                {
                    CacheChoiceResult(
                        board, runningChar, standId, canStep, choiceActionSn, _firstEdgesScratch,
                        searchCount, searchFp, firstRef, lastRef, tileStopRevision, actorBornLandId,
                        actorIgnoresRoadblocks, ActiveMovePromptKind.Move, !isLocalActor,
                        Array.Empty<LandingCandidateSpec>(), rejected: true);
                    return false;
                }

                _generationGuard.CommitVerifiedChoice(choiceActionSn, hasBoundActionSn, firstRef, lastRef);
                var arr = resolved.ToArray();
                CacheChoiceResult(
                    board, runningChar, standId, canStep, choiceActionSn, _firstEdgesScratch,
                    searchCount, searchFp, firstRef, lastRef, tileStopRevision, actorBornLandId,
                    actorIgnoresRoadblocks, ActiveMovePromptKind.Move, !isLocalActor,
                    arr, rejected: false);
                PopulateChoice(outChoice, curPlayerId, !isLocalActor, actorLabel, arr);
                return true;
            }
            catch
            {
                ClearResolvedCacheOnly();
                outChoice.Clear();
                return false;
            }
        }

        // Validate before reading either a cached road search or a resolved choice.
        internal static bool ValidatePromptOrigin(BoardGraph board, int standId, bool isTeammate,
            int protocolRemainingSteps, int protocolNodeId)
        {
            if (board.Contains(standId) && (!isTeammate ||
                IsProtocolOriginConsistentWithVisual(board, standId, protocolRemainingSteps, protocolNodeId)))
                return true;
            ClearResolvedCacheOnly();
            return false;
        }

        internal static bool IsProtocolOriginConsistentWithVisual(
            BoardGraph board,
            int visualStandId,
            int protocolRemainingSteps,
            int protocolNodeId)
        {
            if (protocolRemainingSteps <= 0 || protocolNodeId < 0 || board == null || !board.Contains(protocolNodeId))
                return true;
            return protocolNodeId == visualStandId;
        }

        private static bool TryReadTeammateMoveGraphFallback(
            BoardGraph board,
            Character liveChar,
            long actorPlayerId,
            string actorLabel,
            ActiveMovePrompt activePrompt,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            long tileStopRevision,
            int actorBornLandId,
            bool actorIgnoresRoadblocks,
            int protocolRemainingSteps,
            int protocolNodeId,
            int protocolFromNodeId,
            ActiveLandingChoice outChoice)
        {
            const ulong TeammateGraphFallbackFingerprint = 0x5445414D47524150UL;
            long choiceActionSn = activePrompt.ActionSn;
            if (choiceActionSn <= 0) { ClearResolvedCacheOnly(); return false; }

            var standLand = liveChar.standLand;
            int standId = (standLand != null && UnityObject.IsAlive(standLand)) ? standLand.Id : -1;
            if (!ValidatePromptOrigin(board, standId, true, protocolRemainingSteps, protocolNodeId))
                return false;
            int effCanStep = protocolRemainingSteps > 0 ? protocolRemainingSteps : liveChar.canStep;
            if (effCanStep <= 0 || effCanStep > 40) { ClearResolvedCacheOnly(); return false; }

            _firstEdgesScratch.Clear();
            // R2-19: On same-tile loop arrivals (protocolNodeId == standId) where visual fromLandId is still stale,
            // prefer the protocol incoming edge (protocolFromNodeId) when it is a valid neighbor of standId!
            bool useProtocolPredecessor = !activePrompt.ForceDir &&
                protocolNodeId == standId &&
                protocolFromNodeId >= 0 &&
                protocolFromNodeId != standId &&
                board.IsValidNeighbor(protocolFromNodeId, standId);
            bool collectedEdges = useProtocolPredecessor
                ? CollectLegalFirstEdgesByLandIdNoInline(board, standId, protocolFromNodeId, forceDir: false)
                : CollectLegalFirstEdgesForMove(board, standLand, liveChar, standId, activePrompt.ForceDir);
            if (!collectedEdges)
            {
                ClearResolvedCacheOnly();
                return false;
            }
            _firstEdgesScratch.Sort();

            if (MatchesResolvedCache(
                board, liveChar, standId, effCanStep, choiceActionSn, _firstEdgesScratch,
                0, TeammateGraphFallbackFingerprint, null, null, tileStopRevision, actorBornLandId,
                actorIgnoresRoadblocks, ActiveMovePromptKind.Move, isTeammate: true))
            {
                if (_cachedWasRejected || _cachedSpecResult.Length == 0) return false;
                PopulateChoice(outChoice, actorPlayerId, isTeammate: true, actorLabel, _cachedSpecResult);
                return true;
            }

            var resolved = LandingChoiceResolver.ResolveTeammateMoveCandidates(
                board, standId, effCanStep, _firstEdgesScratch, tileStops, actorBornLandId, actorIgnoresRoadblocks);
            if (resolved.Count == 0)
            {
                CacheChoiceResult(
                    board, liveChar, standId, effCanStep, choiceActionSn, _firstEdgesScratch,
                    0, TeammateGraphFallbackFingerprint, null, null, tileStopRevision, actorBornLandId,
                    actorIgnoresRoadblocks, ActiveMovePromptKind.Move, isTeammate: true,
                    Array.Empty<LandingCandidateSpec>(), rejected: true);
                return false;
            }

            var arr = resolved.ToArray();
            CacheChoiceResult(
                board, liveChar, standId, effCanStep, choiceActionSn, _firstEdgesScratch,
                0, TeammateGraphFallbackFingerprint, null, null, tileStopRevision, actorBornLandId,
                actorIgnoresRoadblocks, ActiveMovePromptKind.Move, isTeammate: true,
                arr, rejected: false);
            PopulateChoice(outChoice, actorPlayerId, isTeammate: true, actorLabel, arr);
            return true;
        }

        private static bool TryReadStopOrContinueChoice(
            BoardGraph board,
            Character liveChar,
            long actorPlayerId,
            bool isTeammate,
            string actorLabel,
            long promptSn,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            long tileStopRevision,
            int actorBornLandId,
            bool actorIgnoresRoadblocks,
            int protocolRemainingSteps,
            int protocolNodeId,
            int protocolFromNodeId,
            ActiveLandingChoice outChoice)
        {
            var standLand = liveChar.standLand;
            int standId = (standLand != null && UnityObject.IsAlive(standLand)) ? standLand.Id : -1;
            if (!ValidatePromptOrigin(board, standId, isTeammate, protocolRemainingSteps, protocolNodeId))
                return false;

            bool matchingArrival = protocolNodeId == standId;
            int canStep = matchingArrival && protocolRemainingSteps > 0 ? protocolRemainingSteps : liveChar.canStep;
            _firstEdgesScratch.Clear();
            if (canStep > 0)
            {
                if (matchingArrival && protocolFromNodeId != standId && board.IsValidNeighbor(protocolFromNodeId, standId))
                    CollectLegalFirstEdgesByLandIdNoInline(board, standId, protocolFromNodeId, forceDir: false);
                else
                    CollectLegalFirstEdgesForMove(board, standLand, liveChar, standId, forceDir: false);
                _firstEdgesScratch.Sort();
            }

            if (MatchesResolvedCache(
                board, liveChar, standId, canStep, promptSn, _firstEdgesScratch,
                0, 0UL, null, null, tileStopRevision, actorBornLandId,
                actorIgnoresRoadblocks, ActiveMovePromptKind.StopOrContinue, isTeammate))
            {
                if (_cachedWasRejected || _cachedSpecResult.Length == 0) return false;
                PopulateChoice(outChoice, actorPlayerId, isTeammate, actorLabel, _cachedSpecResult);
                return true;
            }

            var resolved = LandingChoiceResolver.ResolveStopPromptCandidates(
                board, standId, canStep, _firstEdgesScratch, tileStops, actorBornLandId, actorIgnoresRoadblocks);
            if (resolved.Count == 0) return false;

            var arr = resolved.ToArray();
            CacheChoiceResult(
                board, liveChar, standId, canStep, promptSn, _firstEdgesScratch,
                0, 0UL, null, null, tileStopRevision, actorBornLandId,
                actorIgnoresRoadblocks, ActiveMovePromptKind.StopOrContinue, isTeammate,
                arr, rejected: false);
            PopulateChoice(outChoice, actorPlayerId, isTeammate, actorLabel, arr);
            return true;
        }

        private static bool CollectLocalArrowFirstEdges(
            BoardGraph board,
            MoveArrowManager arrowMgr,
            UnitLand standLand,
            Character runningChar,
            int standId,
            out long arrowActionSn)
        {
            arrowActionSn = 0;
            bool hasConsistentActionSn = true;
            bool sawAnyActionSn = false;
            var pool = arrowMgr != null ? arrowMgr.ArrowPool : null;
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
                            if (!sawAnyActionSn) { sawAnyActionSn = true; arrowActionSn = sn; }
                            else if (arrowActionSn != sn) hasConsistentActionSn = false;
                        }
                        else
                        {
                            hasConsistentActionSn = false;
                        }
                    }
                }
            }
            if (_firstEdgesScratch.Count < 2 || !sawAnyActionSn || !hasConsistentActionSn || arrowActionSn <= 0)
                return false;

            try
            {
                var expectedNormal = standLand.CanSelectedLandId(runningChar.fromLandId);
                if (expectedNormal != null)
                {
                    for (int ei = 0; ei < expectedNormal.Count; ei++)
                    {
                        int reqEnd = expectedNormal[ei];
                        if (board.IsValidNeighbor(standId, reqEnd) && !_firstEdgesScratch.Contains(reqEnd))
                            return false;
                    }
                }
            }
            catch { }
            return true;
        }

        private static bool CollectLegalFirstEdgesForMove(
            BoardGraph board,
            UnitLand standLand,
            Character ch,
            int standId,
            bool forceDir)
        {
            try
            {
                int fromId = forceDir ? -1 : ch.fromLandId;
                var legal = standLand != null ? standLand.CanSelectedLandId(fromId) : null;
                if (legal != null && legal.Count > 0)
                {
                    for (int i = 0; i < legal.Count; i++)
                    {
                        int endId = legal[i];
                        if (board.IsValidNeighbor(standId, endId) && !_firstEdgesScratch.Contains(endId))
                            _firstEdgesScratch.Add(endId);
                    }
                }
            }
            catch { }
            if (_firstEdgesScratch.Count == 0)
            {
                var fallback = forceDir ? board.GetValidNeighbors(standId) : board.GetForwardNeighbors(standId, ch.fromLandId);
                for (int i = 0; i < fallback.Count; i++)
                {
                    if (!_firstEdgesScratch.Contains(fallback[i])) _firstEdgesScratch.Add(fallback[i]);
                }
            }
            return _firstEdgesScratch.Count > 0;
        }

        private static TrackedPlayer FindTrackedPlayer(IReadOnlyList<TrackedPlayer> players, long playerId)
        {
            if (players == null || playerId <= 0) return null;
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p != null && p.PlayerId == playerId) return p;
            }
            return null;
        }

        private static void PopulateChoice(
            ActiveLandingChoice outChoice,
            long actorPlayerId,
            bool isTeammate,
            string actorLabel,
            LandingCandidateSpec[] specs)
        {
            outChoice.ActorPlayerId = actorPlayerId;
            outChoice.IsTeammate = isTeammate;
            outChoice.ActorDisplayLabel = actorLabel ?? string.Empty;
            outChoice.CandidateSpecs.Clear();
            for (int i = 0; i < specs.Length; i++) outChoice.CandidateSpecs.Add(specs[i]);
        }

        internal static int ResolveValidatedBornLandId(
            BattlePlayerData pd,
            RoomPlayer p,
            BoardGraph board,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            IReadOnlyDictionary<int, int> bornLandBySlot = null)
        {
            // R1-M6 + R2-M9 + R3-M6: Proto3 Hero.BeBornNodeId defaults to 0 on uninitialized messages, AND
            // BattlePlayerData.GetBornLandId() returns 0 on slot-lookup failure! Resolve explicit slot->Born node
            // ownership first (distinguishing valid tile 0 from lookup failure), then fall back safely to protoBorn.
            int protoBorn = -1;
            int playerSlot = -1;
            try
            {
                var rp = p ?? (pd != null ? pd.player : null);
                if (rp != null)
                {
                    playerSlot = rp.Slot;
                    if (rp.Hero != null) protoBorn = rp.Hero.BeBornNodeId;
                }
            }
            catch { }

            int bornTileCount = 0;
            if (tileStops != null && tileStops.Count > 0)
            {
                foreach (var kv in tileStops)
                {
                    if ((kv.Value & TileStopFlags.BornTile) != 0)
                        bornTileCount++;
                }
            }
            bool hasKnownBornTiles = bornTileCount > 0;

            bool IsValidBornTile(int id)
            {
                if (id < 0) return false;
                if (board != null && !board.Contains(id)) return false;
                if (hasKnownBornTiles)
                {
                    return tileStops.TryGetValue(id, out var fl) && (fl & TileStopFlags.BornTile) != 0;
                }
                return true;
            }

            // 1. Explicit slot-to-Born-node lookup (authoritative for BOTH tile 0 and positive tiles).
            bool checkedExplicitSlotTable = false;
            if (playerSlot >= 0)
            {
                if (bornLandBySlot != null && bornLandBySlot.Count > 0)
                {
                    checkedExplicitSlotTable = true;
                    if (bornLandBySlot.TryGetValue(playerSlot, out int mappedBorn) && IsValidBornTile(mappedBorn))
                        return mappedBorn;
                }
                else
                {
                    try
                    {
                        if (SimpleSingletonProvider<LandManager>.hasInstance &&
                            SimpleSingletonProvider<LandManager>.inst != null &&
                            SimpleSingletonProvider<LandManager>.inst.NodeDict != null &&
                            SimpleSingletonProvider<LandManager>.inst.NodeDict.Count > 0)
                        {
                            bool sawAnyBornNode = false;
                            foreach (var kv in SimpleSingletonProvider<LandManager>.inst.NodeDict)
                            {
                                var unit = kv.Value;
                                if (unit == null || unit.LandType != LandType.Born) continue;
                                sawAnyBornNode = true;
                                int serial = -1;
                                try
                                {
                                    var info = unit.GetNodeInfo();
                                    serial = info != null ? info.playerSerialNumber : unit.PlayerSerialNumber;
                                }
                                catch
                                {
                                    try { serial = unit.PlayerSerialNumber; } catch { }
                                }
                                if (serial == playerSlot && IsValidBornTile(kv.Key))
                                    return kv.Key;
                            }
                            if (sawAnyBornNode) checkedExplicitSlotTable = true;
                        }
                    }
                    catch { }
                }
            }

            // 2. If explicit slot table was NOT available, probe BattlePlayerData.GetBornLandId() ONLY for positive IDs
            //    (> 0 cannot be the game's failure sentinel 0!). NEVER accept liveBorn == 0 as valid ownership of tile 0!
            if (!checkedExplicitSlotTable && pd != null)
            {
                int liveBorn = -1;
                try { liveBorn = pd.GetBornLandId(); } catch { }
                if (liveBorn > 0 && IsValidBornTile(liveBorn))
                    return liveBorn;
            }

            // 3. Valid positive proto BeBornNodeId (cannot be proto3 unset default 0).
            if (protoBorn > 0 && IsValidBornTile(protoBorn))
                return protoBorn;

            // 4. Tile 0 via protoBorn == 0 ONLY when tile 0 is the sole Born tile on the board.
            if (hasKnownBornTiles && bornTileCount == 1 && IsValidBornTile(0) && protoBorn == 0)
                return 0;

            return -1;
        }

        private static ulong ComputeSearchPathsFingerprint(List<RoadLineData> searchPaths)
        {
            return ComputeSearchChainFingerprint(
                searchPaths,
                static n => n.Step,
                static n => n.Path,
                static n => n.PreLines);
        }

        internal static ulong ComputeSearchChainFingerprint<T>(
            IReadOnlyList<T> searchPaths,
            Func<T, int> getStep,
            Func<T, IReadOnlyList<int>> getPath,
            Func<T, T> getParent) where T : class
        {
            // R1-M13 + R2-M10: Full-depth (4096, matching LandingChoiceResolver.MaxRoadLineAncestors) FNV-1a fingerprint
            // over ALL chain refs, Step, Path segments, parent chains, and cycle/overflow termination!
            const int MaxChainDepth = 4096;
            unchecked
            {
                const ulong fnvOffset = 14695981039346656037UL;
                const ulong fnvPrime = 1099511628211UL;
                ulong h = fnvOffset;
                int count = searchPaths != null ? searchPaths.Count : 0;
                h = (h ^ (ulong)(uint)count) * fnvPrime;
                if (count == 0) return h;
                var visited = new HashSet<T>();
                for (int i = 0; i < count; i++)
                {
                    var cur = searchPaths[i];
                    visited.Clear();
                    int depth = 0;
                    bool hitCycle = false;
                    while (cur != null && depth < MaxChainDepth)
                    {
                        if (!visited.Add(cur))
                        {
                            hitCycle = true;
                            h = (h ^ 0xDEAD0001UL) * fnvPrime;
                            break;
                        }
                        h = (h ^ (ulong)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(cur)) * fnvPrime;
                        h = (h ^ (ulong)(uint)getStep(cur)) * fnvPrime;
                        var seg = getPath(cur);
                        if (seg != null)
                        {
                            h = (h ^ (ulong)(uint)seg.Count) * fnvPrime;
                            for (int si = 0; si < seg.Count; si++)
                                h = (h ^ (ulong)(uint)seg[si]) * fnvPrime;
                        }
                        else
                        {
                            h = (h ^ 0xFF00FF00UL) * fnvPrime;
                        }
                        cur = getParent(cur);
                        depth++;
                    }
                    if (!hitCycle && cur != null)
                    {
                        h = (h ^ 0xDEAD0002UL) * fnvPrime;
                    }
                    h = (h ^ (ulong)(uint)(depth + 1)) * fnvPrime;
                }
                return h;
            }
        }

        private static bool MatchesResolvedCache(
            BoardGraph board,
            Character runningChar,
            int standId,
            int canStep,
            long actionSn,
            List<int> firstEdges,
            int searchCount,
            ulong searchFingerprint,
            RoadLineData firstRef,
            RoadLineData lastRef,
            long tileStopRevision,
            int actorBornLandId,
            bool actorIgnoresRoadblocks,
            ActiveMovePromptKind promptKind,
            bool isTeammate)
        {
            return ReferenceEquals(_cachedBoard, board) &&
                   ReferenceEquals(_cachedChar, runningChar) &&
                   _cachedStandId == standId &&
                   _cachedCanStep == canStep &&
                   _cachedActionSn == actionSn &&
                   SameSortedEdges(_cachedFirstEdges, firstEdges) &&
                   _cachedSearchCount == searchCount &&
                   _cachedSearchFingerprint == searchFingerprint &&
                   ReferenceEquals(_cachedFirstSearchRef, firstRef) &&
                   ReferenceEquals(_cachedLastSearchRef, lastRef) &&
                   _cachedTileStopRevision == tileStopRevision &&
                   _cachedActorBornLandId == actorBornLandId &&
                   _cachedActorIgnoresRoadblocks == actorIgnoresRoadblocks &&
                   _cachedPromptKind == promptKind &&
                   _cachedIsTeammate == isTeammate;
        }

        private static void CacheChoiceResult(
            BoardGraph board,
            Character runningChar,
            int standId,
            int canStep,
            long actionSn,
            List<int> firstEdges,
            int searchCount,
            ulong searchFingerprint,
            RoadLineData firstRef,
            RoadLineData lastRef,
            long tileStopRevision,
            int actorBornLandId,
            bool actorIgnoresRoadblocks,
            ActiveMovePromptKind promptKind,
            bool isTeammate,
            LandingCandidateSpec[] result,
            bool rejected)
        {
            _cachedBoard = board;
            _cachedChar = runningChar;
            _cachedStandId = standId;
            _cachedCanStep = canStep;
            _cachedActionSn = actionSn;
            _cachedFirstEdges = firstEdges.ToArray();
            _cachedSearchCount = searchCount;
            _cachedSearchFingerprint = searchFingerprint;
            _cachedFirstSearchRef = firstRef;
            _cachedLastSearchRef = lastRef;
            _cachedTileStopRevision = tileStopRevision;
            _cachedActorBornLandId = actorBornLandId;
            _cachedActorIgnoresRoadblocks = actorIgnoresRoadblocks;
            _cachedPromptKind = promptKind;
            _cachedIsTeammate = isTeammate;
            _cachedSpecResult = result ?? Array.Empty<LandingCandidateSpec>();
            _cachedWasRejected = rejected;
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
