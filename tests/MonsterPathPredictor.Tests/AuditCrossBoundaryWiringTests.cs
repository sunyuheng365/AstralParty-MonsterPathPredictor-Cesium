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
    public sealed class AuditCrossBoundaryWiringTests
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

#if HAS_GAME_REFS
        [Fact]
        public void S09_2_AtomicPromptSnapshot_RejectsWhenOnGameMoveQueuesPromptClearBeforeDrain()
        {
            var tracker = new MonsterStateTracker();
            var bf = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(MonsterStateTracker).GetField("_acceptEvents", bf).SetValue(tracker, true);
            typeof(MonsterStateTracker).GetField("_matchRoomId", bf).SetValue(tracker, 777L);
            typeof(MonsterStateTracker).GetField("_matchStartTime", bf).SetValue(tracker, 888L);

            var onThrowDice = typeof(MonsterStateTracker).GetMethod("OnThrowDiceNotify", bf);
            var onRawAction = typeof(MonsterStateTracker).GetMethod("OnRawAction", bf);
            var onGameMove = typeof(MonsterStateTracker).GetMethod("OnGameMove", bf);
            var handlePrompt = typeof(MonsterStateTracker).GetMethod("HandleRawActionMovePrompt", bf);
            var drain = typeof(MonsterStateTracker).GetMethod("DrainLiveAttrAndRelocationQueues", bf);
            Assert.NotNull(onThrowDice);
            Assert.NotNull(onRawAction);
            Assert.NotNull(onGameMove);
            Assert.NotNull(handlePrompt);
            Assert.NotNull(drain);

            int epoch = (int)typeof(MonsterStateTracker).GetField("_collectionEpoch", bf).GetValue(tracker);
            onThrowDice.Invoke(tracker, new object[] { new ThrowDiceS2C { PlayerId = 2001L, MovePoint = 3 } });
            handlePrompt.Invoke(tracker, new object[]
            {
                new RawActionEvent { Id = 5027, PlayerId = 2001L, Sn = 5001L, Data = Array.Empty<byte>() },
                epoch
            });
            drain.Invoke(tracker, null);

            Assert.True(tracker.TryGetAtomicProtocolMovePromptSnapshot(
                0, out var promptBefore, out int remBefore, out int nodeBefore, out _));
            Assert.Equal(2001L, promptBefore.ActorPlayerId);
            Assert.Equal(3, remBefore);
            Assert.True(nodeBefore < 0);

            // Simulate nonterminal 5028([0,1]) arriving on network thread before main-thread drain.
            var mv = new MoveS2C { PlayerId = 2001L, End = false };
            mv.NodeIds.Add(0);
            mv.NodeIds.Add(1);
            onRawAction.Invoke(tracker, new object[]
            {
                new RawActionEvent { Id = 5028, PlayerId = 2001L, Data = Google.Protobuf.MessageExtensions.ToByteArray(mv) }
            });
            onGameMove.Invoke(tracker, new object[] { 2001L, 2, false });

            // Atomic snapshot must refuse to pair the old prompt with the undrained move generation.
            Assert.False(tracker.TryGetAtomicProtocolMovePromptSnapshot(
                0, out _, out _, out _, out _));
        }

        [Fact]
        public void S09_2_LandingChoiceReader_RejectsMismatchedProtocolNodeVsLaggingVisualStandLand()
        {
            var board = BuildLineBoard(8);
            // Lagging visual tile 0 vs protocol-advanced tile 1 with reduced step budget 2 => reject.
            Assert.False(LandingChoiceReader.IsProtocolOriginConsistentWithVisual(
                board, visualStandId: 0, protocolRemainingSteps: 2, protocolNodeId: 1));
            // Matching tile 1 => accept.
            Assert.True(LandingChoiceReader.IsProtocolOriginConsistentWithVisual(
                board, visualStandId: 1, protocolRemainingSteps: 2, protocolNodeId: 1));
            // Unmoved roll (protocolNodeId < 0) => accept.
            Assert.True(LandingChoiceReader.IsProtocolOriginConsistentWithVisual(
                board, visualStandId: 0, protocolRemainingSteps: 3, protocolNodeId: -1));
            // Unavailable protocol budget => accept (falls back to liveChar.canStep).
            Assert.True(LandingChoiceReader.IsProtocolOriginConsistentWithVisual(
                board, visualStandId: 0, protocolRemainingSteps: -1, protocolNodeId: 1));
        }
#endif

        [Fact]
        public void S01_6_OrdinaryTileEncounter_StopsWhileOnTile_AndContinuesAfterMovingPast()
        {
            var board = BuildLineBoard(8);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Name = "P1", IsAlive = true, IsTargetable = true, IsSkillTargetable = true, LandId = 4 }
            };
            var opts = new PlanOptions
            {
                MaxSteps = 6,
                SimulateCombatOnFork = true,
                PostCombatMode = PostCombatMode.StopAtFirstCombat
            };

            var onTile = new MonsterState
            {
                MonsterId = 1001,
                HeroId = 1001,
                IsNormalAggressive = true,
                CurrentLandId = 4,
                FromLandId = 3,
                FrontNodeIds = new[] { 5 },
                IsCurrentlyActing = true,
                IsCurrentlyMovingMidTurn = true,
                HasLaunchedFightThisTurn = true,
                JustFoughtOnCurrentFork = false,
                EncounterOnCurrentLand = true
            };
            var planOnTile = MonsterPathEngine.Plan(board, onTile, players, opts);
            Assert.Empty(planOnTile.Edges);

            var movedPast = new MonsterState
            {
                MonsterId = 1001,
                HeroId = 1001,
                IsNormalAggressive = true,
                CurrentLandId = 5,
                FromLandId = 4,
                FrontNodeIds = new[] { 6 },
                IsCurrentlyActing = true,
                IsCurrentlyMovingMidTurn = true,
                HasLaunchedFightThisTurn = true,
                JustFoughtOnCurrentFork = false,
                EncounterOnCurrentLand = false
            };
            var planMovedPast = MonsterPathEngine.Plan(board, movedPast, players, opts);
            Assert.NotEmpty(planMovedPast.Edges);
            Assert.Contains(planMovedPast.Edges, e => e.FromLandId == 5 && e.ToLandId == 6);
        }
    }
}
