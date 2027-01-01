using MonsterPathPredictor.Core;
using Xunit;
#if HAS_GAME_REFS
using System.Collections.Generic;
using System.Reflection;
using MonsterPathPredictor.Runtime;
using party.model;
using party.protocol;
#endif

namespace MonsterPathPredictor.Tests
{
    public sealed class LiveCooldownUpdateTests
    {
        [Fact]
        public void LiveUpdateRequiresCurrentHeroRoundAndSequence()
        {
            var cd = new MonsterSkillCooldownTracker();
            cd.ReplaceFromFullSnapshot(10, 5, new[] { (44L, 1038, 103701, 2, true) });
            Assert.False(cd.TryApplyLiveCooldownUpdate(45, 1038, 1, 5, 10));
            Assert.False(cd.TryApplyLiveCooldownUpdate(44, 1039, 1, 5, 11)); // shared skill
            Assert.False(cd.TryApplyLiveCooldownUpdate(44, 1038, 1, 4, 12));
            Assert.False(cd.TryApplyLiveCooldownUpdate(44, 1038, 1, 5, 0));
            Assert.False(cd.TryApplyLiveCooldownUpdate(44, 1038, -1, 5, 13));
            Assert.False(cd.TryApplyLiveCooldownUpdate(44, 1038, 31, 5, 14));
            Assert.True(cd.TryGetRemaining(44, 5, out int remaining));
            Assert.Equal(2, remaining);
            Assert.True(cd.TryApplyLiveCooldownUpdate(45, 1038, 98, 5, 16));
            Assert.True(cd.ContainsEntry(45));
            Assert.False(cd.TryApplyLiveCooldownUpdate(45, 1038, 1, 5, 15));
            Assert.False(cd.TryGetRemaining(45, 5, out _));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OnlyNewerKnownPayloadRecoversLostCooldown(bool wildcard)
        {
            var cd = new MonsterSkillCooldownTracker();
            cd.RecordSpawnReady(44, 1004, 5, 1);
            if (wildcard) cd.MarkQueueOverflow(10);
            else cd.MarkQueueOverflowForUnit(44, 10);
            Assert.False(cd.TryApplyLiveCooldownUpdate(44, 1004, 1, 5, 10));
            Assert.False(cd.TryApplyLiveCooldownUpdate(44, 1004, 1, 5, 0));
            Assert.True(cd.TryApplyLiveCooldownUpdate(44, 1004, 98, 5, 11));
            Assert.False(cd.TryGetRemaining(44, 5, out _));
            Assert.True(cd.TryApplyLiveCooldownUpdate(44, 1004, 0, 5, 12));
            Assert.True(cd.TryGetRemaining(44, 5, out int remaining));
            Assert.Equal(0, remaining);
        }

        [Theory]
        [InlineData(false, 5, false)]
        [InlineData(true, 4, false)]
        [InlineData(true, 6, false)]
        [InlineData(true, 5, true)]
        public void SentinelGuardExpiresOnReplacementRewindNewRoundOrOverflow(
            bool sameIncarnation, int round, bool overflow)
        {
            var cd = new MonsterSkillCooldownTracker();
            cd.RecordCast(44, 1004, 100401, 98, 5, 1, isSentinel: true);
            if (overflow) cd.MarkQueueOverflowForUnit(44, 2);
            cd.ReplaceFromFullSnapshotDetailed(3, round, new[]
            {
                (44L, 1004, 100401, -1, false, MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.MissingKey, sameIncarnation)
            });
            Assert.True(cd.TryRecordCast(44, 1004, 100401, 3, round, 4, isExplicitPayload: false));
            Assert.True(cd.TryGetRemaining(44, round, out int remaining));
            Assert.Equal(3, remaining);
        }

#if HAS_GAME_REFS
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly MonsterStateTracker _tracker = new MonsterStateTracker();
        private T Field<T>(string name) => (T)typeof(MonsterStateTracker).GetField(name, Private).GetValue(_tracker);
        private object Call(string name, params object[] args) =>
            typeof(MonsterStateTracker).GetMethod(name, Private).Invoke(_tracker, args);
        private void Drain() => Call("DrainLiveAttrAndRelocationQueues");
        private MonsterSkillCooldownTracker Tracker => Field<MonsterSkillCooldownTracker>("_skillCooldownTracker");

        private static Room Snapshot(int round, int? cd = null, int unique = 1, int heroId = 1004)
        {
            var room = new Room { Id = 777, StartTime = 888, Round = round, State = Room.Types.State.Running };
            var hero = new Hero { HeroId = heroId, UniqueNum = unique, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss };
            if (cd.HasValue) hero.SkillCds[100401] = cd.Value;
            room.Monsters.Add(new Player { Id = 44, Hero = hero });
            return room;
        }

        private void Attach()
        {
            typeof(MonsterStateTracker).GetField("_acceptEvents", Private).SetValue(_tracker, true);
            typeof(MonsterStateTracker).GetField("_matchRoomId", Private).SetValue(_tracker, 777L);
            typeof(MonsterStateTracker).GetField("_matchStartTime", Private).SetValue(_tracker, 888L);
        }

        private void Start(int heroId = 1004)
        {
            Attach();
            Call("OnFullRoomSnapshotNotify", Snapshot(5, heroId: heroId));
            Drain();
        }

        private static UpdateHeroAttrS2C CooldownMessage(int cd, long unitId = 44)
        {
            var msg = new UpdateHeroAttrS2C { PlayerId = unitId };
            msg.EffectDatas.Add(new HeroAttrEffect { PlayerId = unitId, Cd = new HeroCdChangeS2C { PlayerId = unitId, Cd = cd } });
            return msg;
        }

        private void Update(int cd) => Call("OnHeroAttrUpdated", CooldownMessage(cd));

        private void Cast(int? cd)
        {
            var cast = new UseEffectCardS2C { PlayerId = 44, SkillId = 100401, UseSkill = true };
            if (cd.HasValue) cast.SkillCds[100401] = cd.Value;
            Call("OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent
            {
                Id = 5056, PlayerId = 44, Data = Google.Protobuf.MessageExtensions.ToByteArray(cast)
            });
        }

        private void Expect(int round, int expected)
        {
            Assert.True(Tracker.TryGetRemaining(44, round, out int remaining));
            Assert.Equal(expected, remaining);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void LiveUpdateAgesAcrossQueuedRoundAndOmittedSnapshot(bool drainBetween)
        {
            Start();
            Cast(3);
            Update(2);
            if (drainBetween) Drain();
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 6 });
            if (drainBetween) Drain();
            Call("OnReplaySnapshotNotify", Snapshot(6));
            Drain();
            Expect(6, 1);
            Expect(7, 0);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CastUpdatesAndExplicitSnapshotUsePacketOrder(bool drainBetween)
        {
            Start();
            Cast(null);
            Update(1);
            if (drainBetween) Drain();
            Cast(null); // duplicate fallback must not undo the live reduction
            Drain();
            Expect(5, 1);

            Update(0);
            Cast(3); // later explicit cast wins
            if (drainBetween) Drain();
            Call("OnFullRoomSnapshotNotify", Snapshot(5));
            Drain();
            Expect(5, 3);

            Update(2);
            Call("OnReplaySnapshotNotify", Snapshot(5, 1));
            if (drainBetween) Drain();
            Cast(null);
            Drain();
            Expect(5, 1);

            Update(98);
            Cast(null);
            Drain();
            Assert.False(Tracker.TryGetRemaining(44, 5, out _));
        }

        [Theory]
        [InlineData(false, false, false)]
        [InlineData(false, false, true)]
        [InlineData(true, false, false)]
        [InlineData(true, false, true)]
        [InlineData(false, true, false)]
        [InlineData(false, true, true)]
        [InlineData(true, true, false)]
        [InlineData(true, true, true)]
        public void OmittedCheckpointKeepsExplicitUnknownAgainstDuplicateFallback(
            bool keyedCast, bool confirmSentinel, bool split)
        {
            Start();
            Call("OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 44 });
            Cast(keyedCast ? 98 : (int?)null);
            if (!keyedCast) Update(98);
            if (split) Drain();
            if (confirmSentinel)
            {
                Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C { PlayerId = 44, Room = Snapshot(5, 98) });
                if (split) Drain();
            }
            Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C { PlayerId = 44, Room = Snapshot(5) });
            if (split) Drain();
            Cast(null);
            Drain();
            Assert.False(Tracker.TryGetRemaining(44, 5, out _));
            Cast(1);
            Drain();
            Expect(5, 1);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RewindWithOmittedKeyDropsLaterRoundLiveChange(bool explicitConfirmation)
        {
            Start();
            Cast(3);
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 6 });
            Update(1);
            Drain();
            Expect(6, 1);
            if (explicitConfirmation) Call("OnReplaySnapshotNotify", Snapshot(6, 1));
            Call("OnReplaySnapshotNotify", Snapshot(6));
            Drain();
            Assert.False(Tracker.TryGetRemaining(44, 6, out _));
        }

