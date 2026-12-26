using System;
using System.Collections.Generic;
using MonsterPathPredictor.Core;
using Xunit;
#if HAS_GAME_REFS
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using CesiumLoader.SDK.Gameplay;
using MonsterPathPredictor.Runtime;
using party.model;
using party.protocol;
#endif

namespace MonsterPathPredictor.Tests
{
    public sealed class AuditR2PolishTests
    {
        private static BoardGraph Line() => new BoardGraph(new[]
        {
            new LandNodeSnapshot(0, new[] { 1 }),
            new LandNodeSnapshot(1, new[] { 0, 2 }),
            new LandNodeSnapshot(2, new[] { 1 })
        });

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void R2_2_BurstRejectsAllSupersededActorsUntilAcknowledgedOrRolled(bool acknowledge)
        {
            var rounds = new ActionRoundTracker();
            foreach (long id in new long[] { 501, 502, 503 })
                rounds.ObserveExplicitActionStart(id, 5, _ => true, _ => false);
            int turn = rounds.TurnSequence;
            foreach (long id in new long[] { 501, 502, 501 })
            {
                var stale = rounds.ObserveWithOwnedRolls(true, id, 5, 0, _ => true, _ => false);
                Assert.False(stale.BoundaryAdvanced);
                Assert.Equal(503, rounds.EffectiveActiveActorId);
                Assert.Equal(turn, rounds.TurnSequence);
                Assert.Equal(5, rounds.EffectiveRoundNumber);
            }
            if (acknowledge) rounds.ObserveWithOwnedRolls(true, 503, 5, 0, _ => true, _ => false);
            rounds.ObserveWithOwnedRolls(true, 501, 5, acknowledge ? 0 : 1, _ => true, _ => false);
            Assert.Equal(501, rounds.EffectiveActiveActorId);
            Assert.Equal(turn + 1, rounds.TurnSequence);
        }

        [Fact]
        public void R2_13_RevisitingTileDoesNotStopAgainUntilANewEncounter()
        {
            Assert.False(EncounterLocation.HasMovedPast(1, 0, 6, 7, true, 0, 0));
            Assert.True(EncounterLocation.HasMovedPast(1, 1, 7, 8, true, 0, 0));
            Assert.True(EncounterLocation.HasMovedPast(1, 0, 6, 9, false, 0, 0));
            var encounter = new EncounterLocation();
            encounter.Record(3, 10, 0, 7, 1, false);
            Assert.True(encounter.OnCurrentLand(3, 0, 7, 1));
            Assert.False(encounter.OnCurrentLand(3, 0, 8, 2));
            Assert.False(encounter.OnCurrentLand(3, 0, 9, 1));
            Assert.False(encounter.OnCurrentLand(3, 1, 7, 1));
            Assert.Null(encounter.OnCurrentLand(4, 0, 9, 1));

            var monster = new MonsterState
            {
                MonsterId = 501, HeroId = 1005, IsNormalAggressive = true, IsCurrentlyActing = true,
                CurrentLandId = 1, FromLandId = 0, FrontNodeIds = new[] { 2 },
                HasLaunchedFightThisTurn = true, EncounterOnCurrentLand = encounter.OnCurrentLand(3, 0, 9, 1)
            };
            var options = new PlanOptions { MaxSteps = 1, PostCombatMode = PostCombatMode.StopAtFirstCombat };
            var players = new List<TrackedPlayer>();
            Assert.NotEmpty(MonsterPathEngine.Plan(Line(), monster, players, options).Edges);
            encounter.Record(3, 11, 0, 9, 1, false);
            encounter.Record(3, 10, 0, 9, 1, true);
            monster.EncounterOnCurrentLand = encounter.OnCurrentLand(3, 0, 9, 1);
            Assert.True(monster.EncounterOnCurrentLand);
            Assert.Empty(MonsterPathEngine.Plan(Line(), monster, players, options).Edges);
        }

