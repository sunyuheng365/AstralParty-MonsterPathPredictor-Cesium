#if HAS_GAME_REFS
using System;
using Action = System.Action;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using MonsterPathPredictor.Core;
using MonsterPathPredictor.Runtime;
using party.model;
using party.protocol;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    public sealed class AuditW5TrackerLifecycleTests
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private static T Get<T>(object target, string name) => (T)target.GetType().GetField(name, Instance).GetValue(target);
        private static void Set(object target, string name, object value) => target.GetType().GetField(name, Instance).SetValue(target, value);
        private static object Call(object target, string name, params object[] args) => target.GetType().GetMethod(name, Instance).Invoke(target, args);
        private static IDictionary Map(object target, string name) => Get<IDictionary>(target, name);
        private static MonsterStateTracker Tracker()
        {
            var t = new MonsterStateTracker();
            Set(t, "_acceptEvents", true);
            Set(t, "_matchRoomId", 777L);
            Set(t, "_matchStartTime", 888L);
            return t;
        }

        private static Player Unit(long uid = 501, int hero = 1005, int unique = 1, int hp = 10, int max = 15, int node = 3) =>
            new Player { Id = uid, Hero = new Hero { HeroId = hero, Hp = hp, MaxHp = max, NodeId = node, UniqueNum = unique,
                MonsterType = Hero.Types.MonsterType.PveMonster } };

        private static Room Snapshot(params Player[] monsters)
        {
            var room = new Room { Id = 777, StartTime = 888, Round = 5, State = Room.Types.State.Running };
            foreach (var m in monsters) room.Monsters.Add(m);
            return room;
        }

        private static GameLogic.BattlePlayerData Live(Player p)
        {
            var rp = (GameLogic.RoomPlayer)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            Set(rp, "serverPlayer", p);
            var pd = (GameLogic.BattlePlayerData)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
            pd.player = rp;
            return pd;
        }

        private static void Drain(MonsterStateTracker t) => Call(t, "DrainLiveAttrAndRelocationQueues");
        private static void Spawn(MonsterStateTracker t, Player p) => Call(t, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = p });
        private static UpdateHeroAttrS2C Attr(HeroAttrEffect e)
        {
            var a = new UpdateHeroAttrS2C();
            a.EffectDatas.Add(e);
            return a;
        }
        private static void Send(MonsterStateTracker t, HeroAttrEffect e) => Call(t, "OnHeroAttrUpdated", Attr(e));
        private static HeroAttrEffect Hide(long id) => new HeroAttrEffect { PlayerId = id, Disappear = new HeroDisappearS2C { PlayerId = id } };
        private static HeroAttrEffect MoveBonus(long id, int add, long nested = 0) => new HeroAttrEffect
        {
            PlayerId = id, AddMove = new HeroAddMoveChangeS2C { PlayerId = nested > 0 ? nested : id, CurrAddMove = add }
        };

        [Fact]
        public void S01_4_WalkConsumesPriorTeleportEvenIfItsVisualWasSkipped()
        {
            var visual = HeroPositionResolver.ResolveWithEvents(null, 12, true, true, 7, false, false, null, 0, true, 7, 2, 2, true, true);
            Assert.Equal(12, visual.LandId);
            Assert.True(visual.ShouldUpdateLastSeenProto);
            var lost = HeroPositionResolver.ResolveWithEvents(null, -1, false, true, 7, false, false, null, 7, true, 7, 2, 2, true, true);
            Assert.False(lost.ConfirmedOnCurrentLayout);
            var next = HeroPositionResolver.ResolveWithEvents(null, -1, false, true, 22, false, false, null, 7, true, 22, 3, 2, true, true);
            Assert.Equal(22, next.LandId);
        }

        [Fact]
        public void S05_1_FirstSeenInReconnectBatchNeverWaitsForReplacement()
        {
            var r = new RosterReconnectReconciler();
            r.Reconcile(new[] { (1L, new object()) }, out _, out _);
            var batch = new[] { (1L, new object()), (2L, new object()) };
            r.Reconcile(batch, out bool reset, out _);
            Assert.True(reset);
            r.Reconcile(batch, out reset, out _);
            Assert.False(reset);
            Assert.False(r.IsAwaitingReplacement(2));
        }

        [Fact]
        public void S05_2_CompactedClosedPayloadRemainsAnAmbiguousReplacement()
        {
            var t = Tracker();
            Set(t, "_presenceCompactionThreshold", 2);
            var old = Unit();
            Get<RosterReconnectReconciler>(t, "_reconnectReconciler").Reconcile(new[] { (501L, (object)old.Hero) }, out _, out _);
            Spawn(t, old);
            Send(t, Hide(501));
            Spawn(t, Unit());
            Drain(t);
            Assert.True(Get<UnitPresenceLedger>(t, "_presenceLedger").IsMarkedDisappeared(501));
            Assert.True(Map(t, "_ambiguousDuplicateSpawnByUnit").Contains(501L));
            Assert.False((bool)Call(t, "TryResolvePendingAmbiguousSpawn", 501L, Live(old), 1d));
            Assert.True((bool)Call(t, "TryResolvePendingAmbiguousSpawn", 501L, Live(Unit()), 1d));
            Assert.False(Get<UnitPresenceLedger>(t, "_presenceLedger").IsMarkedDisappeared(501));
        }

        [Theory]
        [InlineData(1, true)]
        [InlineData(98, false)]
        public void S05_3_ImplicitCastConfirmedBySnapshotRejectsLaterFallback(int cd, bool known)
        {
            var c = new MonsterSkillCooldownTracker();
            Assert.True(c.TryRecordCast(501, 1004, 100401, 0, 5, 1, isSentinel: true, isExplicitPayload: false));
            var kind = known ? MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.ExplicitKnown :
                MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.ExplicitSentinel;
            c.ReplaceFromFullSnapshotDetailed(2, 5, new[] { (501L, 1004, 100401, cd, known, kind, true) });
            Assert.False(c.TryRecordCast(501, 1004, 100401, 3, 5, 3, isExplicitPayload: false));
            Assert.Equal(known, c.TryGetRemaining(501, 5, out int remaining));
            Assert.Equal(known ? 1 : -1, remaining);
            Assert.Equal(known, c.TryGetRemaining(501, 6, out remaining));
            Assert.Equal(known ? 0 : -1, remaining);
        }

        [Theory]
        [InlineData(1, true)]
        [InlineData(98, false)]
        public void S05_3_SdkCastAndExplicitSnapshotInOneDrainProtectAgainst5056(int cd, bool known)
        {
            var t = Tracker();
            var room = Snapshot(Unit(hero: 1004));
            Call(t, "OnFullRoomSnapshotNotify", room);
            Drain(t);
            Call(t, "OnSkillUsed", 501L, 100401);
            room.Monsters[0].Hero.SkillCds[100401] = cd;
            Call(t, "OnFullRoomSnapshotNotify", room);
            var cast = new UseEffectCardS2C { PlayerId = 501, UseSkill = true, SkillId = 100401 };
            Call(t, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent
            {
                Id = 5056, PlayerId = 501, Data = Google.Protobuf.MessageExtensions.ToByteArray(cast)
            });
            Drain(t);
            var c = Get<MonsterSkillCooldownTracker>(t, "_skillCooldownTracker");
            Assert.Equal(known, c.TryGetRemaining(501, 5, out int remaining));
            Assert.Equal(known ? 1 : -1, remaining);
            Assert.Equal(known, c.TryGetRemaining(501, 6, out remaining));
            Assert.Equal(known ? 0 : -1, remaining);
        }

        [Fact]
        public void S05_5_OnlyNewerAuthoritativeCastRepairsUnitOverflow()
        {
            var c = new MonsterSkillCooldownTracker();
            c.MarkQueueOverflowForUnit(501, 100);
            c.MarkQueueOverflowForUnit(501, 90);
            c.RecordCast(501, 1045, 104501, 4, 5, 99);
            Assert.False(c.TryGetRemaining(501, 5, out _));
            c.RecordCast(501, 1045, 104501, 4, 5, 101);
            Assert.True(c.TryGetRemaining(501, 5, out int now));
            Assert.Equal(4, now);
            Assert.True(c.TryGetRemaining(501, 6, out int later));
            Assert.Equal(3, later);
        }

        [Theory]
        [InlineData(false, 0)]
        [InlineData(true, 0)]
        [InlineData(true, 1)]
        [InlineData(true, 2)]
        public void S05_6_DelayedShieldHonorsAttentionAndExpiry(bool delayed, int boundary)
        {
            var ledger = new LiveBuffMap();
            var shield = new[] { new LiveBuffEntry(10, 1071101, 0, 0) };
            if (!delayed) ledger.ApplyFullReplace(shield);
            ledger.ApplyOperation(1, new[] { new LiveBuffEntry(11, 10711103, 0, 107301) });
            if (boundary == 1) ledger.ExpirePendingAlanaShieldAttention();
            if (boundary == 2) ledger.ApplyOperation(1, new[] { new LiveBuffEntry(12, 111, 0, 0) });
            if (delayed) ledger.SeedBaselineIfIncomplete(shield);
            ledger.ApplyOperation(0, Array.Empty<LiveBuffEntry>());
            Assert.Equal(boundary == 0, ledger.ContainsBuff(10711103));
        }

        [Fact]
        public void S07_8_AmbiguousRespawnKeepsLaterMovementOnLiveConfirmation()
        {
            var t = Tracker();
            var old = Unit();
            Spawn(t, old);
            Drain(t);
            Set(Memory(t, 501), "LastHeroRef", old.Hero);
            Call(t, "RetireMonster", 501L, 1d, false, Get<long>(t, "_lastDrainedPresenceSeq"));
            Spawn(t, Unit());
            Send(t, MoveBonus(501, 3));
            Drain(t);
            Assert.True((bool)Call(t, "TryResolvePendingAmbiguousSpawn", 501L, Live(Unit()), 2d));
            Assert.Equal((3, 0), Map(t, "_eventAddMoveByUnit")[501L]);
        }

        [Fact]
        public void S07_8_IncarnationCleanupKeepsOnlyMovementNewerThanCutoff()
        {
            var t = Tracker();
            Send(t, MoveBonus(501, 3));
            Drain(t);
            long order = (long)Map(t, "_eventAddMoveOrderSeqByUnit")[501L];
            Call(t, "ClearUnitIncarnationState", 501L, false, order - 1);
            Assert.Equal((3, 0), Map(t, "_eventAddMoveByUnit")[501L]);
            Call(t, "ClearUnitIncarnationState", 501L, false, order);
            Assert.False(Map(t, "_eventAddMoveByUnit").Contains(501L));
        }

        [Fact]
        public void S07_11_InvalidMoveUsesOuterRecipient()
        {
            var t = Tracker();
            Send(t, MoveBonus(501, 5));
            Send(t, MoveBonus(502, 7));
            Drain(t);
            Call(t, "InvalidateUpdateHeroAttrList", new List<UpdateHeroAttrS2C> { Attr(MoveBonus(501, 0, 502)) }, 100L);
            Assert.False(Map(t, "_eventAddMoveByUnit").Contains(501L));
            Assert.Equal((7, 0), Map(t, "_eventAddMoveByUnit")[502L]);
        }

        private static object Memory(MonsterStateTracker t, long id)
        {
            var mem = Activator.CreateInstance(typeof(MonsterStateTracker).GetNestedType("MonsterMemory", BindingFlags.NonPublic));
            Map(t, "_memories")[id] = mem;
            return mem;
        }

        private static ActionRoundTracker Rounds(MonsterStateTracker t) => Get<ActionRoundTracker>(t, "_roundTracker");
        private static void Start(MonsterStateTracker t, long id) => Call(t, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = id });
        private static void Roll(MonsterStateTracker t, long id, int amount) => Call(t, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = id, MovePoint = amount });
        private static void Walk(MonsterStateTracker t, long id, bool end, params int[] nodes)
        {
            var mv = new MoveS2C { PlayerId = id, End = end };
            foreach (int node in nodes) mv.NodeIds.Add(node);
            Call(t, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent
            {
                Id = 5028, PlayerId = id, Data = Google.Protobuf.MessageExtensions.ToByteArray(mv)
            });
        }

        private static HeroAttrEffect Hp(long id, int hp, int delta = 0, int max = 10, long nested = 0) => new HeroAttrEffect
        {
            PlayerId = id, Hp = new HeroHpChangeS2C { PlayerId = nested > 0 ? nested : id, RealHp = hp, RealChangeHp = delta, MaxHp = max }
        };

        private static HeroAttrEffect Place(long id, int node, long nested = 0) => new HeroAttrEffect
        {
            PlayerId = id, Place = new HeroPlaceChangeS2C { PlayerId = nested > 0 ? nested : id, Place = new HeroPlace { NodeId = node, BackNodeId = -1 } }
        };

        private static HeroSkillMoveEffectS2C Bundle(MonsterStateTracker t, long mover, params HeroAttrEffect[] effects)
        {
            var packet = new HeroSkillMoveEffectS2C { PlayerId = mover };
            var tile = new HeroSkillMoveEffect();
            foreach (var e in effects) tile.Effects.Add(Attr(e));
            packet.EffectData[5] = tile;
            Call(t, "OnSkillMoveEffectsNotify", packet);
            return packet;
        }

        [Fact]
        public void S01_1_OldRollDetachedAfterActionStartCannotValidateStalePoll()
        {
            var t = Tracker();
            Start(t, 501);
            Roll(t, 501, 4);
            Start(t, 502);
            Drain(t);
            Call(t, "DrainDiceQueue");
            Assert.False(Map(t, "_pendingDiceByOwner").Contains(501L));
            Assert.Equal(502, Rounds(t).EffectiveActiveActorId);
        }

        [Fact]
        public void S01_1_OutgoingPollCannotCreateProvisionalRound()
        {
            var r = new ActionRoundTracker();
            r.ObserveExplicitActionStart(501, 5, _ => true, _ => false);
            r.RecordMonsterPhaseSpawn(503);
            r.ObserveExplicitActionStart(502, 5, _ => true, _ => false);
            int turn = r.TurnSequence;
            foreach (long id in new long[] { 501, 502 })
            {
                r.ObserveWithOwnedRolls(true, id, 5, 0, _ => true, _ => false);
                Assert.Equal(5, r.EffectiveRoundNumber);
                Assert.Equal(502, r.EffectiveActiveActorId);
                Assert.True(r.HasActedThisRound(501));
                Assert.Equal(1, r.GetTailAppendOrder(503));
                Assert.Equal(turn, r.TurnSequence);
            }
        }

        private static int FirstExit(MonsterStateTracker t)
        {
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(24, new[] { 23 }), new LandNodeSnapshot(23, new[] { 22, 55, 24 }),
                new LandNodeSnapshot(22, new[] { 23 }), new LandNodeSnapshot(55, new[] { 23 })
            });
            var monster = new MonsterState
            {
                MonsterId = 501, CurrentLandId = 23, FromLandId = 24, IsNormalAggressive = true,
                IsCurrentlyMovingMidTurn = Get<bool>(t, "_activeActorSteppedThisTurn")
            };
            var plan = MonsterPathEngine.Plan(board, monster, new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 55, IsAlive = true, IsTargetable = true }
            }, new PlanOptions { MaxSteps = 1 });
            return Assert.Single(Assert.Single(plan.Forks).Exits).NextLandId;
        }

        [Fact]
        public void S01_2_ZeroRollDeduplicatesUntilActorChanges()
        {
            var t = Tracker();
            Start(t, 501);
            Roll(t, 501, 0);
            Roll(t, 501, 0);
            Assert.Equal(1, Get<int>(t, "_totalDiceSeq"));
            Start(t, 502);
            Start(t, 501);
            Roll(t, 501, 0);
            Assert.Equal(2, Get<int>(t, "_totalDiceSeq"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void S01_2_S06_10_11_DuplicatesCannotResetMovementOrRetireBundle(bool end)
        {
            var t = Tracker();
            Start(t, 501);
            Roll(t, 501, 4);
            Walk(t, 501, end, 24, 23);
            var bundle = Bundle(t, 501, Hp(502, 2));
            Drain(t);
            Assert.True((bool)Call(t, "ConsumePendingExplicitActionReset"));
            var r = Rounds(t);
            r.ObserveWithOwnedRolls(true, 501, 5, 1, _ => true, _ => false);
            int seq = r.TurnSequence;
            Set(t, "_activeActorSteppedThisTurn", true);
            Roll(t, 501, 4);
            if (!end) Start(t, 501);
            Drain(t);
            Call(t, "DrainDiceQueue");
            Assert.False((bool)Call(t, "ConsumePendingExplicitActionReset"));
            if (!end) Assert.Equal(55, FirstExit(t));
            Assert.Equal(1, Get<int>(t, "_totalDiceSeq"));
            Assert.Equal(seq, r.TurnSequence);
            Assert.True(Get<bool>(t, "_activeActorSteppedThisTurn"));
            Assert.Equal(!end, t.TryGetProtocolRemainingSteps(501, 0, out int steps));
            if (!end) Assert.Equal(3, steps);
            bundle.EffectData.Remove(5);
            Drain(t);
            Assert.Equal(2, Map(t, "_eventHpByUnit")[502L]);
        }

        [Fact]
        public void S01_3_ExplicitCheckpointActorChangeStartsExactlyOneNewTurn()
        {
            var t = Tracker();
            var room = Snapshot(Unit(), Unit(502));
            Call(t, "OnReplaySnapshotNotify", room);
            Start(t, 501);
            Drain(t);
            int seq = Rounds(t).TurnSequence;
            Set(t, "_activeActorSteppedThisTurn", true);
            Call(t, "OnReplaySnapshotPacket", new ReplaySnapshotS2C { Room = room, PlayerId = 502 });
            Drain(t);
            Assert.Equal(502, Rounds(t).EffectiveActiveActorId);
            Assert.Equal(seq + 1, Rounds(t).TurnSequence);
            Assert.False(Get<bool>(t, "_activeActorSteppedThisTurn"));
        }

        [Fact]
        public void S01_3_ContinuousCheckpointPreservesTurnAndEncounterUntilRewind()
        {
            var t = Tracker();
            var snap = Snapshot(Unit(node: 23));
            Call(t, "OnReplaySnapshotNotify", snap);
            Start(t, 501);
            Roll(t, 501, 4);
            Walk(t, 501, false, 24, 23);
            Drain(t);
            int seq = Rounds(t).TurnSequence;
            var mem = Memory(t, 501);
            Set(mem, "LastLandId", 23);
            Set(mem, "StolenTurnSequence", seq);
            Set(mem, "LaunchedFightTurnSequence", seq);
            Set(t, "_activeActorStartLandId", 24);
            Set(t, "_activeActorSteppedThisTurn", true);
            Call(t, "OnReplaySnapshotPacket", new ReplaySnapshotS2C { Room = snap, PlayerId = 501 });
            Drain(t);
            Start(t, 501);
            Drain(t);
            Assert.True(t.TryGetProtocolRemainingSteps(501, 0, out int remaining));
            Assert.Equal(3, remaining);
            Assert.Equal(seq, Rounds(t).TurnSequence);
            Assert.Equal(24, Get<int>(t, "_activeActorStartLandId"));
            Assert.True(Get<bool>(t, "_activeActorSteppedThisTurn"));
            Assert.Equal(55, FirstExit(t));
            Assert.Same(mem, Map(t, "_memories")[501L]);
            Assert.Equal(seq, Get<int>(mem, "StolenTurnSequence"));
            Assert.Equal(seq, Get<int>(mem, "LaunchedFightTurnSequence"));
            snap.Round--;
            Call(t, "OnReplaySnapshotNotify", snap);
            Drain(t);
            Assert.False(Get<bool>(t, "_activeActorSteppedThisTurn"));
            Assert.Equal(22, FirstExit(t));
            Assert.Empty(Map(t, "_memories"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task S06_3_ConsumedTilePrecedesActionRetirement(bool background)
        {
            var t = Tracker();
            var packet = Bundle(t, 501, Hp(502, 2));
            Drain(t);
            packet.EffectData.Remove(5);
            if (background)
            {
                Call(t, "RecordMainThread");
                await Task.Factory.StartNew(() => Start(t, 502), TaskCreationOptions.LongRunning);
                Call(t, "RecordMainThread");
            }
            else Start(t, 502);
            Drain(t);
            Assert.Equal(2, Map(t, "_eventHpByUnit")[502L]);
        }

        [Fact]
        public void S06_12_DiceOnlyChangeRetiresUnreachedTile()
        {
            var t = Tracker();
            Start(t, 501);
            Bundle(t, 501, Hp(502, 2));
            Drain(t);
            Roll(t, 502, 6);
            Bundle(t, 502, Hp(503, 1));
            Drain(t);
            Assert.False(Map(t, "_eventHpByUnit").Contains(502L));
        }

        [Fact]
        public void S06_9_RetransmittedSnapshotSpawnCannotRewindPlacement()
        {
            var t = Tracker();
            var unit = Unit(845, 1045, 77);
            unit.Hero.SkillCds[104501] = 1;
            Call(t, "OnFullRoomSnapshotNotify", Snapshot(unit));
            Drain(t);
            Send(t, Place(845, 8));
            Drain(t);
            var positions = Map(t, "_latestLogicalLandByUnit");
            var moved = positions[845L];
            Assert.NotNull(moved);
            Spawn(t, unit);
            Drain(t);
            Assert.Equal(moved, positions[845L]);
            Assert.True(Get<MonsterSkillCooldownTracker>(t, "_skillCooldownTracker").TryGetRemaining(845, 5, out int cd));
            Assert.Equal(1, cd);
        }

        private static bool Disabled(MonsterStateTracker t, long id) => (bool)Call(t, "IsAzusa1026DisabledThisRound", id, 1026);

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void S06_4_S08_2_DeferredWritesAreFencedByReceiptIncarnation(bool flushFirst)
        {
            var t = Tracker();
            Spawn(t, Unit(926, 1026));
            Drain(t);
            Bundle(t, 501, Hp(926, 75, -25, 100),
                new HeroAttrEffect { PlayerId = 926, Atk = new HeroAtkChangeS2C { PlayerId = 926, CurrAtk = 9 } });
            if (flushFirst) Bundle(t, 502);
            Spawn(t, Unit(926, 1026, unique: 2));
            if (!flushFirst) Bundle(t, 502);
            Drain(t);
            Assert.False(Disabled(t, 926));
            Assert.False(Map(t, "_protocolLiveAtkByMonster").Contains(926L));
            Assert.False(Map(t, "_eventHpByUnit").Contains(926L));
        }

        [Theory]
        [InlineData(5, 15, true)]
        [InlineData(0, 0, false)]
        public void S06_5_FullSnapshotSeedsOnlyConfirmedHp(int hp, int cap, bool lethal)
        {
            var t = Tracker();
            Call(t, "OnFullRoomSnapshotNotify", Snapshot(Unit(hp: hp, max: cap)));
            Bundle(t, 502, Hp(501, 0, -6, 15));
            Bundle(t, 503);
            Drain(t);
            Assert.Equal(lethal, Map(t, "_arrivalLethalHpSeqByUnit").Contains(501L));
            Assert.Equal(lethal, Map(t, "_eventHpByUnit").Contains(501L));
            if (lethal) Assert.Equal(0, Map(t, "_eventHpByUnit")[501L]);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void S06_6_GlobalWakeAppliesAtSpawnSequence(bool split)
        {
            var t = Tracker();
            Call(t, "OnFullRoomSnapshotNotify", Snapshot());
            Call(t, "OnMapEventNotify", new MapEventS2C { EventId = 32009 });
            if (split) Drain(t);
            Spawn(t, Unit(hero: 1004));
            Drain(t);
            Assert.True((bool)Call(t, "IsBossKnownAwake", 501L));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void S06_7_HpOverflowDoesNotCrossFlush(bool split)
        {
            var t = Tracker();
            Bundle(t, 502, Hp(501, 3));
            Send(t, Hp(501, 8));
            if (split) Drain(t);
            Bundle(t, 503);
            if (split) Drain(t);
            Send(t, Hp(501, 0, -3));
            for (int i = 0; i < 256; i++) Send(t, Hp(1000 + i, 4));
            Drain(t);
            Assert.Equal(0, Map(t, "_eventHpByUnit")[501L]);
        }

        [Fact]
        public void S06_8_ConsumedHidePrecedesEarlierListedRelease()
        {
            var t = Tracker();
            var packet = new HeroSkillMoveEffectS2C { PlayerId = 502 };
            void Tile(int node, HeroAttrEffect e)
            {
                var attr = Attr(e);
                attr.PlayerId = 502;
                attr.Cause = new CauseOrigin { S = CauseOrigin.Types.source.Skill, Id = 12802 };
                var tile = new HeroSkillMoveEffect();
                tile.Effects.Add(attr);
                packet.EffectData[node] = tile;
            }
            Tile(5, Place(501, 38));
            Tile(6, Hide(501));
            Call(t, "OnSkillMoveEffectsNotify", packet);
            Drain(t);
            packet.EffectData.Remove(6);
            Bundle(t, 503);
            Drain(t);
            Assert.False((bool)Call(t, "IsAbsorbed", 501L));
            Assert.Equal(38, Get<int>(Map(t, "_latestLogicalLandByUnit")[501L], "Item1"));
        }

        [Fact]
        public void S06_15_AzusaAndHpBothUseOuterId()
        {
            var t = Tracker();
            Send(t, Hp(501, 75, -25, 100, 502));
            Drain(t);
            Assert.Equal(75, Map(t, "_eventHpByUnit")[501L]);
            Assert.False(Disabled(t, 502));
            Assert.True(Disabled(t, 501));
        }

        private static GameLogic.BattlePlayerData WithHp(Player p, int hp, int max)
        {
            var pd = Live(p);
            var prop = (global::Core.Unit.BattleProperty)RuntimeHelpers.GetUninitializedObject(typeof(global::Core.Unit.BattleProperty));
            Set(prop, "HP", new Tools.ReadOnlyReactiveProperty<int>(hp));
            Set(prop, "maxHP", max);
            Set(prop, "healthState", hp > 0 ? global::Core.Unit.HealthState.Full : global::Core.Unit.HealthState.Dead);
            pd.player.Property = prop;
            return pd;
        }

        private static void AssertProjectedHp(MonsterStateTracker t, GameLogic.BattlePlayerData pd, int expected, int cap)
        {
            var args = new object[] { pd, 501L, false, 0, 0, false, 0, 0, false };
            Call(t, "ReadAuthoritativeHpForProjection", args);
            Assert.Equal(expected, args[3]);
            Assert.Equal(cap, args[4]);
            Assert.True((bool)args[5]);
        }

        [Fact]
        public void S07_4_FirstWardenHitCannotUseSmallPool()
        {
            var t = Tracker();
            var p = Unit(hero: 1067, hp: 16, max: 16);
            Spawn(t, p);
            Send(t, Hp(501, 16, 0, 16));
            Drain(t);
            Send(t, Hp(501, 0, -17, 272));
            Drain(t);
            var live = WithHp(p, 133, 272);
            Call(t, "ReconcileWardenPhaseTwoHp", 501L, live);
            Assert.False(Map(t, "_eventHpByUnit").Contains(501L));
            Assert.False(Map(t, "_arrivalLethalHpSeqByUnit").Contains(501L));
            AssertProjectedHp(t, live, 133, 272);
        }

        [Fact]
        public void S07_5_DeltaBeforeFirstRevivedSampleCannotReconfirmDeath()
        {
            var t = Tracker();
            var p = Unit(hp: 13);
            Send(t, Hp(501, 1, 0, 15));
            Send(t, Hp(501, 0, -1, 15));
            Drain(t);
            Call(t, "IsHeroConfirmedLethalByEvent", 501L, WithHp(p, 0, 15));
            Send(t, Hp(501, 0, -1, 15));
            Drain(t);
            var revived = WithHp(p, 12, 15);
            for (int i = 0; i < 2; i++)
            {
                Assert.False((bool)Call(t, "IsHeroConfirmedLethalByEvent", 501L, revived));
                AssertProjectedHp(t, revived, 12, 15);
            }
            Assert.False(Map(t, "_eventHpByUnit").Contains(501L));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void S08_3_DeferredHitCannotRearmAfterTurnEnd(bool split)
        {
            var t = Tracker();
            Bundle(t, 501, Hp(926, 75, -25, 100));
            Bundle(t, 502);
            if (split)
            {
                Drain(t);
                Assert.True(Disabled(t, 926));
            }
            Start(t, 926);
            Start(t, 502);
            Drain(t);
            Assert.False(Disabled(t, 926));
        }

        private static object Pending(MonsterStateTracker t, string map, string type, long seq)
        {
            var recordType = typeof(MonsterStateTracker).GetNestedType(type, BindingFlags.NonPublic);
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(recordType));
            var item = Activator.CreateInstance(recordType);
            Set(item, "EventSeq", seq);
            list.Add(item);
            Map(t, map)[501L] = list;
            return item;
        }

        [Fact]
        public void S08_4_PursuitRetiresOlderUnmatchedTrashcan()
        {
            var t = Tracker();
            var mem = Memory(t, 501);
            var place = Pending(t, "_pendingPlaceByMonster", "SkillDisplacementRecord", 1);
            Set(place, "NewLandId", 2);
            Set(place, "BackLandId", 3);
            Set(place, "ValidatedForCurrentLayout", true);
            var pursuit = Pending(t, "_pendingPursuitByMonster", "PendingPursuitRecord", 2);
            Set(pursuit, "LandId", 3);
            Set(pursuit, "BackLandId", 2);
            Set(pursuit, "FrontNodeIds", new[] { 2 });
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(1, new[] { 2 }, false, 0, 0, 0),
                new LandNodeSnapshot(2, new[] { 1, 3 }, false, 1, 0, 0),
                new LandNodeSnapshot(3, new[] { 2 }, false, 2, 0, 0)
            });
            Assert.True((bool)Call(t, "TryConsumePendingPursuitForTile", board, 501L, mem, 3, 2, 0, pursuit));
            Assert.False(Map(t, "_pendingPlaceByMonster").Contains(501L));
            Assert.Equal(SkillMoveKind.None, Get<SkillMoveKind>(mem, "SkillMoveKind"));
        }

        [Fact]
        public void S08_6_NestedPlaceRecipientInvalidatesSteps()
        {
            var t = Tracker();
            Roll(t, 20, 5);
            Walk(t, 20, false, 0, 1, 2);
            Assert.True(t.TryGetProtocolRemainingSteps(20, 0, out int steps));
            Assert.Equal(3, steps);
            Send(t, Place(0, 4, 20));
            Assert.False(t.TryGetProtocolRemainingSteps(20, 0, out _));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void S08_7_DeferredPlaceRespectsRollOrder(bool rollFirst)
        {
            var t = Tracker();
            if (rollFirst) Roll(t, 20, 6);
            Bundle(t, 501, Place(20, 4));
            Bundle(t, 502);
            if (!rollFirst) Roll(t, 20, 6);
            Drain(t);
            Assert.Equal(!rollFirst, t.TryGetProtocolRemainingSteps(20, 0, out int steps));
            if (!rollFirst) Assert.Equal(6, steps);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void S08_8_ReplayCannotMatchExpiredHitSamples(bool split)
        {
            var t = Tracker();
            Start(t, 926);
            Send(t, Hp(926, 75, -25, 100));
            Drain(t);
            Call(t, "OnRoundStartNotify", new RoundStartS2C { Round = 5 });
            if (split) Drain(t);
            Send(t, Hp(926, 50, -25, 100));
            Drain(t);
            Assert.True(Disabled(t, 926));
            Call(t, "OnReplaySnapshotNotify", Snapshot(Unit(926, 1026, hp: 75, max: 100)));
            Drain(t);
            Assert.False(Disabled(t, 926));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void S05_4_S07_1_10_OmittedReferencesDoNotBlockOrRepopulateRoster(bool retired)
        {
            var t = Tracker();
            var rec = Get<RosterReconnectReconciler>(t, "_reconnectReconciler");
            var old = Unit();
            Call(t, "OnFullRoomSnapshotNotify", Snapshot(old, Unit(502)));
            Drain(t);
            rec.Reconcile(new[] { (501L, (object)old.Hero), (502L, (object)Unit(502).Hero) }, out _, out _);
            if (retired) rec.OnUnitRemoved(501);
            else Get<HashSet<long>>(t, "_quarantinedMonsterIds").Add(501);
            Call(t, "OnFullRoomSnapshotNotify", Snapshot(Unit(502)));
            Drain(t);
            Assert.False(rec.IsAwaitingReplacement(501));
            Assert.True(rec.IsAwaitingReplacement(502));
            Assert.True((bool)Call(t, "IsOmittedOutgoingMonster", 501L, old.Hero));
            Assert.DoesNotContain(501L, Get<HashSet<long>>(t, "_rosterAliveMonsterIds"));
            var survivor = Unit(502);
            for (int i = 0; i < 3; i++)
                rec.Reconcile(new[] { (502L, (object)survivor.Hero) }, out _, out _);
            Assert.False(rec.HasAnyAwaitingReplacement);
            Assert.False(Map(rec, "_pendingRpcOldRef").Contains(501L));
            Assert.False((bool)Call(t, "IsOmittedOutgoingMonster", 501L, Unit().Hero));
        }

        [Fact]
        public void S07_2_OmittedThenReintroducedMonsterLosesPriorTokenAndAppends()
        {
            var t = Tracker();
            Call(t, "OnFullRoomSnapshotNotify", Snapshot(Unit(), Unit(502), Unit(503)));
            Start(t, 502);
            Drain(t);
            var memory = Memory(t, 501);
            Set(memory, "SpawnSequence", 123);
            Call(t, "OnFullRoomSnapshotNotify", Snapshot(Unit(502), Unit(503)));
            Drain(t);
            Assert.True(Get<bool>(memory, "AbsentFromAuthoritativeSnapshot"));
            Call(t, "OnFullRoomSnapshotNotify", Snapshot(Unit(unique: 2), Unit(502), Unit(503)));
            Drain(t);
            Assert.False(Map(t, "_memories").Contains(501L));
            Assert.True(Rounds(t).GetTailAppendOrder(501) > 0);
        }

        [Theory]
        [InlineData(1013, 1, true)]
        [InlineData(1015, 1, false)]
        [InlineData(1013, 2, false)]
        public void S07_3_OnlyCompatibleLiveSwapsKeepWeightAndToken(int hero, int unique, bool compatible)
        {
            var t = Tracker();
            var old = Unit(hero: 1013);
            Spawn(t, old);
            Drain(t);
            var mem = Memory(t, 501);
            Set(mem, "LastHeroId", 1013);
            Set(mem, "LastActionWeight", 50);
            Set(mem, "HasConfirmedActionWeight", true);
            Set(mem, "SpawnSequence", 12);
            var rec = Get<RosterReconnectReconciler>(t, "_reconnectReconciler");
            rec.Reconcile(new[] { (501L, (object)old.Hero) }, out _, out _);
            var batch = Get<List<(long, object)>>(t, "_reconcileBuf");
            batch.Add((501L, Unit(hero: hero, unique: unique).Hero));
            rec.Reconcile(batch, Get<List<long>>(t, "_replacedUnitIdsBuf"), out bool reset, out _);
            Assert.True(reset);
            Call(t, "ReconcileLiveIncarnations");
            Assert.Equal(compatible, Map(t, "_memories").Contains(501L));
            if (compatible)
            {
                Assert.Same(mem, Map(t, "_memories")[501L]);
                Assert.Equal(50, Get<int>(mem, "LastActionWeight"));
                Assert.Equal(12, Get<int>(mem, "SpawnSequence"));
            }
        }

        [Fact]
        public void S07_9_FrozenSpawnCannotOverrideWalkDuringVisualLoss()
        {
            var t = Tracker();
            Spawn(t, Unit(node: 2));
            Drain(t);
            var mem = Memory(t, 501);
            Call(t, "OnGameMove", 501L, 1, false);
            Drain(t);
            int Fallback() => (int)Call(t, "ResolveMonsterLandAfterWalk", 501L, 2, 0);
            Assert.Equal(-1, Fallback());
            Set(mem, "LastVisualLandId", 5);
            Assert.Equal(5, Fallback());
            Send(t, Place(501, 8));
            Drain(t);
            Assert.Equal(8, Fallback());
        }

        [Fact]
        public void S08_9_DisappearedCulpritCannotRemoveWardenRestriction()
        {
            var t = Tracker();
            var ledger = new LiveBuffMap();
            ledger.ApplyFullReplace(new[] { new LiveBuffEntry(10, 10671302, 0, 0) });
            Assert.True(ledger.BuildSummary().IsTrueCulprit);
            Get<UnitPresenceLedger>(t, "_presenceLedger").MarkDisappeared(20);
            Map(t, "_unitBuffLedgers")[20L] = ledger;
            var args = new object[] { Live(Unit(20)), new BoardGraph(new[] { new LandNodeSnapshot(3, Array.Empty<int>(), false, 0, 0, 0) }),
                new PredictorSettings(), false, false, false };
            Assert.NotNull(Call(t, "BuildTrackedPlayer", args));
            Assert.False((bool)args[3]);
            Assert.True((bool)Call(t, "IsCrimeRestrictedMonster", null, null, 1067, args[3]));
        }

        private static void Combat(MonsterStateTracker t, long attacker = 501) =>
            Call(t, "OnBattleUpdate", new Battle { BattleId = 9001, Attacker = new BattleRole { PlayerId = attacker } });

        private static void Rewind(MonsterStateTracker t)
        {
            var player = new object();
            var room = new object();
            Assert.False(t.ObserveReplaySessionState(true, 1, 100, player, room, 5));
            Assert.True(t.ObserveReplaySessionState(true, 2, 20, player, room, 4));
        }

        [Fact]
        public void S06_1_S07_6_SameRoundRollbackReopensBattleAndDiscardsOldMap()
        {
            var t = Tracker();
            var snap = Snapshot(Unit());
            Call(t, "OnReplaySnapshotNotify", snap);
            Drain(t);
            Combat(t);
            Drain(t);
            Rounds(t).SeedInitialServerActionEnd(501, true, 5);
            Assert.True(Rounds(t).HasActedThisRound(501));
            Set(t, "_capturedMapIndex", 1);
            Call(t, "OnReplaySnapshotNotify", snap);
            Combat(t);
            Combat(t);
            Drain(t);
            Assert.Single(Get<IList>(t, "_markResolvedCombatsBuf"));
            Assert.Equal(-1, Get<int>(t, "_capturedMapIndex"));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void S06_1_S07_6_DeduplicateWithinReplayOccurrence(bool interactive)
        {
            var t = Tracker();
            var room = Snapshot(Unit());
            Call(t, "OnReplaySnapshotNotify", room);
            Drain(t);
            Combat(t);
            Drain(t);
            Assert.Single(Get<IList>(t, "_markResolvedCombatsBuf"));
            Call(t, "OnReplaySnapshotNotify", room);
            Combat(t);
            Drain(t);
            Assert.Empty(Get<IList>(t, "_markResolvedCombatsBuf"));
            if (interactive) Rewind(t);
            else
            {
                room.Round = 4;
                Call(t, "OnReplaySnapshotNotify", room);
            }
            Combat(t);
            Combat(t);
            Drain(t);
            Assert.Single(Get<IList>(t, "_markResolvedCombatsBuf"));
            Combat(t);
            Assert.Empty(Get<IEnumerable>(t, "_combatQueue"));
        }

        [Fact]
        public void S06_2_CombatCapturedBeforeHandoffCannotClaimNewBattleId()
        {
            var t = Tracker();
            int collection = Get<int>(t, "_collectionEpoch");
            int handoff = Get<int>(t, "_matchHandoffEpoch");
            Call(t, "ResetForNewMatch", 123L, 456L, true);
            Call(t, "PublishCombatEvent", 9001L, 501L, 0L, collection, handoff);
            Assert.Empty(Get<IEnumerable>(t, "_combatQueue"));
            Combat(t, 502);
            Combat(t, 502);
            var record = Assert.Single(Get<IEnumerable>(t, "_combatQueue"));
            Assert.Equal(502L, Get<long>(record, "AttackerId"));
        }

        private sealed class LegacyOwner
        {
            public Action Callback;
        }

        [Fact]
        public async Task S06_13_LegacyActivationSurvivesConcurrentDetach()
        {
            var slotType = typeof(RpcProtocolHookBridge).GetNestedType("Slot`1", BindingFlags.NonPublic).MakeGenericType(typeof(Action));
            var slot = Activator.CreateInstance(slotType);
            int calls = 0;
            var owner = new LegacyOwner { Callback = () => System.Threading.Interlocked.Increment(ref calls) };
            void Install() => Call(slot, "InstallLegacy", owner, "Callback", (Func<Action>)(() => owner.Callback),
                (Func<Action, Func<bool>, Action>)((orig, active) => () => { active(); orig(); }));
            Install();
            var captured = owner.Callback;
            using var barrier = new System.Threading.Barrier(2);
            var callbacks = Task.Factory.StartNew(() =>
            {
                barrier.SignalAndWait();
                for (int i = 0; i < 100000; i++) captured();
            }, TaskCreationOptions.LongRunning);
            barrier.SignalAndWait();
            for (int i = 0; i < 500; i++)
            {
                Call(slot, "RestoreAll");
                Install();
            }
            await callbacks;
            Assert.Equal(100000, calls);
        }

        private static void Transition(MonsterStateTracker t, int target) =>
            Call(t, "OnMapIndexChangedNotify", new MapIndexChangeS2C { MapId = 82012, NewIndex = target });

        [Fact]
        public void S07_7_SeekForgetsOldMapAndAllowsTransitionAgain()
        {
            var t = Tracker();
            Set(t, "_lastCapturedLandManager", new object());
            Set(t, "_capturedMapIndex", 0);
            Transition(t, 1);
            int old = t.CurrentMapTransitionVersion;
            t.MarkMapLayoutCaptured(null, old, true);
            Assert.Equal(1, Get<int>(t, "_capturedMapIndex"));
            Rewind(t);
            Assert.True(t.CurrentMapTransitionVersion > old);
            Call(t, "OnReplaySnapshotNotify", Snapshot());
            Drain(t);
            t.MarkMapLayoutCaptured(null, t.CurrentMapTransitionVersion, true);
            Assert.Equal(0, Get<int>(t, "_capturedMapIndex"));
            Set(t, "_lastCapturedLandManager", new object());
            Transition(t, 1);
            Assert.True(Get<bool>(t, "_pendingMapLayoutTransition"));
        }

        [Fact]
        public void S07_12_SeekResetsNameOrdinalsWithoutRecyclingSpawnTokens()
        {
            var t = Tracker();
            Set(t, "_nextSpawnSequence", 19);
            for (int i = 0; i < 2; i++)
            {
                Assert.Equal(1, (int)Call(t, "AllocateNameOrdinal", "X"));
                Call(t, "AllocateNameOrdinal", "X");
                if (i == 0) Rewind(t);
                else t.ObserveReplaySessionState(true, 3, 10, null, null, 3);
                Assert.Empty(Get<HashSet<string>>(t, "_disambiguatedNames"));
                Assert.Equal(19, Get<int>(t, "_nextSpawnSequence"));
            }
        }

        [Fact]
        public void S06_17_AdoptionRetainsExactIncomingIncarnationEpoch()
        {
            var t = Tracker();
            Spawn(t, Unit(777));
            Drain(t);
            var incoming = Tracker();
            Spawn(incoming, Unit());
            Send(incoming, MoveBonus(501, 3));
            foreach (var field in new[] { "_presenceEventQueue", "_liveAttrQueue" })
            {
                var records = Get<object>(incoming, field);
                foreach (var record in (IEnumerable)records)
                {
                    Set(record, "MatchRoomId", 123L);
                    Set(record, "MatchStartTime", 456L);
                    if (field == "_presenceEventQueue") ((IList)Get<object>(t, field)).Add(record);
                    else Call(Get<object>(t, field), "Enqueue", record);
                }
            }
            Call(t, "ResetForNewMatch", 123L, 456L, true);
            var epochs = Map(t, "_enqueuedUnitIncarnationEpoch");
            Assert.Single(epochs);
            Assert.Equal(1L, epochs[501L]);
        }

        [Fact]
        public void S06_17_DrainedCancellationsAndDirectHandoffsDoNotAccumulate()
        {
            var t = Tracker();
            Set(t, "_lastCapturedLandManager", new object());
            Set(t, "_capturedMapIndex", 0);
            for (int i = 0; i < 10000; i++)
            {
                Transition(t, 1);
                Transition(t, 0);
                Drain(t);
            }
            Assert.Equal(20000, t.CurrentMapTransitionVersion);
            Assert.Empty(Map(t, "_mapTransitionTargetHistoryByVersion"));
            Assert.Empty(Get<HashSet<int>>(t, "_canceledMapTransitionVersions"));
            for (int i = 0; i < 100; i++)
            {
                Spawn(t, Unit(1000 + i));
                Drain(t);
                Assert.Single(Map(t, "_enqueuedUnitIncarnationEpoch"));
                Call(t, "ResetForNewMatch", 2000L + i, 3000L + i, true);
                Assert.Empty(Map(t, "_enqueuedUnitIncarnationEpoch"));
            }
        }

        private static BuffArray LandBuff(int buffId, long key)
        {
            var buffs = new BuffArray();
            buffs.Buffs[key] = new Buff { UniqueId = key, BuffId = buffId };
            return buffs;
        }

        private static void ClearAndBrew(MonsterStateTracker t)
        {
            var changes = new LandBuffsS2C();
            changes.Buffs.Add(new LandBuffsS2C.Types.LandBuffsWrap { NodeId = 5, BuffArr = new BuffArray() });
            changes.Buffs.Add(new LandBuffsS2C.Types.LandBuffsWrap { NodeId = 6, BuffArr = LandBuff(1301206, 124) });
            Call(t, "OnLandBuffsNotify", changes);
        }

        [Fact]
        public void S08_1_InitialBoardAcknowledgementPreservesLaterClearAndBrew()
        {
            var t = Tracker();
            var room = Snapshot();
            room.LandBuffs[5] = LandBuff(210001, 123);
            Call(t, "OnFullRoomSnapshotNotify", room);
            ClearAndBrew(t);
            Drain(t);
            t.MarkMapLayoutCaptured(null, 0, true);
            Call(t, "ConfirmPendingSnapshotRoadblocksForBoard", 0);
            var stops = Get<Dictionary<int, TileStopFlags>>(t, "_protocolRoadblockByLand");
            Assert.Equal(TileStopFlags.None, stops[5]);
            Assert.Equal(MonsterDiceModel.ClassifyForcedStopLandBuff(1301206), stops[6]);
            Assert.Equal(MonsterDiceModel.ImmortalBrewHealAmount, Map(t, "_protocolBrewHealByLand")[6]);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void S08_5_OnlyTargetMapRemovalClearsDelayedSite(bool onTarget)
        {
            var t = Tracker();
            Set(t, "_lastCapturedLandManager", new object());
            Set(t, "_capturedMapIndex", 0);
            var room = Snapshot();
            room.MapIndex = 1;
            room.LandBuffs[5] = LandBuff(250001, 123);
            Call(t, "OnFullRoomSnapshotNotify", room);
            Drain(t);
            if (onTarget) Transition(t, 1);
            ClearAndBrew(t);
            Drain(t);
            if (!onTarget) Transition(t, 1);
            t.MarkMapLayoutCaptured(null, t.CurrentMapTransitionVersion, true);
            t.NotifyBoardTopologyChanged(new BoardGraph(new[] { new LandNodeSnapshot(5, new[] { 6 }), new LandNodeSnapshot(6, new[] { 5 }) }));
            Call(t, "OnHeroAttrUpdated", new UpdateHeroAttrS2C { Cause = new CauseOrigin { S = CauseOrigin.Types.source.LandBuff, Id = 123 } });
            Drain(t);
            Assert.Equal(!onTarget, Rounds(t).IsMonsterPhaseFrozen);
        }

        [Fact]
        public void S09_2_AtomicPromptCarriesActorStepsNodeAndWatermark()
        {
            var t = Tracker();
            Roll(t, 20, 5);
            Walk(t, 20, false, 0, 1, 2);
            Call(t, "HandleRawActionMovePrompt", new CesiumLoader.SDK.Gameplay.RawActionEvent
            { Id = 5027, PlayerId = 20, Sn = 42, Data = Array.Empty<byte>() }, Get<int>(t, "_collectionEpoch"));
            Assert.False(t.TryGetAtomicProtocolMovePromptSnapshot(0, out _, out _, out _, out _));
            Drain(t);
            Assert.True(t.TryGetAtomicProtocolMovePromptSnapshot(0, out var prompt, out int steps, out int node, out long seq));
            Assert.Equal(20, prompt.ActorPlayerId);
            Assert.Equal(42, prompt.ActionSn);
            Assert.Equal(3, steps);
            Assert.Equal(2, node);
            Walk(t, 20, false, 2, 3);
            // A genuinely newer 5028 walk supersedes the earlier prompt (Sn=42) until the next prompt arrives.
            Assert.False(t.TryGetAtomicProtocolMovePromptSnapshot(0, out _, out _, out _, out long supersededSeq));
            Assert.True(supersededSeq > seq);
            Call(t, "HandleRawActionMovePrompt", new CesiumLoader.SDK.Gameplay.RawActionEvent
            { Id = 5027, PlayerId = 20, Sn = 43, Data = Array.Empty<byte>() }, Get<int>(t, "_collectionEpoch"));
            Drain(t);
            Assert.True(t.TryGetAtomicProtocolMovePromptSnapshot(0, out var prompt2, out steps, out node, out long later));
            Assert.Equal(43, prompt2.ActionSn);
            Assert.Equal(2, steps);
            Assert.Equal(3, node);
            Assert.True(later > seq);
            Start(t, 21);
            Assert.False(t.TryGetAtomicProtocolMovePromptSnapshot(0, out _, out _, out _, out _));
        }
    }
}
#endif