        [Fact]
        public void ContinuousActionRetainsUpdateUntilIncarnationChanges()
        {
            Start();
            Call("OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 44 });
            Update(2);
            Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C { PlayerId = 44, Room = Snapshot(5) });
            Drain();
            Expect(5, 2);
            Update(1);
            Call("OnReplaySnapshotNotify", Snapshot(5, unique: 2));
            Drain();
            Assert.False(Tracker.TryGetRemaining(44, 5, out _));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SkillQueueLossPrecedesOmittedSnapshotAndCanBeRepairedByNewerUpdate(bool repair)
        {
            Start();
            Update(2);
            Call("OnSkillUsed", 44L, 100401);
            for (int i = 0; i < 256; i++) Call("OnSkillUsed", 55L, 100401);
            if (repair) Update(1);
            Call("OnFullRoomSnapshotNotify", Snapshot(5));
            Drain();
            if (repair) Expect(5, 1);
            else Assert.False(Tracker.TryGetRemaining(44, 5, out _));
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(31)]
        [InlineData(89)]
        public void OverflowKeepsLastValidCooldownAndOtherFieldsFromInvalidReceipt(int invalid)
        {
            Start();
            Cast(3);
            Drain();
            Update(1);
            var mixed = CooldownMessage(invalid);
            mixed.EffectDatas.Add(new HeroAttrEffect { PlayerId = 44, Gold = new HeroGoldChangeS2C { PlayerId = 44, CurrGold = 7 } });
            Call("OnHeroAttrUpdated", mixed);
            var flood = new UpdateHeroAttrS2C { PlayerId = 99 };
            for (int i = 0; i < 256; i++)
                flood.EffectDatas.Add(new HeroAttrEffect { PlayerId = 99, Gold = new HeroGoldChangeS2C { CurrGold = i } });
            Call("OnHeroAttrUpdated", flood);
            Drain();
            Expect(5, 1);
            Assert.Equal(7, Field<Dictionary<long, int>>("_eventGoldByUnit")[44]);
        }

        private void FlushDeferredTiles()
        {
            var replacement = new HeroSkillMoveEffectS2C { PlayerId = 102 };
            replacement.EffectData[9] = new HeroSkillMoveEffect();
            Call("OnSkillMoveEffectsNotify", replacement);
        }

        private HeroSkillMoveEffectS2C QueueTileCooldown(long moverId, int cd, int node = 1, long targetId = 44)
        {
            var move = new HeroSkillMoveEffectS2C { PlayerId = moverId };
            var tile = new HeroSkillMoveEffect();
            tile.Effects.Add(CooldownMessage(cd, targetId));
            move.EffectData[node] = tile;
            Call("OnSkillMoveEffectsNotify", move);
            return move;
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void GlobalFlushPrecedesNextRoundOmittedPirateSnapshot(bool drainAfterInstall, bool drainAfterFlush)
        {
            Start();
            Cast(3);
            Drain();
            QueueTileCooldown(44, 2);
            if (drainAfterInstall) Drain();
            Expect(5, 3);
            FlushDeferredTiles();
            if (drainAfterFlush)
            {
                Drain();
                Expect(5, 2);
            }
            Call("OnReplaySnapshotNotify", Snapshot(6));
            Drain();
            Expect(6, 1);
        }

        [Theory]
        [InlineData(0, 0, 1, false, 1)]
        [InlineData(0, 0, 1, true, 1)]
        [InlineData(-1, 0, 1, true, 2)]
        [InlineData(0, -1, 1, true, 2)]
        [InlineData(0, 1, 1, true, 2)]
        [InlineData(0, 0, 2, true, 2)]
        public void FirstCheckpointAfterAttachUsesCapturedMapAndSpawnIdentity(
            int capturedMap, int snapshotMap, int unique, bool drainAfterInstall, int expected)
        {
            Attach();
            typeof(MonsterStateTracker).GetField("_capturedMapIndex", Private).SetValue(_tracker, capturedMap);
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 5 });
            var spawn = Snapshot(5, heroId: 1077).Monsters[0];
            spawn.Hero.SkillCds[107701] = 2;
            Call("OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = spawn });
            Call("OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 44 });
            Drain();
            Assert.Equal(-1, Field<int>("_snapshotPlayerMapIndex"));
            var move = QueueTileCooldown(44, 1);
            if (drainAfterInstall) Drain();
            var room = Snapshot(5, unique: unique, heroId: 1077);
            room.MapIndex = snapshotMap;
            room.Monsters[0].Hero.SkillCds[107701] = 2;
            Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C { PlayerId = 44, Room = room });
            Drain();
            Expect(5, 2);
            move.EffectData.Remove(1);
            Call("OnGameMove", 44L, 2, true);
            Drain();
            Expect(5, expected);
        }

        [Theory]
        [InlineData(7, 1)]
        [InlineData(8, 2)]
        public void FirstCheckpointUsesAttachedPlayerIdentityForPendingTile(int unique, int expected)
        {
            Attach();
            typeof(MonsterStateTracker).GetField("_capturedMapIndex", Private).SetValue(_tracker, 0);
            var type = typeof(MonsterStateTracker).GetNestedType("ConfirmedHeroCache", BindingFlags.NonPublic);
            var cache = System.Activator.CreateInstance(type);
            type.GetField("SnapshotGen").SetValue(cache, Field<int>("_rosterSnapshotGeneration"));
            type.GetField("LastHeroRef").SetValue(cache, new Hero { HeroId = 1, UniqueNum = 7 });
            Field<System.Collections.IDictionary>("_confirmedHeroFields")[1L] = cache;
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 5 });
            Call("OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = Snapshot(5, heroId: 1077).Monsters[0] });
            Call("OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 1 });
            Drain();
            var move = QueueTileCooldown(1, 1);
            Drain();
            var room = Snapshot(5, heroId: 1077);
            room.Monsters[0].Hero.SkillCds[107701] = 2;
            room.Players.Add(new Player { Id = 1, Hero = new Hero { HeroId = 1, UniqueNum = unique, Hp = 10, MaxHp = 10 } });
            Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C { PlayerId = 1, Room = room });
            Drain();
            Expect(5, 2);
            move.EffectData.Remove(1);
            Call("OnGameMove", 1L, 2, true);
            Drain();
            Expect(5, expected);
        }