        [Theory]
        [InlineData(true, -1, 0, 0, 0)]
        [InlineData(false, 2, 3, 0, 0)]
        [InlineData(false, 2, 2, 1, 0)]
        [InlineData(false, 2, 2, 0, 1)]
        public void R2_13_UnknownLocationPublishesFalseAfterDeparture(bool moved, int createdMove,
            int move, int layout, long place)
        {
            var encounter = new EncounterLocation();
            encounter.Record(5, 12, 0, 2, -1, false);
            Assert.Null(encounter.OnCurrentLand(5, 0, 2, 0));
            bool departed = EncounterLocation.HasMovedPast(-1, -1, createdMove, move, moved, 0, place);
            encounter.Record(5, 12, 0, move, -1, departed);
            Assert.False(encounter.OnCurrentLand(5, layout, move, 1));
            Assert.False(encounter.OnCurrentLand(5, layout, move + 1, 0));
        }

#if HAS_GAME_REFS
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static T Get<T>(object obj, string field) => (T)obj.GetType().GetField(field, Instance).GetValue(obj);
        private static void Set(object obj, string field, object value) => obj.GetType().GetField(field, Instance).SetValue(obj, value);
        private static object Call(object obj, string method, params object[] args) =>
            obj.GetType().GetMethod(method, Instance).Invoke(obj, args);
        private static IDictionary Map(object obj, string field) => Get<IDictionary>(obj, field);
        private static MonsterStateTracker Tracker()
        {
            var tracker = new MonsterStateTracker();
            Set(tracker, "_acceptEvents", true);
            Set(tracker, "_matchRoomId", 777L);
            Set(tracker, "_matchStartTime", 888L);
            return tracker;
        }

        private static Player Unit(long id = 501, int heroId = 1005, int node = 0, int hp = 10) =>
            new Player { Id = id, Hero = new Hero { HeroId = heroId, NodeId = node, UniqueNum = 1,
                Hp = hp, MaxHp = heroId == 1026 ? 100 : 15,
                MonsterType = id == 20 ? default : Hero.Types.MonsterType.PveMonster } };

        private static Room Snapshot(int round = 5, params Player[] roster)
        {
            var room = new Room { Id = 777, StartTime = 888, Round = round, State = Room.Types.State.Running };
            foreach (var unit in roster)
            {
                if (unit.Id == 20) room.Players.Add(unit);
                else room.Monsters.Add(unit);
            }
            return room;
        }

        private static GameLogic.BattlePlayerData Live(Player unit)
        {
            var player = (GameLogic.RoomPlayer)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            Set(player, "serverPlayer", unit);
            var data = (GameLogic.BattlePlayerData)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
            data.player = player;
            return data;
        }

