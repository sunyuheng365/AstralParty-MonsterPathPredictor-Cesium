using MonsterPathPredictor.Core;
using Xunit;
#if HAS_GAME_REFS
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using MonsterPathPredictor.Runtime;
using party.model;
using party.protocol;
#endif

namespace MonsterPathPredictor.Tests
{
    public sealed class PlayerMarkProjectionTests
    {
        [Fact]
        public void PlayerTurnsDoNotFreezeTheMonsterQueueOrCauseFalseRoundChanges()
        {
            var rounds = new ActionRoundTracker();
            rounds.ObserveExplicitActionStart(1, 3, _ => false, _ => true);
            rounds.ObserveExplicitActionStart(2, 3, _ => false, _ => true);
            Assert.True(rounds.HasPlayerFinishedTurn(1));
            Assert.False(rounds.HasAnyMonsterActedThisRound);
            Assert.False(rounds.HasActedThisRound(1));
            Assert.False(rounds.IsMonsterPhaseFrozen);

            // A late presentation poll, then an actual extra turn for player 1.
            rounds.ObserveWithOwnedRolls(true, 1, 3, 0, _ => false, _ => true);
            Assert.True(rounds.HasPlayerFinishedTurn(1));
            rounds.ObserveExplicitActionStart(1, 3, _ => false, _ => true);
            Assert.False(rounds.HasPlayerFinishedTurn(1));
            Assert.True(rounds.HasPlayerFinishedTurn(2));
            Assert.Equal(3, rounds.EffectiveRoundNumber);
            rounds.ConfirmPlayerActionEnd(1);
            Assert.False(rounds.HasActiveActorConfirmedActionEnd);
            Assert.True(rounds.HasPlayerFinishedTurn(1));
            rounds.ObserveWithOwnedRolls(true, 1, 3, 1, _ => false, _ => true);
            Assert.True(rounds.HasPlayerFinishedTurn(1)); // coalesced first roll
            rounds.ObserveWithOwnedRolls(true, 1, 3, 1, _ => false, _ => true);
            Assert.False(rounds.HasPlayerFinishedTurn(1));
            rounds.ObserveExplicitRoundChange(4);
            Assert.False(rounds.HasPlayerFinishedTurn(2));
            rounds.ObserveExplicitActionStart(2, 4, _ => false, _ => true);
            Assert.False(rounds.HasPlayerFinishedTurn(1)); // stale outgoing actor
        }

        [Fact]
        public void PolledPlayersSurviveProvisionalPromotionButNotAReplaySeek()
        {
            var rounds = new ActionRoundTracker();
            void Poll(long actor, int round) =>
                rounds.ObserveWithOwnedRolls(true, actor, round, 0, id => id == 99, id => id < 99);
            Poll(1, 4);
            Poll(99, 4);
            Assert.True(rounds.HasPlayerFinishedTurn(1));
            Poll(2, 4);
            Assert.False(rounds.HasPlayerFinishedTurn(1));
            Poll(3, 4);
            Assert.True(rounds.HasPlayerFinishedTurn(2));
            Poll(3, 5);
            Assert.True(rounds.HasPlayerFinishedTurn(2));
            rounds.ResetForReplaySeek(5);
            Assert.False(rounds.HasPlayerFinishedTurn(2));
        }

#if HAS_GAME_REFS
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private readonly MonsterStateTracker _tracker = new MonsterStateTracker();
        private ActionRoundTracker Rounds => Field<ActionRoundTracker>("_roundTracker");
        private T Field<T>(string name) => (T)typeof(MonsterStateTracker).GetField(name, Instance).GetValue(_tracker);
        private static void Set(object obj, string name, object value) => obj.GetType().GetField(name, Instance).SetValue(obj, value);
        private object Call(string name, params object[] args) => typeof(MonsterStateTracker).GetMethod(name, Instance).Invoke(_tracker, args);
        private void Drain() => Call("DrainLiveAttrAndRelocationQueues");
        private void Start(long id) => Call("OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = id });

        private static UpdateHeroAttrS2C Mark(int count)
        {
            var msg = new UpdateHeroAttrS2C();
            msg.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 1,
                MarkNum = new HeroMarkNumChangeS2C { PlayerId = 1, CurrNum = count, ChangeNum = -1 }
            });
            return msg;
        }