        [Theory]
        [InlineData(0, 1, true, 1)]
        [InlineData(0, 1, false, 1)]
        [InlineData(1, 1, true, 2)]
        [InlineData(0, 2, true, 2)]
        public void CheckpointPreservesOnlyUnreachedTileOfOngoingAction(
            int snapshotNode, int unique, bool drainAfterInstall, int expected)
        {
            Start(1077);
            Call("OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 44 });
            Update(2);
            Call("OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 44, MovePoint = 2 });
            Drain();
            var move = QueueTileCooldown(44, 1);
            if (drainAfterInstall) Drain();
            var room = Snapshot(5, unique: unique, heroId: 1077);
            room.Monsters[0].Hero.NodeId = snapshotNode;
            room.Monsters[0].Hero.SkillCds[107701] = 2;
            Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C { PlayerId = 44, Room = room });
            Drain();
            Expect(5, 2);

            // The client removes a tile from the original packet upon arrival.
            move.EffectData.Remove(1);
            Call("OnGameMove", 44L, 2, true);
            Drain();
            Expect(5, expected);
        }

        [Theory]
        [InlineData(44, 1, false, false, 1)]
        [InlineData(44, 1, false, true, 1)]
        [InlineData(44, 2, false, true, 2)]
        [InlineData(44, 1, true, false, 2)]
        [InlineData(1, 1, false, false, 1)]
        [InlineData(1, 1, false, true, 1)]
        [InlineData(1, 2, false, true, 2)]
        [InlineData(1, 1, true, true, 2)]
        [InlineData(1, 1, false, true, 1, 2)]
        [InlineData(44, 1, false, true, 1, 2)]
        [InlineData(1, 2, false, true, 2, 2)]
        [InlineData(44, 1, true, true, 2, 2)]
        public void PendingRollBeforeActorPollKeepsTileOnlyForOngoingOwner(
            long owner, int unique, bool ended, bool split, int expected, int omittedActorCheckpoints = 0)
        {
            Room Roster(int ownerUnique, bool actionEnd)
            {
                var room = Snapshot(5, unique: owner == 44 ? ownerUnique : 1, heroId: 1077);
                room.Monsters[0].Hero.SkillCds[107701] = 2;
                room.Monsters[0].Hero.ActionEnd = owner == 44 && actionEnd;
                room.Players.Add(new Player
                {
                    Id = 1,
                    Hero = new Hero { HeroId = 1, UniqueNum = owner == 1 ? ownerUnique : 1,
                        Hp = 10, MaxHp = 10, ActionEnd = owner == 1 && actionEnd }
                });
                return room;
            }

            Attach();
            Call("OnFullRoomSnapshotNotify", Roster(1, false));
            Drain();
            Call("OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = owner, MovePoint = 2 });
            if (split) Drain();
            var move = QueueTileCooldown(owner, 1);
            if (split) Drain();
            for (int i = 0; i < System.Math.Max(1, omittedActorCheckpoints); i++)
            {
                Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C
                {
                    PlayerId = omittedActorCheckpoints > 0 ? 0 : owner,
                    Room = Roster(unique, ended)
                });
                Drain();
            }
            Expect(5, 2);
            move.EffectData.Remove(1);
            Call("OnGameMove", owner, 2, true);
            Drain();
            Expect(5, expected);
        }

        [Theory]
        [InlineData(1, 1)]
        [InlineData(44, 2)]
        [InlineData(0, 1)]
        public void PendingRollTakesPrecedenceOverPreviousPresentationActor(long checkpointActor, int expected)
        {
            Attach();
            var room = Snapshot(5, heroId: 1077);
            room.Monsters[0].Hero.SkillCds[107701] = 2;
            room.Players.Add(new Player { Id = 1, Hero = new Hero { HeroId = 1, UniqueNum = 7, Hp = 10, MaxHp = 10 } });
            Call("OnFullRoomSnapshotNotify", room);
            Call("OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 44 });
            Drain();
            Call("OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 1, MovePoint = 2 });
            var move = QueueTileCooldown(1, 1);
            Drain();
            Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C { PlayerId = checkpointActor, Room = room });
            Drain();
            Expect(5, 2);
            move.EffectData.Remove(1);
            Call("OnGameMove", 1L, 2, true);
            Drain();
            Expect(5, expected);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RoundConfirmationPreservesPendingTileOfProvisionalActor(bool confirm)
        {
            Start(1077);
            var room = Snapshot(5, heroId: 1077);
            room.Monsters.Add(new Player { Id = 45, Hero = new Hero { HeroId = 1045, UniqueNum = 2, Hp = 10, MaxHp = 10 } });
            Call("OnFullRoomSnapshotNotify", room);
            Drain();
            foreach (long actor in new[] { 44L, 45L, 44L })
            {
                Call("OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = actor });
                Drain();
            }
            var round = Field<ActionRoundTracker>("_roundTracker");
            Assert.True(round.IsProvisionalNextRoundActive);
            Assert.Equal(6, round.EffectiveRoundNumber);
            var move = QueueTileCooldown(44, 1);
            Drain();
            if (confirm)
            {
                Call("OnRoundStartNotify", new RoundStartS2C { Round = 6 });
                Drain();
                Assert.False(round.IsProvisionalNextRoundActive);
            }
            room.Round = 6;
            room.Monsters[0].Hero.SkillCds[107701] = 2;
            Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C { PlayerId = 44, Room = room });
            Drain();
            Expect(6, 2);
            move.EffectData.Remove(1);
            Call("OnGameMove", 44L, 2, true);
            Drain();
            Expect(6, 1);
        }

        [Fact]
        public void UnboundMovementAppliesOwnCooldownImmediately()
        {
            Start(1077);
            Update(2);
            Drain();
            QueueTileCooldown(0, 1, node: 0);
            Drain();
            Expect(5, 1);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void UnboundCooldownPrecedesActionStartInSameDrain(bool split)
        {
            Start(1077);
            Update(2);
            Drain();
            QueueTileCooldown(0, 1, node: 0);
            if (split) Drain();
            Call("OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 44 });
            Drain();
            Expect(5, 1);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void MoveEndBeforeCheckpointDiscardsUnreachedTile(bool drainAfterInstall, bool drainAfterEnd)
        {
            Start(1077);
            Call("OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 44 });
            Update(2);
            Drain();
            QueueTileCooldown(44, 1);
            if (drainAfterInstall) Drain();
            Call("OnGameMove", 44L, 2, true);
            if (drainAfterEnd) Drain();
            var room = Snapshot(5, heroId: 1077);
            room.Monsters[0].Hero.SkillCds[107701] = 2;
            Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C { PlayerId = 44, Room = room });
            Drain();
            FlushDeferredTiles();
            Drain();
            Expect(5, 2);
        }

        [Fact]
        public void TileConsumedBeforeMoveEndStillPrecedesOmittedSnapshot()
        {
            Start();
            Cast(3);
            Drain();
            var move = QueueTileCooldown(44, 2);
            Drain();
            move.EffectData.Remove(1);
            Call("OnGameMove", 44L, 2, true);
            Call("OnReplaySnapshotNotify", Snapshot(6));
            Drain();
            Expect(6, 1);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void MoveEndSettlesRemainingCooldownBeforeOmittedSnapshot(bool drainAfterInstall, bool drainAfterEnd)
        {
            Start();
            Cast(3);
            Drain();
            QueueTileCooldown(44, 2);
            if (drainAfterInstall) Drain();
            Call("OnGameMove", 44L, 2, true);
            if (drainAfterEnd) Drain();
            Call("OnReplaySnapshotNotify", Snapshot(6));
            Drain();
            Expect(6, 1);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void MoveEndSettlesRemainingCooldownAtTurnOrRoundBoundary(bool roundAdvance, bool split)
        {
            Start();
            Cast(3);
            Drain();
            QueueTileCooldown(44, 2);
            Call("OnGameMove", 44L, 2, true);
            if (split)
            {
                Drain();
                Expect(5, 3); // Visual StopMove may still be pending.
            }
            if (roundAdvance) Call("OnRoundStartNotify", new RoundStartS2C { Round = 6 });
            else Call("OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 45 });
            Drain();
            if (roundAdvance) Expect(6, 1);
            else Expect(5, 2);
        }

        [Theory]
        [InlineData(false, false, false)]
        [InlineData(true, false, false)]
        [InlineData(false, true, false)]
        [InlineData(true, true, false)]
        [InlineData(false, false, true)]
        [InlineData(true, false, true)]
        public void MoveEndFallbackPreservesCountersButOnlyRealArrivalOrFlushAppliesBuff(
            bool drainAfterClear, bool arrival, bool flush)
        {
            Start();
            Cast(3);
            Drain();
            var attr = CooldownMessage(2);
            attr.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 44, MarkNum = new HeroMarkNumChangeS2C { PlayerId = 44, CurrNum = 1 }
            });
            attr.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 44,
                Buff = new HeroBuffChangeS2C
                {
                    PlayerId = 44, Op = HeroBuffChangeS2C.Types.Oper.Insert,
                    Buff = new party.model.Buff { UniqueId = 1, BuffId = 1270202, Progress = 1 }
                }
            });
            var move = new HeroSkillMoveEffectS2C { PlayerId = 44 };
            var tile = new HeroSkillMoveEffect();
            tile.Effects.Add(attr);
            move.EffectData[1] = tile;
            Call("OnSkillMoveEffectsNotify", move);
            Call("OnGameMove", 44L, 2, true);
            var clear = new UpdateHeroAttrS2C { PlayerId = 44 };
            clear.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 44, Buff = new HeroBuffChangeS2C { PlayerId = 44, Op = (HeroBuffChangeS2C.Types.Oper)0 }
            });
            Call("OnHeroAttrUpdated", clear);
            if (drainAfterClear) Drain();
            if (arrival) move.EffectData.Remove(1);
            if (flush) FlushDeferredTiles();
            Call("OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 45 });
            Drain();
            var ledgers = Field<Dictionary<long, LiveBuffMap>>("_unitBuffLedgers");
            Assert.Equal(arrival || flush, ledgers[44].BuildSummary().HasUnchallengeableStealth);
            Expect(5, 2);
            Assert.Equal(1, Field<Dictionary<long, int>>("_eventMarkByUnit")[44]);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void DuplicateMoveEndCannotMoveFallbackPastNewerCooldown(bool drainBeforeRound)
        {
            Start();
            Cast(3);
            Drain();
            QueueTileCooldown(44, 2);
            Call("OnGameMove", 44L, 2, true);
            Update(1);
            Call("OnGameMove", 44L, 2, true);
            if (drainBeforeRound) Drain();
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 6 });
            Drain();
            Expect(6, 0);
        }

        [Theory]
        [InlineData(false, false, true, true)]
        [InlineData(true, false, true, true)]
        [InlineData(true, true, true, true)]
        [InlineData(false, false, false, true)]
        [InlineData(false, false, true, false)]
        [InlineData(true, true, true, false)]
        public void ActualArrivalAfterMoveEndUsesItsOwnSequenceUntilBoundary(
            bool drainAfterInstall, bool drainAfterArrival, bool arriveBeforeBoundary, bool nextRound)
        {
            Start();
            Cast(3);
            Drain();
            UpdateHeroAttrS2C Counters(int value)
            {
                var msg = CooldownMessage(value);
                msg.EffectDatas.Add(new HeroAttrEffect
                {
                    PlayerId = 44, MarkNum = new HeroMarkNumChangeS2C { PlayerId = 44, CurrNum = value }
                });
                return msg;
            }
            var move = new HeroSkillMoveEffectS2C { PlayerId = 44 };
            var tile = new HeroSkillMoveEffect();
            tile.Effects.Add(Counters(1));
            move.EffectData[1] = tile;
            Call("OnSkillMoveEffectsNotify", move);
            if (drainAfterInstall) Drain();
            Call("OnGameMove", 44L, 2, true);
            Call("OnHeroAttrUpdated", Counters(2));
            if (arriveBeforeBoundary) move.EffectData.Remove(1);
            if (drainAfterArrival) Drain();
            if (nextRound) Call("OnRoundStartNotify", new RoundStartS2C { Round = 6 });
            else Call("OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 45 });
            if (!arriveBeforeBoundary) move.EffectData.Remove(1);
            Drain();
            int expected = arriveBeforeBoundary ? 1 : 2;
            Expect(nextRound ? 6 : 5, nextRound ? expected - 1 : expected);
            Assert.Equal(expected, Field<Dictionary<long, int>>("_eventMarkByUnit")[44]);
        }

        private void SpawnPirate(long id)
        {
            var spawn = Snapshot(5, 3, unique: 2).Monsters[0];
            spawn.Id = id;
            Call("OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = spawn });
        }

        [Theory]
        [InlineData(true, false, false)]
        [InlineData(true, true, false)]
        [InlineData(true, true, true)]
        [InlineData(false, false, false)]
        [InlineData(false, true, false)]
        [InlineData(false, true, true)]
        public void FirstSpawnInvalidatesPendingTileForMoverOrTarget(
            bool spawnMover, bool drainAfterInstall, bool drainAfterSpawn)
        {
            Start();
            Cast(3);
            Drain();
            long mover = spawnMover ? 101 : 44;
            long target = spawnMover ? 44 : 101;
            QueueTileCooldown(mover, 1, targetId: target);
            if (drainAfterInstall) Drain();
            SpawnPirate(101);
            if (drainAfterSpawn) Drain();
            FlushDeferredTiles();
            Drain();
            Assert.True(Tracker.TryGetRemaining(target, 5, out int remaining));
            Assert.Equal(3, remaining);

            QueueTileCooldown(mover, 2, targetId: target);
            FlushDeferredTiles();
            Drain();
            Assert.True(Tracker.TryGetRemaining(target, 5, out remaining));
            Assert.Equal(2, remaining);
        }

        [Fact]
        public void FirstSpawnPreservesDirectAttributesAndLaterTilesInSameDrain()
        {
            Start();
            var gold = new UpdateHeroAttrS2C { PlayerId = 101 };
            gold.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 101, Gold = new HeroGoldChangeS2C { PlayerId = 101, CurrGold = 7 }
            });
            Call("OnHeroAttrUpdated", gold);
            SpawnPirate(101);
            QueueTileCooldown(101, 2, targetId: 101);
            FlushDeferredTiles();
            Drain();
            Assert.Equal(7, Field<Dictionary<long, int>>("_eventGoldByUnit")[101]);
            Assert.True(Tracker.TryGetRemaining(101, 5, out int remaining));
            Assert.Equal(2, remaining);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void FirstMoverSpawnKeepsEarlierFlushForSurvivingTarget(bool drainAfterInstall)
        {
            Start();
            Cast(3);
            Drain();
            QueueTileCooldown(101, 1);
            if (drainAfterInstall) Drain();
            FlushDeferredTiles();
            SpawnPirate(101);
            Drain();
            Expect(5, 1);
        }

        [Theory]
        [InlineData(false, false, false, false)]
        [InlineData(true, false, false, false)]
        [InlineData(false, true, false, false)]
        [InlineData(false, false, true, false)]
        [InlineData(false, false, false, true)]
        [InlineData(false, true, false, true)]
        public void LaterMoverClosureKeepsEarlierMoveEndForSurvivingTarget(
            bool drainAfterInstall, bool drainAfterRound, bool replaceTarget, bool replaceMover)
        {
            Start();
            var room = Snapshot(5, 3);
            room.Monsters.Add(new Player { Id = 45, Hero = new Hero { HeroId = 1045, UniqueNum = 2, Hp = 10, MaxHp = 10 } });
            Call("OnFullRoomSnapshotNotify", room);
            Drain();
            QueueTileCooldown(45, 2);
            if (drainAfterInstall) Drain();
            Call("OnGameMove", 45L, 2, true);
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 6 });
            if (drainAfterRound) Drain();
            if (replaceMover)
            {
                var replacement = new Player { Id = 45, Hero = new Hero { HeroId = 1045, UniqueNum = 3, Hp = 10, MaxHp = 10 } };
                Call("OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = replacement });
            }
            else
            {
                var gone = new UpdateHeroAttrS2C { PlayerId = 45 };
                gone.EffectDatas.Add(new HeroAttrEffect { PlayerId = 45, Disappear = new HeroDisappearS2C { PlayerId = 45 } });
                Call("OnHeroAttrUpdated", gone);
            }
            if (replaceTarget)
                Call("OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = Snapshot(6, 3, unique: 3).Monsters[0] });
            Drain();
            Expect(6, replaceTarget ? 3 : 1);
        }

        [Theory]
        [InlineData(6, false, false)]
        [InlineData(6, true, false)]
        [InlineData(6, true, true)]
        [InlineData(5, false, false)]
        [InlineData(4, true, true)]
        public void OnlyNewRoundRetiresUnreachedTileBeforeLaterFlush(int round, bool drainAfterInstall, bool drainAfterRound)
        {
            Start();
            Cast(3);
            Drain();
            QueueTileCooldown(44, 0);
            if (drainAfterInstall) Drain();
            Call("OnRoundStartNotify", new RoundStartS2C { Round = round });
            if (drainAfterRound) Drain();
            FlushDeferredTiles();
            Drain();
            if (round == 6) Expect(6, 2);
            else Expect(5, 0);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void ArrivalOrFlushPrecedesTrueRoundAdvance(bool arrival, bool drainAfterInstall)
        {
            Start();
            Cast(3);
            Drain();
            var move = QueueTileCooldown(44, 2);
            if (drainAfterInstall) Drain();
            if (arrival) move.EffectData.Remove(1);
            else FlushDeferredTiles();
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 6 });
            Drain();
            Expect(6, 1);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void GlobalFlushProtectsCooldownFromDuplicateFallbackCast(bool drainAfterFlush)
        {
            Start();
            Cast(null);
            Drain();
            QueueTileCooldown(44, 1);
            Drain();
            FlushDeferredTiles();
            if (drainAfterFlush) Drain();
            Cast(null);
            Drain();
            Expect(5, 1);
        }

        [Theory]
        [InlineData(true, 1)]
        [InlineData(false, 1)]
        [InlineData(false, 98)]
        public void DeferredCooldownUsesLastValidValuePerUnitAndFlushRound(bool consumeSingleTile, int final)
        {
            Start();
            var room = Snapshot(5, 3);
            room.Monsters.Add(new Player { Id = 45, Hero = new Hero { HeroId = 1045, UniqueNum = 2, Hp = 10, MaxHp = 10 } });
            Call("OnFullRoomSnapshotNotify", room);
            Drain();

            var move = new HeroSkillMoveEffectS2C { PlayerId = 101 };
            var first = new HeroSkillMoveEffect();
            first.Effects.Add(CooldownMessage(2));
            first.Effects.Add(CooldownMessage(3, 45));
            move.EffectData[5] = first;
            var last = consumeSingleTile ? first : new HeroSkillMoveEffect();
            last.Effects.Add(CooldownMessage(final));
            last.Effects.Add(CooldownMessage(31));
            // A deferred Disappear runs a second presence pass before applying CDs.
            var disappear = new UpdateHeroAttrS2C { PlayerId = 72 };
            disappear.EffectDatas.Add(new HeroAttrEffect { PlayerId = 72, Disappear = new HeroDisappearS2C { PlayerId = 72 } });
            last.Effects.Add(disappear);
            if (!consumeSingleTile) move.EffectData[6] = last;
            Call("OnSkillMoveEffectsNotify", move);
            Drain();
            Expect(5, 3);
            if (consumeSingleTile) move.EffectData.Remove(5);
            FlushDeferredTiles();
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 6 });
            Drain();

            if (final == 98) Assert.False(Tracker.TryGetRemaining(44, 6, out _));
            else
            {
                Expect(5, 1);
                Expect(6, 0);
            }
            Assert.True(Tracker.TryGetRemaining(45, 6, out int other));
            Assert.Equal(2, other);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void DeferredCooldownCannotOverwriteReplacementOrNewerReceipt(bool replaced)
        {
            Start();
            var move = new HeroSkillMoveEffectS2C { PlayerId = 101 };
            var tile = new HeroSkillMoveEffect();
            tile.Effects.Add(CooldownMessage(2));
            tile.Effects.Add(CooldownMessage(1));
            move.EffectData[5] = tile;
            Call("OnSkillMoveEffectsNotify", move);
            Drain();
            if (replaced)
                Call("OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = Snapshot(5, 3, unique: 2).Monsters[0] });
            FlushDeferredTiles();
            if (!replaced) Update(3);
            Drain();
            Expect(5, 3);
        }

        private void SeekWithoutRoster()
        {
            var room = Snapshot(5);
            var player = room.Monsters[0];
            Assert.False(_tracker.ObserveReplaySessionState(true, 1, 100, player, room, 5));
            Assert.True(_tracker.ObserveReplaySessionState(true, 2, 20, player, room, 5));
            Drain();
            Assert.False(Field<bool>("_hasExpectedFullSnapshotMonsters"));
        }

        [Theory]
        [InlineData(false, false, false)]
        [InlineData(true, false, false)]
        [InlineData(false, true, false)]
        [InlineData(true, true, false)]
        [InlineData(false, false, true)]
        [InlineData(true, false, true)]
        [InlineData(false, true, true)]
        [InlineData(true, true, true)]
        public void FirstSpawnRejectsEarlierFlushedBuffListButPreservesDirectUpdate(bool split, bool direct, bool seek)
        {
            Start();
            if (seek) SeekWithoutRoster();
            const int magic = MonsterDiceModel.BuffIdEnhancedMagic_10781102;
            UpdateHeroAttrS2C BuffList(int stacks)
            {
                var msg = new UpdateHeroAttrS2C { PlayerId = 101 };
                var list = new HeroBuffChangeS2C { PlayerId = 101, Op = (HeroBuffChangeS2C.Types.Oper)0 };
                if (stacks > 0) list.Buffs[7] = new party.model.Buff { UniqueId = 7, BuffId = magic, Progress = stacks };
                msg.EffectDatas.Add(new HeroAttrEffect { PlayerId = 101, Buff = list });
                return msg;
            }

            if (direct) Call("OnHeroAttrUpdated", BuffList(2));
            var move = new HeroSkillMoveEffectS2C { PlayerId = 44 };
            var tile = new HeroSkillMoveEffect();
            tile.Effects.Add(BuffList(0));
            move.EffectData[1] = tile;
            Call("OnSkillMoveEffectsNotify", move);
            FlushDeferredTiles();
            if (split) Drain();
            if (direct)
            {
                var insert = BuffList(0);
                insert.EffectDatas[0].Buff.Op = HeroBuffChangeS2C.Types.Oper.Insert;
                insert.EffectDatas[0].Buff.Buff = new party.model.Buff { UniqueId = 8, BuffId = 2101001, Progress = 1 };
                Call("OnHeroAttrUpdated", insert);
                if (split) Drain();
            }

            var spawn = Snapshot(5, unique: 2, heroId: 1078).Monsters[0];
            spawn.Id = 101;
            spawn.Hero.Buffs[7] = new party.model.Buff { UniqueId = 7, BuffId = magic, Progress = 5 };
            Call("OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = spawn });
            Drain();

            // No live buff container yet. Project the first spawn through the snapshot fallback.
            var player = (GameLogic.RoomPlayer)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            typeof(GameLogic.RoomPlayer).GetField("serverPlayer", Private | BindingFlags.Public).SetValue(player, spawn);
            var data = (GameLogic.BattlePlayerData)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
            data.player = player;
            var args = new object[] { data, 101L, null };
            Assert.True((bool)Call("TryEnsureMonsterBuffLedger", args));
            var summary = ((LiveBuffMap)args[2]).BuildSummary();
            Assert.Equal(direct ? 2 : 5, summary.EnhancedMagic1078Stacks);
            Assert.Equal(direct, summary.HasProblemStudent);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void DeferredBuffsReachPlayerAndNewlySpawnedMonsterBeforeProjection(bool seek)
        {
            Start();
            var room = Snapshot(5);
            room.Players.Add(new Player { Id = 1, Hero = new Hero { HeroId = 127, Hp = 10, MaxHp = 10 } });
            Call("OnFullRoomSnapshotNotify", room);
            if (seek) SeekWithoutRoster();
            SpawnPirate(101);
            var move = new HeroSkillMoveEffectS2C { PlayerId = 44 };
            var tile = new HeroSkillMoveEffect();
            foreach (long id in new[] { 1L, 101L })
            {
                var attr = new UpdateHeroAttrS2C { PlayerId = id };
                var list = new HeroBuffChangeS2C { PlayerId = id, Op = (HeroBuffChangeS2C.Types.Oper)0 };
                list.Buffs[7] = new party.model.Buff { UniqueId = 7, BuffId = 2101001, Progress = 1 };
                attr.EffectDatas.Add(new HeroAttrEffect { PlayerId = id, Buff = list });
                tile.Effects.Add(attr);
            }
            move.EffectData[1] = tile;
            Call("OnSkillMoveEffectsNotify", move);
            FlushDeferredTiles();
            Drain();

            var ledgers = Field<Dictionary<long, LiveBuffMap>>("_unitBuffLedgers");
            Assert.True(ledgers[1].ContainsBuff(2101001));
            Assert.True(ledgers[101].ContainsBuff(2101001));
        }

        [Theory]
        [InlineData(3, false, 0)]
        [InlineData(3, true, 0)]
        [InlineData(4, false, 3)]
        [InlineData(4, true, 3)]
        [InlineData(3, true, 0, 44)]
        [InlineData(4, true, 3, 44)]
        [InlineData(4, true, 3, 0)]
        [InlineData(4, false, 3, 44)]
        [InlineData(0, true, 3, -1, 3)]
        [InlineData(0, true, 0, -1, 0)]
        [InlineData(3, true, 3, -1, 0)]
        public void OnlyANewRollRetiresThePriorTurnsUnreachedCooldown(
            int nextRoll, bool split, int expected, int checkpointActor = -1, int firstRoll = 3)
        {
            Start();
            Cast(3);
            Call("OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 44, MovePoint = firstRoll });
            if (split) Drain();
            QueueTileCooldown(44, 0);
            if (split) Drain();
            if (checkpointActor >= 0)
            {
                Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C { PlayerId = checkpointActor, Room = Snapshot(5, 3) });
                if (split) Drain();
            }
            Call("OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 44, MovePoint = nextRoll });
            FlushDeferredTiles();
            Drain();
            Expect(5, expected);
        }

        [Theory]
        [InlineData(2, true, 0)]
        [InlineData(2, false, 0)]
        [InlineData(4, true, 2)]
        [InlineData(4, false, 2)]
        public void CorrectedPositionInvalidatesStepsButKeepsTheRoll(int nextRoll, bool split, int expected)
        {
            Attach();
            var room = Snapshot(5, 2);
            room.Players.Add(new Player { Id = 1, Hero = new Hero { HeroId = 1, UniqueNum = 7, Hp = 10, MaxHp = 10 } });
            Call("OnFullRoomSnapshotNotify", room);
            Drain();
            Call("OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 1, MovePoint = 2 });
            QueueTileCooldown(1, 0, 3);
            Drain();
            room.Players[0].Hero.NodeId = 1;
            Call("OnReplaySnapshotPacket", new ReplaySnapshotS2C { PlayerId = 1, Room = room });
            if (split) Drain();
            Call("OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 1, MovePoint = nextRoll });
            FlushDeferredTiles();
            Drain();
            Expect(5, expected);
            Assert.Equal(nextRoll == 2 ? 1 : 2, Field<int>("_totalDiceSeq"));
        }

        [Fact]
        public void DisplayRetainsCapAndRejectsStaleOrUnknownRemaining()
        {
            Start(1005);
            var extra = Field<Dictionary<long, (int SkillId, int Cap, int BaseRemaining, int BaseRound, bool NeedsLiveCapRead)>>("_extraDisplaySkillCdByMonster");
            extra[44] = (100501, 4, 4, 5, true);
            Update(1);
            long updateSeq = Field<long>("_nextEventSeq");
            Call("OnRoundStartNotify", new RoundStartS2C { Round = 6 });
            Drain();
            Assert.Equal((100501, 4, 1, 5, false), extra[44]);
            Assert.False((bool)Call("ApplyLiveCooldown", 44L, 0, updateSeq));
            Update(98);
            Drain();
            Assert.Equal((100501, 4, -1, 6, false), extra[44]);
            Assert.False(Tracker.ContainsEntry(44));
        }
#endif
    }
}