        private static void Drain(MonsterStateTracker t) => Call(t, "DrainLiveAttrAndRelocationQueues");
        private static ActionRoundTracker Rounds(MonsterStateTracker t) => Get<ActionRoundTracker>(t, "_roundTracker");
        private static void Start(MonsterStateTracker t, long id) =>
            Call(t, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = id });
        private static void Roll(MonsterStateTracker t, long id, int steps = 4) =>
            Call(t, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = id, MovePoint = steps });
        private static void Replay(MonsterStateTracker t, Room room, long actor = 0) =>
            Call(t, "OnReplaySnapshotPacket", new ReplaySnapshotS2C { PlayerId = actor, Room = room });
        private static void BattleReceipt(MonsterStateTracker t, long actor = 501) =>
            Call(t, "OnBattleUpdate", new Battle { BattleId = 9001, Attacker = new BattleRole { PlayerId = actor } });
        private static void Walk(MonsterStateTracker t, long id, bool end)
        {
            var move = new MoveS2C { PlayerId = id, End = end };
            move.NodeIds.Add(0);
            move.NodeIds.Add(1);
            Call(t, "OnRawAction", new RawActionEvent
            {
                Id = 5028, PlayerId = id, Data = Google.Protobuf.MessageExtensions.ToByteArray(move)
            });
        }

        private static UpdateHeroAttrS2C Attribute(HeroAttrEffect effect)
        {
            var attr = new UpdateHeroAttrS2C();
            attr.EffectDatas.Add(effect);
            return attr;
        }

        private static HeroAttrEffect Hp(long id, int hp, int delta, int max) =>
            new HeroAttrEffect { PlayerId = id, Hp = new HeroHpChangeS2C
                { PlayerId = id, RealHp = hp, RealChangeHp = delta, MaxHp = max } };

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void R2_1_SameRollBelongsToEachAcceptedActionExactlyOnce(bool split)
        {
            var t = Tracker();
            Start(t, 501);
            Roll(t, 501);
            Walk(t, 501, true);
            Roll(t, 501);
            Assert.Equal(1, Get<int>(t, "_totalDiceSeq"));
            if (split) Drain(t);
            Start(t, 501);
            Roll(t, 501);
            Roll(t, 501);
            Assert.False(t.TryGetProtocolRemainingSteps(501, 0, out _));
            Drain(t);
            Call(t, "DrainDiceQueue");
            Assert.Equal(2, Rounds(t).TurnSequence);
            Assert.Equal(2, Get<int>(t, "_totalDiceSeq"));
            Assert.Single((IList)Map(t, "_pendingDiceByOwner")[501L]);
            Assert.True(t.TryGetProtocolRemainingSteps(501, 0, out int remaining));
            Assert.Equal(4, remaining);
        }

        [Fact]
        public void R2_3_StalePollDoesNotReattributeCombatAtDrainedWatermark()
        {
            var t = Tracker();
            Call(t, "OnFullRoomSnapshotNotify", Snapshot(5, Unit(), Unit(502)));
            Start(t, 501);
            Drain(t);
            Call(t, "RefreshCombatCaptureAfterPoll", 5);
            Start(t, 502);
            Drain(t);
            Rounds(t).ObserveWithOwnedRolls(true, 501, 5, 0, _ => true, _ => false);
            Call(t, "PublishTurnStampIfChanged");
            Call(t, "RefreshCombatCaptureAfterPoll", 5);
            BattleReceipt(t, 502);
            object receipt = Assert.Single(Get<IEnumerable>(t, "_combatQueue"));
            Assert.Equal(0, Get<long>(receipt, "ActionStartSeqAtEvent"));
            Assert.Equal(502, Get<long>(receipt, "ActiveActorAtEvent"));
            Assert.Equal(502, Get<long>(receipt, "PublishedActorAtEvent"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void R2_4_ContinuousHeroCheckpointKeepsOnlyRemainingEdges(bool walk)
        {
            var t = Tracker();
            Call(t, "OnFullRoomSnapshotNotify", Snapshot(5, Unit(20, 101)));
            Start(t, 20);
            Roll(t, 20);
            if (walk) Walk(t, 20, false);
            Drain(t);
            int before = Rounds(t).TurnSequence;
            Replay(t, Snapshot(5, Unit(20, 101, walk ? 1 : 0)), 20);
            Drain(t);
            Assert.Equal(before, Rounds(t).TurnSequence);
            Assert.False(Rounds(t).IsMonsterPhaseFrozen);
            Assert.True(t.TryGetProtocolRemainingSteps(20, 0, out int remaining));
            Assert.Equal(walk ? 3 : 4, remaining);
            Replay(t, Snapshot(5, Unit(20, 101, 2)), 20);
            Drain(t);
            Assert.False(t.TryGetProtocolRemainingSteps(20, 0, out _));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void R2_4_HeroChangeOrMapSwitchDropsBudget(bool mapSwitch)
        {
            var t = Tracker();
            Call(t, "OnFullRoomSnapshotNotify", Snapshot(5, Unit(20, 101)));
            Start(t, 20);
            Roll(t, 20);
            Drain(t);
            int before = Rounds(t).TurnSequence;
            var next = Snapshot(5, Unit(20, mapSwitch ? 101 : 102));
            if (mapSwitch) next.MapIndex = 1;
            Replay(t, next, 20);
            Drain(t);
            Assert.False(t.TryGetProtocolRemainingSteps(20, 0, out _));
            if (!mapSwitch) Assert.True(Rounds(t).TurnSequence > before);
        }

        [Fact]
        public void R2_4_LaterWalkIsNotComparedAgainstEarlierCheckpointPosition()
        {
            var t = Tracker();
            var room = Snapshot(5, Unit(20, 101));
            Call(t, "OnFullRoomSnapshotNotify", room);
            Start(t, 20);
            Roll(t, 20);
            Drain(t);
            Replay(t, room, 20);
            Walk(t, 20, false);
            Drain(t);
            Assert.True(t.TryGetProtocolRemainingSteps(20, 0, out int remaining));
            Assert.Equal(3, remaining);
            Replay(t, Snapshot(5, Unit(20, 101, 1)), 20);
            Drain(t);
            Assert.True(t.TryGetProtocolRemainingSteps(20, 0, out remaining));
            Assert.Equal(3, remaining);
        }

        [Fact]
        public void R2_5_HandoffAndRetransmittedStartAdvanceOnlyOnce()
        {
            var t = Tracker();
            var room = Snapshot(5, Unit(), Unit(502));
            Replay(t, room);
            Start(t, 501);
            Drain(t);
            int before = Rounds(t).TurnSequence;
            Replay(t, room, 502);
            Start(t, 502);
            Drain(t);
            Assert.Equal(502, Rounds(t).EffectiveActiveActorId);
            Assert.Equal(before + 1, Rounds(t).TurnSequence);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void R2_5_RetransmissionAfterContinuousCheckpointDoesNotSplitTurn(bool split)
        {
            var t = Tracker();
            var room = Snapshot(5, Unit(node: 1));
            Replay(t, room);
            Start(t, 501);
            Roll(t, 501);
            Walk(t, 501, false);
            Drain(t);
            Call(t, "ConsumePendingExplicitActionReset");
            int before = Rounds(t).TurnSequence;
            Set(t, "_activeActorSteppedThisTurn", true);
            Replay(t, room, 501);
            if (split) Drain(t);
            Start(t, 501);
            Roll(t, 501);
            Drain(t);
            Assert.False((bool)Call(t, "ConsumePendingExplicitActionReset"));
            Assert.Equal(before, Rounds(t).TurnSequence);
            Assert.True(Get<bool>(t, "_activeActorSteppedThisTurn"));
            Assert.True(t.TryGetProtocolRemainingSteps(501, 0, out int remaining));
            Assert.Equal(3, remaining);
            Walk(t, 501, true);
            Start(t, 501);
            Drain(t);
            Assert.Equal(before + 1, Rounds(t).TurnSequence);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void R2_6_UnchangedBoardAcknowledgesRewoundRoadblocksAndLandTypes(bool sameRound)
        {
            var t = Tracker();
            Replay(t, Snapshot(5, Unit()));
            Drain(t);
            Set(t, "_capturedMapIndex", 0);
            if (sameRound) Rounds(t).SeedInitialServerActionEnd(501, true, 5);
            var room = Snapshot(sameRound ? 5 : 4, Unit());
            var buffs = new BuffArray();
            buffs.Buffs[123] = new Buff { UniqueId = 123, BuffId = 210001 };
            room.LandBuffs[1] = buffs;
            room.LandTypeOverride[2] = (int)LandType.FillingStation;
            Replay(t, room);
            Drain(t);
            Assert.Equal(-1, Get<int>(t, "_capturedMapIndex"));
            t.MarkMapLayoutCaptured(null, t.CurrentMapTransitionVersion, false);
            t.AcknowledgeBoardValidatedUpTo(Line(), 0, t.CurrentMapTransitionVersion);
            Assert.Equal(0, Get<int>(t, "_capturedMapIndex"));
            Assert.True(Map(t, "_protocolRoadblockByLand").Contains(1));
            Assert.True(Map(t, "_protocolLandTypeByLand").Contains(2));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void R2_7_RewindPreservesLaterTransitionAndHoldsItsRelocation(bool split)
        {
            var t = Tracker();
            Replay(t, Snapshot(5));
            Drain(t);
            Set(t, "_lastCapturedLandManager", new object());
            Set(t, "_capturedMapIndex", 0);
            Call(t, "OnMapIndexChangedNotify", new MapIndexChangeS2C { NewIndex = 2 });
            int old = t.CurrentMapTransitionVersion;
            Replay(t, Snapshot(4));
            if (split) Drain(t);
            Call(t, "OnMapIndexChangedNotify", new MapIndexChangeS2C { NewIndex = 1 });
            int next = t.CurrentMapTransitionVersion;
            Call(t, "OnHeroAttrUpdated", Attribute(new HeroAttrEffect
            {
                PlayerId = 20, Place = new HeroPlaceChangeS2C
                    { PlayerId = 20, Place = new HeroPlace { NodeId = 1, BackNodeId = -1 } }
            }));
            Drain(t);
            Assert.True(t.HasPendingMapLayoutTransition);
            Assert.Equal(next, t.CurrentMapTransitionVersion);
            Assert.False(Map(t, "_pendingMapTransitionTargetByVersion").Contains(old));
            Assert.Equal(1, Map(t, "_pendingMapTransitionTargetByVersion")[next]);
            Assert.Single(Get<IList>(t, "_heldTransitionRelocations"));
            Assert.False(Map(t, "_latestLogicalLandByUnit").Contains(20L));
            t.MarkMapLayoutCaptured(null, next, true);
            t.AcknowledgeBoardValidatedUpTo(Line(), t.LatestPlaceSequence, next);
            Drain(t);
            Assert.Equal(1, Get<int>(t, "_capturedMapIndex"));
            Assert.True(Map(t, "_latestLogicalLandByUnit").Contains(20L));
        }

        [Theory]
        [InlineData(5077)]
        [InlineData(5027)]
        public void R2_8_TeammateStopAndRoadSearchRequireCurrentProtocolOrigin(int promptId)
        {
            var t = Tracker();
            Roll(t, 20, 3);
            Walk(t, 20, false);
            Call(t, "HandleRawActionMovePrompt", new RawActionEvent
                { Id = promptId, PlayerId = 20, Sn = 51, Data = Array.Empty<byte>() }, Get<int>(t, "_collectionEpoch"));
            Drain(t);
            Assert.True(t.TryGetAtomicProtocolMovePromptSnapshot(0, out var prompt, out int steps, out int node, out _));
            Assert.Equal(promptId == 5077 ? ActiveMovePromptKind.StopOrContinue : ActiveMovePromptKind.Move, prompt.Kind);
            Assert.Equal(2, steps);
            Assert.Equal(1, node);
            var board = Line();
            var cache = typeof(LandingChoiceReader).GetField("_cachedBoard", BindingFlags.Static | BindingFlags.NonPublic);
            cache.SetValue(null, board);
            Assert.False(LandingChoiceReader.ValidatePromptOrigin(board, 0, true, steps, node));
            Assert.Null(cache.GetValue(null));
            Assert.True(LandingChoiceReader.ValidatePromptOrigin(board, 1, true, steps, node));
            Assert.True(LandingChoiceReader.ValidatePromptOrigin(board, 0, false, steps, node));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void R2_9_OmittedHeroCannotEnterProjectionOrPresenceUntilReplaced(bool replay)
        {
            var t = Tracker();
            var old = Unit(20, 101);
            var roster = Get<RosterReconnectReconciler>(t, "_reconnectReconciler");
            roster.Reconcile(new[] { (20L, (object)old.Hero) }, out _, out _);
            Get<HashSet<long>>(t, "_knownPlayerIds").Add(20);
            var culprits = Get<HashSet<long>>(t, "_lastAcceptedTrueCulpritIds");
            culprits.Add(20);
            culprits.Add(21);
            if (replay) Replay(t, Snapshot(5, Unit()));
            else Call(t, "OnFullRoomSnapshotNotify", Snapshot(5, Unit()));
            Drain(t);
            var present = new HashSet<long> { 20 };
            var args = new object[] { Live(old), 20L, CharacterType.Hero, old.Hero, present, null };
            Call(t, "AddRosterEntry", args);
            Assert.Contains(20L, (List<long>)args[5]);
            Assert.DoesNotContain(20L, culprits);
            Assert.Contains(21L, culprits);
            Assert.Equal(UnitPresenceStatus.ConfirmedAbsent,
                Call(t, "EvaluateHeroPresence", 20L, Live(old), Line(), false));
            Assert.Empty(present);
            Assert.Empty(Get<IList>(t, "_rosterEntriesBuf"));
            Assert.Empty(Get<IList>(t, "_reconcileBuf"));
            var fresh = Unit(20, 101);
            present.Add(20);
            Call(t, "AddRosterEntry", Live(fresh), 20L, CharacterType.Hero, fresh.Hero, present, null);
            Assert.Contains(20L, present);
            Assert.Single(Get<IList>(t, "_rosterEntriesBuf"));
            Assert.Single(Get<IList>(t, "_reconcileBuf"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void R2_10_ClosedCandidateReplaysOnlyPostSpawnAttributesOnConfirmation(bool compact)
        {
            var t = Tracker();
            if (compact) Set(t, "_presenceCompactionThreshold", 2);
            var old = Unit();
            Get<RosterReconnectReconciler>(t, "_reconnectReconciler").Reconcile(
                new[] { (501L, (object)old.Hero) }, out _, out _);
            void Spawn(Player unit) => Call(t, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = unit });
            void Bonus(int amount) => Call(t, "OnHeroAttrUpdated", Attribute(new HeroAttrEffect
                { PlayerId = 501, AddMove = new HeroAddMoveChangeS2C { PlayerId = 501, CurrAddMove = amount } }));
            Spawn(old);
            Call(t, "OnHeroAttrUpdated", Attribute(new HeroAttrEffect
                { PlayerId = 501, Disappear = new HeroDisappearS2C { PlayerId = 501 } }));
            Bonus(9);
            Spawn(Unit());
            Bonus(3);
            Drain(t);
            Assert.False((bool)Call(t, "TryResolvePendingAmbiguousSpawn", 501L, Live(old), 1d));
            Assert.False(Map(t, "_eventAddMoveByUnit").Contains(501L));
            Call(t, "OnHeroAttrUpdated", Attribute(Hp(501, 0, -2, 15)));
            Drain(t);
            Assert.True((bool)Call(t, "TryResolvePendingAmbiguousSpawn", 501L, Live(Unit()), 1d));
            Assert.Equal((3, 0), Map(t, "_eventAddMoveByUnit")[501L]);
            Assert.Equal(8, Map(t, "_eventHpByUnit")[501L]);
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, true)]
        [InlineData(false, false)]
        public void R2_11_PlayerSnapshotSeedsDeferredLethalBeforeProjection(bool replay, bool hpKnown)
        {
            var t = Tracker();
            var room = Snapshot(5, Unit(20, 101, hp: 5), Unit());
            if (!hpKnown) room.Players[0].Hero.Hp = room.Players[0].Hero.MaxHp = 0;
            if (replay) Replay(t, room);
            else Call(t, "OnFullRoomSnapshotNotify", room);
            room.Players[0].Hero.Hp = 15;
            var bundle = new HeroSkillMoveEffectS2C { PlayerId = 501 };
            var tile = new HeroSkillMoveEffect();
            tile.Effects.Add(Attribute(Hp(20, 0, -6, 15)));
            bundle.EffectData[1] = tile;
            Call(t, "OnSkillMoveEffectsNotify", bundle);
            var flush = new HeroSkillMoveEffectS2C { PlayerId = 502 };
            flush.EffectData[1] = new HeroSkillMoveEffect();
            Call(t, "OnSkillMoveEffectsNotify", flush);
            Drain(t);
            Assert.Equal(hpKnown, Map(t, "_arrivalLethalHpSeqByUnit").Contains(20L));
            Assert.Equal(hpKnown, Map(t, "_eventHpByUnit").Contains(20L));
            if (!hpKnown) return;
            Assert.Equal(0, Map(t, "_eventHpByUnit")[20L]);
            Assert.Equal(15, Map(t, "_eventMaxHpByUnit")[20L]);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void R2_12_InterleavedBattleReceiptSurvivesOnlyContinuousCheckpoint(bool rewind)
        {
            var t = Tracker();
            Replay(t, Snapshot(5, Unit()));
            Drain(t);
            Replay(t, Snapshot(5, Unit()));
            BattleReceipt(t);
            Replay(t, Snapshot(rewind ? 4 : 5, Unit()));
            Drain(t);
            Assert.Empty(Get<IList>(t, "_markResolvedCombatsBuf"));
            BattleReceipt(t);
            BattleReceipt(t);
            Drain(t);
            if (rewind) Assert.Single(Get<IList>(t, "_markResolvedCombatsBuf"));
            else Assert.Empty(Get<IList>(t, "_markResolvedCombatsBuf"));
        }

        [Theory]
        [InlineData(502, false)]
        [InlineData(502, true)]
        [InlineData(926, false)]
        [InlineData(0, false)]
        public void R2_14_ForwardRoundEndsAzusaTurnAndPreservesNewerHits(long nextActor, bool laterHit)
        {
            var t = Tracker();
            Call(t, "OnFullRoomSnapshotNotify", Snapshot(5, Unit(926, 1026, hp: 100), Unit(502)));
            Start(t, 926);
            Call(t, "OnHeroAttrUpdated", Attribute(Hp(926, 75, -25, 100)));
            Drain(t);
            bool Disabled() => (bool)Call(t, "IsAzusa1026DisabledThisRound", 926L, 1026);
            Assert.True(Disabled());
            Replay(t, Snapshot(6, Unit(926, 1026, hp: 75), Unit(502)), nextActor);
            if (laterHit) Call(t, "OnHeroAttrUpdated", Attribute(Hp(926, 50, -25, 100)));
            Drain(t);
            Assert.Equal(laterHit, Disabled());
        }
#endif
    }
}