        private static UpdateHeroAttrS2C EndWithMarks(int count = 2)
        {
            var end = Mark(count);
            end.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 1,
                ModifyNum = new HeroModifyNumChangeS2C { PlayerId = 1, IsActionEnd = true }
            });
            return end;
        }

        private static GameLogic.BattlePlayerData Live(long id, int slot, int marks)
        {
            var prop = (global::Core.Unit.BattleProperty)RuntimeHelpers.GetUninitializedObject(typeof(global::Core.Unit.BattleProperty));
            prop.OnHealthStateChange(global::Core.Unit.HealthState.Full);
            Set(prop, "HP", new Tools.ReadOnlyReactiveProperty<int>(10));
            Set(prop, "MarkCount", new global::Core.PropertyData<int>(marks, 0));
            var rp = (GameLogic.RoomPlayer)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            Set(rp, "serverPlayer", new Player
            {
                Id = id, Slot = slot, Nick = "Player",
                Hero = new Hero { HeroId = 1, MarkNum = 9, Hp = 10, MaxHp = 10, NodeId = 2 }
            });
            rp.Property = prop;
            rp.NodeId = 2;
            rp.characterType = CharacterType.Hero;
            rp.UpdateChangeSlot(slot);
            var pd = (GameLogic.BattlePlayerData)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
            pd.player = rp;
            return pd;
        }

        private List<TrackedPlayer> Project(params GameLogic.BattlePlayerData[] units)
        {
            var board = new BoardGraph(new[] { new LandNodeSnapshot(2, new[] { 3 }), new LandNodeSnapshot(3, new[] { 2 }) });
            var players = new List<TrackedPlayer>();
            foreach (var unit in units)
            {
                var player = (TrackedPlayer)Call("BuildTrackedPlayer", unit, board, new PredictorSettings(), false, false, false);
                Assert.NotNull(player);
                Assert.True(player.IsAlive);
                players.Add(player);
            }
            Call("ProjectMonsterPhaseMarks", players);
            return players;
        }

        [Fact]
        public void MidMatchAttachReadsLiveMarkCountUntilAnOrdered1040SupersedesIt()
        {
            Set(_tracker, "_acceptEvents", true);
            var live = Live(1, 0, 3);
            Start(1);
            Drain();
            Assert.Equal(2, Project(live)[0].MarkNum);
            Assert.Equal(2, Project(live)[0].MarkNum); // no repeated decay in cache
            live.Property.MarkCount.property.Value = 1;
            Assert.Equal(0, Project(live)[0].MarkNum);
            Call("OnHeroAttrUpdated", Mark(2));
            Drain();
            Assert.Equal(1, Project(live)[0].MarkNum); // a negative delta is not proof of an action end
            live.Property.MarkCount.property.Value = 5;
            Assert.Equal(1, Project(live)[0].MarkNum);
            Call("OnHeroAttrUpdated", Mark(0));
            Drain();
            Assert.Equal(0, Project(live)[0].MarkNum);
            Call("ClearUnitIncarnationState", 1L, false, -1L);
            Assert.Equal(4, Project(live)[0].MarkNum);
        }

        [Fact]
        public void ConfirmedEndPreventsDoubleDecayAndOrderedExtraTurnReopensProjection()
        {
            Set(_tracker, "_acceptEvents", true);
            var live = Live(1, 0, 3);
            var end = EndWithMarks();
            Start(1);
            Call("OnHeroAttrUpdated", end);
            Drain();
            Assert.Equal(2, Project(live)[0].MarkNum);
            Assert.False(Rounds.IsMonsterPhaseFrozen);
            Start(1);
            Drain();
            Assert.Equal(1, Project(live)[0].MarkNum);
            Call("OnHeroAttrUpdated", end);
            Start(2);
            Start(1);
            Drain();
            Assert.Equal(1, Project(live)[0].MarkNum);
            Assert.True(Rounds.HasPlayerFinishedTurn(2));
        }

        [Fact]
        public void EndBeforeFirstPollSurvivesAttachButDoesNotEndAnotherActor()
        {
            Set(_tracker, "_acceptEvents", true);
            var end = EndWithMarks();
            Call("OnHeroAttrUpdated", end);
            Drain();
            Rounds.ObserveWithOwnedRolls(true, 1, 3, 0, _ => false, _ => true);
            Assert.True(Rounds.HasPlayerFinishedTurn(1));
            Start(2);
            Call("OnHeroAttrUpdated", end);
            Drain();
            Assert.False(Rounds.HasPlayerFinishedTurn(2));
            var dead = new TrackedPlayer { PlayerId = 1, IsAlive = false, MarkNum = 2 };
            Call("ProjectMonsterPhaseMarks", new List<TrackedPlayer> { dead });
            Assert.Equal(0, dead.MarkNum);
        }

        [Fact]
        public void FirstRosterUsesCurrentSlotsAndConfirmedPlayersSurviveChangeSlot()
        {
            var earlier = Live(1, 0, 2);
            var active = Live(2, 1, 2);
            var later = Live(3, 2, 2);
            Rounds.ObserveWithOwnedRolls(true, 2, 5, 0, _ => false, _ => true);
            var players = Project(earlier, later, active);
            Assert.Equal(2, players[0].MarkNum);
            Assert.Equal(1, players[1].MarkNum);
            Assert.Equal(1, players[2].MarkNum);
            active.player.Hero.ActionEnd = true;
            Assert.Equal(2, Project(active)[0].MarkNum);
            Rounds.ObserveExplicitActionStart(1, 5, _ => false, _ => true);
            active.player.UpdateChangeSlot(3);
            Assert.Equal(2, Project(active, earlier)[0].MarkNum);
            Rounds.ObserveExplicitActionStart(2, 5, _ => false, _ => true);
            Assert.Equal(1, Project(active)[0].MarkNum); // stale true from previous turn
            Rounds.FreezeMonsterPhase();
            Assert.Equal(2, Project(active)[0].MarkNum);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(2)]
        public void SnapshotReseedsActionEndAndClearsPriorMarkOverride(long previousActor)
        {
            Set(_tracker, "_acceptEvents", true);
            if (previousActor > 0)
                Rounds.ObserveWithOwnedRolls(true, previousActor, 3, 0, _ => false, _ => true);
            Call("OnHeroAttrUpdated", Mark(1));
            Drain();
            var room = new Room { Round = 3, State = Room.Types.State.Running };
            room.Players.Add(new Player { Id = 1, Hero = new Hero { HeroId = 1, ActionEnd = true, MarkNum = 2 } });
            Call("OnFullRoomSnapshotNotify", room);
            Drain();
            Rounds.ObserveWithOwnedRolls(true, 1, 3, 0, _ => false, _ => true);
            var live = Live(1, 0, 2);
            live.player.Hero.ActionEnd = true;
            Assert.Equal(2, Project(live)[0].MarkNum);
            Rounds.ObserveExplicitRoundChange(4);
            Assert.Equal(1, Project(live)[0].MarkNum);
        }

        private void ReplayPlayer(bool ended, int uniqueNum = 7, int round = 3)
        {
            var room = new Room { Round = round, State = Room.Types.State.Running };
            room.Players.Add(new Player { Id = 1, Hero = new Hero
            {
                HeroId = 1, UniqueNum = uniqueNum, Hp = 10, MaxHp = 10, ActionEnd = ended, MarkNum = 1
            } });
            Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C { Room = room, PlayerId = 1 });
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void EndAfterReplayCheckpointAllowsExtraTurnAcrossDrainBoundaries(bool drainCheckpoint, bool drainEnd)
        {
            Set(_tracker, "_acceptEvents", true);
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 3 });
            Start(1);
            Drain();
            int priorTurn = Rounds.TurnSequence;
            ReplayPlayer(false);
            if (drainCheckpoint) Drain();
            Call("OnHeroAttrUpdated", EndWithMarks());
            if (drainEnd) Drain();
            Start(1);
            Drain();
            Assert.Equal(priorTurn + 1, Rounds.TurnSequence);
            Assert.False(Rounds.HasPlayerFinishedTurn(1));
            Assert.Equal(1, Project(Live(1, 0, 5))[0].MarkNum);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CompletedFullRoomSyncAllowsSamePlayerStartExactlyOnce(bool split)
        {
            Set(_tracker, "_acceptEvents", true);
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 3 });
            Start(1);
            Drain();
            int priorTurn = Rounds.TurnSequence;
            var live = Live(1, 0, 1);
            live.player.Hero.MarkNum = 1;
            live.player.Hero.ActionEnd = true;
            var room = new Room { Round = 3, State = Room.Types.State.Running };
            room.Players.Add(new Player { Id = 1, Hero = live.player.Hero });
            Call("OnFullRoomSnapshotNotify", room);
            if (split)
            {
                Drain();
                Assert.Equal(1, Project(live)[0].MarkNum);
            }
            Start(1);
            Drain();
            Assert.Equal(priorTurn + 1, Rounds.TurnSequence);
            Assert.False(Rounds.HasPlayerFinishedTurn(1));
            Assert.Equal(0, Project(live)[0].MarkNum);
            Start(1);
            Drain();
            Assert.Equal(priorTurn + 1, Rounds.TurnSequence);
        }

        private HeroSkillMoveEffectS2C QueuePendingPlayerMark()
        {
            var move = new HeroSkillMoveEffectS2C { PlayerId = 1 };
            var tile = new HeroSkillMoveEffect();
            tile.Effects.Add(Mark(3));
            move.EffectData[2] = tile;
            Call("OnSkillMoveEffectsNotify", move);
            return move;
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        [InlineData(false, false, true)]
        [InlineData(false, true, true)]
        [InlineData(true, false, true)]
        [InlineData(true, true, true)]
        public void SupersedingUnfinishedFullSyncDoesNotReleaseDuplicateStart(
            bool drainCompleted, bool drainUnfinished, bool attrEnd = false)
        {
            Set(_tracker, "_acceptEvents", true);
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 3 });
            Start(1);
            Drain();
            int priorTurn = Rounds.TurnSequence;
            var room = new Room { Round = 3, State = Room.Types.State.Running };
            room.Players.Add(new Player { Id = 1, Hero = new Hero { HeroId = 1, ActionEnd = true } });
            if (attrEnd) Call("OnHeroAttrUpdated", EndWithMarks());
            else Call("OnFullRoomSnapshotNotify", room);
            if (drainCompleted) Drain();
            room.Players[0].Hero.ActionEnd = false;
            Call("OnFullRoomSnapshotNotify", room);
            var move = QueuePendingPlayerMark();
            if (drainUnfinished) Drain();
            Start(1);
            Drain();
            Assert.Equal(priorTurn, Rounds.TurnSequence);
            Assert.False(Rounds.HasPlayerFinishedTurn(1));
            move.EffectData.Remove(2);
            Call("OnGameMove", 1L, 2, true);
            Drain();
            Assert.Equal(3, Field<Dictionary<long, int>>("_eventMarkByUnit")[1]);
        }

        [Theory]
        [InlineData(false, 7, 0)]
        [InlineData(true, 7, 0)]
        [InlineData(false, 8, 0)]
        [InlineData(true, 8, 0)]
        [InlineData(false, 7, 1)]
        [InlineData(true, 7, 1)]
        [InlineData(false, 8, 0, true)]
        [InlineData(true, 8, 0, true)]
        [InlineData(false, 7, 0, false, true)]
        [InlineData(true, 7, 0, false, true)]
        [InlineData(false, 8, 0, false, true)]
        [InlineData(true, 8, 0, false, true)]
        [InlineData(false, 7, 1, false, true)]
        [InlineData(true, 7, 1, false, true)]
        public void FullSyncKeepsPendingTileOnlyForDuplicatePlayerStart(
            bool split, int uniqueNum, int mapIndex, bool omitIntermediate = false, bool nextRound = false)
        {
            Set(_tracker, "_acceptEvents", true);
            var room = new Room { Round = 3, State = Room.Types.State.Running };
            room.Players.Add(new Player { Id = 1, Hero = new Hero { HeroId = 1, UniqueNum = 7, NodeId = 1 } });
            Call("OnFullRoomSnapshotNotify", room);
            Start(1);
            Drain();
            if (nextRound)
            {
                room.Round = 4;
                Call("OnRoundStartNotify", new RoundStartS2C { Round = room.Round });
                Start(1);
                Drain();
            }
            int priorTurn = Rounds.TurnSequence;

            if (omitIntermediate)
            {
                room.Players[0].Hero.UniqueNum = 0;
                Call("OnFullRoomSnapshotNotify", room);
                if (split) Drain();
            }
            room.Players[0].Hero.UniqueNum = uniqueNum;
            room.MapIndex = mapIndex;
            Call("OnFullRoomSnapshotNotify", room);
            if (split) Drain();
            var move = QueuePendingPlayerMark();
            if (split) Drain();
            Start(1);
            Drain();

            bool duplicate = uniqueNum == 7 && mapIndex == 0;
            Assert.Equal(priorTurn + (duplicate ? 0 : 1), Rounds.TurnSequence);
            move.EffectData.Remove(2);
            Call("OnGameMove", 1L, 2, true);
            Drain();
            Assert.Equal(duplicate, Field<Dictionary<long, int>>("_eventMarkByUnit").TryGetValue(1, out int marks));
            if (duplicate) Assert.Equal(3, marks);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CompletedReplayCheckpointAllowsSamePlayerStartWithoutAnotherEnd(bool split)
        {
            Set(_tracker, "_acceptEvents", true);
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 3 });
            Start(1);
            Drain();
            int priorTurn = Rounds.TurnSequence;
            var live = Live(1, 0, 1);
            live.player.Hero.UniqueNum = 7;
            live.player.Hero.MarkNum = 1;
            live.player.Hero.ActionEnd = true;
            ReplayPlayer(true);
            if (split)
            {
                Drain();
                Assert.Equal(1, Project(live)[0].MarkNum);
            }
            Start(1);
            Drain();
            Assert.Equal(0, Project(live)[0].MarkNum);
            Assert.False(Rounds.HasPlayerFinishedTurn(1));
            Assert.Equal(priorTurn + 1, Rounds.TurnSequence);
            Start(1);
            Drain();
            Assert.Equal(priorTurn + 1, Rounds.TurnSequence); // duplicate 1026
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void UnfinishedReplayCheckpointKeepsRepeatedStartInCurrentTurn(bool split)
        {
            Set(_tracker, "_acceptEvents", true);
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 3 });
            Start(1);
            Drain();
            int priorTurn = Rounds.TurnSequence;
            ReplayPlayer(false);
            if (split) Drain();
            Start(1);
            Drain();
            Assert.Equal(priorTurn, Rounds.TurnSequence);
            Assert.False(Rounds.HasPlayerFinishedTurn(1));
        }

        [Theory]
        [InlineData(false, false, 7)]
        [InlineData(true, false, 7)]
        [InlineData(false, true, 7)]
        [InlineData(true, true, 7)]
        [InlineData(false, false, 8)]
        [InlineData(true, false, 8)]
        public void ReplayRewindsAnExplicitEndSinceLastCheckpointUnlessReopenedOrReplaced(
            bool split, bool extraTurn, int uniqueNum)
        {
            Set(_tracker, "_acceptEvents", true);
            Rounds.ObserveWithOwnedRolls(true, 1, 3, 0, _ => false, _ => true);
            ReplayPlayer(false);
            if (split) Drain();
            Call("OnHeroAttrUpdated", EndWithMarks(0));
            if (split)
            {
                Drain();
                Assert.True(Rounds.HasPlayerFinishedTurn(1));
            }
            if (extraTurn)
            {
                Start(1);
                if (split) Drain();
            }
            ReplayPlayer(false, uniqueNum);
            Assert.Equal(!extraTurn && uniqueNum == 7, Field<long>("_lastMoveRewindSeq") > 0);
            Drain();
            Rounds.ObserveWithOwnedRolls(true, 1, 3, 0, _ => false, _ => true);
            Assert.False(Rounds.HasPlayerFinishedTurn(1));
            var live = Live(1, 0, 1);
            live.player.Hero.UniqueNum = uniqueNum;
            live.player.Hero.MarkNum = 1;
            Assert.Equal(0, Project(live)[0].MarkNum);
        }

        private void Walk(long sn, bool end)
        {
            var move = new MoveS2C { PlayerId = 1, End = end, NodeIds = { 0, 1 } };
            Call("OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent
            {
                Id = 5028, PlayerId = 1, Sn = sn, Data = Google.Protobuf.MessageExtensions.ToByteArray(move)
            });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, false, true)]
        [InlineData(true, false, true)]
        [InlineData(false, true, true)]
        [InlineData(true, true, true)]
        public void FirstReplayInNewRoundCanRewindThatRoundsConfirmedEnd(
            bool drainEnd, bool drainStart = true, bool diceOnly = false)
        {
            Set(_tracker, "_acceptEvents", true);
            Rounds.ObserveWithOwnedRolls(true, 1, 3, 0, _ => false, _ => true);
            ReplayPlayer(false);
            Drain();
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 4 });
            if (diceOnly) Call("OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 1, MovePoint = 3 });
            else Start(1);
            if (drainStart) Drain();
            Walk(100, false);
            Walk(90, true); // stale until a rewind is observed
            Assert.True(_tracker.TryGetInFlightProtocolMove(1, 0, out _, out _, out bool before));
            Assert.False(before);
            Call("OnHeroAttrUpdated", EndWithMarks(0));
            if (drainEnd) Drain();
            ReplayPlayer(false, round: 4);
            Walk(90, true); // a previously valid lower serial from the replayed turn
            Drain();
            Rounds.ObserveWithOwnedRolls(true, 1, 4, 0, _ => false, _ => true);
            var live = Live(1, 0, 1);
            live.player.Hero.UniqueNum = 7;
            live.player.Hero.MarkNum = 1;
            Assert.Equal(0, Project(live)[0].MarkNum);
            Assert.True(_tracker.TryGetInFlightProtocolMove(1, 0, out int target, out _, out bool ended));
            Assert.True(ended);
            Assert.Equal(1, target);
        }

        private Room BeginDiceOnlyTurn(bool roster, bool advanceRound)
        {
            Set(_tracker, "_acceptEvents", true);
            var room = new Room { Round = 3, State = Room.Types.State.Running };
            room.Players.Add(new Player { Id = 1, Hero = new Hero { HeroId = 1, UniqueNum = 7, MarkNum = 1 } });
            room.Players.Add(new Player { Id = 2, Hero = new Hero { HeroId = 2, UniqueNum = 8 } });
            if (roster) Call("OnFullRoomSnapshotNotify", room);
            else Call("OnRoundStartNotify", new RoundStartS2C { Round = 3 });
            Start(advanceRound ? 1 : 2);
            Drain();
            if (advanceRound)
            {
                room.Round = 4;
                Call("OnRoundStartNotify", new RoundStartS2C { Round = 4 });
            }
            RollPlayerOne(3);
            return room;
        }

        private void RollPlayerOne(int steps) =>
            Call("OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 1, MovePoint = steps });

        [Theory]
        [InlineData(true, false, false)]
        [InlineData(true, true, false)]
        [InlineData(false, false, false)]
        [InlineData(false, true, false)]
        [InlineData(true, false, true)]
        [InlineData(true, true, true)]
        public void SameRoundRollRewindsOnlyForIncomingPlayerEnd(bool roster, bool split, bool unrelated)
        {
            var room = BeginDiceOnlyTurn(roster, advanceRound: false);
            if (split) Drain();
            Walk(100, false);
            var end = EndWithMarks(0);
            if (unrelated)
            {
                end.EffectDatas.RemoveAt(0);
                end.EffectDatas[0].PlayerId = 2;
                end.EffectDatas[0].ModifyNum.PlayerId = 2;
            }
            Call("OnHeroAttrUpdated", end);
            if (split) Drain();
            Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C { Room = room, PlayerId = 1 });
            Walk(90, true);
            bool accepted = _tracker.TryGetInFlightProtocolMove(1, 0, out _, out _, out bool landed) && landed;
            Drain();
            Assert.Equal(!unrelated, accepted);
            Assert.False(Rounds.HasPlayerFinishedTurn(1));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        [InlineData(false, false)]
        [InlineData(true, false)]
        public void ExplicitExtraStartAfterRollOnlyEndAcceptsSameDiceValueOnce(bool split, bool endBeforeStart = true)
        {
            BeginDiceOnlyTurn(roster: true, advanceRound: false);
            if (endBeforeStart) Call("OnHeroAttrUpdated", EndWithMarks(1));
            if (split)
            {
                Drain();
                Call("DrainDiceQueue");
            }
            int priorTurn = Rounds.TurnSequence;
            Start(1);
            RollPlayerOne(3); // a new roll only if 1040 already ended the first one
            Start(1); // duplicate start
            RollPlayerOne(3);
            Drain();
            Assert.Equal(endBeforeStart ? 2 : 1, Field<int>("_totalDiceSeq"));
            Call("DrainDiceQueue");
            var rolls = (System.Collections.IList)Field<System.Collections.IDictionary>("_pendingDiceByOwner")[1L];
            Rounds.ObserveWithOwnedRolls(true, 1, 3, rolls.Count, _ => false, _ => true);
            Assert.Equal(priorTurn + 1, Rounds.TurnSequence);
            Assert.Single(rolls);
            Assert.False(Rounds.HasPlayerFinishedTurn(1));
        }

        [Theory]
        [InlineData(false, true, false)]
        [InlineData(false, true, true)]
        [InlineData(true, true, false)]
        [InlineData(true, true, true)]
        [InlineData(false, false, false)]
        [InlineData(true, false, false)]
        public void PollingABufferedRollKeepsItsLaterEndUntilTheNextRoll(bool advanceRound, bool roster, bool split)
        {
            var room = BeginDiceOnlyTurn(roster, advanceRound);
            QueuePendingPlayerMark();
            if (split) Drain();
            Call("OnHeroAttrUpdated", EndWithMarks(1));
            RollPlayerOne(3); // rebroadcast of the same roll
            Drain();
            Assert.Equal(1, Field<int>("_totalDiceSeq"));
            Rounds.ObserveWithOwnedRolls(true, 1, room.Round, 1, _ => false, _ => true);
            var live = Live(1, 0, 1);
            live.player.Hero.UniqueNum = 7;
            Assert.Equal(1, Project(live)[0].MarkNum);
            Assert.True(Rounds.HasPlayerFinishedTurn(1));

            RollPlayerOne(4);
            QueuePendingPlayerMark(); // the new bundle would flush any unreached tiles left from the previous turn
            Drain();
            Rounds.ObserveWithOwnedRolls(true, 1, room.Round, 1, _ => false, _ => true);
            Assert.Equal(0, Project(live)[0].MarkNum);
            Assert.False(Rounds.HasPlayerFinishedTurn(1));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ReturningAfterAnotherPlayersRollDiscardsOnlyTheFinishedTurn(bool split)
        {
            Set(_tracker, "_acceptEvents", true);
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 3 });
            RollPlayerOne(3);
            Call("OnHeroAttrUpdated", EndWithMarks(1));
            Call("OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 2, MovePoint = 5 });
            if (split)
            {
                Drain();
                Call("DrainDiceQueue");
                Assert.Single((System.Collections.IList)Field<System.Collections.IDictionary>("_pendingDiceByOwner")[1L]);
            }
            Start(1);
            RollPlayerOne(4);
            Drain();
            Call("DrainDiceQueue");
            var rolls = (System.Collections.IList)Field<System.Collections.IDictionary>("_pendingDiceByOwner")[1L];
            int turn = Rounds.TurnSequence;
            Rounds.ObserveWithOwnedRolls(true, 1, 3, rolls.Count, _ => false, _ => true);
            Assert.Equal(turn, Rounds.TurnSequence);
            Assert.Single(rolls);
            Assert.False(Rounds.HasPlayerFinishedTurn(1));
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void DelayedPollKeepsItsOwnersEndUntilAnotherRollByThatOwner(bool split, bool returnBeforePoll)
        {
            Set(_tracker, "_acceptEvents", true);
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 3 });
            RollPlayerOne(3);
            Call("OnHeroAttrUpdated", EndWithMarks(1));
            if (split)
            {
                Drain();
                Call("DrainDiceQueue");
            }
            Call("OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 2, MovePoint = 5 });
            if (returnBeforePoll) RollPlayerOne(4);
            Drain();
            Call("DrainDiceQueue");
            var pending = Field<System.Collections.IDictionary>("_pendingDiceByOwner");
            Assert.Single((System.Collections.IList)pending[2L]);
            var rolls = (System.Collections.IList)pending[1L];
            Assert.Equal(returnBeforePoll ? 2 : 1, rolls.Count);
            Rounds.ObserveWithOwnedRolls(true, 1, 3, rolls.Count, _ => false, _ => true);
            pending.Remove(1L); // the poll consumes only its owner's rolls
            var live = Live(1, 0, 1);
            Assert.Equal(returnBeforePoll ? 0 : 1, Project(live)[0].MarkNum);
            Assert.Equal(!returnBeforePoll, Rounds.HasPlayerFinishedTurn(1));
            if (returnBeforePoll) return;
            Assert.Equal(2L, Rounds.PendingRollActorId);

            RollPlayerOne(4);
            Drain();
            Call("DrainDiceQueue");
            rolls = (System.Collections.IList)pending[1L];
            Assert.Single(rolls);
            Rounds.ObserveWithOwnedRolls(true, 1, 3, rolls.Count, _ => false, _ => true);
            Assert.Equal(0, Project(live)[0].MarkNum);
            Assert.False(Rounds.HasPlayerFinishedTurn(1));
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void UnrelatedPlayerEndDoesNotRewindActiveReplay(bool drainCheckpoint, bool drainEnd)
        {
            Set(_tracker, "_acceptEvents", true);
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 3 });
            Start(2);
            Drain();
            var room = new Room { Round = 3, State = Room.Types.State.Running };
            room.Players.Add(new Player { Id = 1, Hero = new Hero { HeroId = 1, UniqueNum = 7 } });
            room.Players.Add(new Player { Id = 2, Hero = new Hero { HeroId = 2, UniqueNum = 8 } });
            var packet = new ReplaySnapshotS2C { Room = room, PlayerId = 2 };
            Call("OnReplaySnapshotPacket", packet);
            if (drainCheckpoint) Drain();
            long before = Field<long>("_lastMoveRewindSeq");
            Call("OnHeroAttrUpdated", EndWithMarks(0));
            if (drainEnd) Drain();
            Call("OnReplaySnapshotPacket", packet);
            Assert.Equal(before, Field<long>("_lastMoveRewindSeq"));
            Drain();
            Assert.Equal(before, Field<long>("_lastMoveRewindSeq"));
            Assert.Equal(2L, Rounds.EffectiveActiveActorId);
            Assert.False(Rounds.HasPlayerFinishedTurn(1));
        }

        [Theory]
        [InlineData(false, 7, true)]
        [InlineData(false, 7, false)]
        [InlineData(false, 0, true)]
        [InlineData(true, 7, true)]
        [InlineData(true, 8, true)]
        [InlineData(true, 0, true)]
        public void FirstCheckpointAfterAttachReconcilesOnlyTheSamePresentPlayer(
            bool interactive, int incomingUnique, bool drainEnd)
        {
            Set(_tracker, "_acceptEvents", true);
            var room = new Room { Round = 3, State = Room.Types.State.Running };
            if (interactive)
            {
                var live = Live(1, 0, 1);
                live.player.Hero.UniqueNum = 7;
                live.player.Hero.MarkNum = 1;
                live.player.Hero.ActionEnd = true;
                Assert.False(_tracker.ObserveReplaySessionState(true, 1, 100, live.player, room, 3));
                Assert.True(_tracker.ObserveReplaySessionState(true, 2, 20, live.player, room, 3));
                Drain();
                Rounds.ObserveWithOwnedRolls(true, 1, 3, 0, _ => false, _ => true);
                Assert.Equal(1, Project(live)[0].MarkNum);
                Call("PublishCompletedMonsterIdentities");
            }
            else
            {
                Call("OnRoundStartNotify", new RoundStartS2C { Round = 3 });
                Start(1);
                Drain();
                Call("OnHeroAttrUpdated", EndWithMarks(0));
                if (drainEnd) Drain();
            }

            Walk(100, false);
            if (incomingUnique > 0) ReplayPlayer(false, incomingUnique);
            else
            {
                room.Players.Add(new Player { Id = 2, Hero = new Hero { HeroId = 2, UniqueNum = 9 } });
                Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C { Room = room, PlayerId = 2 });
            }
            Walk(90, true);
            bool acceptedReplay = _tracker.TryGetInFlightProtocolMove(1, 0, out _, out _, out bool ended) && ended;
            Drain();
            if (incomingUnique > 0)
            {
                Rounds.ObserveWithOwnedRolls(true, 1, 3, 0, _ => false, _ => true);
                var next = Live(1, 0, 1);
                next.player.Hero.UniqueNum = incomingUnique;
                next.player.Hero.MarkNum = 1;
                Assert.Equal(0, Project(next)[0].MarkNum);
            }
            Assert.Equal(incomingUnique == 7, acceptedReplay);
        }

        [Fact]
        public void InteractiveReplaySeekBindsEndedPlayerOnceBeforeExtraTurn()
        {
            Set(_tracker, "_acceptEvents", true);
            var live = Live(1, 0, 1);
            var room = new Room { Round = 3, State = Room.Types.State.Running };
            Assert.False(_tracker.ObserveReplaySessionState(true, 1, 100, live.player, room, 3));
            live.player.Hero.MarkNum = 1;
            live.player.Hero.ActionEnd = true;
            Assert.True(_tracker.ObserveReplaySessionState(true, 2, 20, live.player, room, 3));

            Rounds.ObserveWithOwnedRolls(true, 1, 3, 0, _ => false, _ => true);
            Assert.Equal(1, Project(live)[0].MarkNum);
            Start(1);
            Drain();
            Assert.Equal(0, Project(live)[0].MarkNum);
            Assert.False(Rounds.HasPlayerFinishedTurn(1));
        }

        [Theory]
        [InlineData(false, 7)]
        [InlineData(true, 7)]
        [InlineData(false, 8)]
        [InlineData(true, 8)]
        [InlineData(false, 8, true)]
        [InlineData(true, 8, true)]
        [InlineData(true, 7, true)]
        public void ReplayPlayerActionEndRegressionRewindsOnlyTheSameIncarnation(bool split, int uniqueNum, bool omitIntermediate = false)
        {
            Set(_tracker, "_acceptEvents", true);
            Rounds.ObserveWithOwnedRolls(true, 1, 3, 0, _ => false, _ => true);
            ReplayPlayer(true);
            if (split)
            {
                Drain();
                Assert.True(Rounds.HasPlayerFinishedTurn(1));
            }
            if (omitIntermediate)
            {
                ReplayPlayer(true, uniqueNum: 0);
                if (split) Drain();
            }
            ReplayPlayer(false, uniqueNum);
            Assert.Equal(uniqueNum == 7, Field<long>("_lastMoveRewindSeq") > 0);
            Drain();
            Rounds.ObserveWithOwnedRolls(true, 1, 3, 0, _ => false, _ => true);
            Assert.False(Rounds.HasPlayerFinishedTurn(1));
            Assert.Equal(0, Project(Live(1, 0, 1))[0].MarkNum);
        }

        [Theory]
        [InlineData(7, false)]
        [InlineData(7, true)]
        [InlineData(8, false)]
        [InlineData(8, true)]
        [InlineData(7, false, true)]
        [InlineData(7, true, true)]
        public void DeferredMarkOnlyFollowsTheSamePlayerAcrossCheckpoint(int nextUnique, bool split, bool endBefore = false)
        {
            Set(_tracker, "_acceptEvents", true);
            Rounds.ObserveWithOwnedRolls(true, 1, 3, 0, _ => false, _ => true);
            ReplayPlayer(false);
            Drain();
            var move = QueuePendingPlayerMark();
            if (endBefore) Call("OnGameMove", 1L, 2, true);
            if (split) Drain();
            ReplayPlayer(false, nextUnique);
            if (split) Drain();

            var live = Live(1, 0, 1);
            live.player.Hero.UniqueNum = nextUnique;
            move.EffectData.Remove(2);
            Call("OnGameMove", 1L, 2, true);
            Drain();
            Assert.Equal(nextUnique == 7 && !endBefore ? 2 : 0, Project(live)[0].MarkNum);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void UnboundMarkSurvivesNextActionStart(bool split)
        {
            Set(_tracker, "_acceptEvents", true);
            var move = new HeroSkillMoveEffectS2C();
            var tile = new HeroSkillMoveEffect();
            tile.Effects.Add(Mark(2));
            move.EffectData[0] = tile;
            Call("OnSkillMoveEffectsNotify", move);
            if (split) Drain();
            Start(1);
            Drain();
            Assert.Equal(1, Project(Live(1, 0, 0))[0].MarkNum);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void LiveActionEndAloneAllowsOneExtraStart(bool withSnapshot)
        {
            Set(_tracker, "_acceptEvents", true);
            var live = Live(1, 0, 1);
            live.player.Hero.MarkNum = 1;
            if (withSnapshot)
            {
                var room = new Room { Round = 3, State = Room.Types.State.Running };
                room.Players.Add(new Player { Id = 1, Hero = live.player.Hero });
                Call("OnFullRoomSnapshotNotify", room);
            }
            Start(1);
            Drain();
            int priorTurn = Rounds.TurnSequence;
            Assert.Equal(0, Project(live)[0].MarkNum);
            live.player.Hero.ActionEnd = true;
            Assert.Equal(1, Project(live)[0].MarkNum);

            Start(1);
            Start(1);
            Drain();
            live.player.Hero.ActionEnd = false;
            Assert.Equal(0, Project(live)[0].MarkNum);
            Assert.Equal(priorTurn + 1, Rounds.TurnSequence);
            Start(1);
            Drain();
            Assert.Equal(priorTurn + 1, Rounds.TurnSequence);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void LiveEndCannotReopenANewerUnfinishedSync(bool queuedBeforePoll)
        {
            Set(_tracker, "_acceptEvents", true);
            var live = Live(1, 0, 1);
            var room = new Room { Round = 3, State = Room.Types.State.Running };
            room.Players.Add(new Player { Id = 1, Hero = new Hero { HeroId = 1 } });
            Call("OnFullRoomSnapshotNotify", room);
            Start(1);
            Drain();
            int priorTurn = Rounds.TurnSequence;
            Project(live);
            if (queuedBeforePoll) Call("OnFullRoomSnapshotNotify", room);
            live.player.Hero.ActionEnd = true;
            Project(live);
            Call("PublishCompletedMonsterIdentities");
            if (!queuedBeforePoll) Call("OnFullRoomSnapshotNotify", room);

            Start(1);
            Drain();
            Assert.Equal(priorTurn, Rounds.TurnSequence);
            Assert.False(Rounds.HasPlayerFinishedTurn(1));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void CheckpointConsumedRollCannotAbsorbTheNextTurn(long checkpointActor)
        {
            var room = BeginDiceOnlyTurn(roster: true, advanceRound: false);
            Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C { PlayerId = checkpointActor, Room = room });
            Drain();
            Rounds.ObserveWithOwnedRolls(true, 1, 3, 0, _ => false, _ => true);
            var live = Live(1, 0, 1);
            live.player.Hero.UniqueNum = 7;
            Assert.Equal(0, Project(live)[0].MarkNum);
            int prior = Rounds.TurnSequence;
            Call("OnHeroAttrUpdated", Mark(1));
            RollPlayerOne(4);
            Drain();
            Call("DrainDiceQueue");
            var rolls = (System.Collections.IList)Field<System.Collections.IDictionary>("_pendingDiceByOwner")[1L];
            Assert.Single(rolls);
            Rounds.ObserveWithOwnedRolls(true, 1, 3, rolls.Count, _ => false, _ => true);
            live.player.Hero.ActionEnd = true;
            Assert.Equal(0, Project(live)[0].MarkNum);
            Assert.Equal(prior + 1, Rounds.TurnSequence);
        }

        [Theory]
        [InlineData(0, false)]
        [InlineData(0, true)]
        [InlineData(1, true)]
        [InlineData(0, true, true)]
        [InlineData(1, true, true)]
        [InlineData(1, false, true)]
        public void DelayedPollAfterEndedRollKeepsCheckpointEnd(long checkpointActor, bool protocolEnd, bool duplicate = false)
        {
            var room = BeginDiceOnlyTurn(roster: true, advanceRound: false);
            if (protocolEnd) Call("OnHeroAttrUpdated", EndWithMarks(1));
            room.Players[0].Hero.ActionEnd = true;
            Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C { PlayerId = checkpointActor, Room = room });
            Drain();
            if (duplicate)
            {
                RollPlayerOne(3);
                Drain();
                Assert.Equal(1, Field<int>("_totalDiceSeq"));
            }
            Rounds.ObserveWithOwnedRolls(true, 1, 3, 0, _ => false, _ => true);
            var live = Live(1, 0, 1);
            live.player.Hero.UniqueNum = 7;
            Assert.Equal(1, Project(live)[0].MarkNum);
            Assert.True(Rounds.HasPlayerFinishedTurn(1));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void LiveActionEndEdgeMustBelongToCurrentTurn(bool diceOnly)
        {
            Set(_tracker, "_acceptEvents", true);
            var live = Live(1, 0, 2);
            Start(1);
            Drain();
            Assert.Equal(1, Project(live)[0].MarkNum);
            int priorTurn = Rounds.TurnSequence;
            Call("OnHeroAttrUpdated", EndWithMarks());
            if (diceOnly) RollPlayerOne(3);
            else Start(1);
            Drain();
            if (diceOnly) Rounds.ObserveWithOwnedRolls(true, 1, -1, 1, _ => false, _ => true);
            live.player.Hero.ActionEnd = true;
            Assert.Equal(1, Project(live)[0].MarkNum); // delayed true from the previous turn
            Assert.Equal(priorTurn + 1, Rounds.TurnSequence);
            live.player.Hero.ActionEnd = false;
            Assert.Equal(1, Project(live)[0].MarkNum);
            live.player.Hero.ActionEnd = true;
            Assert.Equal(2, Project(live)[0].MarkNum);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void Invalidated1096RejectsEarlierOrEqualBufferedMarkButAllowsNewer1040(int gap)
        {
            Set(_tracker, "_acceptEvents", true);
            var live = Live(1, 0, 2);
            Set(live.Property, "MarkCount", null);
            Call("OnHeroAttrUpdated", Mark(4));
            long cutoff = Field<long>("_nextEventSeq") + gap;
            Set(_tracker, "_nextEventSeq", cutoff);
            Call("InvalidateUpdateHeroAttrList", new List<UpdateHeroAttrS2C> { Mark(3) }, cutoff);
            Drain();
            Assert.Null(Call("TryReadMarkNumLiveFirst", live, 1L, null, false));
            Assert.Contains(1L, Field<HashSet<long>>("_pendingMarkReseedUnits"));
            Call("OnHeroAttrUpdated", Mark(3));
            Drain();
            Assert.Equal(2, Project(live)[0].MarkNum);
            Assert.DoesNotContain(1L, Field<HashSet<long>>("_pendingMarkReseedUnits"));
        }

        [Fact]
        public void Invalidated1096RequiresFreshMarkEvidence()
        {
            Set(_tracker, "_acceptEvents", true);
            Set(_tracker, "_hasSeenFreshFullSnapshot", true);
            var live = Live(1, 0, 2);
            Call("OnHeroAttrUpdated", Mark(4));
            Drain();
            Call("InvalidateUpdateHeroAttrList", new List<UpdateHeroAttrS2C> { Mark(3) }, long.MaxValue);
            Set(live.Property, "NotSelect", new Tools.ReadOnlyReactiveProperty<bool>(false));
            Set(live.Property, "MarkCount", null);
            Assert.Equal(0, Project(live)[0].MarkNum);
            Assert.Contains(1L, Field<HashSet<long>>("_inferredAmbiguousReseedUnits"));
            Set(live.Property, "MarkCount", new global::Core.PropertyData<int>(2, 0));
            Assert.Equal(1, Project(live)[0].MarkNum);
            Assert.DoesNotContain(1L, Field<HashSet<long>>("_inferredAmbiguousReseedUnits"));
        }
#endif
    }
}
