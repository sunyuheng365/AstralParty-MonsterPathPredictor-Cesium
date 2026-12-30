using System;
using System.Collections.Generic;
#if HAS_GAME_REFS
using System.Reflection;
using CesiumLoader.SDK.Gameplay;
using MonsterPathPredictor.Runtime;
using party.protocol;
#endif
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    public sealed class MidWalkLandingStabilityTests
    {
        private static BoardGraph BuildLineBoard(int count)
        {
            var nodes = new List<LandNodeSnapshot>(count);
            for (int i = 0; i < count; i++)
            {
                var nexts = new List<int>();
                if (i > 0) nexts.Add(i - 1);
                if (i + 1 < count) nexts.Add(i + 1);
                nodes.Add(new LandNodeSnapshot(i, nexts.ToArray()));
            }
            return new BoardGraph(nodes);
        }

        [Fact]
        public void IsCharacterMovingState_DetectsActiveWalkAndClearsOnArrivalOrCancel()
        {
            // Stationary idle character.
            Assert.False(MidWalkLandingGuard.IsCharacterMovingState(
                pathQueueCount: 0, standLandId: 4, nextStandLandId: -1, fromLandId: 3));

            // Multi-tile walk in progress (pathQueue non-empty).
            Assert.True(MidWalkLandingGuard.IsCharacterMovingState(
                pathQueueCount: 2, standLandId: 1, nextStandLandId: 2, fromLandId: 1));

            // Final tile tween in flight: pathQueue emptied, nextStandLand != standLand,
            // and GetNextLandId already set the transient self-loop fromLandId == standLandId.
            Assert.True(MidWalkLandingGuard.IsCharacterMovingState(
                pathQueueCount: 0, standLandId: 2, nextStandLandId: 3, fromLandId: 2));

            // Arrived on final tile (ResetStandLand(3) completed before nextStandLand cleared).
            Assert.False(MidWalkLandingGuard.IsCharacterMovingState(
                pathQueueCount: 0, standLandId: 3, nextStandLandId: 3, fromLandId: 2));

            // Cancelled multi-tile snap (isCancel cleared pathQueue, snapped stand=5, from=4; stale next=2).
            Assert.False(MidWalkLandingGuard.IsCharacterMovingState(
                pathQueueCount: 0, standLandId: 5, nextStandLandId: 2, fromLandId: 4));

            // Teleported mid-walk via SendCharacter (stand=7, from=6, stale next=2).
            Assert.False(MidWalkLandingGuard.IsCharacterMovingState(
                pathQueueCount: 0, standLandId: 7, nextStandLandId: 2, fromLandId: 6));
        }

        [Fact]
        public void IsProtocolWalkInFlight_TracksSwitchCameraWindowUntilVisualArrival()
        {
            var board = BuildLineBoard(8);

            // 5028 MoveS2C arrived targeting tile 4 while character is still visually at tile 1.
            Assert.True(MidWalkLandingGuard.IsProtocolWalkInFlight(board, visualStandId: 1, protocolTargetNodeId: 4));
            // Visual standLand caught up to destination tile 4.
            Assert.False(MidWalkLandingGuard.IsProtocolWalkInFlight(board, visualStandId: 4, protocolTargetNodeId: 4));
            // Unknown or off-board target never latches.
            Assert.False(MidWalkLandingGuard.IsProtocolWalkInFlight(board, visualStandId: 1, protocolTargetNodeId: -1));
            Assert.False(MidWalkLandingGuard.IsProtocolWalkInFlight(board, visualStandId: 1, protocolTargetNodeId: 99));
        }

        [Fact]
        public void TryResolveMidWalkProtocolOrigin_PinsUpcomingForkAndArrivalFacingWithoutSelfLoop()
        {
            var board = BuildLineBoard(8);

            // Walking 0 -> 1 -> 2 -> 3 with visualStand=1 and self-loop visualFrom=1:
            // protocol knows arrival origin=3 and incoming neighbor=2!
            Assert.True(MidWalkLandingGuard.TryResolveMidWalkProtocolOrigin(
                board,
                visualStandId: 1,
                visualFromLandId: 1,
                forceDir: false,
                protocolNodeId: 3,
                protocolFromNodeId: 2,
                out int originId,
                out int fromId));
            Assert.Equal(3, originId);
            Assert.Equal(2, fromId);

            // Single-step 5028 packet [3] with unknown protocolFrom while still visually on adjacent tile 2:
            Assert.True(MidWalkLandingGuard.TryResolveMidWalkProtocolOrigin(
                board,
                visualStandId: 2,
                visualFromLandId: 2,
                forceDir: false,
                protocolNodeId: 3,
                protocolFromNodeId: -1,
                out int stepOrigin,
                out int stepFrom));
            Assert.Equal(3, stepOrigin);
            Assert.Equal(2, stepFrom);

            // ForceDir prompt does not need incoming edge:
            Assert.True(MidWalkLandingGuard.TryResolveMidWalkProtocolOrigin(
                board,
                visualStandId: 0,
                visualFromLandId: 0,
                forceDir: true,
                protocolNodeId: 4,
                protocolFromNodeId: -1,
                out int forceOrigin,
                out int forceFrom));
            Assert.Equal(4, forceOrigin);
            Assert.Equal(-1, forceFrom);

            // Multi-step walk with neither protocolFrom nor adjacent visualStand: refuse to guess U-turn!
            Assert.False(MidWalkLandingGuard.TryResolveMidWalkProtocolOrigin(
                board,
                visualStandId: 0,
                visualFromLandId: 0,
                forceDir: false,
                protocolNodeId: 4,
                protocolFromNodeId: -1,
                out _,
                out _));
        }

        [Fact]
        public void ResolveIdleFallbackPolicy_ProjectsMovingHeroToTrueDestinationInsteadOfHiding()
        {
            // Teammate mid-walk with known destination and HideIdleThreatsOnTeammateMove=false:
            // KEEP the teammate's box visible and pin them to their true protocol destination!
            Assert.True(MidWalkLandingGuard.ResolveIdleFallbackPolicy(
                showIdleAllPlayerThreats: true,
                hideIdleThreatsOnTeammateMove: false,
                localPlayerId: 100L,
                currentTurnHeroId: 200L,
                currentHeroMidWalk: true,
                hasActiveTeammatePrompt: false,
                hasProjectedDestination: true,
                out long excludeTmKnown,
                out bool projectTmKnown));
            Assert.Equal(0L, excludeTmKnown);
            Assert.True(projectTmKnown);

            // Teammate mid-walk WITHOUT a known protocol destination: only then exclude to prevent jumping intermediate tiles.
            Assert.True(MidWalkLandingGuard.ResolveIdleFallbackPolicy(
                showIdleAllPlayerThreats: true,
                hideIdleThreatsOnTeammateMove: false,
                localPlayerId: 100L,
                currentTurnHeroId: 200L,
                currentHeroMidWalk: true,
                hasActiveTeammatePrompt: false,
                hasProjectedDestination: false,
                out long excludeTmUnknown,
                out bool projectTmUnknown));
            Assert.Equal(200L, excludeTmUnknown);
            Assert.False(projectTmUnknown);

            // Teammate mid-walk with HideIdleThreatsOnTeammateMove=true: honor user toggle and hide idle cards.
            Assert.False(MidWalkLandingGuard.ResolveIdleFallbackPolicy(
                showIdleAllPlayerThreats: true,
                hideIdleThreatsOnTeammateMove: true,
                localPlayerId: 100L,
                currentTurnHeroId: 200L,
                currentHeroMidWalk: true,
                hasActiveTeammatePrompt: false,
                hasProjectedDestination: true,
                out _,
                out _));

            // Local player mid-walk with known destination: keep local destination box visible & projected!
            Assert.True(MidWalkLandingGuard.ResolveIdleFallbackPolicy(
                showIdleAllPlayerThreats: true,
                hideIdleThreatsOnTeammateMove: true,
                localPlayerId: 100L,
                currentTurnHeroId: 100L,
                currentHeroMidWalk: true,
                hasActiveTeammatePrompt: false,
                hasProjectedDestination: true,
                out long excludeLocal,
                out bool projectLocal));
            Assert.Equal(0L, excludeLocal);
            Assert.True(projectLocal);

            // Stationary teammate with unresolved prompt and HideIdleThreatsOnTeammateMove=false: keep all stationary idle cards.
            Assert.True(MidWalkLandingGuard.ResolveIdleFallbackPolicy(
                showIdleAllPlayerThreats: true,
                hideIdleThreatsOnTeammateMove: false,
                localPlayerId: 100L,
                currentTurnHeroId: 200L,
                currentHeroMidWalk: false,
                hasActiveTeammatePrompt: true,
                hasProjectedDestination: false,
                out long excludeStationaryPrompt,
                out bool projectStationary));
            Assert.Equal(0L, excludeStationaryPrompt);
            Assert.False(projectStationary);
        }

        [Fact]
        public void ResolveConfirmedWalkDestinationPolicy_EvaluatesLandingEffectsRegardlessOfIdleSettings()
        {
            // Idle ON + HideIdleThreatsOnTeammateMove=false: evaluate moving teammate through full landing context
            // (so portals/brew/BloodLoss are never suppressed), and append other stationary players separately.
            Assert.True(MidWalkLandingGuard.ResolveConfirmedWalkDestinationPolicy(
                showLandingThreatHints: true,
                showIdleAllPlayerThreats: true,
                hideIdleThreatsOnTeammateMove: false,
                localPlayerId: 100L,
                currentTurnHeroId: 200L,
                hasProjectedDestination: true,
                protocolWalkIsEnd: true,
                out bool appendTmIdle));
            Assert.True(appendTmIdle);

            // Idle ON + HideIdleThreatsOnTeammateMove=true: moving teammate's confirmed End=true destination
            // MUST STILL be evaluated (never disappears!), while other stationary idle cards stay hidden.
            Assert.True(MidWalkLandingGuard.ResolveConfirmedWalkDestinationPolicy(
                showLandingThreatHints: true,
                showIdleAllPlayerThreats: true,
                hideIdleThreatsOnTeammateMove: true,
                localPlayerId: 100L,
                currentTurnHeroId: 200L,
                hasProjectedDestination: true,
                protocolWalkIsEnd: true,
                out bool appendTmHidden));
            Assert.False(appendTmHidden);

            // Local player End=true with Idle ON + HideIdleThreatsOnTeammateMove=true: landing context + keep stationary idle.
            Assert.True(MidWalkLandingGuard.ResolveConfirmedWalkDestinationPolicy(
                showLandingThreatHints: true,
                showIdleAllPlayerThreats: true,
                hideIdleThreatsOnTeammateMove: true,
                localPlayerId: 100L,
                currentTurnHeroId: 100L,
                hasProjectedDestination: true,
                protocolWalkIsEnd: true,
                out bool appendLocalIdle));
            Assert.True(appendLocalIdle);

            // Hints OFF or non-terminal segment: do not take confirmed End=true destination fast-path.
            Assert.False(MidWalkLandingGuard.ResolveConfirmedWalkDestinationPolicy(
                showLandingThreatHints: false,
                showIdleAllPlayerThreats: true,
                hideIdleThreatsOnTeammateMove: false,
                localPlayerId: 100L,
                currentTurnHeroId: 200L,
                hasProjectedDestination: true,
                protocolWalkIsEnd: true,
                out _));
            Assert.False(MidWalkLandingGuard.ResolveConfirmedWalkDestinationPolicy(
                showLandingThreatHints: true,
                showIdleAllPlayerThreats: true,
                hideIdleThreatsOnTeammateMove: false,
                localPlayerId: 100L,
                currentTurnHeroId: 200L,
                hasProjectedDestination: true,
                protocolWalkIsEnd: false,
                out _));
        }

#if HAS_GAME_REFS
        private static MonsterStateTracker CreateActiveTracker(out int epoch)
        {
            var tracker = new MonsterStateTracker();
            var bf = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(MonsterStateTracker).GetField("_acceptEvents", bf).SetValue(tracker, true);
            typeof(MonsterStateTracker).GetField("_matchRoomId", bf).SetValue(tracker, 777L);
            typeof(MonsterStateTracker).GetField("_matchStartTime", bf).SetValue(tracker, 888L);
            epoch = (int)typeof(MonsterStateTracker).GetField("_collectionEpoch", bf).GetValue(tracker);
            return tracker;
        }

        private static void InvokePrivate(object target, string methodName, params object[] args)
        {
            var mi = target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(mi);
            mi.Invoke(target, args);
        }

        [Fact]
        public void DelayedOnGameMove_DoesNotWipeNewerPostMoveForkPrompt_AndPreservesArrivalFromNode()
        {
            var tracker = CreateActiveTracker(out int epoch);
            InvokePrivate(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 2001L, MovePoint = 6 });
            InvokePrivate(tracker, "HandleRawActionMovePrompt",
                new RawActionEvent { Id = 5027, PlayerId = 2001L, Sn = 5001L, Data = Array.Empty<byte>() }, epoch);
            InvokePrivate(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(tracker.CurrentMovePrompt.IsActive);
            Assert.Equal(5001L, tracker.CurrentMovePrompt.ActionSn);

            // PredictS2C delivers 5028 [0,1,2,3] followed immediately by next fork prompt 5027 (Sn=5002)
            // BEFORE MoveS2CRPC fires OnGameMove for that 5028 segment.
            var mv = new MoveS2C { PlayerId = 2001L, End = false };
            mv.NodeIds.Add(0);
            mv.NodeIds.Add(1);
            mv.NodeIds.Add(2);
            mv.NodeIds.Add(3);
            InvokePrivate(tracker, "OnRawAction",
                new RawActionEvent { Id = 5028, PlayerId = 2001L, Data = Google.Protobuf.MessageExtensions.ToByteArray(mv) });
            InvokePrivate(tracker, "HandleRawActionMovePrompt",
                new RawActionEvent { Id = 5027, PlayerId = 2001L, Sn = 5002L, Data = Array.Empty<byte>() }, epoch);
            InvokePrivate(tracker, "OnGameMove", 2001L, 4, false);
            InvokePrivate(tracker, "DrainLiveAttrAndRelocationQueues");

            // Next fork prompt Sn=5002 MUST survive delayed OnGameMove and expose exact origin=3, from=2, remSteps=3!
            Assert.True(tracker.TryGetAtomicProtocolMovePromptSnapshot(
                0, out var prompt, out int remSteps, out int protoNode, out int protoFrom, out _));
            Assert.Equal(2001L, prompt.ActorPlayerId);
            Assert.Equal(5002L, prompt.ActionSn);
            Assert.Equal(3, remSteps);
            Assert.Equal(3, protoNode);
            Assert.Equal(2, protoFrom);

            Assert.True(tracker.TryGetInFlightProtocolMove(2001L, 0, out int target, out int walkFrom, out bool isEnd));
            Assert.Equal(3, target);
            Assert.Equal(2, walkFrom);
            Assert.False(isEnd);
        }

        [Fact]
        public void NormalOnGameMove_ClearsPreMovePromptAndExposesEndDestinationForSteadyCard()
        {
            var tracker = CreateActiveTracker(out int epoch);
            InvokePrivate(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 2001L, MovePoint = 4 });
            InvokePrivate(tracker, "HandleRawActionMovePrompt",
                new RawActionEvent { Id = 5027, PlayerId = 2001L, Sn = 6001L, Data = Array.Empty<byte>() }, epoch);
            InvokePrivate(tracker, "DrainLiveAttrAndRelocationQueues");

            var mv = new MoveS2C { PlayerId = 2001L, End = true };
            mv.NodeIds.Add(0);
            mv.NodeIds.Add(1);
            mv.NodeIds.Add(2);
            mv.NodeIds.Add(3);
            mv.NodeIds.Add(4);
            var rawBytes = Google.Protobuf.MessageExtensions.ToByteArray(mv);
            // Send twice to simulate exact PredictS2C retransmission.
            InvokePrivate(tracker, "OnRawAction", new RawActionEvent { Id = 5028, PlayerId = 2001L, Data = rawBytes });
            InvokePrivate(tracker, "OnRawAction", new RawActionEvent { Id = 5028, PlayerId = 2001L, Data = rawBytes });
            InvokePrivate(tracker, "OnGameMove", 2001L, 5, true);
            InvokePrivate(tracker, "DrainLiveAttrAndRelocationQueues");

            // Prior prompt Sn=6001 is cleared, while End=true still exposes destination=4, from=3, isEnd=true!
            Assert.False(tracker.CurrentMovePrompt.IsActive);
            Assert.True(tracker.TryGetInFlightProtocolMove(2001L, 0, out int target, out int walkFrom, out bool isEnd));
            Assert.Equal(4, target);
            Assert.Equal(3, walkFrom);
            Assert.True(isEnd);

            // Turn handoff to next player clears the previous player's in-flight walk target.
            InvokePrivate(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 2002L });
            Assert.False(tracker.TryGetInFlightProtocolMove(2001L, 0, out _, out _, out _));
        }

        [Fact]
        public void DelayedOnGameMove_AfterRerollOrPlace_DoesNotEraseNewerPrompt()
        {
            var tracker = CreateActiveTracker(out int epoch);
            InvokePrivate(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 2001L, MovePoint = 4 });
            var mv1 = new MoveS2C { PlayerId = 2001L, End = true };
            mv1.NodeIds.Add(0);
            mv1.NodeIds.Add(1);
            InvokePrivate(tracker, "OnRawAction",
                new RawActionEvent { Id = 5028, PlayerId = 2001L, Sn = 101L, Data = Google.Protobuf.MessageExtensions.ToByteArray(mv1) });

            // Intervening reroll (5022) + brand-new fork prompt (5027 Sn=7002) arrive BEFORE delayed OnGameMove for mv1!
            InvokePrivate(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 2001L, MovePoint = 5 });
            InvokePrivate(tracker, "HandleRawActionMovePrompt",
                new RawActionEvent { Id = 5027, PlayerId = 2001L, Sn = 7002L, Data = Array.Empty<byte>() }, epoch);
            InvokePrivate(tracker, "OnGameMove", 2001L, 2, true);
            InvokePrivate(tracker, "DrainLiveAttrAndRelocationQueues");

            Assert.True(tracker.CurrentMovePrompt.IsActive);
            Assert.Equal(7002L, tracker.CurrentMovePrompt.ActionSn);

            // Also verify Place invalidation between raw 5028 and a newer prompt preserves FIFO pairing.
            var mv2 = new MoveS2C { PlayerId = 2001L, End = false };
            mv2.NodeIds.Add(1);
            mv2.NodeIds.Add(2);
            InvokePrivate(tracker, "OnRawAction",
                new RawActionEvent { Id = 5028, PlayerId = 2001L, Sn = 102L, Data = Google.Protobuf.MessageExtensions.ToByteArray(mv2) });
            InvokePrivate(tracker, "InvalidateV13MoveStepsForUnitLocked", 2001L, long.MaxValue / 2);
            InvokePrivate(tracker, "HandleRawActionMovePrompt",
                new RawActionEvent { Id = 5027, PlayerId = 2001L, Sn = 7003L, Data = Array.Empty<byte>() }, epoch);
            InvokePrivate(tracker, "OnGameMove", 2001L, 2, false);
            InvokePrivate(tracker, "DrainLiveAttrAndRelocationQueues");

            Assert.True(tracker.CurrentMovePrompt.IsActive);
            Assert.Equal(7003L, tracker.CurrentMovePrompt.ActionSn);
        }

        [Fact]
        public void AtomicSnapshot_RejectsSupersededPrompt_AndDeduplicatesOlderSnRebroadcast()
        {
            var tracker = CreateActiveTracker(out int epoch);
            InvokePrivate(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 2001L, MovePoint = 6 });
            InvokePrivate(tracker, "HandleRawActionMovePrompt",
                new RawActionEvent { Id = 5027, PlayerId = 2001L, Sn = 8001L, Data = Array.Empty<byte>() }, epoch);
            InvokePrivate(tracker, "DrainLiveAttrAndRelocationQueues");

            // Nonterminal 5028 (Sn=11) arrives before OnGameMove clears old 5027 (Sn=8001).
            var mv11 = new MoveS2C { PlayerId = 2001L, End = false };
            mv11.NodeIds.Add(0);
            mv11.NodeIds.Add(1);
            mv11.NodeIds.Add(2);
            mv11.NodeIds.Add(3);
            var mv11Bytes = Google.Protobuf.MessageExtensions.ToByteArray(mv11);
            InvokePrivate(tracker, "OnRawAction", new RawActionEvent { Id = 5028, PlayerId = 2001L, Sn = 11L, Data = mv11Bytes });

            // Stale prompt Sn=8001 MUST NOT be paired with new walk origin=3!
            Assert.False(tracker.TryGetAtomicProtocolMovePromptSnapshot(0, out _, out _, out _, out _, out _));
            tracker.ReadAtomicLandingProtocolState(
                0, 2001L, out var atomicPrompt, out bool hasPrompt, out _, out int budget, out int origin, out int incoming,
                out bool hasWalk, out int walkTarget, out int walkFrom, out bool walkEnd);
            Assert.False(hasPrompt);
            Assert.False(atomicPrompt.IsActive);
            Assert.True(hasWalk);
            Assert.Equal(3, budget);
            Assert.Equal(3, origin);
            Assert.Equal(2, incoming);
            Assert.Equal(3, walkTarget);
            Assert.Equal(2, walkFrom);
            Assert.False(walkEnd);
            InvokePrivate(tracker, "HandleRawActionMovePrompt",
                new RawActionEvent { Id = 5027, PlayerId = 2001L, Sn = 8002L, Data = Array.Empty<byte>() }, epoch);
            InvokePrivate(tracker, "DrainLiveAttrAndRelocationQueues");
            InvokePrivate(tracker, "OnGameMove", 2001L, 4, false);
            Assert.True(tracker.TryGetAtomicProtocolMovePromptSnapshot(0, out var current, out _, out _, out _, out _));
            Assert.Equal(8002, current.ActionSn);

            // Terminal 5028 (Sn=12) advances destination to 4 (End=true); delayed SDK rebroadcast of Sn=11 MUST NOT regress it!
            var mv12 = new MoveS2C { PlayerId = 2001L, End = true };
            mv12.NodeIds.Add(3);
            mv12.NodeIds.Add(4);
            InvokePrivate(tracker, "OnRawAction",
                new RawActionEvent { Id = 5028, PlayerId = 2001L, Sn = 12L, Data = Google.Protobuf.MessageExtensions.ToByteArray(mv12) });
            InvokePrivate(tracker, "OnRawAction",
                new RawActionEvent { Id = 5028, PlayerId = 2001L, Sn = 11L, Data = mv11Bytes });

            Assert.True(tracker.TryGetInFlightProtocolMove(2001L, 0, out int finalTarget, out int finalFrom, out bool finalEnd));
            Assert.Equal(4, finalTarget);
            Assert.Equal(3, finalFrom);
            Assert.True(finalEnd);
        }

        [Fact]
        public void EmptyTerminal5028_MarksWalkEnd_InvalidRollTombstoneIgnored_AndNoDiceTurnChangeClearsWalk()
        {
            var tracker = CreateActiveTracker(out _);
            // 5028 without preceding ThrowDice (no entry in _protocolMoveStepsByPlayer)
            var seg = new MoveS2C { PlayerId = 2001L, End = false };
            seg.NodeIds.Add(0);
            seg.NodeIds.Add(1);
            InvokePrivate(tracker, "OnRawAction",
                new RawActionEvent { Id = 5028, PlayerId = 2001L, Sn = 21L, Data = Google.Protobuf.MessageExtensions.ToByteArray(seg) });
            var emptyEnd = new MoveS2C { PlayerId = 2001L, End = true };
            InvokePrivate(tracker, "OnRawAction",
                new RawActionEvent { Id = 5028, PlayerId = 2001L, Sn = 22L, Data = Google.Protobuf.MessageExtensions.ToByteArray(emptyEnd) });

            Assert.True(tracker.TryGetInFlightProtocolMove(2001L, 0, out int target, out int fromNode, out bool isEnd));
            Assert.Equal(1, target);
            Assert.Equal(0, fromNode);
            Assert.True(isEnd);

            // Turn handoff to next player clears the in-flight walk even with no prior 5022 dice entry!
            InvokePrivate(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 2002L });
            Assert.False(tracker.TryGetInFlightProtocolMove(2001L, 0, out _, out _, out _));

            // Invalidated roll tombstone (Valid=false, LastNodeId=2) must NOT leak FromNodeId=2 after teleport!
            InvokePrivate(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 2002L, MovePoint = 4 });
            var reach2 = new MoveS2C { PlayerId = 2002L, End = false };
            reach2.NodeIds.Add(1);
            reach2.NodeIds.Add(2);
            InvokePrivate(tracker, "OnRawAction",
                new RawActionEvent { Id = 5028, PlayerId = 2002L, Sn = 31L, Data = Google.Protobuf.MessageExtensions.ToByteArray(reach2) });
            InvokePrivate(tracker, "InvalidateV13MoveStepsForUnitLocked", 2002L, long.MaxValue / 2);
            var single3 = new MoveS2C { PlayerId = 2002L, End = false };
            single3.NodeIds.Add(3);
            InvokePrivate(tracker, "OnRawAction",
                new RawActionEvent { Id = 5028, PlayerId = 2002L, Sn = 32L, Data = Google.Protobuf.MessageExtensions.ToByteArray(single3) });

            Assert.True(tracker.TryGetInFlightProtocolMove(2002L, 0, out int t3, out int f3, out _));
            Assert.Equal(3, t3);
            Assert.NotEqual(2, f3);
        }

        [Fact]
        public void R2_MidWalkProtocol_DeduplicatesRebroadcastPromptSn_PreservesSupersedeOnReroll_AndCountsDistinctLoopSns()
        {
            var tracker = CreateActiveTracker(out int epoch);

            // #12: Open 5027 Sn=42 -> 5028 [0,1] -> 5077 Sn=43 -> rebroadcast 5027 Sn=42 -> delayed OnGameMove:
            // active prompt MUST remain 5077 Sn=43 (stale Sn=42 deduplicated!).
            InvokePrivate(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 2001L, MovePoint = 6 });
            InvokePrivate(tracker, "HandleRawActionMovePrompt",
                new RawActionEvent { Id = 5027, PlayerId = 2001L, Sn = 42L, Data = Array.Empty<byte>() }, epoch);
            var mv42 = new MoveS2C { PlayerId = 2001L, End = false };
            mv42.NodeIds.Add(0);
            mv42.NodeIds.Add(1);
            InvokePrivate(tracker, "OnRawAction",
                new RawActionEvent { Id = 5028, PlayerId = 2001L, Sn = 1001L, Data = Google.Protobuf.MessageExtensions.ToByteArray(mv42) });
            InvokePrivate(tracker, "HandleRawActionMovePrompt",
                new RawActionEvent { Id = 5077, PlayerId = 2001L, Sn = 43L, Data = Array.Empty<byte>() }, epoch);
            // Rebroadcast of old 5027 Sn=42 arrives late
            InvokePrivate(tracker, "HandleRawActionMovePrompt",
                new RawActionEvent { Id = 5027, PlayerId = 2001L, Sn = 42L, Data = Array.Empty<byte>() }, epoch);
            InvokePrivate(tracker, "OnGameMove", 2001L, 2, false);
            InvokePrivate(tracker, "DrainLiveAttrAndRelocationQueues");

            Assert.True(tracker.CurrentMovePrompt.IsActive);
            Assert.Equal(ActiveMovePromptKind.StopOrContinue, tracker.CurrentMovePrompt.Kind);
            Assert.Equal(43L, tracker.CurrentMovePrompt.ActionSn);

            // #13: Open prompt -> newer walk -> reroll (5022) before delayed OnGameMove must NOT resurrect superseded prompt!
            InvokePrivate(tracker, "HandleRawActionMovePrompt",
                new RawActionEvent { Id = 5027, PlayerId = 2001L, Sn = 44L, Data = Array.Empty<byte>() }, epoch);
            InvokePrivate(tracker, "DrainLiveAttrAndRelocationQueues");
            var mv44 = new MoveS2C { PlayerId = 2001L, End = false };
            mv44.NodeIds.Add(1);
            mv44.NodeIds.Add(2);
            InvokePrivate(tracker, "OnRawAction",
                new RawActionEvent { Id = 5028, PlayerId = 2001L, Sn = 1002L, Data = Google.Protobuf.MessageExtensions.ToByteArray(mv44) });
            InvokePrivate(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 2001L, MovePoint = 8 });
            tracker.ReadAtomicLandingProtocolState(
                0, 2001L, out _, out bool hasPromptAfterReroll, out _, out _, out _, out _,
                out _, out _, out _, out _);
            Assert.False(hasPromptAfterReroll);

            // #16: Roll 8, traverse identical loop [0,1,2,0] twice with distinct positive SNs -> remaining steps == 2 (not 5)!
            var loopSeg = new MoveS2C { PlayerId = 2001L, End = false };
            loopSeg.NodeIds.Add(0);
            loopSeg.NodeIds.Add(1);
            loopSeg.NodeIds.Add(2);
            loopSeg.NodeIds.Add(0);
            var loopBytes = Google.Protobuf.MessageExtensions.ToByteArray(loopSeg);
            InvokePrivate(tracker, "OnRawAction", new RawActionEvent { Id = 5028, PlayerId = 2001L, Sn = 1010L, Data = loopBytes });
            InvokePrivate(tracker, "OnRawAction", new RawActionEvent { Id = 5028, PlayerId = 2001L, Sn = 1011L, Data = loopBytes });
            InvokePrivate(tracker, "HandleRawActionMovePrompt",
                new RawActionEvent { Id = 5027, PlayerId = 2001L, Sn = 45L, Data = Array.Empty<byte>() }, epoch);
            InvokePrivate(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(tracker.TryGetAtomicProtocolMovePromptSnapshot(0, out _, out int remSteps, out int curNode, out _, out _));
            Assert.Equal(2, remSteps);
            Assert.Equal(0, curNode);
            bool PendingLoop(bool moving)
            {
                tracker.ReadAtomicLandingProtocolState(0, 2001, out _, out _, out _, out _, out _, out _,
                    out _, out _, out _, out _, moving, out bool pending);
                return pending;
            }
            Assert.True(PendingLoop(false));
            Assert.False(PendingLoop(true));
            Assert.False(PendingLoop(false));
            var omittedOrigin = new MoveS2C { PlayerId = 2001, End = true, NodeIds = { 1, 2, 0 } };
            InvokePrivate(tracker, "OnRawAction", new RawActionEvent { Id = 5028, PlayerId = 2001, Sn = 1012,
                Data = Google.Protobuf.MessageExtensions.ToByteArray(omittedOrigin) });
            Assert.True(PendingLoop(false));
        }

        [Fact]
        public void R3_ControllerKeepsCardsAcrossCameraSwitchWithNoLiveCharacter()
        {
            var controller = new MonsterPathController();
            var flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            var t = (MonsterStateTracker)controller.GetType().GetField("_tracker", flags).GetValue(controller);
            typeof(MonsterStateTracker).GetField("_acceptEvents", flags).SetValue(t, true);
            typeof(MonsterStateTracker).GetField("_localPlayerId", flags).SetValue(t, 1L);
            controller.GetType().GetField("_board", flags).SetValue(controller, BuildLineBoard(8));
            var players = (List<TrackedPlayer>)controller.GetType().GetField("_players", flags).GetValue(controller);
            players.Add(new TrackedPlayer { PlayerId = 1, LandId = 0, IsAlive = true });
            var settings = (PredictorSettings)controller.GetType().GetField("_settings", flags).GetValue(controller);
            settings.ShowIdleAllPlayerThreats = false;
            settings.ShowLandingThreatHints = true;
            var battle = (GameLogic.BattleLogic)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattleLogic));
            battle.GetType().GetField("CurPlayerId", flags).SetValue(battle, 1L);
            var compute = controller.GetType().GetMethod("ComputeActiveLandingThreats", flags);
            int Landing() => Assert.Single((IReadOnlyList<LandingTileThreatSummary>)compute.Invoke(controller, new object[] { battle })).CandidateLandId;
            InvokePrivate(t, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 1, MovePoint = 5 });
            var segment = new MoveS2C { PlayerId = 1, NodeIds = { 0, 1, 2 } };
            void Send() => InvokePrivate(t, "OnRawAction", new RawActionEvent { Id = 5028, PlayerId = 1,
                Data = Google.Protobuf.MessageExtensions.ToByteArray(segment) });
            Send();
            Assert.Equal(5, Landing());
            var stops = (Dictionary<int, TileStopFlags>)typeof(MonsterStateTracker).GetField("_tileStopMap", flags).GetValue(t);
            stops[2] = TileStopFlags.OptionalFillingStation;
            var options = (IReadOnlyList<LandingTileThreatSummary>)compute.Invoke(controller, new object[] { battle });
            Assert.Contains(options, o => o.CandidateLandId == 2);
            Assert.Contains(options, o => o.CandidateLandId == 5);
            stops[2] = TileStopFlags.BornTile;
            Assert.Equal(5, Landing());
            players[0].BornLandId = 2;
            options = (IReadOnlyList<LandingTileThreatSummary>)compute.Invoke(controller, new object[] { battle });
            Assert.Contains(options, o => o.CandidateLandId == 2);
            Assert.Contains(options, o => o.CandidateLandId == 5);
            settings.ShowLandingThreatHints = false;
            settings.ShowIdleAllPlayerThreats = true;
            Assert.Equal(2, Landing());
            settings.ShowLandingThreatHints = true;
            settings.ShowIdleAllPlayerThreats = false;
            segment = new MoveS2C { PlayerId = 1, End = true, NodeIds = { 2, 3, 4 } };
            Send();
            Assert.Equal(4, Landing());
            settings.ShowIdleAllPlayerThreats = settings.HideIdleThreatsOnTeammateMove = true;
            battle.GetType().GetField("CurPlayerId", flags).SetValue(battle, 501L);
            var monster = new MoveS2C { PlayerId = 501, NodeIds = { 5, 6 } };
            InvokePrivate(t, "OnRawAction", new RawActionEvent { Id = 5028, PlayerId = 501,
                Data = Google.Protobuf.MessageExtensions.ToByteArray(monster) });
            Assert.Equal(0, Landing());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void R3_EmptyEndSurvivesUnnumberedMoveRebroadcast(bool withFinalNodes)
        {
            var t = CreateActiveTracker(out _);
            var mv = new MoveS2C { PlayerId = 2001L, NodeIds = { 0, 1 } };
            var evt = new RawActionEvent { Id = 5028, PlayerId = 2001L, Data = Google.Protobuf.MessageExtensions.ToByteArray(mv) };
            InvokePrivate(t, "OnRawAction", evt);
            var final = new MoveS2C { PlayerId = 2001L, End = true };
            if (withFinalNodes) final.NodeIds.Add(new[] { 1, 2 });
            InvokePrivate(t, "OnRawAction", new RawActionEvent { Id = 5028, PlayerId = 2001L,
                Data = Google.Protobuf.MessageExtensions.ToByteArray(final) });
            InvokePrivate(t, "OnRawAction", evt);
            Assert.True(t.TryGetInFlightProtocolMove(2001, 0, out int target, out _, out bool end));
            Assert.Equal(withFinalNodes ? 2 : 1, target);
            Assert.True(end);
        }

        [Theory]
        [InlineData(false, false, false)]
        [InlineData(true, false, false)]
        [InlineData(true, true, false)]
        [InlineData(true, true, true)]
        public void R3_ReplayCheckpointKeepsValidMovement(bool rewind, bool sameRound, bool batched)
        {
            var t = CreateActiveTracker(out int epoch);
            var room = new party.model.Room { Id = 777, StartTime = 888, Round = 5, State = party.model.Room.Types.State.Running };
            room.Players.Add(new party.model.Player { Id = 2001, Hero = new party.model.Hero { HeroId = 101, Hp = 10, MaxHp = 10, NodeId = 1 } });
            if (sameRound) room.Monsters.Add(new party.model.Player { Id = 501, Hero = new party.model.Hero {
                HeroId = 1005, Hp = 10, MaxHp = 10, ActionEnd = true, MonsterType = party.model.Hero.Types.MonsterType.PveMonster } });
            void Drain() => InvokePrivate(t, "DrainLiveAttrAndRelocationQueues");
            void Open() => InvokePrivate(t, "HandleRawActionMovePrompt",
                new RawActionEvent { Id = 5027, PlayerId = 2001L, Sn = 42, Data = Array.Empty<byte>() }, epoch);
            void Walk(long sn, bool end)
            {
                InvokePrivate(t, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 2001, MovePoint = 4 });
                var mv = new MoveS2C { PlayerId = 2001, End = end, NodeIds = { 0, 1 } };
                InvokePrivate(t, "OnRawAction", new RawActionEvent { Id = 5028, PlayerId = 2001, Sn = sn,
                    Data = Google.Protobuf.MessageExtensions.ToByteArray(mv) });
            }
            InvokePrivate(t, "OnReplaySnapshotNotify", room);
            InvokePrivate(t, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 2001 });
            Walk(100, false);
            Open();
            if (!batched)
            {
                Drain();
                Assert.True(t.CurrentMovePrompt.IsActive);
            }
            if (sameRound) room.Monsters[0].Hero.ActionEnd = false;
            else if (rewind) room.Round = 4;
            InvokePrivate(t, "OnReplaySnapshotPacket", new ReplaySnapshotS2C { Room = room, PlayerId = 2001 });
            if (rewind) Walk(90, true);
            else Open();
            if (sameRound)
            {
                Assert.True(t.TryGetInFlightProtocolMove(2001, 0, out _, out _, out bool beforeDrain));
                Assert.True(beforeDrain);
            }
            Drain();
            Assert.True(t.TryGetInFlightProtocolMove(2001, 0, out int target, out _, out bool isEnd));
            Assert.Equal(1, target);
            Assert.Equal(rewind, isEnd);
            if (!rewind) Assert.True(t.TryGetAtomicProtocolMovePromptSnapshot(0, out _, out _, out _, out _, out _));
        }
#endif
    }
}
